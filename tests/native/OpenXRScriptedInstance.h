#include "../../src/OpenXRD3D11Instance.h"
#include "OpenXRWarp.h"
#include <string>
#include <type_traits>

using namespace ugevr::openxr;
namespace {
static_assert(!std::is_copy_constructible_v<D3D11Instance> && !std::is_move_constructible_v<D3D11Instance>);
auto instance = reinterpret_cast<XrInstance>(uintptr_t{1});
auto session = reinterpret_cast<XrSession>(uintptr_t{2});
auto space = reinterpret_cast<XrSpace>(uintptr_t{3});
auto color = reinterpret_cast<XrSwapchain>(uintptr_t{4});
LUID luid{};
constexpr auto graphicsExtension = XR_KHR_D3D11_ENABLE_EXTENSION_NAME;
}
#include "OpenXRScriptedNegotiation.h"

namespace {
XrResult Requirements(XrInstance i, XrSystemId id, XrGraphicsRequirementsD3D11KHR* out) {
    Check(i == instance && id == 9, "requirements");
    out->adapterLuid = luid;
    out->minFeatureLevel = D3D_FEATURE_LEVEL_10_0;
    return XR_SUCCESS;
}
bool sentReady;
XrResult CreateSession(XrInstance i, const XrSessionCreateInfo* info, XrSession* out) {
    Check(i == instance && info->systemId == 9, "session");
    sentReady = false;
    *out = session;
    return XR_SUCCESS;
}
std::vector<int64_t> offered{DXGI_FORMAT_R8G8B8A8_UNORM};
DXGI_FORMAT expectedFormat = DXGI_FORMAT_R8G8B8A8_UNORM;
XrResult Formats(XrSession s, uint32_t capacity, uint32_t* count, int64_t* out) {
    Check(s == session, "format session");
    *count = static_cast<uint32_t>(offered.size());
    if (capacity) {
        Check(capacity == *count, "format capacity");
        std::copy(offered.begin(), offered.end(), out);
    }
    return XR_SUCCESS;
}
XrResult CreateSpace(XrSession s, const XrReferenceSpaceCreateInfo*, XrSpace* out) {
    Check(s == session, "space");
    *out = space;
    return XR_SUCCESS;
}
XrResult CreateColor(XrSession s, const XrSwapchainCreateInfo* info, XrSwapchain* out) {
    Check(s == session && info->width == 13 && info->height == 7, "common extent");
    Check(info->format == expectedFormat, "negotiated swapchain format");
    *out = color;
    return fault == "color" ? XR_ERROR_SWAPCHAIN_FORMAT_UNSUPPORTED : XR_SUCCESS;
}
Texture* image;
XrResult Poll(XrInstance i, XrEventDataBuffer* event) {
    Check(i == instance, "poll instance");
    trace += 'P';
    if (fault.empty() && !sentReady) {
        sentReady = true;
        XrEventDataSessionStateChanged ready{XR_TYPE_EVENT_DATA_SESSION_STATE_CHANGED, nullptr,
            session, XR_SESSION_STATE_READY};
        std::memcpy(event, &ready, sizeof(ready));
        return XR_SUCCESS;
    }
    return XR_EVENT_UNAVAILABLE;
}
XrResult BeginSession(XrSession s, const XrSessionBeginInfo* info) {
    Check(s == session && info->primaryViewConfigurationType == XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO,
        "primary stereo");
    return XR_SUCCESS;
}
XrResult Images(XrSwapchain c, uint32_t n, uint32_t* count, XrSwapchainImageBaseHeader* out) {
    Check(c == color, "swapchain");
    *count = 1;
    if (n) reinterpret_cast<XrSwapchainImageD3D11KHR*>(out)->texture = image;
    return XR_SUCCESS;
}
XrResult Wait(XrSession, const XrFrameWaitInfo*, XrFrameState* state) {
    state->predictedDisplayTime = 42;
    state->shouldRender = XR_FALSE;
    return XR_SUCCESS;
}
XrResult Begin(XrSession, const XrFrameBeginInfo*) { return XR_SUCCESS; }
XrResult End(XrSession s, const XrFrameEndInfo* info) {
    Check(s == session && !info->layerCount && info->displayTime == 42 &&
        info->environmentBlendMode == XR_ENVIRONMENT_BLEND_MODE_OPAQUE, "opaque skipped frame");
    return XR_SUCCESS;
}
struct Source final : StereoSource {
    Eyes Render(const Frame&, const std::array<XrView, 2>&) noexcept override {
        Check(false, "unexpected render");
        return {};
    }
};
XrResult DestroyColor(XrSwapchain c) { Check(c == color, "color"); trace += 'A'; return XR_SUCCESS; }
XrResult DestroySpace(XrSpace s) { Check(s == space, "space"); trace += 'B'; return XR_SUCCESS; }
XrResult DestroySession(XrSession s) { Check(s == session, "session"); trace += 'S'; return XR_SUCCESS; }
void Unused() { Check(false, "unexpected frame call"); }

XrResult Get(XrInstance i, const char* name, PFN_xrVoidFunction* out) {
    const std::string key(name);
    const bool global = key == "xrEnumerateInstanceExtensionProperties" || key == "xrCreateInstance";
    Check(i == (global ? XR_NULL_HANDLE : instance), "lookup scope");
    if (++lookups == missing) return missing % 2 ? XR_SUCCESS : XR_ERROR_FUNCTION_UNSUPPORTED;
    auto set = [&](auto fn) { std::memcpy(out, &fn, sizeof(fn)); };
    if (key == "xrEnumerateInstanceExtensionProperties") set(Extensions);
    else if (key == "xrCreateInstance") set(Create);
    else if (key == "xrDestroyInstance") set(DestroyInstance);
    else if (key == "xrGetSystem") set(System);
    else if (key == "xrEnumerateViewConfigurations") set(Configs);
    else if (key == "xrEnumerateViewConfigurationViews") set(Views);
    else if (key == "xrEnumerateEnvironmentBlendModes") set(Modes);
    else if (key == "xrGetD3D11GraphicsRequirementsKHR") set(Requirements);
    else if (key == "xrEnumerateSwapchainFormats") set(Formats);
    else if (key == "xrCreateSession") set(CreateSession);
    else if (key == "xrCreateReferenceSpace") set(CreateSpace);
    else if (key == "xrCreateSwapchain") set(CreateColor);
    else if (key == "xrPollEvent") set(Poll);
    else if (key == "xrDestroySwapchain") set(DestroyColor);
    else if (key == "xrDestroySpace") set(DestroySpace);
    else if (key == "xrDestroySession") set(DestroySession);
    else if (key == "xrBeginSession") set(BeginSession);
    else if (key == "xrEnumerateSwapchainImages") set(Images);
    else if (key == "xrWaitFrame") set(Wait);
    else if (key == "xrBeginFrame") set(Begin);
    else if (key == "xrEndFrame") set(End);
    else if (key == "xrEndSession" || key == "xrLocateViews" ||
        key == "xrAcquireSwapchainImage" || key == "xrWaitSwapchainImage" ||
        key == "xrReleaseSwapchainImage") set(Unused);
    else return XR_ERROR_FUNCTION_UNSUPPORTED;
    return XR_SUCCESS;
}
}
