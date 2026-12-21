#pragma once
#include "UnityD3D12Plugin.h"
#include "OpenVRD3D12Mirror.h"
#include "OpenVRD3D12ShutdownFence.h"

namespace ugevr::d3d12 {

// Installed only by a host with independently established private peer
// authority. These operations must be thread safe and cannot reenter the plugin.
struct PrivateOpenVRPeer {
    void* context;
    bool (*current)(void*, vr::IVRCompositor*);
    bool (*joined)(void*, void* finalTicket);
    bool (*shutdown)(void*);
};

// Finite one-frame transport. Keep the native owner and all textures alive on
// uncertain cleanup. A restart needs a fresh admitted peer and frame owner.
class OpenVRD3D12LiveOwner final {
public:
    OpenVRD3D12LiveOwner(OpenVRFrame frame, ID3D12Device* device, ID3D12CommandQueue* queue,
        vr::IVRCompositor* compositor, uint32_t pid, PrivateOpenVRPeer proof) noexcept
        : frame(frame), device(device), queue(queue), compositor(compositor), pid(pid), proof(proof) {}

    OpenVROwner Callbacks() noexcept {
        return {this,
            [](void* self, OpenVRFrame frame, ID3D12CommandQueue* queue) {
                return static_cast<OpenVRD3D12LiveOwner*>(self)->Current(frame, queue);
            },
            [](void* self, void* ticket) { return static_cast<OpenVRD3D12LiveOwner*>(self)->Joined(ticket); },
            [](void* self, OpenVRFrame frame) {
                return static_cast<OpenVRD3D12LiveOwner*>(self)->retirement.Retired(frame);
            }};
    }

    OpenVRD3D12Mirror::Result Observe(OpenVROutcome outcome, uint32_t priorPresent) noexcept {
        if (observing || observed || closing || !paced || !IsCurrent() || !(outcome.frame == frame) ||
            outcome.status != SubmissionStatus::Submitted || outcome.transfer != Result::Complete ||
            outcome.left || outcome.right) return OpenVRD3D12Mirror::Result::Refused;
        const auto result = mirror.Start(*compositor, device->GetAdapterLuid(), pid, priorPresent,
                                        static_cast<uint8_t>(frame.number % 251 + 1));
        observing = result == OpenVRD3D12Mirror::Result::Pending;
        return result;
    }

    OpenVRD3D12Mirror::Result Read(OpenVRD3D12Mirror::Evidence& result) noexcept {
        if (!observing || !IsCurrent()) return OpenVRD3D12Mirror::Result::Refused;
        const auto status = mirror.Finish(result);
        observing = status == OpenVRD3D12Mirror::Result::Pending;
        observed = status == OpenVRD3D12Mirror::Result::Complete;
        return status;
    }

    // Call after the scheduler's final callback joined, for happy path or
    // partial submission. A mirror refusal never authorizes early release.
    bool Shutdown(OpenVROutcome outcome, void* finalTicket) noexcept {
        if (closing || observing || !(outcome.frame == frame) ||
            outcome.transfer != Result::Complete ||
            (outcome.status != SubmissionStatus::Submitted && outcome.status != SubmissionStatus::Rejected) ||
            !Joined(finalTicket) || !IsCurrent() || !proof.shutdown) return false;
        closing = true;
        if (!proof.shutdown(proof.context)) return false;
        return retirement.AfterShutdown(frame, device.Get(), queue.Get());
    }

private:
    bool IsCurrent() const noexcept {
        return compositor && device && queue && pid && proof.current && proof.current(proof.context, compositor);
    }

    bool Joined(void* ticket) const noexcept {
        return ticket && proof.joined && proof.joined(proof.context, ticket);
    }

    vr::IVRCompositor* Current(OpenVRFrame candidate, ID3D12CommandQueue* currentQueue) noexcept {
        if (closing || failed || !(candidate == frame) || currentQueue != queue.Get() || !IsCurrent())
            return nullptr;
        if (!paced) {
            vr::TrackedDevicePose_t poses[vr::k_unMaxTrackedDeviceCount]{};
            const auto result = compositor->WaitGetPoses(poses, vr::k_unMaxTrackedDeviceCount, nullptr, 0);
            const auto& hmd = poses[vr::k_unTrackedDeviceIndex_Hmd];
            if (result != vr::VRCompositorError_None || !hmd.bPoseIsValid || !hmd.bDeviceIsConnected ||
                compositor->GetCurrentSceneFocusProcess() != pid || !IsCurrent()) {
                failed = true;
                return nullptr;
            }
            paced = true;
        }
        return compositor;
    }

    const OpenVRFrame frame;
    Microsoft::WRL::ComPtr<ID3D12Device> device;
    Microsoft::WRL::ComPtr<ID3D12CommandQueue> queue;
    vr::IVRCompositor* compositor;
    const uint32_t pid;
    const PrivateOpenVRPeer proof;
    OpenVRD3D12Mirror mirror;
    OpenVRD3D12ShutdownFence retirement;
    bool paced = false, failed = false, observing = false, observed = false, closing = false;
};

}
