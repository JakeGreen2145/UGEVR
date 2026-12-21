#pragma once
#include "UnityD3D12Plugin.h"
#include "OpenVRD3D12Mirror.h"
#include "OpenVRD3D12ShutdownFence.h"
#include <mutex>

namespace ugevr::d3d12 {

// Installed only by a host with independently established private peer
// authority. These operations must be thread safe and cannot reenter the plugin.
struct PrivateOpenVRPeer {
    void* context;
    bool (*current)(void*, vr::IVRCompositor*);
    bool (*joined)(void*, void* finalTicket);
    bool (*shutdown)(void*);
    bool (*noSubmitAndDrained)(void*, OpenVRFrame);
    bool (*consumerRetired)(void*, OpenVRFrame);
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
                return static_cast<OpenVRD3D12LiveOwner*>(self)->Retired(frame);
            }};
    }

    // Private host calls before requesting a render ticket. The bounded owner
    // process reconciles a wedged WaitGetPoses; no plugin/owner lock spans it.
    bool Pace() noexcept {
        {
            std::lock_guard lock(mutex);
            if (pacing || paced || failed || closing || !ValidOpenVRPattern(frame) || !IsCurrent()) return false;
            pacing = true;
        }
        vr::TrackedDevicePose_t poses[vr::k_unMaxTrackedDeviceCount]{};
        const auto result = compositor->WaitGetPoses(poses, vr::k_unMaxTrackedDeviceCount, nullptr, 0);
        const auto& hmd = poses[vr::k_unTrackedDeviceIndex_Hmd];
        std::lock_guard lock(mutex);
        pacing = false;
        paced = result == vr::VRCompositorError_None && hmd.bPoseIsValid && hmd.bDeviceIsConnected &&
            IsCurrent() && compositor->GetCurrentSceneFocusProcess() == pid;
        failed = !paced;
        return paced;
    }

    OpenVRD3D12Mirror::Result Observe(OpenVROutcome outcome, uint32_t priorPresent, void* finalTicket) noexcept {
        std::lock_guard lock(mutex);
        if (observing || observed || closing || !paced || !finalTicket || !JoinedLocked(finalTicket) || !IsCurrent() || !(outcome.frame == frame) ||
            outcome.status != SubmissionStatus::Submitted || outcome.transfer != Result::Complete ||
            outcome.left || outcome.right) return OpenVRD3D12Mirror::Result::Refused;
        const auto result = mirror.Start(*compositor, device->GetAdapterLuid(), pid, priorPresent, frame);
        observing = result == OpenVRD3D12Mirror::Result::Pending;
        return result;
    }

    OpenVRD3D12Mirror::Result Read(OpenVRD3D12Mirror::Evidence& result) noexcept {
        std::lock_guard lock(mutex);
        if (!observing) return OpenVRD3D12Mirror::Result::Refused;
        if (mirrorHeld) return OpenVRD3D12Mirror::Result::Held;
        if (!IsCurrent()) {
            mirrorHeld = true;
            mirror.InvalidateEvidence();
            return OpenVRD3D12Mirror::Result::Held;
        }
        const auto status = mirror.Finish(result);
        mirrorHeld = status == OpenVRD3D12Mirror::Result::Held;
        observing = status == OpenVRD3D12Mirror::Result::Pending || status == OpenVRD3D12Mirror::Result::Held;
        observed = status == OpenVRD3D12Mirror::Result::Complete;
        return status;
    }

    // Explicit cleanup only after the active read window closed. No mirror
    // evidence is accepted after loss, timeout or an uncertain GPU query.
    bool ReconcileMirror() noexcept {
        std::lock_guard lock(mutex);
        if (!observing) return true;
        if (!mirrorHeld || !IsCurrent()) return false;
        mirror.InvalidateEvidence();
        OpenVRD3D12Mirror::Evidence discarded{};
        const auto result = mirror.Finish(discarded);
        observing = result == OpenVRD3D12Mirror::Result::Pending || result == OpenVRD3D12Mirror::Result::Held;
        return !observing;
    }

    // Separate consumer proof remains mandatory even after orderly shutdown
    // and the subsequent producer-queue fence.
    bool Shutdown(OpenVROutcome outcome, void* finalTicket) noexcept {
        std::lock_guard lock(mutex);
        if (closing || observing || pacing || !(outcome.frame == frame) ||
            outcome.transfer != Result::Complete ||
            (outcome.status != SubmissionStatus::Submitted && outcome.status != SubmissionStatus::Rejected) ||
            !finalTicket || !JoinedLocked(finalTicket) || !IsCurrent() ||
            !proof.shutdown || !proof.consumerRetired) return false;
        closing = true;
        if (!proof.shutdown(proof.context)) return false;
        return retirement.AfterShutdown(frame, device.Get(), queue.Get());
    }

    // A null outcome/ticket is allowed only with an independently proven empty
    // lineage and no native work. Ambiguous failures keep the owner held.
    bool Abort(const OpenVROutcome* outcome, void* finalTicket) noexcept {
        std::lock_guard lock(mutex);
        if (closing || observing || pacing || !IsCurrent() || !proof.shutdown ||
            !proof.noSubmitAndDrained || !JoinedLocked(finalTicket) ||
            !Abortable(frame, outcome, finalTicket) ||
            !proof.noSubmitAndDrained(proof.context, frame)) return false;
        closing = true;
        return proof.shutdown(proof.context);
    }

    static bool Abortable(OpenVRFrame frame, const OpenVROutcome* outcome, const void* ticket) noexcept {
        if (!outcome) return !ticket;
        if (!ticket || !(outcome->frame == frame) || outcome->left != -1 || outcome->right != -1 ||
            (outcome->status != SubmissionStatus::Copy && outcome->status != SubmissionStatus::Unavailable))
            return false;
        return outcome->transfer == Result::InvalidBinding || outcome->transfer == Result::InvalidTexture ||
               outcome->transfer == Result::InvalidState || outcome->transfer == Result::RecordingFailed;
    }

private:
    bool IsCurrent() const noexcept {
        return compositor && device && queue && pid && proof.current && proof.current(proof.context, compositor);
    }

    bool JoinedLocked(void* ticket) const noexcept {
        return proof.joined && proof.joined(proof.context, ticket);
    }

    bool Joined(void* ticket) noexcept {
        std::lock_guard lock(mutex);
        return ticket && JoinedLocked(ticket);
    }

    bool Retired(OpenVRFrame candidate) noexcept {
        std::lock_guard lock(mutex);
        return closing && retirement.Retired(candidate) && proof.consumerRetired &&
            proof.consumerRetired(proof.context, candidate);
    }

    vr::IVRCompositor* Current(OpenVRFrame candidate, ID3D12CommandQueue* currentQueue) noexcept {
        std::lock_guard lock(mutex);
        if (!paced || closing || failed || !(candidate == frame) ||
            currentQueue != queue.Get() || !IsCurrent()) return nullptr;
        return compositor;
    }

    const OpenVRFrame frame;
    Microsoft::WRL::ComPtr<ID3D12Device> device;
    Microsoft::WRL::ComPtr<ID3D12CommandQueue> queue;
    vr::IVRCompositor* compositor;
    const uint32_t pid;
    const PrivateOpenVRPeer proof;
    std::mutex mutex;
    OpenVRD3D12Mirror mirror;
    OpenVRD3D12ShutdownFence retirement;
    bool mirrorHeld = false;
    bool pacing = false, paced = false, failed = false, observing = false, observed = false, closing = false;
};

}
