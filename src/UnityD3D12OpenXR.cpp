#include "UnityD3D12OpenXRState.h"

namespace ugevr::d3d12 {
namespace {
constexpr int32_t absent = INT32_MIN;
struct Source final : openxr::D3D12StereoSource {
    openxr::D3D12Eyes eyes;
    openxr::D3D12Eyes Render(const openxr::Frame&, const std::array<XrView, 2>&) noexcept override {
        return eyes;
    }
};
}

bool XRState::Prepare(XRStep next, const openxr::Frame* frame, const Texture* eyes) noexcept {
    const auto& f = report.frame;
    switch (next) {
    case XRStep::Start:
        if (report.phase != XRPhase::Idle) return false;
        report.failure = report.release = report.end = report.destroyColor = report.destroySpace =
            report.destroySession = report.destroyInstance = absent;
        break;
    case XRStep::Predict:
        if ((report.phase != XRPhase::Waiting && report.phase != XRPhase::Ready) ||
            !frame || !frame->number || frame->number <= f.number || frame->generation != f.generation)
            return false;
        number = frame->number;
        break;
    case XRStep::Finish:
        if (report.phase != XRPhase::Predicted || !frame || frame->generation != f.generation ||
            frame->number != f.number || frame->displayTime != f.displayTime ||
            !eyes || !eyes[0].resource || !eyes[1].resource) return false;
        break;
    case XRStep::Fence:
        if (report.phase != XRPhase::Copying) return false;
        break;
    case XRStep::Stop:
        if (report.phase == XRPhase::Closed) return false;
        Close();
        break;
    default: return false;
    }
    step = next;
    return true;
}

void XRState::Stop() noexcept {
    Close();
    if (instance) {
        // A failed destroy can leave live dispatch. Never retry it or release its lease.
        if (report.destroyInstance != absent && report.destroyInstance != XR_SUCCESS) return;
        // Fence retirement can retry Signal even after a Unity reset.
        if (!host.access(host.context, sessionQueue.Get(), report.frame, nullptr)) return;
        if (report.outcome == openxr::Outcome::Predicted) {
            const auto skipped = instance->Finish(report.frame, nullptr);
            report.outcome = skipped.protocol.outcome;
            report.end = skipped.protocol.end.value_or(absent);
        }
        if (!instance->Stop()) return;
        report.failure = instance->Status().failure.value_or(static_cast<XrResult>(absent));
        if (auto* s = instance->Session()) {
            if (s->failure) report.failure = *s->failure;
            report.destroyColor = s->destroyColor.value_or(static_cast<XrResult>(absent));
            report.destroySpace = s->destroySpace.value_or(static_cast<XrResult>(absent));
            report.destroySession = s->destroySession.value_or(static_cast<XrResult>(absent));
        }
        report.destroyInstance = instance->Status().destroyInstance.value_or(static_cast<XrResult>(absent));
        if (report.destroyInstance != absent && report.destroyInstance != XR_SUCCESS) return;
        instance.reset();
    }
    sessionQueue.Reset();
    report.phase = XRPhase::Closed;
}

void XRState::Render(UnityAdapter* adapter, int id, const Stereo& pair, uint64_t& counter) noexcept {
    if (!thread) thread = GetCurrentThreadId();
    if (thread != GetCurrentThreadId()) return Close();
    if (report.phase == XRPhase::Closing) return Stop();
    auto valid = adapter ? adapter->Check(id, generation) : Result::InvalidBinding;
    if (valid != Result::Ready) {
        report.transfer = valid;
        return Stop();
    }
    auto* queue = adapter->Queue();
    const Texture eyes[]{pair.left, pair.right};
    if (!host.access(host.context, queue, report.frame, step == XRStep::Finish ? eyes : nullptr)) {
        report.transfer = Result::InvalidState;
        return Stop();
    }

    if (step == XRStep::Start) {
        try {
            sessionQueue = queue;
            instance.emplace(counter);
            if (!instance->Open(host.get, host.destroy) ||
                !instance->CreateSession(adapter->Device(), queue, DXGI_FORMAT_R8G8B8A8_UNORM))
                return Stop();
        } catch (const std::bad_alloc&) { return Stop(); }
        report.width = instance->Status().width;
        report.height = instance->Status().height;
        report.phase = XRPhase::Waiting;
    }
    if (step == XRStep::Start || step == XRStep::Predict) {
        // Never predict across an unobserved LOCAL change or loss event.
        unsigned budget = 16;
        while (budget && instance->Poll()) --budget;
        if (!budget) return;
        const auto* session = instance->Session();
        if (session->stopped || session->draining ||
            (report.frame.generation && report.frame.generation != session->generation)) return Stop();
        if (!session->generation) return;
        report.frame.generation = session->generation;
        report.phase = XRPhase::Ready;
        if (step == XRStep::Start) return;
        std::array<XrView, 2> views{};
        auto p = instance->Predict(session->generation, number, views);
        report.frame = p.frame;
        report.outcome = p.outcome;
        report.release = absent;
        report.end = p.end.value_or(absent);
        report.transfer = Result::Ready;
        for (int i = 0; i < 2; ++i) report.views[i] = {views[i].pose, views[i].fov};
        if (p.teardownRequired) return Stop();
        if (p.outcome == openxr::Outcome::Predicted) report.phase = XRPhase::Predicted;
    } else if (step == XRStep::Finish) {
        Source source;
        source.eyes = {queue, pair.left, pair.right};
        auto result = instance->Finish(report.frame, &source);
        report.outcome = result.protocol.outcome;
        report.release = result.protocol.release.value_or(absent);
        report.end = result.protocol.end.value_or(absent);
        report.transfer = result.transfer.value_or(Result::Ready);
        if (result.protocol.teardownRequired) return Stop();
        report.phase = report.transfer == Result::Queued ? XRPhase::Copying : XRPhase::Ready;
    } else {
        report.transfer = instance->Fence();
        if (report.transfer == Result::Complete) report.phase = XRPhase::Ready;
        else if (report.transfer != Result::Pending) Stop();
    }
}
}
