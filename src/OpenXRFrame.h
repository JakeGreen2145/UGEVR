#pragma once
#include <cstdint>
#include <optional>

namespace ugevr::openxr {

struct Frame {
    uint64_t generation;
    uint64_t number;
    int64_t displayTime; // Predicted XrTime, shared by view location and composition.
};

// Serialized calls on the session owner. Return original XrResult values.
// Each swapchain image contains both eyes. Depth has its own acquire index and wait.
struct ImageAdapter {
    virtual ~ImageAdapter() = default;
    virtual int32_t Acquire(uint32_t& index) noexcept = 0;
    virtual int32_t WaitImage(int64_t timeoutNs) noexcept = 0;
    virtual int32_t Release() noexcept = 0;
};

struct Adapter : ImageAdapter {
    virtual int32_t WaitFrame(int64_t& displayTime, bool& shouldRender) noexcept = 0;
    virtual int32_t BeginFrame() noexcept = 0;
    virtual int32_t LocateStereo(const Frame&, bool& valid) noexcept = 0;
    virtual ImageAdapter* Depth() noexcept { return nullptr; }
    // Only request the two optional images after a qualified stereo write.
    virtual ImageAdapter* Motion() noexcept { return nullptr; }
    virtual ImageAdapter* WarpDepth() noexcept { return nullptr; }
    virtual void WriteWarp() noexcept {}
    virtual bool WriteStereo(const Frame&, uint32_t index) noexcept = 0;
    virtual int32_t EndFrame(const Frame&, bool includeProjection) noexcept = 0;
};

enum class Outcome {
    Inactive, Stale, WaitFailed, BeginFailed, Skipped, ViewsUnavailable,
    AcquireFailed, ImageWaitFailed, Timeout, WriteFailed, ReleaseFailed,
    EndFailed, LossPending, Submitted, Predicted
};

struct FrameFailure {
    const char* call = nullptr;
    std::optional<int32_t> result;
    bool instanceLost = false;
};

struct Report {
    Frame frame;
    Outcome outcome = Outcome::Inactive;
    std::optional<int32_t> wait, begin, locate, acquire, imageWait, retry, release, end;
    bool imageOutstanding = false;
    bool teardownRequired = false;
    struct DepthReport {
        std::optional<int32_t> acquire, imageWait, retry, release;
        bool imageOutstanding = false;
    } depth, motion, warpDepth;

    FrameFailure Failure() const noexcept;
};

// One instance per running session generation, after a successful xrBeginSession.
class FrameLoop final {
public:
    FrameLoop(Adapter& adapter, uint64_t generation) noexcept
        : runtime(adapter), generationId(generation) {}
    FrameLoop(const FrameLoop&) = delete;
    FrameLoop& operator=(const FrameLoop&) = delete;
    void Stop() noexcept;
    // The runtime invalidated this session after prediction. No frame call is legal.
    void Abandon() noexcept { stopped = true; pending.reset(); }
    // Retag only between balanced frames. Keep lastFrame monotonic across a space reset.
    bool AdvanceGeneration(uint64_t next) noexcept {
        if (stopped || pending || next <= generationId) return false;
        generationId = next;
        return true;
    }
    Report Predict(uint64_t generation, uint64_t number) noexcept;
    Report Finish(const Frame&, bool render) noexcept;
    Report FailPrediction(const Frame&, int32_t result) noexcept;
    Report Run(uint64_t generation, uint64_t number) noexcept;
private:
    Report End(Report, bool canEnd) noexcept;
    std::optional<Report> pending;
    Adapter& runtime;
    uint64_t generationId;
    uint64_t lastFrame = 0;
    bool stopped = false;
};

}
