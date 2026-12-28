#pragma once
#include "D3D12Transfer.h"
#include <dxgi.h>
#include <IUnityGraphics.h>
#include <IUnityGraphicsD3D12.h>
#include <optional>
#include <wrl/client.h>

namespace ugevr::d3d12 {

// Independent of the copy adapter. Queue access would disable Unity's
// recording state. No command list is retained across plugin callbacks.
struct UnityRecording {
    IUnityInterfaces* registry{};
    IUnityGraphicsD3D12v7* v7{};
    IUnityGraphicsD3D12v6* v6{};
    Microsoft::WRL::ComPtr<ID3D12Device> device;
    Microsoft::WRL::ComPtr<ID3D12Fence> fence;

    bool Configure(IUnityInterfaces* unity, int eventId) noexcept;
    bool Current(Microsoft::WRL::ComPtr<ID3D12GraphicsCommandList5>& list, uint64_t& next) const noexcept;
};

// Serialized by the host. Forward device events before Unity invalidates its tables.
// Copy and Poll belong inside the configured render event with exclusive queue access.
class UnityAdapter final {
public:
    explicit UnityAdapter(int reservedEvent) noexcept : eventId(reservedEvent) {}

    // Initialize/AfterReset require a fresh owner generation and live Unity registry.
    // Shutdown/BeforeReset consume neither argument. Ready means a binding was made.
    Result DeviceEvent(UnityGfxDeviceEventType event, IUnityInterfaces* unity,
                       uint64_t generation) noexcept;
    Result Copy(int event, uint64_t generation, const Stereo& pair) noexcept;
    Result Poll(int event, uint64_t generation) noexcept;

    // Borrow only after Check, inside the serialized render event.
    ID3D12Device* Device() const noexcept { return device; }
    ID3D12CommandQueue* Queue() const noexcept { return queue; }
    IUnityGraphicsD3D12v7* V7() const noexcept { return static_cast<IUnityGraphicsD3D12v7*>(table); }
    Result Check(int event, uint64_t generation) noexcept;
private:
    Result Invalidate(Result reason) noexcept;

    const int eventId;
    uint64_t lastGeneration = 0;
    IUnityInterfaces* registry = nullptr; // borrowed until reset/shutdown
    IUnityInterface* table = nullptr;
    ID3D12Device* device = nullptr;       // retained by transfer
    ID3D12CommandQueue* queue = nullptr;
    std::optional<Transfer> transfer;
};

}
