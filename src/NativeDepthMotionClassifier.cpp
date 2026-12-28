#include "NativeDepthMotionClassifier.h"
#include <algorithm>
#include <cmath>

namespace ugevr::depth {

DepthMotionClassifier::DepthMotionClassifier(const ClassifierConfig& config) noexcept
    : config_(config) {}

void DepthMotionClassifier::Configure(const ClassifierConfig& config) noexcept {
    config_ = config;
    if (inFrame_) {
        auto* candidate = hasBoundDsv_ ? FindOrAddDepth(boundDsv_) : nullptr;
        boundDepthIndex_ = candidate ? static_cast<int32_t>(candidate - depthCandidates_.data()) : kInvalidCandidateIndex;
        boundMotionCandidateIndices_.fill(kUnresolvedCandidateIndex);
    }
}

void DepthMotionClassifier::ResetHistory() noexcept {
    previousWinningDepth_[0] = 0;
    previousWinningDepth_[1] = 0;
    previousWinningMotion_[0] = 0;
    previousWinningMotion_[1] = 0;
    lastResult_[0] = {};
    lastResult_[1] = {};
}

void DepthMotionClassifier::BeginFrame(uint64_t frameNumber, uint32_t eyeIndex) noexcept {
    currentFrame_ = frameNumber;
    currentEye_ = eyeIndex & 1u;
    inFrame_ = true;
    depthCount_ = 0;
    motionCount_ = 0;
    boundRtvCount_ = 0;
    boundMotionRtvCount_ = 0;
    boundDsv_ = {};
    boundDepthIndex_ = kInvalidCandidateIndex;
    hasBoundDsv_ = false;
    currentDepthFunc_ = DepthCompareOp::Unknown;
}

DepthMotionClassifier::DepthCandidate* DepthMotionClassifier::FindOrAddDepth(const TargetMetrics& target) noexcept {
    if (!target.resourceId) return nullptr;
    const auto format = static_cast<DXGI_FORMAT>(target.dxgiFormat);
    const auto precision = ClassifyDepthFormat(format);
    if (precision == DepthPrecision::Unknown) return nullptr;
    if (target.arraySize > 1 && (!config_.allowSinglePassStereoArray || target.arraySize != 2))
        return nullptr;

    for (size_t i = 0; i < depthCount_; ++i) {
        if (depthCandidates_[i].target.resourceId == target.resourceId) {
            depthCandidates_[i].target = target;
            return &depthCandidates_[i];
        }
    }
    if (depthCount_ >= kMaxDepthCandidates) return nullptr;

    auto& slot = depthCandidates_[depthCount_++];
    slot = {};
    slot.target = target;
    slot.precision = precision;
    return &slot;
}

const DepthMotionClassifier::DepthCandidate* DepthMotionClassifier::FindDepth(uint64_t resourceId) const noexcept {
    if (!resourceId) return nullptr;
    for (size_t i = 0; i < depthCount_; ++i) {
        if (depthCandidates_[i].target.resourceId == resourceId) return &depthCandidates_[i];
    }
    return nullptr;
}

DepthMotionClassifier::MotionCandidate* DepthMotionClassifier::FindOrAddMotion(const TargetMetrics& target) noexcept {
    if (!target.resourceId) return nullptr;
    const auto format = static_cast<DXGI_FORMAT>(target.dxgiFormat);
    if (!IsMotionVectorFormat(format)) return nullptr;
    if (target.arraySize > 1 && (!config_.allowSinglePassStereoArray || target.arraySize != 2))
        return nullptr;

    for (size_t i = 0; i < motionCount_; ++i) {
        if (motionCandidates_[i].target.resourceId == target.resourceId) {
            motionCandidates_[i].target = target;
            return &motionCandidates_[i];
        }
    }
    if (motionCount_ >= kMaxMotionCandidates) return nullptr;

    auto& slot = motionCandidates_[motionCount_++];
    slot = {};
    slot.target = target;
    slot.dedicatedTwoChannel = IsDedicatedTwoChannelMotionFormat(format);
    return &slot;
}

void DepthMotionClassifier::OnClearDepth(const TargetMetrics& depthTarget, float clearDepth) noexcept {
    if (!inFrame_) return;
    auto* candidate = FindOrAddDepth(depthTarget);
    if (!candidate) return;
    candidate->clearCount++;
    candidate->lastClearDepth = clearDepth;
    candidate->RecordClear(clearDepth);
}

void DepthMotionClassifier::OnBindTargets(
    const TargetMetrics* rtvs,
    uint32_t rtvCount,
    const TargetMetrics* dsv,
    uint32_t /*viewportWidth*/,
    uint32_t /*viewportHeight*/) noexcept {
    if (!inFrame_) return;

    boundRtvCount_ = std::min<uint32_t>(rtvCount, static_cast<uint32_t>(kMaxBoundRtvs));
    boundMotionRtvCount_ = 0;
    for (uint32_t i = 0; i < boundRtvCount_; ++i) {
        boundRtvs_[i] = rtvs ? rtvs[i] : TargetMetrics{};
        if (boundRtvs_[i].resourceId && IsMotionVectorFormat(static_cast<DXGI_FORMAT>(boundRtvs_[i].dxgiFormat))) {
            boundMotionRtvIndices_[boundMotionRtvCount_] = static_cast<uint8_t>(i);
            boundMotionCandidateIndices_[boundMotionRtvCount_] = kUnresolvedCandidateIndex;
            ++boundMotionRtvCount_;
        }
    }
    if (dsv && dsv->resourceId) {
        boundDsv_ = *dsv;
        hasBoundDsv_ = true;
        auto* candidate = FindOrAddDepth(*dsv);
        boundDepthIndex_ = candidate ? static_cast<int32_t>(candidate - depthCandidates_.data()) : kInvalidCandidateIndex;
    } else {
        boundDsv_ = {};
        boundDepthIndex_ = kInvalidCandidateIndex;
        hasBoundDsv_ = false;
    }
}

void DepthMotionClassifier::OnDepthFunc(DepthCompareOp op) noexcept {
    if (!inFrame_) return;
    currentDepthFunc_ = op;
}

void DepthMotionClassifier::OnDraw(uint32_t vertexOrIndexCount, uint32_t instanceCount) noexcept {
    if (!inFrame_ || vertexOrIndexCount == 0 || instanceCount == 0) return;

    const bool fullscreen = IsFullscreenDraw(vertexOrIndexCount, instanceCount);

    if (boundDepthIndex_ >= 0 && static_cast<size_t>(boundDepthIndex_) < depthCount_) {
        auto* depth = &depthCandidates_[static_cast<size_t>(boundDepthIndex_)];
        depth->RecordDraw(fullscreen, boundRtvCount_);
        if (currentDepthFunc_ == DepthCompareOp::Greater ||
            currentDepthFunc_ == DepthCompareOp::GreaterEqual) {
            depth->reverseVotes++;
        } else if (currentDepthFunc_ == DepthCompareOp::Less ||
                   currentDepthFunc_ == DepthCompareOp::LessEqual) {
            depth->forwardVotes++;
        }
    }

    for (uint32_t m = 0; m < boundMotionRtvCount_; ++m) {
        int32_t candidateIndex = boundMotionCandidateIndices_[m];
        if (candidateIndex == kUnresolvedCandidateIndex) {
            auto* resolved = FindOrAddMotion(boundRtvs_[boundMotionRtvIndices_[m]]);
            candidateIndex = resolved ? static_cast<int32_t>(resolved - motionCandidates_.data()) : kInvalidCandidateIndex;
            boundMotionCandidateIndices_[m] = candidateIndex;
        }
        if (candidateIndex < 0 || static_cast<size_t>(candidateIndex) >= motionCount_) continue;
        auto* motion = &motionCandidates_[static_cast<size_t>(candidateIndex)];
        motion->RecordDraw(fullscreen, boundRtvCount_, boundDsv_.resourceId);
    }
}

bool DepthMotionClassifier::ShouldSnapshotDepthBeforeClear(uint64_t depthResourceId) const noexcept {
    if (!inFrame_ || !depthResourceId) return false;
    const auto* candidate = FindDepth(depthResourceId);
    if (!candidate) return false;
    if (candidate->sceneDraws < config_.minSceneDrawCalls) return false;
    if (IsLikelyShadowMap(config_, candidate->target, candidate->colorBoundDraws)) return false;
    if (config_.expectedWidth > 0 && config_.expectedHeight > 0 &&
        !MatchesEye(config_, candidate->target)) {
        return false;
    }
    return true;
}

CapturePassKind DepthMotionClassifier::ClassifyCurrentPass() const noexcept {
    if (!inFrame_) return CapturePassKind::Unknown;

    if (!hasBoundDsv_) {
        if (boundRtvCount_ == 1 && IsDedicatedTwoChannelMotionFormat(static_cast<DXGI_FORMAT>(boundRtvs_[0].dxgiFormat))) {
            return CapturePassKind::MotionVector;
        }
        return boundRtvCount_ > 0 ? CapturePassKind::PostProcess : CapturePassKind::Unknown;
    }

    if (IsLikelyShadowMap(config_, boundDsv_, boundRtvCount_)) {
        return CapturePassKind::ShadowMap;
    }

    if (boundRtvCount_ == 1 && IsDedicatedTwoChannelMotionFormat(static_cast<DXGI_FORMAT>(boundRtvs_[0].dxgiFormat))) {
        return CapturePassKind::MotionVector;
    }

    const auto* depth = (boundDepthIndex_ >= 0 && static_cast<size_t>(boundDepthIndex_) < depthCount_)
        ? &depthCandidates_[static_cast<size_t>(boundDepthIndex_)]
        : nullptr;
    if (depth && depth->clearCount >= 2 && depth->sceneDraws >= config_.minSceneDrawCalls &&
        boundRtvCount_ == 1) {
        // A second clear on the eye depth buffer after opaque geometry is typically a UI/overlay pass.
        return CapturePassKind::UiOverlay;
    }

    if (MatchesEye(config_, boundDsv_)) {
        return CapturePassKind::SceneOpaque;
    }

    return CapturePassKind::Unknown;
}

DepthConvention DepthMotionClassifier::ResolveConvention(const DepthCandidate& c) const noexcept {
    if (c.reverseVotes > c.forwardVotes) return DepthConvention::ReversedOneToZero;
    if (c.forwardVotes > c.reverseVotes) return DepthConvention::ForwardZeroToOne;
    if (c.clearCount) {
        if (c.lastClearDepth <= 0.01f) return DepthConvention::ReversedOneToZero;
        if (c.lastClearDepth >= 0.99f) return DepthConvention::ForwardZeroToOne;
    }
    return DepthConvention::Unknown;
}

FrameClassificationResult DepthMotionClassifier::EndFrame() noexcept {
    FrameClassificationResult result{};
    result.frameNumber = currentFrame_;
    result.eyeIndex = currentEye_;
    result.observedDepthCandidates = static_cast<uint32_t>(depthCount_);
    result.observedMotionCandidates = static_cast<uint32_t>(motionCount_);

    const auto* bestDepth = BestCandidate(depthCandidates_, depthCount_, [&](const DepthCandidate& c) {
        const bool previous = c.target.resourceId == previousWinningDepth_[currentEye_];
        return ScoreDepth(config_, c.target, c, previous, c.precision);
    }, &result.depth.score);

    uint64_t winningDepthId = 0;
    if (bestDepth) {
        winningDepthId = bestDepth->target.resourceId;
        result.depth.target = bestDepth->target;
        result.depth.precision = bestDepth->precision;
        result.depth.calibration.nearMeters = config_.defaultNearMeters;
        result.depth.calibration.farMeters = config_.defaultFarMeters;
        result.depth.calibration.worldScale = 1.0f;
        result.depth.calibration.convention = ResolveConvention(*bestDepth);
        result.depth.calibration.infiniteFar = 0;
        result.depth.sceneDrawCalls = bestDepth->sceneDraws;
        result.depth.clearCount = bestDepth->clearCount;
        result.depth.lastClearDepth = bestDepth->lastClearDepth;
        result.depth.valid = 1;
        previousWinningDepth_[currentEye_] = winningDepthId;
    }

    const auto* bestMotion = BestCandidate(motionCandidates_, motionCount_, [&](const MotionCandidate& c) {
        // Ignore tiny intermediate targets even when an eye size was not supplied.
        if (c.target.width < config_.minSceneDimension / 2u ||
            c.target.height < config_.minSceneDimension / 2u) return 0u;
        const bool previous = c.target.resourceId == previousWinningMotion_[currentEye_];
        return ScoreMotion(config_, c.target, c, winningDepthId, previous, c.draws - c.fullscreenDraws);
    }, &result.motionVectors.score);

    if (bestMotion) {
        result.motionVectors.target = bestMotion->target;
        result.motionVectors.encoding = DefaultMotionVectorEncoding(
            static_cast<DXGI_FORMAT>(bestMotion->target.dxgiFormat));
        result.motionVectors.drawCalls = bestMotion->draws;
        result.motionVectors.pairedDepthResourceId = bestMotion->pairedDepthCookie;
        result.motionVectors.scaleX = 1.0f;
        result.motionVectors.scaleY = 1.0f;
        result.motionVectors.valid = 1;
        previousWinningMotion_[currentEye_] = bestMotion->target.resourceId;
    }

    inFrame_ = false;
    boundDepthIndex_ = kInvalidCandidateIndex;
    boundMotionRtvCount_ = 0;
    lastResult_[currentEye_] = result;
    return result;
}

const FrameClassificationResult& DepthMotionClassifier::LastResult(uint32_t eyeIndex) const noexcept {
    return lastResult_[eyeIndex & 1u];
}

} // namespace ugevr::depth
