#include "../../src/OpenVRIndependentPresenter.h"
#include <new>

using namespace ugevr::d3d12;
using ObserverResult = OpenVRIndependentPresenter::Result;

namespace {
std::mutex gate;
OpenVRObserverTags tags;
std::unique_ptr<OpenVRIndependentPresenter> active;
uintptr_t lastToken;
uintptr_t activeToken;

OpenVRIndependentPresenter* Find(uintptr_t token) noexcept {
    return token && token == activeToken ? active.get() : nullptr;
}
}

struct ObserverReceipt {
    uint32_t observerPid, scenePid, present, afterCopies, afterRead, priorPresent;
    uint64_t observerCreated, sceneCreated, generation, frame, revision;
    uint64_t queueBracketUs, fullBracketUs, armToScoreUs, openingQpc, closingQpc, qpcFrequency;
    uint32_t leftFormat, rightFormat;
    uint8_t submitSha256[32];
    uint8_t tagsRgba[2][3][4];
};

#define OBSERVER extern "C" __declspec(dllexport)

// Called after external admission on the owned background observer thread.
// The caller owns the verified runtime handle and non-reentrant proof callbacks.
enum class ArmStatus : uint32_t { Refused, Armed, Held };

OBSERVER uintptr_t UgevrObserverArm(const OpenVRSceneIdentity* observer,
    const OpenVRSceneIdentity* scene, const OpenVRFrame* frame, const LUID* luid,
    vr::IVRCompositor* compositor, const OpenVRObserverAuthority* authority, ArmStatus* status) noexcept {
    if (!status) return 0;
    *status = ArmStatus::Refused;
    if (!observer || !scene || !frame || !luid || !authority) return 0;
    std::lock_guard lock(gate);
    if (active || lastToken == UINTPTR_MAX) return 0;
    std::unique_ptr<OpenVRIndependentPresenter> probe(new (std::nothrow)
        OpenVRIndependentPresenter(*observer, *scene, *frame, *luid, compositor, *authority));
    if (!probe) return 0;
    const bool armed = probe->Arm(tags);
    if (!armed && probe->CloseMirror()) return 0;
    *status = armed ? ArmStatus::Armed : ArmStatus::Held;
    active = std::move(probe);
    return activeToken = ++lastToken;
}

OBSERVER ObserverResult UgevrObserverScore(uintptr_t token, const uint8_t* digest, unsigned length) noexcept {
    OpenVRSubmitDigest submit{};
    if (digest && length == submit.size()) std::copy_n(digest, length, submit.begin());
    std::lock_guard lock(gate);
    auto* probe = Find(token);
    return probe ? probe->Score(submit) : ObserverResult::Refused;
}

OBSERVER ObserverResult UgevrObserverPoll(uintptr_t token, ObserverReceipt* output) noexcept {
    if (!output) return ObserverResult::Refused;
    OpenVRIndependentPresenter::Association record{};
    std::lock_guard lock(gate);
    auto* probe = Find(token);
    if (!probe) return ObserverResult::Refused;
    const auto status = probe->Read(record);
    if (status != ObserverResult::Complete) return status;
    const auto& capture = record.taggedPresent;
    *output = {};
    output->observerPid = record.observer.pid;
    output->scenePid = record.scene.pid;
    output->observerCreated = record.observer.created;
    output->sceneCreated = record.scene.created;
    output->present = capture.presentedIndex;
    output->priorPresent = record.priorPresent;
    output->afterCopies = capture.afterCopies;
    output->afterRead = capture.afterRead;
    output->generation = capture.source.generation;
    output->frame = capture.source.number;
    output->revision = capture.source.revision;
    output->queueBracketUs = capture.queueBracketUs;
    output->fullBracketUs = capture.fullBracketUs;
    output->armToScoreUs = record.armToScoreUs;
    output->openingQpc = capture.openingQpc;
    output->closingQpc = capture.closingQpc;
    output->qpcFrequency = capture.qpcFrequency;
    output->leftFormat = capture.formats[0];
    output->rightFormat = capture.formats[1];
    std::copy(record.submit.begin(), record.submit.end(), output->submitSha256);
    for (unsigned eye = 0; eye < 2; ++eye)
        for (unsigned band = 0; band < 3; ++band)
            std::copy(capture.rgba[eye][band].begin(), capture.rgba[eye][band].end(), output->tagsRgba[eye][band]);
    return status;
}

OBSERVER bool UgevrObserverReconcile(uintptr_t token) noexcept {
    std::lock_guard lock(gate);
    auto* probe = Find(token);
    return probe && probe->Reconcile();
}

OBSERVER bool UgevrObserverClose(uintptr_t* token) noexcept {
    if (!token) return false;
    std::lock_guard lock(gate);
    auto* probe = Find(*token);
    if (!probe || !probe->CloseMirror()) return false;
    activeToken = 0;
    *token = 0;
    active.reset();
    return true;
}
