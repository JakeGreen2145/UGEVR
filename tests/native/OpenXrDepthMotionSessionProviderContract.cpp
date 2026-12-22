#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <d3d11.h>
#include <d3d12.h>
#include <dxgi1_4.h>
#include <wrl/client.h>

#ifndef XR_USE_GRAPHICS_API_D3D11
#define XR_USE_GRAPHICS_API_D3D11
#endif
#ifndef XR_USE_GRAPHICS_API_D3D12
#define XR_USE_GRAPHICS_API_D3D12
#endif

#include "../../src/OpenXrDepthMotionSessionProvider.h"

#include <array>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>

using Microsoft::WRL::ComPtr;
using namespace ugevr::openxr;
using namespace ugevr::depth;
using namespace ugevr::d3d12;

namespace {

void Check(bool cond, const char* msg) {
    if (!cond) {
        std::fprintf(stderr, "FAIL: %s\n", msg);
        std::exit(1);
    }
}

XrExtensionProperties MakeExt(const char* name) {
    XrExtensionProperties p{XR_TYPE_EXTENSION_PROPERTIES};
    strncpy_s(p.extensionName, sizeof(p.extensionName), name, _TRUNCATE);
    p.extensionVersion = 1;
    return p;
}

ComPtr<ID3D12Resource> CreateTex12(
    ID3D12Device* dev,
    UINT w,
    UINT h,
    DXGI_FORMAT fmt,
    D3D12_RESOURCE_FLAGS flags,
    D3D12_RESOURCE_STATES initState,
    const D3D12_CLEAR_VALUE* clearVal = nullptr) {
    D3D12_HEAP_PROPERTIES hp{};
    hp.Type = D3D12_HEAP_TYPE_DEFAULT;
    D3D12_RESOURCE_DESC rd{};
    rd.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D;
    rd.Width = w;
    rd.Height = h;
    rd.DepthOrArraySize = 1;
    rd.MipLevels = 1;
    rd.Format = fmt;
    rd.SampleDesc.Count = 1;
    rd.Flags = flags;
    ComPtr<ID3D12Resource> res;
    Check(SUCCEEDED(dev->CreateCommittedResource(
        &hp, D3D12_HEAP_FLAG_NONE, &rd, initState, clearVal, IID_PPV_ARGS(&res))),
        "CreateCommittedResource");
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

void TestExtensionDiscoveryAndSelection() {
    const XrExtensionProperties none[] = {
        MakeExt("XR_KHR_D3D11_enable"),
        MakeExt("XR_KHR_D3D12_enable"),
    };
    const auto supNone = DiscoverOpenXrDepthMotionExtensions(none, 2);
    Check(!supNone.depthSupported && !supNone.spaceWarpSupported, "Absent extensions discovered as false");
    Check(SelectOpenXrDepthMotionExtensions(true, supNone).empty(), "Absent depth selects zero extensions");

    // SpaceWarp advertised without depth must still select zero extensions (fail-closed).
    const XrExtensionProperties swOnly[] = { MakeExt(XR_FB_SPACE_WARP_EXTENSION_NAME) };
    const auto supSwOnly = DiscoverOpenXrDepthMotionExtensions(swOnly, 1);
    Check(!supSwOnly.depthSupported && supSwOnly.spaceWarpSupported, "SpaceWarp-only discovered accurately");
    Check(SelectOpenXrDepthMotionExtensions(true, supSwOnly).empty(), "SpaceWarp without depth selects nothing");

    const XrExtensionProperties both[] = {
        MakeExt(XR_KHR_COMPOSITION_LAYER_DEPTH_EXTENSION_NAME),
        MakeExt(XR_FB_SPACE_WARP_EXTENSION_NAME),
    };
    const auto supBoth = DiscoverOpenXrDepthMotionExtensions(both, 2);
    Check(supBoth.depthSupported && supBoth.spaceWarpSupported, "Both depth and SpaceWarp discovered");
    Check(SelectOpenXrDepthMotionExtensions(false, supBoth).empty(), "Disabled opt-in selects zero extensions");
    const auto selected = SelectOpenXrDepthMotionExtensions(true, supBoth);
    Check(selected.size() == 2, "Enabled opt-in selects both extensions when advertised");
}

void TestD3D11SessionProvider() {
    ComPtr<ID3D11Device> dev;
    ComPtr<ID3D11DeviceContext> ctx;
    D3D_FEATURE_LEVEL fl = D3D_FEATURE_LEVEL_11_0;
    Check(SUCCEEDED(D3D11CreateDevice(
        nullptr, D3D_DRIVER_TYPE_WARP, nullptr, 0, &fl, 1, D3D11_SDK_VERSION, &dev, nullptr, &ctx)),
        "D3D11CreateDevice WARP");

    const auto sessionA = reinterpret_cast<XrSession>(static_cast<uintptr_t>(0xA110));
    const auto sessionB = reinterpret_cast<XrSession>(static_cast<uintptr_t>(0xB220));
    const auto depthSc = reinterpret_cast<XrSwapchain>(static_cast<uintptr_t>(0xD110));
    const auto motionSc = reinterpret_cast<XrSwapchain>(static_cast<uintptr_t>(0xE110));

    OpenXrDepthMotionSessionProvider provider;

    // 1. Disabled & absent-extension paths are zero-cost no-ops.
    OpenXrDepthSessionBinding disabledBinding{};
    disabledBinding.optInEnabled = false;
    disabledBinding.session = sessionA;
    disabledBinding.enabledExtensions = {true, true};
    disabledBinding.depthSwapchain = depthSc;
    Check(provider.BindD3D11Session(dev.Get(), disabledBinding), "Disabled D3D11 bind is clean no-op");
    Check(!provider.Active() && provider.D3D11Bridge() == nullptr, "Disabled D3D11 provider stays inactive");

    OpenXrDepthSessionBinding noExtBinding = disabledBinding;
    noExtBinding.optInEnabled = true;
    noExtBinding.enabledExtensions = {false, true};
    Check(provider.BindD3D11Session(dev.Get(), noExtBinding), "Absent depth extension is clean no-op");
    Check(!provider.Active(), "Absent depth extension stays inactive");

    // 2. Missing device / session / swapchain fails closed.
    OpenXrDepthSessionBinding validBinding{};
    validBinding.optInEnabled = true;
    validBinding.session = sessionA;
    validBinding.enabledExtensions = {true, true};
    validBinding.depthSwapchain = depthSc;
    validBinding.motionSwapchain = motionSc;
    validBinding.expectedWidth = 80;
    validBinding.expectedHeight = 64;
    validBinding.minSceneDrawCalls = 2;

    Check(!provider.BindD3D11Session(nullptr, validBinding), "Null D3D11 device fails closed");
    OpenXrDepthSessionBinding noSession = validBinding;
    noSession.session = XR_NULL_HANDLE;
    Check(!provider.BindD3D11Session(dev.Get(), noSession), "Null XrSession fails closed");
    OpenXrDepthSessionBinding noSwapchain = validBinding;
    noSwapchain.depthSwapchain = XR_NULL_HANDLE;
    Check(!provider.BindD3D11Session(dev.Get(), noSwapchain), "Null depth swapchain fails closed");

    // 3. Valid bind + D3D11 composition-layer assembly (with unrelated third-party pNext preserved).
    Check(provider.BindD3D11Session(dev.Get(), validBinding), "Valid D3D11 bind succeeds");
    Check(provider.Active() && provider.DepthActive() && provider.SpaceWarpActive(),
        "D3D11 provider reports depth + SpaceWarp active");

    XrBaseInStructure unrelated{XR_TYPE_UNKNOWN, nullptr};
    std::array<XrCompositionLayerProjectionView, 2> views{};
    for (int i = 0; i < 2; ++i) {
        views[i].type = XR_TYPE_COMPOSITION_LAYER_PROJECTION_VIEW;
        views[i].next = &unrelated;
    }

    OpenXrD3D11LayerAssemblyInput layerIn{};
    layerIn.activeSession = sessionA;
    layerIn.predictedDisplayTime = 123456;
    layerIn.depthImageReleasedForFrame = true;
    layerIn.motionImageReleasedForFrame = true;
    layerIn.depthRect = {{0, 0}, {80, 64}};
    layerIn.motionRect = {{0, 0}, {80, 64}};
    for (int i = 0; i < 2; ++i) {
        layerIn.depth[i].valid = 1;
        layerIn.depth[i].target.width = 80;
        layerIn.depth[i].target.height = 64;
        layerIn.depth[i].calibration.nearMeters = 0.1f;
        layerIn.depth[i].calibration.farMeters = 100.0f;
        layerIn.depth[i].calibration.convention = DepthConvention::ReversedOneToZero;

        layerIn.motion[i].valid = 1;
        layerIn.motion[i].target.width = 80;
        layerIn.motion[i].target.height = 64;
        layerIn.motion[i].target.dxgiFormat = DXGI_FORMAT_R16G16B16A16_FLOAT;
        layerIn.motion[i].encoding = MotionVectorEncoding::SpaceWarpRgba16F;
    }

    OpenXrProjectionExtensions::AttachResult res{};
    Check(provider.AssembleD3D11FrameLayers(layerIn, views, res), "D3D11 layer assembly succeeds");
    Check(res.depthAttached && res.spaceWarpAttached, "D3D11 attaches both depth and SpaceWarp");

    // Wrong session must fail closed and unlink previously attached nodes while preserving unrelated tail!
    OpenXrD3D11LayerAssemblyInput wrongSession = layerIn;
    wrongSession.activeSession = sessionB;
    Check(!provider.AssembleD3D11FrameLayers(wrongSession, views, res), "Wrong session fails closed");
    Check(!res.depthAttached && !res.spaceWarpAttached, "Wrong session attaches nothing");
    Check(views[0].next == &unrelated && views[1].next == &unrelated,
        "Wrong session strips prior depth/SpaceWarp nodes and preserves unrelated tail");

    // Unreleased depth image must fail closed.
    OpenXrD3D11LayerAssemblyInput unreleased = layerIn;
    unreleased.depthImageReleasedForFrame = false;
    Check(!provider.AssembleD3D11FrameLayers(unreleased, views, res), "Unreleased depth image fails closed");

    // Re-attach, then shut down provider and verify inactive refusal unlinks stale D3D11 nodes!
    Check(provider.AssembleD3D11FrameLayers(layerIn, views, res) && res.depthAttached,
        "D3D11 re-attach succeeds before shutdown");
    Check(provider.Shutdown(nullptr, 5000) && !provider.Active(), "D3D11 clean shutdown succeeds");
    Check(!provider.AssembleD3D11FrameLayers(layerIn, views, res), "Inactive D3D11 provider fails closed");
    Check(views[0].next == &unrelated && views[1].next == &unrelated,
        "Inactive D3D11 refusal strips prior depth/SpaceWarp nodes and preserves unrelated tail");

    const auto diag = provider.Diagnostics();
    Check(diag.depthLayersEmitted == 2 && diag.spaceWarpLayersEmitted == 2 && diag.providerFailClosedCount >= 5,
        "D3D11 diagnostics track emissions and fail-closed count");
}

void TestD3D12SessionProvider() {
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
    if (SUCCEEDED(dev.As(&infoQueue))) {
        infoQueue->ClearStoredMessages();
    }

    D3D12_COMMAND_QUEUE_DESC qd{};
    qd.Type = D3D12_COMMAND_LIST_TYPE_DIRECT;
    ComPtr<ID3D12CommandQueue> submitQueue;
    ComPtr<ID3D12CommandQueue> otherQueue;
    Check(SUCCEEDED(dev->CreateCommandQueue(&qd, IID_PPV_ARGS(&submitQueue))), "Create submitQueue");
    Check(SUCCEEDED(dev->CreateCommandQueue(&qd, IID_PPV_ARGS(&otherQueue))), "Create otherQueue");

    ComPtr<ID3D12Fence> fence;
    Check(SUCCEEDED(dev->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&fence))), "CreateFence");
    uint64_t fenceVal = 0;

    const auto session = reinterpret_cast<XrSession>(static_cast<uintptr_t>(0xD120));
    const auto wrongSession = reinterpret_cast<XrSession>(static_cast<uintptr_t>(0xD121));
    const auto depthSc = reinterpret_cast<XrSwapchain>(static_cast<uintptr_t>(0xD122));
    const auto motionSc = reinterpret_cast<XrSwapchain>(static_cast<uintptr_t>(0xD123));

    OpenXrDepthMotionSessionProvider provider;

    OpenXrDepthSessionBinding binding{};
    binding.optInEnabled = true;
    binding.session = session;
    binding.enabledExtensions = {true, true};
    binding.depthSwapchain = depthSc;
    binding.motionSwapchain = motionSc;
    binding.expectedWidth = 80;
    binding.expectedHeight = 64;
    binding.minSceneDrawCalls = 2;

    // Missing submit queue fails closed.
    Check(!provider.BindD3D12Session(dev.Get(), nullptr, binding), "Null D3D12 submit queue fails closed");
    Check(provider.BindD3D12Session(dev.Get(), submitQueue.Get(), binding), "Valid D3D12 bind succeeds");
    Check(provider.Active() && provider.DepthActive() && provider.SpaceWarpActive(), "D3D12 provider active");

    auto* bridge = provider.D3D12Bridge();
    Check(bridge != nullptr, "D3D12 bridge exposed when active");

    // Record real D3D12 WARP depth + MV capture for both eyes.
    D3D12_DESCRIPTOR_HEAP_DESC dsvHeapDesc{};
    dsvHeapDesc.Type = D3D12_DESCRIPTOR_HEAP_TYPE_DSV;
    dsvHeapDesc.NumDescriptors = 2;
    ComPtr<ID3D12DescriptorHeap> dsvHeap;
    Check(SUCCEEDED(dev->CreateDescriptorHeap(&dsvHeapDesc, IID_PPV_ARGS(&dsvHeap))), "Create DSV heap");

    D3D12_DESCRIPTOR_HEAP_DESC rtvHeapDesc{};
    rtvHeapDesc.Type = D3D12_DESCRIPTOR_HEAP_TYPE_RTV;
    rtvHeapDesc.NumDescriptors = 4;
    ComPtr<ID3D12DescriptorHeap> rtvHeap;
    Check(SUCCEEDED(dev->CreateDescriptorHeap(&rtvHeapDesc, IID_PPV_ARGS(&rtvHeap))), "Create RTV heap");

    const UINT dsvInc = dev->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_DSV);
    const UINT rtvInc = dev->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_RTV);

    D3D12_CLEAR_VALUE colorClear{};
    colorClear.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
    colorClear.Color[0] = 0.0f;
    colorClear.Color[1] = 0.0f;
    colorClear.Color[2] = 0.0f;
    colorClear.Color[3] = 1.0f;

    D3D12_CLEAR_VALUE depthClear{};
    depthClear.Format = DXGI_FORMAT_D32_FLOAT;
    depthClear.DepthStencil.Depth = 0.0f;

    ComPtr<ID3D12Resource> color[2], depth[2], mv[2];
    ComPtr<ID3D12CommandAllocator> alloc;
    Check(SUCCEEDED(dev->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&alloc))), "CreateAllocator");
    ComPtr<ID3D12GraphicsCommandList> cmd;
    Check(SUCCEEDED(dev->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, alloc.Get(), nullptr, IID_PPV_ARGS(&cmd))),
        "CreateCommandList");

    const Frame frame{1, 1, 654321};

    for (uint32_t eye = 0; eye < 2; ++eye) {
        color[eye] = CreateTex12(dev.Get(), 80, 64, DXGI_FORMAT_R8G8B8A8_UNORM,
            D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET, D3D12_RESOURCE_STATE_COMMON, &colorClear);
        depth[eye] = CreateTex12(dev.Get(), 80, 64, DXGI_FORMAT_R32_TYPELESS,
            D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL, D3D12_RESOURCE_STATE_COMMON, &depthClear);
        mv[eye] = CreateTex12(dev.Get(), 80, 64, DXGI_FORMAT_R16G16B16A16_FLOAT,
            D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET, D3D12_RESOURCE_STATE_COMMON);

        D3D12_CPU_DESCRIPTOR_HANDLE colorRtv = rtvHeap->GetCPUDescriptorHandleForHeapStart();
        colorRtv.ptr += static_cast<SIZE_T>(eye * 2) * rtvInc;
        dev->CreateRenderTargetView(color[eye].Get(), nullptr, colorRtv);

        D3D12_CPU_DESCRIPTOR_HANDLE mvRtv = rtvHeap->GetCPUDescriptorHandleForHeapStart();
        mvRtv.ptr += static_cast<SIZE_T>(eye * 2 + 1) * rtvInc;
        dev->CreateRenderTargetView(mv[eye].Get(), nullptr, mvRtv);

        D3D12_DEPTH_STENCIL_VIEW_DESC dsvd{};
        dsvd.Format = DXGI_FORMAT_D32_FLOAT;
        dsvd.ViewDimension = D3D12_DSV_DIMENSION_TEXTURE2D;
        D3D12_CPU_DESCRIPTOR_HANDLE dsv = dsvHeap->GetCPUDescriptorHandleForHeapStart();
        dsv.ptr += static_cast<SIZE_T>(eye) * dsvInc;
        dev->CreateDepthStencilView(depth[eye].Get(), &dsvd, dsv);

        auto* cap = bridge->EyeCapture(eye);
        Check(cap != nullptr, "EyeCapture non-null");
        cap->OnCreateDepthStencilView(depth[eye].Get(), &dsvd, dsv);
        cap->OnCreateRenderTargetView(color[eye].Get(), nullptr, colorRtv);
        cap->OnCreateRenderTargetView(mv[eye].Get(), nullptr, mvRtv);
        cap->OnCreateResourceState(color[eye].Get(), D3D12_RESOURCE_STATE_COMMON);
        cap->OnCreateResourceState(depth[eye].Get(), D3D12_RESOURCE_STATE_COMMON);
        cap->OnCreateResourceState(mv[eye].Get(), D3D12_RESOURCE_STATE_COMMON);

        D3D12_RESOURCE_BARRIER barriers[3]{};
        barriers[0].Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
        barriers[0].Transition = {color[eye].Get(), 0, D3D12_RESOURCE_STATE_COMMON, D3D12_RESOURCE_STATE_RENDER_TARGET};
        barriers[1].Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
        barriers[1].Transition = {depth[eye].Get(), 0, D3D12_RESOURCE_STATE_COMMON, D3D12_RESOURCE_STATE_DEPTH_WRITE};
        barriers[2].Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
        barriers[2].Transition = {mv[eye].Get(), 0, D3D12_RESOURCE_STATE_COMMON, D3D12_RESOURCE_STATE_RENDER_TARGET};
        cmd->ResourceBarrier(3, barriers);
        cap->OnResourceBarriers(3, barriers);

        cap->BeginEye(frame.number, eye);
        const float clearColor[4] = {0.0f, 0.0f, 0.0f, 1.0f};
        cmd->ClearRenderTargetView(colorRtv, clearColor, 0, nullptr);
        cmd->ClearDepthStencilView(dsv, D3D12_CLEAR_FLAG_DEPTH, 0.0f, 0, 0, nullptr);
        cap->OnClearDepthStencilView(cmd.Get(), dsv, D3D12_CLEAR_FLAG_DEPTH, 0.0f);

        D3D12_CPU_DESCRIPTOR_HANDLE rtvs[2] = {colorRtv, mvRtv};
        cmd->OMSetRenderTargets(2, rtvs, FALSE, &dsv);
        cap->OnOMSetRenderTargets(2, rtvs, FALSE, &dsv);
        cap->OnDraw(36, 1);
        cap->OnDraw(36, 1);

        const uint64_t pendingFence = fenceVal + 1;
        Check(bridge->FinishEyeCapture(eye, frame.number, cmd.Get(), pendingFence, 0.1f, 100.0f),
            "FinishEyeCapture D3D12");

        MotionVectorCaptureDescriptor mvDesc{};
        mvDesc.valid = 1;
        mvDesc.target.width = 80;
        mvDesc.target.height = 64;
        mvDesc.target.dxgiFormat = DXGI_FORMAT_R16G16B16A16_FLOAT;
        mvDesc.encoding = MotionVectorEncoding::SpaceWarpRgba16F;
        Check(bridge->SetVerifiedSpaceWarpMotion(
            eye, frame.number, mv[eye].Get(), D3D12_RESOURCE_STATE_RENDER_TARGET, mvDesc),
            "SetVerifiedSpaceWarpMotion");
    }

    Check(SUCCEEDED(cmd->Close()), "Close cmd");
    ID3D12CommandList* lists[] = {cmd.Get()};
    submitQueue->ExecuteCommandLists(1, lists);
    WaitQueueIdle12(submitQueue.Get(), fence.Get(), fenceVal);

    // Create 2-slice array swapchain destination textures for depth & SpaceWarp motion.
    auto CreateArrayTex12 = [&](DXGI_FORMAT fmt, D3D12_RESOURCE_FLAGS flags,
                                D3D12_RESOURCE_STATES initState, const D3D12_CLEAR_VALUE* cv) {
        D3D12_HEAP_PROPERTIES hp{};
        hp.Type = D3D12_HEAP_TYPE_DEFAULT;
        D3D12_RESOURCE_DESC rd{};
        rd.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D;
        rd.Width = 80;
        rd.Height = 64;
        rd.DepthOrArraySize = 2;
        rd.MipLevels = 1;
        rd.Format = fmt;
        rd.SampleDesc.Count = 1;
        rd.Flags = flags;
        ComPtr<ID3D12Resource> res;
        Check(SUCCEEDED(dev->CreateCommittedResource(
            &hp, D3D12_HEAP_FLAG_NONE, &rd, initState, cv, IID_PPV_ARGS(&res))),
            "CreateArrayTex12");
        return res;
    };

    ComPtr<ID3D12Resource> depthScTex = CreateArrayTex12(
        DXGI_FORMAT_R32_TYPELESS, D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL,
        D3D12_RESOURCE_STATE_DEPTH_WRITE, &depthClear);
    ComPtr<ID3D12Resource> motionScTex = CreateArrayTex12(
        DXGI_FORMAT_R16G16B16A16_FLOAT, D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET,
        D3D12_RESOURCE_STATE_RENDER_TARGET, nullptr);

    XrSwapchainImageD3D12KHR depthImg{XR_TYPE_SWAPCHAIN_IMAGE_D3D12_KHR, nullptr, depthScTex.Get()};
    XrSwapchainImageD3D12KHR motionImg{XR_TYPE_SWAPCHAIN_IMAGE_D3D12_KHR, nullptr, motionScTex.Get()};

    auto fakeAcquire = [](XrSwapchain, const XrSwapchainImageAcquireInfo*, uint32_t* idx) -> XrResult {
        *idx = 0;
        return XR_SUCCESS;
    };
    auto fakeWait = [](XrSwapchain, const XrSwapchainImageWaitInfo*) -> XrResult { return XR_SUCCESS; };
    auto fakeRelease = [](XrSwapchain, const XrSwapchainImageReleaseInfo*) -> XrResult { return XR_SUCCESS; };

    OpenXrSwapchainBinding depthScBinding{};
    depthScBinding.ownerSession = session;
    depthScBinding.swapchain = depthSc;
    depthScBinding.acquire = fakeAcquire;
    depthScBinding.waitImage = fakeWait;
    depthScBinding.release = fakeRelease;
    depthScBinding.images = &depthImg;
    depthScBinding.imageCount = 1;
    depthScBinding.swapchainState = D3D12_RESOURCE_STATE_DEPTH_WRITE;

    OpenXrSwapchainBinding motionScBinding{};
    motionScBinding.ownerSession = session;
    motionScBinding.swapchain = motionSc;
    motionScBinding.acquire = fakeAcquire;
    motionScBinding.waitImage = fakeWait;
    motionScBinding.release = fakeRelease;
    motionScBinding.images = &motionImg;
    motionScBinding.imageCount = 1;
    motionScBinding.swapchainState = D3D12_RESOURCE_STATE_RENDER_TARGET;

    SpaceWarpPoseDelta poseDelta{};
    Check(bridge->PrepareFrameForSubmit(
        frame, session, submitQueue.Get(), depthScBinding, &motionScBinding, &poseDelta,
        fence.Get(), fenceVal),
        "PrepareFrameForSubmit");

    XrBaseInStructure unrelated12{XR_TYPE_UNKNOWN, nullptr};
    std::array<XrCompositionLayerProjectionView, 2> views{};
    for (int i = 0; i < 2; ++i) {
        views[i].type = XR_TYPE_COMPOSITION_LAYER_PROJECTION_VIEW;
        views[i].next = &unrelated12;
    }

    OpenXrProjectionExtensions::AttachResult res{};
    Check(!provider.AssembleD3D12FrameLayers(wrongSession, frame, views, res),
        "D3D12 wrong session fails closed");
    Check(views[0].next == &unrelated12 && views[1].next == &unrelated12,
        "Initial D3D12 refusal preserves unrelated tail");
    Check(provider.AssembleD3D12FrameLayers(session, frame, views, res),
        "D3D12 layer assembly succeeds");
    Check(res.depthAttached && res.spaceWarpAttached, "D3D12 attaches depth + SpaceWarp");
    Check(views[0].next != &unrelated12 && views[1].next != &unrelated12,
        "D3D12 attachment prepends depth/SpaceWarp nodes ahead of unrelated tail");

    // Refused frame on the exact same reused projection views MUST unlink stale D3D12 nodes
    // while preserving the unrelated caller extension node!
    Check(!provider.AssembleD3D12FrameLayers(wrongSession, frame, views, res),
        "D3D12 wrong session after attachment fails closed");
    Check(views[0].next == &unrelated12 && views[1].next == &unrelated12,
        "D3D12 wrong-session refusal strips stale nodes and preserves unrelated tail");

    // Re-attach, then test invalid displayTime refusal on the same reused views.
    Check(provider.AssembleD3D12FrameLayers(session, frame, views, res) && res.depthAttached,
        "D3D12 re-attach succeeds");
    Frame badTimeFrame = frame;
    badTimeFrame.displayTime = 0;
    Check(!provider.AssembleD3D12FrameLayers(session, badTimeFrame, views, res),
        "D3D12 invalid displayTime fails closed");
    Check(views[0].next == &unrelated12 && views[1].next == &unrelated12,
        "D3D12 invalid-displayTime refusal strips stale nodes and preserves unrelated tail");

    // Re-attach once more before shutdown so we also verify inactive refusal unlinks stale nodes.
    Check(provider.AssembleD3D12FrameLayers(session, frame, views, res) && res.depthAttached,
        "D3D12 re-attach before shutdown succeeds");

    // Shutdown on an unrelated queue must fail closed; retry with bound submitQueue succeeds.
    Check(!provider.Shutdown(otherQueue.Get(), 100), "Shutdown on unrelated queue fails closed");
    Check(provider.Shutdown(nullptr, 5000), "Retry Shutdown with bound submit queue succeeds");
    Check(!provider.Active() && !provider.Draining(), "Provider fully cleared after proven drain");
    Check(!provider.AssembleD3D12FrameLayers(session, frame, views, res),
        "Inactive D3D12 provider fails closed");
    Check(views[0].next == &unrelated12 && views[1].next == &unrelated12,
        "Inactive D3D12 refusal strips stale nodes and preserves unrelated tail");

    if (infoQueue) {
        const UINT64 count = infoQueue->GetNumStoredMessagesAllowedByRetrievalFilter();
        for (UINT64 i = 0; i < count; ++i) {
            SIZE_T len = 0;
            infoQueue->GetMessage(i, nullptr, &len);
            if (len > 0) {
                std::vector<uint8_t> buf(len);
                auto* msg = reinterpret_cast<D3D12_MESSAGE*>(buf.data());
                if (SUCCEEDED(infoQueue->GetMessage(i, msg, &len))) {
                    std::fprintf(stderr, "D3D12[%u]: %s\n", static_cast<unsigned>(msg->Severity), msg->pDescription);
                }
            }
        }
        Check(count == 0, "D3D12 debug layer reported zero errors");
    }
    std::printf("D3D12 debug layer: zero errors\n");
}

} // namespace

int main() {
    TestExtensionDiscoveryAndSelection();
    TestD3D11SessionProvider();
    TestD3D12SessionProvider();
    std::printf("OpenXrDepthMotionSessionProviderContract: ALL PASSED\n");
    return 0;
}
