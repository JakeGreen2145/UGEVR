#include "V5RenderTransport.h"
#include "V5Hooks.h"
#include <atomic>
#include <new>
#ifdef UGEVR_V5_MONO
#include "OpenXRD3D12Instance.h"
#include "OpenXRActionMailbox.h"
#endif

namespace {
using namespace ugevr::v5;
using namespace ugevr::openxr;
using Microsoft::WRL::ComPtr;
using Transfer = ugevr::d3d12::Result;

std::atomic<IUnityInterfaces*> registry{};
std::atomic<DWORD> issuer{}, renderer{}, marker{};
std::atomic<bool> unloaded{}, stopping{}, markerArmed{}, drained{};
std::atomic<int> armed{};
#ifdef UGEVR_V5_MONO
std::atomic<UINT64> renderEpoch{};
std::atomic<int> handoff{};
UINT64 requestedEpoch;
#endif
v5copy::Ticket ticket{};
enum class State { Empty, Idle, Predicted, Scheduled, Submitted, Recovering, Exiting, Failed };
State state{};
bool busy, markerIssued, canceledBoot;
int serial;
UINT64 counter, sequence, epoch;
Identity current{};
UINT width, height;
ComPtr<ID3D12Resource> left, right;
// Never invoke borrowed callbacks from DLL teardown.
v5xr::StagedD3D12OpenXR* route;

struct Call {
    bool entered = GetCurrentThreadId() == issuer && !busy && !unloaded;
    Call() { if (entered) busy = true; }
    ~Call() { if (entered) busy = false; }
};
bool Valid() { return !stopping && !unloaded && epoch && epoch == V5Generation(); }
int Fail() { state = State::Failed; return -1; }
bool Same(const Identity* id) {
    return id && id->epoch == epoch && id->revision == current.revision &&
        id->frame.generation == current.frame.generation && id->frame.number == current.frame.number &&
        id->frame.displayTime == current.frame.displayTime;
}

// Never discard the route while either the producer ticket or the private
// transfer can still reference its resources. A reset does not signal a fence.
int DrainRoute() {
    if (!route) return 1;
    if (!route->Stop()) return 0;
    const auto& status = route->Status();
    if ((state == State::Recovering && status.restart != Restart::Device && !status.CleanForReplacement()) ||
        status.destroySession.value_or(XR_SUCCESS) != XR_SUCCESS ||
        status.destroyInput.value_or(XR_SUCCESS) != XR_SUCCESS ||
        status.destroyColor.value_or(XR_SUCCESS) != XR_SUCCESS ||
        status.destroySpace.value_or(XR_SUCCESS) != XR_SUCCESS) return -1;
    delete route;
    route = nullptr;
    return 1;
}

void UNITY_INTERFACE_API Boot(int) {
    auto* interfaces = registry.exchange(nullptr);
    if (!interfaces || !issuer || unloaded) return;
    if (GetCurrentThreadId() != issuer) probe::Initialize(interfaces);
#ifdef UGEVR_V5_MONO
    renderEpoch = V5Generation();
#endif
    renderer = GetCurrentThreadId();
}

#ifdef UGEVR_V5_MONO
// Like Boot, only a fresh issuer-posted GL event establishes render ownership.
// No device notification or fence observation implies a GL thread identity.
void UNITY_INTERFACE_API ConfirmRenderer(int id) {
    if (id <= 0 || !handoff.compare_exchange_strong(id, -1)) return;
    if (unloaded || GetCurrentThreadId() == issuer || requestedEpoch != V5Generation()) {
        handoff = -2;
        return;
    }
    renderer = GetCurrentThreadId();
    renderEpoch = requestedEpoch;
    handoff = 0;
}

// Close has no serial output and may run before a reset was serviced.
// This distinct event can be requested only once, after full retirement.
bool closingHandoff;
void UNITY_INTERFACE_API ConfirmClose(int) {
    if (stopping && handoff == INT_MAX) ConfirmRenderer(INT_MAX);
}
#endif

void UNITY_INTERFACE_API Copy(int id) {
    // GL supplies only an int. Claim the unique envelope before reading
    // the ticket. The producer still receives its own reserved ID and token.
    if (id <= 0 || !armed.compare_exchange_strong(id, 0)) return;
    const auto captured = ticket;
    captured.callback(captured.eventId, captured.token);
}

void UNITY_INTERFACE_API Marker(int) {
    if (unloaded || GetCurrentThreadId() != renderer || !markerArmed.exchange(false)) return;
    drained = probe::Shutdown();
    marker = GetCurrentThreadId();
}
#ifdef UGEVR_V5_FIXTURE
std::atomic<UINT64> before{}, submittedValue{}, observed{};
std::atomic<unsigned> callbacks{};
std::atomic<DWORD> renderThread{};
#endif
}

bool probe::Delivered() {
#ifdef UGEVR_V5_FIXTURE
    ++callbacks;
    renderThread = GetCurrentThreadId();
#endif
    return !unloaded && !stopping && GetCurrentThreadId() == renderer;
}
void probe::Submitted(UINT64 prior, UINT64 value) {
#ifdef UGEVR_V5_FIXTURE
    before = prior;
    submittedValue = value;
#else
    (void)prior;
    (void)value;
#endif
}
void probe::Observed(UINT64 value) {
#ifdef UGEVR_V5_FIXTURE
    observed = value;
#else
    (void)value;
#endif
}

void UNITY_INTERFACE_API UnityPluginLoad(IUnityInterfaces* unity) {
    HMODULE pin{};
    if (!issuer && !unloaded && GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS |
        GET_MODULE_HANDLE_EX_FLAG_PIN, reinterpret_cast<LPCWSTR>(&registry), &pin)) registry = unity;
}
void UNITY_INTERFACE_API UnityPluginUnload() {
    unloaded = true;
    registry = nullptr;
}

UnityRenderingEvent V5Boot() {
    DWORD initial = 0;
    if (!registry.load() || !issuer.compare_exchange_strong(initial, GetCurrentThreadId())) return nullptr;
    return Boot;
}

int V5Initialized() {
    Call call;
    if (!call.entered || stopping || state == State::Failed) return -1;
    if (!renderer) return 0;
#ifdef UGEVR_V5_MONO
    // A reset between Boot and this issuer check must not adopt an
    // unconfirmed generation. Startup fails closed and Close rechecks it.
    if (!epoch) epoch = renderEpoch.load();
#else
    if (!epoch) epoch = V5Generation();
#endif
    return Valid() ? 1 : Fail();
}

#ifdef UGEVR_V5_MONO
#include "V5MonoHost.inl"
#endif

int V5Bind(XrInstance instance, XrSystemId system, const D3D12SessionDispatch* dispatch,
           ID3D12Resource* a, ID3D12Resource* b, UINT64 revision, DXGI_FORMAT format) {
    Call call;
    if (!call.entered || state != State::Empty || !Valid() || !dispatch || !a || !b || a == b ||
        !instance || !system || !revision) return 0;
    auto stage = V5Stage;
#ifdef UGEVR_V5_MONO
    if (dispatch != &runtime.api || instance != runtime.instance || system != runtime.system ||
        !AcceptsMono(a, b, format)) return 0;
    if (resolve4x) stage = v5copy::StageUnity4x;
#else
    if (!probe::Accepts(epoch, {a, b}, format)) return 0;
#endif
    const auto desc = a->GetDesc();
    ComPtr<ID3D12Device> device;
    if (desc.Width > UINT_MAX || FAILED(a->GetDevice(IID_PPV_ARGS(&device)))) return 0;
    width = static_cast<UINT>(desc.Width);
    height = desc.Height;
    left = a;
    right = b;
    // A replacement session has a fresh generation, but uses the same
    // instance clock. Never accept a prediction older than the canceled one.
    current = {{0, 0, current.frame.displayTime}, revision, epoch};
    route = new (std::nothrow) v5xr::StagedD3D12OpenXR({V5Generation, stage, V5Take, V5Cancel}, *dispatch, counter);
    if (!route || !route->Create(instance, system, device.Get(), width, height, format) || !Valid()) {
        state = State::Failed;
        return 0;
    }
#ifdef UGEVR_V5_MONO
    if (actions.enabled && !route->AttachInput(std::unique_ptr<SessionInput>(
            new (std::nothrow) Actions(runtime.resolve, ActionMailbox::Receive, &actions)))) {
        state = State::Failed;
        return 0;
    }
#endif
    state = State::Idle;
    return 1;
}

// The Mono issuer observes Pending and runs V5Refresh before its next
// prediction or retirement poll. Never count a lost frame as submitted.
static int SessionFailure() {
#ifdef UGEVR_V5_MONO
    static bool replaced = false;
    if (!replaced && Valid() && route && route->Status().SessionLost()) {
        replaced = true;
        retiring = State::Idle; // Poll/Predict/Finish already retired the frame.
        state = State::Recovering;
        return 0;
    }
#endif
    return Fail();
}

int V5Predict(ID3D12Resource* a, ID3D12Resource* b, UINT64 revision, Identity* id, Prediction* out) {
    Call call;
    if (!call.entered || !id || !out || state != State::Idle) return -1;
    if (!Valid() || left.Get() != a || right.Get() != b || revision != current.revision ||
        serial == INT_MAX || sequence == UINT64_MAX) return Fail();
    // READY or visibility may precede an already-effective space change or
    // loss. Only an empty queue permits prediction. Yield after a full batch.
    const auto& status = route->Status();
    constexpr unsigned eventBudget = 16;
    for (unsigned count = 1; ; ++count) {
        const bool consumed = route->Poll();
        if (status.stopped || status.draining || !Valid()) return SessionFailure();
        if (!consumed) break;
        if (count == eventBudget) return 0;
    }
    if (!status.generation) return 0;
    std::array<XrView, 2> views{};
    const auto report = route->Predict(status.generation, ++sequence, revision, views);
    if (report.teardownRequired || !Valid()) return SessionFailure();
    if (report.outcome == Outcome::Skipped || report.outcome == Outcome::ViewsUnavailable) return 0;
    if (report.outcome != Outcome::Predicted || report.frame.displayTime <= current.frame.displayTime ||
        (current.frame.generation && current.frame.generation != report.frame.generation)) return Fail();
    current.frame = report.frame;
    *id = current;
    *out = {current.frame, width, height, {}};
    for (int i = 0; i < 2; ++i) out->eyes[i] = {views[i].pose, views[i].fov};
    state = State::Predicted;
    return 1;
}

UnityRenderingEvent V5Schedule(ID3D12Resource* a, ID3D12Resource* b, const Identity* id, int* eventId) {
    Call call;
    if (!call.entered || !eventId || state != State::Predicted || !Same(id) ||
        !Valid() || left.Get() != a || right.Get() != b) return nullptr;
    ticket = route->Stage(current.frame, current.revision, {a, b});
    if (!ticket.token || !ticket.callback) { state = State::Failed; return nullptr; }
    state = State::Scheduled;
    *eventId = ++serial;
    armed = serial;
    return Copy;
}

int V5Retired(const Identity* id) {
    Call call;
    if (!call.entered || !Same(id) || (state != State::Scheduled && state != State::Submitted)) return -1;
    if (!Valid()) return Fail();
    if (state == State::Scheduled) {
        auto progress = route->Finish(current.revision);
        if (!progress.finished) return 0;
        const auto& report = *progress.finished;
        if (report.protocol.teardownRequired && progress.producer == v5copy::Result::Ready)
            return SessionFailure();
        Identity actual{report.protocol.frame, current.revision, epoch};
        if (!Same(&actual) || progress.producer != v5copy::Result::Ready ||
            report.protocol.outcome != Outcome::Submitted || report.transfer != Transfer::Queued ||
            report.protocol.teardownRequired || !Valid()) return Fail();
        state = State::Submitted;
    }
    const auto result = route->Fence();
    if (result == Transfer::Pending) return 0;
    if (result != Transfer::Complete || !Valid()) return Fail();
    state = State::Idle;
    return 1;
}

int V5Close(UnityRenderingEvent* event) {
    Call call;
    if (!call.entered || !event) return -1;
    *event = nullptr;
    stopping = true;
    // Cancel before any marker may unregister or collect the captured job.
    // Even canceled tickets need delivery, then their original completion.
    if (route) {
        const int result = DrainRoute();
        if (result != 1) return result;
        state = State::Failed;
    }
    if (!markerIssued) {
        if (canceledBoot || registry.exchange(nullptr)) { canceledBoot = true; return 1; } // boot never claimed
        if (!renderer) return 0;
#ifdef UGEVR_V5_MONO
        const int pending = handoff.load();
        if (pending == -2) return -1;
        if (pending) return 0;
        const auto generation = V5Generation();
        if (generation && generation != renderEpoch) {
            if (closingHandoff) return -1;
            closingHandoff = true;
            requestedEpoch = generation;
            handoff = INT_MAX;
            *event = ConfirmClose;
            return 0;
        }
#endif
        markerIssued = markerArmed = true;
        *event = Marker;
        return 0;
    }
    if (!marker) return 0;
    if (!drained || unloaded) return -1;
#ifdef UGEVR_V5_MONO
    runtime.Stop();
    if (runtime.status.destroyInstance.value_or(XR_SUCCESS) != XR_SUCCESS) return -1;
#endif
    left.Reset();
    right.Reset();
    return 1;
}

#ifdef UGEVR_V5_FIXTURE
#include "V5Fixture.h"
Snapshot Inspect() {
    return {current, issuer.load(), renderer.load(), renderThread.load(), marker.load(),
        callbacks.load(), before.load(), submittedValue.load(), observed.load(), state == State::Idle,
        drained && !route && !left && !right};
}
#endif
