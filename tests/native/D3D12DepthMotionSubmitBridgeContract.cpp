#include "../../src/D3D12DepthMotionSubmitBridge.h"
#include <cstdio>
#include <cstdlib>
#include <dxgi1_4.h>
#include <vector>
#include <wrl/client.h>

using Microsoft::WRL::ComPtr;
using namespace ugevr::d3d12;
using namespace ugevr::openxr;
using namespace ugevr::depth;

namespace {

void Check(bool cond, const char* msg) {
    if (!cond) {
        std::fprintf(stderr, "FAIL: %s\n", msg);
        std::exit(1);
    }
}

struct MockXrRuntime {
    XrSession session = reinterpret_cast<XrSession>(0x1001);
    XrSpace space = reinterpret_cast<XrSpace>(0x2001);
    XrSwapchain colorSwapchain = reinterpret_cast<XrSwapchain>(0x3001);
    XrSwapchain depthSwapchain = reinterpret_cast<XrSwapchain>(0x3002);
    XrSwapchain motionSwapchain = reinterpret_cast<XrSwapchain>(0x3003);

    XrSwapchainImageD3D12KHR colorImage{XR_TYPE_SWAPCHAIN_IMAGE_D3D12_KHR};
    XrSwapchainImageD3D12KHR depthImage{XR_TYPE_SWAPCHAIN_IMAGE_D3D12_KHR};
    XrSwapchainImageD3D12KHR motionImage{XR_TYPE_SWAPCHAIN_IMAGE_D3D12_KHR};

    int64_t nextDisplayTime = 1000000;
    int depthAcquires = 0;
    int depthReleases = 0;
    int motionAcquires = 0;
    int motionReleases = 0;

    bool lastEndHadDepth = false;
    bool lastEndHadSpaceWarp = false;
    float lastNearZ = 0.0f;
    float lastFarZ = 0.0f;
    XrSwapchain lastDepthSwapchain = XR_NULL_HANDLE;
    XrSwapchain lastMotionSwapchain = XR_NULL_HANDLE;
};

MockXrRuntime* g_xr = nullptr;

XrResult XRAPI_CALL MockEnumerate(XrSwapchain sc, uint32_t cap, uint32_t* count, XrSwapchainImageBaseHeader* imgs) {
    *count = 1;
    if (cap == 0) return XR_SUCCESS;
    auto* out = reinterpret_cast<XrSwapchainImageD3D12KHR*>(imgs);
    if (sc == g_xr->colorSwapchain) out[0] = g_xr->colorImage;
    else if (sc == g_xr->depthSwapchain) out[0] = g_xr->depthImage;
    else if (sc == g_xr->motionSwapchain) out[0] = g_xr->motionImage;
    else return XR_ERROR_HANDLE_INVALID;
    return XR_SUCCESS;
}

XrResult XRAPI_CALL MockWaitFrame(XrSession, const XrFrameWaitInfo*, XrFrameState* state) {
    state->predictedDisplayTime = g_xr->nextDisplayTime;
    state->predictedDisplayPeriod = 11111111;
    state->shouldRender = XR_TRUE;
    return XR_SUCCESS;
}

XrResult XRAPI_CALL MockBeginFrame(XrSession, const XrFrameBeginInfo*) { return XR_SUCCESS; }

XrResult XRAPI_CALL MockLocateViews(XrSession, const XrViewLocateInfo*, XrViewState* state, uint32_t cap, uint32_t* count, XrView* views) {
    *count = 2;
    state->viewStateFlags = XR_VIEW_STATE_ORIENTATION_VALID_BIT | XR_VIEW_STATE_POSITION_VALID_BIT |
                            XR_VIEW_STATE_POSITION_TRACKED_BIT;
    for (uint32_t i = 0; i < cap && i < 2; ++i) {
        views[i] = {XR_TYPE_VIEW};
        views[i].pose.orientation = {0.0f, 0.0f, 0.0f, 1.0f};
        views[i].pose.position = {i == 0 ? -0.032f : 0.032f, 0.0f, 0.0f};
        views[i].fov = {-0.7f, 0.7f, 0.7f, -0.7f};
    }
    return XR_SUCCESS;
}

XrResult XRAPI_CALL MockAcquire(XrSwapchain sc, const XrSwapchainImageAcquireInfo*, uint32_t* idx) {
    *idx = 0;
    if (sc == g_xr->depthSwapchain) g_xr->depthAcquires++;
    else if (sc == g_xr->motionSwapchain) g_xr->motionAcquires++;
    return XR_SUCCESS;
}

XrResult XRAPI_CALL MockWaitImage(XrSwapchain, const XrSwapchainImageWaitInfo*) { return XR_SUCCESS; }

XrResult XRAPI_CALL MockRelease(XrSwapchain sc, const XrSwapchainImageReleaseInfo*) {
    if (sc == g_xr->depthSwapchain) g_xr->depthReleases++;
    else if (sc == g_xr->motionSwapchain) g_xr->motionReleases++;
    return XR_SUCCESS;
}

XrResult XRAPI_CALL MockEndFrame(XrSession, const XrFrameEndInfo* info) {
    g_xr->lastEndHadDepth = false;
    g_xr->lastEndHadSpaceWarp = false;
    g_xr->lastNearZ = 0.0f;
    g_xr->lastFarZ = 0.0f;
    g_xr->lastDepthSwapchain = XR_NULL_HANDLE;
    g_xr->lastMotionSwapchain = XR_NULL_HANDLE;

    if (info->layerCount == 1 && info->layers[0]->type == XR_TYPE_COMPOSITION_LAYER_PROJECTION) {
        auto* proj = reinterpret_cast<const XrCompositionLayerProjection*>(info->layers[0]);
        int depthCount = 0;
        int swCount = 0;
        for (uint32_t i = 0; i < proj->viewCount; ++i) {
            const auto* node = reinterpret_cast<const XrBaseInStructure*>(proj->views[i].next);
            while (node) {
                if (node->type == XR_TYPE_COMPOSITION_LAYER_DEPTH_INFO_KHR) {
                    auto* d = reinterpret_cast<const XrCompositionLayerDepthInfoKHR*>(node);
                    g_xr->lastNearZ = d->nearZ;
                    g_xr->lastFarZ = d->farZ;
                    g_xr->lastDepthSwapchain = d->subImage.swapchain;
                    depthCount++;
                } else if (node->type == XR_TYPE_COMPOSITION_LAYER_SPACE_WARP_INFO_FB) {
                    auto* sw = reinterpret_cast<const XrCompositionLayerSpaceWarpInfoFB*>(node);
                    g_xr->lastMotionSwapchain = sw->motionVectorSubImage.swapchain;
                    swCount++;
                }
                node = node->next;
            }
        }
        g_xr->lastEndHadDepth = (depthCount == 2);
        g_xr->lastEndHadSpaceWarp = (swCount == 2);
    }
    return XR_SUCCESS;
}

ComPtr<ID3D12Resource> CreateTex2D(
    ID3D12Device* dev,
    UINT w,
    UINT h,
    UINT arraySize,
    DXGI_FORMAT fmt,
    D3D12_RESOURCE_FLAGS flags,
    D3D12_RESOURCE_STATES initialState) {
    D3D12_HEAP_PROPERTIES heap{};
    heap.Type = D3D12_HEAP_TYPE_DEFAULT;
    D3D12_RESOURCE_DESC desc{};
    desc.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D;
    desc.Width = w;
    desc.Height = h;
    desc.DepthOrArraySize = static_cast<UINT16>(arraySize);
    desc.MipLevels = 1;
    desc.Format = fmt;
    desc.SampleDesc = {1, 0};
    desc.Flags = flags;
    ComPtr<ID3D12Resource> res;
    Check(SUCCEEDED(dev->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &desc, initialState, nullptr, IID_PPV_ARGS(&res))),
          "CreateCommittedResource");
    return res;
}

void WaitQueueIdle(ID3D12Device* dev, ID3D12CommandQueue* queue, ID3D12Fence* fence, uint64_t& fenceVal) {
    HANDLE evt = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    Check(evt != nullptr, "CreateEventW");
    const uint64_t target = ++fenceVal;
    Check(SUCCEEDED(queue->Signal(fence, target)), "Queue->Signal");
    if (fence->GetCompletedValue() < target) {
        Check(SUCCEEDED(fence->SetEventOnCompletion(target, evt)), "SetEventOnCompletion");
        WaitForSingleObject(evt, 5000);
    }
    CloseHandle(evt);
    (void)dev;
}

struct BridgedSource final : D3D12StereoSource {
    D3D12Eyes eyes;
    const D3D12DepthMotionSubmitBridge* bridge = nullptr;
    D3D12Eyes Render(const Frame&, const std::array<XrView, 2>&) noexcept override { return eyes; }
    bool FillProjectionExtensions(const Frame& frame, D3D12ProjectionExtensions& out) noexcept override {
        return bridge && bridge->Enabled() && bridge->FillProjectionExtensions(frame, out);
    }
};

// Proxy ID3D12CommandQueue that forwards ExecuteCommandLists to the real WARP queue
// but fails Signal() to verify allocator + resource quarantine on fence-signal failure.
class FailingSignalQueue final : public ID3D12CommandQueue {
public:
    explicit FailingSignalQueue(ID3D12CommandQueue* inner) : inner_(inner) {}
    int executeCalls = 0;

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppv) override { return inner_->QueryInterface(riid, ppv); }
    ULONG STDMETHODCALLTYPE AddRef() override { return ++refs_; }
    ULONG STDMETHODCALLTYPE Release() override { return --refs_; }
    HRESULT STDMETHODCALLTYPE GetPrivateData(REFGUID g, UINT* s, void* d) override { return inner_->GetPrivateData(g, s, d); }
    HRESULT STDMETHODCALLTYPE SetPrivateData(REFGUID g, UINT s, const void* d) override { return inner_->SetPrivateData(g, s, d); }
    HRESULT STDMETHODCALLTYPE SetPrivateDataInterface(REFGUID g, const IUnknown* d) override { return inner_->SetPrivateDataInterface(g, d); }
    HRESULT STDMETHODCALLTYPE SetName(LPCWSTR n) override { return inner_->SetName(n); }
    HRESULT STDMETHODCALLTYPE GetDevice(REFIID riid, void** ppv) override { return inner_->GetDevice(riid, ppv); }
    void STDMETHODCALLTYPE UpdateTileMappings(ID3D12Resource* a, UINT b, const D3D12_TILED_RESOURCE_COORDINATE* c, const D3D12_TILE_REGION_SIZE* d, ID3D12Heap* e, UINT f, const D3D12_TILE_RANGE_FLAGS* g, const UINT* h, const UINT* i, D3D12_TILE_MAPPING_FLAGS j) override {
        inner_->UpdateTileMappings(a, b, c, d, e, f, g, h, i, j);
    }
    void STDMETHODCALLTYPE CopyTileMappings(ID3D12Resource* a, const D3D12_TILED_RESOURCE_COORDINATE* b, ID3D12Resource* c, const D3D12_TILED_RESOURCE_COORDINATE* d, const D3D12_TILE_REGION_SIZE* e, D3D12_TILE_MAPPING_FLAGS f) override {
        inner_->CopyTileMappings(a, b, c, d, e, f);
    }
    void STDMETHODCALLTYPE ExecuteCommandLists(UINT n, ID3D12CommandList* const* lists) override {
        executeCalls++;
        inner_->ExecuteCommandLists(n, lists);
    }
    void STDMETHODCALLTYPE SetMarker(UINT m, const void* d, UINT s) override { inner_->SetMarker(m, d, s); }
    void STDMETHODCALLTYPE BeginEvent(UINT m, const void* d, UINT s) override { inner_->BeginEvent(m, d, s); }
    void STDMETHODCALLTYPE EndEvent() override { inner_->EndEvent(); }
    HRESULT STDMETHODCALLTYPE Signal(ID3D12Fence*, UINT64) override { return E_FAIL; }
    HRESULT STDMETHODCALLTYPE Wait(ID3D12Fence* f, UINT64 v) override { return inner_->Wait(f, v); }
    HRESULT STDMETHODCALLTYPE GetTimestampFrequency(UINT64* f) override { return inner_->GetTimestampFrequency(f); }
    HRESULT STDMETHODCALLTYPE GetClockCalibration(UINT64* g, UINT64* c) override { return inner_->GetClockCalibration(g, c); }
    D3D12_COMMAND_QUEUE_DESC STDMETHODCALLTYPE GetDesc() override { return inner_->GetDesc(); }

private:
    ID3D12CommandQueue* inner_;
    ULONG refs_ = 1;
};

class CountingForwardingQueue final : public ID3D12CommandQueue {
public:
    explicit CountingForwardingQueue(ID3D12CommandQueue* inner) : inner_(inner) {}
    int executeCalls = 0;
    int waitCalls = 0;
    int signalCalls = 0;

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppv) override { return inner_->QueryInterface(riid, ppv); }
    ULONG STDMETHODCALLTYPE AddRef() override { return ++refs_; }
    ULONG STDMETHODCALLTYPE Release() override { return --refs_; }
    HRESULT STDMETHODCALLTYPE GetPrivateData(REFGUID g, UINT* s, void* d) override { return inner_->GetPrivateData(g, s, d); }
    HRESULT STDMETHODCALLTYPE SetPrivateData(REFGUID g, UINT s, const void* d) override { return inner_->SetPrivateData(g, s, d); }
    HRESULT STDMETHODCALLTYPE SetPrivateDataInterface(REFGUID g, const IUnknown* d) override { return inner_->SetPrivateDataInterface(g, d); }
    HRESULT STDMETHODCALLTYPE SetName(LPCWSTR n) override { return inner_->SetName(n); }
    HRESULT STDMETHODCALLTYPE GetDevice(REFIID riid, void** ppv) override { return inner_->GetDevice(riid, ppv); }
    void STDMETHODCALLTYPE UpdateTileMappings(ID3D12Resource* a, UINT b, const D3D12_TILED_RESOURCE_COORDINATE* c, const D3D12_TILE_REGION_SIZE* d, ID3D12Heap* e, UINT f, const D3D12_TILE_RANGE_FLAGS* g, const UINT* h, const UINT* i, D3D12_TILE_MAPPING_FLAGS j) override {
        inner_->UpdateTileMappings(a, b, c, d, e, f, g, h, i, j);
    }
    void STDMETHODCALLTYPE CopyTileMappings(ID3D12Resource* a, const D3D12_TILED_RESOURCE_COORDINATE* b, ID3D12Resource* c, const D3D12_TILED_RESOURCE_COORDINATE* d, const D3D12_TILE_REGION_SIZE* e, D3D12_TILE_MAPPING_FLAGS f) override {
        inner_->CopyTileMappings(a, b, c, d, e, f);
    }
    void STDMETHODCALLTYPE ExecuteCommandLists(UINT n, ID3D12CommandList* const* lists) override {
        executeCalls++;
        inner_->ExecuteCommandLists(n, lists);
    }
    void STDMETHODCALLTYPE SetMarker(UINT m, const void* d, UINT s) override { inner_->SetMarker(m, d, s); }
    void STDMETHODCALLTYPE BeginEvent(UINT m, const void* d, UINT s) override { inner_->BeginEvent(m, d, s); }
    void STDMETHODCALLTYPE EndEvent() override { inner_->EndEvent(); }
    HRESULT STDMETHODCALLTYPE Signal(ID3D12Fence* f, UINT64 v) override {
        signalCalls++;
        return inner_->Signal(f, v);
    }
    HRESULT STDMETHODCALLTYPE Wait(ID3D12Fence* f, UINT64 v) override {
        waitCalls++;
        return inner_->Wait(f, v);
    }
    HRESULT STDMETHODCALLTYPE GetTimestampFrequency(UINT64* f) override { return inner_->GetTimestampFrequency(f); }
    HRESULT STDMETHODCALLTYPE GetClockCalibration(UINT64* g, UINT64* c) override { return inner_->GetClockCalibration(g, c); }
    D3D12_COMMAND_QUEUE_DESC STDMETHODCALLTYPE GetDesc() override { return inner_->GetDesc(); }

private:
    ID3D12CommandQueue* inner_;
    ULONG refs_ = 1;
};

} // namespace

int main() {
    // 1. Default env var resolves to OFF (fail-closed).
    _putenv_s("UGEVR_D3D12_DEPTH_CAPTURE_SUBMIT", "");
    Check(!ResolveDepthMotionSubmitEnabledFromEnv(), "Env var defaults to OFF");
    _putenv_s("UGEVR_D3D12_DEPTH_CAPTURE_SUBMIT", "1");
    Check(ResolveDepthMotionSubmitEnabledFromEnv(), "Env var activates on =1");
    _putenv_s("UGEVR_D3D12_DEPTH_CAPTURE_SUBMIT", "0");
    Check(!ResolveDepthMotionSubmitEnabledFromEnv(), "Env var rejects =0");

    // Create real D3D12 WARP device & direct queue.
    ComPtr<IDXGIFactory4> factory;
    Check(SUCCEEDED(CreateDXGIFactory1(IID_PPV_ARGS(&factory))), "CreateDXGIFactory1");
    ComPtr<IDXGIAdapter> warp;
    Check(SUCCEEDED(factory->EnumWarpAdapter(IID_PPV_ARGS(&warp))), "EnumWarpAdapter");
    ComPtr<ID3D12Device> device;
    Check(SUCCEEDED(D3D12CreateDevice(warp.Get(), D3D_FEATURE_LEVEL_11_0, IID_PPV_ARGS(&device))), "D3D12CreateDevice WARP");

    D3D12_COMMAND_QUEUE_DESC qd{};
    qd.Type = D3D12_COMMAND_LIST_TYPE_DIRECT;
    ComPtr<ID3D12CommandQueue> queue;
    Check(SUCCEEDED(device->CreateCommandQueue(&qd, IID_PPV_ARGS(&queue))), "CreateCommandQueue");

    ComPtr<ID3D12CommandAllocator> prodAlloc;
    Check(SUCCEEDED(device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&prodAlloc))), "CreateCommandAllocator");
    ComPtr<ID3D12GraphicsCommandList> prodCmd;
    Check(SUCCEEDED(device->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, prodAlloc.Get(), nullptr, IID_PPV_ARGS(&prodCmd))),
          "CreateCommandList");
    Check(SUCCEEDED(prodCmd->Close()), "Close initial cmdList");

    ComPtr<ID3D12Fence> prodFence;
    Check(SUCCEEDED(device->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&prodFence))), "CreateFence");
    uint64_t prodFenceVal = 0;

    // Create stereo color, depth, and motion textures (64x64).
    constexpr UINT W = 64, H = 64;
    auto colorSwapTex = CreateTex2D(device.Get(), W, H, 2, DXGI_FORMAT_R8G8B8A8_UNORM, D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET, D3D12_RESOURCE_STATE_RENDER_TARGET);
    auto depthSwapTex = CreateTex2D(device.Get(), W, H, 2, DXGI_FORMAT_D32_FLOAT, D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL, D3D12_RESOURCE_STATE_DEPTH_WRITE);
    auto motionSwapTex = CreateTex2D(device.Get(), W, H, 2, DXGI_FORMAT_R16G16B16A16_FLOAT, D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET, D3D12_RESOURCE_STATE_RENDER_TARGET);

    auto leftColor = CreateTex2D(device.Get(), W, H, 1, DXGI_FORMAT_R8G8B8A8_UNORM, D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET, D3D12_RESOURCE_STATE_RENDER_TARGET);
    auto rightColor = CreateTex2D(device.Get(), W, H, 1, DXGI_FORMAT_R8G8B8A8_UNORM, D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET, D3D12_RESOURCE_STATE_RENDER_TARGET);

    MockXrRuntime xr{};
    xr.colorImage.texture = colorSwapTex.Get();
    xr.depthImage.texture = depthSwapTex.Get();
    xr.motionImage.texture = motionSwapTex.Get();
    g_xr = &xr;

    D3D12Dispatch api{MockEnumerate, MockWaitFrame, MockBeginFrame, MockLocateViews, MockAcquire, MockWaitImage, MockRelease, MockEndFrame};
    D3D12RunningStereo running{};
    running.session = xr.session;
    running.space = xr.space;
    running.color = xr.colorSwapchain;
    running.graphics = {XR_TYPE_GRAPHICS_BINDING_D3D12_KHR, nullptr, device.Get(), queue.Get()};
    running.blend = XR_ENVIRONMENT_BLEND_MODE_OPAQUE;
    running.runtimeFormat = DXGI_FORMAT_R8G8B8A8_UNORM;
    running.depthExtensionEnabled = true;
    running.spaceWarpExtensionEnabled = true;

    D3D12Frame xrFrame(api, running, 1);
    Check(xrFrame.Initialize() == XR_SUCCESS, "D3D12Frame::Initialize");

    OpenXrSwapchainBinding depthBinding{};
    depthBinding.ownerSession = xr.session;
    depthBinding.swapchain = xr.depthSwapchain;
    depthBinding.acquire = MockAcquire;
    depthBinding.waitImage = MockWaitImage;
    depthBinding.release = MockRelease;
    depthBinding.images = &xr.depthImage;
    depthBinding.imageCount = 1;
    depthBinding.swapchainState = D3D12_RESOURCE_STATE_DEPTH_WRITE;

    OpenXrSwapchainBinding motionBinding{};
    motionBinding.ownerSession = xr.session;
    motionBinding.swapchain = xr.motionSwapchain;
    motionBinding.acquire = MockAcquire;
    motionBinding.waitImage = MockWaitImage;
    motionBinding.release = MockRelease;
    motionBinding.images = &xr.motionImage;
    motionBinding.imageCount = 1;
    motionBinding.swapchainState = D3D12_RESOURCE_STATE_RENDER_TARGET;

    // 2. Disabled bridge is a strict no-op: submits color-only.
    {
        DepthMotionSubmitConfig offCfg{};
        offCfg.enabled = false;
        D3D12DepthMotionSubmitBridge offBridge(device.Get(), offCfg);
        Frame f{1, 1, xr.nextDisplayTime};
        Check(!offBridge.PrepareFrameForSubmit(f, xr.session, queue.Get(), depthBinding), "Disabled bridge returns false");
        BridgedSource src{};
        src.eyes = {queue.Get(), {leftColor.Get(), D3D12_RESOURCE_STATE_RENDER_TARGET}, {rightColor.Get(), D3D12_RESOURCE_STATE_RENDER_TARGET}};
        src.bridge = &offBridge;
        auto rep = xrFrame.Run(1, 1, src);
        Check(rep.protocol.outcome == Outcome::Submitted && !xr.lastEndHadDepth && !xr.lastEndHadSpaceWarp,
              "Disabled bridge submits color-only");
        WaitQueueIdle(device.Get(), queue.Get(), prodFence.Get(), prodFenceVal);
        Check(xrFrame.Poll() == Result::Complete, "Drain color-only copy");
    }

    // Create descriptor heap for DSVs used in capture simulation.
    D3D12_DESCRIPTOR_HEAP_DESC dsvHeapDesc{};
    dsvHeapDesc.Type = D3D12_DESCRIPTOR_HEAP_TYPE_DSV;
    dsvHeapDesc.NumDescriptors = 4;
    ComPtr<ID3D12DescriptorHeap> dsvHeap;
    Check(SUCCEEDED(device->CreateDescriptorHeap(&dsvHeapDesc, IID_PPV_ARGS(&dsvHeap))), "Create DSV heap");
    const UINT dsvInc = device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_DSV);
    D3D12_CPU_DESCRIPTOR_HANDLE leftDsv = dsvHeap->GetCPUDescriptorHandleForHeapStart();
    D3D12_CPU_DESCRIPTOR_HANDLE rightDsv{leftDsv.ptr + dsvInc};

    // 3. Enabled bridge: full D3D12 WARP per-eye depth capture -> OpenXR depth layer attachment.
    DepthMotionSubmitConfig onCfg{};
    onCfg.enabled = true;
    onCfg.enableSpaceWarp = true;
    onCfg.capture.expectedWidth = W;
    onCfg.capture.expectedHeight = H;
    onCfg.capture.minSceneDrawCalls = 2;
    D3D12DepthMotionSubmitBridge bridge(device.Get(), onCfg);
    Check(bridge.Ready(), "Enabled bridge initialized on D3D12 WARP");

    auto recordEyeDepth = [&](uint32_t eye, uint64_t frameNum, ID3D12Resource* depthTex, D3D12_CPU_DESCRIPTOR_HANDLE dsv, uint64_t fenceVal) {
        auto* cap = bridge.EyeCapture(eye);
        Check(cap != nullptr, "EyeCapture non-null");
        cap->OnCreateResourceState(depthTex, D3D12_RESOURCE_STATE_DEPTH_WRITE);
        D3D12_DEPTH_STENCIL_VIEW_DESC dsvDesc{};
        dsvDesc.Format = DXGI_FORMAT_D32_FLOAT;
        dsvDesc.ViewDimension = D3D12_DSV_DIMENSION_TEXTURE2D;
        device->CreateDepthStencilView(depthTex, &dsvDesc, dsv);
        cap->OnCreateDepthStencilView(depthTex, &dsvDesc, dsv);
        cap->BeginEye(frameNum, eye);
        cap->OnOMSetRenderTargets(0, nullptr, FALSE, &dsv);
        cap->OnClearDepthStencilView(prodCmd.Get(), dsv, D3D12_CLEAR_FLAG_DEPTH, 0.0f); // reversed-Z
        cap->OnDraw(300, 1);
        cap->OnDraw(600, 1);
        Check(bridge.FinishEyeCapture(eye, frameNum, prodCmd.Get(), fenceVal, 0.1f, 500.0f), "FinishEyeCapture succeeds");
    };

    {
        auto leftDepth = CreateTex2D(device.Get(), W, H, 1, DXGI_FORMAT_D32_FLOAT, D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL, D3D12_RESOURCE_STATE_DEPTH_WRITE);
        auto rightDepth = CreateTex2D(device.Get(), W, H, 1, DXGI_FORMAT_D32_FLOAT, D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL, D3D12_RESOURCE_STATE_DEPTH_WRITE);

        Check(SUCCEEDED(prodAlloc->Reset()), "prodAlloc->Reset");
        Check(SUCCEEDED(prodCmd->Reset(prodAlloc.Get(), nullptr)), "prodCmd->Reset");
        const uint64_t captureFence = prodFenceVal + 1;
        recordEyeDepth(0, 2, leftDepth.Get(), leftDsv, captureFence);
        recordEyeDepth(1, 2, rightDepth.Get(), rightDsv, captureFence);
        Check(SUCCEEDED(prodCmd->Close()), "prodCmd->Close");

        // Release caller's source depth textures BEFORE executing GPU work (lifetime regression check!).
        leftDepth.Reset();
        rightDepth.Reset();

        ID3D12CommandList* lists[] = {prodCmd.Get()};
        queue->ExecuteCommandLists(1, lists);
        prodFenceVal = captureFence;
        Check(SUCCEEDED(queue->Signal(prodFence.Get(), prodFenceVal)), "Signal producer fence");

        xr.nextDisplayTime = 2000000;
        std::array<XrView, 2> views{};
        auto pred = xrFrame.Predict(1, 2, views);
        Check(pred.outcome == Outcome::Predicted, "Predict frame 2");

        // Reject raw 2-channel ScreenUvDelta motion vector (fail-closed for SpaceWarp).
        auto rawMv = CreateTex2D(device.Get(), W, H, 1, DXGI_FORMAT_R16G16_FLOAT, D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET, D3D12_RESOURCE_STATE_RENDER_TARGET);
        MotionVectorCaptureDescriptor rawDesc{};
        rawDesc.valid = 1u;
        rawDesc.target.width = W;
        rawDesc.target.height = H;
        rawDesc.target.dxgiFormat = static_cast<uint32_t>(DXGI_FORMAT_R16G16_FLOAT);
        rawDesc.encoding = MotionVectorEncoding::ScreenUvDelta;
        Check(!bridge.SetVerifiedSpaceWarpMotion(0, 2, rawMv.Get(), D3D12_RESOURCE_STATE_RENDER_TARGET, rawDesc),
              "Reject raw 2-channel ScreenUvDelta for SpaceWarp");

        Check(bridge.PrepareFrameForSubmit(pred.frame, xr.session, queue.Get(), depthBinding, &motionBinding, nullptr, prodFence.Get(), prodFenceVal),
              "PrepareFrameForSubmit succeeds for depth-only");
        Check(xr.depthAcquires == 1 && xr.depthReleases == 1, "Depth swapchain acquired and released once");
        Check(xr.motionAcquires == 0 && xr.motionReleases == 0, "Unverified motion does not touch motion swapchain");

        BridgedSource src{};
        src.eyes = {queue.Get(), {leftColor.Get(), D3D12_RESOURCE_STATE_RENDER_TARGET}, {rightColor.Get(), D3D12_RESOURCE_STATE_RENDER_TARGET}};
        src.bridge = &bridge;
        auto rep = xrFrame.Finish(pred.frame, &src);
        Check(rep.protocol.outcome == Outcome::Submitted, "Finish frame 2 submitted");
        Check(xr.lastEndHadDepth && !xr.lastEndHadSpaceWarp, "Frame 2 attached XR_KHR_composition_layer_depth only");
        // Reversed-Z (clear 0.0f) maps minDepth=0.0 -> farMeters (500.0) and maxDepth=1.0 -> nearMeters (0.1) per OpenXR spec.
        Check(xr.lastDepthSwapchain == xr.depthSwapchain && xr.lastNearZ == 500.0f && xr.lastFarZ == 0.1f,
              "Depth layer metadata matches reversed-Z OpenXR clip planes and swapchain");

        WaitQueueIdle(device.Get(), queue.Get(), prodFence.Get(), prodFenceVal);
        Check(xrFrame.Poll() == Result::Complete, "Drain frame 2 copy");
        Check(bridge.RetireCompleted(prodFenceVal) == 0, "All in-flight capture & copy resources retired");
    }

    // 4. Fail-closed checks: wrong session & missing right eye both submit color-only with zero leaked acquires.
    {
        auto leftDepth = CreateTex2D(device.Get(), W, H, 1, DXGI_FORMAT_D32_FLOAT, D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL, D3D12_RESOURCE_STATE_DEPTH_WRITE);
        Check(SUCCEEDED(prodAlloc->Reset()), "prodAlloc->Reset frame 3");
        Check(SUCCEEDED(prodCmd->Reset(prodAlloc.Get(), nullptr)), "prodCmd->Reset frame 3");
        recordEyeDepth(0, 3, leftDepth.Get(), leftDsv, prodFenceVal + 1);
        Check(SUCCEEDED(prodCmd->Close()), "prodCmd->Close frame 3");
        // Intentionally do NOT capture eye 1 for frame 3.
        xr.nextDisplayTime = 3000000;
        Frame f3{1, 3, xr.nextDisplayTime};
        Check(!bridge.PrepareFrameForSubmit(f3, xr.session, queue.Get(), depthBinding),
              "Missing right eye fails closed");

        OpenXrSwapchainBinding wrongSessionBinding = depthBinding;
        wrongSessionBinding.ownerSession = reinterpret_cast<XrSession>(0x9999);
        Check(!bridge.PrepareFrameForSubmit(f3, xr.session, queue.Get(), wrongSessionBinding),
              "Wrong ownerSession fails closed");
        Check(xr.depthAcquires == xr.depthReleases, "No leaked depth swapchain acquires");
    }

    // 5. Verified SpaceWarpRgba16F motion + depth attaches BOTH depth and SpaceWarp layers.
    {
        auto leftDepth = CreateTex2D(device.Get(), W, H, 1, DXGI_FORMAT_D32_FLOAT, D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL, D3D12_RESOURCE_STATE_DEPTH_WRITE);
        auto rightDepth = CreateTex2D(device.Get(), W, H, 1, DXGI_FORMAT_D32_FLOAT, D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL, D3D12_RESOURCE_STATE_DEPTH_WRITE);
        auto leftMv = CreateTex2D(device.Get(), W, H, 1, DXGI_FORMAT_R16G16B16A16_FLOAT, D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET, D3D12_RESOURCE_STATE_RENDER_TARGET);
        auto rightMv = CreateTex2D(device.Get(), W, H, 1, DXGI_FORMAT_R16G16B16A16_FLOAT, D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET, D3D12_RESOURCE_STATE_RENDER_TARGET);

        Check(SUCCEEDED(prodAlloc->Reset()), "prodAlloc->Reset frame 4");
        Check(SUCCEEDED(prodCmd->Reset(prodAlloc.Get(), nullptr)), "prodCmd->Reset frame 4");
        const uint64_t captureFence = prodFenceVal + 1;
        recordEyeDepth(0, 4, leftDepth.Get(), leftDsv, captureFence);
        recordEyeDepth(1, 4, rightDepth.Get(), rightDsv, captureFence);
        Check(SUCCEEDED(prodCmd->Close()), "prodCmd->Close frame 4");
        ID3D12CommandList* lists[] = {prodCmd.Get()};
        queue->ExecuteCommandLists(1, lists);
        prodFenceVal = captureFence;
        Check(SUCCEEDED(queue->Signal(prodFence.Get(), prodFenceVal)), "Signal frame 4");

        MotionVectorCaptureDescriptor verifiedDesc{};
        verifiedDesc.valid = 1u;
        verifiedDesc.target.width = W;
        verifiedDesc.target.height = H;
        verifiedDesc.target.dxgiFormat = static_cast<uint32_t>(DXGI_FORMAT_R16G16B16A16_FLOAT);
        verifiedDesc.encoding = MotionVectorEncoding::SpaceWarpRgba16F;
        Check(bridge.SetVerifiedSpaceWarpMotion(0, 4, leftMv.Get(), D3D12_RESOURCE_STATE_RENDER_TARGET, verifiedDesc),
              "Accept verified SpaceWarp motion eye 0");
        Check(bridge.SetVerifiedSpaceWarpMotion(1, 4, rightMv.Get(), D3D12_RESOURCE_STATE_RENDER_TARGET, verifiedDesc),
              "Accept verified SpaceWarp motion eye 1");

        xr.nextDisplayTime = 4000000;
        std::array<XrView, 2> views{};
        auto pred = xrFrame.Predict(1, 4, views);
        Check(pred.outcome == Outcome::Predicted, "Predict frame 4");

        SpaceWarpPoseDelta delta{};
        delta.qw = 1.0f;
        delta.frameSkip = 0u;
        CountingForwardingQueue countingQueue(queue.Get());
        Check(bridge.PrepareFrameForSubmit(pred.frame, xr.session, &countingQueue, depthBinding, &motionBinding, &delta, prodFence.Get(), prodFenceVal),
              "PrepareFrameForSubmit succeeds with verified SpaceWarp");
        Check(countingQueue.executeCalls == 1 && countingQueue.waitCalls == 1 && countingQueue.signalCalls == 1,
              "Depth + SpaceWarp copies batch into a single ExecuteCommandLists, Wait, and Signal");

        BridgedSource src{};
        src.eyes = {queue.Get(), {leftColor.Get(), D3D12_RESOURCE_STATE_RENDER_TARGET}, {rightColor.Get(), D3D12_RESOURCE_STATE_RENDER_TARGET}};
        src.bridge = &bridge;
        auto rep = xrFrame.Finish(pred.frame, &src);
        Check(rep.protocol.outcome == Outcome::Submitted, "Finish frame 4 submitted");
        Check(xr.lastEndHadDepth && xr.lastEndHadSpaceWarp, "Frame 4 attached BOTH depth and SpaceWarp layers");
        Check(xr.lastMotionSwapchain == xr.motionSwapchain, "SpaceWarp motion swapchain matches");

        WaitQueueIdle(device.Get(), queue.Get(), prodFence.Get(), prodFenceVal);
        Check(xrFrame.Poll() == Result::Complete, "Drain frame 4 copy");
        Check(bridge.RetireCompleted(prodFenceVal) == 0, "Frame 4 in-flight resources retired");

        // 5b. Equal swapchain handle aliasing regression: motionBinding naming the same
        //     XrSwapchain as depthBinding must be rejected BEFORE motion acquire, leaving
        //     one depth copy/acquire/release and zero motion acquires.
        {
            const int depthAcqBefore = xr.depthAcquires;
            const int depthRelBefore = xr.depthReleases;
            const int motionAcqBefore = xr.motionAcquires;
            const int motionRelBefore = xr.motionReleases;

            OpenXrSwapchainBinding aliasedMotionBinding = motionBinding;
            aliasedMotionBinding.swapchain = depthBinding.swapchain;

            CountingForwardingQueue aliasQueue(queue.Get());
            Check(bridge.PrepareFrameForSubmit(pred.frame, xr.session, &aliasQueue, depthBinding, &aliasedMotionBinding, &delta, prodFence.Get(), prodFenceVal),
                  "Aliased motion swapchain falls back cleanly to depth-only");
            Check(aliasQueue.executeCalls == 1, "Aliased motion swapchain executes a single depth copy");
            Check(xr.depthAcquires == depthAcqBefore + 1 && xr.depthReleases == depthRelBefore + 1,
                  "Aliased motion swapchain performs exactly one depth acquire and release");
            Check(xr.motionAcquires == motionAcqBefore && xr.motionReleases == motionRelBefore,
                  "Aliased motion swapchain performs zero motion acquires/releases");

            D3D12ProjectionExtensions aliasExt{};
            Check(bridge.FillProjectionExtensions(pred.frame, aliasExt), "FillProjectionExtensions succeeds for aliased fallback");
            Check(aliasExt.enableDepthLayer && !aliasExt.enableSpaceWarp,
                  "Aliased motion swapchain attaches depth only and omits SpaceWarp");

            WaitQueueIdle(device.Get(), queue.Get(), prodFence.Get(), prodFenceVal);
            Check(bridge.RetireCompleted(prodFenceVal) == 0, "Aliased fallback resources retired cleanly");
        }
    }

    // 6. Fence Signal() failure quarantines both allocator and retained source/dest resources.
    {
        FailingSignalQueue badQueue(queue.Get());
        auto leftDepth = CreateTex2D(device.Get(), W, H, 1, DXGI_FORMAT_D32_FLOAT, D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL, D3D12_RESOURCE_STATE_DEPTH_WRITE);
        auto rightDepth = CreateTex2D(device.Get(), W, H, 1, DXGI_FORMAT_D32_FLOAT, D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL, D3D12_RESOURCE_STATE_DEPTH_WRITE);

        Check(SUCCEEDED(prodAlloc->Reset()), "prodAlloc->Reset frame 5");
        Check(SUCCEEDED(prodCmd->Reset(prodAlloc.Get(), nullptr)), "prodCmd->Reset frame 5");
        const uint64_t captureFence = prodFenceVal + 1;
        recordEyeDepth(0, 5, leftDepth.Get(), leftDsv, captureFence);
        recordEyeDepth(1, 5, rightDepth.Get(), rightDsv, captureFence);
        Check(SUCCEEDED(prodCmd->Close()), "prodCmd->Close frame 5");
        ID3D12CommandList* lists[] = {prodCmd.Get()};
        queue->ExecuteCommandLists(1, lists);
        prodFenceVal = captureFence;
        Check(SUCCEEDED(queue->Signal(prodFence.Get(), prodFenceVal)), "Signal frame 5");

        Frame f5{1, 5, 5000000};
        for (size_t i = 0; i < D3D12DepthMotionSubmitBridge::kAllocatorRingSize; ++i) {
            Check(!bridge.PrepareFrameForSubmit(f5, xr.session, &badQueue, depthBinding, nullptr, nullptr, prodFence.Get(), prodFenceVal),
                  "Signal failure fails closed");
        }
        Check(badQueue.executeCalls == static_cast<int>(D3D12DepthMotionSubmitBridge::kAllocatorRingSize),
              "Each Signal failure quarantined one allocator slot");
        Check(bridge.Diagnostics().inFlightCopyResources >= D3D12DepthMotionSubmitBridge::kAllocatorRingSize * 3,
              "Quarantined source/dest resources remain retained after Signal failure");

        // Fourth attempt must refuse before ExecuteCommandLists because all 3 allocators are quarantined!
        Check(!bridge.PrepareFrameForSubmit(f5, xr.session, &badQueue, depthBinding, nullptr, nullptr, prodFence.Get(), prodFenceVal),
              "All quarantined allocators prevent unsafe reuse");
        Check(badQueue.executeCalls == static_cast<int>(D3D12DepthMotionSubmitBridge::kAllocatorRingSize),
              "No command list executed once all allocators are quarantined");

        // Drain real WARP queue before destroying resources; quarantined entries must still stay retained.
        WaitQueueIdle(device.Get(), queue.Get(), prodFence.Get(), prodFenceVal);
        Check(bridge.HasPendingOrQuarantinedWork(), "Bridge reports quarantined work before DrainForShutdown");
        Check(bridge.RetireCompleted(prodFenceVal) >= D3D12DepthMotionSubmitBridge::kAllocatorRingSize * 3,
              "Quarantined resources are not prematurely retired");
        Check(xr.depthAcquires == xr.depthReleases, "All depth swapchain acquires balanced after Signal failures");

        // DrainForShutdown on a failing queue must fail closed and keep quarantine intact.
        Check(!bridge.DrainForShutdown(&badQueue, 1000), "DrainForShutdown fails closed when Signal fails");
        Check(bridge.HasPendingOrQuarantinedWork(), "Failed DrainForShutdown keeps quarantine active");

        // Two-queue regression: signaling an UNRELATED command queue must NOT release quarantine!
        D3D12_COMMAND_QUEUE_DESC unrelatedQd{};
        unrelatedQd.Type = D3D12_COMMAND_LIST_TYPE_DIRECT;
        ComPtr<ID3D12CommandQueue> unrelatedQueue;
        Check(SUCCEEDED(device->CreateCommandQueue(&unrelatedQd, IID_PPV_ARGS(&unrelatedQueue))),
              "Create unrelated D3D12 command queue");
        const size_t quarantinedBefore = bridge.Diagnostics().inFlightCopyResources;
        Check(!bridge.DrainForShutdown(unrelatedQueue.Get(), 5000),
              "DrainForShutdown refuses an unrelated command queue");
        Check(bridge.HasPendingOrQuarantinedWork() &&
              bridge.Diagnostics().inFlightCopyResources == quarantinedBefore,
              "Unrelated queue drain does NOT release quarantined resources");

        // Proven DrainForShutdown on the submitting queue clears quarantine and releases resources safely.
        Check(bridge.DrainForShutdown(queue.Get(), 5000), "DrainForShutdown succeeds on submitting queue");
        Check(!bridge.HasPendingOrQuarantinedWork(), "Proven DrainForShutdown clears quarantined state");
        Check(bridge.Diagnostics().inFlightCopyResources == 0, "Proven DrainForShutdown releases all copy resources");
    }

    // 7. Destroying a bridge with unproven quarantined work after Signal() failure must NOT
    //    release the quarantined swapchain texture while GPU completion is unproven.
    {
        FailingSignalQueue badQueue(queue.Get());
        auto scopedDepthSwap = CreateTex2D(device.Get(), W, H, 2, DXGI_FORMAT_D32_FLOAT, D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL, D3D12_RESOURCE_STATE_DEPTH_WRITE);
        XrSwapchainImageD3D12KHR scopedDepthImg{XR_TYPE_SWAPCHAIN_IMAGE_D3D12_KHR, nullptr, scopedDepthSwap.Get()};
        OpenXrSwapchainBinding scopedBinding = depthBinding;
        scopedBinding.images = &scopedDepthImg;

        auto leftDepth = CreateTex2D(device.Get(), W, H, 1, DXGI_FORMAT_D32_FLOAT, D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL, D3D12_RESOURCE_STATE_DEPTH_WRITE);
        auto rightDepth = CreateTex2D(device.Get(), W, H, 1, DXGI_FORMAT_D32_FLOAT, D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL, D3D12_RESOURCE_STATE_DEPTH_WRITE);

        // Measure baseline refcount on scopedDepthSwap.
        scopedDepthSwap->AddRef();
        const ULONG baseRefs = scopedDepthSwap->Release();

        {
            D3D12DepthMotionSubmitBridge scopedBridge(device.Get(), onCfg);
            Check(scopedBridge.Ready(), "Scoped bridge ready");
            Check(SUCCEEDED(prodAlloc->Reset()), "prodAlloc->Reset frame 6");
            Check(SUCCEEDED(prodCmd->Reset(prodAlloc.Get(), nullptr)), "prodCmd->Reset frame 6");
            const uint64_t captureFence = prodFenceVal + 1;

            auto recordScoped = [&](uint32_t eye, ID3D12Resource* tex, D3D12_CPU_DESCRIPTOR_HANDLE dsv) {
                auto* cap = scopedBridge.EyeCapture(eye);
                cap->OnCreateResourceState(tex, D3D12_RESOURCE_STATE_DEPTH_WRITE);
                D3D12_DEPTH_STENCIL_VIEW_DESC dsvDesc{};
                dsvDesc.Format = DXGI_FORMAT_D32_FLOAT;
                dsvDesc.ViewDimension = D3D12_DSV_DIMENSION_TEXTURE2D;
                device->CreateDepthStencilView(tex, &dsvDesc, dsv);
                cap->OnCreateDepthStencilView(tex, &dsvDesc, dsv);
                cap->BeginEye(6, eye);
                cap->OnOMSetRenderTargets(0, nullptr, FALSE, &dsv);
                cap->OnClearDepthStencilView(prodCmd.Get(), dsv, D3D12_CLEAR_FLAG_DEPTH, 0.0f);
                cap->OnDraw(300, 1);
                cap->OnDraw(600, 1);
                Check(scopedBridge.FinishEyeCapture(eye, 6, prodCmd.Get(), captureFence, 0.1f, 500.0f), "Scoped FinishEyeCapture");
            };
            recordScoped(0, leftDepth.Get(), leftDsv);
            recordScoped(1, rightDepth.Get(), rightDsv);
            Check(SUCCEEDED(prodCmd->Close()), "prodCmd->Close frame 6");
            ID3D12CommandList* lists[] = {prodCmd.Get()};
            queue->ExecuteCommandLists(1, lists);
            prodFenceVal = captureFence;
            Check(SUCCEEDED(queue->Signal(prodFence.Get(), prodFenceVal)), "Signal frame 6");

            Frame f6{1, 6, 6000000};
            Check(!scopedBridge.PrepareFrameForSubmit(f6, xr.session, &badQueue, scopedBinding, nullptr, nullptr, prodFence.Get(), prodFenceVal),
                  "Scoped Signal failure fails closed");
            Check(scopedBridge.HasPendingOrQuarantinedWork(), "Scoped bridge has unproven quarantined work");
            // Intentionally destroy scopedBridge WITHOUT calling DrainForShutdown().
        }

        // Destructor must have detached (kept alive) the quarantined swapchain texture!
        scopedDepthSwap->AddRef();
        const ULONG afterDestructRefs = scopedDepthSwap->Release();
        Check(afterDestructRefs > baseRefs,
              "Destructor without proven DrainForShutdown retains quarantined resources instead of releasing them");

        // Drain the WARP queue before process exit so WARP shuts down cleanly.
        WaitQueueIdle(device.Get(), queue.Get(), prodFence.Get(), prodFenceVal);
    }

    bridge.Reset();
    std::printf("D3D12DepthMotionSubmitBridgeContract: ALL PASSED\n");
    return 0;
}
