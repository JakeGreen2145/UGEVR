#include "../../src/OpenXrDepthMotionCoordinator.h"
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <d3d12sdklayers.h>
#include <dxgi1_4.h>
#include <wrl/client.h>

using Microsoft::WRL::ComPtr;
using namespace ugevr::openxr;
using namespace ugevr::depth;

namespace {

void Check(bool cond, const char* msg) {
    if (!cond) {
        std::fprintf(stderr, "FAIL: %s\n", msg);
        std::exit(1);
    }
}

struct MockXr11 {
    XrSession session = reinterpret_cast<XrSession>(0x1101);
    XrSpace space = reinterpret_cast<XrSpace>(0x2101);
    XrSwapchain colorSwapchain = reinterpret_cast<XrSwapchain>(0x3101);
    XrSwapchain depthSwapchain = reinterpret_cast<XrSwapchain>(0x3102);
    XrSwapchainImageD3D11KHR colorImg{XR_TYPE_SWAPCHAIN_IMAGE_D3D11_KHR};
    XrSwapchainImageD3D11KHR depthImg{XR_TYPE_SWAPCHAIN_IMAGE_D3D11_KHR};
    int64_t displayTime = 1000000;
    bool lastEndHadDepth = false;
    float lastNearZ = 0.0f;
    float lastFarZ = 0.0f;
};

MockXr11* g_xr11 = nullptr;

XrResult XRAPI_CALL MockEnum11(XrSwapchain sc, uint32_t cap, uint32_t* count, XrSwapchainImageBaseHeader* imgs) {
    *count = 1;
    if (cap == 0) return XR_SUCCESS;
    auto* out = reinterpret_cast<XrSwapchainImageD3D11KHR*>(imgs);
    if (sc == g_xr11->colorSwapchain) out[0] = g_xr11->colorImg;
    else if (sc == g_xr11->depthSwapchain) out[0] = g_xr11->depthImg;
    else return XR_ERROR_HANDLE_INVALID;
    return XR_SUCCESS;
}

XrResult XRAPI_CALL MockWaitFrame11(XrSession, const XrFrameWaitInfo*, XrFrameState* s) {
    s->predictedDisplayTime = g_xr11->displayTime;
    s->predictedDisplayPeriod = 11111111;
    s->shouldRender = XR_TRUE;
    return XR_SUCCESS;
}

XrResult XRAPI_CALL MockBeginFrame11(XrSession, const XrFrameBeginInfo*) { return XR_SUCCESS; }

XrResult XRAPI_CALL MockLocate11(XrSession, const XrViewLocateInfo*, XrViewState* s, uint32_t cap, uint32_t* count, XrView* views) {
    *count = 2;
    s->viewStateFlags = XR_VIEW_STATE_ORIENTATION_VALID_BIT | XR_VIEW_STATE_POSITION_VALID_BIT;
    for (uint32_t i = 0; i < cap && i < 2; ++i) {
        views[i] = {XR_TYPE_VIEW};
        views[i].pose.orientation = {0.0f, 0.0f, 0.0f, 1.0f};
        views[i].pose.position = {i == 0 ? -0.032f : 0.032f, 0.0f, 0.0f};
        views[i].fov = {-0.7f, 0.7f, 0.7f, -0.7f};
    }
    return XR_SUCCESS;
}

XrResult XRAPI_CALL MockAcquire(XrSwapchain, const XrSwapchainImageAcquireInfo*, uint32_t* idx) { *idx = 0; return XR_SUCCESS; }
XrResult XRAPI_CALL MockWaitImage(XrSwapchain, const XrSwapchainImageWaitInfo*) { return XR_SUCCESS; }
XrResult XRAPI_CALL MockRelease(XrSwapchain, const XrSwapchainImageReleaseInfo*) { return XR_SUCCESS; }

XrResult XRAPI_CALL MockEndFrame11(XrSession, const XrFrameEndInfo* info) {
    g_xr11->lastEndHadDepth = false;
    g_xr11->lastNearZ = 0.0f;
    g_xr11->lastFarZ = 0.0f;
    if (info->layerCount == 1 && info->layers[0]->type == XR_TYPE_COMPOSITION_LAYER_PROJECTION) {
        auto* proj = reinterpret_cast<const XrCompositionLayerProjection*>(info->layers[0]);
        int depthCount = 0;
        for (uint32_t i = 0; i < proj->viewCount; ++i) {
            const auto* node = reinterpret_cast<const XrBaseInStructure*>(proj->views[i].next);
            while (node) {
                if (node->type == XR_TYPE_COMPOSITION_LAYER_DEPTH_INFO_KHR) {
                    auto* d = reinterpret_cast<const XrCompositionLayerDepthInfoKHR*>(node);
                    g_xr11->lastNearZ = d->nearZ;
                    g_xr11->lastFarZ = d->farZ;
                    depthCount++;
                }
                node = node->next;
            }
        }
        g_xr11->lastEndHadDepth = (depthCount == 2);
    }
    return XR_SUCCESS;
}

struct Source11 final : StereoSource {
    Eyes eyes{};
    Eyes Render(const Frame&, const std::array<XrView, 2>&) noexcept override { return eyes; }
};

ComPtr<ID3D11Texture2D> CreateTex11(ID3D11Device* dev, UINT w, UINT h, UINT arr, DXGI_FORMAT fmt, UINT bind) {
    D3D11_TEXTURE2D_DESC d{};
    d.Width = w;
    d.Height = h;
    d.MipLevels = 1;
    d.ArraySize = arr;
    d.Format = fmt;
    d.SampleDesc = {1, 0};
    d.Usage = D3D11_USAGE_DEFAULT;
    d.BindFlags = bind;
    ComPtr<ID3D11Texture2D> tex;
    Check(SUCCEEDED(dev->CreateTexture2D(&d, nullptr, &tex)), "CreateTexture2D D3D11");
    return tex;
}

ComPtr<ID3D12Resource> CreateTex12(
    ID3D12Device* dev,
    UINT w,
    UINT h,
    UINT arr,
    DXGI_FORMAT fmt,
    D3D12_RESOURCE_FLAGS flags,
    D3D12_RESOURCE_STATES initialState) {
    D3D12_HEAP_PROPERTIES heap{};
    heap.Type = D3D12_HEAP_TYPE_DEFAULT;
    D3D12_RESOURCE_DESC desc{};
    desc.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D;
    desc.Width = w;
    desc.Height = h;
    desc.DepthOrArraySize = static_cast<UINT16>(arr);
    desc.MipLevels = 1;
    desc.Format = fmt;
    desc.SampleDesc = {1, 0};
    desc.Flags = flags;
    ComPtr<ID3D12Resource> res;
    Check(SUCCEEDED(dev->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &desc, initialState, nullptr, IID_PPV_ARGS(&res))),
          "CreateCommittedResource D3D12");
    return res;
}

void WaitQueueIdle12(ID3D12CommandQueue* queue, ID3D12Fence* fence, uint64_t& val) {
    HANDLE evt = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    Check(evt != nullptr, "CreateEventW");
    const uint64_t target = ++val;
    Check(SUCCEEDED(queue->Signal(fence, target)), "Queue->Signal");
    DWORD waitResult = WAIT_OBJECT_0;
    if (fence->GetCompletedValue() < target) {
        Check(SUCCEEDED(fence->SetEventOnCompletion(target, evt)), "SetEventOnCompletion");
        waitResult = WaitForSingleObject(evt, 5000);
    }
    CloseHandle(evt);
    Check(waitResult == WAIT_OBJECT_0, "WaitForSingleObject returned WAIT_OBJECT_0");
    const uint64_t completed = fence->GetCompletedValue();
    Check(completed != UINT64_MAX && completed >= target, "Fence completed value reached target");
}

struct D3D11EyeTargets {
    ComPtr<ID3D11Texture2D> color[2], depth[2], mv[2], swDest;
    ComPtr<ID3D11RenderTargetView> colorRtv[2], mvRtv[2];
    ComPtr<ID3D11DepthStencilView> dsv[2];

    static D3D11EyeTargets Create(ID3D11Device* dev, UINT w, UINT h) {
        D3D11EyeTargets t{};
        t.swDest = CreateTex11(dev, w, h, 2, DXGI_FORMAT_R16G16B16A16_FLOAT, D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE);
        D3D11_DEPTH_STENCIL_VIEW_DESC dsvDesc{};
        dsvDesc.Format = DXGI_FORMAT_D32_FLOAT;
        dsvDesc.ViewDimension = D3D11_DSV_DIMENSION_TEXTURE2D;
        for (int i = 0; i < 2; ++i) {
            t.color[i] = CreateTex11(dev, w, h, 1, DXGI_FORMAT_R8G8B8A8_UNORM, D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE);
            t.depth[i] = CreateTex11(dev, w, h, 1, DXGI_FORMAT_R32_TYPELESS, D3D11_BIND_DEPTH_STENCIL | D3D11_BIND_SHADER_RESOURCE);
            t.mv[i] = CreateTex11(dev, w, h, 1, DXGI_FORMAT_R16G16_FLOAT, D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE);
            Check(SUCCEEDED(dev->CreateRenderTargetView(t.color[i].Get(), nullptr, &t.colorRtv[i])), "Create colorRtv");
            Check(SUCCEEDED(dev->CreateRenderTargetView(t.mv[i].Get(), nullptr, &t.mvRtv[i])), "Create mvRtv");
            Check(SUCCEEDED(dev->CreateDepthStencilView(t.depth[i].Get(), &dsvDesc, &t.dsv[i])), "Create dsv");
        }
        return t;
    }
};

void RunD3D11EndToEndPipeline() {
    ComPtr<ID3D11Device> dev;
    ComPtr<ID3D11DeviceContext> ctx;
    D3D_FEATURE_LEVEL fl{};
    Check(SUCCEEDED(D3D11CreateDevice(
              nullptr, D3D_DRIVER_TYPE_WARP, nullptr, 0, nullptr, 0,
              D3D11_SDK_VERSION, &dev, &fl, &ctx)),
          "D3D11CreateDevice WARP");

    // Disabled zero-cost verification.
    {
        OpenXrDepthMotionCoordinator offCoord;
        OpenXrDepthCoordinatorConfig offCfg{};
        offCfg.enabled = false;
        offCfg.depthExtensionEnabled = true;
        offCfg.spaceWarpExtensionEnabled = true;
        Check(offCoord.InitializeD3D11(dev.Get(), offCfg), "Disabled D3D11 init");
        Check(!offCoord.Active() && offCoord.D3D11Bridge() == nullptr, "Disabled D3D11 allocates no bridge");
        Check(offCoord.Shutdown(), "Disabled D3D11 shutdown");
    }

    constexpr UINT W1 = 64, H1 = 64;
    constexpr UINT W2 = 96, H2 = 96;

    OpenXrDepthMotionCoordinator coord;
    OpenXrDepthCoordinatorConfig cfg{};
    cfg.enabled = true;
    cfg.depthExtensionEnabled = true;
    cfg.spaceWarpExtensionEnabled = true;
    cfg.minSceneDrawCalls = 2;
    Check(coord.InitializeD3D11(dev.Get(), cfg), "InitializeD3D11");
    auto* bridge = coord.D3D11Bridge();
    Check(bridge != nullptr, "D3D11Bridge non-null");

    auto colorSwap = CreateTex11(dev.Get(), W1, H1, 2, DXGI_FORMAT_R8G8B8A8_UNORM, D3D11_BIND_RENDER_TARGET);
    auto depthSwap = CreateTex11(dev.Get(), W1, H1, 2, DXGI_FORMAT_D24_UNORM_S8_UINT, D3D11_BIND_DEPTH_STENCIL);
    MockXr11 xr{};
    xr.colorImg.texture = colorSwap.Get();
    xr.depthImg.texture = depthSwap.Get();
    g_xr11 = &xr;
    Dispatch api{MockEnum11, MockWaitFrame11, MockBeginFrame11, MockLocate11, MockAcquire, MockWaitImage, MockRelease, MockEndFrame11};
    RunningStereo binding{xr.session, xr.space, xr.colorSwapchain, dev.Get(), XR_ENVIRONMENT_BLEND_MODE_OPAQUE, DXGI_FORMAT_R8G8B8A8_UNORM, SceneColor::Exact, xr.depthSwapchain, W1, H1, false};
    D3D11Frame xrFrame(api, binding, 1);
    Check(xrFrame.Initialize() == XR_SUCCESS, "D3D11Frame::Initialize");

    auto targets64 = D3D11EyeTargets::Create(dev.Get(), W1, H1);
    auto captureFrame11 = [&](uint64_t frameNum, const D3D11EyeTargets& t, float mvX, float mvY) {
        const float mvClear[4] = {mvX, mvY, 0.0f, 0.0f};
        for (uint32_t eye = 0; eye < 2; ++eye) {
            auto* cap = bridge->EyeCapture(eye);
            cap->BeginEye(frameNum, eye);
            ID3D11RenderTargetView* cRtv = t.colorRtv[eye].Get();
            ID3D11RenderTargetView* mRtv = t.mvRtv[eye].Get();
            ID3D11DepthStencilView* dsv = t.dsv[eye].Get();

            ctx->ClearDepthStencilView(dsv, D3D11_CLEAR_DEPTH, 0.0f, 0);
            ctx->ClearRenderTargetView(mRtv, mvClear);

            cap->OnOMSetRenderTargets(ctx.Get(), 1, &cRtv, dsv);
            cap->OnClearDepthStencilView(ctx.Get(), dsv, D3D11_CLEAR_DEPTH, 0.0f);
            cap->OnDraw(ctx.Get(), 300, 1);
            cap->OnDraw(ctx.Get(), 600, 1);
            cap->OnOMSetRenderTargets(ctx.Get(), 1, &mRtv, dsv);
            cap->OnDraw(ctx.Get(), 3, 1);
            Check(bridge->FinishEyeCapture(eye, frameNum, ctx.Get(), 0.1f, 500.0f), "FinishEyeCapture11");
        }
    };

    SpaceWarpConvertOptions swOpts{};
    swOpts.hasVerifiedSameSurfaceDepthHistory = true;
    MotionVectorCaptureDescriptor swDescs[2]{};
    bool frameSkip = false;

    // Frame 1 (64x64): OpenXR depth layer attaches; SpaceWarp skips without prior history.
    captureFrame11(1, targets64, 0.1f, -0.05f);
    DepthPair dp1{};
    Check(bridge->BuildDepthPair(1, dp1), "D3D11 BuildDepthPair frame 1");
    Source11 src1{};
    src1.eyes = {targets64.color[0].Get(), targets64.color[1].Get(), EyeEncoding::Typed, dp1};
    auto rep1 = xrFrame.Run(1, 1, src1);
    Check(rep1.protocol.outcome == Outcome::Submitted && xr.lastEndHadDepth &&
          xr.lastNearZ == 500.0f && xr.lastFarZ == 0.1f,
          "D3D11 E2E frame 1 attached reversed-Z depth layer");
    Check(bridge->ConvertSpaceWarpMotion(1, ctx.Get(), targets64.swDest.Get(), swOpts, swDescs, frameSkip) && frameSkip,
          "D3D11 E2E frame 1 skips SpaceWarp without prior history");

    // Frame 2 (64x64 consecutive): verified SpaceWarpRgba16F emitted with frameSkip=false!
    captureFrame11(2, targets64, 0.1f, -0.05f);
    Check(bridge->ConvertSpaceWarpMotion(2, ctx.Get(), targets64.swDest.Get(), swOpts, swDescs, frameSkip) && !frameSkip,
          "D3D11 E2E frame 2 emits verified SpaceWarpRgba16F");
    Check(swDescs[0].valid && swDescs[0].encoding == MotionVectorEncoding::SpaceWarpRgba16F &&
          swDescs[1].valid && swDescs[1].encoding == MotionVectorEncoding::SpaceWarpRgba16F,
          "D3D11 E2E frame 2 descriptors verified SpaceWarpRgba16F");

    // Frame 3 (mid-session resize 64x64 -> 96x96): depth adapts, SpaceWarp fails closed (frameSkip=true) across resolution change!
    auto targets96 = D3D11EyeTargets::Create(dev.Get(), W2, H2);
    captureFrame11(3, targets96, 0.05f, 0.05f);
    DepthPair dp3{};
    Check(bridge->BuildDepthPair(3, dp3), "D3D11 BuildDepthPair adapts to 96x96 resize");
    Check(bridge->ConvertSpaceWarpMotion(3, ctx.Get(), targets96.swDest.Get(), swOpts, swDescs, frameSkip) && frameSkip,
          "D3D11 E2E resize frame 3 fails closed on cross-resolution depth history");

    // Frame 4 (consecutive 96x96): recovers cleanly with frameSkip=false!
    captureFrame11(4, targets96, 0.05f, 0.05f);
    Check(bridge->ConvertSpaceWarpMotion(4, ctx.Get(), targets96.swDest.Get(), swOpts, swDescs, frameSkip) && !frameSkip,
          "D3D11 E2E consecutive 96x96 frame 4 recovers verified SpaceWarp");

    Check(coord.Shutdown() && !coord.Active() && coord.D3D11Bridge() == nullptr, "D3D11 E2E clean shutdown");
}

void RunD3D12EndToEndPipeline() {
    ComPtr<ID3D12Debug> debug;
    if (SUCCEEDED(D3D12GetDebugInterface(IID_PPV_ARGS(&debug)))) {
        debug->EnableDebugLayer();
    }

    ComPtr<IDXGIFactory4> factory;
    Check(SUCCEEDED(CreateDXGIFactory1(IID_PPV_ARGS(&factory))), "CreateDXGIFactory1");
    ComPtr<IDXGIAdapter> warp;
    Check(SUCCEEDED(factory->EnumWarpAdapter(IID_PPV_ARGS(&warp))), "EnumWarpAdapter");
    ComPtr<ID3D12Device> dev;
    Check(SUCCEEDED(D3D12CreateDevice(warp.Get(), D3D_FEATURE_LEVEL_11_0, IID_PPV_ARGS(&dev))),
          "D3D12CreateDevice WARP");

    ComPtr<ID3D12InfoQueue> infoQueue;
    if (debug && SUCCEEDED(dev.As(&infoQueue))) {
        D3D12_MESSAGE_SEVERITY severities[] = {D3D12_MESSAGE_SEVERITY_CORRUPTION, D3D12_MESSAGE_SEVERITY_ERROR};
        D3D12_INFO_QUEUE_FILTER filter{};
        filter.AllowList.NumSeverities = 2;
        filter.AllowList.pSeverityList = severities;
        Check(SUCCEEDED(infoQueue->PushStorageFilter(&filter)), "PushStorageFilter");
    }

    D3D12_COMMAND_QUEUE_DESC qd{};
    qd.Type = D3D12_COMMAND_LIST_TYPE_DIRECT;
    ComPtr<ID3D12CommandQueue> queue;
    Check(SUCCEEDED(dev->CreateCommandQueue(&qd, IID_PPV_ARGS(&queue))), "CreateCommandQueue");

    ComPtr<ID3D12CommandAllocator> alloc;
    ComPtr<ID3D12GraphicsCommandList> cmd;
    ComPtr<ID3D12Fence> fence;
    uint64_t fenceVal = 0;
    Check(SUCCEEDED(dev->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&alloc))), "alloc");
    Check(SUCCEEDED(dev->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, alloc.Get(), nullptr, IID_PPV_ARGS(&cmd))), "cmd");
    Check(SUCCEEDED(cmd->Close()), "Close initial cmd");
    Check(SUCCEEDED(dev->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&fence))), "fence");

    D3D12_DESCRIPTOR_HEAP_DESC hd{};
    hd.Type = D3D12_DESCRIPTOR_HEAP_TYPE_DSV;
    hd.NumDescriptors = 4;
    ComPtr<ID3D12DescriptorHeap> dsvHeap;
    Check(SUCCEEDED(dev->CreateDescriptorHeap(&hd, IID_PPV_ARGS(&dsvHeap))), "Create DSV heap");
    const UINT inc = dev->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_DSV);
    D3D12_CPU_DESCRIPTOR_HANDLE lDsv = dsvHeap->GetCPUDescriptorHandleForHeapStart();
    D3D12_CPU_DESCRIPTOR_HANDLE rDsv{lDsv.ptr + inc};

    D3D12_DESCRIPTOR_HEAP_DESC rtvHd{};
    rtvHd.Type = D3D12_DESCRIPTOR_HEAP_TYPE_RTV;
    rtvHd.NumDescriptors = 4;
    ComPtr<ID3D12DescriptorHeap> rtvHeap;
    Check(SUCCEEDED(dev->CreateDescriptorHeap(&rtvHd, IID_PPV_ARGS(&rtvHeap))), "Create RTV heap");
    const UINT rtvInc = dev->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_RTV);
    D3D12_CPU_DESCRIPTOR_HANDLE lRtv = rtvHeap->GetCPUDescriptorHandleForHeapStart();
    D3D12_CPU_DESCRIPTOR_HANDLE rRtv{lRtv.ptr + rtvInc};

    OpenXrDepthMotionCoordinator coord;
    OpenXrDepthCoordinatorConfig cfg{};
    cfg.enabled = true;
    cfg.depthExtensionEnabled = true;
    cfg.spaceWarpExtensionEnabled = true;
    cfg.minSceneDrawCalls = 2;
    Check(coord.InitializeD3D12(dev.Get(), cfg), "InitializeD3D12 E2E");
    auto* bridge = coord.D3D12Bridge();
    Check(bridge != nullptr, "D3D12Bridge non-null");

    auto runSizedFrame12 = [&](uint64_t frameNum, UINT w, UINT h) {
        auto lColor = CreateTex12(dev.Get(), w, h, 1, DXGI_FORMAT_R8G8B8A8_UNORM, D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET, D3D12_RESOURCE_STATE_RENDER_TARGET);
        auto rColor = CreateTex12(dev.Get(), w, h, 1, DXGI_FORMAT_R8G8B8A8_UNORM, D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET, D3D12_RESOURCE_STATE_RENDER_TARGET);
        auto lDepth = CreateTex12(dev.Get(), w, h, 1, DXGI_FORMAT_D32_FLOAT, D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL, D3D12_RESOURCE_STATE_COMMON);
        auto rDepth = CreateTex12(dev.Get(), w, h, 1, DXGI_FORMAT_D32_FLOAT, D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL, D3D12_RESOURCE_STATE_COMMON);
        auto lMv = CreateTex12(dev.Get(), w, h, 1, DXGI_FORMAT_R16G16B16A16_FLOAT, D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET, D3D12_RESOURCE_STATE_RENDER_TARGET);
        auto rMv = CreateTex12(dev.Get(), w, h, 1, DXGI_FORMAT_R16G16B16A16_FLOAT, D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET, D3D12_RESOURCE_STATE_RENDER_TARGET);
        auto depthSwap = CreateTex12(dev.Get(), w, h, 2, DXGI_FORMAT_D32_FLOAT, D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL, D3D12_RESOURCE_STATE_DEPTH_WRITE);
        auto mvSwap = CreateTex12(dev.Get(), w, h, 2, DXGI_FORMAT_R16G16B16A16_FLOAT, D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET, D3D12_RESOURCE_STATE_RENDER_TARGET);

        Check(SUCCEEDED(alloc->Reset()), "alloc->Reset");
        Check(SUCCEEDED(cmd->Reset(alloc.Get(), nullptr)), "cmd->Reset");
        const uint64_t capFence = fenceVal + 1;

        auto recordEye = [&](uint32_t eye, ID3D12Resource* colorTex, D3D12_CPU_DESCRIPTOR_HANDLE rtv, ID3D12Resource* depthTex, D3D12_CPU_DESCRIPTOR_HANDLE dsv) {
            auto* cap = bridge->EyeCapture(eye);
            cap->OnCreateResourceState(colorTex, D3D12_RESOURCE_STATE_RENDER_TARGET);
            dev->CreateRenderTargetView(colorTex, nullptr, rtv);
            cap->OnCreateRenderTargetView(colorTex, nullptr, rtv);

            cap->OnCreateResourceState(depthTex, D3D12_RESOURCE_STATE_COMMON);
            D3D12_DEPTH_STENCIL_VIEW_DESC dsvDesc{};
            dsvDesc.Format = DXGI_FORMAT_D32_FLOAT;
            dsvDesc.ViewDimension = D3D12_DSV_DIMENSION_TEXTURE2D;
            dev->CreateDepthStencilView(depthTex, &dsvDesc, dsv);
            cap->OnCreateDepthStencilView(depthTex, &dsvDesc, dsv);

            // Real COMMON -> DEPTH_WRITE barrier tracked by D3D12DepthMotionCapture.
            D3D12_RESOURCE_BARRIER b{};
            b.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
            b.Transition.pResource = depthTex;
            b.Transition.Subresource = D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES;
            b.Transition.StateBefore = D3D12_RESOURCE_STATE_COMMON;
            b.Transition.StateAfter = D3D12_RESOURCE_STATE_DEPTH_WRITE;
            cmd->ResourceBarrier(1, &b);
            cap->OnResourceBarriers(1, &b);

            cap->BeginEye(frameNum, eye);
            cmd->OMSetRenderTargets(1, &rtv, FALSE, &dsv);
            cap->OnOMSetRenderTargets(1, &rtv, FALSE, &dsv);
            const float clearColor[4] = {0.1f, 0.2f, 0.3f, 1.0f};
            cmd->ClearRenderTargetView(rtv, clearColor, 0, nullptr);
            cmd->ClearDepthStencilView(dsv, D3D12_CLEAR_FLAG_DEPTH, 0.0f, 0, 0, nullptr);
            cap->OnClearDepthStencilView(cmd.Get(), dsv, D3D12_CLEAR_FLAG_DEPTH, 0.0f);
            cap->OnDraw(300, 1);
            cap->OnDraw(600, 1);
            Check(bridge->FinishEyeCapture(eye, frameNum, cmd.Get(), capFence, 0.1f, 500.0f), "FinishEyeCapture12");
        };
        recordEye(0, lColor.Get(), lRtv, lDepth.Get(), lDsv);
        recordEye(1, rColor.Get(), rRtv, rDepth.Get(), rDsv);
        Check(SUCCEEDED(cmd->Close()), "cmd->Close");

        ID3D12CommandList* lists[] = {cmd.Get()};
        queue->ExecuteCommandLists(1, lists);
        fenceVal = capFence;
        Check(SUCCEEDED(queue->Signal(fence.Get(), fenceVal)), "Signal capFence");

        MotionVectorCaptureDescriptor mvDesc{};
        mvDesc.valid = 1u;
        mvDesc.target.width = w;
        mvDesc.target.height = h;
        mvDesc.target.dxgiFormat = static_cast<uint32_t>(DXGI_FORMAT_R16G16B16A16_FLOAT);
        mvDesc.encoding = MotionVectorEncoding::SpaceWarpRgba16F;
        Check(bridge->SetVerifiedSpaceWarpMotion(0, frameNum, lMv.Get(), D3D12_RESOURCE_STATE_RENDER_TARGET, mvDesc), "SetVerifiedMv 0");
        Check(bridge->SetVerifiedSpaceWarpMotion(1, frameNum, rMv.Get(), D3D12_RESOURCE_STATE_RENDER_TARGET, mvDesc), "SetVerifiedMv 1");

        XrSession fakeSession = reinterpret_cast<XrSession>(0x7701);
        XrSwapchainImageD3D12KHR dImg{XR_TYPE_SWAPCHAIN_IMAGE_D3D12_KHR, nullptr, depthSwap.Get()};
        XrSwapchainImageD3D12KHR mImg{XR_TYPE_SWAPCHAIN_IMAGE_D3D12_KHR, nullptr, mvSwap.Get()};
        ugevr::d3d12::OpenXrSwapchainBinding dBind{fakeSession, reinterpret_cast<XrSwapchain>(0x8801), MockAcquire, MockWaitImage, MockRelease, &dImg, 1, D3D12_RESOURCE_STATE_DEPTH_WRITE};
        ugevr::d3d12::OpenXrSwapchainBinding mBind{fakeSession, reinterpret_cast<XrSwapchain>(0x8802), MockAcquire, MockWaitImage, MockRelease, &mImg, 1, D3D12_RESOURCE_STATE_RENDER_TARGET};

        Frame f{1, frameNum, static_cast<int64_t>(frameNum * 1000000)};
        SpaceWarpPoseDelta delta{};
        delta.qw = 1.0f;
        Check(bridge->PrepareFrameForSubmit(f, fakeSession, queue.Get(), dBind, &mBind, &delta, fence.Get(), fenceVal),
              "PrepareFrameForSubmit12");

        std::array<XrCompositionLayerProjectionView, 2> views{};
        views[0].type = XR_TYPE_COMPOSITION_LAYER_PROJECTION_VIEW;
        views[1].type = XR_TYPE_COMPOSITION_LAYER_PROJECTION_VIEW;
        OpenXrProjectionExtensions::AttachResult attached{};
        Check(coord.EmitD3D12ProjectionLayers(f, views, attached), "EmitD3D12ProjectionLayers");
        Check(attached.depthAttached && attached.spaceWarpAttached, "Both depth and SpaceWarp layers emitted");

        // Inspect attached depth rect matches current resolution (including after resize).
        bool foundMatchingDepthRect = false;
        const auto* node = reinterpret_cast<const XrBaseInStructure*>(views[0].next);
        while (node) {
            if (node->type == XR_TYPE_COMPOSITION_LAYER_DEPTH_INFO_KHR) {
                auto* d = reinterpret_cast<const XrCompositionLayerDepthInfoKHR*>(node);
                if (d->subImage.imageRect.extent.width == static_cast<int32_t>(w) &&
                    d->subImage.imageRect.extent.height == static_cast<int32_t>(h)) {
                    foundMatchingDepthRect = true;
                }
            }
            node = node->next;
        }
        Check(foundMatchingDepthRect, "Emitted depth layer rect matches frame resolution");

        WaitQueueIdle12(queue.Get(), fence.Get(), fenceVal);
        Check(bridge->RetireCompleted(fenceVal) == 0, "All capture & copy resources retired");
    };

    // Frame 1 at 80x64, Frame 2 resized to 120x96!
    runSizedFrame12(1, 80, 64);
    runSizedFrame12(2, 120, 96);

    Check(coord.Shutdown(queue.Get(), 5000) && !coord.Active() && !coord.Draining() &&
          coord.Diagnostics().inFlightCopyResources == 0,
          "D3D12 E2E clean proven shutdown");

    Check(!infoQueue || infoQueue->GetNumStoredMessagesAllowedByRetrievalFilter() == 0,
          "D3D12 debug layer reported zero corruption/error messages");
    std::printf(infoQueue ? "D3D12 debug layer: zero errors\n" : "D3D12 debug layer unavailable\n");
}

} // namespace

int main() {
    RunD3D11EndToEndPipeline();
    RunD3D12EndToEndPipeline();
    std::printf("OpenXrDepthMotionPipelineContract: ALL PASSED\n");
    return 0;
}
