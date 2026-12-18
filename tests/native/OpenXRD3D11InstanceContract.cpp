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
std::string trace, fault;
unsigned lookups, missing;

XrResult Destroy(XrInstance i) {
    Check(i == instance, "destroy handle");
    trace += 'I';
    return fault == "cleanup" ? XR_ERROR_INSTANCE_LOST : XR_SUCCESS;
}
XrResult Fallback(XrInstance i) {
    trace += 'F';
    return Destroy(i);
}
XrResult Extensions(const char* layer, uint32_t n, uint32_t* count, XrExtensionProperties* out) {
    Check(!layer, "global extensions");
    *count = 2;
    if (n) {
        Check(n == 2 && out[1].type == XR_TYPE_EXTENSION_PROPERTIES && !out[1].next, "extension array");
        if (fault == "growth") return XR_ERROR_SIZE_INSUFFICIENT;
        if (fault != "extension") strcpy_s(out[1].extensionName, XR_KHR_D3D11_ENABLE_EXTENSION_NAME);
    }
    return XR_SUCCESS;
}
XrResult Create(const XrInstanceCreateInfo* info, XrInstance* out) {
    Check(info->type == XR_TYPE_INSTANCE_CREATE_INFO && info->applicationInfo.apiVersion == XR_API_VERSION_1_0 &&
        info->enabledExtensionCount == 1 && !info->enabledApiLayerCount &&
        !strcmp(info->enabledExtensionNames[0], XR_KHR_D3D11_ENABLE_EXTENSION_NAME), "create info");
    trace += 'C';
    *out = instance;
    return fault == "create" ? XR_ERROR_RUNTIME_FAILURE : XR_SUCCESS;
}
XrResult System(XrInstance i, const XrSystemGetInfo* info, XrSystemId* out) {
    Check(i == instance && info->type == XR_TYPE_SYSTEM_GET_INFO &&
        info->formFactor == XR_FORM_FACTOR_HEAD_MOUNTED_DISPLAY, "HMD");
    *out = 9;
    return fault == "system" ? XR_ERROR_FORM_FACTOR_UNAVAILABLE : XR_SUCCESS;
}
XrResult Configs(XrInstance i, XrSystemId id, uint32_t n, uint32_t* count, XrViewConfigurationType* out) {
    Check(i == instance && id == 9, "system");
    *count = 1;
    if (n) *out = fault == "mono" ? XR_VIEW_CONFIGURATION_TYPE_PRIMARY_MONO : XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO;
    return XR_SUCCESS;
}
XrResult Views(XrInstance i, XrSystemId id, XrViewConfigurationType type, uint32_t n,
               uint32_t* count, XrViewConfigurationView* out) {
    Check(i == instance && id == 9 && type == XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO &&
        n == 2 && out[0].type == XR_TYPE_VIEW_CONFIGURATION_VIEW &&
        out[1].type == XR_TYPE_VIEW_CONFIGURATION_VIEW, "view query");
    *count = fault == "count" ? 1 : 2;
    out[0] = {XR_TYPE_VIEW_CONFIGURATION_VIEW, nullptr, 13, 20, 9, 10, 1, 4};
    out[1] = {XR_TYPE_VIEW_CONFIGURATION_VIEW, nullptr, 15, 20, 7, 10, 1, 4};
    if (fault == "limits") out[1].maxImageRectWidth = 12;
    return XR_SUCCESS;
}
XrResult Modes(XrInstance i, XrSystemId id, XrViewConfigurationType type, uint32_t n,
               uint32_t* count, XrEnvironmentBlendMode* out) {
    Check(i == instance && id == 9 && type == XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO, "blend query");
    *count = 2;
    if (n) {
        out[0] = XR_ENVIRONMENT_BLEND_MODE_ADDITIVE;
        out[1] = fault == "blend" ? XR_ENVIRONMENT_BLEND_MODE_ALPHA_BLEND : XR_ENVIRONMENT_BLEND_MODE_OPAQUE;
    }
    return XR_SUCCESS;
}
XrResult Requirements(XrInstance i, XrSystemId id, XrGraphicsRequirementsD3D11KHR* out) {
    Check(i == instance && id == 9, "requirements");
    out->adapterLuid = luid;
    out->minFeatureLevel = D3D_FEATURE_LEVEL_10_0;
    return XR_SUCCESS;
}
XrResult CreateSession(XrInstance i, const XrSessionCreateInfo* info, XrSession* out) {
    Check(i == instance && info->systemId == 9, "session");
    *out = session;
    return XR_SUCCESS;
}
XrResult CreateSpace(XrSession s, const XrReferenceSpaceCreateInfo*, XrSpace* out) {
    Check(s == session, "space");
    *out = space;
    return XR_SUCCESS;
}
XrResult CreateColor(XrSession s, const XrSwapchainCreateInfo* info, XrSwapchain* out) {
    Check(s == session && info->width == 13 && info->height == 7, "common extent");
    *out = color;
    return fault == "color" ? XR_ERROR_SWAPCHAIN_FORMAT_UNSUPPORTED : XR_SUCCESS;
}
Texture* image;
XrResult Poll(XrInstance i, XrEventDataBuffer* event) {
    Check(i == instance, "poll instance");
    trace += 'P';
    if (fault.empty()) {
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
    else if (key == "xrDestroyInstance") set(Destroy);
    else if (key == "xrGetSystem") set(System);
    else if (key == "xrEnumerateViewConfigurations") set(Configs);
    else if (key == "xrEnumerateViewConfigurationViews") set(Views);
    else if (key == "xrEnumerateEnvironmentBlendModes") set(Modes);
    else if (key == "xrGetD3D11GraphicsRequirementsKHR") set(Requirements);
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

int main() {
    uint64_t counter = 7;
    for (auto path : {L"", L"openxr_loader.dll", L"C:openxr_loader.dll", L"C:\\wrong.dll"}) {
        D3D11Instance owner(counter);
        Check(!owner.Load(path) && owner.Status().loaderError == ERROR_INVALID_NAME, "reject before load");
    }
    for (missing = 1; missing <= 25; ++missing) {
        trace.clear();
        lookups = 0;
        D3D11Instance owner(counter);
        Check(!owner.Open(Get, Fallback) && owner.Status().failure == XR_ERROR_FUNCTION_UNSUPPORTED &&
            owner.Status().failedCall && !owner.Status().ready && owner.Status().stopped, "missing dispatch");
        Check(trace == (missing <= 2 ? "" : missing == 3 ? "CFI" : "CI"), "lookup rollback");
    }
    missing = 0;
    for (auto name : {"extension", "growth", "create", "system", "mono", "count", "limits", "blend"}) {
        trace.clear();
        fault = name;
        D3D11Instance owner(counter);
        Check(!owner.Open(Get, Fallback) && owner.Status().failure && !owner.Open(Get, Fallback), name);
        Check(trace == (fault == "extension" || fault == "growth" ? "" : fault == "create" ? "C" : "CI"),
            "negotiation rollback");
    }
    Warp warp;
    auto texture = warp.Make(Color(2), 0);
    image = texture.Get();
    ComPtr<IDXGIDevice> dxgi;
    ComPtr<IDXGIAdapter> adapter;
    DXGI_ADAPTER_DESC desc{};
    Check(SUCCEEDED(warp.device.As(&dxgi)) && SUCCEEDED(dxgi->GetAdapter(&adapter)) &&
        SUCCEEDED(adapter->GetDesc(&desc)), "WARP LUID");
    luid = desc.AdapterLuid;
    for (auto name : {"color", "cleanup", ""}) {
        trace.clear();
        fault = name;
        {
            D3D11Instance owner(counter);
            Check(owner.Open(Get, Fallback) && owner.Status().ready && !owner.Open(Get, Fallback), "open once");
            Check(owner.CreateSession(warp.device.Get(), DXGI_FORMAT_R8G8B8A8_UNORM) == (fault != "color"), "session");
            Check(!owner.CreateSession(warp.device.Get(), DXGI_FORMAT_R8G8B8A8_UNORM) &&
                owner.Poll() == fault.empty(), "single owner");
            if (fault.empty()) {
                Source source;
                Check(owner.Session()->generation == 8 &&
                    owner.Run(8, 1, source).protocol.outcome == Outcome::Skipped, "frame dispatch");
            }
            if (fault == "color") Check(owner.Session()->reason == Stage::Color, "partial session");
            if (!fault.empty()) {
                owner.Stop();
                owner.Stop();
                Check(!owner.Poll() && owner.Session()->stopped && !owner.Status().ready &&
                    owner.Status().destroyInstance == (fault == "cleanup" ? XR_ERROR_INSTANCE_LOST : XR_SUCCESS),
                    "terminal status");
            }
        }
        Check(trace == (fault == "color" ? "CBSI" : "CPABSI") &&
            counter == (fault.empty() ? 8u : 7u), "child before parent");
    }
    puts("Offline D3D11 instance contract passed.");
}
