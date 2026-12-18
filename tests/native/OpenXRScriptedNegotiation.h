#pragma once
#include <string>

// The including fixture supplies instance, graphicsExtension and Check.
namespace {
std::string trace, fault;
unsigned lookups, missing;

XrResult DestroyInstance(XrInstance i) {
    Check(i == instance, "destroy handle");
    trace += 'I';
    return fault == "cleanup" ? XR_ERROR_INSTANCE_LOST : XR_SUCCESS;
}
XrResult Fallback(XrInstance i) {
    trace += 'F';
    return DestroyInstance(i);
}
XrResult Extensions(const char* layer, uint32_t n, uint32_t* count, XrExtensionProperties* out) {
    Check(!layer, "global extensions");
    *count = 2;
    if (n) {
        Check(n == 2 && out[1].type == XR_TYPE_EXTENSION_PROPERTIES && !out[1].next, "extension array");
        if (fault == "growth") return XR_ERROR_SIZE_INSUFFICIENT;
        if (fault != "extension") strcpy_s(out[1].extensionName, graphicsExtension);
    }
    return XR_SUCCESS;
}
XrResult Create(const XrInstanceCreateInfo* info, XrInstance* out) {
    Check(info->type == XR_TYPE_INSTANCE_CREATE_INFO && info->applicationInfo.apiVersion == XR_API_VERSION_1_0 &&
        info->enabledExtensionCount == 1 && !info->enabledApiLayerCount &&
        !strcmp(info->enabledExtensionNames[0], graphicsExtension), "create info");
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
}
