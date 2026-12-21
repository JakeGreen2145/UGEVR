#pragma once

#include "NativeDepthMotionContract.h"
#include <array>
#include <cstdint>

namespace ugevr::depth {

struct ClassifierConfig {
    uint32_t expectedWidth = 0;
    uint32_t expectedHeight = 0;
    uint32_t minSceneDimension = 128;
    uint32_t minSceneDrawCalls = 2;
    bool allowSinglePassStereoArray = true;
    bool allowHalfResMotionVectors = true;
    float defaultNearMeters = 0.1f;
    float defaultFarMeters = 1000.0f;
};

struct FrameClassificationResult {
    uint64_t frameNumber = 0;
    uint32_t eyeIndex = 0;
    DepthCaptureDescriptor depth{};
    MotionVectorCaptureDescriptor motionVectors{};
    uint32_t observedDepthCandidates = 0;
    uint32_t observedMotionCandidates = 0;
};

// Pipeline-agnostic (Built-in, URP, HDRP, Custom SRP) target classifier.
// Zero heap allocations in the hot draw/bind path.
class DepthMotionClassifier final {
public:
    static constexpr size_t kMaxDepthCandidates = 32;
    static constexpr size_t kMaxMotionCandidates = 32;
    static constexpr size_t kMaxBoundRtvs = 8;

    explicit DepthMotionClassifier(const ClassifierConfig& config = {}) noexcept;

    void Configure(const ClassifierConfig& config) noexcept;
    void ResetHistory() noexcept;

    void BeginFrame(uint64_t frameNumber, uint32_t eyeIndex = 0) noexcept;
    void OnClearDepth(const TargetMetrics& depthTarget, float clearDepth) noexcept;
    void OnBindTargets(
        const TargetMetrics* rtvs,
        uint32_t rtvCount,
        const TargetMetrics* dsv,
        uint32_t viewportWidth,
        uint32_t viewportHeight) noexcept;
    void OnDepthFunc(DepthCompareOp op) noexcept;
    void OnDraw(uint32_t vertexOrIndexCount, uint32_t instanceCount = 1) noexcept;

    // Returns true if clearing or unbinding `depthResourceId` right now would
    // overwrite a high-confidence scene depth buffer that has already accumulated
    // opaque scene geometry this frame (e.g., before a UI overlay clear).
    [[nodiscard]] bool ShouldSnapshotDepthBeforeClear(uint64_t depthResourceId) const noexcept;

    // Classifies the currently bound pass (used both for capture timing and
    // Post-V1 ETFR/VRS #786 scene-pass vs UI-overlay shading-rate gating).
    [[nodiscard]] CapturePassKind ClassifyCurrentPass() const noexcept;

    [[nodiscard]] FrameClassificationResult EndFrame() noexcept;
    [[nodiscard]] const FrameClassificationResult& LastResult(uint32_t eyeIndex = 0) const noexcept;

private:
    struct DepthCandidate {
        TargetMetrics target{};
        DepthPrecision precision = DepthPrecision::Unknown;
        uint32_t sceneDrawCalls = 0;
        uint32_t totalDrawCalls = 0;
        uint32_t colorBoundDrawCalls = 0;
        uint32_t depthOnlyDrawCalls = 0;
        uint32_t clearCount = 0;
        float lastClearDepth = 0.0f;
        bool hasClear = false;
        uint32_t reverseVotes = 0;
        uint32_t forwardVotes = 0;
        uint32_t maxViewportWidth = 0;
        uint32_t maxViewportHeight = 0;
    };

    struct MotionCandidate {
        TargetMetrics target{};
        uint32_t drawCalls = 0;
        uint32_t fullscreenPasses = 0;
        uint32_t objectPasses = 0;
        uint32_t singleRtvPasses = 0;
        uint32_t mrtPasses = 0;
        uint64_t pairedDepthResourceId = 0;
        bool boundWithDepth = false;
        bool dedicatedTwoChannel = false;
    };

    DepthCandidate* FindOrAddDepth(const TargetMetrics& target) noexcept;
    const DepthCandidate* FindDepth(uint64_t resourceId) const noexcept;
    MotionCandidate* FindOrAddMotion(const TargetMetrics& target) noexcept;

    bool MatchesEyeResolution(uint32_t w, uint32_t h) const noexcept;
    bool MatchesHalfEyeResolution(uint32_t w, uint32_t h) const noexcept;
    bool IsLikelyShadowMap(const TargetMetrics& dsv, uint32_t rtvCount) const noexcept;
    uint32_t ScoreDepth(const DepthCandidate& c) const noexcept;
    uint32_t ScoreMotion(const MotionCandidate& c, uint64_t winningDepthId) const noexcept;
    DepthConvention ResolveConvention(const DepthCandidate& c) const noexcept;

    ClassifierConfig config_{};
    uint64_t currentFrame_ = 0;
    uint32_t currentEye_ = 0;
    bool inFrame_ = false;

    std::array<DepthCandidate, kMaxDepthCandidates> depthCandidates_{};
    size_t depthCount_ = 0;
    std::array<MotionCandidate, kMaxMotionCandidates> motionCandidates_{};
    size_t motionCount_ = 0;

    static constexpr int32_t kInvalidCandidateIndex = -1;
    static constexpr int32_t kUnresolvedCandidateIndex = -2;

    std::array<TargetMetrics, kMaxBoundRtvs> boundRtvs_{};
    uint32_t boundRtvCount_ = 0;
    std::array<uint8_t, kMaxBoundRtvs> boundMotionRtvIndices_{};
    std::array<int32_t, kMaxBoundRtvs> boundMotionCandidateIndices_{};
    uint32_t boundMotionRtvCount_ = 0;
    TargetMetrics boundDsv_{};
    int32_t boundDepthIndex_ = kInvalidCandidateIndex;
    bool hasBoundDsv_ = false;
    uint32_t boundViewportW_ = 0;
    uint32_t boundViewportH_ = 0;
    DepthCompareOp currentDepthFunc_ = DepthCompareOp::Unknown;

    uint64_t previousWinningDepth_[2]{0, 0};
    uint64_t previousWinningMotion_[2]{0, 0};
    FrameClassificationResult lastResult_[2]{};
};

} // namespace ugevr::depth
