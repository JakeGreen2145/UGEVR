#define UGEVR_BUILD_UNITY_PLUGIN
#include "UnityD3D12Plugin.h"
#include "UnityD3D12Adapter.h"
#include <mutex>
#include <wrl/client.h>

using namespace ugevr::d3d12;

namespace {
std::mutex mutex;
IUnityInterfaces* registry;
IUnityGraphics* graphics;
HMODULE module;
bool stopped = true;
std::optional<UnityAdapter> adapter;
PluginStatus status{0, -1, Result::InvalidBinding};
uint64_t lastGeneration;
uintptr_t lastToken;

struct Ticket {
    uint64_t generation;
    Stereo pair;
    Microsoft::WRL::ComPtr<ID3D12Resource> resources[4];
};
std::optional<Ticket> ticket;

void Invalidate(Result reason) {
    ticket.reset();
    // A cancelled callback can still be in Unity's command stream.
    status.retirementRequired |= status.inFlight;
    status.inFlight = false;
    status.generation = 0;
    status.result = reason;
    adapter.reset();
}

void UNITY_INTERFACE_API DeviceEvent(UnityGfxDeviceEventType event) {
    std::lock_guard lock(mutex);
    if (stopped) return;
    Invalidate(Result::InvalidBinding);
    if (event != kUnityGfxDeviceEventInitialize && event != kUnityGfxDeviceEventAfterReset) return;
    if (lastGeneration == UINT64_MAX) return;
    adapter.emplace(status.eventId);
    status.result = adapter->DeviceEvent(event, registry, ++lastGeneration);
    if (status.result == Result::Ready) status.generation = lastGeneration;
}

void UNITY_INTERFACE_API Render(int id, void* data) {
    std::lock_guard lock(mutex);
    if (id != status.eventId || !status.callbackOutstanding ||
        reinterpret_cast<uintptr_t>(data) != lastToken) return;
    status.callbackOutstanding = false;
    if (stopped || !ticket || ticket->generation != status.generation) return;

    const auto result = status.inFlight ? adapter->Poll(id, status.generation)
                                        : adapter->Copy(id, status.generation, ticket->pair);
    ticket.reset();
    status.result = result;
    switch (result) {
    case Result::Queued:
    case Result::Pending:
        status.inFlight = true;
        break;
    case Result::Complete:
        status.inFlight = false;
        break;
    case Result::SignalFailed:
        status.retirementRequired = true; // Execute may have succeeded.
        Invalidate(result);
        break;
    case Result::InvalidTexture:
    case Result::InvalidState:
    case Result::RecordingFailed:
        break;
    default:
        Invalidate(result);
    }
}

RenderRequest Request(uint64_t generation, const Stereo* pair) {
    std::lock_guard lock(mutex);
    if (stopped || !generation || generation != status.generation || status.callbackOutstanding ||
        status.retirementRequired || status.inFlight != (pair == nullptr) || lastToken == UINTPTR_MAX)
        return {};
    auto& next = ticket.emplace();
    next.generation = generation;
    if (pair) {
        next.pair = *pair;
        next.resources[0] = pair->left.resource;
        next.resources[1] = pair->right.resource;
        next.resources[2] = pair->target.resource;
        next.resources[3] = pair->secondTarget.resource;
    }
    status.callbackOutstanding = true;
    return {Render, status.eventId, reinterpret_cast<void*>(++lastToken)};
}
}

PluginStatus UNITY_INTERFACE_API UgevrD3D12Status() {
    std::lock_guard lock(mutex);
    return status;
}

RenderRequest UNITY_INTERFACE_API UgevrD3D12Copy(uint64_t generation, const Stereo* pair) {
    return pair ? Request(generation, pair) : RenderRequest{};
}

RenderRequest UNITY_INTERFACE_API UgevrD3D12Poll(uint64_t generation) {
    return Request(generation, nullptr);
}

bool UNITY_INTERFACE_API UgevrD3D12Cancel(void* token) {
    std::lock_guard lock(mutex);
    if (!status.callbackOutstanding || reinterpret_cast<uintptr_t>(token) != lastToken) return false;
    ticket.reset();
    status.callbackOutstanding = false;
    return true;
}

bool UNITY_INTERFACE_API UgevrD3D12Drain(bool stop) {
    std::lock_guard lock(mutex);
    if (stop) {
        stopped = true;
        Invalidate(Result::InvalidBinding);
    }
    status.retirementRequired = Transfer::Collect() != 0;
    return !status.callbackOutstanding && !status.inFlight && !status.retirementRequired;
}

// Unity serializes load/unload. Do not hold the state lock across registration.
void UNITY_INTERFACE_API UnityPluginLoad(IUnityInterfaces* unity) {
    if (module || !unity || !unity->GetInterface) return;
    auto* gfx = unity->Get<IUnityGraphics>();
    if (!gfx || !gfx->ReserveEventIDRange || !gfx->RegisterDeviceEventCallback ||
        !gfx->UnregisterDeviceEventCallback) return;
    const int id = gfx->ReserveEventIDRange(1);
    if (id < 0) return;
    // Hold a loader reference before publishing any function pointer.
    if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS,
                           reinterpret_cast<LPCWSTR>(&module), &module)) return;
    {
        std::lock_guard lock(mutex);
        registry = unity;
        graphics = gfx;
        status.eventId = id;
        stopped = false;
    }
    gfx->RegisterDeviceEventCallback(DeviceEvent);
    DeviceEvent(kUnityGfxDeviceEventInitialize); // Late load.
}

void UNITY_INTERFACE_API UnityPluginUnload() {
    if (!graphics) return;
    bool safe;
    {
        std::lock_guard lock(mutex);
        stopped = true;
        Invalidate(Result::InvalidBinding);
        safe = !status.callbackOutstanding && !status.retirementRequired;
        status.eventId = -1;
        registry = nullptr;
    }
    graphics->UnregisterDeviceEventCallback(DeviceEvent);
    graphics = nullptr;
    // Unity's void hook cannot veto FreeLibrary. On contract violation quarantine
    // this instance for process lifetime, keeping stale code pointers mapped.
    if (safe) {
        FreeLibrary(module); // Unity still owns its reference throughout this hook.
        module = nullptr;
    }
}
