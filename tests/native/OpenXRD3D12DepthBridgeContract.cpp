#include "../../src/OpenXRD3D12Instance.h"
#include "D3D12Warp.h"
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <string>
#include <vector>

using namespace ugevr::openxr;
using namespace ugevr::depth;

namespace {

struct ScriptedXr {
    bool advertiseDepth = false;
    bool advertiseSpaceWarp = false;
    uint32_t negotiatedExtCount = 0;
    bool negotiatedDepth = false;
    bool negotiatedSpaceWarp = false;

    ID3D12Device* device = nullptr;
    Resource swapchainImage;
    LUID adapterLuid{};
    int pollStep = 0;

    bool sawEndFrame = false;
    bool sawDepthOnBothEyes = false;
    bool sawSpaceWarpOnBothEyes = false;
    bool sawNullNextOnBothEyes = false;
};

ScriptedXr* gXr = nullptr;
const auto kInstance = reinterpret_cast<XrInstance>(uintptr_t{1});
const auto kSystem = static_cast<XrSystemId>(2);
const auto kSession = reinterpret_cast<XrSession>(uintptr_t{3});
const auto kSpace = reinterpret_cast<XrSpace>(uintptr_t{4});
const auto kColorChain = reinterpret_cast<XrSwapchain>(uintptr_t{5});
const auto kDepthChain = reinterpret_cast<XrSwapchain>(uintptr_t{6});
const auto kMotionChain = reinterpret_cast<XrSwapchain>(uintptr_t{7});

XrResult XRAPI_CALL EnumExts(const char*, uint32_t cap, uint32_t* count, XrExtensionProperties* out) {
    std::vector<const char*> names = {XR_KHR_D3D12_ENABLE_EXTENSION_NAME};
    if (gXr->advertiseDepth) names.push_back(XR_KHR_COMPOSITION_LAYER_DEPTH_EXTENSION_NAME);
    if (gXr->advertiseSpaceWarp) names.push_back(XR_FB_SPACE_WARP_EXTENSION_NAME);
    *count = static_cast<uint32_t>(names.size());
    if (cap) {
        CHECK(cap >= names.size());
        for (size_t i = 0; i < names.size(); ++i) {
            out[i] = {XR_TYPE_EXTENSION_PROPERTIES};
            strcpy_s(out[i].extensionName, names[i]);
            out[i].extensionVersion = 1;
        }
    }
    return XR_SUCCESS;
}

XrResult XRAPI_CALL CreateInst(const XrInstanceCreateInfo* info, XrInstance* out) {
    gXr->negotiatedExtCount = info->enabledExtensionCount;
    gXr->negotiatedDepth = false;
    gXr->negotiatedSpaceWarp = false;
    for (uint32_t i = 0; i < info->enabledExtensionCount; ++i) {
        if (std::strcmp(info->enabledExtensionNames[i], XR_KHR_COMPOSITION_LAYER_DEPTH_EXTENSION_NAME) == 0)
            gXr->negotiatedDepth = true;
        if (std::strcmp(info->enabledExtensionNames[i], XR_FB_SPACE_WARP_EXTENSION_NAME) == 0)
            gXr->negotiatedSpaceWarp = true;
    }
    *out = kInstance;
    return XR_SUCCESS;
}

XrResult XRAPI_CALL DestroyInst(XrInstance) { return XR_SUCCESS; }
XrResult XRAPI_CALL GetSys(XrInstance, const XrSystemGetInfo*, XrSystemId* out) { *out = kSystem; return XR_SUCCESS; }
XrResult XRAPI_CALL EnumViewConfigs(XrInstance, XrSystemId, uint32_t cap, uint32_t* count, XrViewConfigurationType* out) {
    *count = 1;
    if (cap) out[0] = XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO;
    return XR_SUCCESS;
}
XrResult XRAPI_CALL EnumViewConfigViews(XrInstance, XrSystemId, XrViewConfigurationType, uint32_t cap, uint32_t* count, XrViewConfigurationView* out) {
    *count = 2;
    if (cap >= 2) {
        for (int i = 0; i < 2; ++i) {
            out[i] = {XR_TYPE_VIEW_CONFIGURATION_VIEW, nullptr, width, width, height, height, 1, 1};
        }
    }
    return XR_SUCCESS;
}
XrResult XRAPI_CALL EnumBlends(XrInstance, XrSystemId, XrViewConfigurationType, uint32_t cap, uint32_t* count, XrEnvironmentBlendMode* out) {
    *count = 1;
    if (cap) out[0] = XR_ENVIRONMENT_BLEND_MODE_OPAQUE;
    return XR_SUCCESS;
}
XrResult XRAPI_CALL GetD3D12Reqs(XrInstance, XrSystemId, XrGraphicsRequirementsD3D12KHR* reqs) {
    reqs->adapterLuid = gXr->adapterLuid;
    reqs->minFeatureLevel = D3D_FEATURE_LEVEL_11_0;
    return XR_SUCCESS;
}
XrResult XRAPI_CALL CreateSess(XrInstance, const XrSessionCreateInfo*, XrSession* out) { *out = kSession; return XR_SUCCESS; }
XrResult XRAPI_CALL EnumFormats(XrSession, uint32_t cap, uint32_t* count, int64_t* out) {
    *count = 1;
    if (cap) out[0] = DXGI_FORMAT_R8G8B8A8_UNORM;
    return XR_SUCCESS;
}
XrResult XRAPI_CALL CreateSpc(XrSession, const XrReferenceSpaceCreateInfo*, XrSpace* out) { *out = kSpace; return XR_SUCCESS; }
XrResult XRAPI_CALL CreateSwap(XrSession, const XrSwapchainCreateInfo*, XrSwapchain* out) { *out = kColorChain; return XR_SUCCESS; }
XrResult XRAPI_CALL EnumImages(XrSwapchain, uint32_t cap, uint32_t* count, XrSwapchainImageBaseHeader* out) {
    *count = 1;
    if (cap) reinterpret_cast<XrSwapchainImageD3D12KHR*>(out)[0].texture = gXr->swapchainImage.Get();
    return XR_SUCCESS;
}
XrResult XRAPI_CALL PollEv(XrInstance, XrEventDataBuffer* buf) {
    constexpr XrSessionState seq[] = {
        XR_SESSION_STATE_IDLE,
        XR_SESSION_STATE_READY,
        XR_SESSION_STATE_SYNCHRONIZED,
        XR_SESSION_STATE_VISIBLE,
        XR_SESSION_STATE_FOCUSED,
    };
    if (gXr->pollStep >= 5) return XR_EVENT_UNAVAILABLE;
    auto* ev = reinterpret_cast<XrEventDataSessionStateChanged*>(buf);
    *ev = {XR_TYPE_EVENT_DATA_SESSION_STATE_CHANGED, nullptr, kSession, seq[gXr->pollStep], gXr->pollStep + 1};
    gXr->pollStep++;
    return XR_SUCCESS;
}
XrResult XRAPI_CALL BeginSess(XrSession, const XrSessionBeginInfo*) { return XR_SUCCESS; }
XrResult XRAPI_CALL EndSess(XrSession) { return XR_SUCCESS; }
XrResult XRAPI_CALL DestroySwap(XrSwapchain) { return XR_SUCCESS; }
XrResult XRAPI_CALL DestroySpc(XrSpace) { return XR_SUCCESS; }
XrResult XRAPI_CALL DestroySess(XrSession) { return XR_SUCCESS; }
XrResult XRAPI_CALL WaitFrm(XrSession, const XrFrameWaitInfo*, XrFrameState* st) {
    *st = {XR_TYPE_FRAME_STATE, nullptr, 1000, 11111111, XR_TRUE};
    return XR_SUCCESS;
}
XrResult XRAPI_CALL BeginFrm(XrSession, const XrFrameBeginInfo*) { return XR_SUCCESS; }
XrResult XRAPI_CALL LocateVws(XrSession, const XrViewLocateInfo*, XrViewState* st, uint32_t cap, uint32_t* count, XrView* out) {
    st->viewStateFlags = XR_VIEW_STATE_ORIENTATION_VALID_BIT | XR_VIEW_STATE_POSITION_VALID_BIT;
    *count = 2;
    if (cap >= 2) {
        for (int i = 0; i < 2; ++i) {
            out[i] = {XR_TYPE_VIEW, nullptr, {{0, 0, 0, 1}, {i ? 0.03f : -0.03f, 0, 0}}, {-0.5f, 0.5f, 0.5f, -0.5f}};
        }
    }
    return XR_SUCCESS;
}
XrResult XRAPI_CALL AcqImg(XrSwapchain, const XrSwapchainImageAcquireInfo*, uint32_t* idx) { *idx = 0; return XR_SUCCESS; }
XrResult XRAPI_CALL WaitImg(XrSwapchain, const XrSwapchainImageWaitInfo*) { return XR_SUCCESS; }
XrResult XRAPI_CALL RelImg(XrSwapchain, const XrSwapchainImageReleaseInfo*) { return XR_SUCCESS; }
XrResult XRAPI_CALL EndFrm(XrSession, const XrFrameEndInfo* info) {
    gXr->sawEndFrame = true;
    if (info->layerCount == 1 && info->layers && info->layers[0]->type == XR_TYPE_COMPOSITION_LAYER_PROJECTION) {
        const auto* proj = reinterpret_cast<const XrCompositionLayerProjection*>(info->layers[0]);
        bool allNull = true, allDepth = true, allSw = true;
        for (uint32_t eye = 0; eye < 2; ++eye) {
            const void* p = proj->views[eye].next;
            if (p != nullptr) allNull = false;
            bool hasD = false, hasSw = false;
            while (p) {
                const auto* hdr = static_cast<const XrBaseInStructure*>(p);
                if (hdr->type == XR_TYPE_COMPOSITION_LAYER_DEPTH_INFO_KHR) hasD = true;
                if (hdr->type == XR_TYPE_COMPOSITION_LAYER_SPACE_WARP_INFO_FB) hasSw = true;
                p = hdr->next;
            }
            if (!hasD) allDepth = false;
            if (!hasSw) allSw = false;
        }
        gXr->sawNullNextOnBothEyes = allNull;
        gXr->sawDepthOnBothEyes = allDepth;
        gXr->sawSpaceWarpOnBothEyes = allSw;
    }
    return XR_SUCCESS;
}

XrResult XRAPI_CALL GetProc(XrInstance, const char* name, PFN_xrVoidFunction* out) {
    auto set = [&](auto fn) { std::memcpy(out, &fn, sizeof(fn)); return XR_SUCCESS; };
    const std::string k(name);
    if (k == "xrEnumerateInstanceExtensionProperties") return set(EnumExts);
    if (k == "xrCreateInstance") return set(CreateInst);
    if (k == "xrDestroyInstance") return set(DestroyInst);
    if (k == "xrGetSystem") return set(GetSys);
    if (k == "xrEnumerateViewConfigurations") return set(EnumViewConfigs);
    if (k == "xrEnumerateViewConfigurationViews") return set(EnumViewConfigViews);
    if (k == "xrEnumerateEnvironmentBlendModes") return set(EnumBlends);
    if (k == "xrGetD3D12GraphicsRequirementsKHR") return set(GetD3D12Reqs);
    if (k == "xrCreateSession") return set(CreateSess);
    if (k == "xrEnumerateSwapchainFormats") return set(EnumFormats);
    if (k == "xrCreateReferenceSpace") return set(CreateSpc);
    if (k == "xrCreateSwapchain") return set(CreateSwap);
    if (k == "xrEnumerateSwapchainImages") return set(EnumImages);
    if (k == "xrPollEvent") return set(PollEv);
    if (k == "xrBeginSession") return set(BeginSess);
    if (k == "xrEndSession") return set(EndSess);
    if (k == "xrDestroySwapchain") return set(DestroySwap);
    if (k == "xrDestroySpace") return set(DestroySpc);
    if (k == "xrDestroySession") return set(DestroySess);
    if (k == "xrWaitFrame") return set(WaitFrm);
    if (k == "xrBeginFrame") return set(BeginFrm);
    if (k == "xrLocateViews") return set(LocateVws);
    if (k == "xrAcquireSwapchainImage") return set(AcqImg);
    if (k == "xrWaitSwapchainImage") return set(WaitImg);
    if (k == "xrReleaseSwapchainImage") return set(RelImg);
    if (k == "xrEndFrame") return set(EndFrm);
    return XR_ERROR_FUNCTION_UNSUPPORTED;
}

struct TestSource final : D3D12StereoSource {
    ID3D12CommandQueue* queue = nullptr;
    ID3D12Resource* left = nullptr;
    ID3D12Resource* right = nullptr;
    bool provideExtensions = false;
    bool useVerifiedSpaceWarp = true;
    XrSession ownerSession = kSession;
    int64_t displayTimeOffset = 0;
    bool depthReleased = true;
    bool motionReleased = true;

    D3D12Eyes Render(const Frame&, const std::array<XrView, 2>&) noexcept override {
        return {queue, {left, rt}, {right, rt}};
    }

    bool FillProjectionExtensions(const Frame& frame, D3D12ProjectionExtensions& ext) noexcept override {
        if (!provideExtensions) return false;
        ext.ownerSession = ownerSession;
        ext.frameDisplayTime = frame.displayTime + displayTimeOffset;
        ext.depthImageReleasedForFrame = depthReleased;
        ext.motionImageReleasedForFrame = motionReleased;
        ext.enableDepthLayer = true;
        ext.enableSpaceWarp = true;
        ext.depthSwapchain = kDepthChain;
        ext.motionSwapchain = kMotionChain;
        ext.depthRect = {{0, 0}, {static_cast<int32_t>(width), static_cast<int32_t>(height)}};
        ext.motionRect = ext.depthRect;
        for (int i = 0; i < 2; ++i) {
            ext.depth[i].valid = 1;
            ext.depth[i].calibration = {0.2f, 100.0f, 1.0f, DepthConvention::ReversedOneToZero, 0, 0};
            ext.motion[i].valid = 1;
            ext.motion[i].encoding = useVerifiedSpaceWarp
                ? MotionVectorEncoding::SpaceWarpRgba16F
                : MotionVectorEncoding::ScreenUvDelta;
            ext.motion[i].target.dxgiFormat = static_cast<uint32_t>(
                useVerifiedSpaceWarp ? DXGI_FORMAT_R16G16B16A16_FLOAT : DXGI_FORMAT_R16G16_FLOAT);
        }
        ext.appSpaceDelta.qw = 1.0f;
        return true;
    }
};

void RunScenario(
    ID3D12Device* device,
    ID3D12CommandQueue* queue,
    ID3D12Resource* left,
    ID3D12Resource* right,
    bool envOptIn,
    bool runtimeHasDepth,
    bool runtimeHasSpaceWarp,
    bool verifiedSpaceWarp,
    bool expectDepthAttached,
    bool expectSpaceWarpAttached,
    XrSession extOwnerSession = kSession,
    int64_t extDisplayTimeOffset = 0,
    bool extDepthReleased = true,
    bool extMotionReleased = true) {
    SetEnvironmentVariableW(L"UGEVR_OPENXR_DEPTH_HANDOFF", envOptIn ? L"1" : nullptr);

    ScriptedXr state{};
    state.advertiseDepth = runtimeHasDepth;
    state.advertiseSpaceWarp = runtimeHasSpaceWarp;
    state.device = device;
    state.adapterLuid = device->GetAdapterLuid();
    state.swapchainImage = Texture2D(device, 2);
    gXr = &state;

    uint64_t generation = 0;
    D3D12Instance instance(generation);
    CHECK(instance.Open(GetProc, DestroyInst));
    CHECK(instance.Status().depthEnabled == (envOptIn && runtimeHasDepth));
    CHECK(instance.Status().spaceWarpEnabled == (envOptIn && runtimeHasSpaceWarp));
    CHECK(instance.CreateSession(device, queue, DXGI_FORMAT_R8G8B8A8_UNORM));
    for (int i = 0; i < 5; ++i) CHECK(instance.Poll());
    const uint64_t gen = instance.Session()->generation;
    CHECK(gen > 0);

    TestSource source{};
    source.queue = queue;
    source.left = left;
    source.right = right;
    source.provideExtensions = true;
    source.useVerifiedSpaceWarp = verifiedSpaceWarp;
    source.ownerSession = extOwnerSession;
    source.displayTimeOffset = extDisplayTimeOffset;
    source.depthReleased = extDepthReleased;
    source.motionReleased = extMotionReleased;

    auto report = instance.Run(gen, 1, source);
    CHECK(report.protocol.outcome == Outcome::Submitted);
    CHECK(state.sawEndFrame);
    CHECK(state.sawDepthOnBothEyes == expectDepthAttached);
    CHECK(state.sawSpaceWarpOnBothEyes == expectSpaceWarpAttached);
    if (!expectDepthAttached && !expectSpaceWarpAttached) {
        CHECK(state.sawNullNextOnBothEyes);
    }

    while (instance.Fence() == ugevr::d3d12::Result::Pending) Sleep(1);
    CHECK(instance.Stop());
    gXr = nullptr;
}

} // namespace

int main() {
    ComPtr<IDXGIFactory4> factory;
    ComPtr<IDXGIAdapter> adapter;
    ComPtr<ID3D12Device> device;
    OK(CreateDXGIFactory1(IID_PPV_ARGS(&factory)));
    OK(factory->EnumWarpAdapter(IID_PPV_ARGS(&adapter)));
    OK(D3D12CreateDevice(adapter.Get(), D3D_FEATURE_LEVEL_11_0, IID_PPV_ARGS(&device)));
    auto queue = Queue(device.Get());
    auto left = Texture2D(device.Get(), 1);
    auto right = Texture2D(device.Get(), 1);

    // 1. Default OFF (env unset): even when runtime advertises both extensions, stays color-only!
    RunScenario(device.Get(), queue.Get(), left.Get(), right.Get(),
                false, true, true, true, false, false);

    // 2. Opt-in ON + runtime advertises both + verified SpaceWarp -> attaches Depth + SpaceWarp!
    RunScenario(device.Get(), queue.Get(), left.Get(), right.Get(),
                true, true, true, true, true, true);

    // 3. Opt-in ON + runtime advertises neither -> fails closed cleanly (color-only)!
    RunScenario(device.Get(), queue.Get(), left.Get(), right.Get(),
                true, false, false, true, false, false);

    // 4. Opt-in ON + runtime advertises both + raw 2ch ScreenUvDelta -> attaches Depth only, refuses SpaceWarp!
    RunScenario(device.Get(), queue.Get(), left.Get(), right.Get(),
                true, true, true, false, true, false);

    // 5. Wrong ownerSession -> fails closed to color-only!
    RunScenario(device.Get(), queue.Get(), left.Get(), right.Get(),
                true, true, true, true, false, false,
                reinterpret_cast<XrSession>(uintptr_t{999}));

    // 6. Stale frameDisplayTime -> fails closed to color-only!
    RunScenario(device.Get(), queue.Get(), left.Get(), right.Get(),
                true, true, true, true, false, false,
                kSession, -1);

    // 7. Unreleased depth swapchain image -> fails closed to color-only!
    RunScenario(device.Get(), queue.Get(), left.Get(), right.Get(),
                true, true, true, true, false, false,
                kSession, 0, false, true);

    // 8. Released depth + unreleased motion swapchain image -> attaches Depth only, refuses SpaceWarp!
    RunScenario(device.Get(), queue.Get(), left.Get(), right.Get(),
                true, true, true, true, true, false,
                kSession, 0, true, false);

    SetEnvironmentVariableW(L"UGEVR_OPENXR_DEPTH_HANDOFF", nullptr);
    std::printf("OpenXRD3D12DepthBridgeContract: ALL PASSED\n");
    return 0;
}
