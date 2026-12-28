#include "D3D12Warp.h"
#include "../../src/D3D12HiddenAreaDepth.h"
#include <d3d12sdklayers.h>
#include <limits>
#ifdef UGEVR_TEST_PLUGIN
#include "../../src/UnityD3D12Plugin.h"
#include <IUnityGraphicsD3D12.h>
#endif

namespace {
constexpr auto depthWrite = D3D12_RESOURCE_STATE_DEPTH_WRITE;
constexpr auto copySource = D3D12_RESOURCE_STATE_COPY_SOURCE;
constexpr auto rgba = DXGI_FORMAT_R32G32B32A32_FLOAT;
constexpr auto typeless = DXGI_FORMAT_R8G8B8A8_TYPELESS;
constexpr auto linear = DXGI_FORMAT_R8G8B8A8_UNORM;

struct Warp : Commands {
    ID3D12Device* device;
    ComPtr<ID3D12CommandQueue> queue;
    uint64_t next = 1;
    explicit Warp(ID3D12Device* owner) : Commands(owner), device(owner), queue(Queue(owner)) {}

    void Submit() {
        OK(list->Close());
        ID3D12CommandList* commands[] = {list.Get()};
        queue->ExecuteCommandLists(1, commands);
        OK(queue->Signal(fence.Get(), next));
        const auto start = GetTickCount64();
        while (fence->GetCompletedValue() < next) {
            CHECK(GetTickCount64() - start < 10000);
            Sleep(1);
        }
        CHECK(fence->GetCompletedValue() == next);
        ++next;
        OK(allocator->Reset());
        OK(list->Reset(allocator.Get(), nullptr));
    }

    Resource Image(UINT w, UINT h, DXGI_FORMAT format, D3D12_RESOURCE_STATES state = rt, UINT samples = 1) {
        D3D12_HEAP_PROPERTIES heap{};
        heap.Type = D3D12_HEAP_TYPE_DEFAULT;
        D3D12_RESOURCE_DESC desc{};
        desc.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D;
        desc.Width = w;
        desc.Height = h;
        desc.DepthOrArraySize = desc.MipLevels = 1;
        desc.Format = format;
        desc.SampleDesc.Count = samples;
        desc.Flags = state == depthWrite ? D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL : D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
        Resource texture;
        D3D12_CLEAR_VALUE clear{};
        clear.Format = DXGI_FORMAT_D32_FLOAT;
        clear.DepthStencil.Depth = .5f;
        const bool clearDepth = state == depthWrite && samples == 1;
        OK(device->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &desc, state,
                                           clearDepth ? &clear : nullptr, IID_PPV_ARGS(&texture)));
        return texture;
    }

    void ClearDepth(ID3D12Resource* depth) {
        ComPtr<ID3D12DescriptorHeap> views;
        D3D12_DESCRIPTOR_HEAP_DESC heap{D3D12_DESCRIPTOR_HEAP_TYPE_DSV, 1, D3D12_DESCRIPTOR_HEAP_FLAG_NONE, 0};
        OK(device->CreateDescriptorHeap(&heap, IID_PPV_ARGS(&views)));
        const auto handle = views->GetCPUDescriptorHandleForHeapStart();
        D3D12_DEPTH_STENCIL_VIEW_DESC view{};
        view.Format = DXGI_FORMAT_D32_FLOAT;
        view.ViewDimension = D3D12_DSV_DIMENSION_TEXTURE2D;
        device->CreateDepthStencilView(depth, &view, handle);
        list->ClearDepthStencilView(handle, D3D12_CLEAR_FLAG_DEPTH, 0.5f, 0, 0, nullptr);
    }

    void Pattern(ID3D12Resource* texture) {
        D3D12_HEAP_PROPERTIES heap{};
        heap.Type = D3D12_HEAP_TYPE_UPLOAD;
        D3D12_RESOURCE_DESC d{};
        d.Dimension = D3D12_RESOURCE_DIMENSION_BUFFER;
        d.Layout = D3D12_TEXTURE_LAYOUT_ROW_MAJOR;
        d.Width = 256 * 256 * 4;
        d.Height = d.DepthOrArraySize = d.MipLevels = 1;
        d.SampleDesc.Count = 1;
        Resource upload;
        OK(device->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &d, D3D12_RESOURCE_STATE_GENERIC_READ,
                                           nullptr, IID_PPV_ARGS(&upload)));
        void* data{};
        D3D12_RANGE noRead{};
        OK(upload->Map(0, &noRead, &data));
        // Leave headroom for CAS on both sides of a high contrast edge.
        for (UINT y = 0; y < 256; ++y) for (UINT x = 0; x < 256; ++x)
            static_cast<UINT*>(data)[y * 256 + x] = ((x ^ y) & 128) ? 0xffccccccu : 0x00333333u;
        upload->Unmap(0, nullptr);
        D3D12_TEXTURE_COPY_LOCATION from{}, to{};
        from.pResource = upload.Get();
        from.Type = D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT;
        from.PlacedFootprint.Footprint = {linear, 256, 256, 1, 1024};
        to.pResource = texture;
        to.Type = D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;
        D3D12_RESOURCE_BARRIER barrier{};
        barrier.Transition = {texture, 0, rt, D3D12_RESOURCE_STATE_COPY_DEST};
        list->ResourceBarrier(1, &barrier);
        list->CopyTextureRegion(&to, 0, 0, 0, &from, nullptr);
        barrier.Transition = {texture, 0, D3D12_RESOURCE_STATE_COPY_DEST, rt};
        list->ResourceBarrier(1, &barrier);
        Submit();
    }

    template<class T>
    std::vector<T> Read(ID3D12Resource* image, D3D12_RESOURCE_STATES state) {
        const auto d = image->GetDesc();
        D3D12_TEXTURE_COPY_LOCATION dst{}, src{};
        dst.Type = D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT;
        UINT64 bytes{}, row{};
        device->GetCopyableFootprints(&d, 0, 1, 0, &dst.PlacedFootprint, nullptr, &row, &bytes);
        D3D12_RESOURCE_DESC buffer{};
        buffer.Dimension = D3D12_RESOURCE_DIMENSION_BUFFER;
        buffer.Layout = D3D12_TEXTURE_LAYOUT_ROW_MAJOR;
        buffer.Width = bytes;
        buffer.Height = buffer.DepthOrArraySize = buffer.MipLevels = 1;
        buffer.SampleDesc.Count = 1;
        D3D12_HEAP_PROPERTIES heap{};
        heap.Type = D3D12_HEAP_TYPE_READBACK;
        Resource staging;
        OK(device->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &buffer,
            D3D12_RESOURCE_STATE_COPY_DEST, nullptr, IID_PPV_ARGS(&staging)));
        dst.pResource = staging.Get();
        src.pResource = image;
        src.Type = D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;
        D3D12_RESOURCE_BARRIER barrier{};
        barrier.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
        barrier.Transition = {image, 0, state, copySource};
        if (state != copySource) list->ResourceBarrier(1, &barrier);
        list->CopyTextureRegion(&dst, 0, 0, 0, &src, nullptr);
        barrier.Transition = {image, 0, copySource, state};
        if (state != copySource) list->ResourceBarrier(1, &barrier);
        Submit();
        void* data{};
        OK(staging->Map(0, nullptr, &data));
        std::vector<T> output(row * d.Height / sizeof(T));
        for (UINT y = 0; y < d.Height; ++y)
            std::memcpy(output.data() + y * row / sizeof(T),
                        static_cast<BYTE*>(data) + y * dst.PlacedFootprint.Footprint.RowPitch, row);
        const D3D12_RANGE noWrite{};
        staging->Unmap(0, &noWrite);
        return output;
    }
};

#ifdef UGEVR_TEST_PLUGIN
void CheckPlugin(Warp& w) {
    static Warp* active;
    static IUnityGraphics graphics{};
    static IUnityGraphicsD3D12v7 api{};
    static IUnityGraphicsDeviceEventCallback notify;
    active = &w;
    IUnityInterfaces registry{};
    registry.GetInterface = [](UnityInterfaceGUID id) -> IUnityInterface* {
        if (id == GetUnityInterfaceGUID<IUnityGraphics>()) return &graphics;
        if (id == GetUnityInterfaceGUID<IUnityGraphicsD3D12v7>()) return &api;
        return nullptr;
    };
    graphics.GetRenderer = [] { return kUnityGfxRendererD3D12; };
    graphics.ReserveEventIDRange = [](int count) { CHECK(count == 2); return 120; };
    graphics.RegisterDeviceEventCallback = [](IUnityGraphicsDeviceEventCallback cb) { notify = cb; };
    graphics.UnregisterDeviceEventCallback = [](IUnityGraphicsDeviceEventCallback cb) { CHECK(notify == cb); notify = nullptr; };
    api.GetDevice = [] { return active->device; };
    api.GetCommandQueue = [] { return active->queue.Get(); };
    api.GetFrameFence = [] { return active->fence.Get(); };
    api.GetNextFrameFenceValue = [] { return active->next; };
    api.CommandRecordingState = [](UnityGraphicsD3D12RecordingState* state) {
        state->commandList = active->list.Get();
        return true;
    };
    api.ConfigureEvent = [](int id, const UnityD3D12PluginEventConfig* config) {
        CHECK(id == 120 || (id == 121 && config->graphicsQueueAccess == kUnityD3D12GraphicsQueueAccess_DontCare &&
            config->flags == kUnityD3D12EventConfigFlag_ModifiesCommandBuffersState));
    };
    const auto deliver = [](RenderRequest r) {
        CHECK(r.callback && r.token && r.eventId == 121);
        r.callback(r.eventId, r.token);
    };
    CHECK(!UgevrD3D12CasIsAvailable());
    UnityPluginLoad(&registry);
    CHECK(notify && UgevrD3D12CasIsAvailable());
    auto depth = w.Image(64, 64, DXGI_FORMAT_R32_TYPELESS, depthWrite);
    const float triangle[]{-1, 1, 0, 1, -1, 0};
    CHECK(!UgevrD3D12HamUpload(0, triangle, 2, 1));
    CHECK(UgevrD3D12HamUpload(0, triangle, 3, 1));
    CHECK(!UgevrD3D12HamQueue(1, depth.Get(), false).callback);
    auto stale = UgevrD3D12HamQueue(0, depth.Get(), false);
    CHECK(stale.callback && !UgevrD3D12Drain(false));
    UgevrD3D12HamClear();
    deliver(stale);
    CHECK(UgevrD3D12Drain(false));
    auto a = w.Image(256, 256, typeless), b = w.Image(256, 256, typeless);
    auto left = w.Image(512, 512, rgba, copySource), right = w.Image(512, 512, rgba, copySource);
    w.Pattern(a.Get());
    w.Pattern(b.Get());
    Stereo pair{{a.Get(), rt}, {b.Get(), rt}, {left.Get(), copySource}, {right.Get(), copySource}};
    const auto refs = References(a.Get());
    auto cancel = UgevrD3D12CasQueuePair(&pair, .8f, 0, 1);
    CHECK(cancel.callback && References(a.Get()) > refs && UgevrD3D12CancelPass(cancel.token));
    deliver(cancel);
    CHECK(References(a.Get()) == refs && UgevrD3D12Drain(false));
    // Reserve both eye descriptors up front, even before Unity delivers the callbacks.
    RenderRequest pending[16]{};
    for (auto& request : pending) {
        request = UgevrD3D12CasQueuePair(&pair, .8f, 0, 1);
        CHECK(request.callback);
    }
    CHECK(!UgevrD3D12CasQueuePair(&pair, .8f, 0, 1).callback);
    for (const auto& request : pending) CHECK(UgevrD3D12CancelPass(request.token));
    CHECK(References(a.Get()) == refs && UgevrD3D12Drain(false));
    w.ClearDepth(depth.Get());
    CHECK(UgevrD3D12HamUpload(0, triangle, 3, 2));
    deliver(UgevrD3D12HamQueue(0, depth.Get(), true));
    auto cas = UgevrD3D12CasQueuePair(&pair, .8f, 0, 1);
    deliver(cas);
    deliver(cas);
    CHECK(!UgevrD3D12Drain(false));
    stale = UgevrD3D12CasQueuePair(&pair, 0, 1, 0);
    notify(kUnityGfxDeviceEventBeforeReset);
    notify(kUnityGfxDeviceEventAfterReset);
    deliver(stale);
    CHECK(!UgevrD3D12CasIsAvailable() && !UgevrD3D12Drain(false));
    auto mask = w.Read<float>(depth.Get(), depthWrite);
    CHECK(mask[0] == 1 && mask[32 * 64 + 32] == .5f);
    CHECK(UgevrD3D12Drain(false) && References(a.Get()) == refs && UgevrD3D12CasIsAvailable());
    CHECK(std::abs(w.Read<float>(left.Get(), copySource)[0] - .2f) < .001f);
    CHECK(std::abs(w.Read<float>(right.Get(), copySource)[0] - .0331f) < .001f);
    CHECK(!UgevrD3D12HamQueue(0, depth.Get(), true).callback);
    CHECK(UgevrD3D12Drain(true));
    UnityPluginUnload();
    CHECK(!notify && !UgevrD3D12CasIsAvailable());
    std::puts("Unity HAM and stereo CAS callbacks passed cancellation, stale delivery, reset and fence retirement");
}
#else
void CheckDepth(Warp& w) {
    D3D12HiddenAreaDepth ham(w.device, w.fence.Get());
    auto depth = w.Image(64, 64, DXGI_FORMAT_R32_TYPELESS, depthWrite);
    auto other = w.Image(64, 64, DXGI_FORMAT_D32_FLOAT, depthWrite);
    ugevr::HiddenAreaMesh mesh;
    mesh.Reset();
    mesh.xy = {-1, 1, 0, 1, -1, 0};
    CHECK(!ham.Upload(2, mesh) && ham.Upload(0, mesh));
    CHECK(!ham.Record(w.list.Get(), 1, depth.Get(), false, w.next));
    CHECK(!ham.Record(w.list.Get(), 0, depth.Get(), true, 0));
    w.ClearDepth(depth.Get());
    CHECK(ham.Record(w.list.Get(), 0, depth.Get(), true, w.next));
    CHECK(!ham.Drained());
    mesh.Reset();
    mesh.xy = {1, -1, 0, -1, 1, 0};
    CHECK(ham.Upload(0, mesh));
    w.ClearDepth(other.Get());
    CHECK(ham.Record(w.list.Get(), 0, other.Get(), false, w.next));
    ham.Clear();
    CHECK(!ham.Drained() && !ham.Record(w.list.Get(), 0, other.Get(), true, w.next));
    auto a = w.Read<float>(depth.Get(), depthWrite);
    auto b = w.Read<float>(other.Get(), depthWrite);
    CHECK(ham.Drained());
    CHECK(a[4 * 64 + 4] == 1 && a[32 * 64 + 32] == .5f && a[60 * 64 + 60] == .5f);
    CHECK(b[4 * 64 + 4] == .5f && b[32 * 64 + 32] == .5f && b[60 * 64 + 60] == 0);
    auto msaa = w.Image(64, 64, DXGI_FORMAT_D24_UNORM_S8_UINT, depthWrite, 4);
    CHECK(ham.Upload(1, mesh) && ham.Record(w.list.Get(), 1, msaa.Get(), true, w.next));
    w.Submit();
    CHECK(ham.Drained());
    mesh.xy[0] = std::numeric_limits<float>::infinity();
    CHECK(!ham.Upload(1, mesh));
    mesh.xy.pop_back();
    CHECK(!ham.Upload(1, mesh));
    mesh.xy.resize(2 * (ugevr::HiddenAreaMesh::Limit + 3));
    CHECK(!ham.Upload(1, mesh));
    std::puts("HAM passed both depth conventions, untouched center, MSAA, retirement and re-upload");
}

ULONG Refs(IUnknown* object) {
    object->AddRef();
    return object->Release();
}

void CheckCas(Warp& w) {
    D3D12SpatialUpscaler cas(w.device, w.fence.Get());
    CHECK(cas.Initialize());
    auto source = w.Image(256, 256, typeless);
    auto target = w.Image(512, 512, rgba, copySource);
    auto color = w.Image(513, 317, typeless, copySource);
    auto invalid = w.Image(256, 256, DXGI_FORMAT_R32_FLOAT);
    auto msaa = w.Image(64, 64, linear, rt, 4);
    Texture src{source.Get(), rt}, dst{target.Get(), copySource};
    auto* list = w.list.Get();
    CHECK(!cas.RecordUpscale(nullptr, src, dst, 0, 0, w.next));
    CHECK(!cas.RecordUpscale(list, {}, dst, 0, 0, w.next));
    CHECK(!cas.RecordUpscale(list, src, src, 0, 0, w.next));
    CHECK(!cas.RecordUpscale(list, src, dst, 0, 0, w.next - 1));
    CHECK(!cas.RecordUpscale(list, src, dst, 0, 4, w.next));
    CHECK(!cas.RecordUpscale(list, {invalid.Get(), rt}, dst, 0, 0, w.next));
    CHECK(!cas.RecordUpscale(list, {msaa.Get(), rt}, dst, 0, 0, w.next));
    CHECK(!cas.RecordUpscale(list, {source.Get(), depthWrite}, dst, 0, 0, w.next));
    CHECK(!cas.RecordPair(list, {src, src, dst, dst}, 0, 0, 0, w.next));
    w.Pattern(source.Get());
    const auto filter = [&](float amount, UINT flags) {
        CHECK(cas.RecordUpscale(list, src, dst, amount, flags, w.next));
        CHECK(!cas.Drained());
        auto image = w.Read<float>(target.Get(), copySource);
        CHECK(cas.Drained());
        for (float value : image) CHECK(std::isfinite(value));
        return image;
    };
    auto smooth = filter(0, 0), sharp = filter(.8f, 0);
    const UINT edge = (64 * 512 + 255) * 4;
    CHECK(std::abs(smooth[edge] - .35f) < .001f && std::abs(smooth[edge + 4] - .65f) < .001f);
    CHECK(sharp[edge + 3] == .25f && sharp[edge + 7] == .75f);
    const float before = smooth[edge + 4] - smooth[edge], after = sharp[edge + 4] - sharp[edge];
    CHECK(after > before + .02f);
    CHECK(filter(-1, 0) == smooth && filter(2, 0) == filter(1, 0));
    auto decoded = filter(0, 1);
    CHECK(std::abs(decoded[0] - .0331f) < .001f);
    CHECK(cas.RecordUpscale(list, src, {color.Get(), copySource}, 0, 3, w.next));
    auto encoded = w.Read<BYTE>(color.Get(), copySource);
    CHECK(std::abs(encoded[0] - 51) <= 1 && std::abs(encoded[4 * 512] - 204) <= 1);
    CHECK(cas.Drained());
    const auto sourceRefs = Refs(source.Get()), targetRefs = Refs(target.Get()), deviceRefs = Refs(w.device);
    for (int frame = 0; frame < 100; ++frame) {
        CHECK(cas.RecordUpscale(list, src, dst, .8f, 0, w.next));
        w.Submit();
        CHECK(cas.Drained());
        CHECK(Refs(source.Get()) == sourceRefs && Refs(target.Get()) == targetRefs);
    }
    CHECK(Refs(w.device) == deviceRefs);
    CHECK(w.Read<float>(target.Get(), copySource) == sharp);
    // Reuse only after the signal, even for many draws on one recording list.
    Texture odd{color.Get(), copySource};
    for (UINT i = 0; i < 32; ++i) CHECK(cas.RecordUpscale(list, src, odd, 0, i & 3, w.next));
    CHECK(!cas.RecordUpscale(list, src, odd, 0, 0, w.next));
    w.Submit();
    CHECK(cas.Drained() && cas.RecordUpscale(list, src, odd, 0, 3, w.next));
    w.Submit();
    CHECK(cas.Drained());
    std::printf("CAS 256x256 -> 512x512 edge contrast %.4f -> %.4f, finite, sRGB, 100 stable frames\n", before, after);
}
#endif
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
    {
        Warp w(device.Get());
#ifdef UGEVR_TEST_PLUGIN
        CheckPlugin(w);
#else
        CheckDepth(w);
        CheckCas(w);
#endif
        OK(w.list->Close());
    }
    UINT failures = 0;
    for (UINT64 i = 0; i < messages->GetNumStoredMessages(); ++i) {
        SIZE_T size{};
        OK(messages->GetMessage(i, nullptr, &size));
        std::vector<BYTE> bytes(size);
        auto* msg = reinterpret_cast<D3D12_MESSAGE*>(bytes.data());
        OK(messages->GetMessage(i, msg, &size));
        if (msg->Severity > D3D12_MESSAGE_SEVERITY_WARNING) continue;
        if (++failures <= 10) std::fprintf(stderr, "%s\n", msg->pDescription);
    }
    CHECK(!failures && !messages->GetNumMessagesDiscardedByMessageCountLimit());
    std::puts("D3D12 WARP Debug Layer passed with zero warnings or errors");
}
