#include "D3D12Warp.h"
#include "../../src/D3D12FoveatedVrsAbi.h"
#include "../../src/D3D12FoveatedVrsBridge.h"
#include <d3d12sdklayers.h>
#include <d3dcompiler.h>
#include <thread>

static void CheckSceneEvents(ID3D12Device* device, ID3D12CommandQueue* queue) {
    using namespace ugevr::vrs;
    Commands commands(device);
    ComPtr<ID3D12GraphicsCommandList5> list;
    OK(commands.list.As(&list));
    // Only the final two hardware calls are replaced. The SRI, barriers,
    // upload and command list execution are real WARP work.
    struct Trace { unsigned calls{}; ID3D12Resource* image{}; } trace;
    VrsCommandSink sink{&trace,
        [](void* raw, D3D12_SHADING_RATE rate, const D3D12_SHADING_RATE_COMBINER* modes) {
            auto& t = *static_cast<Trace*>(raw);
            CHECK(rate == D3D12_SHADING_RATE_1X1);
            if (t.calls % 4 == 0) {
                CHECK(modes && modes[0] == D3D12_SHADING_RATE_COMBINER_PASSTHROUGH &&
                      modes[1] == D3D12_SHADING_RATE_COMBINER_OVERRIDE);
            } else CHECK(t.calls % 4 == 3 && !modes);
            ++t.calls;
        },
        [](void* raw, ID3D12Resource* image) {
            auto& t = *static_cast<Trace*>(raw);
            if (t.calls % 4 == 1) CHECK(image && image->GetDesc().Format == DXGI_FORMAT_R8_UINT);
            else CHECK(t.calls % 4 == 2 && !image);
            t.image = image;
            ++t.calls;
        }};
    D3D12VrsCapabilities caps{D3D12_VARIABLE_SHADING_RATE_TIER_2, 16, false, true};
    D3D12VrsScene scene(device, &caps);
    const auto begin = [&](uintptr_t token, uint64_t done, uint64_t next) {
        return scene.Begin(list.Get(), token, 0, 1024, 1024, FoveationPreset::Performance,
                           {-0.8f, 0.8f, 0.8f, -0.8f}, done, next, &sink);
    };
    CHECK(!begin(4, 0, 0) && !begin(4, 1, 1) && !begin(4, 0, UINT64_MAX) &&
          !begin(4, UINT64_MAX, 1) && !trace.calls);
    CHECK(begin(4, 0, 1) && trace.image && scene.BoundTicket() == 4);
    auto* first = trace.image;
    CHECK(!begin(8, 0, 1) && !scene.Restore(list.Get(), 8, &sink) && trace.calls == 2);
    CHECK(scene.Restore(list.Get(), 4, &sink) && !scene.BoundTicket() && !trace.image && trace.calls == 4);
    CHECK(begin(4, 0, 1) && trace.image == first);
    CHECK(scene.Restore(list.Get(), 4, &sink) && trace.calls == 8);
    CHECK(!scene.Restore(list.Get(), 4, &sink) && !scene.Drained(0) && !scene.Drained(UINT64_MAX));
    commands.Run(queue);
    CHECK(scene.Drained(commands.fence->GetCompletedValue()));
    // Verify D3D12VrsScene ETFR eye-gaze center shift, hysteresis reuse, FFR fallback, and Restore.
    D3D12VrsScene etfr(device, &caps);
    const auto beginEtfr = [&](ID3D12GraphicsCommandList5* cl, uintptr_t token, uint64_t done, uint64_t next,
                               const GazeSample& gaze, bool eyeGazeActive) {
        return etfr.Begin(cl, token, 0, 1024, 1024, FoveationPreset::Balanced,
                          {-0.8f, 0.8f, 0.8f, -0.8f}, done, next, &sink, gaze, eyeGazeActive);
    };
    {
        Commands c1(device);
        ComPtr<ID3D12GraphicsCommandList5> l1;
        OK(c1.list.As(&l1));
        CHECK(beginEtfr(l1.Get(), 12, 0, 1, GazeSample::FromCenter(0.75f, 0.35f, 0.02f, true), true));
        auto st = etfr.Status();
        CHECK(st.active && st.capabilities.tileSize == 16 && st.eyeGaze.active &&
              st.eyePrepared[0] && st.eyeUsedEtfr[0] && etfr.EyeUsedEtfr(0) && st.inFlightResources == 2u && trace.image);
        auto* shiftedSri = trace.image;
        CHECK(etfr.Restore(l1.Get(), 12, &sink) && !etfr.BoundTicket() && !trace.image);
        c1.Run(queue);

        // Within dirtyThreshold: reuses uploaded shifted SRI with zero new staging uploads (only 1 draw-retained SRI).
        Commands c2(device);
        ComPtr<ID3D12GraphicsCommandList5> l2;
        OK(c2.list.As(&l2));
        CHECK(beginEtfr(l2.Get(), 16, c1.fence->GetCompletedValue(), 2,
                        GazeSample::FromCenter(0.76f, 0.35f, 0.02f, true), true));
        st = etfr.Status();
        CHECK(trace.image == shiftedSri && st.eyeUsedEtfr[0] && st.inFlightResources == 1u);
        CHECK(etfr.Restore(l2.Get(), 16, &sink) && !trace.image);
        c2.Run(queue);

        // Beyond dirtyThreshold: uploads a fresh SRI centered at the new gaze position.
        Commands c3(device);
        ComPtr<ID3D12GraphicsCommandList5> l3;
        OK(c3.list.As(&l3));
        CHECK(beginEtfr(l3.Get(), 20, 2, 3, GazeSample::FromCenter(0.25f, 0.70f, 0.02f, true), true));
        st = etfr.Status();
        CHECK(trace.image && st.eyeUsedEtfr[0] && st.inFlightResources == 2u);
        CHECK(etfr.Restore(l3.Get(), 20, &sink) && !trace.image);
        c3.Run(queue);

        // Invalid gaze falls back to centered FFR (eyeUsedEtfr == false).
        Commands c4(device);
        ComPtr<ID3D12GraphicsCommandList5> l4;
        OK(c4.list.As(&l4));
        CHECK(beginEtfr(l4.Get(), 24, 3, 4, GazeSample::FromCenter(0.5f, 0.5f, 0.02f, false), true));
        st = etfr.Status();
        CHECK(trace.image && !st.eyeUsedEtfr[0]);
        CHECK(etfr.Restore(l4.Get(), 24, &sink) && !trace.image);
        c4.Run(queue);

        // Disabled eyeGazeActive forces centered FFR even with a valid GazeSample.
        Commands c5(device);
        ComPtr<ID3D12GraphicsCommandList5> l5;
        OK(c5.list.As(&l5));
        CHECK(beginEtfr(l5.Get(), 28, 4, 5, GazeSample::FromCenter(0.8f, 0.2f, 0.02f, true), false));
        st = etfr.Status();
        CHECK(trace.image && !st.eyeGaze.active && !st.eyeUsedEtfr[0] && !etfr.EyeUsedEtfr(0));
        CHECK(etfr.Restore(l5.Get(), 28, &sink) && !trace.image);
        c5.Run(queue);
        CHECK(etfr.Drained(5));
    }
    caps.tier2Supported = false;
    D3D12VrsScene unsupported(device, &caps);
    const unsigned callsBefore = trace.calls;
    CHECK(!unsupported.Begin(list.Get(), 8, 0, 1024, 1024, FoveationPreset::Balanced,
                             {-0.8f, 0.8f, 0.8f, -0.8f}, 1, 2, &sink,
                             GazeSample::FromCenter(0.75f, 0.35f, 0.02f, true), true) &&
          trace.calls == callsBefore);
}

static ComPtr<ID3DBlob> Shader(const char* source, const char* profile) {
    ComPtr<ID3DBlob> blob;
    OK(D3DCompile(source, strlen(source), nullptr, nullptr, nullptr, "main", profile, 0, 0, &blob, nullptr));
    return blob;
}

struct DrawFixture {
    Resource color, other, indices;
    D3D12_INDEX_BUFFER_VIEW indexView{};
    ComPtr<ID3D12DescriptorHeap> heap;
    D3D12_CPU_DESCRIPTOR_HANDLE first{}, second{};
    ComPtr<ID3D12RootSignature> root;
    ComPtr<ID3D12PipelineState> pipeline;
    explicit DrawFixture(ID3D12Device* device) : color(Texture2D(device)), other(Texture2D(device)) {
        D3D12_DESCRIPTOR_HEAP_DESC desc{D3D12_DESCRIPTOR_HEAP_TYPE_RTV, 2};
        OK(device->CreateDescriptorHeap(&desc, IID_PPV_ARGS(&heap)));
        first = second = heap->GetCPUDescriptorHandleForHeapStart();
        second.ptr += device->GetDescriptorHandleIncrementSize(desc.Type);
        device->CreateRenderTargetView(color.Get(), nullptr, first);
        device->CreateRenderTargetView(other.Get(), nullptr, second);
        D3D12_HEAP_PROPERTIES upload{};
        upload.Type = D3D12_HEAP_TYPE_UPLOAD;
        D3D12_RESOURCE_DESC buffer{};
        buffer.Dimension = D3D12_RESOURCE_DIMENSION_BUFFER;
        buffer.Layout = D3D12_TEXTURE_LAYOUT_ROW_MAJOR;
        const UINT16 triangle[] = {0, 1, 2};
        buffer.Width = sizeof(triangle);
        buffer.Height = buffer.DepthOrArraySize = buffer.MipLevels = 1;
        buffer.SampleDesc.Count = 1;
        OK(device->CreateCommittedResource(&upload, D3D12_HEAP_FLAG_NONE, &buffer,
            D3D12_RESOURCE_STATE_GENERIC_READ, nullptr, IID_PPV_ARGS(&indices)));
        void* mapped{};
        OK(indices->Map(0, nullptr, &mapped));
        std::memcpy(mapped, triangle, sizeof(triangle));
        indices->Unmap(0, nullptr);
        indexView = {indices->GetGPUVirtualAddress(), sizeof(triangle), DXGI_FORMAT_R16_UINT};
        ComPtr<ID3DBlob> signature;
        D3D12_ROOT_SIGNATURE_DESC empty{};
        OK(D3D12SerializeRootSignature(&empty, D3D_ROOT_SIGNATURE_VERSION_1, &signature, nullptr));
        OK(device->CreateRootSignature(0, signature->GetBufferPointer(), signature->GetBufferSize(),
                                        IID_PPV_ARGS(&root)));
        auto vs = Shader("float4 main(uint i:SV_VertexID):SV_Position {"
                         "return float4(i==1?3:-1,i==2?3:-1,0,1);}", "vs_5_0");
        auto ps = Shader("float4 main():SV_Target {return float4(1,0,0,1);}", "ps_5_0");
        D3D12_GRAPHICS_PIPELINE_STATE_DESC pso{};
        pso.pRootSignature = root.Get();
        pso.VS = {vs->GetBufferPointer(), vs->GetBufferSize()};
        pso.PS = {ps->GetBufferPointer(), ps->GetBufferSize()};
        pso.RasterizerState.FillMode = D3D12_FILL_MODE_SOLID;
        pso.RasterizerState.CullMode = D3D12_CULL_MODE_NONE;
        pso.RasterizerState.DepthClipEnable = TRUE;
        pso.BlendState.RenderTarget[0].RenderTargetWriteMask = D3D12_COLOR_WRITE_ENABLE_ALL;
        pso.SampleMask = UINT_MAX;
        pso.PrimitiveTopologyType = D3D12_PRIMITIVE_TOPOLOGY_TYPE_TRIANGLE;
        pso.NumRenderTargets = 1;
        pso.RTVFormats[0] = DXGI_FORMAT_R8G8B8A8_UNORM;
        pso.SampleDesc.Count = 1;
        OK(device->CreateGraphicsPipelineState(&pso, IID_PPV_ARGS(&pipeline)));
    }

    void Draw(ID3D12GraphicsCommandList* list, bool match = true, bool alternate = false, bool indexed = false) {
        list->SetGraphicsRootSignature(root.Get());
        list->SetPipelineState(pipeline.Get());
        list->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        list->OMSetRenderTargets(1, alternate ? &second : &first, FALSE, nullptr);
        const D3D12_VIEWPORT view{0, 0, match ? float(width) : float(width - 1), float(height), 0, 1};
        list->RSSetViewports(1, &view);
        const D3D12_RECT rect{0, 0, width, height};
        list->RSSetScissorRects(1, &rect);
        if (indexed) {
            list->IASetIndexBuffer(&indexView);
            list->DrawIndexedInstanced(3, 1, 0, 0, 0);
        } else list->DrawInstanced(3, 1, 0, 0);
    }
};

static void Wait(ID3D12CommandQueue* queue, ID3D12Fence* fence, UINT64 value) {
    OK(queue->Signal(fence, value));
    const auto start = GetTickCount64();
    while (fence->GetCompletedValue() < value) {
        CHECK(GetTickCount64() - start < 5000);
        Sleep(1);
    }
    CHECK(fence->GetCompletedValue() == value);
}

static void CheckHook(ID3D12Device* device, ID3D12CommandQueue* queue, bool hardware, bool closeFirst) {
    using namespace ugevr::vrs;
    Commands commands(device);
    ComPtr<ID3D12GraphicsCommandList5> list;
    OK(commands.list.As(&list));
    DrawFixture draw(device);
    auto** vtable = *reinterpret_cast<void***>(list.Get());
    void* saved[79]{};
    std::memcpy(saved, vtable, sizeof(saved));

    struct Trace {
        DWORD renderThread{GetCurrentThreadId()};
        unsigned changes{};
        bool image{};
        Resource retained;
    } trace;
    static Trace* current;
    current = &trace;
    static ID3D12CommandQueue* direct;
    direct = queue;
    ComPtr<ID3D12Fence> fence;
    OK(device->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&fence)));
    UgevrVrsUnityBinding binding{fence.Get(), [](void*, void* completion, void* upload) -> uint64_t {
        CHECK(GetCurrentThreadId() == current->renderThread && !current->image);
        auto* frame = static_cast<ID3D12Fence*>(completion);
        const auto next = frame->GetCompletedValue() + 1;
        if (upload) {
            ID3D12CommandList* lists[] = {static_cast<ID3D12GraphicsCommandList*>(upload)};
            direct->ExecuteCommandLists(1, lists);
            Wait(direct, frame, next);
        }
        return next;
    }, 123};
    UgevrVrsEvent callback{};
    UgevrVrsInitConfigAbi config{sizeof(config), 1, 2};
    CHECK(UgevrVrs_Initialize(device, &config) == 0);
    VrsCommandSink sink{&trace,
        [](void* raw, D3D12_SHADING_RATE rate, const D3D12_SHADING_RATE_COMBINER* modes) {
            auto& t = *static_cast<Trace*>(raw);
            CHECK(rate == D3D12_SHADING_RATE_1X1 && modes && modes[0] == D3D12_SHADING_RATE_COMBINER_PASSTHROUGH);
            CHECK(modes[1] == (t.image ? D3D12_SHADING_RATE_COMBINER_OVERRIDE : D3D12_SHADING_RATE_COMBINER_PASSTHROUGH));
            ++t.changes;
        },
        [](void* raw, ID3D12Resource* image) {
            auto& t = *static_cast<Trace*>(raw);
            CHECK(t.image == !image);
            if (image) {
                CHECK(image->GetDesc().Format == DXGI_FORMAT_R8_UINT);
                t.retained = image;
            }
            t.image = image != nullptr;
        }};
    if (hardware) {
        CHECK(UgevrVrs_EnableSceneHook(&binding, &callback) == 0);
    } else {
        const auto caps = D3D12ShadingRateImageUploader::QueryCapabilities(device);
        if (!caps.tier2Supported) {
            CHECK(UgevrVrs_EnableSceneHook(&binding, &callback) == UGEVR_VRS_NOT_ACTIVE && !callback);
            CHECK(!std::memcmp(saved, vtable, sizeof(saved)));
        }
        config.useCapabilitiesOverride = config.overrideTier2Supported = 1;
        config.overrideTileSize = 16;
        CHECK(UgevrVrs_Initialize(device, &config) == 0);
        CHECK(UgevrVrs_EnableSceneHook(&binding, &callback) == UGEVR_VRS_NOT_ACTIVE);
        CHECK(EnableSceneHook(&binding, &callback, &sink) == 0);
    }
    CHECK(callback && vtable[9] != saved[9] && vtable[46] != saved[46]);
    UgevrVrsSceneEye eye{0, width, height, 2, -0.8f, 0.8f, 0.8f, -0.8f};
    auto token = UgevrVrs_QueueSceneEye(&eye);
    CHECK(token && !(token & 3));
    auto event = [&](unsigned op) { callback(binding.eventId, reinterpret_cast<void*>(token + op)); };
    auto expect = [&](unsigned count) { CHECK(hardware || (trace.changes == count && trace.image == bool(count % 2))); };
    draw.Draw(list.Get());
    event(0); // Upload, still full rate.
    draw.Draw(list.Get());
    event(1);
    CHECK(fence->GetCompletedValue() == 1);
    event(0);
    std::thread worker([&] {
        Commands unrelated(device);
        draw.Draw(unrelated.list.Get());
        unrelated.Run(queue);
    });
    worker.join();
    draw.Draw(list.Get(), false);
    expect(0);
    draw.Draw(list.Get());
    expect(1);
    list->DrawInstanced(3, 1, 0, 0);
    expect(1);
    list->OMSetRenderTargets(1, &draw.second, FALSE, nullptr);
    expect(2);
    draw.Draw(list.Get(), true, true);
    expect(2);
    draw.Draw(list.Get(), true, false, true);
    expect(3);
    event(1);
    expect(4);
    draw.Draw(list.Get());
    expect(4);
    event(0);
    draw.Draw(list.Get());
    expect(5);
    commands.Run(queue);
    expect(6);
    event(1); // Must not record a second restore on a closed list.
    OK(commands.allocator->Reset());
    OK(list->Reset(commands.allocator.Get(), nullptr));
    event(0);
    draw.Draw(list.Get());
    expect(7);
    std::thread retire([&] { event(2); });
    retire.join();
    list->DrawInstanced(3, 1, 0, 0);
    expect(8);
    event(0); // Retired token is stale.
    draw.Draw(list.Get());
    expect(8);
    event(2); // Finish the worker's retirement on the render thread.

    token = UgevrVrs_QueueSceneEye(&eye);
    CHECK(token);
    event(0);
    draw.Draw(list.Get());
    expect(9);
    // Flush the queue while the opaque list is still recording. Its next
    // draw can no longer be covered by the original frame prediction.
    constexpr UINT64 f1 = 2, f2 = 3;
    Wait(queue, fence.Get(), f1);
    const auto refs = hardware ? 0UL : References(trace.retained.Get());
    UgevrVrsDiagnosticsAbi diag{sizeof(diag), 1};
    auto draining = [&] {
        CHECK(UgevrVrs_Shutdown(999) == UGEVR_VRS_IN_FLIGHT_WORK);
        CHECK(vtable[9] != saved[9] && vtable[46] != saved[46]);
        CHECK(UgevrVrs_ReadDiagnostics(&diag) == 0 && diag.eyePrepared[0] && diag.inFlightResources == 1);
        CHECK(!UgevrVrs_QueueSceneEye(&eye));
    };
    std::thread issuer(draining);
    issuer.join();
    CHECK(hardware || (refs > 1 && References(trace.retained.Get()) == refs));
    event(0); // A queued begin cannot restart or retire the armed eye.
    list->DrawInstanced(3, 1, 0, 0);
    expect(9);
    if (closeFirst) {
        OK(list->Close());
        expect(10);
        draining(); // Close unbound the list, but the eye is still armed.
        std::thread finish([&] { event(2); });
        finish.join();
        draining(); // An off-thread end cannot confirm the frame fence.
    }
    event(1);
    expect(10);
    if (!closeFirst) OK(list->Close());
    ID3D12CommandList* lists[] = {list.Get()};
    queue->ExecuteCommandLists(1, lists);
    CHECK(fence->GetCompletedValue() == f1);
    draining();
    CHECK(hardware || References(trace.retained.Get()) > 1);
    Wait(queue, fence.Get(), f2);
    CHECK(UgevrVrs_Shutdown(0) == 0);
    CHECK(hardware || References(trace.retained.Get()) == 1);
    event(0);
    current = nullptr;
    CHECK(!std::memcmp(saved, vtable, sizeof(saved)));
    puts(hardware ? "PASS WARP native Tier-2 commands" : "PASS WARP command-list hook with VRS command sink");
}

int main() {
    ComPtr<ID3D12Debug> debug;
    OK(D3D12GetDebugInterface(IID_PPV_ARGS(&debug)));
    debug->EnableDebugLayer();
    ComPtr<IDXGIFactory4> factory;
    OK(CreateDXGIFactory1(IID_PPV_ARGS(&factory)));
    ComPtr<IDXGIAdapter> warp;
    OK(factory->EnumWarpAdapter(IID_PPV_ARGS(&warp)));
    ComPtr<ID3D12Device> device;
    OK(D3D12CreateDevice(warp.Get(), D3D_FEATURE_LEVEL_11_0, IID_PPV_ARGS(&device)));
    ComPtr<ID3D12InfoQueue> messages;
    OK(device.As(&messages));
    auto queue = Queue(device.Get());
    CheckHook(device.Get(), queue.Get(), false, false);
    CheckHook(device.Get(), queue.Get(), false, true);
    puts("PASS WARP shutdown holds the SRI and hook through the post-restore fence");
    if (ugevr::vrs::D3D12ShadingRateImageUploader::QueryCapabilities(device.Get()).tier2Supported)
        CheckHook(device.Get(), queue.Get(), true, false);
    else puts("SKIP native Tier-2 commands: WARP lacks Tier 2");
    CheckSceneEvents(device.Get(), queue.Get());
    UgevrVrsInitConfigAbi setup{sizeof(setup), 1, 2, 1, 1, 1, 1, 1, 1, 16};
    CHECK(UgevrVrs_Initialize(device.Get(), &setup) == 0);
    uint64_t completed = 0;
    auto prepare = [&](uint32_t eye, float x, bool active, bool upload) {
        Commands commands(device.Get());
        UgevrVrsPrepareEyeAbi input{sizeof(input), 2, eye, 1024, 1024, unsigned(active),
            -0.9f, 0.7f, 0.8f, -0.8f, x, 0.5f, 0.02f, 0, ++completed};
        CHECK(UgevrVrs_PrepareEye(commands.list.Get(), &input) == 0);
        UgevrVrsDiagnosticsAbi diag{sizeof(diag), 1};
        CHECK(UgevrVrs_ReadDiagnostics(&diag) == 0);
        CHECK(diag.eyePrepared[eye] && diag.eyeUsedEtfr[eye] == unsigned(active));
        CHECK(diag.inFlightResources == (upload ? 2u : 0u));
        commands.Run(queue.Get());
        uint64_t remaining{};
        CHECK(UgevrVrs_NotifyCompletedFence(completed, &remaining) == 0 && !remaining);
    };
    prepare(0, 0.6f, true, true);
    prepare(1, 0.3f, true, true);
    prepare(0, 0.615f, true, false);
    prepare(0, 0.63f, true, true);
    prepare(1, 0.3f, true, false);
    prepare(0, 0.51f, false, true);
    prepare(0, 0.5f, false, true);
    prepare(0, 0.5f, false, false);
    CHECK(UgevrVrs_Shutdown(completed) == 0);
    bool clean = true;
    for (UINT64 i = 0; i < messages->GetNumStoredMessages(); ++i) {
        SIZE_T size{};
        OK(messages->GetMessage(i, nullptr, &size));
        std::vector<BYTE> storage(size);
        auto* message = reinterpret_cast<D3D12_MESSAGE*>(storage.data());
        OK(messages->GetMessage(i, message, &size));
        if (message->Severity <= D3D12_MESSAGE_SEVERITY_WARNING) {
            std::fprintf(stderr, "%s\n", message->pDescription);
            clean = false;
        }
    }
    CHECK(clean);
    puts("PASS D3D12 Debug Layer: zero warnings or errors");
    puts("PASS D3D12 WARP scene bind/restore sink, gaze ABI, retired upload reuse, independent eyes and exact FFR return");
}
