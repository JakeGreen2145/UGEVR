#include "UnityD3D12Adapter.h"
#include <dxgi.h>
#include <IUnityGraphicsD3D12.h>
#include <wrl/client.h>

namespace ugevr::d3d12 {

static UnityCommands Lookup(IUnityInterfaces* unity) noexcept {
    if (!unity || !unity->GetInterface) return {};
    auto* graphics = unity->Get<IUnityGraphics>();
    if (!graphics || !graphics->GetRenderer || graphics->GetRenderer() != kUnityGfxRendererD3D12)
        return {};
    const auto shared = [](auto* api) {
        return UnityCommands{api, nullptr, api->GetDevice, api->GetCommandQueue,
            api->GetFrameFence, api->GetNextFrameFenceValue, api->ExecuteCommandList};
    };
    if (auto* api = unity->Get<IUnityGraphicsD3D12v7>()) {
        auto result = shared(api);
        result.v7 = api;
        result.ConfigureEvent = api->ConfigureEvent;
        return result.ConfigureEvent ? result : UnityCommands{};
    }
    if (auto* api = unity->Get<IUnityGraphicsD3D12v6>()) {
        auto result = shared(api);
        result.ConfigureEvent = api->ConfigureEvent;
        return result.ConfigureEvent ? result : UnityCommands{};
    }
    if (auto* api = unity->Get<IUnityGraphicsD3D12v5>()) return shared(api);
    return {};
}

bool UnityRecording::Configure(IUnityInterfaces* unity, int eventId) noexcept {
    *this = {};
    if (!unity || !unity->GetInterface || eventId < 0) return false;
    auto* graphics = unity->Get<IUnityGraphics>();
    if (!graphics || !graphics->GetRenderer || graphics->GetRenderer() != kUnityGfxRendererD3D12)
        return false;
    const auto configure = [&](auto* api) {
        if (!api || !api->ConfigureEvent || !api->CommandRecordingState || !api->GetDevice ||
            !api->GetFrameFence || !api->GetNextFrameFenceValue) return false;
        auto* current = api->GetDevice();
        auto* completion = api->GetFrameFence();
        Microsoft::WRL::ComPtr<ID3D12Device> owner;
        if (!current || !completion || FAILED(current->GetDeviceRemovedReason()) ||
            FAILED(completion->GetDevice(IID_PPV_ARGS(&owner))) || owner.Get() != current ||
            completion->GetCompletedValue() == UINT64_MAX) return false;
        const UnityD3D12PluginEventConfig config{
            kUnityD3D12GraphicsQueueAccess_DontCare, kUnityD3D12EventConfigFlag_ModifiesCommandBuffersState, false
        };
        api->ConfigureEvent(eventId, &config);
        registry = unity;
        device = current;
        fence = completion;
        return true;
    };
    v7 = unity->Get<IUnityGraphicsD3D12v7>();
    if (v7) return configure(v7);
    v6 = unity->Get<IUnityGraphicsD3D12v6>();
    return configure(v6);
}

bool UnityRecording::Current(Microsoft::WRL::ComPtr<ID3D12GraphicsCommandList5>& list,
                             uint64_t& next) const noexcept {
    list.Reset();
    next = 0;
    if (!registry || FAILED(device->GetDeviceRemovedReason())) return false;
    auto* graphics = registry->Get<IUnityGraphics>();
    if (!graphics || !graphics->GetRenderer || graphics->GetRenderer() != kUnityGfxRendererD3D12)
        return false;
    const auto current = [&](auto* api, auto* expected) {
        if (!api || api != expected || !api->GetDevice || api->GetDevice() != device.Get() ||
            !api->CommandRecordingState) return false;
        UnityGraphicsD3D12RecordingState state{};
        Microsoft::WRL::ComPtr<ID3D12Device> owner;
        if (!api->CommandRecordingState(&state) || !state.commandList ||
            state.commandList->GetType() != D3D12_COMMAND_LIST_TYPE_DIRECT ||
            FAILED(state.commandList->GetDevice(IID_PPV_ARGS(&owner))) || owner.Get() != device.Get() ||
            FAILED(state.commandList->QueryInterface(IID_PPV_ARGS(&list)))) return false;
        // Even if the fence changes, the current list is usable for restoration.
        if (api->GetFrameFence && api->GetFrameFence() == fence.Get() && api->GetNextFrameFenceValue)
            next = api->GetNextFrameFenceValue();
        return true;
    };
    return v7 ? current(registry->Get<IUnityGraphicsD3D12v7>(), v7)
              : current(registry->Get<IUnityGraphicsD3D12v6>(), v6);
}

Result UnityAdapter::Invalidate(Result reason) noexcept {
    transfer.reset(); // Transfer retires unfinished work without waiting.
    registry = nullptr;
    commands = {};
    device = nullptr;
    queue = nullptr;
    return reason;
}

Result UnityAdapter::DeviceEvent(UnityGfxDeviceEventType event, IUnityInterfaces* unity,
                                 uint64_t generation) noexcept {
    Invalidate(Result::InvalidBinding);
    if (event != kUnityGfxDeviceEventInitialize && event != kUnityGfxDeviceEventAfterReset)
        return Result::InvalidBinding;
    if (generation <= lastGeneration) return Result::StaleGeneration;
    lastGeneration = generation;
    const auto api = Lookup(unity);
    if (!api.GetDevice || !api.GetCommandQueue || eventId < 0) return Result::InvalidBinding;
    auto* current = api.GetDevice();
    if (!current || FAILED(current->GetDeviceRemovedReason())) return Result::DeviceLost;
    auto* direct = api.GetCommandQueue();
    if (!direct || direct->GetDesc().Type != D3D12_COMMAND_LIST_TYPE_DIRECT)
        return Result::WrongQueue;
    Microsoft::WRL::ComPtr<ID3D12Device> owner;
    if (FAILED(direct->GetDevice(IID_PPV_ARGS(&owner))) || owner.Get() != current)
        return Result::WrongDevice;

    transfer.emplace(current, direct, generation);
    const auto status = transfer->Poll();
    if (status != Result::Ready) return Invalidate(status);
    const UnityD3D12PluginEventConfig config{
        kUnityD3D12GraphicsQueueAccess_Allow,
        kUnityD3D12EventConfigFlag_FlushCommandBuffers | kUnityD3D12EventConfigFlag_SyncWorkerThreads,
        false
    };
    if (api.ConfigureEvent) api.ConfigureEvent(eventId, &config);
    registry = unity;
    commands = api;
    device = current;
    queue = direct;
    return Result::Ready;
}

Result UnityAdapter::Check(int event, uint64_t generation) noexcept {
    if (!transfer || event != eventId) return Result::InvalidBinding;
    if (generation != lastGeneration) return Result::StaleGeneration;
    const auto api = Lookup(registry);
    if (!api.GetDevice || !api.GetCommandQueue || api.table != commands.table)
        return Invalidate(Result::InvalidBinding);
    auto* current = api.GetDevice();
    if (!current || FAILED(device->GetDeviceRemovedReason())) return Invalidate(Result::DeviceLost);
    if (current != device) return Invalidate(Result::WrongDevice);
    if (api.GetCommandQueue() != queue) return Invalidate(Result::WrongQueue);
    commands = api;
    return Result::Ready;
}

Result UnityAdapter::Copy(int event, uint64_t generation, const Stereo& pair) noexcept {
    const auto valid = Check(event, generation);
    if (valid != Result::Ready) return valid;
    const auto result = transfer->Copy(queue, generation, pair);
    return result == Result::DeviceLost || result == Result::SignalFailed ? Invalidate(result) : result;
}

Result UnityAdapter::Poll(int event, uint64_t generation) noexcept {
    const auto valid = Check(event, generation);
    if (valid != Result::Ready) return valid;
    const auto result = transfer->Poll();
    return result == Result::DeviceLost ? Invalidate(result) : result;
}

}
