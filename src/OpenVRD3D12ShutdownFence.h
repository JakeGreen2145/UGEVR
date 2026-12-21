#pragma once
#include "OpenVRD3D12Submission.h"

namespace ugevr::d3d12 {

// One terminal proof for a finite private session. The host supplies the
// original owned-shutdown proof only after releasing all mirror views and
// disabling further submissions; the fence then joins the exact D3D12 queue.
class OpenVRD3D12ShutdownFence final {
public:
    bool AfterShutdown(OpenVRFrame frame, ID3D12Device* device, ID3D12CommandQueue* queue) noexcept {
        if (attempted || !frame.generation || !frame.number || !frame.revision || !device || !queue ||
            queue->GetDesc().Type != D3D12_COMMAND_LIST_TYPE_DIRECT) return false;
        attempted = true;
        Microsoft::WRL::ComPtr<ID3D12Device> owner;
        if (FAILED(queue->GetDevice(IID_PPV_ARGS(&owner))) || owner.Get() != device ||
            FAILED(device->GetDeviceRemovedReason()) ||
            FAILED(device->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&fence)))) return false;
        retiringFrame = frame;
        retainedDevice = device;
        retainedQueue = queue;
        signaled = SUCCEEDED(queue->Signal(fence.Get(), 1));
        return signaled;
    }

    bool Retired(OpenVRFrame frame) const noexcept {
        if (!signaled || !(frame == retiringFrame) || FAILED(retainedDevice->GetDeviceRemovedReason())) return false;
        return fence->GetCompletedValue() == 1;
    }

private:
    Microsoft::WRL::ComPtr<ID3D12Device> retainedDevice;
    Microsoft::WRL::ComPtr<ID3D12CommandQueue> retainedQueue;
    Microsoft::WRL::ComPtr<ID3D12Fence> fence;
    OpenVRFrame retiringFrame{};
    bool attempted = false, signaled = false;
};

}
