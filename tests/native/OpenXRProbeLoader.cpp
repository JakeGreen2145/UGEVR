// One isolated process, one binding, one serialized render owner, then a drained read.
#define XR_NO_PROTOTYPES
#define XR_USE_GRAPHICS_API_D3D11
#include <d3d11.h>
#include <wrl/client.h>
#include "../../vendor/openxr/openxr_platform.h"

#define EXPORT extern "C" __declspec(dllexport)
namespace {
using Microsoft::WRL::ComPtr;
constexpr auto stereo = XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO;
constexpr auto opaque = XR_ENVIRONMENT_BLEND_MODE_OPAQUE;
DXGI_FORMAT format = DXGI_FORMAT_R8G8B8A8_UNORM;
bool colorProbe, gammaProbe, listed, madeSpace;
unsigned localMode, localEvents, localEmpty;
unsigned selected, samples[2];
constexpr int width = 256;
UINT height = 256;
constexpr float angle = 0.7853981634f;
constexpr XrView eyes[] = {
    {XR_TYPE_VIEW, nullptr, {{0,0,0,1}, {-.032f,0,0}}, {-angle,angle,angle,-angle}},
    {XR_TYPE_VIEW, nullptr, {{0,0,0,1}, { .032f,0,0}}, {-angle,angle,angle,-angle}}
};
XrView located[2]{};
constexpr XrTime localBoundary = 22222222;
const auto instance = reinterpret_cast<XrInstance>(uintptr_t{1});
const auto session = reinterpret_cast<XrSession>(uintptr_t{2});
const auto space = reinterpret_cast<XrSpace>(uintptr_t{3});
const auto chain = reinterpret_cast<XrSwapchain>(uintptr_t{4});
LUID luid{};
bool bound, running, destroyed;
unsigned eventIndex;
bool eventDelivered, lossProbe;
unsigned instances, losses, retired, cleanupStep;
bool focusProbe, restartProbe, cycling;
bool sleepProbe;
unsigned invalidWakeEnds;
constexpr XrDuration sleepGap = 5'000'000'000LL;
unsigned begins, ends;
XrSessionState currentState = XR_SESSION_STATE_UNKNOWN;
unsigned visiblePairs, emptyFrames, resumedPairs;
bool SuppressRendering() {
    return cycling && (currentState == XR_SESSION_STATE_SYNCHRONIZED || currentState == XR_SESSION_STATE_READY);
}
ComPtr<ID3D11Device> device;
ComPtr<ID3D11DeviceContext> context;
ComPtr<ID3D11Texture2D> image, staging;
ComPtr<ID3D11RenderTargetView> target;
enum class Phase { Idle, Waited, Begun, Located, Acquired, Writable, Released };
Phase phase;
XrTime predicted;
uint64_t submitted, validPairs, lastDisplayTime;
enum Failure { None, Configuration, Order, Projection, Graphics, LeftPixels, RightPixels };
Failure failure;

XrResult Fail(Failure reason) {
    if (!failure) failure = reason;
    return XR_ERROR_VALIDATION_FAILURE;
}

XrResult XRAPI_CALL xrEnumerateInstanceExtensionProperties(const char* layer, uint32_t n,
        uint32_t* count, XrExtensionProperties* out) {
    if (layer) return XR_ERROR_API_LAYER_NOT_PRESENT;
    *count = 1;
    if (n) {
        strcpy_s(out->extensionName, XR_KHR_D3D11_ENABLE_EXTENSION_NAME);
        out->extensionVersion = XR_KHR_D3D11_enable_SPEC_VERSION;
    }
    return XR_SUCCESS;
}

XrResult XRAPI_CALL xrCreateInstance(const XrInstanceCreateInfo* info, XrInstance* out) {
    if (lossProbe) {
        if (instances == 1 && retired == 1 && destroyed && losses == 1 && cleanupStep == 4 &&
            !failure && !running && !device && !context && !image && !staging && !target) {
            destroyed = eventDelivered = false;
            eventIndex = begins = ends = cleanupStep = 0;
            currentState = XR_SESSION_STATE_UNKNOWN;
        } else if (instances) return Fail(Order);
        ++instances;
    }
    if (!bound || destroyed || info->enabledExtensionCount != 1 ||
        strcmp(info->enabledExtensionNames[0], XR_KHR_D3D11_ENABLE_EXTENSION_NAME)) return Fail(Configuration);
    *out = instance;
    return XR_SUCCESS;
}

XrResult XRAPI_CALL xrGetSystem(XrInstance i, const XrSystemGetInfo* info, XrSystemId* out) {
    if (i != instance || info->formFactor != XR_FORM_FACTOR_HEAD_MOUNTED_DISPLAY) return Fail(Configuration);
    *out = 1;
    return XR_SUCCESS;
}

XrResult XRAPI_CALL xrEnumerateViewConfigurations(XrInstance, XrSystemId, uint32_t n,
        uint32_t* count, XrViewConfigurationType* out) {
    *count = 1;
    if (n) *out = stereo;
    return XR_SUCCESS;
}

XrResult XRAPI_CALL xrEnumerateViewConfigurationViews(XrInstance, XrSystemId, XrViewConfigurationType type,
        uint32_t n, uint32_t* count, XrViewConfigurationView* out) {
    if (type != stereo) return Fail(Configuration);
    *count = 2;
    if (n && n < 2) return XR_ERROR_SIZE_INSUFFICIENT;
    if (n) out[0] = out[1] = {XR_TYPE_VIEW_CONFIGURATION_VIEW, nullptr, width, width, height, height, 1, 1};
    return XR_SUCCESS;
}

XrResult XRAPI_CALL xrEnumerateEnvironmentBlendModes(XrInstance, XrSystemId, XrViewConfigurationType,
        uint32_t n, uint32_t* count, XrEnvironmentBlendMode* out) {
    *count = 1;
    if (n) *out = opaque;
    return XR_SUCCESS;
}

XrResult XRAPI_CALL xrGetD3D11GraphicsRequirementsKHR(XrInstance, XrSystemId, XrGraphicsRequirementsD3D11KHR* out) {
    out->adapterLuid = luid;
    out->minFeatureLevel = D3D_FEATURE_LEVEL_10_0;
    return XR_SUCCESS;
}

XrResult XRAPI_CALL xrCreateSession(XrInstance i, const XrSessionCreateInfo* info, XrSession* out) {
    auto gpu = static_cast<const XrGraphicsBindingD3D11KHR*>(info->next);
    if (i != instance || info->systemId != 1 || !gpu || gpu->type != XR_TYPE_GRAPHICS_BINDING_D3D11_KHR ||
        !gpu->device || device) return Fail(Configuration);
    device = gpu->device;
    device->GetImmediateContext(&context);
    *out = session;
    return XR_SUCCESS;
}

XrResult XRAPI_CALL xrCreateReferenceSpace(XrSession s, const XrReferenceSpaceCreateInfo* info, XrSpace* out) {
    if (colorProbe && (!listed || madeSpace)) return Fail(Order);
    madeSpace = true;
    constexpr XrPosef identity{{0,0,0,1}, {0,0,0}};
    if (s != session || info->referenceSpaceType != XR_REFERENCE_SPACE_TYPE_LOCAL ||
        memcmp(&identity, &info->poseInReferenceSpace, sizeof(identity))) return Fail(Configuration);
    *out = space;
    return XR_SUCCESS;
}

XrResult XRAPI_CALL xrEnumerateSwapchainFormats(XrSession s, uint32_t n, uint32_t* count, int64_t* out) {
    if (s != session || !device || !count) return Fail(Configuration);
    *count = colorProbe && format == DXGI_FORMAT_R8G8B8A8_UNORM ? 2u : 1u;
    if (n) {
        if (n < *count) return XR_ERROR_SIZE_INSUFFICIENT;
        if (!out) return Fail(Configuration);
        if (*count == 2) out[0] = DXGI_FORMAT_R8G8B8A8_UNORM_SRGB;
        out[*count - 1] = format;
        listed = true;
    }
    return XR_SUCCESS;
}

XrResult XRAPI_CALL xrCreateSwapchain(XrSession s, const XrSwapchainCreateInfo* info, XrSwapchain* out) {
    if (colorProbe && (!madeSpace || selected)) return Fail(Order);
    selected = static_cast<unsigned>(info->format);
    if (s != session || !device || info->format != format || info->width != width || info->height != height ||
        info->arraySize != 2 || info->sampleCount != 1 || info->mipCount != 1 || info->faceCount != 1 ||
        info->createFlags || info->usageFlags != (XR_SWAPCHAIN_USAGE_COLOR_ATTACHMENT_BIT |
        XR_SWAPCHAIN_USAGE_TRANSFER_DST_BIT)) return Fail(Configuration);
    D3D11_TEXTURE2D_DESC desc{width, height, 1, 2, format, {1,0}, D3D11_USAGE_DEFAULT, D3D11_BIND_RENDER_TARGET};
    if (FAILED(device->CreateTexture2D(&desc, nullptr, &image)) ||
        FAILED(device->CreateRenderTargetView(image.Get(), nullptr, &target))) return Fail(Graphics);
    desc.Usage = D3D11_USAGE_STAGING;
    desc.BindFlags = 0;
    desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    if (FAILED(device->CreateTexture2D(&desc, nullptr, &staging))) return Fail(Graphics);
    *out = chain;
    return XR_SUCCESS;
}

XrResult XRAPI_CALL xrEnumerateSwapchainImages(XrSwapchain c, uint32_t n, uint32_t* count,
        XrSwapchainImageBaseHeader* out) {
    if (c != chain || !image) return Fail(Configuration);
    *count = 1;
    if (n) reinterpret_cast<XrSwapchainImageD3D11KHR*>(out)->texture = image.Get();
    return XR_SUCCESS;
}

#ifdef UGEVR_ACTION_PROBE
#include "OpenXRActionScript.h"
#endif
XrResult XRAPI_CALL xrPollEvent(XrInstance i, XrEventDataBuffer* out) {
#ifdef UGEVR_ACTION_PROBE
    if (i != instance || phase != Phase::Idle) return Fail(Order);
    return script::Poll(out);
#else
    constexpr XrSessionState states[]{XR_SESSION_STATE_IDLE, XR_SESSION_STATE_READY,
        XR_SESSION_STATE_SYNCHRONIZED, XR_SESSION_STATE_VISIBLE, XR_SESSION_STATE_FOCUSED};
    if (i != instance || phase != Phase::Idle) return Fail(Order);
    constexpr XrSessionState cycle[]{XR_SESSION_STATE_VISIBLE, XR_SESSION_STATE_SYNCHRONIZED,
        XR_SESSION_STATE_VISIBLE, XR_SESSION_STATE_FOCUSED};
    constexpr XrSessionState restart[]{XR_SESSION_STATE_VISIBLE, XR_SESSION_STATE_SYNCHRONIZED,
        XR_SESSION_STATE_STOPPING, XR_SESSION_STATE_IDLE, XR_SESSION_STATE_READY,
        XR_SESSION_STATE_SYNCHRONIZED, XR_SESSION_STATE_VISIBLE, XR_SESSION_STATE_FOCUSED};
    // Expose one scheduled event per host tick, followed by an empty queue.
    if (eventDelivered) {
        eventDelivered = false;
        return XR_EVENT_UNAVAILABLE;
    }
    if (eventIndex >= 2 && !running && !(restartProbe && ends == 1 && begins == 1))
        return XR_EVENT_UNAVAILABLE;
    if (localMode && eventIndex == 3 && localEvents < localMode) {
        if (submitted != 1 || validPairs != 1) return Fail(Order);
        XrEventDataReferenceSpaceChangePending change{XR_TYPE_EVENT_DATA_REFERENCE_SPACE_CHANGE_PENDING,
            nullptr, session, XR_REFERENCE_SPACE_TYPE_LOCAL, localBoundary, XR_TRUE, {{0,0,0,1},{.125f,0,0}}};
        ++localEvents;
        eventDelivered = localEvents == localMode;
        memcpy(out, &change, sizeof(change));
        return XR_SUCCESS;
    }
    if (lossProbe && eventIndex == 2) {
        if (submitted != instances || validPairs != submitted || failure || !running) return Fail(Order);
        currentState = XR_SESSION_STATE_LOSS_PENDING;
        ++losses;
    } else if (localMode && eventIndex == 2) currentState = XR_SESSION_STATE_VISIBLE;
    else if (eventIndex < _countof(states)) currentState = states[eventIndex];
    else {
        const auto step = eventIndex - _countof(states);
        if (submitted < 4) return XR_EVENT_UNAVAILABLE;
        // Hold SYNCHRONIZED without repeating events. On return, the first
        // visible locate is invalid. Stay visible until a fresh pair lands.
        if (sleepProbe && ((step == 2 && emptyFrames < 4) || (step == 3 && submitted == 5)))
            return XR_EVENT_UNAVAILABLE;
        if (restartProbe && step < _countof(restart)) currentState = restart[step];
        else if (focusProbe && step < _countof(cycle)) currentState = cycle[step];
        else return XR_EVENT_UNAVAILABLE;
        cycling = true;
    }
    XrEventDataSessionStateChanged event{XR_TYPE_EVENT_DATA_SESSION_STATE_CHANGED, nullptr,
        session, currentState, predicted + 1 + eventIndex};
    eventDelivered = !(localMode && eventIndex == 2);
    ++eventIndex;
    memcpy(out, &event, sizeof(event));
    return XR_SUCCESS;
#endif
}

XrResult XRAPI_CALL xrBeginSession(XrSession s, const XrSessionBeginInfo* info) {
    if (s != session || currentState != XR_SESSION_STATE_READY || running ||
        begins != ends || info->primaryViewConfigurationType != stereo)
        return Fail(Order);
    ++begins;
    running = true;
    return XR_SUCCESS;
}

XrResult XRAPI_CALL xrEndSession(XrSession s) {
#ifdef UGEVR_ACTION_PROBE
    if (s != session || currentState != XR_SESSION_STATE_STOPPING || !running ||
        phase != Phase::Idle || ends || submitted != script::FirstRunPairs()) return Fail(Order);
#else
    if (!restartProbe || s != session || currentState != XR_SESSION_STATE_STOPPING ||
        !running || phase != Phase::Idle || ends || emptyFrames != 1) return Fail(Order);
#endif
    ++ends;
    running = false;
    return XR_SUCCESS;
}

XrResult XRAPI_CALL xrWaitFrame(XrSession s, const XrFrameWaitInfo*, XrFrameState* out) {
    if (s != session || !running || phase != Phase::Idle) return Fail(Order);
    phase = Phase::Waited;
    constexpr XrDuration period = 11111111;
    if (sleepProbe && emptyFrames == 4 && !invalidWakeEnds) {
        if (currentState != XR_SESSION_STATE_VISIBLE || predicted != 9 * period) return Fail(Order);
        predicted += sleepGap;
    }
    predicted += period;
    out->predictedDisplayTime = predicted;
    out->predictedDisplayPeriod = period;
    // The restarted session also waits for visibility before resuming projections.
    out->shouldRender = SuppressRendering() ? XR_FALSE : XR_TRUE;
    return XR_SUCCESS;
}

XrResult XRAPI_CALL xrBeginFrame(XrSession s, const XrFrameBeginInfo*) {
    if (s != session || phase != Phase::Waited) return Fail(Order);
    phase = Phase::Begun;
    return XR_SUCCESS;
}

XrResult XRAPI_CALL xrLocateViews(XrSession s, const XrViewLocateInfo* info, XrViewState* state,
        uint32_t n, uint32_t* count, XrView* out) {
    if (SuppressRendering() || (localMode && predicted == localBoundary)) return Fail(Order);
    if (s != session || phase != Phase::Begun || info->space != space || info->displayTime != predicted ||
        info->viewConfigurationType != stereo || n != 2) return Fail(Order);
    phase = Phase::Located;
    state->viewStateFlags = XR_VIEW_STATE_POSITION_VALID_BIT | XR_VIEW_STATE_ORIENTATION_VALID_BIT;
    *count = 2;
    memcpy(located, eyes, sizeof(eyes));
    if (sleepProbe && emptyFrames == 4) {
        if (!invalidWakeEnds) state->viewStateFlags = XR_VIEW_STATE_ORIENTATION_VALID_BIT;
        else for (auto& view : located) view.pose.position.x += .025f;
    }
    if (localMode && predicted > localBoundary)
        for (auto& view : located) view.pose.position.x += .125f;
    memcpy(out, located, sizeof(located));
    return XR_SUCCESS;
}

XrResult XRAPI_CALL xrAcquireSwapchainImage(XrSwapchain c, const XrSwapchainImageAcquireInfo* info, uint32_t* index) {
    if (sleepProbe && emptyFrames == 4 && !invalidWakeEnds) return Fail(Order);
    if (c != chain || phase != Phase::Located || !info || info->type != XR_TYPE_SWAPCHAIN_IMAGE_ACQUIRE_INFO ||
        info->next) return Fail(Order);
    phase = Phase::Acquired;
    *index = 0;
    return XR_SUCCESS;
}

XrResult XRAPI_CALL xrWaitSwapchainImage(XrSwapchain c, const XrSwapchainImageWaitInfo* info) {
    if (c != chain || phase != Phase::Acquired || !info || info->type != XR_TYPE_SWAPCHAIN_IMAGE_WAIT_INFO ||
        info->next || info->timeout != 1'000'000) return Fail(Order);
    phase = Phase::Writable;
    constexpr float black[4]{};
    context->ClearRenderTargetView(target.Get(), black);
    return XR_SUCCESS;
}

XrResult XRAPI_CALL xrReleaseSwapchainImage(XrSwapchain c, const XrSwapchainImageReleaseInfo* info) {
    if (c != chain || phase != Phase::Writable || !info || info->type != XR_TYPE_SWAPCHAIN_IMAGE_RELEASE_INFO ||
        info->next) return Fail(Order);
    phase = Phase::Released;
    return XR_SUCCESS;
}

bool ProjectionMatches(const XrFrameEndInfo& info) {
    if (info.layerCount != 1 || !info.layers || !info.layers[0] ||
        info.layers[0]->type != XR_TYPE_COMPOSITION_LAYER_PROJECTION) return false;
    auto layer = reinterpret_cast<const XrCompositionLayerProjection*>(info.layers[0]);
    if (layer->next || layer->layerFlags || layer->space != space || layer->viewCount != 2 || !layer->views)
        return false;
    for (unsigned i = 0; i < 2; ++i) {
        const auto& v = layer->views[i];
        const auto& rect = v.subImage.imageRect;
        if (v.type != XR_TYPE_COMPOSITION_LAYER_PROJECTION_VIEW || v.next ||
            memcmp(&v.pose, &located[i].pose, sizeof(v.pose)) || memcmp(&v.fov, &located[i].fov, sizeof(v.fov)) ||
            v.subImage.swapchain != chain || v.subImage.imageArrayIndex != i || rect.offset.x || rect.offset.y ||
            rect.extent.width != width || rect.extent.height != static_cast<int>(height)) return false;
    }
    return true;
}

// Independent byte oracle for the diagnostic shader. sRGB constants use
// round(255 * (1.055 * (linearByte / 255)^(1/2.4) - .055)). Alpha is exact.
bool MarkerColor(UINT slice, const BYTE* p) {
    constexpr int linear[][4] = {{32,128,192,73}, {160,64,96,181}};
    constexpr int encoded[][4] = {{99,188,225,73}, {208,137,165,181}};
    const bool exact = gammaProbe || selected == DXGI_FORMAT_R8G8B8A8_UNORM;
    const auto expected = exact ? linear[slice] : encoded[slice];
    for (int c = 0; c < 3; ++c) {
        const int channel = selected == DXGI_FORMAT_B8G8R8A8_UNORM_SRGB ? 2 - c : c;
        if (abs(p[channel] - expected[c]) > (exact ? 0 : 1)) return false;
    }
    return p[3] == expected[3];
}

// A 0.08 m square at 0.395 m projects to about 26 pixels.
Failure Inspect(UINT slice) {
    D3D11_MAPPED_SUBRESOURCE mapped{};
    if (FAILED(context->Map(staging.Get(), slice, D3D11_MAP_READ, 0, &mapped))) return Graphics;
    int white = 0, sumX = 0, sumY = 0;
    // Only projections advance the moving marker. Abandoned predictions do not.
    const int shift = 4 * static_cast<int>((submitted - 1) % 8) - 14;
    // A 25 mm head translation at 400 mm depth shifts both eyes by -8 px.
    const int center = (slice ? 117 : 138) + shift - (sleepProbe && invalidWakeEnds ? 8 : 0);
    const int centerY = static_cast<int>(height) / 2;
    const bool tall = height == 320;
    bool matches = true;
    for (int y = 0; y < static_cast<int>(height); ++y) {
        auto p = static_cast<const BYTE*>(mapped.pData) + y * mapped.RowPitch;
        for (int x = 0; x < width; ++x, p += 4) {
            const bool bright = colorProbe ? MarkerColor(slice, p) : p[0] >= 224 && p[1] >= 224 && p[2] >= 224;
            if (colorProbe && x == center && y == centerY)
                samples[slice] = (unsigned(p[0]) << 24) | (unsigned(p[1]) << 16) | (unsigned(p[2]) << 8) | p[3];
            const bool dark = p[0] <= 16 && p[1] <= 16 && p[2] <= 16;
            if (bright) { ++white; sumX += x; sumY += y; }
            if (abs(x - center) <= 10 && abs(y - centerY) <= (tall ? 13 : 10) && !bright) matches = false;
            if ((abs(x - center) > 15 || abs(y - centerY) > (tall ? 18 : 15)) && !dark) matches = false;
        }
    }
    context->Unmap(staging.Get(), slice);
    if (matches && white >= (tall ? 720 : 576) && white <= (tall ? 952 : 784) && abs(sumX - center * white) <= 2 * white &&
        abs(sumY - centerY * white) <= 2 * white) return None;
    return slice ? RightPixels : LeftPixels;
}

XrResult XRAPI_CALL xrEndFrame(XrSession s, const XrFrameEndInfo* info) {
    if (s != session || info->type != XR_TYPE_FRAME_END_INFO || info->next ||
        info->displayTime != predicted || info->environmentBlendMode != opaque) return Fail(Order);
    if (!info->layerCount) {
        if (info->layers) return Fail(Order);
        if (localMode && predicted == localBoundary) {
            if (localMode != 1 || phase != Phase::Begun || localEmpty++) return Fail(Order);
        } else if (SuppressRendering()) {
            if (phase != Phase::Begun || submitted != 5 ||
                emptyFrames >= (sleepProbe ? 4u : restartProbe ? 3u : 1u)) return Fail(Order);
            ++emptyFrames;
        } else if (sleepProbe && emptyFrames == 4 && !invalidWakeEnds) {
            if (phase != Phase::Located || submitted != 5 || currentState != XR_SESSION_STATE_VISIBLE)
                return Fail(Order);
            ++invalidWakeEnds;
        } else if (phase != Phase::Located) return Fail(Order);
        phase = Phase::Idle;
        return XR_SUCCESS;
    }
    if (phase != Phase::Released) return Fail(Order);
    phase = Phase::Idle;
    if (cycling) {
        if (currentState == XR_SESSION_STATE_VISIBLE) ++visiblePairs;
        else if (currentState == XR_SESSION_STATE_FOCUSED) ++resumedPairs;
        else return Fail(Order);
    }
    ++submitted;
    lastDisplayTime = predicted;
    if (!ProjectionMatches(*info)) return Fail(Projection);
    context->CopyResource(staging.Get(), image.Get());
    auto left = Inspect(0);
    auto right = Inspect(1);
    if (!left && !right) ++validPairs;
    else if (!failure) failure = left ? left : right;
    return XR_SUCCESS;
}

XrResult XRAPI_CALL xrDestroySwapchain(XrSwapchain c) {
    if (colorProbe && (!selected || cleanupStep++ != 0)) return Fail(Order);
    if (lossProbe && (losses != instances || cleanupStep++ != 0)) return Fail(Order);
    target.Reset();
    staging.Reset();
    image.Reset();
    return c == chain && phase == Phase::Idle ? XR_SUCCESS : Fail(Order);
}
XrResult XRAPI_CALL xrDestroySpace(XrSpace value) {
#ifdef UGEVR_ACTION_PROBE
    if (value != space) {
        if (value != reinterpret_cast<XrSpace>(script::setId + 10 + script::removed)) return Fail(Order);
        ++script::removed;
        return XR_SUCCESS;
    }
#endif
    if (colorProbe && (!madeSpace || cleanupStep++ != 1)) return Fail(Order);
    if (lossProbe && cleanupStep++ != 1) return Fail(Order);
    return value == space ? XR_SUCCESS : Fail(Order);
}
XrResult XRAPI_CALL xrDestroySession(XrSession s) {
    if (colorProbe && (!listed || madeSpace != (selected != 0) || cleanupStep++ != (selected ? 2u : 0u)))
        return Fail(Order);
    if (lossProbe && cleanupStep++ != 2) return Fail(Order);
    context.Reset();
    device.Reset();
    running = false;
    return s == session && !image ? XR_SUCCESS : Fail(Order);
}
}

EXPORT XrResult XRAPI_CALL xrDestroyInstance(XrInstance i) {
    if (colorProbe && (destroyed || cleanupStep++ != (selected ? 3u : 1u))) return Fail(Order);
    if (lossProbe) {
        if (cleanupStep++ != 3 || destroyed || running || device || i != instance) return Fail(Order);
        ++retired;
    }
    destroyed = true;
    return i == instance && !device ? XR_SUCCESS : Fail(Order);
}

#ifdef UGEVR_DEPTH_PROBE
#include "OpenXRDepthProbe.h"
#endif

EXPORT XrResult XRAPI_CALL xrGetInstanceProcAddr(XrInstance i, const char* name, PFN_xrVoidFunction* out) {
    if (!name || !out) return XR_ERROR_VALIDATION_FAILURE;
    *out = nullptr;
#ifdef UGEVR_DEPTH_PROBE
#define DEPTH_ENTRY(fn, impl) if (!strcmp(name, #fn)) { PFN_##fn ptr = impl; memcpy(out, &ptr, sizeof(ptr)); return XR_SUCCESS; }
    DEPTH_ENTRY(xrEnumerateInstanceExtensionProperties, DepthExtensions)
    DEPTH_ENTRY(xrCreateInstance, DepthInstance)
    if (i == instance) {
        DEPTH_ENTRY(xrEnumerateSwapchainFormats, DepthFormats)
        DEPTH_ENTRY(xrCreateSwapchain, DepthCreate)
        DEPTH_ENTRY(xrEnumerateSwapchainImages, DepthImages)
        DEPTH_ENTRY(xrAcquireSwapchainImage, DepthAcquire)
        DEPTH_ENTRY(xrWaitSwapchainImage, DepthWait)
        DEPTH_ENTRY(xrReleaseSwapchainImage, DepthRelease)
        DEPTH_ENTRY(xrEndFrame, DepthEnd)
        DEPTH_ENTRY(xrDestroySwapchain, DepthDestroy)
    }
#undef DEPTH_ENTRY
#endif
#define ENTRY(fn) if (!strcmp(name, #fn)) { PFN_##fn ptr = fn; memcpy(out, &ptr, sizeof(ptr)); return XR_SUCCESS; }
    ENTRY(xrEnumerateInstanceExtensionProperties)
    ENTRY(xrCreateInstance)
    if (i != instance) return XR_ERROR_HANDLE_INVALID;
#ifdef UGEVR_ACTION_PROBE
    using namespace script;
    ENTRY(xrStringToPath)
    ENTRY(xrCreateActionSet)
    ENTRY(xrCreateAction)
    ENTRY(xrSuggestInteractionProfileBindings)
    ENTRY(xrCreateActionSpace)
    ENTRY(xrAttachSessionActionSets)
    ENTRY(xrSyncActions)
    ENTRY(xrGetCurrentInteractionProfile)
    ENTRY(xrGetActionStateBoolean)
    ENTRY(xrGetActionStateFloat)
    ENTRY(xrGetActionStateVector2f)
    ENTRY(xrGetActionStatePose)
    ENTRY(xrLocateSpace)
    ENTRY(xrDestroyActionSet)
#endif
    ENTRY(xrDestroyInstance)
    ENTRY(xrGetSystem)
    ENTRY(xrEnumerateViewConfigurations)
    ENTRY(xrEnumerateViewConfigurationViews)
    ENTRY(xrEnumerateEnvironmentBlendModes)
    ENTRY(xrGetD3D11GraphicsRequirementsKHR)
    ENTRY(xrCreateSession)
    ENTRY(xrCreateReferenceSpace)
    ENTRY(xrEnumerateSwapchainFormats)
    ENTRY(xrCreateSwapchain)
    ENTRY(xrEnumerateSwapchainImages)
    ENTRY(xrPollEvent)
    ENTRY(xrBeginSession)
    ENTRY(xrEndSession)
    ENTRY(xrWaitFrame)
    ENTRY(xrBeginFrame)
    ENTRY(xrLocateViews)
    ENTRY(xrAcquireSwapchainImage)
    ENTRY(xrWaitSwapchainImage)
    ENTRY(xrReleaseSwapchainImage)
    ENTRY(xrEndFrame)
    ENTRY(xrDestroySwapchain)
    ENTRY(xrDestroySpace)
    ENTRY(xrDestroySession)
#undef ENTRY
    return XR_ERROR_FUNCTION_UNSUPPORTED;
}

// The fixture remains loaded across two distinct owners. Never reset a live
// instance or discard earlier pixel failures, time or projection counts.
EXPORT int __cdecl ProbePrepareResize() {
    if (!destroyed || !bound || running || colorProbe || focusProbe || restartProbe || failure ||
        submitted != 4 || validPairs != 4 || height != 256 || phase != Phase::Idle ||
        device || context || image || staging || target) return 0;
    height = 320;
    destroyed = false;
    currentState = XR_SESSION_STATE_UNKNOWN;
    eventDelivered = false;
    eventIndex = begins = ends = 0;
    return 1;
}

EXPORT int __cdecl ProbeEnableColor(unsigned offer) {
    if (bound || colorProbe || lossProbe || focusProbe || restartProbe ||
        (offer != 28 && offer != 29 && offer != 91 && offer != 87)) return 0;
    colorProbe = true;
    format = static_cast<DXGI_FORMAT>(offer);
    return 1;
}

EXPORT int __cdecl ProbeEnableGammaColor(unsigned offer) {
    if (!ProbeEnableColor(offer)) return 0;
    gammaProbe = true;
    return 1;
}

EXPORT int __cdecl ProbeEnableLocal(unsigned mode) {
    if (bound || localMode || colorProbe || lossProbe || focusProbe || restartProbe || (mode != 1 && mode != 2))
        return 0;
    localMode = mode;
    return 1;
}

EXPORT int __cdecl ProbeReadLocal(unsigned* events, unsigned* empty) {
    if (!localMode || !destroyed || device || running || failure || !events || !empty) return 0;
    *events = localEvents;
    *empty = localEmpty;
    return 1;
}

EXPORT int __cdecl ProbeReadColor(unsigned* actual, unsigned* left, unsigned* right) {
    if (!colorProbe || !destroyed || !listed || device || context || image || target || staging ||
        cleanupStep != (selected ? 4u : 2u) || !actual || !left || !right) return 0;
    *actual = selected;
    *left = samples[0];
    *right = samples[1];
    return 1;
}

EXPORT int __cdecl ProbeEnableLossCycle() {
    if (bound || colorProbe || lossProbe || focusProbe || restartProbe) return 0;
    lossProbe = true;
    return 1;
}

EXPORT int __cdecl ProbeReadLoss(unsigned* created, unsigned* lost, unsigned* drained) {
    if (!lossProbe || !destroyed || cleanupStep != 4 || !created || !lost || !drained) return 0;
    *created = instances;
    *lost = losses;
    *drained = retired;
    return 1;
}

EXPORT int __cdecl ProbeEnableRestartCycle() {
    if (bound || colorProbe || lossProbe || focusProbe || restartProbe) return 0;
    restartProbe = true;
    return 1;
}

EXPORT int __cdecl ProbeReadRestart(unsigned* started, unsigned* stopped) {
    if (!restartProbe || !destroyed || !started || !stopped) return 0;
    *started = begins;
    *stopped = ends;
    return 1;
}

EXPORT int __cdecl ProbeEnableFocusCycle() {
    if (bound || colorProbe || lossProbe || focusProbe || restartProbe) return 0;
    focusProbe = true;
    return 1;
}

EXPORT int __cdecl ProbeEnableSleepCycle() {
#if defined(UGEVR_DEPTH_PROBE) || defined(UGEVR_ACTION_PROBE)
    return 0;
#else
    if (localMode || !ProbeEnableFocusCycle()) return 0;
    sleepProbe = true;
    return 1;
#endif
}

EXPORT int __cdecl ProbeReadSleep(unsigned* started, unsigned* stopped, unsigned* invalid) {
    if (!sleepProbe || !destroyed || running || device || context || image || target || staging ||
        phase != Phase::Idle || !started || !stopped || !invalid) return 0;
    *started = begins;
    *stopped = ends;
    *invalid = invalidWakeEnds;
    return 1;
}

EXPORT int __cdecl ProbeReadFocus(unsigned* visible, unsigned* empty, unsigned* resumed) {
    if ((!focusProbe && !restartProbe) || !destroyed || !visible || !empty || !resumed) return 0;
    *visible = visiblePairs;
    *empty = emptyFrames;
    *resumed = resumedPairs;
    return 1;
}

EXPORT void __cdecl ProbeDescribe(ID3D11Texture2D* source, D3D11_TEXTURE2D_DESC* desc) {
    if (source && desc) source->GetDesc(desc);
}

EXPORT int __cdecl ProbeBind(ID3D11Texture2D* bootstrap) {
    if (!bootstrap || bound) return 0;
    ComPtr<ID3D11Device> source;
    bootstrap->GetDevice(&source);
    ComPtr<IDXGIDevice> dxgi;
    ComPtr<IDXGIAdapter> adapter;
    DXGI_ADAPTER_DESC desc{};
    if (FAILED(source.As(&dxgi)) || FAILED(dxgi->GetAdapter(&adapter)) || FAILED(adapter->GetDesc(&desc))) return 0;
    luid = desc.AdapterLuid;
    bound = true;
    return 1;
}

EXPORT int __cdecl ProbeRead(uint64_t* frames, uint64_t* pairs, uint64_t* time, int* error) {
    if (!bound || !destroyed || !frames || !pairs || !time || !error) return 0;
    *frames = submitted;
    *pairs = validPairs;
    *time = lastDisplayTime;
    *error = failure;
    return 1;
}
