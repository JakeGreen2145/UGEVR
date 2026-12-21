#include "NativeDepthMotionClassifier.h"
#include <algorithm>
#include <cmath>

namespace ugevr::depth {

namespace {

constexpr bool IsFullscreenQuadOrTriangle(uint32_t vertexOrIndexCount, uint32_t instanceCount) noexcept {
    return instanceCount <= 1 && (vertexOrIndexCount == 3 || vertexOrIndexCount == 4 || vertexOrIndexCount == 6);
}

constexpr bool IsSquarePowerOfTwo(uint32_t w, uint32_t h) noexcept {
    return w > 0 && w == h && (w & (w - 1)) == 0;
}

} // namespace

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
    boundViewportW_ = 0;
    boundViewportH_ = 0;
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

bool DepthMotionClassifier::MatchesEyeResolution(uint32_t w, uint32_t h) const noexcept {
    if (w < config_.minSceneDimension || h < config_.minSceneDimension) return false;
    if (config_.expectedWidth == 0 || config_.expectedHeight == 0) return true;
    return w == config_.expectedWidth && h == config_.expectedHeight;
}

bool DepthMotionClassifier::MatchesHalfEyeResolution(uint32_t w, uint32_t h) const noexcept {
    if (!config_.allowHalfResMotionVectors) return false;
    if (config_.expectedWidth == 0 || config_.expectedHeight == 0) return false;
    const uint32_t halfW = (config_.expectedWidth + 1u) / 2u;
    const uint32_t halfH = (config_.expectedHeight + 1u) / 2u;
    return (w == halfW || w == config_.expectedWidth / 2u) &&
           (h == halfH || h == config_.expectedHeight / 2u);
}

bool DepthMotionClassifier::IsLikelyShadowMap(const TargetMetrics& dsv, uint32_t rtvCount) const noexcept {
    if (rtvCount != 0) return false;
    if (dsv.arraySize >= 4) return true; // Cascaded shadow map array or cubemap shadow
    if (config_.expectedWidth > 0 && config_.expectedHeight > 0 &&
        dsv.width == config_.expectedWidth && dsv.height == config_.expectedHeight) {
        return false; // Depth pre-pass at exact eye resolution
    }
    // Square power-of-two depth-only target that does not match eye resolution is almost always a shadow map.
    if (IsSquarePowerOfTwo(dsv.width, dsv.height)) return true;
    return false;
}

void DepthMotionClassifier::OnClearDepth(const TargetMetrics& depthTarget, float clearDepth) noexcept {
    if (!inFrame_) return;
    auto* candidate = FindOrAddDepth(depthTarget);
    if (!candidate) return;
    candidate->clearCount++;
    candidate->lastClearDepth = clearDepth;
    candidate->hasClear = true;
    if (clearDepth <= 0.01f) {
        candidate->reverseVotes += 2;
    } else if (clearDepth >= 0.99f) {
        candidate->forwardVotes += 2;
    }
}

void DepthMotionClassifier::OnBindTargets(
    const TargetMetrics* rtvs,
    uint32_t rtvCount,
    const TargetMetrics* dsv,
    uint32_t viewportWidth,
    uint32_t viewportHeight) noexcept {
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
        if (candidate) {
            candidate->maxViewportWidth = std::max(candidate->maxViewportWidth, viewportWidth);
            candidate->maxViewportHeight = std::max(candidate->maxViewportHeight, viewportHeight);
        }
    } else {
        boundDsv_ = {};
        boundDepthIndex_ = kInvalidCandidateIndex;
        hasBoundDsv_ = false;
    }
    boundViewportW_ = viewportWidth;
    boundViewportH_ = viewportHeight;
}

void DepthMotionClassifier::OnDepthFunc(DepthCompareOp op) noexcept {
    if (!inFrame_) return;
    currentDepthFunc_ = op;
}

void DepthMotionClassifier::OnDraw(uint32_t vertexOrIndexCount, uint32_t instanceCount) noexcept {
    if (!inFrame_ || vertexOrIndexCount == 0 || instanceCount == 0) return;

    const bool fullscreen = IsFullscreenQuadOrTriangle(vertexOrIndexCount, instanceCount);

    if (boundDepthIndex_ >= 0 && static_cast<size_t>(boundDepthIndex_) < depthCount_) {
        auto* depth = &depthCandidates_[static_cast<size_t>(boundDepthIndex_)];
        depth->totalDrawCalls++;
        if (boundRtvCount_ == 0) {
            depth->depthOnlyDrawCalls++;
        } else {
            depth->colorBoundDrawCalls++;
        }
        if (!fullscreen) {
            depth->sceneDrawCalls++;
        }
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

        motion->drawCalls++;
        if (fullscreen) {
            motion->fullscreenPasses++;
        } else {
            motion->objectPasses++;
        }
        if (boundRtvCount_ == 1) {
            motion->singleRtvPasses++;
        } else {
            motion->mrtPasses++;
        }
        if (hasBoundDsv_ && boundDsv_.resourceId != 0) {
            motion->boundWithDepth = true;
            motion->pairedDepthResourceId = boundDsv_.resourceId;
        }
    }
}

bool DepthMotionClassifier::ShouldSnapshotDepthBeforeClear(uint64_t depthResourceId) const noexcept {
    if (!inFrame_ || !depthResourceId) return false;
    const auto* candidate = FindDepth(depthResourceId);
    if (!candidate) return false;
    if (candidate->sceneDrawCalls < config_.minSceneDrawCalls) return false;
    if (candidate->colorBoundDrawCalls == 0 && IsLikelyShadowMap(candidate->target, 0)) return false;
    if (config_.expectedWidth > 0 && config_.expectedHeight > 0 &&
        !MatchesEyeResolution(candidate->target.width, candidate->target.height)) {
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

    if (IsLikelyShadowMap(boundDsv_, boundRtvCount_)) {
        return CapturePassKind::ShadowMap;
    }

    if (boundRtvCount_ == 1 && IsDedicatedTwoChannelMotionFormat(static_cast<DXGI_FORMAT>(boundRtvs_[0].dxgiFormat))) {
        return CapturePassKind::MotionVector;
    }

    const auto* depth = (boundDepthIndex_ >= 0 && static_cast<size_t>(boundDepthIndex_) < depthCount_)
        ? &depthCandidates_[static_cast<size_t>(boundDepthIndex_)]
        : nullptr;
    if (depth && depth->clearCount >= 2 && depth->sceneDrawCalls >= config_.minSceneDrawCalls &&
        boundRtvCount_ == 1) {
        // A second clear on the eye depth buffer after opaque geometry is typically a UI/overlay pass.
        return CapturePassKind::UiOverlay;
    }

    if (MatchesEyeResolution(boundDsv_.width, boundDsv_.height)) {
        return CapturePassKind::SceneOpaque;
    }

    return CapturePassKind::Unknown;
}

DepthConvention DepthMotionClassifier::ResolveConvention(const DepthCandidate& c) const noexcept {
    if (c.reverseVotes > c.forwardVotes) return DepthConvention::ReversedOneToZero;
    if (c.forwardVotes > c.reverseVotes) return DepthConvention::ForwardZeroToOne;
    if (c.hasClear) {
        if (c.lastClearDepth <= 0.01f) return DepthConvention::ReversedOneToZero;
        if (c.lastClearDepth >= 0.99f) return DepthConvention::ForwardZeroToOne;
    }
    return DepthConvention::Unknown;
}

uint32_t DepthMotionClassifier::ScoreDepth(const DepthCandidate& c) const noexcept {
    if (c.target.width < config_.minSceneDimension || c.target.height < config_.minSceneDimension)
        return 0;
    if (c.sceneDrawCalls < config_.minSceneDrawCalls)
        return 0;
    // Reject pure shadow maps (depth-only square POT not matching expected eye dimensions).
    if (c.colorBoundDrawCalls == 0 && IsLikelyShadowMap(c.target, 0))
        return 0;

    uint32_t score = 0;
    if (config_.expectedWidth > 0 && config_.expectedHeight > 0) {
        if (c.target.width == config_.expectedWidth && c.target.height == config_.expectedHeight) {
            score += 1000;
        } else {
            // Non-matching resolution is heavily penalized unless no exact match exists.
            score += 50;
        }
    } else {
        score += 400;
    }

    // Prefer depth buffers that had color-bound scene rendering (vs shadow-only).
    if (c.colorBoundDrawCalls > 0) score += 300;

    // Prefer higher precision depth formats.
    switch (c.precision) {
    case DepthPrecision::D32FloatS8:
    case DepthPrecision::D32Float:
        score += 120;
        break;
    case DepthPrecision::D24UnormS8:
        score += 100;
        break;
    case DepthPrecision::D16Unorm:
        score += 40;
        break;
    default:
        break;
    }

    // Add bounded draw-call contribution.
    score += std::min<uint32_t>(c.sceneDrawCalls * 5u, 400u);

    // Temporal hysteresis bonus for previous frame's winner.
    if (c.target.resourceId == previousWinningDepth_[currentEye_]) {
        score += 150;
    }

    return score;
}

uint32_t DepthMotionClassifier::ScoreMotion(const MotionCandidate& c, uint64_t winningDepthId) const noexcept {
    if (c.drawCalls == 0) return 0;
    if (c.target.width < config_.minSceneDimension / 2u || c.target.height < config_.minSceneDimension / 2u)
        return 0;

    const bool exactRes = MatchesEyeResolution(c.target.width, c.target.height);
    const bool halfRes = MatchesHalfEyeResolution(c.target.width, c.target.height);
    if (config_.expectedWidth > 0 && config_.expectedHeight > 0 && !exactRes && !halfRes)
        return 0;

    // Reject RGBA16F targets that are G-buffer MRT outputs or opaque HDR scene color buffers
    // (which only receive 3D geometry draws and no fullscreen motion-vector pass).
    if (!c.dedicatedTwoChannel && (c.singleRtvPasses == 0 || c.mrtPasses > 0 || c.fullscreenPasses == 0))
        return 0;

    uint32_t score = 0;
    score += exactRes ? 600u : 450u;

    // Strongly prefer dedicated 2-channel motion vector formats (RG16F, RG32F, RG16_SNORM)
    // over 4-channel RGBA16F targets.
    if (c.dedicatedTwoChannel) {
        score += 1000;
    } else {
        score += 100;
    }

    // Dedicated single-RTV motion pass (URP/HDRP CameraMotionVectors + ObjectMotionVectors) is a strong signal.
    if (c.singleRtvPasses > 0) {
        score += 250;
    }

    // Fullscreen camera-motion pass + optional moving-object draws is the textbook Unity motion-vector signature.
    if (c.fullscreenPasses > 0) {
        score += 200;
    }
    if (c.objectPasses > 0) {
        score += std::min<uint32_t>(c.objectPasses * 10u, 150u);
    }

    // Strong bonus if bound with the winning scene depth buffer.
    if (winningDepthId != 0 && c.boundWithDepth && c.pairedDepthResourceId == winningDepthId) {
        score += 350;
    }

    if (c.target.resourceId == previousWinningMotion_[currentEye_]) {
        score += 150;
    }

    return score;
}

FrameClassificationResult DepthMotionClassifier::EndFrame() noexcept {
    FrameClassificationResult result{};
    result.frameNumber = currentFrame_;
    result.eyeIndex = currentEye_;
    result.observedDepthCandidates = static_cast<uint32_t>(depthCount_);
    result.observedMotionCandidates = static_cast<uint32_t>(motionCount_);

    const DepthCandidate* bestDepth = nullptr;
    uint32_t bestDepthScore = 0;
    for (size_t i = 0; i < depthCount_; ++i) {
        const uint32_t s = ScoreDepth(depthCandidates_[i]);
        if (s > bestDepthScore) {
            bestDepthScore = s;
            bestDepth = &depthCandidates_[i];
        }
    }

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
        result.depth.sceneDrawCalls = bestDepth->sceneDrawCalls;
        result.depth.clearCount = bestDepth->clearCount;
        result.depth.lastClearDepth = bestDepth->lastClearDepth;
        result.depth.score = bestDepthScore;
        result.depth.valid = 1;
        previousWinningDepth_[currentEye_] = winningDepthId;
    }

    const MotionCandidate* bestMotion = nullptr;
    uint32_t bestMotionScore = 0;
    for (size_t i = 0; i < motionCount_; ++i) {
        const uint32_t s = ScoreMotion(motionCandidates_[i], winningDepthId);
        if (s > bestMotionScore) {
            bestMotionScore = s;
            bestMotion = &motionCandidates_[i];
        }
    }

    if (bestMotion) {
        result.motionVectors.target = bestMotion->target;
        result.motionVectors.encoding = DefaultMotionVectorEncoding(
            static_cast<DXGI_FORMAT>(bestMotion->target.dxgiFormat));
        result.motionVectors.drawCalls = bestMotion->drawCalls;
        result.motionVectors.pairedDepthResourceId = bestMotion->pairedDepthResourceId;
        result.motionVectors.scaleX = 1.0f;
        result.motionVectors.scaleY = 1.0f;
        result.motionVectors.score = bestMotionScore;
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
