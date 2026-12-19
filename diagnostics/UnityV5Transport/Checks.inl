#ifdef UGEVR_V5_MONO
#include <d3dcompiler.h>
#include <d3d12sdklayers.h>
#include <vector>
static bool debugLifetime;
extern "C" __declspec(dllexport) void WarpDebugLifetime() {
    CHECK(!owner);
    ComPtr<ID3D12Debug> debug;
    OK(D3D12GetDebugInterface(IID_PPV_ARGS(&debug)));
    debug->EnableDebugLayer();
    debugLifetime = true;
}

static void CheckLifetime() {
    if (!debugLifetime) return;
    OK(device->GetDeviceRemovedReason());
    ComPtr<ID3D12InfoQueue> messages;
    OK(owner.As(&messages));
    CHECK(!messages->GetNumMessagesDiscardedByMessageCountLimit());
    for (UINT64 i = 0; i < messages->GetNumStoredMessagesAllowedByRetrievalFilter(); ++i) {
        SIZE_T bytes{};
        OK(messages->GetMessage(i, nullptr, &bytes));
        std::vector<BYTE> storage(bytes);
        auto msg = reinterpret_cast<D3D12_MESSAGE*>(storage.data());
        OK(messages->GetMessage(i, msg, &bytes));
        // The chart deliberately clears black and white regions on the same
        // target. Neither optimized clear color can represent both regions.
        if (msg->ID == D3D12_MESSAGE_ID_CLEARRENDERTARGETVIEW_MISMATCHINGCLEARVALUE &&
            msg->Severity == D3D12_MESSAGE_SEVERITY_WARNING) continue;
        if (msg->Severity <= D3D12_MESSAGE_SEVERITY_WARNING) {
            std::fprintf(stderr, "D3D12 %d: %s\n", static_cast<int>(msg->ID), msg->pDescription);
            std::fflush(stderr);
            CHECK(false);
        }
    }
    messages->ClearStoredMessages();
}
ComPtr<ID3D12RootSignature> signature;
ComPtr<ID3D12PipelineState> state;
static void SamplePipeline() {
    constexpr char code[] = R"(
        float4 vs(uint id : SV_VertexID) : SV_Position {
            return float4(id == 2 ? 3 : -1, id == 1 ? 3 : -1, 0, 1);
        })";
    ComPtr<ID3DBlob> vs, ps, blob;
    OK(D3DCompile(code, sizeof(code)-1, nullptr, nullptr, nullptr, "vs", "vs_5_0", 0, 0, &vs, nullptr));
    OK(D3DCompileFromFile(L"Sample.hlsl", nullptr, nullptr, "frag", "ps_5_0", 0, 0, &ps, nullptr));
    D3D12_ROOT_SIGNATURE_DESC root{};
    OK(D3D12SerializeRootSignature(&root, D3D_ROOT_SIGNATURE_VERSION_1, &blob, nullptr));
    OK(device->CreateRootSignature(0, blob->GetBufferPointer(), blob->GetBufferSize(), IID_PPV_ARGS(&signature)));
    D3D12_GRAPHICS_PIPELINE_STATE_DESC pipeline{};
    pipeline.pRootSignature = signature.Get();
    pipeline.VS = {vs->GetBufferPointer(), vs->GetBufferSize()};
    pipeline.PS = {ps->GetBufferPointer(), ps->GetBufferSize()};
    pipeline.RasterizerState.FillMode = D3D12_FILL_MODE_SOLID;
    pipeline.RasterizerState.CullMode = D3D12_CULL_MODE_NONE;
    pipeline.RasterizerState.DepthClipEnable = TRUE;
    pipeline.RasterizerState.MultisampleEnable = TRUE;
    pipeline.BlendState.RenderTarget[0].RenderTargetWriteMask = D3D12_COLOR_WRITE_ENABLE_ALL;
    pipeline.SampleMask = UINT_MAX;
    pipeline.SampleDesc.Count = 4;
    pipeline.PrimitiveTopologyType = D3D12_PRIMITIVE_TOPOLOGY_TYPE_TRIANGLE;
    pipeline.NumRenderTargets = 1;
    pipeline.RTVFormats[0] = DXGI_FORMAT_R8G8B8A8_UNORM;
    OK(device->CreateGraphicsPipelineState(&pipeline, IID_PPV_ARGS(&state)));
}

static void DrawChart(ID3D12GraphicsCommandList* list, D3D12_CPU_DESCRIPTOR_HANDLE handle, D3D12_RECT rect, LONG scale) {
    if (!state) SamplePipeline();
    list->SetPipelineState(state.Get());
    list->SetGraphicsRootSignature(signature.Get());
    list->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
    const D3D12_VIEWPORT viewport{0, 0, 128.f * scale, 64.f * scale, 0, 1};
    list->RSSetViewports(1, &viewport);
    list->RSSetScissorRects(1, &rect);
    list->OMSetRenderTargets(1, &handle, FALSE, nullptr);
    list->DrawInstanced(3, 1, 0, 0);
}
#endif

using namespace ugevr::v5;
// Use two persistent WARP textures and an independent rect-clear rasterizer.
Resource targets[2];
#ifdef UGEVR_V5_MONO
enum class Shape : int { Single, Typed4x, Unity4x, Mixed, Srgb };
static Shape shape;
extern "C" __declspec(dllexport) void WarpShape(Shape requested) {
    CHECK(!targets[0] && !targets[1]);
    shape = requested;
}
#endif
struct EyesLifetime : WarpLifetime {
    ~EyesLifetime() { for (auto& target : targets) target.Reset(); }
};
static void CreateEyes(UINT eyeWidth = 128, UINT eyeHeight = 64) {
    for (auto& target : targets) {
        D3D12_RESOURCE_DESC desc{};
        desc.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D;
        desc.Width = eyeWidth;
        desc.Height = eyeHeight;
        desc.DepthOrArraySize = desc.MipLevels = 1;
        desc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
        desc.SampleDesc.Count = 1;
#ifdef UGEVR_V5_MONO
        if (shape != Shape::Single && !(shape == Shape::Mixed && &target == &targets[1]))
            desc.SampleDesc.Count = 4;
        if (shape == Shape::Unity4x) desc.Format = DXGI_FORMAT_R8G8B8A8_TYPELESS;
        if (shape == Shape::Srgb) desc.Format = DXGI_FORMAT_R8G8B8A8_UNORM_SRGB;
#endif
        desc.Flags = D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
        D3D12_HEAP_PROPERTIES heap{};
        heap.Type = D3D12_HEAP_TYPE_DEFAULT;
        heap.CreationNodeMask = heap.VisibleNodeMask = 1;
        OK(device->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &desc, rt, nullptr, IID_PPV_ARGS(&target)));
    }
}

static void Draw(unsigned n, unsigned i, int center, const D3D12_RECT* grid = nullptr, UINT count = 0) {
    Commands draw(device);
    ComPtr<ID3D12DescriptorHeap> heap;
    D3D12_DESCRIPTOR_HEAP_DESC desc{D3D12_DESCRIPTOR_HEAP_TYPE_RTV, 1};
    OK(device->CreateDescriptorHeap(&desc, IID_PPV_ARGS(&heap)));
    const auto handle = heap->GetCPUDescriptorHandleForHeapStart();
    const bool msaa = targets[i]->GetDesc().SampleDesc.Count == 4;
    D3D12_RENDER_TARGET_VIEW_DESC view{};
    view.ViewDimension = D3D12_RTV_DIMENSION_TEXTURE2DMS;
    view.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
    device->CreateRenderTargetView(targets[i].Get(), msaa ? &view : nullptr, handle);
    const auto read = msaa ? D3D12_RESOURCE_STATE_RESOLVE_SOURCE : D3D12_RESOURCE_STATE_COPY_SOURCE;
    D3D12_RESOURCE_BARRIER transition{};
    transition.Transition = {targets[i].Get(), 0, read, rt};
    if (n > 1) draw.list->ResourceBarrier(1, &transition);
    const float black[] = {0,0,0,1}, white[] = {1,1,1,1};
    const LONG scale = static_cast<LONG>(targets[i]->GetDesc().Width / 128);
    D3D12_RECT rect{(center-8)*scale,24*scale,(center+8)*scale,40*scale};
    draw.list->ClearRenderTargetView(handle, black, 0, nullptr);
    if (grid) draw.list->ClearRenderTargetView(handle, white, count, grid);
    else
#ifdef UGEVR_V5_MONO
    if (GetEnvironmentVariableW(L"UGEVR_TEST_MSAA_CHART", nullptr, 0)) {
        CHECK(msaa);
        DrawChart(draw.list.Get(), handle, rect, scale);
    } else
#endif
        draw.list->ClearRenderTargetView(handle, white, 1, &rect);
    transition.Transition = {targets[i].Get(), 0, rt, read};
    draw.list->ResourceBarrier(1, &transition);
    draw.Run(engine.Get());
}

static void Execute() {
    CHECK(work);
    ID3D12CommandList* commands[] = {work};
    engine->ExecuteCommandLists(1, commands);
    work = nullptr;
    Commands(device).Run(engine.Get());
}

#ifdef WARP_HOST
// The CLR test drives the same plugin and holds back individual GL events.
RenderThread* renderer;
#define HOST extern "C" __declspec(dllexport)
#ifdef UGEVR_V5_MONO
static unsigned resolvePairs;
HOST unsigned WarpResolvePairs() { return resolvePairs; }
#endif
HOST void WarpStart(ID3D12Resource** a, ID3D12Resource** b) {
    LoadWarp();
#ifdef UGEVR_V5_MONO
    // Keep the single-sample registry strict. Resolve submissions must name
    // these exact two leased resources, in order, with no implicit transition.
    if (shape != Shape::Single) {
        api.ExecuteCommandList = [](ID3D12GraphicsCommandList* list, int n, UnityGraphicsD3D12ResourceState* states) {
            CHECK(GetCurrentThreadId() == registeredOn && !work && list && states && n == 2);
            for (int i = 0; i < n; ++i) {
                CHECK(states[i].resource == targets[i].Get() && targets[i]->GetDesc().SampleDesc.Count == 4);
                CHECK(states[i].expected == D3D12_RESOURCE_STATE_RESOLVE_SOURCE && states[i].current == states[i].expected);
            }
            ++resolvePairs;
            work = list;
            return submission;
        };
    }
    if (GetEnvironmentVariableW(L"UGEVR_TEST_NO_V5", nullptr, 0)) api.ExecuteCommandList = nullptr;
#endif
    CreateEyes();
    renderer = new RenderThread;
    *a = targets[0].Get();
    *b = targets[1].Get();
}
HOST void WarpGrid(unsigned n, unsigned i, const D3D12_RECT* grid, UINT count) {
    CHECK(i < 2 && grid && count && count <= 16);
    submission = completion->GetCompletedValue() + 1;
    Draw(n, i, 0, grid, count);
}
#ifdef UGEVR_V5_MONO
static ID3D12CommandQueue* privateQueue;
static ComPtr<ID3D12Fence> gate;
HOST int WarpPrivate(ID3D12CommandQueue* candidate) {
    privateQueue = candidate;
    return candidate && candidate != engine.Get();
}
HOST void WarpBlock(int delay) {
    if (delay) {
        OK(device->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&gate)));
        OK(privateQueue->Wait(gate.Get(), 1));
    } else {
        OK(gate->Signal(1));
        Commands(device).Run(privateQueue);
        gate.Reset();
    }
}
static ComPtr<ID3D12Fence> previous;
static RenderThread* former;
static void UNITY_INTERFACE_API ResetEvent(int after) {
    CHECK(notify);
    if (after == 2) {
        CHECK(registeredOn != GetCurrentThreadId());
        registeredOn = GetCurrentThreadId(); // expected Execute and unregister owner
    }
    notify(after ? kUnityGfxDeviceEventAfterReset : kUnityGfxDeviceEventBeforeReset);
}
HOST void WarpReset(int after) {
    if (after) {
        if (after == 2) {
            former = renderer;
            renderer = new RenderThread;
        }
        previous = fence;
        // Deliberately ahead of any old submission. It cannot prove retirement.
        OK(device->CreateFence(1000, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&fence)));
        completion = fence.Get();
    }
    renderer->Issue(ResetEvent, after);
}
// Only the stand-in producer fence is signaled. No device removal, API
// failure or change to a physical display. A queued callback has no list yet.
HOST void WarpLostFence() {
    CHECK(!work && completion == fence.Get() && !previous);
    OK(completion->Signal(UINT64_MAX));
    CHECK(completion->GetCompletedValue() == UINT64_MAX && SUCCEEDED(device->GetDeviceRemovedReason()));
}
HOST void WarpOriginalComplete() {
    CHECK(previous && work);
    Execute();
    OK(engine->Signal(previous.Get(), submission));
    Commands(device).Run(engine.Get());
    previous.Reset();
}
HOST void WarpReplace(UINT eyeWidth, UINT eyeHeight, ID3D12Resource** a, ID3D12Resource** b) {
    CHECK(!work && References(targets[0].Get()) == 1 && References(targets[1].Get()) == 1);
    previous.Reset();
    for (auto& target : targets) target.Reset();
    CheckLifetime();
    CreateEyes(eyeWidth, eyeHeight);
    *a = targets[0].Get();
    *b = targets[1].Get();
}
HOST int WarpLeased() { return References(targets[0].Get()) > 1 && References(targets[1].Get()) > 1; }
// A delayed event must not submit the replacement ticket. Checking the
// fence alone cannot distinguish which of two callbacks submitted the list.
HOST void WarpIssueStale(UnityRenderingEvent callback, int id) {
    CHECK(!work);
    renderer->Issue(callback, id);
    CHECK(!work);
}
#endif
HOST void WarpIssue(UnityRenderingEvent callback, int id) {
#ifdef UGEVR_V5_MONO
    if (former && !id) {
        former->Issue(callback, id);
        CHECK(notify && !unregistered); // stale thread cannot consume the marker
    }
#endif
    renderer->Issue(callback, id);
}
HOST void WarpDraw(unsigned n, unsigned i, int center) {
    submission = completion->GetCompletedValue() + 1;
    Draw(n, i, center);
}
HOST void WarpComplete() {
    Execute();
    OK(engine->Signal(completion, submission));
    Commands(device).Run(engine.Get());
}
HOST void WarpEnd() {
    CHECK(!notify && unregistered == 1 && References(targets[0].Get()) == 1);
    UnityPluginUnload();
    delete renderer;
#ifdef UGEVR_V5_MONO
    signature.Reset();
    state.Reset();
    delete former;
    if (debugLifetime) {
        CHECK(!work && !previous && !gate && References(targets[1].Get()) == 1);
        for (auto& target : targets) target.Reset();
        engine.Reset();
        fence.Reset();
        CheckLifetime();
        std::puts("PASS WARP debug retirement");
    }
#endif
    EyesLifetime release;
}
#else
int main(int argc, char** argv) {
    CHECK(argc == 2);
    const std::string mode = argv[1];
    EyesLifetime lifetime;
    LoadWarp();
    CreateEyes();
    RenderThread thread;
    auto boot = V5Boot();
    CHECK(boot && !V5Initialized());
    UnityRenderingEvent marker{};
    if (mode == "late") {
        CHECK(V5Close(&marker) == 1 && !marker);
        thread.Issue(boot);
        CHECK(!lookups && !notify && V5Close(&marker) == 1);
        UnityPluginUnload();
        return 0;
    }
    if (mode == "boot") {
        delayBoot = true;
        std::thread worker([&] { thread.Issue(boot); });
        entered.get_future().wait();
        CHECK(!V5Close(&marker) && !marker && !unregistered);
        resume.set_value();
        worker.join();
        CHECK(!V5Close(&marker) && marker);
        thread.Issue(marker);
        CHECK(V5Close(&marker) == 1 && unregistered == 1);
        UnityPluginUnload();
        return 0;
    }
    thread.Issue(boot);
    CHECK(V5Initialized() == 1 && !V5Boot());
    auto* a = targets[0].Get();
    auto* b = targets[1].Get();
    Identity id{};
    Prediction prediction{};
    auto predict = [&] { return V5Predict(a, b, 42, &id, &prediction); };
    CHECK(!V5Bind(nullptr, 0, nullptr, a, b, 42, DXGI_FORMAT_R8G8B8A8_UNORM));
    CHECK(predict() < 0);
    if (mode != "unbound") {
        CHECK(FixtureBind(a, b, 42));
        CHECK(!predict()); // session not READY yet
    }
    const bool terminal = mode == "local" || mode == "loss" || mode == "stopping" || mode == "batchLoss";
    if (terminal || mode == "batch") {
        const bool batch = mode == "batch" || mode == "batchLoss";
        FixtureQueue(batch ? 15 : 1, mode == "local" ? XR_TYPE_EVENT_DATA_REFERENCE_SPACE_CHANGE_PENDING :
            mode == "stopping" ? XR_TYPE_EVENT_DATA_SESSION_STATE_CHANGED :
            terminal ? XR_TYPE_EVENT_DATA_INSTANCE_LOSS_PENDING : XR_TYPE_UNKNOWN);
        if (batch) CHECK(!predict() && FixtureEventsBeforeWait() == 16 && !work);
        if (terminal) {
            CHECK(predict() == (mode == "stopping" ? 0 : -1));
            CHECK(FixtureEventsBeforeWait() == (batch ? 17u : 3u));
            int eventId;
            CHECK(!V5Schedule(a, b, &id, &eventId) && !work && !id.frame.number);
        }
    }
    if (mode == "skip") {
        CHECK(FixtureSkip() && !predict() && FixtureSkip());
        CHECK(predict() == 1 && id.frame.number == 2 && id.frame.displayTime == 134567900);
    }
    unsigned count = terminal || mode == "unbound" || mode == "skip" ? 0 : mode == "pass" ? 128 : 5;
    for (unsigned n = 1; n <= count; ++n) {
        submission = n + 7;
        CHECK(predict() == 1 && id.frame.number == n && id.frame.displayTime == 123456789 + (n-1)*11111111 &&
            prediction.frame.displayTime == id.frame.displayTime && id.epoch == 1 && id.revision == 42);
        if (n == 5 && mode == "revision") {
            ++id.revision;
            int eventId;
            CHECK(!V5Schedule(a, b, &id, &eventId));
            break;
        }
        for (unsigned i = 0; i < 2; ++i) {
            const float shift = n % 3 == 1 ? 0.f : n % 3 == 2 ? .125f : -.125f;
            const float x = prediction.eyes[i].pose.position.x;
            CHECK(x == shift + (i ? .03125f : -.03125f));
            int center = 64 - int(x * 64) + (i ? -4 : 4);
            if (n == 5 && mode == "swapped") center += i ? 12 : -12;
            Draw(n, i, center);
        }
        int eventId;
        auto callback = V5Schedule(a, b, &id, &eventId);
        CHECK(callback && eventId == int(n) && !work && V5Retired(&id) == 0);
        if (n == 5 && mode == "stop") {
            CHECK(!V5Close(&marker) && !marker && References(a) > 1);
            thread.Issue(callback, eventId);
            CHECK(!work);
            break;
        }
        if (n == 5 && mode == "wrong") {
            callback(eventId);
            CHECK(!work && V5Retired(&id) < 0);
            break;
        }
        if (n == 5 && mode == "max") submission = UINT64_MAX;
        if (n > 1) {
            thread.Issue(callback, 1);
            CHECK(!work && V5Retired(&id) == 0);
        }
        thread.Issue(callback, eventId);
        thread.Issue(callback, eventId);
        Execute();
        if (n == 5 && mode == "max") {
            CHECK(V5Retired(&id) < 0 && !V5Close(&marker) && !marker && References(a) > 1);
            UnityPluginUnload();
            return 0;
        }
        CHECK(!V5Retired(&id));
        if (n == 5 && mode == "reset") {
            notify(kUnityGfxDeviceEventBeforeReset);
            notify(kUnityGfxDeviceEventAfterReset);
            CHECK(V5Retired(&id) < 0);
        }
        bool cancel = n == 5 && (mode == "pending" || mode == "reset");
        if (cancel) CHECK(!V5Close(&marker) && !marker && References(a) > 1);
        OK(engine->Signal(completion, submission));
        Commands(device).Run(engine.Get());
        if (cancel) break;
        if (n == 5 && mode == "private") {
            ComPtr<ID3D12Fence> gate;
            OK(device->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&gate)));
            CHECK(FixtureDelay(gate.Get()) && V5Retired(&id) == 0);
            CHECK(!V5Close(&marker) && !marker && References(a) > 1);
            OK(gate->Signal(1));
            while (!marker) { CHECK(!V5Close(&marker)); Sleep(1); }
            break;
        }
        int status;
        while ((status = V5Retired(&id)) == 0) Sleep(1);
        CHECK(status == 1);
        while ((status = FixtureRead(&id)) == 0) Sleep(1);
        if (mode == "swapped" && n == 5) { CHECK(status == -3); break; }
        CHECK(status == 1 && References(a) == 2 && References(b) == 2);
    }
    if (!marker) CHECK(!V5Close(&marker) && marker);
    if (mode == "marker") {
        marker(0);
        CHECK(notify && !unregistered && !V5Close(&marker) && !marker && References(a) > 1);
        UnityPluginUnload();
        return 0;
    }
    thread.Issue(marker);
    CHECK(V5Close(&marker) == 1 && !marker && !notify && unregistered == 1 && References(a) == 1);
    while (!FixtureDrain()) Sleep(1);
    std::puts(FixtureReport());
    UnityPluginUnload();
}
#endif
