#include "../../src/OpenVRIndependentPresenter.h"
#include <new>

using namespace ugevr::d3d12;
using ObserverResult = OpenVRIndependentPresenter::Result;

namespace {
std::mutex gate;
OpenVRObserverTags tags;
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
OBSERVER OpenVRIndependentPresenter* UgevrObserverArm(const OpenVRSceneIdentity* observer,
    const OpenVRSceneIdentity* scene, const OpenVRFrame* frame, const LUID* luid,
    vr::IVRCompositor* compositor, const OpenVRObserverAuthority* authority) noexcept {
    if (!observer || !scene || !frame || !luid || !authority) return nullptr;
    std::lock_guard lock(gate);
    std::unique_ptr<OpenVRIndependentPresenter> probe(new (std::nothrow)
        OpenVRIndependentPresenter(*observer, *scene, *frame, *luid, compositor, *authority));
    return probe && probe->Arm(tags) ? probe.release() : nullptr;
}

OBSERVER ObserverResult UgevrObserverScore(OpenVRIndependentPresenter* probe, const uint8_t* digest,
    unsigned length) noexcept {
    if (!probe || !digest || length != 32) return ObserverResult::Refused;
    OpenVRSubmitDigest submit{};
    std::copy_n(digest, length, submit.begin());
    std::lock_guard lock(gate);
    return probe->Score(submit);
}

OBSERVER ObserverResult UgevrObserverPoll(OpenVRIndependentPresenter* probe, ObserverReceipt* output) noexcept {
    if (!probe || !output) return ObserverResult::Refused;
    OpenVRIndependentPresenter::Association record{};
    std::lock_guard lock(gate);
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

OBSERVER bool UgevrObserverReconcile(OpenVRIndependentPresenter* probe) noexcept {
    std::lock_guard lock(gate);
    return probe && probe->Reconcile();
}

OBSERVER bool UgevrObserverClose(OpenVRIndependentPresenter* probe) noexcept {
    std::lock_guard lock(gate);
    if (!probe || !probe->CanClose()) return false;
    delete probe;
    return true;
}
