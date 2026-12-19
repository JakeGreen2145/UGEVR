#pragma once
#include "../../src/OpenXRD3D12Instance.h"
#include "OpenXRD3D12Script.h"

namespace {
const auto instance = reinterpret_cast<XrInstance>(uintptr_t{4});
constexpr auto graphicsExtension = XR_KHR_D3D12_ENABLE_EXTENSION_NAME;
}
#include "OpenXRScriptedNegotiation.h"

namespace {
constexpr auto format = DXGI_FORMAT_R8G8B8A8_UNORM;
ID3D12Device* expectedDevice;
ID3D12CommandQueue* expectedQueue;
bool mismatch = false;
XrResult colorResult = XR_SUCCESS, destroyResult = XR_SUCCESS, beginResult = XR_SUCCESS;
XrSessionState nextState = XR_SESSION_STATE_UNKNOWN;

XrResult XRAPI_CALL Requirements(XrInstance owner, XrSystemId system, XrGraphicsRequirementsD3D12KHR* out) {
    CHECK(owner == instance && system == 9);
    Header(out, XR_TYPE_GRAPHICS_REQUIREMENTS_D3D12_KHR);
    out->adapterLuid = expectedDevice->GetAdapterLuid();
    if (mismatch) out->adapterLuid.LowPart ^= 1;
    out->minFeatureLevel = D3D_FEATURE_LEVEL_11_0;
    script.calls += 'Q';
    return XR_SUCCESS;
}

XrResult XRAPI_CALL CreateSession(XrInstance owner, const XrSessionCreateInfo* info, XrSession* out) {
    CHECK(owner == instance && info->type == XR_TYPE_SESSION_CREATE_INFO && info->systemId == 9);
    auto* gpu = static_cast<const XrGraphicsBindingD3D12KHR*>(info->next);
    Header(gpu, XR_TYPE_GRAPHICS_BINDING_D3D12_KHR);
    CHECK(gpu->device == expectedDevice && gpu->queue == expectedQueue);
    script.calls += 'S';
    *out = session;
    return XR_SUCCESS;
}

XrResult XRAPI_CALL Local(XrSession s, const XrReferenceSpaceCreateInfo* info, XrSpace* out) {
    Header(info, XR_TYPE_REFERENCE_SPACE_CREATE_INFO);
    CHECK(s == session && info->referenceSpaceType == XR_REFERENCE_SPACE_TYPE_LOCAL);
    const XrPosef identity{{0, 0, 0, 1}, {}};
    CHECK(!memcmp(&identity, &info->poseInReferenceSpace, sizeof(identity)));
    script.calls += 'H';
    *out = space;
    return XR_SUCCESS;
}

XrResult XRAPI_CALL Color(XrSession s, const XrSwapchainCreateInfo* info, XrSwapchain* out) {
    Header(info, XR_TYPE_SWAPCHAIN_CREATE_INFO);
    CHECK(s == session && info->format == format && info->width == width && info->height == height);
    CHECK(info->sampleCount == 1 && info->faceCount == 1 && info->mipCount == 1 && info->arraySize == 2);
    CHECK(info->usageFlags == (XR_SWAPCHAIN_USAGE_COLOR_ATTACHMENT_BIT | XR_SWAPCHAIN_USAGE_SAMPLED_BIT |
                              XR_SWAPCHAIN_USAGE_TRANSFER_DST_BIT));
    script.calls += 'K';
    *out = chain; // Undefined output on error must never be destroyed.
    return colorResult;
}

XrResult XRAPI_CALL Poll(XrInstance owner, XrEventDataBuffer* event) {
    CHECK(owner == instance);
    Header(event, XR_TYPE_EVENT_DATA_BUFFER);
    if (nextState == XR_SESSION_STATE_UNKNOWN) return XR_EVENT_UNAVAILABLE;
    XrEventDataSessionStateChanged change{XR_TYPE_EVENT_DATA_SESSION_STATE_CHANGED, nullptr, session, nextState};
    memcpy(event, &change, sizeof(change));
    nextState = XR_SESSION_STATE_UNKNOWN;
    script.calls += 'V';
    return XR_SUCCESS;
}

XrResult XRAPI_CALL Start(XrSession s, const XrSessionBeginInfo* info) {
    Header(info, XR_TYPE_SESSION_BEGIN_INFO);
    CHECK(s == session && info->primaryViewConfigurationType == XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO);
    script.calls += 'G';
    return beginResult;
}

XrResult XRAPI_CALL Stop(XrSession s) {
    CHECK(s == session);
    script.calls += 'X';
    return XR_SUCCESS;
}

XrResult XRAPI_CALL DestroyColor(XrSwapchain c) {
    CHECK(c == chain);
    script.calls += 'k';
    return XR_SUCCESS;
}

XrResult XRAPI_CALL DestroySpace(XrSpace h) {
    CHECK(h == space);
    script.calls += 'h';
    return XR_SUCCESS;
}

XrResult XRAPI_CALL Destroy(XrSession s) {
    CHECK(s == session);
    trace += 'S';
    script.calls += 's';
    return destroyResult;
}

XrResult XRAPI_CALL Formats(XrSession s, uint32_t n, uint32_t* count, int64_t* out) {
    CHECK(s == session);
    *count = 2;
    if (n) {
        CHECK(n == 2);
        out[0] = DXGI_FORMAT_B8G8R8A8_UNORM;
        out[1] = fault == "format" ? DXGI_FORMAT_R8G8B8A8_UNORM_SRGB : format;
        if (fault == "overflow") *count = 3;
    }
    return XR_SUCCESS;
}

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
    else if (key == "xrGetD3D12GraphicsRequirementsKHR") set(Requirements);
    else if (key == "xrCreateSession") set(CreateSession);
    else if (key == "xrCreateReferenceSpace") set(Local);
    else if (key == "xrCreateSwapchain") set(Color);
    else if (key == "xrPollEvent") set(Poll);
    else if (key == "xrDestroySwapchain") set(DestroyColor);
    else if (key == "xrDestroySpace") set(DestroySpace);
    else if (key == "xrDestroySession") set(Destroy);
    else if (key == "xrBeginSession") set(Start);
    else if (key == "xrEnumerateSwapchainImages") set(Enumerate);
    else if (key == "xrWaitFrame") set(Wait);
    else if (key == "xrBeginFrame") set(Begin);
    else if (key == "xrEndFrame") set(End);
    else if (key == "xrEndSession") set(Stop);
    else if (key == "xrLocateViews") set(Locate);
    else if (key == "xrAcquireSwapchainImage") set(Acquire);
    else if (key == "xrWaitSwapchainImage") set(WaitImage);
    else if (key == "xrReleaseSwapchainImage") set(Release);
    else if (key == "xrEnumerateSwapchainFormats") set(Formats);
    else return XR_ERROR_FUNCTION_UNSUPPORTED;
    return XR_SUCCESS;
}
}
