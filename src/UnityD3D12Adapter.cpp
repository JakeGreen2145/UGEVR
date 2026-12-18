#include "UnityD3D12Adapter.h"
#include <dxgi.h>
#include <IUnityGraphicsD3D12.h>
#include <wrl/client.h>

namespace ugevr::d3d12 {

static IUnityGraphicsD3D12v7* Lookup(IUnityInterfaces* unity) noexcept {
    if (!unity || !unity->GetInterface) return nullptr;
    auto* graphics = unity->Get<IUnityGraphics>();
    if (!graphics || !graphics->GetRenderer || graphics->GetRenderer() != kUnityGfxRendererD3D12)
        return nullptr;
    auto* api = unity->Get<IUnityGraphicsD3D12v7>();
    return api && api->GetDevice && api->GetCommandQueue && api->ConfigureEvent ? api : nullptr;
}

Result UnityAdapter::Invalidate(Result reason) noexcept {
    transfer.reset(); // Transfer retires unfinished work without waiting.
    registry = nullptr;
    table = nullptr;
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
    auto* api = Lookup(unity);
    if (!api || eventId < 0) return Result::InvalidBinding;
    auto* current = api->GetDevice();
    if (!current || FAILED(current->GetDeviceRemovedReason())) return Result::DeviceLost;
    auto* direct = api->GetCommandQueue();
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
    api->ConfigureEvent(eventId, &config);
    registry = unity;
    table = api;
    device = current;
    queue = direct;
    return Result::Ready;
}

Result UnityAdapter::Check(int event, uint64_t generation) noexcept {
    if (!transfer || event != eventId) return Result::InvalidBinding;
    if (generation != lastGeneration) return Result::StaleGeneration;
    auto* api = Lookup(registry);
    if (!api || api != table) return Invalidate(Result::InvalidBinding);
    auto* current = api->GetDevice();
    if (!current || FAILED(device->GetDeviceRemovedReason())) return Invalidate(Result::DeviceLost);
    if (current != device) return Invalidate(Result::WrongDevice);
    if (api->GetCommandQueue() != queue) return Invalidate(Result::WrongQueue);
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
