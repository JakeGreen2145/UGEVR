#include "Flight.h"
#include <dxgi.h>
#include <IUnityInterface.h>
#include <IUnityGraphics.h>
#include <IUnityGraphicsD3D12.h>
#include <atomic>
#include <mutex>
#include <new>

namespace probe {
struct Receipt {
    UINT issuer, boot, bind, submit, marker, events, matches[2];
    int first;
    UINT resets;
    UINT64 luid, device, queue;
};
static_assert(sizeof(Receipt) == 64);
std::mutex guard;
IUnityInterfaces* registry;
IUnityGraphics* graphics;
IUnityGraphicsD3D12v7* api;
Flight* flight; // Process lifetime on uncertain retirement. No DLL destructor.
Receipt report{};
enum Step { Boot, Bind, Submit, Marker, Closed };
Step step = Boot;
bool armed, failed, registered, unloaded, verified;
static_assert(std::atomic<UINT>::is_always_lock_free);
std::atomic<UINT> notifications{};

void UNITY_INTERFACE_API Changed(UnityGfxDeviceEventType) {
    // Unity may deliver inline or join a notifier while holding our caller.
    // No lock, queue access or release here. Saturate at two (two or more).
    UINT count = notifications.load();
    while (count < 2 && !notifications.compare_exchange_strong(count, count + 1)) {}
}

bool Initialize() {
    graphics = registry->Get<IUnityGraphics>();
    api = registry->Get<IUnityGraphicsD3D12v7>();
    if (!graphics || !graphics->GetRenderer || graphics->GetRenderer() != kUnityGfxRendererD3D12 ||
        !graphics->ReserveEventIDRange || !graphics->RegisterDeviceEventCallback ||
        !graphics->UnregisterDeviceEventCallback || !api || !api->ConfigureEvent ||
        !api->GetDevice || !api->GetCommandQueue) return false;
    report.first = graphics->ReserveEventIDRange(2);
    if (report.first <= 0 || report.first == INT_MAX) return false; // zero is the unconfigured GL event
    const UnityD3D12PluginEventConfig config{
        kUnityD3D12GraphicsQueueAccess_Allow,
        kUnityD3D12EventConfigFlag_FlushCommandBuffers | kUnityD3D12EventConfigFlag_SyncWorkerThreads,
        false};
    graphics->RegisterDeviceEventCallback(Changed);
    registered = true;
    if (notifications.load()) return false;
    api->ConfigureEvent(report.first, &config);
    if (notifications.load()) return false;
    api->ConfigureEvent(report.first + 1, &config);
    return !notifications.load();
}

bool Direct(Step action) {
    if (registry->Get<IUnityGraphics>() != graphics || graphics->GetRenderer() != kUnityGfxRendererD3D12 ||
        registry->Get<IUnityGraphicsD3D12v7>() != api || notifications.load() ||
        !api->GetDevice || !api->GetCommandQueue) return false;
    auto* d = api->GetDevice();
    if (!d || notifications.load()) return false;
    auto* q = api->GetCommandQueue();
    ComPtr<ID3D12Device> owner;
    if (!q || notifications.load() || FAILED(d->GetDeviceRemovedReason()) || d->GetNodeCount() != 1 ||
        q->GetDesc().Type != D3D12_COMMAND_LIST_TYPE_DIRECT ||
        FAILED(q->GetDevice(IID_PPV_ARGS(&owner))) || owner.Get() != d) return false;
    const auto id = d->GetAdapterLuid();
    const UINT64 luid = (UINT64(UINT(id.HighPart)) << 32) | id.LowPart;
    if (!luid || notifications.load()) return false;
    if (action == Bind) {
        report.luid = luid;
        report.device = reinterpret_cast<UINT64>(d);
        report.queue = reinterpret_cast<UINT64>(q);
        flight = new (std::nothrow) Flight;
        return flight && flight->Prepare(d, q);
    }
    return flight && d == flight->device.Get() && q == flight->queue.Get() &&
           report.luid == luid && report.submit == report.bind && !notifications.load() && flight->Submit();
}

int Event(Step action) {
    return action == Bind ? report.first : action == Submit ? report.first + 1 : 0;
}

template<Step action>
void UNITY_INTERFACE_API Deliver(int id) {
    std::lock_guard lock(guard);
    if (unloaded || !armed || step != action || id != Event(action)) {
        failed = true;
        return;
    }
    armed = false;
    const DWORD tid = GetCurrentThreadId();
    if (tid == report.issuer || notifications.load()) failed = true;
    if constexpr (action == Marker) {
        if (tid != report.boot || tid == report.issuer || (flight && !flight->Retired())) {
            failed = true;
            return;
        }
        if (registered) graphics->UnregisterDeviceEventCallback(Changed);
        if (notifications.load()) failed = true;
        registered = false;
        delete flight;
        flight = nullptr;
        report.marker = tid;
        step = Closed;
        return;
    }
    if constexpr (action == Boot) report.boot = tid;
    if constexpr (action == Bind) report.bind = tid;
    if constexpr (action == Submit) report.submit = tid;
    if (!failed && !(action == Boot ? Initialize() : Direct(action))) failed = true;
    if (notifications.load()) failed = true;
    ++report.events;
    step = failed || action == Submit ? Marker : action == Boot ? Bind : Submit;
}
}

using namespace probe;
void UNITY_INTERFACE_API UnityPluginLoad(IUnityInterfaces* unity) {
    std::lock_guard lock(guard);
    HMODULE pin{};
    if (!registry && !unloaded && unity && unity->GetInterface &&
        GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN,
                           reinterpret_cast<LPCWSTR>(&registry), &pin)) registry = unity;
}

void UNITY_INTERFACE_API UnityPluginUnload() {
    std::lock_guard lock(guard);
    unloaded = failed = true; // No render-thread calls and no resource destruction.
}

#define EXPORT extern "C" UNITY_INTERFACE_EXPORT
// -2 unresolved, -1 clean refusal, 0 waiting, 1 issue callback, 2 verified.
EXPORT int V7Next(UnityRenderingEvent* callback, int* id, Receipt* receipt) {
    std::lock_guard lock(guard);
    if (!callback || !id || !receipt || unloaded) return -2;
    if (!report.issuer) report.issuer = GetCurrentThreadId();
    if (report.issuer != GetCurrentThreadId()) return -2;
    report.resets = notifications.load();
    if (report.resets) failed = true;
    *receipt = report;
    *callback = nullptr;
    *id = 0;
    if (!registry) return -1;
    if (armed) return 0;
    if (step == Closed) return verified && !failed ? 2 : -1;
    if (failed && step != Boot) step = Marker;
    if (step == Marker && flight) {
        if (!flight->Retired()) return 0;
        if (!failed && !verified) {
            verified = flight->Verify(report.matches);
            if (!verified) failed = true;
        }
    }
    const UnityRenderingEvent handlers[]{Deliver<Boot>, Deliver<Bind>, Deliver<Submit>, Deliver<Marker>};
    *id = Event(step);
    *callback = handlers[step];
    armed = true;
    return 1;
}
