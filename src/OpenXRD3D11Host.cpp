#include "OpenXrHostSnapshot.h"
#include "OpenXRD3D11Handoff.h"
#include "OpenXREyeGaze.h"
#include "D3D11HiddenAreaDepth.h"
#include "D3D11SpatialUpscaler.h"
#include <memory>
#include <condition_variable>
#include <chrono>
#include <string>
#ifdef UGEVR_OPENXR_ACTIONS
#include "OpenXRActionMailbox.h"
#endif

namespace ugevr::openxr {
namespace {
using Microsoft::WRL::ComPtr;
using Event = void (__stdcall *)(int, void*);
struct Host {
    std::wstring path;
    ComPtr<ID3D11Texture2D> source;
    ComPtr<ID3D11Device> device;
    DXGI_FORMAT format{};
    SceneColor scene = SceneColor::Exact;
    bool requestDepth = false, requestGaze = false;
    bool depthEnabled = false;
    bool requestWarp = false, warpEnabled = false, warpSubmitted = false, warpCleanupFailed = false;
    WarpOutcome lastWarpOutcome = WarpOutcome::None;
    uint64_t lastWarpGeneration = 0, lastWarpFrame = 0;
    int destroyDepth = absent;
    DXGI_FORMAT depthFormats[2]{};
    std::optional<TransferResult> writeRefusal;
    DWORD owner = 0;
#ifdef UGEVR_OPENXR_ACTIONS
    ActionMailbox actions;
#endif
    std::optional<D3D11Handoff> bridge;
    Snapshot status;
    int issued = 0;
    bool busy = false, stopping = false;

    void Observe() noexcept {
        const auto& instance = bridge->Instance();
        const auto& info = instance.Status();
        status.loaderError = info.loaderError;
        status.failedCall = info.failedCall;
        if (info.failure) status.failure = *info.failure;
        if (info.destroyInstance) status.instance = *info.destroyInstance;
        if (auto s = instance.Session()) {
            status.generation = s->generation;
            status.state = s->state;
            status.restart = s->restart;
            status.reason = s->reason;
            if (s->failure) status.failure = *s->failure;
            if (s->failedFrameCall) status.failedCall = s->failedFrameCall;
            if (s->destroyColor) status.color = *s->destroyColor;
            depthEnabled = s->depthEnabled;
            warpEnabled = s->warpEnabled;
            warpSubmitted = s->warpSubmitted;
            lastWarpOutcome = s->lastWarpOutcome;
            lastWarpGeneration = s->lastWarpGeneration;
            lastWarpFrame = s->lastWarpFrame;
            warpCleanupFailed = s->destroyMotion.value_or(XR_SUCCESS) != XR_SUCCESS ||
                s->destroyWarpDepth.value_or(XR_SUCCESS) != XR_SUCCESS;
            if (s->destroyDepth) destroyDepth = *s->destroyDepth;
            if (s->destroySpace) status.space = *s->destroySpace;
            if (s->destroySession) status.session = *s->destroySession;
            if (s->restart != Restart::None) status.phase = Phase::Failed;
#ifdef UGEVR_OPENXR_ACTIONS
            if (s->destroyInput && *s->destroyInput != XR_SUCCESS) {
                status.failedCall = "action cleanup";
                status.failure = *s->destroyInput;
                status.phase = Phase::Failed;
            }
#endif
        }
        const auto& last = bridge->Last().protocol;
        status.finished = last.frame.number;
        status.outcome = last.outcome;
        if (last.outcome == Outcome::WriteFailed && !writeRefusal)
            writeRefusal = bridge->Last().transfer.value_or(TransferResult::MissingInput);
    }

    void Run(int event, uint64_t& counter) {
        if (!event) {
            if (bridge) {
                if (bridge->Abandon()) ++status.abandoned;
                bridge->Stop();
                Observe();
                bridge.reset();
            }
            source.Reset();
            auto failed = [](int result) { return result != absent && result != XR_SUCCESS; };
            const bool incomplete = (requestDepth || requestWarp) && (warpCleanupFailed ||
                failed(destroyDepth) || failed(status.color) ||
                failed(status.space) || failed(status.session) || failed(status.instance) ||
                (depthEnabled && (destroyDepth || status.color || status.space || status.session || status.instance)));
            status.phase = incomplete ? Phase::CleanupFailed : Phase::Drained;
            return;
        }
        if (event > 0) {
            if (ugevr::ConsumeSpatialUpscalePairFailure()) {
                if (bridge && bridge->Abandon()) ++status.abandoned;
                if (bridge) Observe();
                return;
            }
            if (bridge && bridge->Complete(event)) Observe();
            return;
        }

        status.tick = -event;
        if (!bridge) {
            bridge.emplace(counter, requestDepth, requestWarp, requestGaze);
            source->GetDevice(&device);
            source.Reset();
#ifdef UGEVR_OPENXR_ACTIONS
            if (actions.enabled && !actions.motion) {
                // This controlled recipient requires the already-bound private
                // probe. Reject other loaders before any instance or session call.
                auto module = GetModuleHandleW(path.c_str());
                if (!module || !GetProcAddress(module, "ProbeReadActions") ||
                    !GetProcAddress(module, "xrGetInstanceProcAddr")) {
                    status.phase = Phase::Failed;
                    status.failedCall = "scripted action loader";
                    status.failure = XR_ERROR_FUNCTION_UNSUPPORTED;
                    return;
                }
            }
#endif
            bool opened = bridge->Load(path.c_str());
            if (!opened || !bridge->CreateSession(device.Get(), format, scene)) {
                status.phase = Phase::Failed;
                Observe();
                return;
            }
            const bool gazeSupported = bridge->Instance().Status().eyeGazeSupported;
            const auto resolve = bridge->Instance().Resolver();
            std::unique_ptr<EyeGaze> gaze;
            if (gazeSupported) gaze.reset(new (std::nothrow) EyeGaze(resolve));
            std::unique_ptr<SessionInput> input;
#ifdef UGEVR_OPENXR_ACTIONS
            if (actions.enabled) {
                auto hands = std::make_unique<Actions>(resolve, ActionMailbox::Receive, &actions, actions.bindings,
                    ActionScope::FullPair, actions.haptics ? &actions.feedback : nullptr);
                hands->gaze = std::move(gaze);
                input = std::move(hands);
            }
#endif
            if (gaze) input = std::move(gaze);
            if (input && !bridge->AttachInput(std::move(input))) {
                status.phase = Phase::Failed;
                Observe();
                return;
            }
        }
#ifdef UGEVR_OPENXR_ACTIONS
        actions.taken = {};
#endif
        if (bridge->Abandon()) ++status.abandoned;
        // A visibility event can precede an already-effective LOCAL change.
        // Do not locate views until the queue is empty, even across busy ticks.
        for (unsigned count = 0; bridge->Poll(); ++count) {
            if (count == 15) {
                status.phase = Phase::Waiting;
                Observe();
                return;
            }
        }
        auto generation = bridge->Instance().Session()->generation;
        status.phase = generation ? Phase::Running : Phase::Waiting;
        if (generation) (void)bridge->Predict(generation, status.tick);
        Observe();
    }
};

// One route per loaded plugin. The slot can only be freed after the owner
// has destroyed the bridge. Neither event data nor managed handles are pointers.
std::mutex gate;
std::condition_variable completed;
Host* slot = nullptr;
uintptr_t identity = 0;
uint64_t generationCounter = 0;

Host* Find(void* token) noexcept {
    return reinterpret_cast<uintptr_t>(token) == identity ? slot : nullptr;
}

void __stdcall Render(int event, void* token) noexcept {
    std::unique_lock lock(gate);
    auto h = Find(token);
    if (!h || h->busy || h->status.phase == Phase::Drained || h->status.phase == Phase::CleanupFailed ||
        h->stopping != (event == 0) || (event && h->status.phase == Phase::Failed)) return;
    if (event < 0 && (event < -h->issued || event >= -h->status.tick)) return;
    if (event > 0 && !h->owner) return;
    if (!h->owner) h->owner = GetCurrentThreadId();
    if (h->owner != GetCurrentThreadId()) return;
    h->busy = true;
    lock.unlock();
    try {
        h->Run(event, generationCounter);
    } catch (...) {
        h->status.phase = Phase::Failed;
        h->status.failedCall = "render callback";
        h->status.failure = XR_ERROR_RUNTIME_FAILURE;
    }
    // A failed frame can retire the session before the explicit drain.
    // Keep GPU cleanup on this owner while the slot is still marked busy.
    if (!event || h->status.phase == Phase::Failed) {
        ugevr::ResetHiddenAreaDepth();
        ugevr::ResetSpatialUpscaler();
        h->device.Reset();
    }
    lock.lock();
    h->busy = false;
    completed.notify_all();
}
}

#define HOST_API extern "C" __declspec(dllexport)
#ifdef UGEVR_OPENXR_ACTIONS
#include "OpenXRActionExports.h"
#endif
HOST_API int UgevrXr11EnableEyeGaze(void* token) noexcept {
    std::lock_guard lock(gate);
    auto h = Find(token);
    if (!h || h->busy || h->issued || h->stopping || h->status.phase != Phase::Created) return 0;
    h->requestGaze = true;
    return 1;
}
HOST_API Event UgevrXr11Event() noexcept { return Render; }

HOST_API auto __cdecl UgevrGetHiddenAreaRenderEventFunc() noexcept {
    return &ugevr::HiddenAreaDepthEvent;
}

HOST_API int __cdecl UgevrSpatialUpscalerAvailable() noexcept {
    return ugevr::IsSpatialUpscalerCompilerAvailable() ? 1 : 0;
}

HOST_API auto __cdecl UgevrGetSpatialUpscalerEventFunc() noexcept {
    return &ugevr::SpatialUpscaleEvent;
}

HOST_API int __cdecl UgevrStageSpatialUpscaleD3D11(int eyeSlot, void* source, void* destination,
                                                   float sharpness, int flags) noexcept {
    return ugevr::StageSpatialUpscale(eyeSlot, static_cast<ID3D11Texture2D*>(source),
                                      static_cast<ID3D11Texture2D*>(destination), sharpness, flags) ? 1 : 0;
}

HOST_API int __cdecl UgevrGetSpatialUpscalerStatus() noexcept {
    return ugevr::GetSpatialUpscalerStatus();
}

// The DLL has one exclusive slot. Render releases gate while busy, so never
// touch the session until its prediction has finished publishing both eyes.
static const HiddenAreaMesh* ActiveMask(int eye) noexcept {
    if (!slot || slot->busy || slot->stopping || slot->status.phase != Phase::Running || !slot->bridge)
        return nullptr;
    return slot->bridge->Instance().Mask(eye);
}

HOST_API int __cdecl UgevrReadHiddenAreaMesh(int eye, float* pairs, int capacity, int* count, uint64_t* version) noexcept {
    std::lock_guard lock(gate);
    if (auto mesh = ActiveMask(eye)) return mesh->Read(pairs, capacity, count, version);
    return HiddenAreaMesh{}.Read(pairs, capacity, count, version);
}

HOST_API int __cdecl UgevrPrepareHiddenAreaD3D11(int eye, int reversedZ) noexcept {
    if (static_cast<unsigned>(reversedZ) >= 2) return 0;
    std::lock_guard lock(gate);
    auto mesh = ActiveMask(eye);
    return mesh && ugevr::PrepareHiddenAreaDepth(slot->device.Get(), *mesh, eye | (reversedZ << 1)) ? 1 : 0;
}

static void* CreateHost(const wchar_t* path, ID3D11Texture2D* source, DXGI_FORMAT format,
                        SceneColor scene, bool requestDepth = false, bool requestWarp = false) noexcept {
    if (!path || !*path || !source) return nullptr;
    try {
        auto h = std::make_unique<Host>();
        h->path = path;
        h->source = source;
        h->format = format;
        h->scene = scene;
        h->requestDepth = requestDepth;
        h->requestWarp = requestWarp;
        std::lock_guard lock(gate);
        if (slot || identity == INTPTR_MAX) return nullptr;
        slot = h.release();
        return reinterpret_cast<void*>(++identity);
    } catch (...) { return nullptr; }
}

HOST_API void* UgevrXr11Create(const wchar_t* path, ID3D11Texture2D* source, DXGI_FORMAT format) noexcept {
    return CreateHost(path, source, format, SceneColor::Exact);
}

HOST_API void* UgevrXr11CreateLinearScene(const wchar_t* path, ID3D11Texture2D* source) noexcept {
    return CreateHost(path, source, DXGI_FORMAT_R8G8B8A8_UNORM, SceneColor::Linear);
}

HOST_API void* UgevrXr11CreateGammaScene(const wchar_t* path, ID3D11Texture2D* source, int depth) noexcept {
    return CreateHost(path, source, DXGI_FORMAT_R8G8B8A8_UNORM, SceneColor::Gamma, depth != 0);
}

HOST_API void* UgevrXr11CreateWithDepth(const wchar_t* path, ID3D11Texture2D* source, int linearScene) noexcept {
    return CreateHost(path, source, DXGI_FORMAT_R8G8B8A8_UNORM, linearScene ? SceneColor::Linear : SceneColor::Exact, true);
}

HOST_API void* UgevrXr11CreateWithSpaceWarp(const wchar_t* path, ID3D11Texture2D* source,
                                           int linear, int gamma, int depth) noexcept {
    return CreateHost(path, source, DXGI_FORMAT_R8G8B8A8_UNORM,
        gamma ? SceneColor::Gamma : linear ? SceneColor::Linear : SceneColor::Exact, depth != 0, true);
}

// Signed prediction tick identifies both the frame and the eye. A delayed
// callback cannot populate a newer frame or a replacement host.
static void __stdcall CaptureMotion(int tick, void* token) noexcept {
    std::lock_guard lock(gate);
    auto h = Find(token);
    if (!tick || tick == INT_MIN || !h || h->busy || h->stopping || !h->warpEnabled ||
        h->status.phase != Phase::Running || h->owner != GetCurrentThreadId()) return;
    h->bridge->CaptureMotion(static_cast<uint64_t>(std::abs(tick)), tick < 0 ? 1 : 0);
}

HOST_API Event UgevrXr11SpaceWarpEvent() noexcept { return CaptureMotion; }

HOST_API int UgevrXr11SpaceWarpState(void* token) noexcept {
    std::lock_guard lock(gate);
    auto h = Find(token);
    if (!h || h->busy || !h->warpEnabled) return 0;
    return h->warpSubmitted ? 2 : 1;
}

HOST_API int UgevrXr11SpaceWarpFrameState(void* token, uint64_t* generation, uint64_t* frameNumber) noexcept {
    std::lock_guard lock(gate);
    auto h = Find(token);
    if (!h || h->busy || !h->warpEnabled) return -1;
    if (generation) *generation = h->lastWarpGeneration;
    if (frameNumber) *frameNumber = h->lastWarpFrame;
    return static_cast<int>(h->lastWarpOutcome);
}

HOST_API int UgevrXr11DepthState(void* token, int* destroyed) noexcept {
    std::lock_guard lock(gate);
    auto h = Find(token);
    if (!h || h->busy || !destroyed || !h->requestDepth) return -1;
    *destroyed = h->destroyDepth;
    return h->depthEnabled ? 1 : 0;
}

// Separate from the fixed Status ABI. An XR error while releasing or ending
// the frame must not hide the earlier local write refusal.
HOST_API const char* UgevrXr11DepthWrite(void* token, int* left, int* right) noexcept {
    std::lock_guard lock(gate);
    auto h = Find(token);
    if (!h || h->busy || !left || !right || !h->requestDepth) return nullptr;
    *left = h->depthFormats[0];
    *right = h->depthFormats[1];
    if (!h->writeRefusal) return "none";
    switch (*h->writeRefusal) {
    case TransferResult::DepthIndex: return "depth-index";
    case TransferResult::DepthLayout: return "depth-layout";
    case TransferResult::DepthFormat: return "depth-format";
    case TransferResult::DepthUnverified: return "SRP color-only or unverified resolved eye depth";
    case TransferResult::DepthConversion: return "depth-conversion";
    case TransferResult::DeviceLost: return "device-lost";
    case TransferResult::WrongDevice: return "color-device";
    case TransferResult::UnsupportedLayout: return "color-layout";
    case TransferResult::UnsupportedSamples: return "color-samples";
    case TransferResult::UnsupportedFormat:
    case TransferResult::FormatMismatch: return "color-format";
    case TransferResult::SizeMismatch: return "color-size";
    case TransferResult::AliasedTexture: return "color-alias";
    case TransferResult::ConversionFailed: return "color-conversion";
    default: return "missing-input";
    }
}

HOST_API int UgevrXr11Tick(void* token) noexcept {
    std::lock_guard lock(gate);
    auto h = Find(token);
    if (!h || h->stopping || h->issued == INT_MAX ||
        (!h->busy && h->status.phase == Phase::Failed)) return 0;
    return -(++h->issued);
}

HOST_API int UgevrXr11Take(void* token, Prediction* output) noexcept {
    std::lock_guard lock(gate);
    auto h = Find(token);
    if (!output) return 0;
    *output = {};
    const bool taken = h && !h->busy && !h->stopping && h->status.phase == Phase::Running && h->bridge->Take(*output);
#ifdef UGEVR_OPENXR_ACTIONS
    if (taken && h->actions.enabled) h->actions.taken = output->frame;
#endif
    return taken;
}

HOST_API int UgevrXr11Queue(void* token, const Frame* id, ID3D11Texture2D* left, ID3D11Texture2D* right) noexcept {
    std::lock_guard lock(gate);
    auto h = Find(token);
    if (!id || !h || h->busy || h->stopping || h->status.phase != Phase::Running) return 0;
    const int ticket = h->bridge->Queue(*id, {left, right});
#ifdef UGEVR_OPENXR_ACTIONS
    if (ticket) h->actions.taken = {};
#endif
    return ticket;
}

HOST_API int UgevrXr11QueueLinearRGBA8(void* token, const Frame* id, ID3D11Texture2D* left,
    ID3D11Texture2D* right) noexcept {
    std::lock_guard lock(gate);
    auto h = Find(token);
    if (!id || !left || !right || !h || h->busy || h->stopping || h->status.phase != Phase::Running ||
        h->format != DXGI_FORMAT_R8G8B8A8_UNORM) return 0;
    const int ticket = h->bridge->Queue(*id, {left, right, EyeEncoding::LinearRGBA8});
#ifdef UGEVR_OPENXR_ACTIONS
    if (ticket) h->actions.taken = {};
#endif
    return ticket;
}

HOST_API int UgevrXr11QueueSubRect(void* token, const Frame* id, ID3D11Texture2D* left,
    ID3D11Texture2D* right, int linearRGBA8, int subWidth, int subHeight) noexcept {
    std::lock_guard lock(gate);
    auto h = Find(token);
    if (!id || !left || !right || !h || h->busy || h->stopping || h->status.phase != Phase::Running ||
        subWidth <= 0 || subHeight <= 0) return 0;
    if (linearRGBA8 && h->format != DXGI_FORMAT_R8G8B8A8_UNORM) return 0;
    const int ticket = h->bridge->Queue(*id, {left, right,
        linearRGBA8 ? EyeEncoding::LinearRGBA8 : EyeEncoding::Typed,
        {}, {}, EyeOrientation::TopDown, {subWidth, subHeight}});
#ifdef UGEVR_OPENXR_ACTIONS
    if (ticket) h->actions.taken = {};
#endif
    return ticket;
}

static int QueueDepth(void* token, const Frame* id, ID3D11Texture2D* left,
    ID3D11Texture2D* right, IUnknown* depthLeft, IUnknown* depthRight,
    float nearMeters, float farMeters, uint32_t reversed, bool verifyResolved, const WarpSample* warp) noexcept {
    std::lock_guard lock(gate);
    auto h = Find(token);
    if (!id || !left || !right || !depthLeft || !depthRight || !h || h->busy || h->stopping ||
        (warp ? !h->warpEnabled : !h->depthEnabled) ||
        h->status.phase != Phase::Running) return 0;
    ComPtr<ID3D11Texture2D> l, r;
    if (FAILED(depthLeft->QueryInterface(IID_PPV_ARGS(&l))) ||
        FAILED(depthRight->QueryInterface(IID_PPV_ARGS(&r)))) return 0;
    const int ticket = h->bridge->Queue(*id, {left, right, EyeEncoding::LinearRGBA8,
        {l.Get(), r.Get(), nearMeters, farMeters, reversed, verifyResolved}, warp ? *warp : WarpSample{}});
    if (ticket) {
#ifdef UGEVR_OPENXR_ACTIONS
        h->actions.taken = {};
#endif
        D3D11_TEXTURE2D_DESC desc{};
        l->GetDesc(&desc);
        h->depthFormats[0] = desc.Format;
        r->GetDesc(&desc);
        h->depthFormats[1] = desc.Format;
    }
    return ticket;
}

HOST_API int UgevrXr11QueueWithDepth(void* token, const Frame* id, ID3D11Texture2D* left,
    ID3D11Texture2D* right, IUnknown* depthLeft, IUnknown* depthRight,
    float nearMeters, float farMeters, uint32_t reversed) noexcept {
    return QueueDepth(token, id, left, right, depthLeft, depthRight, nearMeters, farMeters, reversed, false, nullptr);
}

HOST_API int UgevrXr11QueueWithSrpDepth(void* token, const Frame* id, ID3D11Texture2D* left,
    ID3D11Texture2D* right, IUnknown* depthLeft, IUnknown* depthRight,
    float nearMeters, float farMeters, uint32_t reversed) noexcept {
    return QueueDepth(token, id, left, right, depthLeft, depthRight, nearMeters, farMeters, reversed, true, nullptr);
}

HOST_API int UgevrXr11QueueWithSpaceWarp(void* token, const Frame* id, ID3D11Texture2D* left,
    ID3D11Texture2D* right, IUnknown* depthLeft, IUnknown* depthRight,
    float nearMeters, float farMeters, uint32_t reversed, const WarpSample* warp) noexcept {
    return QueueDepth(token, id, left, right, depthLeft, depthRight, nearMeters, farMeters, reversed, false, warp);
}

HOST_API int UgevrXr11QueueWithSrpSpaceWarp(void* token, const Frame* id, ID3D11Texture2D* left,
    ID3D11Texture2D* right, IUnknown* depthLeft, IUnknown* depthRight,
    float nearMeters, float farMeters, uint32_t reversed, const WarpSample* warp) noexcept {
    if (!warp) return 0;
    return QueueDepth(token, id, left, right, depthLeft, depthRight, nearMeters, farMeters, reversed, true, warp);
}

HOST_API int UgevrXr11Stop(void* token) noexcept {
    std::lock_guard lock(gate);
    auto h = Find(token);
    if (!h) return 0;
    h->stopping = true;
    completed.notify_all();
    return 1;
}

// Wait only for already-issued work. A completion event can wake us before
// the following prediction. Never inspect status while Run owns it.
HOST_API void UgevrXr11WaitTick(void* token, int tick) noexcept {
    std::unique_lock lock(gate);
    completed.wait_for(lock, std::chrono::milliseconds(15), [=] {
        auto h = Find(token);
        return !h || h->stopping || tick > h->issued || h->owner == GetCurrentThreadId() ||
            (!h->busy && (h->status.tick >= tick || h->status.phase == Phase::Failed));
    });
}

HOST_API int UgevrXr11Read(void* token, Snapshot* output) noexcept {
    std::lock_guard lock(gate);
    auto h = Find(token);
    if (!output || !h || h->busy) return 0;
    *output = h->status;
    if (h->stopping && output->phase != Phase::Drained && output->phase != Phase::CleanupFailed)
        output->phase = Phase::Stopping;
    return 1;
}

HOST_API int UgevrXr11Release(void* token) noexcept {
    std::lock_guard lock(gate);
    auto h = Find(token);
    if (!h || h->busy || h->status.phase != Phase::Drained) return 0;
    slot = nullptr;
    delete h;
    return 1;
}
}
