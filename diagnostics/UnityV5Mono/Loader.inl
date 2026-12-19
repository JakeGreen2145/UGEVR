// Test-only openxr_loader.dll. Never linked to the production plugin.
#include <string>
#include <io.h>
namespace negotiation {
constexpr auto graphicsExtension = XR_KHR_D3D12_ENABLE_EXTENSION_NAME;
const auto instance = scripted::instance;
bool invalid;
void Check(bool valid, const char*) { if (!valid) invalid = true; }
#include "../../tests/native/OpenXRScriptedNegotiation.h"
}

namespace scripted {
namespace {
constexpr UINT width = imageWidth, height = imageHeight;
UINT64 privateDone;
UINT pixels[2];
bool Match(const BYTE* pixel, UINT x, UINT y, UINT eye) {
    constexpr UINT centers[3][2] = {{70, 58}, {62, 50}, {78, 66}};
    const auto center = centers[tag.number % 3][eye];
    const BYTE color = x >= center - 8 && x < center + 8 && y >= 24 && y < 40 ? 255 : 0;
    return pixel[0] == color && pixel[1] == color && pixel[2] == color && pixel[3] == 255;
}
#include "../UnityV5Player/Readback.inl"
FILE* proof;
bool Proof() {
    wchar_t path[MAX_PATH]{};
    auto count = GetModuleFileNameW(GetModuleHandleW(L"openxr_loader.dll"), path, MAX_PATH);
    if (!count || count >= MAX_PATH) return false;
    auto end = wcsrchr(path, L'\\');
    if (!end || wcscpy_s(end + 1, MAX_PATH - (end + 1 - path), L"loader.receipt")) return false;
    auto file = CreateFileW(path, GENERIC_WRITE, 0, nullptr, CREATE_NEW, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (file == INVALID_HANDLE_VALUE) return false;
    auto desc = _open_osfhandle(reinterpret_cast<intptr_t>(file), 0);
    if (desc < 0) { CloseHandle(file); return false; }
    proof = _fdopen(desc, "w");
    if (!proof) _close(desc);
    return proof != nullptr;
}
XrResult XRAPI_CALL Views(XrInstance i, XrSystemId system, XrViewConfigurationType type,
                          UINT capacity, UINT* count, XrViewConfigurationView* out) {
    if (i != instance || system != 9 || type != XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO ||
        capacity != 2 || !out || !count) return XR_ERROR_VALIDATION_FAILURE;
    *count = 2;
    for (int k = 0; k < 2; ++k)
        out[k] = {XR_TYPE_VIEW_CONFIGURATION_VIEW, nullptr, width, width, height, height, 1, 1};
    return XR_SUCCESS;
}
XrResult XRAPI_CALL Project(XrSession s, const XrFrameEndInfo* info) {
    const auto result = End(s, info);
    if (result == XR_SUCCESS && !info->layerCount && proof)
        fprintf(proof, "cancel %lld\n", info->displayTime);
    if (result != XR_SUCCESS || phase != 7) return result;
    if (!proof || negotiation::invalid || privateDone != 1 || pixels[0] != 8192 || pixels[1] != 8192)
        return XR_ERROR_VALIDATION_FAILURE;
    fprintf(proof, "pair %llu %lld %u %u\n", ++tag.number, display, pixels[0], pixels[1]);
    fflush(proof);
    phase = 0;
    display += 11111111;
    return XR_SUCCESS;
}
XrResult XRAPI_CALL DestroyColor(XrSwapchain value) {
    if (value != chain || !image || flight.started) return XR_ERROR_VALIDATION_FAILURE;
    image.Reset();
    negotiation::trace += 'C';
    return XR_SUCCESS;
}
XrResult XRAPI_CALL DestroySpace(XrSpace value) {
    if (value != space || image) return XR_ERROR_VALIDATION_FAILURE;
    negotiation::trace += 'L';
    return XR_SUCCESS;
}
XrResult XRAPI_CALL DestroySession(XrSession value) {
    if (value != session || image) return XR_ERROR_VALIDATION_FAILURE;
    device.Reset();
    negotiation::trace += 'S';
    return XR_SUCCESS;
}
}

bool Read(ID3D12CommandQueue* binding, ID3D12Resource* resource) {
    if (flight.started || !flight.Start({resource, resource}, binding)) return false;
    pixels[0] = pixels[1] = 0;
    int result;
    const auto start = GetTickCount64();
    do {
        result = flight.Check();
        if (!result) Sleep(1);
    } while (!result && GetTickCount64() - start < 3000);
    if (result <= 0) return false;
    flight = {};
    return true;
}
}

extern "C" __declspec(dllexport) XrResult XRAPI_CALL xrDestroyInstance(XrInstance i) {
    if (scripted::flight.started) return XR_ERROR_RUNTIME_FAILURE;
    const auto result = negotiation::DestroyInstance(i);
    if (scripted::proof) {
        fprintf(scripted::proof, "close %s\n", negotiation::trace.c_str());
        fclose(scripted::proof);
        scripted::proof = nullptr;
    }
    return result;
}

extern "C" __declspec(dllexport) XrResult XRAPI_CALL xrGetInstanceProcAddr(
    XrInstance i, const char* name, PFN_xrVoidFunction* out) {
    using namespace scripted;
    const std::string key(name);
    const bool global = key == "xrEnumerateInstanceExtensionProperties" || key == "xrCreateInstance";
    if (i != (global ? XR_NULL_HANDLE : instance)) return XR_ERROR_HANDLE_INVALID;
    auto set = [&](auto fn) { std::memcpy(out, &fn, sizeof(fn)); };
    if (key == "xrEnumerateInstanceExtensionProperties") {
        if (!Proof()) return XR_ERROR_RUNTIME_FAILURE;
        set(negotiation::Extensions);
    } else if (key == "xrCreateInstance") set(negotiation::Create);
    else if (key == "xrDestroyInstance") set(xrDestroyInstance);
    else if (key == "xrGetSystem") set(negotiation::System);
    else if (key == "xrEnumerateViewConfigurations") set(negotiation::Configs);
    else if (key == "xrEnumerateViewConfigurationViews") set(Views);
    else if (key == "xrEnumerateEnvironmentBlendModes") set(negotiation::Modes);
    else if (key == "xrGetD3D12GraphicsRequirementsKHR") set(Requirements);
    else if (key == "xrCreateSession") set(Create);
    else if (key == "xrCreateReferenceSpace") set(Local);
    else if (key == "xrCreateSwapchain") set(Color);
    else if (key == "xrPollEvent") set(Poll);
    else if (key == "xrDestroySwapchain") set(DestroyColor);
    else if (key == "xrDestroySpace") set(DestroySpace);
    else if (key == "xrDestroySession") set(DestroySession);
    else if (key == "xrBeginSession") set(dispatch.begin);
    else if (key == "xrEndSession") set(dispatch.end);
    else if (key == "xrEnumerateSwapchainImages") set(Enumerate);
    else if (key == "xrWaitFrame") set(Wait);
    else if (key == "xrBeginFrame") set(Begin);
    else if (key == "xrEndFrame") set(Project);
    else if (key == "xrLocateViews") set(Locate);
    else if (key == "xrAcquireSwapchainImage") set(Acquire);
    else if (key == "xrWaitSwapchainImage") set(WaitImage);
    else if (key == "xrReleaseSwapchainImage") set(Release);
    else if (key == "xrEnumerateSwapchainFormats") set(Formats);
    else return XR_ERROR_FUNCTION_UNSUPPORTED;
    return XR_SUCCESS;
}
