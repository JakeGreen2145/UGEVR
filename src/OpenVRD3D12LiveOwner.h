#pragma once
#include "UnityD3D12Plugin.h"
#include "OpenVRD3D12Mirror.h"
#include "OpenVRD3D12ShutdownFence.h"
#include <mutex>
#include <atomic>
#include <memory>
#include <utility>

namespace ugevr::d3d12 {

struct OpenVRSceneIdentity {
    uint32_t pid;
    uint64_t created; // Windows process creation FILETIME
};

inline bool MatchesLocalOpenVRScene(OpenVRSceneIdentity expected) noexcept {
    FILETIME creation{}, exit{}, kernel{}, user{};
    if (!expected.pid || !expected.created || expected.pid != GetCurrentProcessId() ||
        !GetProcessTimes(GetCurrentProcess(), &creation, &exit, &kernel, &user)) return false;
    const auto actual = (uint64_t{creation.dwHighDateTime} << 32) | creation.dwLowDateTime;
    return actual == expected.created;
}

// One immutable association transferred from an independently authenticated
// provider. This mailbox does not authenticate its writer or create evidence.
class OpenVRPresentLatch final {
public:
    bool Publish(OpenVRSceneIdentity id, OpenVRFrame frame, uint32_t present) noexcept {
        if (!id.pid || !id.created || !ValidOpenVRPattern(frame) || !present) return false;
        unsigned expected = Empty;
        if (!state.compare_exchange_strong(expected, Writing, std::memory_order_relaxed)) return false;
        scene = id;
        source = frame;
        index = present;
        state.store(Ready, std::memory_order_release);
        return true;
    }

    bool Lookup(OpenVRSceneIdentity id, OpenVRFrame frame, uint32_t* present) const noexcept {
        if (!present || state.load(std::memory_order_acquire) != Ready ||
            id.pid != scene.pid || id.created != scene.created || !(frame == source)) return false;
        *present = index;
        return true;
    }

private:
    enum : unsigned { Empty, Writing, Ready };
    std::atomic<unsigned> state{Empty};
    OpenVRSceneIdentity scene{};
    OpenVRFrame source{};
    uint32_t index{};
};

// Installed only by a host with independently established private peer
// authority. These operations must be thread safe and cannot reenter the plugin.
struct PrivateOpenVRPeer {
    void* context;
    bool (*current)(void*, vr::IVRCompositor*);
    bool (*joined)(void*, void* finalTicket);
    bool (*shutdown)(void*);
    bool (*noSubmitAndDrained)(void*, OpenVRFrame);
    bool (*consumerRetired)(void*, OpenVRFrame);
    // Independently observed association; never populated by the mirror.
    bool (*present)(void*, OpenVRSceneIdentity, OpenVRFrame, uint32_t*);
};

// A reconciled hold releases readback custody, never admission for a new copy.
class OpenVRMirrorCustody final {
public:
    using Result = OpenVRD3D12Mirror::Result;
    bool CanObserve() const noexcept { return state == State::Idle; }
    bool Observing() const noexcept { return state == State::Pending || state == State::Held; }
    bool Held() const noexcept { return state == State::Held; }

    void Started(Result result) noexcept {
        if (CanObserve() && result == Result::Pending) state = State::Pending;
    }

    void Read(Result result) noexcept {
        if (state != State::Pending) return;
        if (result == Result::Held) state = State::Held;
        else if (result != Result::Pending) state = State::Finished;
    }

    void Reconciled(Result result) noexcept {
        if (Held() && result != Result::Pending && result != Result::Held) state = State::Finished;
    }

private:
    enum class State { Idle, Pending, Held, Finished };
    State state = State::Idle;
};

// Used under the owner lock. A failed release leaves shutdown uncalled;
// once shutdown is attempted the owner remains terminal even on refusal.
template<class Current, class Release, class Shutdown>
bool CloseOpenVRPeer(bool& closing, Current current, Release release, Shutdown shutdown) noexcept {
    if (closing || !current() || !release() || !current()) return false;
    closing = true;
    return shutdown();
}

// Finite one-frame transport. Keep the native owner and all textures alive on
// uncertain cleanup. A restart needs a fresh admitted peer and frame owner.
class OpenVRD3D12LiveOwner final {
public:
    OpenVRD3D12LiveOwner(OpenVRFrame frame, ID3D12Device* device, ID3D12CommandQueue* queue,
        vr::IVRCompositor* compositor, OpenVRSceneIdentity scene, PrivateOpenVRPeer proof,
        std::shared_ptr<const OpenVRPresentLatch> association = {}) noexcept
        : frame(frame), device(device), queue(queue), compositor(compositor), scene(scene), proof(proof),
          association(std::move(association)) {}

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

    bool ArmMirror() noexcept {
        std::lock_guard lock(mutex);
        if (pacing || paced || closing || !association || !proof.present || !IsCurrent()) return false;
        return mirror.Prepare(*compositor, device->GetAdapterLuid(), scene.pid, scene.created, frame);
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
            IsCurrent() && compositor->GetCurrentSceneFocusProcess() == scene.pid;
        failed = !paced;
        return paced;
    }

    OpenVRD3D12Mirror::Result Observe(OpenVROutcome outcome, uint32_t priorPresent, void* finalTicket) noexcept {
        std::lock_guard lock(mutex);
        if (!observation.CanObserve() || closing || !paced || !finalTicket || !JoinedLocked(finalTicket) || !IsCurrent() || !(outcome.frame == frame) ||
            outcome.status != SubmissionStatus::Submitted || outcome.transfer != Result::Complete ||
            outcome.left || outcome.right) return OpenVRD3D12Mirror::Result::Refused;
        if (!association || !proof.present) return OpenVRD3D12Mirror::Result::Refused;
        const auto result = mirror.StartPrepared(priorPresent, [](void* context, uint32_t* present) {
                auto& owner = *static_cast<OpenVRD3D12LiveOwner*>(context);
                uint32_t attested{};
                return owner.IsCurrent() && owner.association->Lookup(owner.scene, owner.frame, present) &&
                    owner.proof.present(owner.proof.context, owner.scene, owner.frame, &attested) &&
                    *present == attested;
            }, this);
        observation.Started(result);
        return result;
    }

    OpenVRD3D12Mirror::Result Read(OpenVRD3D12Mirror::Evidence& result) noexcept {
        std::lock_guard lock(mutex);
        if (!observation.Observing()) return OpenVRD3D12Mirror::Result::Refused;
        if (observation.Held()) return OpenVRD3D12Mirror::Result::Held;
        if (!IsCurrent()) {
            observation.Read(OpenVRD3D12Mirror::Result::Held);
            mirror.InvalidateEvidence();
            return OpenVRD3D12Mirror::Result::Held;
        }
        const auto status = mirror.Finish(result);
        observation.Read(status);
        return status;
    }

    // Explicit cleanup only after the active read window closed. No mirror
    // evidence is accepted after loss, timeout or an uncertain GPU query.
    bool ReconcileMirror() noexcept {
        std::lock_guard lock(mutex);
        if (!observation.Observing()) return true;
        if (!observation.Held() || !IsCurrent()) return false;
        mirror.InvalidateEvidence();
        OpenVRD3D12Mirror::Evidence discarded{};
        const auto result = mirror.Finish(discarded);
        observation.Reconciled(result);
        return !observation.Observing();
    }

    // Separate consumer proof remains mandatory even after orderly shutdown
    // and the subsequent producer-queue fence.
    bool Shutdown(OpenVROutcome outcome, void* finalTicket) noexcept {
        std::lock_guard lock(mutex);
        if (closing || observation.Observing() || pacing || !(outcome.frame == frame) ||
            outcome.transfer != Result::Complete ||
            (outcome.status != SubmissionStatus::Submitted && outcome.status != SubmissionStatus::Rejected) ||
            !finalTicket || !JoinedLocked(finalTicket) || !IsCurrent() ||
            !proof.shutdown || !proof.consumerRetired) return false;
        if (!ClosePeer()) return false;
        return retirement.AfterShutdown(frame, device.Get(), queue.Get());
    }

    // A null outcome/ticket is allowed only with an independently proven empty
    // lineage and no native work. Ambiguous failures keep the owner held.
    bool Abort(const OpenVROutcome* outcome, void* finalTicket) noexcept {
        std::lock_guard lock(mutex);
        if (closing || observation.Observing() || pacing || !IsCurrent() || !proof.shutdown ||
            !proof.noSubmitAndDrained || !JoinedLocked(finalTicket) ||
            !Abortable(frame, outcome, finalTicket) ||
            !proof.noSubmitAndDrained(proof.context, frame)) return false;
        return ClosePeer();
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
    bool ClosePeer() noexcept {
        return CloseOpenVRPeer(closing, [this] { return IsCurrent(); },
            [this] { return mirror.ReleaseUnqueued(compositor); },
            [this] { return proof.shutdown(proof.context); });
    }

    bool IsCurrent() const noexcept {
        return compositor && device && queue && MatchesLocalOpenVRScene(scene) && proof.current && proof.current(proof.context, compositor);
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
    const OpenVRSceneIdentity scene;
    const PrivateOpenVRPeer proof;
    const std::shared_ptr<const OpenVRPresentLatch> association;
    std::mutex mutex;
    OpenVRD3D12Mirror mirror;
    OpenVRD3D12ShutdownFence retirement;
    OpenVRMirrorCustody observation;
    bool pacing = false, paced = false, failed = false, closing = false;
};

}
