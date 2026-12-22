#include "../../src/D3D11DepthMotionSubmitBridge.h"
#include <cstdio>
#include <cstdlib>
#include <wrl/client.h>

using Microsoft::WRL::ComPtr;
using namespace ugevr::d3d11;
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
    XrSwapchain lastDepthSwapchain = XR_NULL_HANDLE;
};

MockXr11* g_xr = nullptr;

XrResult XRAPI_CALL MockEnumerate(XrSwapchain sc, uint32_t cap, uint32_t* count, XrSwapchainImageBaseHeader* imgs) {
    *count = 1;
    if (cap == 0) return XR_SUCCESS;
    auto* out = reinterpret_cast<XrSwapchainImageD3D11KHR*>(imgs);
    if (sc == g_xr->colorSwapchain) out[0] = g_xr->colorImg;
    else if (sc == g_xr->depthSwapchain) out[0] = g_xr->depthImg;
    else return XR_ERROR_HANDLE_INVALID;
    return XR_SUCCESS;
}

XrResult XRAPI_CALL MockWaitFrame(XrSession, const XrFrameWaitInfo*, XrFrameState* state) {
    state->predictedDisplayTime = g_xr->displayTime;
    state->predictedDisplayPeriod = 11111111;
    state->shouldRender = XR_TRUE;
    return XR_SUCCESS;
}

XrResult XRAPI_CALL MockBeginFrame(XrSession, const XrFrameBeginInfo*) { return XR_SUCCESS; }

XrResult XRAPI_CALL MockLocateViews(XrSession, const XrViewLocateInfo*, XrViewState* state, uint32_t cap, uint32_t* count, XrView* views) {
    *count = 2;
    state->viewStateFlags = XR_VIEW_STATE_ORIENTATION_VALID_BIT | XR_VIEW_STATE_POSITION_VALID_BIT;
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

XrResult XRAPI_CALL MockEndFrame(XrSession, const XrFrameEndInfo* info) {
    g_xr->lastEndHadDepth = false;
    g_xr->lastNearZ = 0.0f;
    g_xr->lastFarZ = 0.0f;
    g_xr->lastDepthSwapchain = XR_NULL_HANDLE;
    if (info->layerCount == 1 && info->layers[0]->type == XR_TYPE_COMPOSITION_LAYER_PROJECTION) {
        auto* proj = reinterpret_cast<const XrCompositionLayerProjection*>(info->layers[0]);
        int depthCount = 0;
        for (uint32_t i = 0; i < proj->viewCount; ++i) {
            const auto* node = reinterpret_cast<const XrBaseInStructure*>(proj->views[i].next);
            while (node) {
                if (node->type == XR_TYPE_COMPOSITION_LAYER_DEPTH_INFO_KHR) {
                    auto* d = reinterpret_cast<const XrCompositionLayerDepthInfoKHR*>(node);
                    g_xr->lastNearZ = d->nearZ;
                    g_xr->lastFarZ = d->farZ;
                    g_xr->lastDepthSwapchain = d->subImage.swapchain;
                    depthCount++;
                }
                node = node->next;
            }
        }
        g_xr->lastEndHadDepth = (depthCount == 2);
    }
    return XR_SUCCESS;
}

ComPtr<ID3D11Texture2D> CreateTex(ID3D11Device* dev, UINT w, UINT h, UINT arraySize, DXGI_FORMAT fmt, UINT bindFlags) {
    D3D11_TEXTURE2D_DESC d{};
    d.Width = w;
    d.Height = h;
    d.MipLevels = 1;
    d.ArraySize = arraySize;
    d.Format = fmt;
    d.SampleDesc = {1, 0};
    d.Usage = D3D11_USAGE_DEFAULT;
    d.BindFlags = bindFlags;
    ComPtr<ID3D11Texture2D> tex;
    Check(SUCCEEDED(dev->CreateTexture2D(&d, nullptr, &tex)), "CreateTexture2D");
    return tex;
}

struct BridgedSource11 final : StereoSource {
    Eyes eyes{};
    Eyes Render(const Frame&, const std::array<XrView, 2>&) noexcept override { return eyes; }
};

} // namespace

int main() {
    // 1. Env var defaults to OFF.
    _putenv_s("UGEVR_D3D11_DEPTH_CAPTURE_SUBMIT", "");
    Check(!ResolveD3D11DepthSubmitEnabledFromEnv(), "Env var defaults to OFF");
    _putenv_s("UGEVR_D3D11_DEPTH_CAPTURE_SUBMIT", "1");
    Check(ResolveD3D11DepthSubmitEnabledFromEnv(), "Env var activates on =1");
    _putenv_s("UGEVR_D3D11_DEPTH_CAPTURE_SUBMIT", "0");
    Check(!ResolveD3D11DepthSubmitEnabledFromEnv(), "Env var rejects =0");

    // Create real D3D11 WARP device.
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> ctx;
    D3D_FEATURE_LEVEL fl{};
    Check(SUCCEEDED(D3D11CreateDevice(
              nullptr, D3D_DRIVER_TYPE_WARP, nullptr, 0, nullptr, 0,
              D3D11_SDK_VERSION, &device, &fl, &ctx)),
          "D3D11CreateDevice WARP");

    constexpr UINT W = 64, H = 64;
    auto colorSwap = CreateTex(device.Get(), W, H, 2, DXGI_FORMAT_R8G8B8A8_UNORM, D3D11_BIND_RENDER_TARGET);
    auto depthSwap = CreateTex(device.Get(), W, H, 2, DXGI_FORMAT_D24_UNORM_S8_UINT, D3D11_BIND_DEPTH_STENCIL);
    auto leftColor = CreateTex(device.Get(), W, H, 1, DXGI_FORMAT_R8G8B8A8_UNORM, D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE);
    auto rightColor = CreateTex(device.Get(), W, H, 1, DXGI_FORMAT_R8G8B8A8_UNORM, D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE);

    MockXr11 xr{};
    xr.colorImg.texture = colorSwap.Get();
    xr.depthImg.texture = depthSwap.Get();
    g_xr = &xr;

    Dispatch api{MockEnumerate, MockWaitFrame, MockBeginFrame, MockLocateViews, MockAcquire, MockWaitImage, MockRelease, MockEndFrame};
    RunningStereo binding{};
    binding.session = xr.session;
    binding.space = xr.space;
    binding.color = xr.colorSwapchain;
    binding.depth = xr.depthSwapchain;
    binding.device = device.Get();
    binding.blend = XR_ENVIRONMENT_BLEND_MODE_OPAQUE;
    binding.format = DXGI_FORMAT_R8G8B8A8_UNORM;
    binding.width = W;
    binding.height = H;

    D3D11Frame xrFrame(api, binding, 1);
    Check(xrFrame.Initialize() == XR_SUCCESS, "D3D11Frame::Initialize");

    // 2. Disabled bridge fails closed -> BuildDepthPair returns false -> color-only submission.
    {
        RunningStereo colorOnlyBinding = binding;
        colorOnlyBinding.depth = XR_NULL_HANDLE;
        D3D11Frame colorOnlyFrame(api, colorOnlyBinding, 1);
        Check(colorOnlyFrame.Initialize() == XR_SUCCESS, "Color-only D3D11Frame::Initialize");

        D3D11DepthSubmitConfig offCfg{};
        offCfg.enabled = false;
        D3D11DepthMotionSubmitBridge offBridge(device.Get(), offCfg);
        DepthPair dp{};
        Check(!offBridge.BuildDepthPair(1, dp) && dp.left == nullptr, "Disabled bridge returns false");
        BridgedSource11 src{};
        src.eyes = {leftColor.Get(), rightColor.Get(), EyeEncoding::Typed, dp};
        auto rep = colorOnlyFrame.Run(1, 1, src);
        Check(rep.protocol.outcome == Outcome::Submitted && !xr.lastEndHadDepth, "Disabled bridge submits color-only");
    }

    // 3. Enabled bridge: capture Left + Right depth & motion vectors -> submit OpenXR depth + convert SpaceWarp.
    D3D11DepthSubmitConfig onCfg{};
    onCfg.enabled = true;
    onCfg.enableSpaceWarp = true;
    onCfg.capture.expectedWidth = W;
    onCfg.capture.expectedHeight = H;
    onCfg.capture.minSceneDrawCalls = 2;
    D3D11DepthMotionSubmitBridge bridge(device.Get(), onCfg);

    auto leftDepth = CreateTex(device.Get(), W, H, 1, DXGI_FORMAT_R32_TYPELESS, D3D11_BIND_DEPTH_STENCIL | D3D11_BIND_SHADER_RESOURCE);
    auto rightDepth = CreateTex(device.Get(), W, H, 1, DXGI_FORMAT_R32_TYPELESS, D3D11_BIND_DEPTH_STENCIL | D3D11_BIND_SHADER_RESOURCE);
    auto leftMv = CreateTex(device.Get(), W, H, 1, DXGI_FORMAT_R16G16_FLOAT, D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE);
    auto rightMv = CreateTex(device.Get(), W, H, 1, DXGI_FORMAT_R16G16_FLOAT, D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE);
    auto swDest = CreateTex(device.Get(), W, H, 2, DXGI_FORMAT_R16G16B16A16_FLOAT, D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE);

    D3D11_DEPTH_STENCIL_VIEW_DESC dsvDesc{};
    dsvDesc.Format = DXGI_FORMAT_D32_FLOAT;
    dsvDesc.ViewDimension = D3D11_DSV_DIMENSION_TEXTURE2D;
    ComPtr<ID3D11DepthStencilView> leftDsv, rightDsv;
    Check(SUCCEEDED(device->CreateDepthStencilView(leftDepth.Get(), &dsvDesc, &leftDsv)), "Create left DSV");
    Check(SUCCEEDED(device->CreateDepthStencilView(rightDepth.Get(), &dsvDesc, &rightDsv)), "Create right DSV");

    ComPtr<ID3D11RenderTargetView> leftColorRtv, rightColorRtv, leftMvRtv, rightMvRtv;
    Check(SUCCEEDED(device->CreateRenderTargetView(leftColor.Get(), nullptr, &leftColorRtv)), "Create left color RTV");
    Check(SUCCEEDED(device->CreateRenderTargetView(rightColor.Get(), nullptr, &rightColorRtv)), "Create right color RTV");
    Check(SUCCEEDED(device->CreateRenderTargetView(leftMv.Get(), nullptr, &leftMvRtv)), "Create left MV RTV");
    Check(SUCCEEDED(device->CreateRenderTargetView(rightMv.Get(), nullptr, &rightMvRtv)), "Create right MV RTV");

    auto captureEye = [&](uint32_t eye, uint64_t frameNum, ID3D11RenderTargetView* colorRtv, ID3D11RenderTargetView* mvRtv, ID3D11DepthStencilView* dsv) {
        auto* cap = bridge.EyeCapture(eye);
        cap->BeginEye(frameNum, eye);
        ID3D11RenderTargetView* rtvs[1] = {colorRtv};
        cap->OnOMSetRenderTargets(ctx.Get(), 1, rtvs, dsv);
        cap->OnClearDepthStencilView(ctx.Get(), dsv, D3D11_CLEAR_DEPTH, 0.0f); // reversed-Z
        cap->OnDraw(ctx.Get(), 300, 1);
        cap->OnDraw(ctx.Get(), 600, 1);
        // Dedicated 2-channel motion vector pass
        ID3D11RenderTargetView* mvRtvs[1] = {mvRtv};
        cap->OnOMSetRenderTargets(ctx.Get(), 1, mvRtvs, dsv);
        cap->OnDraw(ctx.Get(), 3, 1);
        Check(bridge.FinishEyeCapture(eye, frameNum, ctx.Get(), 0.1f, 500.0f), "FinishEyeCapture D3D11");
    };

    // Frame 2: depth layer attaches to OpenXR D3D11Frame; SpaceWarp skips (no prev depth history yet).
    captureEye(0, 2, leftColorRtv.Get(), leftMvRtv.Get(), leftDsv.Get());
    captureEye(1, 2, rightColorRtv.Get(), rightMvRtv.Get(), rightDsv.Get());

    DepthPair dp2{};
    Check(bridge.BuildDepthPair(2, dp2) && dp2.left != nullptr && dp2.right != nullptr && dp2.reversed == 1u,
          "BuildDepthPair succeeds for frame 2");
    xr.displayTime = 2000000;
    {
        BridgedSource11 src{};
        src.eyes = {leftColor.Get(), rightColor.Get(), EyeEncoding::Typed, dp2};
        auto rep = xrFrame.Run(1, 2, src);
        Check(rep.protocol.outcome == Outcome::Submitted && xr.lastEndHadDepth,
              "D3D11Frame attaches XR_KHR_composition_layer_depth");
        Check(xr.lastDepthSwapchain == xr.depthSwapchain && xr.lastNearZ == 500.0f && xr.lastFarZ == 0.1f,
              "D3D11 reversed-Z clip planes match OpenXR spec");
    }

    MotionVectorCaptureDescriptor swDescs[2]{};
    bool frameSkip = false;
    SpaceWarpConvertOptions swOpts{};
    swOpts.hasVerifiedSameSurfaceDepthHistory = true;
    Check(bridge.ConvertSpaceWarpMotion(2, ctx.Get(), swDest.Get(), swOpts, swDescs, frameSkip),
          "ConvertSpaceWarpMotion frame 2 succeeds");
    Check(frameSkip, "Frame 2 without previous depth history sets frameSkip=true");

    // Frame 3 (consecutive): unverified history fails closed (frameSkip=true); verified history yields SpaceWarpRgba16F!
    captureEye(0, 3, leftColorRtv.Get(), leftMvRtv.Get(), leftDsv.Get());
    captureEye(1, 3, rightColorRtv.Get(), rightMvRtv.Get(), rightDsv.Get());
    SpaceWarpConvertOptions unverifiedOpts{};
    unverifiedOpts.hasVerifiedSameSurfaceDepthHistory = false;
    Check(bridge.ConvertSpaceWarpMotion(3, ctx.Get(), swDest.Get(), unverifiedOpts, swDescs, frameSkip),
          "ConvertSpaceWarpMotion frame 3 unverified succeeds");
    Check(frameSkip, "Unverified depth history fails closed with frameSkip=true");

    // Frame 4 (consecutive + verified): emits verified SpaceWarpRgba16F with frameSkip=false!
    captureEye(0, 4, leftColorRtv.Get(), leftMvRtv.Get(), leftDsv.Get());
    captureEye(1, 4, rightColorRtv.Get(), rightMvRtv.Get(), rightDsv.Get());
    Check(bridge.ConvertSpaceWarpMotion(4, ctx.Get(), swDest.Get(), swOpts, swDescs, frameSkip),
          "ConvertSpaceWarpMotion frame 4 verified succeeds");
    Check(!frameSkip &&
          swDescs[0].valid && swDescs[0].encoding == MotionVectorEncoding::SpaceWarpRgba16F &&
          swDescs[1].valid && swDescs[1].encoding == MotionVectorEncoding::SpaceWarpRgba16F,
          "Consecutive verified depth history produces SpaceWarpRgba16F with frameSkip=false");

    // 4. Stale frame / missing eye / Reset clears history.
    DepthPair staleDp{};
    Check(!bridge.BuildDepthPair(5, staleDp), "Stale frameNumber fails closed");
    bridge.Reset();
    captureEye(0, 5, leftColorRtv.Get(), leftMvRtv.Get(), leftDsv.Get());
    captureEye(1, 5, rightColorRtv.Get(), rightMvRtv.Get(), rightDsv.Get());
    Check(bridge.ConvertSpaceWarpMotion(5, ctx.Get(), swDest.Get(), swOpts, swDescs, frameSkip),
          "Post-Reset frame 5 runs");
    Check(frameSkip, "Reset cleared prior depth history so frame 5 sets frameSkip=true");

    // 5. Second-eye conversion failure must NOT publish eye 0's descriptor (transactional).
    {
        // Eye 0 uses dedicated 2-channel RG16F (converter succeeds on eye 0);
        // Eye 1 uses 4-channel RGBA16F (captured by D3D11DepthMotionCapture, then rejected inside converter_.Convert() on eye 1).
        auto non2ChRightMv = CreateTex(device.Get(), W, H, 1, DXGI_FORMAT_R16G16B16A16_FLOAT, D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE);
        ComPtr<ID3D11RenderTargetView> non2ChRightMvRtv;
        Check(SUCCEEDED(device->CreateRenderTargetView(non2ChRightMv.Get(), nullptr, &non2ChRightMvRtv)), "Create non2ChRightMv RTV");

        captureEye(0, 6, leftColorRtv.Get(), leftMvRtv.Get(), leftDsv.Get());
        captureEye(1, 6, rightColorRtv.Get(), non2ChRightMvRtv.Get(), rightDsv.Get());

        MotionVectorCaptureDescriptor failDescs[2]{};
        failDescs[0].valid = 1u;
        failDescs[1].valid = 1u;
        bool failSkip = false;
        Check(!bridge.ConvertSpaceWarpMotion(6, ctx.Get(), swDest.Get(), swOpts, failDescs, failSkip),
              "Second-eye conversion failure returns false");
        Check(failDescs[0].valid == 0u && failDescs[1].valid == 0u && failSkip,
              "Second-eye conversion failure leaves both output descriptors zeroed and frameSkip=true");
    }

    // 6. Typed depth formats (including switch-fallthrough D16_UNORM and D32_FLOAT) must NOT
    //    bypass the private submit copy, whereas R32_TYPELESS with required bind flags reuses
    //    the owned capture snapshot directly.
    {
        auto refCount = [](IUnknown* obj) -> ULONG {
            obj->AddRef();
            return obj->Release();
        };

        // R32_TYPELESS reuse check (held by submitDepthCopy + slot.snapshot + capture snapshot).
        DepthPair typelessDp{};
        Check(bridge.BuildDepthPair(6, typelessDp) && typelessDp.left != nullptr,
              "BuildDepthPair succeeds for R32_TYPELESS");
        Check(refCount(typelessDp.left) >= 3u,
              "R32_TYPELESS reuses capture snapshot without an extra private copy");

        // Typed D16_UNORM (falls through format switch) must allocate a private copy (refCount == 1).
        D3D11DepthSubmitConfig typedCfg{};
        typedCfg.enabled = true;
        typedCfg.enableSpaceWarp = false;
        typedCfg.capture.expectedWidth = W;
        typedCfg.capture.expectedHeight = H;
        typedCfg.capture.minSceneDrawCalls = 2;
        D3D11DepthMotionSubmitBridge typedBridge(device.Get(), typedCfg);

        auto leftD16 = CreateTex(device.Get(), W, H, 1, DXGI_FORMAT_D16_UNORM, D3D11_BIND_DEPTH_STENCIL);
        auto rightD16 = CreateTex(device.Get(), W, H, 1, DXGI_FORMAT_D16_UNORM, D3D11_BIND_DEPTH_STENCIL);
        ComPtr<ID3D11DepthStencilView> leftD16Dsv, rightD16Dsv;
        Check(SUCCEEDED(device->CreateDepthStencilView(leftD16.Get(), nullptr, &leftD16Dsv)), "Create left D16 DSV");
        Check(SUCCEEDED(device->CreateDepthStencilView(rightD16.Get(), nullptr, &rightD16Dsv)), "Create right D16 DSV");

        auto captureTypedEye = [&](uint32_t eye, uint64_t frameNum, ID3D11RenderTargetView* colorRtv, ID3D11DepthStencilView* dsv) {
            auto* cap = typedBridge.EyeCapture(eye);
            cap->BeginEye(frameNum, eye);
            ID3D11RenderTargetView* rtvs[1] = {colorRtv};
            cap->OnOMSetRenderTargets(ctx.Get(), 1, rtvs, dsv);
            cap->OnClearDepthStencilView(ctx.Get(), dsv, D3D11_CLEAR_DEPTH, 0.0f);
            cap->OnDraw(ctx.Get(), 300, 1);
            cap->OnDraw(ctx.Get(), 600, 1);
            Check(typedBridge.FinishEyeCapture(eye, frameNum, ctx.Get(), 0.1f, 500.0f), "FinishEyeCapture typed D16");
        };

        captureTypedEye(0, 1, leftColorRtv.Get(), leftD16Dsv.Get());
        captureTypedEye(1, 1, rightColorRtv.Get(), rightD16Dsv.Get());
        DepthPair d16Dp{};
        Check(typedBridge.BuildDepthPair(1, d16Dp) && d16Dp.left != nullptr && d16Dp.right != nullptr,
              "BuildDepthPair succeeds for typed D16_UNORM");
        Check(refCount(d16Dp.left) == 1u && refCount(d16Dp.right) == 1u,
              "Typed D16_UNORM allocates a private submit copy instead of reusing capture snapshot");
    }

    std::printf("D3D11DepthMotionSubmitBridgeContract: ALL PASSED\n");
    return 0;
}
