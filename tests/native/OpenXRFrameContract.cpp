#include "../../src/OpenXRFrame.h"
#include <cstdio>
#include <cstdlib>
#include <string>

using namespace ugevr::openxr;

#define CHECK(expr) do { if (!(expr)) { \
    std::fprintf(stderr, "line %d failed: %s\n", __LINE__, #expr); std::exit(1); \
} } while (false)

struct Script final : Adapter {
    std::string calls;
    int32_t wait{}, begin{}, locate{}, acquire{}, first{}, second{}, release{}, end{};
    bool render = true, valid = true, write = true;
    unsigned waits = 0;
    uint64_t expectedFrame = 1;
    void CheckFrame(const Frame& frame) const {
        CHECK(frame.generation == 7 && frame.number == expectedFrame);
        CHECK(frame.displayTime == 9000000000LL + static_cast<int64_t>(expectedFrame));
    }
    int32_t WaitFrame(int64_t& time, bool& shouldRender) noexcept override {
        calls += "wait ";
        time = 9000000000LL + static_cast<int64_t>(expectedFrame);
        shouldRender = render;
        return wait;
    }
    int32_t BeginFrame() noexcept override { calls += "begin "; return begin; }
    int32_t LocateStereo(const Frame& frame, bool& good) noexcept override {
        CheckFrame(frame);
        calls += "locate ";
        good = valid;
        return locate;
    }
    int32_t Acquire(uint32_t& index) noexcept override {
        calls += "acquire ";
        index = 13;
        waits = 0;
        return acquire;
    }
    int32_t WaitImage(int64_t timeout) noexcept override {
        CHECK(timeout > 0 && timeout <= 1000000 && waits < 2);
        calls += "image ";
        return waits++ == 0 ? first : second;
    }
    bool WriteStereo(const Frame& frame, uint32_t index) noexcept override {
        CheckFrame(frame);
        CHECK(index == 13);
        calls += "write ";
        return write;
    }
    int32_t Release() noexcept override { calls += "release "; return release; }
    int32_t EndFrame(const Frame& frame, bool projection) noexcept override {
        CheckFrame(frame);
        calls += projection ? "projection" : "empty";
        return end;
    }
};

static void CheckFault(Script& s, Outcome outcome, const char* trace, bool outstanding = false) {
    FrameLoop loop(s, 7);
    auto r = loop.Run(7, 1);
    CHECK(r.outcome == outcome && r.teardownRequired && r.imageOutstanding == outstanding);
    CHECK(loop.Run(7, 2).outcome == Outcome::Inactive);
    CHECK(s.calls == trace);
}

int main() {
    const char* complete = "wait begin locate acquire image write release projection";
    Script s;
    FrameLoop loop(s, 7);
    CHECK(loop.Run(6, 1).outcome == Outcome::Stale);
    CHECK(loop.Run(8, 1).outcome == Outcome::Stale);
    CHECK(loop.Run(7, 0).outcome == Outcome::Stale);
    CHECK(s.calls.empty());
    CHECK(loop.Run(7, 1).outcome == Outcome::Submitted);
    CHECK(loop.Run(7, 1).outcome == Outcome::Stale);
    CHECK(s.calls == complete);

    s.calls.clear();
    s.expectedFrame = 2;
    s.render = false;
    CHECK(loop.Run(7, 2).outcome == Outcome::Skipped);
    CHECK(s.calls == "wait begin empty");
    s.calls.clear();
    s.expectedFrame = 3;
    s.render = true;
    s.valid = false;
    CHECK(loop.Run(7, 3).outcome == Outcome::ViewsUnavailable);
    CHECK(s.calls == "wait begin locate empty");

    s.calls.clear();
    s.expectedFrame = 4;
    s.valid = true;
    s.first = 1;
    auto timeout = loop.Run(7, 4);
    CHECK(timeout.outcome == Outcome::Timeout && timeout.imageWait == 1 && timeout.retry == 0);
    CHECK(!timeout.teardownRequired && !timeout.imageOutstanding && !timeout.Failure().result);
    CHECK(s.calls == "wait begin locate acquire image image release empty");
    s.calls.clear();
    s.expectedFrame = 5;
    s.first = 0;
    s.begin = 9; // XR_FRAME_DISCARDED concerns the previous frame.
    CHECK(loop.Run(7, 5).outcome == Outcome::Submitted);
    loop.Stop();
    CHECK(loop.Run(7, 6).outcome == Outcome::Inactive && s.calls == complete);

    Script wait, begin, locate, acquire, image, exhausted, lost, pending, release, end;
    wait.wait = -2;
    CheckFault(wait, Outcome::WaitFailed, "wait ");
    begin.begin = -2;
    CheckFault(begin, Outcome::BeginFailed, "wait begin ");
    locate.locate = -2;
    CheckFault(locate, Outcome::ViewsUnavailable, "wait begin locate empty");
    acquire.acquire = -2;
    CheckFault(acquire, Outcome::AcquireFailed, "wait begin locate acquire empty");
    image.first = -2;
    CheckFault(image, Outcome::ImageWaitFailed, "wait begin locate acquire image empty", true);
    exhausted.first = exhausted.second = 1;
    CheckFault(exhausted, Outcome::Timeout, "wait begin locate acquire image image empty", true);
    lost.first = -17;
    CheckFault(lost, Outcome::ImageWaitFailed, "wait begin locate acquire image ", true);
    pending.first = 3;
    CheckFault(pending, Outcome::LossPending, "wait begin locate acquire image release empty");
    release.release = -2;
    CheckFault(release, Outcome::ReleaseFailed, "wait begin locate acquire image write release empty", true);
    end.end = -2;
    CheckFault(end, Outcome::EndFailed, complete);

    Script earlyLoss, acquiredLoss;
    earlyLoss.wait = 3;
    CheckFault(earlyLoss, Outcome::LossPending, "wait begin empty");
    acquiredLoss.acquire = 3;
    CheckFault(acquiredLoss, Outcome::LossPending, "wait begin locate acquire image release empty");

    Script cleanup;
    cleanup.write = false;
    cleanup.release = -2;
    cleanup.end = -37;
    auto failure = FrameLoop(cleanup, 7).Run(7, 1);
    CHECK(failure.outcome == Outcome::WriteFailed && failure.release == -2 && failure.end == -37);
    CHECK(failure.teardownRequired && failure.imageOutstanding);
    CHECK(cleanup.calls == "wait begin locate acquire image write release empty");
    // A later loss escalates recovery without hiding the first refusal.
    failure.end = -13;
    auto reason = failure.Failure();
    CHECK(reason.instanceLost && reason.result == -2 && std::string(reason.call) == "xrReleaseSwapchainImage");
    failure.depth.imageWait = 1;
    failure.depth.retry = 0;
    CHECK(failure.Failure().result == -2);
    failure.depth.release = -3;
    CHECK(failure.Failure().result == -3 && std::string(failure.Failure().call) == "xrReleaseSwapchainImage(depth)");

    for (int code : {-2, 3, -12, -13, -16, -17}) {
        Script input;
        FrameLoop predicted(input, 7);
        auto frame = predicted.Predict(7, 1);
        auto rejected = predicted.FailPrediction(frame.frame, code);
        predicted.Stop();
        CHECK(rejected.teardownRequired && predicted.Run(7, 2).outcome == Outcome::Inactive);
        CHECK(input.calls == (code == -2 || code == 3 ? "wait begin locate empty" : "wait begin locate "));
    }
    std::puts("OpenXR offline frame contract passed (scripted adapter).");
}
