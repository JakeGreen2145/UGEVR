#pragma once

#include <algorithm>
#include <array>
#include <cstdint>
#include <dxgiformat.h>

namespace ugevr::depth {

enum class DepthPrecision : uint32_t {
    Unknown = 0,
    D16Unorm = 1,
    D24UnormS8 = 2,
    D32Float = 3,
    D32FloatS8 = 4,
};

inline constexpr DepthPrecision ClassifyDepthFormat(DXGI_FORMAT format) noexcept {
    switch (format) {
    case DXGI_FORMAT_R16_TYPELESS:
    case DXGI_FORMAT_D16_UNORM:
        return DepthPrecision::D16Unorm;
    case DXGI_FORMAT_R24G8_TYPELESS:
    case DXGI_FORMAT_D24_UNORM_S8_UINT:
    case DXGI_FORMAT_R24_UNORM_X8_TYPELESS:
        return DepthPrecision::D24UnormS8;
    case DXGI_FORMAT_R32_TYPELESS:
    case DXGI_FORMAT_D32_FLOAT:
        return DepthPrecision::D32Float;
    case DXGI_FORMAT_R32G8X24_TYPELESS:
    case DXGI_FORMAT_D32_FLOAT_S8X24_UINT:
    case DXGI_FORMAT_R32_FLOAT_X8X24_TYPELESS:
        return DepthPrecision::D32FloatS8;
    default:
        return DepthPrecision::Unknown;
    }
}

inline constexpr bool IsDepthFormat(DXGI_FORMAT format) noexcept {
    return ClassifyDepthFormat(format) != DepthPrecision::Unknown;
}

inline constexpr bool IsDedicatedTwoChannelMotionFormat(DXGI_FORMAT format) noexcept {
    switch (format) {
    case DXGI_FORMAT_R16G16_FLOAT:
    case DXGI_FORMAT_R32G32_FLOAT:
    case DXGI_FORMAT_R16G16_SNORM:
        return true;
    default:
        return false;
    }
}

inline constexpr bool IsMotionVectorFormat(DXGI_FORMAT format) noexcept {
    return IsDedicatedTwoChannelMotionFormat(format) || format == DXGI_FORMAT_R16G16B16A16_FLOAT;
}

inline constexpr bool IsFullscreenDraw(uint32_t vertices, uint32_t instances) noexcept {
    return instances <= 1 && (vertices == 3 || vertices == 4 || vertices == 6);
}

struct DepthEvidence {
    uint32_t sceneDraws = 0;
    uint32_t colorBoundDraws = 0;
    uint32_t reverseVotes = 0;
    uint32_t forwardVotes = 0;

    void RecordDraw(bool fullscreen, uint32_t rtvCount) noexcept {
        if (!fullscreen) ++sceneDraws;
        if (rtvCount) ++colorBoundDraws;
    }

    void RecordClear(float value) noexcept {
        if (value <= 0.01f) reverseVotes += 2;
        else if (value >= 0.99f) forwardVotes += 2;
    }
};

struct MotionEvidence {
    uint32_t draws = 0;
    uint32_t fullscreenDraws = 0;
    uint32_t singleRtvDraws = 0;
    uint64_t pairedDepthCookie = 0;
    bool dedicatedTwoChannel = false;

    void RecordDraw(bool fullscreen, uint32_t rtvCount, uint64_t depthCookie) noexcept {
        ++draws;
        if (fullscreen) ++fullscreenDraws;
        if (rtvCount == 1) ++singleRtvDraws;
        if (depthCookie) pairedDepthCookie = depthCookie;
    }
};

// Targets are either a bound D3D subresource slice or a classifier's TargetMetrics.
// Use the dimensions of that view, even when its backing resource is larger.
template<class Config, class Target>
bool MatchesEye(const Config& cfg, const Target& t) noexcept {
    if (t.width < cfg.minSceneDimension || t.height < cfg.minSceneDimension) return false;
    return !cfg.expectedWidth || !cfg.expectedHeight ||
           (t.width == cfg.expectedWidth && t.height == cfg.expectedHeight);
}

template<class Config, class Target>
bool IsLikelyShadowMap(const Config& cfg, const Target& t, uint32_t rtvCount) noexcept {
    if (rtvCount) return false;
    if (t.arraySize >= 4) return true;
    if (cfg.expectedWidth && cfg.expectedHeight &&
        t.width == cfg.expectedWidth && t.height == cfg.expectedHeight) return false;
    return t.width && t.width == t.height && (t.width & (t.width - 1)) == 0;
}

// Capture observers deliberately rank without a precision or object-pass bonus.
// Only the classifier supplies these extra signals. Ties keep the first binding.
template<class Config, class Target>
uint32_t ScoreDepth(const Config& cfg, const Target& t, const DepthEvidence& e,
                    bool previousWinner, DepthPrecision precision = DepthPrecision::Unknown) noexcept {
    if (t.width < cfg.minSceneDimension || t.height < cfg.minSceneDimension ||
        e.sceneDraws < cfg.minSceneDrawCalls ||
        IsLikelyShadowMap(cfg, t, e.colorBoundDraws)) return 0;

    uint32_t score = 400;
    if (cfg.expectedWidth && cfg.expectedHeight) score = MatchesEye(cfg, t) ? 1000u : 50u;
    if (e.colorBoundDraws) score += 300;
    switch (precision) {
    case DepthPrecision::D32FloatS8:
    case DepthPrecision::D32Float: score += 120; break;
    case DepthPrecision::D24UnormS8: score += 100; break;
    case DepthPrecision::D16Unorm: score += 40; break;
    default: break;
    }
    score += std::min<uint32_t>(e.sceneDraws * 5u, 400u);
    if (previousWinner) score += 150;
    return score;
}

inline constexpr bool MatchesHalfDimension(uint32_t value, uint32_t full) noexcept {
    return value == full / 2u || value == (full + 1u) / 2u;
}

template<class Config, class Target>
uint32_t ScoreMotion(const Config& cfg, const Target& t, const MotionEvidence& e,
                     uint64_t winningDepth, bool previousWinner, uint32_t objectPasses = 0) noexcept {
    if (!e.draws) return 0;
    const bool exact = MatchesEye(cfg, t);
    if (!exact && cfg.expectedWidth && cfg.expectedHeight &&
        (!cfg.allowHalfResMotionVectors || !MatchesHalfDimension(t.width, cfg.expectedWidth) ||
         !MatchesHalfDimension(t.height, cfg.expectedHeight))) return 0;

    // RGBA16F can be an HDR scene or G-buffer. Require a fullscreen pass and
    // exclusively single-target draws before treating it as motion.
    if (!e.dedicatedTwoChannel && (e.singleRtvDraws != e.draws || !e.fullscreenDraws)) return 0;

    uint32_t score = exact ? 600u : 450u;
    score += e.dedicatedTwoChannel ? 1000u : 100u;
    if (e.singleRtvDraws) score += 250;
    if (e.fullscreenDraws) score += 200;
    score += std::min<uint32_t>(objectPasses * 10u, 150u);
    if (winningDepth && e.pairedDepthCookie == winningDepth) score += 350;
    if (previousWinner) score += 150;
    return score;
}

template<class Entry, size_t N, class Score>
const Entry* BestCandidate(const std::array<Entry, N>& entries, size_t count,
                           Score score, uint32_t* winningScore = nullptr) noexcept {
    const Entry* best = nullptr;
    uint32_t highest = 0;
    for (size_t i = 0; i < count; ++i) {
        const auto value = score(entries[i]);
        if (value > highest) {
            highest = value;
            best = &entries[i];
        }
    }
    if (winningScore) *winningScore = highest;
    return best;
}

} // namespace ugevr::depth
