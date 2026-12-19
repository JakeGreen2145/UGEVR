// Test-only openxr_loader.dll. Never linked to the production plugin.
#include <string>
#include <io.h>
#include <shellapi.h>
namespace negotiation {
constexpr auto graphicsExtension = XR_KHR_D3D12_ENABLE_EXTENSION_NAME;
const auto instance = scripted::instance;
bool invalid;
void Check(bool valid, const char*) { if (!valid) invalid = true; }
#include "../../tests/native/OpenXRScriptedNegotiation.h"
}

namespace scripted {
namespace {
const UINT& width = imageWidth;
const UINT& height = imageHeight;
UINT64 privateDone;
UINT pixels[2], resolved[2];
bool sampleProof, recovery;
UINT gridWidth, white[2], leftEdge[2], rightEdge[2];
UINT sessionWidth, sessionHeight;
bool optics, upright, warpBias;
UINT reverseDiff[2];
struct Marker { UINT first, count; };
Marker markers[2][5];

XrResult XRAPI_CALL LocateMarkers(XrSession s, const XrViewLocateInfo* info, XrViewState* state,
                                  uint32_t capacity, uint32_t* count, XrView* out) {
    const auto result = Locate(s, info, state, capacity, count, out);
    if (result != XR_SUCCESS || !optics) return result;
    for (UINT i = 0; i < 2; ++i) {
        const float side = i ? 1.f : -1.f;
        const float half = tag.number % 2 ? .036f : .027f;
        const float angle = tag.number % 4 < 2 ? 0.f : -.5f * atanf(side * .04f);
        out[i].pose = {{0, side * sinf(angle), 0, side * cosf(angle)}, {side * half, 0, 0}};
        const float shift = i ? .015625f : -.03125f;
        const float top = i ? .484375f : .5f;
        // Move the principal point down one pixel on the left and up one
        // on the right without changing focal length. WARP control only.
        const float bias = warpBias ? -side * top / 32 : 0;
        out[i].fov = {atanf(shift - 1), atanf(shift + 1), atanf(top + bias), atanf(-top + bias)};
        views[i] = out[i]; // End compares the submitted views to this snapshot.
    }
    return XR_SUCCESS;
}

bool MatchMarker(const BYTE* pixel, UINT x, UINT y, UINT eye, bool record) {
    // Unproject the sample center through the raw OpenXR frustum. Rotate
    // its ray into LOCAL (-Z forward) and intersect both chart planes.
    const auto& v = views[eye];
    const double l = tan(v.fov.angleLeft), r = tan(v.fov.angleRight);
    const double t = tan(v.fov.angleUp), b = tan(v.fov.angleDown);
    const double u = l + (r - l) * (x + .5) / width;
    const double h = t + (b - t) * (y + .5) / height;
    const auto& q = v.pose.orientation;
    const double c = 1. - 2. * q.y * q.y, s = 2. * q.y * q.w;
    const double depth = c + u * s;
    if (!(depth > 0)) return false;
    const double dx = (u * c - s) / depth, dy = h / depth;
    constexpr double chart[][3] = {{0,0,.5}, {-.8125,0,1}, {.8125,0,1}, {0,-.4375,1}, {0,.4375,1}};
    for (UINT k = 0; k < 5; ++k) {
        const double z = chart[k][2];
        const double centerX = upright && k == 4 ? .1875 : chart[k][0];
        if (fabs(v.pose.position.x + dx * z - centerX) >= z / 32 ||
            fabs(dy * z - chart[k][1]) >= z / 32) continue;
        if (pixel[0] != 255 || pixel[1] != 255 || pixel[2] != 255 || pixel[3] != 255) return false;
        if (!record) return true;
        auto& marker = markers[eye][k];
        if (!marker.count) marker.first = y * width + x;
        ++marker.count;
        return true;
    }
    return !pixel[0] && !pixel[1] && !pixel[2] && pixel[3] == 255;
}

bool Match(const BYTE* pixel, UINT x, UINT y, UINT eye) {
    // Row zero must face positive Y. The reverse comparison only diagnoses
    // inversion and can never substitute for the forward pixel check.
    if (upright && !MatchMarker(pixel, x, height - 1 - y, eye, false)) ++reverseDiff[eye];
    if (optics) return MatchMarker(pixel, x, y, eye, true);
    constexpr UINT centers[3][2] = {{70, 58}, {62, 50}, {78, 66}};
    if (gridWidth) {
        // Inverse map each output pixel into the reference 128 x 64 view.
        // The camera harness instead projects world-space strips at z=1.
        // Sample the pixel center. At odd extents a strip boundary can
        // coincide with that center (left/top inclusive, right/bottom out).
        const bool odd = gridWidth % 2 != 0;
        const UINT column = odd ? (2 * x + 1) * 64 / width : x * 128 / width;
        const UINT row = odd ? (2 * y + 1) * 32 / height : y * 64 / height;
        const UINT offset = centers[tag.number % 3][eye] + 2;
        const BYTE value = ((column + 128 - offset) % 16 < 4 ||
                            row % 12 < 4) ? 255 : 0;
        if (pixel[0] == 255) {
            ++white[eye];
            if (!x) ++leftEdge[eye];
            if (x + 1 == width) ++rightEdge[eye];
        }
        return pixel[0] == value && pixel[1] == value && pixel[2] == value && pixel[3] == 255;
    }
    const auto scale = width / 128;
    const auto center = centers[tag.number % 3][eye] * scale;
    const BYTE color = x >= center - 8 * scale && x < center + 8 * scale &&
                       y >= 24 * scale && y < 40 * scale ? 255 : 0;
    if (sampleProof && color) {
        if (pixel[0] != 63 || pixel[1] || pixel[2] != 189 || pixel[3] != 255) return false;
        ++resolved[eye];
        return true;
    }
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
bool Requested(const wchar_t* flag) {
    int count{};
    auto args = CommandLineToArgvW(GetCommandLineW(), &count);
    if (!args) return false;
    int matches{};
    for (int n = 1; n < count; ++n)
        if (!wcscmp(args[n], flag)) ++matches;
    LocalFree(args);
    return matches == 1;
}
unsigned created;
XrResult XRAPI_CALL CreateTracked(XrInstance i, const XrSessionCreateInfo* info, XrSession* out) {
    const auto result = Create(i, info, out);
    if (result != XR_SUCCESS) return result;
    upright = Requested(L"-v5FixtureUpright");
    warpBias = upright && GetModuleHandleW(L"WarpHost.dll") && Requested(L"-warpBias");
    optics = upright || Requested(L"-v5FixtureOptics");
    recovery = Requested(L"-v5FixtureMSAA4xRecovery");
    sampleProof = recovery || Requested(L"-v5FixtureMSAA4x");
    // Views can change the recommendation before the old session closes.
    sessionWidth = width;
    sessionHeight = height;
    if (proof && (gridWidth || recovery || Requested(L"-v5FixtureSessionReset"))) {
        fprintf(proof, "session created=%u retired=%llu\n", ++created, tag.number);
        fflush(proof);
    }
    return result;
}
XrResult XRAPI_CALL Views(XrInstance i, XrSystemId system, XrViewConfigurationType type,
                          UINT capacity, UINT* count, XrViewConfigurationView* out) {
    if (i != instance || system != 9 || type != XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO ||
        capacity != 2 || !out || !count) return XR_ERROR_VALIDATION_FAILURE;
    *count = 2;
    if (GetModuleHandleW(L"WarpHost.dll")) {
        if (Requested(L"-warpOddGrid")) {
            // Each eye limits a different dimension. The expected swapchain
            // size is fixed independently of the host's scale arithmetic.
            const bool resized = tag.number >= 60;
            const UINT w = resized ? 134 : 129, h = resized ? 70 : 65;
            imageWidth = gridWidth = resized ? 101 : 97;
            imageHeight = resized ? 53 : 49;
            out[0] = {XR_TYPE_VIEW_CONFIGURATION_VIEW, nullptr, w, 192, h + 6, 96, 1, 1};
            out[1] = {XR_TYPE_VIEW_CONFIGURATION_VIEW, nullptr, w + 8, 192, h, 96, 1, 1};
            return XR_SUCCESS;
        }
        if (Requested(L"-warpGridRound") || Requested(L"-warpGridZero") || Requested(L"-warpGridHuge")) {
            const UINT w = Requested(L"-warpGridRound") ? 131 : Requested(L"-warpGridZero") ? 1 : UINT_MAX;
            for (int k = 0; k < 2; ++k)
                out[k] = {XR_TYPE_VIEW_CONFIGURATION_VIEW, nullptr, w, UINT_MAX, 65, UINT_MAX, 1, 1};
            return XR_SUCCESS;
        }
    }
    gridWidth = Requested(L"-v5FixtureGrid75") ? 96 : Requested(L"-v5FixtureGrid125") ? 160 : 0;
    if (gridWidth) {
        const UINT factor = tag.number >= 60 ? 2 : 1;
        imageWidth = gridWidth * factor;
        imageHeight = imageWidth / 2;
        // Opposite eyes constrain the common width and height.
        out[0] = {XR_TYPE_VIEW_CONFIGURATION_VIEW, nullptr, 128 * factor, 256 * factor,
                  72 * factor, 128 * factor, 1, 1};
        out[1] = {XR_TYPE_VIEW_CONFIGURATION_VIEW, nullptr, 144 * factor, 256 * factor,
                  64 * factor, 128 * factor, 1, 1};
        if (GetModuleHandleW(L"WarpHost.dll") && Requested(L"-warpTightLimit")) out[1].maxImageRectWidth = 144 * factor;
        return XR_SUCCESS;
    }
    if (tag.number == 60 && (recovery || Requested(L"-v5FixtureResize"))) {
        imageWidth = 256;
        imageHeight = 128;
    }
    for (int k = 0; k < 2; ++k)
        out[k] = {XR_TYPE_VIEW_CONFIGURATION_VIEW, nullptr, width, width, height, height, 1, 1};
    if (GetModuleHandleW(L"WarpHost.dll") && negotiation::trace == "CCLS" &&
        GetEnvironmentVariableW(L"UGEVR_TEST_INVALID_EXTENT", nullptr, 0))
        out[1].recommendedImageRectWidth = 0;
    return XR_SUCCESS;
}
bool deferred;
XrResult RecordPair() {
    if (!proof || negotiation::invalid || privateDone != 1) return XR_ERROR_VALIDATION_FAILURE;
    if (upright && (pixels[0] != width * height || pixels[1] != width * height ||
                    !reverseDiff[0] || !reverseDiff[1])) {
        fprintf(proof, "refused upright pair=%llu matched=%u,%u reverseDiff=%u,%u\n",
                tag.number + 1, pixels[0], pixels[1], reverseDiff[0], reverseDiff[1]);
        fflush(proof);
        return XR_ERROR_VALIDATION_FAILURE;
    }
    if (pixels[0] != width * height || pixels[1] != width * height) return XR_ERROR_VALIDATION_FAILURE;
    const UINT scale = recovery && tag.number >= 60 ? 2 : 1;
    const UINT mixed = 256 * scale * scale;
    if (sampleProof && (width != 128 * scale || height != 64 * scale ||
                        resolved[0] != mixed || resolved[1] != mixed))
        return XR_ERROR_VALIDATION_FAILURE;
    if (optics) {
        if (width != 128 || height != 64 || sampleProof || gridWidth) return XR_ERROR_VALIDATION_FAILURE;
        for (const auto& eye : markers)
            for (auto marker : eye) if (!marker.count) return XR_ERROR_VALIDATION_FAILURE;
    }
    fprintf(proof, "pair %llu %lld %u %u", ++tag.number, display, pixels[0], pixels[1]);
    if (optics) {
        fprintf(proof, " optics=%u", static_cast<unsigned>((tag.number - 1) % 4));
        for (const auto& eye : markers)
            for (auto marker : eye) fprintf(proof, " %u:%u", marker.first, marker.count);
    }
    if (upright) fprintf(proof, " reverseDiff=%u,%u", reverseDiff[0], reverseDiff[1]);
    if (sampleProof) fprintf(proof, " resolved=%u,%u rgba=63,0,189,255", resolved[0], resolved[1]);
    if (gridWidth) fprintf(proof, " grid=%ux%u white=%u,%u", width, height, white[0], white[1]);
    if (gridWidth % 2) fprintf(proof, " edges=%u,%u/%u,%u", leftEdge[0], rightEdge[0], leftEdge[1], rightEdge[1]);
    fputc('\n', proof);
    fflush(proof);
    phase = 0;
    display += 11111111;
    return XR_SUCCESS;
}
XrResult XRAPI_CALL Project(XrSession s, const XrFrameEndInfo* info) {
    const auto result = End(s, info);
    if (result == XR_SUCCESS && !info->layerCount && proof) {
        fprintf(proof, "cancel %lld\n", info->displayTime);
        display += 11111111;
    }
    if (result != XR_SUCCESS || phase != 7) return result;
    return deferred ? XR_SUCCESS : RecordPair();
}
XrResult XRAPI_CALL DestroyColor(XrSwapchain value) {
    if (deferred) {
        if (phase != 7 || flight.Check() != 1 || RecordPair() != XR_SUCCESS) return XR_ERROR_VALIDATION_FAILURE;
        deferred = false;
        flight = {};
    }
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
// WARP-only request/STOPPING observation. Keep player dispatch unchanged.
unsigned exitPhase;
XrResult XRAPI_CALL RequestExit(XrSession value) {
    if (!proof || value != session || tag.number != 1 || phase || exitPhase) return XR_ERROR_CALL_ORDER_INVALID;
    exitPhase = 1;
    fprintf(proof, "request exit\n");
    return XR_SUCCESS;
}
XrResult XRAPI_CALL PollExit(XrInstance i, XrEventDataBuffer* out) {
    if (!exitPhase) return Poll(i, out);
    if (exitPhase == 1) { ++exitPhase; return XR_EVENT_UNAVAILABLE; }
    if (exitPhase != 2) return XR_ERROR_CALL_ORDER_INVALID;
    ++exitPhase;
    XrEventDataSessionStateChanged change{XR_TYPE_EVENT_DATA_SESSION_STATE_CHANGED, nullptr,
        session, XR_SESSION_STATE_STOPPING};
    std::memcpy(out, &change, sizeof(change));
    fprintf(proof, "stopping\n");
    return XR_SUCCESS;
}
XrResult XRAPI_CALL EndExit(XrSession value) {
    if (value != session || exitPhase != 3) return XR_ERROR_CALL_ORDER_INVALID;
    ++exitPhase;
    fprintf(proof, "end session\n");
    return XR_SUCCESS;
}
XrResult XRAPI_CALL DestroySession(XrSession value) {
    if (value != session || image) return XR_ERROR_VALIDATION_FAILURE;
    device.Reset();
    sessionPolls = phase = 0;
    negotiation::trace += 'S';
    if (proof && (gridWidth || recovery || Requested(L"-v5FixtureTargetLoss") || Requested(L"-v5FixtureSessionReset"))) {
        fprintf(proof, "session retired=%llu %ux%u %s\n", tag.number, sessionWidth, sessionHeight, negotiation::trace.c_str());
        fflush(proof);
    }
    return XR_SUCCESS;
}
}

bool Read(ID3D12CommandQueue* binding, ID3D12Resource* resource) {
    if (flight.started || !flight.Start({resource, resource}, binding)) return false;
    pixels[0] = pixels[1] = 0;
    resolved[0] = resolved[1] = 0;
    leftEdge[0] = leftEdge[1] = rightEdge[0] = rightEdge[1] = 0;
    white[0] = white[1] = 0;
    reverseDiff[0] = reverseDiff[1] = 0;
    if (optics) std::memset(markers, 0, sizeof(markers));
    // The WARP host holds the private queue behind a test fence. Validate
    // readback at destruction so an early destroy fails instead of blocking.
    if (GetModuleHandleW(L"WarpHost.dll") && GetEnvironmentVariableW(L"UGEVR_TEST_PRIVATE", nullptr, 0) &&
        (recovery ? tag.number == 62 : !Requested(L"-v5FixtureSessionReset") || tag.number == 2)) {
        deferred = true;
        return true;
    }
    int result;
    const auto start = GetTickCount64();
    do {
        result = flight.Check();
        if (!result) Sleep(1);
    } while (!result && GetTickCount64() - start < 3000);
    // -3 means a completed, mapped and unmapped readback with bad pixels.
    // Release the image, then refuse the pair in RecordPair at frame end.
    // Never drop flight on a timeout, map failure or uncertain fence.
    if (result <= 0 && !(upright && result == -3)) return false;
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
    const bool exitTest = GetModuleHandleW(L"WarpHost.dll") && Requested(L"-warpExit");
    if (exitTest && key == "xrRequestExitSession") set(RequestExit);
    else if (exitTest && key == "xrPollEvent") set(PollExit);
    else if (exitTest && key == "xrEndSession") set(EndExit);
    else if (key == "xrEnumerateInstanceExtensionProperties") {
        if (!Proof()) return XR_ERROR_RUNTIME_FAILURE;
        set(negotiation::Extensions);
    } else if (key == "xrCreateInstance") set(negotiation::Create);
    else if (key == "xrDestroyInstance") set(xrDestroyInstance);
    else if (key == "xrGetSystem") set(negotiation::System);
    else if (key == "xrEnumerateViewConfigurations") set(negotiation::Configs);
    else if (key == "xrEnumerateViewConfigurationViews") set(Views);
    else if (key == "xrEnumerateEnvironmentBlendModes") set(negotiation::Modes);
    else if (key == "xrGetD3D12GraphicsRequirementsKHR") set(Requirements);
    else if (key == "xrCreateSession") set(CreateTracked);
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
    else if (key == "xrLocateViews") set(LocateMarkers);
    else if (key == "xrAcquireSwapchainImage") set(Acquire);
    else if (key == "xrWaitSwapchainImage") set(WaitImage);
    else if (key == "xrReleaseSwapchainImage") set(Release);
    else if (key == "xrEnumerateSwapchainFormats") set(Formats);
    else return XR_ERROR_FUNCTION_UNSUPPORTED;
    return XR_SUCCESS;
}
