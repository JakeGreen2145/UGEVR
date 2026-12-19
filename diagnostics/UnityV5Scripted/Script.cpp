#include "Script.h"
#ifdef UGEVR_V5_FIXTURE
#include "../UnityV5Transport/Fixture.h"
#include <atomic>
#endif
#include "../UnityV5OpenXR/StagedD3D12OpenXR.h"
#include <cstdio>
#include <cmath>
#include <cstring>

namespace scripted {
namespace {
using namespace ugevr::openxr;
using Microsoft::WRL::ComPtr;
constexpr auto format = DXGI_FORMAT_R8G8B8A8_UNORM;
#ifdef UGEVR_V5_CAMERA
#ifdef UGEVR_V5_TEST_LOADER
UINT imageWidth = 128, imageHeight = 64;
unsigned sessionPolls;
#else
constexpr UINT imageWidth = 128, imageHeight = 64;
#endif
XrTime display = 123456789;
#else
constexpr UINT imageWidth = 13, imageHeight = 7;
constexpr XrTime display = 123456789;
#endif
const auto instance = reinterpret_cast<XrInstance>(1);
const auto session = reinterpret_cast<XrSession>(2);
const auto space = reinterpret_cast<XrSpace>(3);
const auto chain = reinterpret_cast<XrSwapchain>(4);

ComPtr<ID3D12Device> device;
ComPtr<ID3D12Resource> image;
ID3D12CommandQueue* queue;
v5copy::Eyes original;
XrView views[2]{};
#ifdef UGEVR_V5_CAMERA
std::array<XrView, 2> predictedViews{};
#endif
Identity tag{};
DWORD owner;
bool validated, submitted, closed, rejected, ready;
unsigned phase;
#ifdef UGEVR_V5_FIXTURE
bool skip;
unsigned visibleEvents, events, waits;
XrStructureType terminalEvent = XR_TYPE_UNKNOWN;
#endif
uint64_t counter;

XrResult XRAPI_CALL Requirements(XrInstance, XrSystemId, XrGraphicsRequirementsD3D12KHR* out) {
#ifdef UGEVR_V5_TEST_LOADER
    using Adapter = int (*)(LUID*);
    Adapter read{};
    auto plugin = GetModuleHandleW(L"UgevrV5Transport.dll");
    if (!plugin) return XR_ERROR_GRAPHICS_DEVICE_INVALID;
    auto raw = GetProcAddress(plugin, "V5BoundAdapter");
    std::memcpy(&read, &raw, sizeof(read));
    if (!read || !read(&out->adapterLuid)) return XR_ERROR_GRAPHICS_DEVICE_INVALID;
    if (GetEnvironmentVariableW(L"UGEVR_TEST_BAD_LUID", nullptr, 0)) out->adapterLuid.LowPart ^= 1;
#else
    out->adapterLuid = device->GetAdapterLuid();
#endif
    out->minFeatureLevel = D3D_FEATURE_LEVEL_11_0;
    return XR_SUCCESS;
}
XrResult XRAPI_CALL Create(XrInstance, const XrSessionCreateInfo* info, XrSession* out) {
    auto* binding = static_cast<const XrGraphicsBindingD3D12KHR*>(info->next);
#ifdef UGEVR_V5_TEST_LOADER
    if (!binding || !binding->device || !binding->queue) return XR_ERROR_GRAPHICS_DEVICE_INVALID;
    if (FAILED(binding->queue->GetDevice(IID_PPV_ARGS(&device)))) return XR_ERROR_GRAPHICS_DEVICE_INVALID;
    if (auto warp = GetModuleHandleW(L"WarpHost.dll")) {
        int (*separate)(ID3D12CommandQueue*){};
        auto raw = GetProcAddress(warp, "WarpPrivate");
        std::memcpy(&separate, &raw, sizeof(separate));
        if (!separate || !separate(binding->queue)) return XR_ERROR_GRAPHICS_DEVICE_INVALID;
    }
    validated = ready = true;
#endif
    if (!binding || binding->device != device.Get() || !binding->queue ||
        binding->queue->GetDesc().Type != D3D12_COMMAND_LIST_TYPE_DIRECT) return XR_ERROR_GRAPHICS_DEVICE_INVALID;
    queue = binding->queue;
    *out = session;
    return XR_SUCCESS;
}
XrResult XRAPI_CALL Formats(XrSession, uint32_t capacity, uint32_t* count, int64_t* out) {
    *count = 1;
    if (capacity) *out = format;
    return XR_SUCCESS;
}
XrResult XRAPI_CALL Local(XrSession, const XrReferenceSpaceCreateInfo*, XrSpace* out) {
    *out = space;
    return XR_SUCCESS;
}
XrResult XRAPI_CALL Color(XrSession, const XrSwapchainCreateInfo* info, XrSwapchain* out) {
    if (info->arraySize != 2 || info->format != format || info->width != imageWidth || info->height != imageHeight)
        return XR_ERROR_VALIDATION_FAILURE;
    D3D12_RESOURCE_DESC desc{};
    desc.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D;
    desc.Width = info->width;
    desc.Height = info->height;
    desc.Format = format;
    desc.DepthOrArraySize = 2;
    desc.MipLevels = 1;
    desc.SampleDesc.Count = 1;
    desc.Flags = D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
    D3D12_HEAP_PROPERTIES heap{};
    heap.Type = D3D12_HEAP_TYPE_DEFAULT;
    heap.CreationNodeMask = heap.VisibleNodeMask = 1;
    if (FAILED(device->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &desc,
        D3D12_RESOURCE_STATE_RENDER_TARGET, nullptr, IID_PPV_ARGS(&image)))) return XR_ERROR_RUNTIME_FAILURE;
    *out = chain;
    return XR_SUCCESS;
}
XrResult XRAPI_CALL Poll(XrInstance, XrEventDataBuffer* out) {
#ifdef UGEVR_V5_TEST_LOADER
    if (++sessionPolls != 2) return XR_EVENT_UNAVAILABLE;
#endif
#ifdef UGEVR_V5_FIXTURE
    static unsigned polls;
    if (++polls == 1) return XR_EVENT_UNAVAILABLE;
    if (polls > 2) {
        if (visibleEvents) {
            --visibleEvents;
            XrEventDataSessionStateChanged visible{XR_TYPE_EVENT_DATA_SESSION_STATE_CHANGED, nullptr,
                session, XR_SESSION_STATE_VISIBLE};
            std::memcpy(out, &visible, sizeof(visible));
        } else if (terminalEvent == XR_TYPE_EVENT_DATA_SESSION_STATE_CHANGED) {
            XrEventDataSessionStateChanged stop{terminalEvent, nullptr, session, XR_SESSION_STATE_STOPPING};
            std::memcpy(out, &stop, sizeof(stop));
            terminalEvent = XR_TYPE_UNKNOWN;
        } else if (terminalEvent == XR_TYPE_EVENT_DATA_REFERENCE_SPACE_CHANGE_PENDING) {
            XrEventDataReferenceSpaceChangePending local{terminalEvent, nullptr, session, XR_REFERENCE_SPACE_TYPE_LOCAL};
            std::memcpy(out, &local, sizeof(local));
            terminalEvent = XR_TYPE_UNKNOWN;
        } else if (terminalEvent == XR_TYPE_EVENT_DATA_INSTANCE_LOSS_PENDING) {
            XrEventDataInstanceLossPending loss{terminalEvent};
            std::memcpy(out, &loss, sizeof(loss));
            terminalEvent = XR_TYPE_UNKNOWN;
        } else return XR_EVENT_UNAVAILABLE;
        ++events;
        return XR_SUCCESS;
    }
    ++events;
#endif
    XrEventDataSessionStateChanged change{XR_TYPE_EVENT_DATA_SESSION_STATE_CHANGED, nullptr, session, XR_SESSION_STATE_READY};
    std::memcpy(out, &change, sizeof(change));
    return XR_SUCCESS;
}
XrResult XRAPI_CALL Enumerate(XrSwapchain, uint32_t capacity, uint32_t* count, XrSwapchainImageBaseHeader* out) {
    *count = 1;
    if (capacity) reinterpret_cast<XrSwapchainImageD3D12KHR*>(out)->texture = image.Get();
    return XR_SUCCESS;
}

XrResult XRAPI_CALL Wait(XrSession, const XrFrameWaitInfo*, XrFrameState* state) {
    if (phase) return XR_ERROR_CALL_ORDER_INVALID;
    phase = 1;
    state->predictedDisplayTime = display;
    state->shouldRender = XR_TRUE;
#ifdef UGEVR_V5_FIXTURE
    ++waits;
    if (skip) state->shouldRender = XR_FALSE;
#endif
    return XR_SUCCESS;
}
XrResult XRAPI_CALL Begin(XrSession, const XrFrameBeginInfo*) {
    if (phase != 1) return XR_ERROR_CALL_ORDER_INVALID;
    phase = 2;
    return XR_SUCCESS;
}
XrResult XRAPI_CALL Locate(XrSession, const XrViewLocateInfo* info, XrViewState* state,
                           uint32_t capacity, uint32_t* count, XrView* out) {
    if (phase != 2 || info->displayTime != display || capacity != 2) return XR_ERROR_CALL_ORDER_INVALID;
    state->viewStateFlags = XR_VIEW_STATE_ORIENTATION_VALID_BIT | XR_VIEW_STATE_POSITION_VALID_BIT;
    *count = 2;
    for (unsigned i = 0; i < 2; ++i) {
#ifdef UGEVR_V5_CAMERA
        const float head = tag.number % 3 == 1 ? .125f : tag.number % 3 == 2 ? -.125f : 0.f;
        const float shift = i ? .0625f : -.0625f;
        out[i].pose = {{0, 0, 0, 1}, {head + (i ? .03125f : -.03125f), 0, 0}};
        out[i].fov = {atanf(-1.f + shift), atanf(1.f + shift), atanf(.5f), atanf(-.5f)};
#else
        out[i].pose = {{0, 0, 0, 1}, {i ? .032f : -.032f, 0, 0}};
        out[i].fov = {-.7f, .8f, .9f, -.6f};
#endif
        views[i] = out[i];
    }
    phase = 3;
    return XR_SUCCESS;
}
XrResult XRAPI_CALL Acquire(XrSwapchain, const XrSwapchainImageAcquireInfo*, uint32_t* index) {
    if (phase != 3 || !validated || !ready) return XR_ERROR_CALL_ORDER_INVALID;
    phase = 4;
    *index = 0;
    return XR_SUCCESS;
}
XrResult XRAPI_CALL WaitImage(XrSwapchain, const XrSwapchainImageWaitInfo*) {
    if (phase != 4) return XR_ERROR_CALL_ORDER_INVALID;
    phase = 5;
    return XR_SUCCESS;
}
XrResult XRAPI_CALL Release(XrSwapchain, const XrSwapchainImageReleaseInfo*) {
    if (phase != 5 || !Read(queue, image.Get())) return XR_ERROR_RUNTIME_FAILURE;
    phase = 6;
    return XR_SUCCESS;
}
XrResult XRAPI_CALL End(XrSession, const XrFrameEndInfo* info) {
    if (info->displayTime != display) return XR_ERROR_TIME_INVALID;
    if (!info->layerCount) {
        phase = 8;
        return XR_SUCCESS;
    }
    if (phase != 6 || info->layerCount != 1 || info->layers[0]->type != XR_TYPE_COMPOSITION_LAYER_PROJECTION)
        return XR_ERROR_VALIDATION_FAILURE;
    auto* layer = reinterpret_cast<const XrCompositionLayerProjection*>(info->layers[0]);
    if (layer->space != space || layer->viewCount != 2) return XR_ERROR_VALIDATION_FAILURE;
    for (unsigned i = 0; i < 2; ++i) {
        const auto& v = layer->views[i];
        const auto& rect = v.subImage.imageRect;
        if (v.subImage.swapchain != chain || v.subImage.imageArrayIndex != i ||
            rect.offset.x || rect.offset.y || rect.extent.width != int(imageWidth) || rect.extent.height != int(imageHeight) ||
            std::memcmp(&v.pose, &views[i].pose, sizeof(v.pose)) ||
            std::memcmp(&v.fov, &views[i].fov, sizeof(v.fov))) return XR_ERROR_VALIDATION_FAILURE;
    }
    phase = 7;
    return XR_SUCCESS;
}

D3D12SessionDispatch dispatch{Requirements, Create, Local, Color, Poll,
    [](XrSession, const XrSessionBeginInfo*) { return XR_SUCCESS; },
    [](XrSession) { return XR_SUCCESS; },
    [](XrSwapchain) { image.Reset(); return XR_SUCCESS; },
    [](XrSpace) { return XR_SUCCESS; },
    [](XrSession) { return XR_SUCCESS; },
    {Enumerate, Wait, Begin, Locate, Acquire, WaitImage, Release, End}, Formats};
#ifdef UGEVR_V5_TEST_LOADER
}
}
#include "../UnityV5Mono/Loader.inl"
#elif defined(UGEVR_V5_FIXTURE)
#include "../UnityV5Transport/Fixture.inl"
#else
// One disposable pinned process. Only the issuing thread destroys a retired session.
v5xr::StagedD3D12OpenXR* route;
}

v5copy::Ticket Stage(UINT64 epoch, v5copy::Eyes pair) {
    if (!route || owner != GetCurrentThreadId() || tag.epoch != epoch ||
        pair.left != original.left || pair.right != original.right) return {};
    return route->Stage({tag.generation, tag.number, tag.time}, tag.revision, pair);
}

int Finish(v5copy::Result& state) {
    if (!route || rejected || !validated || owner != GetCurrentThreadId()) return -9;
    auto progress = route->Finish(tag.revision);
    validated = false;
    state = progress.producer;
    if (!progress.finished) return 0;
    const auto& report = *progress.finished;
    const auto& frame = report.protocol.frame;
    submitted = state == v5copy::Result::Ready && phase == 7 &&
        report.protocol.outcome == Outcome::Submitted && report.transfer == ugevr::d3d12::Result::Queued &&
        frame.generation == tag.generation && frame.number == tag.number && frame.displayTime == tag.time;
    return submitted ? 1 : -5;
}

bool Stop() {
    if (!route) return closed || !submitted;
    if (owner != GetCurrentThreadId()) return false;
    (void)route->Stop();
    const auto& status = route->Status();
    if (status.draining) return false;
    // Stop has canceled the producer token. The GL marker takes over its
    // independent drain even when the original frame fence is still pending.
    closed = status.destroySession == XR_SUCCESS && status.destroySpace == XR_SUCCESS && status.destroyColor == XR_SUCCESS;
    delete route;
    route = nullptr;
    device.Reset();
    return closed || !submitted;
}

const char* Evidence() {
    static char line[256];
    sprintf_s(line, " xr=scripted generation=%llu number=%llu time=%lld revision=%llu epochXR=%llu phase=%u projection=%d closed=%d",
        tag.generation, tag.number, tag.time, tag.revision, tag.epoch, phase, int(submitted), int(closed));
    return line;
}
}

extern "C" __declspec(dllexport) int ProbePredict(ID3D12Resource* left, ID3D12Resource* right,
                                                 UINT64 revision, scripted::Identity* out) {
    using namespace scripted;
    if (!left || !right || left == right || !revision || !out || owner ||
        FAILED(left->GetDevice(IID_PPV_ARGS(&device)))) return 0;
    owner = GetCurrentThreadId();
    original = {left, right};
    tag.epoch = V5Generation();
    auto take = [](void* token, v5copy::Eyes* eyes) {
        auto state = V5Take(token, eyes);
        ready = state == v5copy::Result::Ready;
        return state;
    };
    route = new (std::nothrow) v5xr::StagedD3D12OpenXR({V5Generation, V5Stage, take, V5Cancel}, dispatch, counter);
    if (!route || !route->Create(instance, 9, device.Get(), imageWidth, imageHeight, format) || !route->Poll()) return 0;
    std::array<XrView, 2> located{};
    auto prediction = route->Predict(counter, 1, revision, located);
    if (prediction.outcome != Outcome::Predicted || prediction.frame.displayTime != display) return 0;
#ifdef UGEVR_V5_CAMERA
    predictedViews = located;
#endif
    tag = {prediction.frame.generation, prediction.frame.number, prediction.frame.displayTime, revision, tag.epoch};
    *out = tag;
    return 1;
}

extern "C" __declspec(dllexport) int ProbeValidate(const scripted::Identity* current, UINT64 revision) {
    using namespace scripted;
    if (!current || !route || owner != GetCurrentThreadId() || revision != tag.revision ||
        std::memcmp(current, &tag, sizeof(tag)) || V5Generation() != tag.epoch) rejected = true;
    validated = !rejected;
    return validated ? 1 : 0;
}

#ifdef UGEVR_V5_CAMERA
#include "../UnityV5Camera/CameraPrediction.inl"
#endif
#endif
