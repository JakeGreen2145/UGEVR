#define UGEVR_OBSERVER_EXPORTS
#include "IndependentObserverAbi.h"
#include <new>

using namespace ugevr::d3d12;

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

// External custody holds the compositor and callbacks until Close succeeds.
uintptr_t UgevrObserverArm(const OpenVRSceneIdentity* observer,
    const OpenVRSceneIdentity* scene, const OpenVRFrame* frame, const LUID* luid,
    vr::IVRCompositor* compositor, const OpenVRObserverAuthority* authority, ArmStatus* status, bool fullEyes) noexcept {
    if (!status) return 0;
    *status = ArmStatus::Refused;
    if (!observer || !scene || !frame || !luid || !authority) return 0;
    std::lock_guard lock(gate);
    if (active || lastToken == UINTPTR_MAX) return 0;
    std::unique_ptr<OpenVRIndependentPresenter> probe(new (std::nothrow)
        OpenVRIndependentPresenter(*observer, *scene, *frame, *luid, compositor, *authority, fullEyes));
    if (!probe) return 0;
    const bool armed = probe->Arm(tags);
    if (!armed && probe->CloseMirror()) return 0;
    *status = armed ? ArmStatus::Armed : ArmStatus::Held;
    active = std::move(probe);
    return activeToken = ++lastToken;
}

ObserverResult UgevrObserverScore(uintptr_t token, const uint8_t* digest, unsigned length) noexcept {
    OpenVRSubmitDigest submit{};
    if (digest && length == submit.size()) std::copy_n(digest, length, submit.begin());
    std::lock_guard lock(gate);
    auto* probe = Find(token);
    return probe ? probe->Score(submit) : ObserverResult::Refused;
}

ObserverResult UgevrObserverPoll(uintptr_t token, ObserverReceipt* output,
    std::array<std::vector<uint8_t>, 2>* eyes) noexcept {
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
    output->width = capture.width;
    output->height = capture.height;
    std::copy(record.submit.begin(), record.submit.end(), output->submitSha256);
    for (unsigned eye = 0; eye < 2; ++eye)
        for (unsigned band = 0; band < 3; ++band)
            std::copy(capture.rgba[eye][band].begin(), capture.rgba[eye][band].end(), output->tagsRgba[eye][band]);
    if (eyes) *eyes = std::move(record.taggedPresent.pixels);
    return status;
}

bool UgevrObserverReconcile(uintptr_t token) noexcept {
    std::lock_guard lock(gate);
    auto* probe = Find(token);
    return probe && probe->Reconcile();
}

bool UgevrObserverClose(uintptr_t* token) noexcept {
    if (!token) return false;
    std::lock_guard lock(gate);
    auto* probe = Find(*token);
    if (!probe || !probe->CloseMirror()) return false;
    activeToken = 0;
    *token = 0;
    active.reset();
    return true;
}
