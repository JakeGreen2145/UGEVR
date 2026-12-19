#include "OpenXRD3D11Handoff.h"
#include <memory>
#include <string>
#ifdef UGEVR_OPENXR_ACTIONS
#include "OpenXRActionMailbox.h"
#endif

namespace ugevr::openxr {
namespace {
using Microsoft::WRL::ComPtr;
using Event = void (__stdcall *)(int, void*);
enum class Phase { Created, Waiting, Running, Failed, Stopping, Drained };
constexpr int absent = INT_MIN;

struct Snapshot {
    uint64_t generation = 0, finished = 0, abandoned = 0;
    Phase phase = Phase::Created;
    int tick = 0;
    XrSessionState state{};
    Restart restart{};
    Stage reason{};
    Outcome outcome{};
    DWORD loaderError = 0;
    int failure = absent, color = absent, space = absent, session = absent, instance = absent;
    const char* failedCall = nullptr;
};
static_assert(sizeof(Snapshot) == 80 && sizeof(void*) == 8);

struct Host {
    std::wstring path;
    ComPtr<ID3D11Texture2D> source;
    DXGI_FORMAT format{};
    bool linearScene = false;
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
            status.phase = Phase::Drained;
            return;
        }
        if (event > 0) {
            if (bridge && bridge->Complete(event)) Observe();
            return;
        }

        status.tick = -event;
        if (!bridge) {
            bridge.emplace(counter);
            ComPtr<ID3D11Device> device;
            source->GetDevice(&device);
            source.Reset();
#ifdef UGEVR_OPENXR_ACTIONS
            PFN_xrGetInstanceProcAddr resolve{};
            if (actions.enabled) {
                // This controlled recipient requires the already-bound private
                // probe. Reject other loaders before any instance or session call.
                auto module = GetModuleHandleW(path.c_str());
                if (module && GetProcAddress(module, "ProbeReadActions"))
                    resolve = detail::Function<PFN_xrGetInstanceProcAddr>(GetProcAddress(module, "xrGetInstanceProcAddr"));
                if (!resolve) {
                    status.phase = Phase::Failed;
                    status.failedCall = "scripted action loader";
                    status.failure = XR_ERROR_FUNCTION_UNSUPPORTED;
                    return;
                }
            }
#endif
            bool opened = bridge->Load(path.c_str());
            if (!opened || !bridge->CreateSession(device.Get(), format, linearScene)) {
                status.phase = Phase::Failed;
                Observe();
                return;
            }
#ifdef UGEVR_OPENXR_ACTIONS
            if (actions.enabled && !bridge->AttachInput(std::make_unique<Actions>(
                    resolve, ActionMailbox::Receive, &actions))) {
                status.phase = Phase::Failed;
                Observe();
                return;
            }
#endif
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
Host* slot = nullptr;
uintptr_t identity = 0;
uint64_t generationCounter = 0;

Host* Find(void* token) noexcept {
    return reinterpret_cast<uintptr_t>(token) == identity ? slot : nullptr;
}

void __stdcall Render(int event, void* token) noexcept {
    std::unique_lock lock(gate);
    auto h = Find(token);
    if (!h || h->busy || h->status.phase == Phase::Drained ||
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
    lock.lock();
    h->busy = false;
}
}

#define HOST_API extern "C" __declspec(dllexport)
#ifdef UGEVR_OPENXR_ACTIONS
#include "OpenXRActionExports.h"
#endif
HOST_API Event UgevrXr11Event() noexcept { return Render; }

static void* CreateHost(const wchar_t* path, ID3D11Texture2D* source, DXGI_FORMAT format, bool linearScene) noexcept {
    if (!path || !*path || !source) return nullptr;
    try {
        auto h = std::make_unique<Host>();
        h->path = path;
        h->source = source;
        h->format = format;
        h->linearScene = linearScene;
        std::lock_guard lock(gate);
        if (slot || identity == INTPTR_MAX) return nullptr;
        slot = h.release();
        return reinterpret_cast<void*>(++identity);
    } catch (...) { return nullptr; }
}

HOST_API void* UgevrXr11Create(const wchar_t* path, ID3D11Texture2D* source, DXGI_FORMAT format) noexcept {
    return CreateHost(path, source, format, false);
}

HOST_API void* UgevrXr11CreateLinearScene(const wchar_t* path, ID3D11Texture2D* source) noexcept {
    return CreateHost(path, source, DXGI_FORMAT_R8G8B8A8_UNORM, true);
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

HOST_API int UgevrXr11Stop(void* token) noexcept {
    std::lock_guard lock(gate);
    auto h = Find(token);
    if (!h) return 0;
    h->stopping = true;
    return 1;
}

HOST_API int UgevrXr11Read(void* token, Snapshot* output) noexcept {
    std::lock_guard lock(gate);
    auto h = Find(token);
    if (!output || !h || h->busy) return 0;
    *output = h->status;
    if (h->stopping && output->phase != Phase::Drained) output->phase = Phase::Stopping;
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
