#include "../../src/OpenXrDepthMotionAbi.h"
#include "../../src/OpenXrDepthMotionCoordinator.h"
#include <cstdio>
#include <cstdlib>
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

XrResult XRAPI_CALL MockAcquire(XrSwapchain, const XrSwapchainImageAcquireInfo*, uint32_t* idx) {
    *idx = 0;
    return XR_SUCCESS;
}
XrResult XRAPI_CALL MockWaitImage(XrSwapchain, const XrSwapchainImageWaitInfo*) { return XR_SUCCESS; }
XrResult XRAPI_CALL MockRelease(XrSwapchain, const XrSwapchainImageReleaseInfo*) { return XR_SUCCESS; }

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
    if (fence->GetCompletedValue() < target) {
        Check(SUCCEEDED(fence->SetEventOnCompletion(target, evt)), "SetEventOnCompletion");
        WaitForSingleObject(evt, 5000);
    }
    CloseHandle(evt);
}

using FnIsEnvEnabled = int32_t(__cdecl*)();
using FnInit11 = int32_t(__cdecl*)(void*, const UgevrDepthSubmitConfigAbi*);
using FnInit12 = int32_t(__cdecl*)(void*, const UgevrDepthSubmitConfigAbi*);
using FnReadDiag = int32_t(__cdecl*)(UgevrDepthSubmitDiagnosticsAbi*);
using FnShutdown = int32_t(__cdecl*)(void*, uint32_t);

} // namespace

int main() {
    // 1. Env var defaults to OFF (fail-closed).
    _putenv_s("UGEVR_OPENXR_DEPTH_SUBMIT", "");
    Check(!ResolveOpenXrDepthSubmitEnabledFromEnv(), "UGEVR_OPENXR_DEPTH_SUBMIT defaults to OFF");
    _putenv_s("UGEVR_OPENXR_DEPTH_SUBMIT", "1");
    Check(ResolveOpenXrDepthSubmitEnabledFromEnv(), "UGEVR_OPENXR_DEPTH_SUBMIT activates on =1");
    _putenv_s("UGEVR_OPENXR_DEPTH_SUBMIT", "0");
    Check(!ResolveOpenXrDepthSubmitEnabledFromEnv(), "UGEVR_OPENXR_DEPTH_SUBMIT rejects =0");

    // Create real D3D11 WARP and D3D12 WARP devices.
    ComPtr<ID3D11Device> dev11;
    ComPtr<ID3D11DeviceContext> ctx11;
    D3D_FEATURE_LEVEL fl{};
    Check(SUCCEEDED(D3D11CreateDevice(
              nullptr, D3D_DRIVER_TYPE_WARP, nullptr, 0, nullptr, 0,
              D3D11_SDK_VERSION, &dev11, &fl, &ctx11)),
          "D3D11CreateDevice WARP");

    ComPtr<IDXGIFactory4> factory;
    Check(SUCCEEDED(CreateDXGIFactory1(IID_PPV_ARGS(&factory))), "CreateDXGIFactory1");
    ComPtr<IDXGIAdapter> warp;
    Check(SUCCEEDED(factory->EnumWarpAdapter(IID_PPV_ARGS(&warp))), "EnumWarpAdapter");
    ComPtr<ID3D12Device> dev12;
    Check(SUCCEEDED(D3D12CreateDevice(warp.Get(), D3D_FEATURE_LEVEL_11_0, IID_PPV_ARGS(&dev12))),
          "D3D12CreateDevice WARP");

    // 2. Disabled & missing-extension fail-closed checks (zero GPU bridges allocated).
    {
        OpenXrDepthMotionCoordinator coord;
        OpenXrDepthCoordinatorConfig offCfg{};
        offCfg.enabled = false;
        offCfg.depthExtensionEnabled = true;
        offCfg.spaceWarpExtensionEnabled = true;
        Check(coord.InitializeD3D12(dev12.Get(), offCfg), "Disabled init returns true no-op");
        Check(!coord.Active() && !coord.DepthActive() && !coord.SpaceWarpActive() &&
              coord.D3D12Bridge() == nullptr && coord.D3D11Bridge() == nullptr,
              "Disabled coordinator allocates zero GPU bridges");

        std::array<XrCompositionLayerProjectionView, 2> views{};
        views[0].type = XR_TYPE_COMPOSITION_LAYER_PROJECTION_VIEW;
        views[1].type = XR_TYPE_COMPOSITION_LAYER_PROJECTION_VIEW;
        OpenXrProjectionExtensions::AttachResult res{};
        Check(!coord.EmitD3D12ProjectionLayers({1, 1, 1000}, views, res) &&
              views[0].next == nullptr && views[1].next == nullptr,
              "Disabled EmitD3D12ProjectionLayers is a zero-cost no-op");

        // Missing XR_KHR_composition_layer_depth extension fails closed even when enabled=true.
        OpenXrDepthCoordinatorConfig noExtCfg{};
        noExtCfg.enabled = true;
        noExtCfg.depthExtensionEnabled = false;
        noExtCfg.spaceWarpExtensionEnabled = true;
        Check(coord.InitializeD3D11(dev11.Get(), noExtCfg), "Missing depth extension stays cleanly inactive");
        Check(!coord.Active() && !coord.DepthActive() && !coord.SpaceWarpActive() &&
              coord.D3D11Bridge() == nullptr,
              "Missing depth extension allocates zero GPU bridges and blocks SpaceWarp");
        Check(coord.Shutdown(), "Shutdown on inactive coordinator succeeds");
    }

    constexpr UINT W = 64, H = 64;

    // 3. Enabled D3D11 WARP depth + SpaceWarp pipeline through coordinator.
    {
        OpenXrDepthMotionCoordinator coord;
        OpenXrDepthCoordinatorConfig cfg{};
        cfg.enabled = true;
        cfg.depthExtensionEnabled = true;
        cfg.spaceWarpExtensionEnabled = true;
        cfg.expectedWidth = W;
        cfg.expectedHeight = H;
        cfg.minSceneDrawCalls = 2;
        Check(coord.InitializeD3D11(dev11.Get(), cfg), "InitializeD3D11 enabled");
        Check(coord.Active() && coord.DepthActive() && coord.SpaceWarpActive() &&
              coord.D3D11Bridge() != nullptr && coord.D3D12Bridge() == nullptr,
              "D3D11 coordinator active");

        auto leftColor = CreateTex11(dev11.Get(), W, H, 1, DXGI_FORMAT_R8G8B8A8_UNORM, D3D11_BIND_RENDER_TARGET);
        auto rightColor = CreateTex11(dev11.Get(), W, H, 1, DXGI_FORMAT_R8G8B8A8_UNORM, D3D11_BIND_RENDER_TARGET);
        auto leftDepth = CreateTex11(dev11.Get(), W, H, 1, DXGI_FORMAT_R32_TYPELESS, D3D11_BIND_DEPTH_STENCIL | D3D11_BIND_SHADER_RESOURCE);
        auto rightDepth = CreateTex11(dev11.Get(), W, H, 1, DXGI_FORMAT_R32_TYPELESS, D3D11_BIND_DEPTH_STENCIL | D3D11_BIND_SHADER_RESOURCE);
        auto leftMv = CreateTex11(dev11.Get(), W, H, 1, DXGI_FORMAT_R16G16_FLOAT, D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE);
        auto rightMv = CreateTex11(dev11.Get(), W, H, 1, DXGI_FORMAT_R16G16_FLOAT, D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE);
        auto swDest = CreateTex11(dev11.Get(), W, H, 2, DXGI_FORMAT_R16G16B16A16_FLOAT, D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE);

        D3D11_DEPTH_STENCIL_VIEW_DESC dsvDesc{};
        dsvDesc.Format = DXGI_FORMAT_D32_FLOAT;
        dsvDesc.ViewDimension = D3D11_DSV_DIMENSION_TEXTURE2D;
        ComPtr<ID3D11DepthStencilView> lDsv, rDsv;
        Check(SUCCEEDED(dev11->CreateDepthStencilView(leftDepth.Get(), &dsvDesc, &lDsv)), "Create lDsv");
        Check(SUCCEEDED(dev11->CreateDepthStencilView(rightDepth.Get(), &dsvDesc, &rDsv)), "Create rDsv");
        ComPtr<ID3D11RenderTargetView> lColRtv, rColRtv, lMvRtv, rMvRtv;
        Check(SUCCEEDED(dev11->CreateRenderTargetView(leftColor.Get(), nullptr, &lColRtv)), "lColRtv");
        Check(SUCCEEDED(dev11->CreateRenderTargetView(rightColor.Get(), nullptr, &rColRtv)), "rColRtv");
        Check(SUCCEEDED(dev11->CreateRenderTargetView(leftMv.Get(), nullptr, &lMvRtv)), "lMvRtv");
        Check(SUCCEEDED(dev11->CreateRenderTargetView(rightMv.Get(), nullptr, &rMvRtv)), "rMvRtv");

        auto* bridge = coord.D3D11Bridge();
        auto capture11 = [&](uint32_t eye, uint64_t frameNum, ID3D11RenderTargetView* cRtv, ID3D11RenderTargetView* mRtv, ID3D11DepthStencilView* dsv) {
            auto* cap = bridge->EyeCapture(eye);
            cap->BeginEye(frameNum, eye);
            cap->OnOMSetRenderTargets(ctx11.Get(), 1, &cRtv, dsv);
            cap->OnClearDepthStencilView(ctx11.Get(), dsv, D3D11_CLEAR_DEPTH, 0.0f);
            cap->OnDraw(ctx11.Get(), 300, 1);
            cap->OnDraw(ctx11.Get(), 600, 1);
            cap->OnOMSetRenderTargets(ctx11.Get(), 1, &mRtv, dsv);
            cap->OnDraw(ctx11.Get(), 3, 1);
            Check(bridge->FinishEyeCapture(eye, frameNum, ctx11.Get(), 0.1f, 500.0f), "FinishEyeCapture11");
        };

        capture11(0, 1, lColRtv.Get(), lMvRtv.Get(), lDsv.Get());
        capture11(1, 1, rColRtv.Get(), rMvRtv.Get(), rDsv.Get());
        DepthPair dp{};
        Check(bridge->BuildDepthPair(1, dp) && dp.left != nullptr && dp.right != nullptr, "D3D11 BuildDepthPair");
        MotionVectorCaptureDescriptor swDescs[2]{};
        bool frameSkip = false;
        SpaceWarpConvertOptions swOpts{};
        swOpts.hasVerifiedSameSurfaceDepthHistory = true;
        Check(bridge->ConvertSpaceWarpMotion(1, ctx11.Get(), swDest.Get(), swOpts, swDescs, frameSkip) && frameSkip,
              "D3D11 SpaceWarp frame 1 skips without prior history");

        capture11(0, 2, lColRtv.Get(), lMvRtv.Get(), lDsv.Get());
        capture11(1, 2, rColRtv.Get(), rMvRtv.Get(), rDsv.Get());
        Check(bridge->ConvertSpaceWarpMotion(2, ctx11.Get(), swDest.Get(), swOpts, swDescs, frameSkip) && !frameSkip,
              "D3D11 SpaceWarp frame 2 succeeds with verified consecutive history");

        const auto diag = coord.Diagnostics();
        Check(diag.backend == GraphicsApi::D3D11 && diag.depthSubmissions == 1 && diag.spaceWarpSubmissions == 2,
              "D3D11 coordinator diagnostics match");
        Check(coord.Shutdown() && !coord.Active() && coord.D3D11Bridge() == nullptr, "D3D11 clean shutdown");
    }

    // 4. Enabled D3D12 WARP depth + SpaceWarp composition layer emission + clean proven shutdown.
    D3D12_COMMAND_QUEUE_DESC qd{};
    qd.Type = D3D12_COMMAND_LIST_TYPE_DIRECT;
    ComPtr<ID3D12CommandQueue> queue12;
    Check(SUCCEEDED(dev12->CreateCommandQueue(&qd, IID_PPV_ARGS(&queue12))), "CreateCommandQueue D3D12");
    {
        OpenXrDepthMotionCoordinator coord;
        OpenXrDepthCoordinatorConfig cfg{};
        cfg.enabled = true;
        cfg.depthExtensionEnabled = true;
        cfg.spaceWarpExtensionEnabled = true;
        cfg.expectedWidth = W;
        cfg.expectedHeight = H;
        cfg.minSceneDrawCalls = 2;
        Check(coord.InitializeD3D12(dev12.Get(), cfg), "InitializeD3D12 enabled");
        Check(coord.Active() && coord.DepthActive() && coord.SpaceWarpActive() && coord.D3D12Bridge() != nullptr,
              "D3D12 coordinator active");

        ComPtr<ID3D12CommandAllocator> alloc;
        ComPtr<ID3D12GraphicsCommandList> cmd;
        ComPtr<ID3D12Fence> fence;
        uint64_t fenceVal = 0;
        Check(SUCCEEDED(dev12->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&alloc))), "alloc");
        Check(SUCCEEDED(dev12->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, alloc.Get(), nullptr, IID_PPV_ARGS(&cmd))), "cmd");
        Check(SUCCEEDED(dev12->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&fence))), "fence");

        D3D12_DESCRIPTOR_HEAP_DESC hd{};
        hd.Type = D3D12_DESCRIPTOR_HEAP_TYPE_DSV;
        hd.NumDescriptors = 2;
        ComPtr<ID3D12DescriptorHeap> heap;
        Check(SUCCEEDED(dev12->CreateDescriptorHeap(&hd, IID_PPV_ARGS(&heap))), "dsv heap");
        const UINT inc = dev12->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_DSV);
        D3D12_CPU_DESCRIPTOR_HANDLE lDsv = heap->GetCPUDescriptorHandleForHeapStart();
        D3D12_CPU_DESCRIPTOR_HANDLE rDsv{lDsv.ptr + inc};

        auto lDepth = CreateTex12(dev12.Get(), W, H, 1, DXGI_FORMAT_D32_FLOAT, D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL, D3D12_RESOURCE_STATE_DEPTH_WRITE);
        auto rDepth = CreateTex12(dev12.Get(), W, H, 1, DXGI_FORMAT_D32_FLOAT, D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL, D3D12_RESOURCE_STATE_DEPTH_WRITE);
        auto lMv = CreateTex12(dev12.Get(), W, H, 1, DXGI_FORMAT_R16G16B16A16_FLOAT, D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET, D3D12_RESOURCE_STATE_RENDER_TARGET);
        auto rMv = CreateTex12(dev12.Get(), W, H, 1, DXGI_FORMAT_R16G16B16A16_FLOAT, D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET, D3D12_RESOURCE_STATE_RENDER_TARGET);
        auto depthSwap = CreateTex12(dev12.Get(), W, H, 2, DXGI_FORMAT_D32_FLOAT, D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL, D3D12_RESOURCE_STATE_DEPTH_WRITE);
        auto mvSwap = CreateTex12(dev12.Get(), W, H, 2, DXGI_FORMAT_R16G16B16A16_FLOAT, D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET, D3D12_RESOURCE_STATE_RENDER_TARGET);

        auto* bridge = coord.D3D12Bridge();
        const uint64_t capFence = fenceVal + 1;
        auto record12 = [&](uint32_t eye, ID3D12Resource* tex, D3D12_CPU_DESCRIPTOR_HANDLE dsv) {
            auto* cap = bridge->EyeCapture(eye);
            cap->OnCreateResourceState(tex, D3D12_RESOURCE_STATE_DEPTH_WRITE);
            D3D12_DEPTH_STENCIL_VIEW_DESC dsvDesc{};
            dsvDesc.Format = DXGI_FORMAT_D32_FLOAT;
            dsvDesc.ViewDimension = D3D12_DSV_DIMENSION_TEXTURE2D;
            dev12->CreateDepthStencilView(tex, &dsvDesc, dsv);
            cap->OnCreateDepthStencilView(tex, &dsvDesc, dsv);
            cap->BeginEye(1, eye);
            cap->OnOMSetRenderTargets(0, nullptr, FALSE, &dsv);
            cap->OnClearDepthStencilView(cmd.Get(), dsv, D3D12_CLEAR_FLAG_DEPTH, 0.0f);
            cap->OnDraw(300, 1);
            cap->OnDraw(600, 1);
            Check(bridge->FinishEyeCapture(eye, 1, cmd.Get(), capFence, 0.1f, 500.0f), "FinishEyeCapture12");
        };
        record12(0, lDepth.Get(), lDsv);
        record12(1, rDepth.Get(), rDsv);
        Check(SUCCEEDED(cmd->Close()), "cmd->Close");
        ID3D12CommandList* lists[] = {cmd.Get()};
        queue12->ExecuteCommandLists(1, lists);
        fenceVal = capFence;
        Check(SUCCEEDED(queue12->Signal(fence.Get(), fenceVal)), "Signal capFence");

        MotionVectorCaptureDescriptor verifiedMv{};
        verifiedMv.valid = 1u;
        verifiedMv.target.width = W;
        verifiedMv.target.height = H;
        verifiedMv.target.dxgiFormat = static_cast<uint32_t>(DXGI_FORMAT_R16G16B16A16_FLOAT);
        verifiedMv.encoding = MotionVectorEncoding::SpaceWarpRgba16F;
        Check(bridge->SetVerifiedSpaceWarpMotion(0, 1, lMv.Get(), D3D12_RESOURCE_STATE_RENDER_TARGET, verifiedMv), "SetVerifiedMv 0");
        Check(bridge->SetVerifiedSpaceWarpMotion(1, 1, rMv.Get(), D3D12_RESOURCE_STATE_RENDER_TARGET, verifiedMv), "SetVerifiedMv 1");

        XrSession fakeSession = reinterpret_cast<XrSession>(0x5501);
        XrSwapchainImageD3D12KHR dImg{XR_TYPE_SWAPCHAIN_IMAGE_D3D12_KHR, nullptr, depthSwap.Get()};
        XrSwapchainImageD3D12KHR mImg{XR_TYPE_SWAPCHAIN_IMAGE_D3D12_KHR, nullptr, mvSwap.Get()};
        ugevr::d3d12::OpenXrSwapchainBinding dBind{fakeSession, reinterpret_cast<XrSwapchain>(0x6601), MockAcquire, MockWaitImage, MockRelease, &dImg, 1, D3D12_RESOURCE_STATE_DEPTH_WRITE};
        ugevr::d3d12::OpenXrSwapchainBinding mBind{fakeSession, reinterpret_cast<XrSwapchain>(0x6602), MockAcquire, MockWaitImage, MockRelease, &mImg, 1, D3D12_RESOURCE_STATE_RENDER_TARGET};

        Frame f{1, 1, 1000000};
        SpaceWarpPoseDelta delta{};
        delta.qw = 1.0f;
        Check(bridge->PrepareFrameForSubmit(f, fakeSession, queue12.Get(), dBind, &mBind, &delta, fence.Get(), fenceVal),
              "PrepareFrameForSubmit D3D12");

        std::array<XrCompositionLayerProjectionView, 2> views{};
        views[0].type = XR_TYPE_COMPOSITION_LAYER_PROJECTION_VIEW;
        views[1].type = XR_TYPE_COMPOSITION_LAYER_PROJECTION_VIEW;
        OpenXrProjectionExtensions::AttachResult attached{};
        Check(coord.EmitD3D12ProjectionLayers(f, views, attached), "EmitD3D12ProjectionLayers succeeds");
        Check(attached.depthAttached && attached.spaceWarpAttached, "Both depth and SpaceWarp layers attached");
        Check(views[0].next != nullptr && views[1].next != nullptr, "Projection views have pNext chains");

        WaitQueueIdle12(queue12.Get(), fence.Get(), fenceVal);
        Check(coord.Shutdown(queue12.Get(), 5000) && !coord.Active() && coord.D3D12Bridge() == nullptr,
              "D3D12 coordinator clean proven shutdown");

        // 4b. Failed-drain-then-successful-retry regression: wrong queue or timeout
        //     quiesces the coordinator without destroying the bridge or losing pending-work diagnostics,
        //     then a subsequent retry on the submitting queue succeeds and releases cleanly.
        Check(coord.InitializeD3D12(dev12.Get(), cfg), "Re-initialize D3D12 for retry drain test");
        bridge = coord.D3D12Bridge();
        Check(SUCCEEDED(alloc->Reset()), "alloc->Reset retry");
        Check(SUCCEEDED(cmd->Reset(alloc.Get(), nullptr)), "cmd->Reset retry");
        const uint64_t retryCapFence = fenceVal + 1;
        record12(0, lDepth.Get(), lDsv);
        record12(1, rDepth.Get(), rDsv);
        Check(SUCCEEDED(cmd->Close()), "cmd->Close retry");

        // Gate queue12 behind an unsignaled fence so the copy remains in flight.
        ComPtr<ID3D12Fence> gateFence;
        Check(SUCCEEDED(dev12->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&gateFence))), "Create gateFence");
        Check(SUCCEEDED(queue12->Wait(gateFence.Get(), 1)), "Queue12->Wait(gateFence, 1)");
        queue12->ExecuteCommandLists(1, lists);
        fenceVal = retryCapFence;
        Check(SUCCEEDED(queue12->Signal(fence.Get(), fenceVal)), "Signal retryCapFence");

        Frame f2{1, 1, 2000000};
        Check(bridge->PrepareFrameForSubmit(f2, fakeSession, queue12.Get(), dBind, nullptr, nullptr, fence.Get(), fenceVal),
              "PrepareFrameForSubmit behind gateFence");

        // Create an unrelated queue and attempt Shutdown() on it -> must fail closed and preserve custody.
        ComPtr<ID3D12CommandQueue> unrelatedQueue;
        Check(SUCCEEDED(dev12->CreateCommandQueue(&qd, IID_PPV_ARGS(&unrelatedQueue))), "Create unrelatedQueue");
        Check(!coord.Shutdown(unrelatedQueue.Get(), 5000), "Shutdown on wrong queue fails closed");
        Check(!coord.Active() && coord.Draining() && coord.D3D12Bridge() == nullptr,
              "Failed drain quiesces coordinator (no new work admitted)");
        const auto drainingDiag = coord.Diagnostics();
        Check(!drainingDiag.active && drainingDiag.hasUnprovenGpuWork && drainingDiag.inFlightCopyResources > 0,
              "Failed drain preserves bridge custody and pending-work diagnostics");
        Check(!coord.InitializeD3D12(dev12.Get(), cfg), "Re-init refused while draining");

        // Timeout on the submitting queue while still gated -> also fails closed and stays retryable.
        Check(!coord.Shutdown(queue12.Get(), 5), "Shutdown times out while gated");
        Check(coord.Draining() && coord.Diagnostics().hasUnprovenGpuWork,
              "Timed-out drain keeps coordinator draining and retryable");

        // Release gateFence -> retry Shutdown() on submitting queue succeeds and clears state!
        Check(SUCCEEDED(gateFence->Signal(1)), "Signal gateFence");
        Check(coord.Shutdown(queue12.Get(), 5000), "Retry Shutdown succeeds on submitting queue");
        const auto afterRetryDiag = coord.Diagnostics();
        Check(!coord.Active() && !coord.Draining() && !afterRetryDiag.hasUnprovenGpuWork &&
              afterRetryDiag.inFlightCopyResources == 0,
              "Successful retry drain clears draining state and releases GPU custody");
    }

    // 5. Dynamic C-ABI DLL contract check against the real artifact name UgevrOpenXrDepthMotion.dll.
    HMODULE mod = LoadLibraryW(L"UgevrOpenXrDepthMotion.dll");
    Check(mod != nullptr, "Load UgevrOpenXrDepthMotion.dll");
    auto fnEnv = reinterpret_cast<FnIsEnvEnabled>(GetProcAddress(mod, "UgevrDepth_IsEnvEnabled"));
    auto fnInit11 = reinterpret_cast<FnInit11>(GetProcAddress(mod, "UgevrDepth_InitializeD3D11"));
    auto fnInit12 = reinterpret_cast<FnInit12>(GetProcAddress(mod, "UgevrDepth_InitializeD3D12"));
    auto fnDiag = reinterpret_cast<FnReadDiag>(GetProcAddress(mod, "UgevrDepth_ReadDiagnostics"));
    auto fnShut = reinterpret_cast<FnShutdown>(GetProcAddress(mod, "UgevrDepth_Shutdown"));
    Check(fnEnv && fnInit11 && fnInit12 && fnDiag && fnShut, "Resolve all UgevrDepth_* C-ABI exports");

    _putenv_s("UGEVR_OPENXR_DEPTH_SUBMIT", "");
    Check(fnEnv() == 0, "C-ABI IsEnvEnabled defaults to 0");

    UgevrDepthSubmitConfigAbi badCfg{};
    badCfg.structSize = sizeof(badCfg) - 4;
    badCfg.abiVersion = UGEVR_DEPTH_ABI_VERSION;
    Check(fnInit11(dev11.Get(), &badCfg) == UGEVR_DEPTH_STRUCT_SIZE_MISMATCH, "C-ABI rejects bad structSize");

    badCfg.structSize = sizeof(badCfg);
    badCfg.abiVersion = UGEVR_DEPTH_ABI_VERSION + 1u;
    Check(fnInit12(dev12.Get(), &badCfg) == UGEVR_DEPTH_UNSUPPORTED_VERSION, "C-ABI rejects bad abiVersion");
    Check(fnDiag(nullptr) == UGEVR_DEPTH_INVALID_ARGUMENT, "C-ABI rejects null diagnostics");

    UgevrDepthSubmitConfigAbi okCfg{};
    okCfg.structSize = sizeof(okCfg);
    okCfg.abiVersion = UGEVR_DEPTH_ABI_VERSION;
    okCfg.enabled = 1u;
    okCfg.depthExtensionEnabled = 1u;
    okCfg.spaceWarpExtensionEnabled = 0u;
    okCfg.expectedWidth = W;
    okCfg.expectedHeight = H;
    okCfg.minSceneDrawCalls = 2u;
    Check(fnInit12(dev12.Get(), &okCfg) == UGEVR_DEPTH_OK, "C-ABI InitializeD3D12 succeeds");

    UgevrDepthSubmitDiagnosticsAbi abiDiag{};
    abiDiag.structSize = sizeof(abiDiag);
    abiDiag.abiVersion = UGEVR_DEPTH_ABI_VERSION;
    Check(fnDiag(&abiDiag) == UGEVR_DEPTH_OK &&
          abiDiag.active == 1u && abiDiag.depthActive == 1u && abiDiag.spaceWarpActive == 0u,
          "C-ABI ReadDiagnostics reports depth-only active");
    Check(fnShut(queue12.Get(), 5000) == UGEVR_DEPTH_OK, "C-ABI Shutdown succeeds");
    Check(fnDiag(&abiDiag) == UGEVR_DEPTH_OK && abiDiag.active == 0u, "C-ABI Shutdown clears active");

    FreeLibrary(mod);
    std::printf("OpenXrDepthMotionCoordinatorContract: ALL PASSED\n");
    return 0;
}
