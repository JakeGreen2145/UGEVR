#include "OpenXRFrame.h"

namespace ugevr::openxr {
namespace {
// Core XrResult values. Keep raw errors distinct from the OpenVR bridge ABI.
constexpr int32_t Success = 0, TimeoutExpired = 1, LossPending = 3, FrameDiscarded = 9;
constexpr int32_t InvalidHandle = -12, InstanceLost = -13, SessionNotRunning = -16, SessionLost = -17;
constexpr int64_t ImageWaitNs = 1'000'000;

bool SessionUnavailable(int32_t result) noexcept {
    return result == InvalidHandle || result == InstanceLost ||
           result == SessionNotRunning || result == SessionLost;
}
}

// Preserve the first refusal while allowing a later cleanup failure to
// require an instance restart. A successful retry balances a timed-out wait.
FrameFailure Report::Failure() const noexcept {
    FrameFailure failure;
    auto observe = [&](const char* call, std::optional<int32_t> result) {
        if (!result || *result == Success) return;
        if (*result == InstanceLost) failure.instanceLost = true;
        if (!failure.result) {
            failure.result = result;
            failure.call = call;
        }
    };
    auto image = [&](const char* acquireCall, const char* waitCall, const auto& chain) {
        observe(acquireCall, chain.acquire);
        if (chain.imageWait != TimeoutExpired || chain.retry != Success) observe(waitCall, chain.imageWait);
        observe(waitCall, chain.retry);
    };
    observe("xrWaitFrame", wait);
    if (begin != FrameDiscarded) observe("xrBeginFrame", begin);
    observe("xrLocateViews", locate);
    image("xrAcquireSwapchainImage", "xrWaitSwapchainImage", *this);
    image("xrAcquireSwapchainImage(depth)", "xrWaitSwapchainImage(depth)", depth);
    image("xrAcquireSwapchainImage(motion)", "xrWaitSwapchainImage(motion)", motion);
    image("xrAcquireSwapchainImage(warp depth)", "xrWaitSwapchainImage(warp depth)", warpDepth);
    observe("xrReleaseSwapchainImage(warp depth)", warpDepth.release);
    observe("xrReleaseSwapchainImage(motion)", motion.release);
    observe("xrReleaseSwapchainImage(depth)", depth.release);
    observe("xrReleaseSwapchainImage", release);
    observe("xrEndFrame", end);
    return failure;
}

Report FrameLoop::FailPrediction(const Frame& frame, int32_t result) noexcept {
    // A qualified loss still owes an empty end. A dead session forbids it.
    Report report{frame};
    if (SessionUnavailable(result)) {
        if (pending) report = *pending;
        Abandon();
        report.outcome = Outcome::LossPending;
    } else {
        report = Finish(frame, false);
        if (result == LossPending) report.outcome = Outcome::LossPending;
        stopped = true;
    }
    report.teardownRequired = true;
    return report;
}

Report FrameLoop::Run(uint64_t generation, uint64_t number) noexcept {
    auto report = Predict(generation, number);
    return report.outcome == Outcome::Predicted ? Finish(report.frame, true) : report;
}

void FrameLoop::Stop() noexcept {
    stopped = true;
    if (pending) Finish(pending->frame, false);
}

Report FrameLoop::Predict(uint64_t generation, uint64_t number) noexcept {
    Report report{};
    report.frame = {generation, number, 0};
    if (stopped || !generationId) return report;
    if (pending || generation != generationId || number <= lastFrame) {
        report.outcome = Outcome::Stale;
        return report;
    }
    lastFrame = number;

    auto retire = [&] {
        stopped = true;
        report.teardownRequired = true;
    };
    bool shouldRender = false;
    report.wait = runtime.WaitFrame(report.frame.displayTime, shouldRender);
    if (*report.wait < 0) {
        report.outcome = Outcome::WaitFailed;
        retire();
        return report;
    }
    report.begin = runtime.BeginFrame();
    if (*report.begin < 0) {
        report.outcome = Outcome::BeginFailed;
        retire();
        return report;
    }

    // Qualified successes still create obligations. Preserve the first refusal
    // even if release or end subsequently fails.
    bool canEnd = true;
    auto fail = [&](Outcome reason, int32_t result) {
        canEnd = !SessionUnavailable(result);
        retire();
        return reason;
    };
    auto render = [&]() -> Outcome {
        if (*report.wait == LossPending || *report.begin == LossPending)
            return fail(Outcome::LossPending, LossPending);
        if (*report.begin != Success && *report.begin != FrameDiscarded)
            return fail(Outcome::BeginFailed, *report.begin);
        if (!shouldRender) return Outcome::Skipped;

        bool valid = false;
        report.locate = runtime.LocateStereo(report.frame, valid);
        if (*report.locate == LossPending) return fail(Outcome::LossPending, LossPending);
        if (*report.locate != Success) return fail(Outcome::ViewsUnavailable, *report.locate);
        if (!valid) return Outcome::ViewsUnavailable;

        return Outcome::Predicted;
    };
    report.outcome = render();
    if (report.outcome != Outcome::Predicted) return End(report, canEnd);
    pending = report;
    return report;
}

Report FrameLoop::Finish(const Frame& frame, bool submit) noexcept {
    if (!pending || pending->frame.generation != frame.generation ||
        pending->frame.number != frame.number || pending->frame.displayTime != frame.displayTime)
        return {frame, Outcome::Stale};
    auto report = *pending;
    pending.reset();
    bool canEnd = true;
    auto retire = [&] {
        stopped = true;
        report.teardownRequired = true;
    };
    auto fail = [&](Outcome reason, int32_t result) {
        canEnd = !SessionUnavailable(result);
        retire();
        return reason;
    };
    auto waitForImage = [&](ImageAdapter& chain, auto& image, uint32_t& index) {
        image.acquire = chain.Acquire(index);
        if (*image.acquire < 0) return fail(Outcome::AcquireFailed, *image.acquire);
        image.imageOutstanding = true;

        // Retry a timeout on the same acquisition for cleanup only.
        image.imageWait = chain.WaitImage(ImageWaitNs);
        int32_t waited = *image.imageWait;
        if (waited == TimeoutExpired) {
            image.retry = chain.WaitImage(ImageWaitNs);
            waited = *image.retry;
        }
        Outcome result = Outcome::Submitted;
        if (*image.acquire == LossPending) result = Outcome::LossPending;
        else if (image.retry) result = Outcome::Timeout;
        else if (waited == LossPending) result = Outcome::LossPending;
        if (waited != Success && waited != LossPending)
            return fail(result == Outcome::Submitted ? Outcome::ImageWaitFailed : result, waited);
        if (result == Outcome::LossPending || waited == LossPending) retire();
        return result;
    };
    auto release = [&](ImageAdapter& chain, auto& image) {
        const auto waited = image.retry ? image.retry : image.imageWait;
        if (!canEnd || !waited || (*waited != Success && *waited != LossPending)) return;
        image.release = chain.Release();
        image.imageOutstanding = *image.release < 0;
        if (*image.release != Success) {
            if (report.outcome == Outcome::Submitted)
                report.outcome = *image.release == LossPending ? Outcome::LossPending : Outcome::ReleaseFailed;
            fail(report.outcome, *image.release);
        }
    };

    if (!submit) report.outcome = Outcome::Skipped;
    else {
        uint32_t index = 0, depthIndex = 0;
        report.outcome = waitForImage(runtime, report, index);
        auto depth = runtime.Depth();
        if (depth && report.outcome == Outcome::Submitted)
            report.outcome = waitForImage(*depth, report.depth, depthIndex);
        if (report.outcome == Outcome::Submitted && !runtime.WriteStereo(report.frame, index))
            report.outcome = Outcome::WriteFailed;
        auto* motion = runtime.Motion();
        auto* warpDepth = runtime.WarpDepth();
        if (motion && warpDepth && report.outcome == Outcome::Submitted) {
            uint32_t unused = 0;
            report.outcome = waitForImage(*motion, report.motion, unused);
            if (report.outcome == Outcome::Submitted)
                report.outcome = waitForImage(*warpDepth, report.warpDepth, unused);
            if (report.outcome == Outcome::Submitted) runtime.WriteWarp();
            release(*warpDepth, report.warpDepth);
            release(*motion, report.motion);
        }
        if (depth) release(*depth, report.depth);
        release(runtime, report);
    }
    return End(report, canEnd);
}

Report FrameLoop::End(Report report, bool canEnd) noexcept {
    if (canEnd) {
        report.end = runtime.EndFrame(report.frame, report.outcome == Outcome::Submitted);
        if (*report.end != Success) {
            stopped = true;
            report.teardownRequired = true;
            if (report.outcome == Outcome::Submitted || report.outcome == Outcome::Skipped)
                report.outcome = *report.end == LossPending ? Outcome::LossPending : Outcome::EndFailed;
        }
    }
    return report;
}
}
