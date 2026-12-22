#pragma once
#include "OpenVRD3D12LiveOwner.h"
#include <algorithm>
#include <utility>

namespace ugevr::d3d12 {

using OpenVRSubmitDigest = std::array<uint8_t, 32>;

// Trusted launch/observation controller owns both attestations. The observer
// neither initializes the runtime nor infers that a client is private.
struct OpenVRObserverAuthority {
    void* context;
    bool (*current)(void*, OpenVRSceneIdentity observer, OpenVRSceneIdentity scene,
                    vr::IVRCompositor*, LUID);
    bool (*submitted)(void*, OpenVRSceneIdentity scene, OpenVRFrame source,
                      const OpenVRSubmitDigest& originalSubmit);
    // Releases only this Background client's views after a refused capture.
    // A lost Scene can never authorize a new observation.
    bool (*release)(void*, vr::IVRCompositor*);
};

// Issuer-owned monotonic tag allocation for one observed scene lifetime.
// Revision changes cannot mint a distinct in-image tag for the same frame.
class OpenVRObserverTags final {
public:
    bool Claim(OpenVRSceneIdentity scene, OpenVRFrame frame) noexcept {
        if (!scene.pid || !scene.created || !ValidOpenVRPattern(frame) ||
            (last.generation && (scene.pid != owner.pid || scene.created != owner.created ||
             frame.generation < last.generation ||
             (frame.generation == last.generation && frame.number <= last.number)))) return false;
        owner = scene;
        last = frame;
        return true;
    }
private:
    OpenVRSceneIdentity owner{};
    OpenVRFrame last{};
};

// Background capability probe. It makes no WaitGetPoses/Submit/startup call.
// Authority and the runtime must remain alive through reconciliation.
class OpenVRIndependentPresenter final {
public:
    using Result = OpenVRD3D12Mirror::Result;
    struct Association {
        OpenVRSceneIdentity observer, scene;
        OpenVRSubmitDigest submit;
        OpenVRD3D12Mirror::Evidence taggedPresent;
        uint64_t armToScoreUs;
        uint32_t priorPresent;
    };

    OpenVRIndependentPresenter(OpenVRSceneIdentity observer, OpenVRSceneIdentity scene,
        OpenVRFrame source, LUID adapter, vr::IVRCompositor* compositor,
        OpenVRObserverAuthority authority) noexcept
        : observer(observer), scene(scene), source(source), adapter(adapter),
          compositor(compositor), authority(authority) {}

    bool Arm(OpenVRObserverTags& tags) noexcept {
        if (armed || scored || !Current() || !authority.submitted || !tags.Claim(scene, source)) return false;
        if (!mirror.Prepare(*compositor, adapter, scene.pid, scene.created, source, true) ||
            !mirror.Snapshot(beforeSubmit) || !beforeSubmit) return false;
        armed = true;
        armedAt = std::chrono::steady_clock::now();
        return true;
    }

    Result Score(const OpenVRSubmitDigest& digest) noexcept {
        if (scored) return Result::Refused;
        scored = true;
        if (!armed || !Current() ||
            std::chrono::steady_clock::now() - armedAt >= std::chrono::seconds(5) ||
            std::none_of(digest.begin(), digest.end(), [](uint8_t value) { return value != 0; }) ||
            !authority.submitted(authority.context, scene, source, digest)) return Result::Refused;
        original = digest;
        armToScoreUs = std::chrono::duration_cast<std::chrono::microseconds>(
            std::chrono::steady_clock::now() - armedAt).count();
        const auto result = mirror.Queue(beforeSubmit, nullptr, nullptr);
        custody.Started(result);
        return result;
    }

    Result Read(Association& association) noexcept {
        if (!custody.Observing()) return Result::Refused;
        if (!Current() || custody.Held()) {
            mirror.InvalidateEvidence();
            custody.Read(Result::Held);
            return Result::Held;
        }
        OpenVRD3D12Mirror::Evidence sample{};
        const auto result = mirror.Finish(sample);
        custody.Read(result);
        if (result == Result::Complete)
            association = {observer, scene, original, std::move(sample), armToScoreUs, beforeSubmit};
        return result;
    }

    bool CloseMirror() noexcept {
        if (custody.Observing() || (mirror.HasViews() && !MayRelease())) return false;
        return mirror.ReleaseUnqueued(compositor);
    }

    bool Reconcile() noexcept {
        if (!custody.Observing()) return true;
        if (!MayRelease()) return false;
        mirror.InvalidateEvidence();
        custody.Read(Result::Held);
        OpenVRD3D12Mirror::Evidence discarded{};
        custody.Reconciled(mirror.Finish(discarded));
        return !custody.Observing();
    }

private:
    bool MayRelease() const noexcept {
        return authority.release ? authority.release(authority.context, compositor) : Current();
    }

    bool Current() const noexcept {
        return compositor && observer.pid != scene.pid && scene.pid && scene.created &&
            MatchesLocalOpenVRScene(observer) && authority.current &&
            authority.current(authority.context, observer, scene, compositor, adapter);
    }

    const OpenVRSceneIdentity observer, scene;
    const OpenVRFrame source;
    const LUID adapter;
    vr::IVRCompositor* const compositor;
    const OpenVRObserverAuthority authority;
    OpenVRD3D12Mirror mirror;
    OpenVRMirrorCustody custody;
    OpenVRSubmitDigest original{};
    uint32_t beforeSubmit{};
    std::chrono::steady_clock::time_point armedAt;
    uint64_t armToScoreUs{};
    bool armed = false, scored = false;
};

}
