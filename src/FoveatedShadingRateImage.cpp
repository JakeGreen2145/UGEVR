#include "FoveatedShadingRateImage.h"
#include <algorithm>
#include <cmath>

namespace ugevr::vrs {

namespace {

constexpr float kMaxFovAngle = 1.55f; // Just under pi/2 (~88.8 deg)

bool IsValidFov(const XrFovf& fov) noexcept {
    if (!std::isfinite(fov.angleLeft) || !std::isfinite(fov.angleRight) ||
        !std::isfinite(fov.angleUp) || !std::isfinite(fov.angleDown)) {
        return false;
    }
    if (std::fabs(fov.angleLeft) >= kMaxFovAngle || std::fabs(fov.angleRight) >= kMaxFovAngle ||
        std::fabs(fov.angleUp) >= kMaxFovAngle || std::fabs(fov.angleDown) >= kMaxFovAngle) {
        return false;
    }
    return fov.angleRight > fov.angleLeft && fov.angleUp > fov.angleDown;
}

bool IsValidTileSize(uint32_t tileSize) noexcept {
    return tileSize >= 4 && tileSize <= 64 && (tileSize & (tileSize - 1u)) == 0;
}

void ResolvePresetRadii(const FoveationConfig& cfg, float& innerR, float& midR) noexcept {
    switch (cfg.preset) {
    case FoveationPreset::Conservative:
        innerR = 0.45f;
        midR = 0.72f;
        break;
    case FoveationPreset::Balanced:
        innerR = 0.32f;
        midR = 0.58f;
        break;
    case FoveationPreset::Performance:
        innerR = 0.24f;
        midR = 0.46f;
        break;
    case FoveationPreset::Off:
    default:
        innerR = 10.0f;
        midR = 10.0f;
        break;
    }
    if (std::isfinite(cfg.innerRadiusOverride) && cfg.innerRadiusOverride > 0.0f) {
        innerR = cfg.innerRadiusOverride;
    }
    if (std::isfinite(cfg.midRadiusOverride) && cfg.midRadiusOverride > innerR) {
        midR = cfg.midRadiusOverride;
    }
}

float Clamp01(float v) noexcept {
    if (!std::isfinite(v)) return 0.5f;
    return (std::max)(0.0f, (std::min)(1.0f, v));
}

} // namespace

EyeFoveationCenter ResolveEyeFoveationCenter(
    const GazeSample& gaze,
    const XrFovf& eyeFov,
    FoveationMode mode) noexcept {
    EyeFoveationCenter out{};
    if (!IsValidFov(eyeFov)) {
        out.u = 0.5f;
        out.v = 0.5f;
        out.usedEyeTracking = false;
        return out;
    }

    const float tanL = std::tan(eyeFov.angleLeft);
    const float tanR = std::tan(eyeFov.angleRight);
    const float tanU = std::tan(eyeFov.angleUp);
    const float tanD = std::tan(eyeFov.angleDown);
    const float spanX = tanR - tanL;
    const float spanY = tanU - tanD;

    // Exact lens optical axis (0, 0, -1) in D3D UV space for FFR fallback.
    const float ffrU = Clamp01((0.0f - tanL) / spanX);
    const float ffrV = Clamp01((tanU - 0.0f) / spanY);
    out.u = ffrU;
    out.v = ffrV;
    out.usedEyeTracking = false;

    if (mode != FoveationMode::EyeTrackedWithFfrFallback || !gaze.valid) {
        return out;
    }

    const auto& q = gaze.pose.orientation;
    if (!std::isfinite(q.x) || !std::isfinite(q.y) || !std::isfinite(q.z) || !std::isfinite(q.w)) {
        return out;
    }
    const float lenSq = q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w;
    if (!std::isfinite(lenSq) || lenSq < 1e-6f) {
        return out;
    }
    const float invLen = 1.0f / std::sqrt(lenSq);
    const float qx = q.x * invLen;
    const float qy = q.y * invLen;
    const float qz = q.z * invLen;
    const float qw = q.w * invLen;

    // Rotate OpenXR forward ray (0, 0, -1) by unit quaternion q.
    const float gx = -2.0f * (qx * qz + qw * qy);
    const float gy = -2.0f * (qy * qz - qw * qx);
    const float gz = -(1.0f - 2.0f * (qx * qx + qy * qy));

    if (!std::isfinite(gx) || !std::isfinite(gy) || !std::isfinite(gz) || gz >= -1e-4f) {
        return out;
    }

    const float px = gx / (-gz);
    const float py = gy / (-gz);
    out.u = Clamp01((px - tanL) / spanX);
    out.v = Clamp01((tanU - py) / spanY);
    out.usedEyeTracking = true;
    return out;
}

bool GenerateShadingRateImage(
    uint32_t renderWidth,
    uint32_t renderHeight,
    const XrFovf& eyeFov,
    const GazeSample& gaze,
    const FoveationConfig& config,
    ShadingRateImagePlan& outPlan) noexcept {
    outPlan = {};
    if (renderWidth == 0 || renderHeight == 0 ||
        renderWidth > kMaxRenderTargetDimension || renderHeight > kMaxRenderTargetDimension) {
        return false;
    }
    if (!IsValidTileSize(config.tileSize) || !IsValidFov(eyeFov)) return false;

    // Overflow-safe uint64_t ceil-div and explicit tile-count cap before allocating.
    const uint64_t tilesW64 = (static_cast<uint64_t>(renderWidth) + config.tileSize - 1ull) / config.tileSize;
    const uint64_t tilesH64 = (static_cast<uint64_t>(renderHeight) + config.tileSize - 1ull) / config.tileSize;
    if (tilesW64 == 0 || tilesH64 == 0 || tilesW64 > kMaxShadingRateTiles / tilesH64) {
        return false;
    }
    const uint32_t tilesW = static_cast<uint32_t>(tilesW64);
    const uint32_t tilesH = static_cast<uint32_t>(tilesH64);
    const size_t totalTileCount = static_cast<size_t>(tilesW64 * tilesH64);

    try {
        outPlan.tiles.assign(totalTileCount, kShadingRate1x1);
    } catch (...) {
        outPlan = {};
        return false;
    }
    outPlan.tilesWidth = tilesW;
    outPlan.tilesHeight = tilesH;
    outPlan.tileSize = config.tileSize;
    outPlan.center = ResolveEyeFoveationCenter(gaze, eyeFov, config.mode);

    if (config.preset == FoveationPreset::Off) {
        outPlan.estimatedShadingCostRatio = 1.0f;
        return true;
    }

    float innerR = 0.0f;
    float midR = 0.0f;
    ResolvePresetRadii(config, innerR, midR);
    const float innerR2 = innerR * innerR;
    const float midR2 = midR * midR;
    const uint8_t outerRate = config.allow4x4Outer ? kShadingRate4x4 : kShadingRate2x2;
    const float outerWeight = config.allow4x4Outer ? (1.0f / 16.0f) : (1.0f / 4.0f);

    double weightedCost = 0.0;
    const float aspect = static_cast<float>(renderWidth) / static_cast<float>(renderHeight);

    for (uint32_t ty = 0; ty < tilesH; ++ty) {
        const float tileCenterV = (static_cast<float>(ty) + 0.5f) * static_cast<float>(config.tileSize) /
                                  static_cast<float>(renderHeight);
        const float dv = tileCenterV - outPlan.center.v;
        for (uint32_t tx = 0; tx < tilesW; ++tx) {
            const float tileCenterU = (static_cast<float>(tx) + 0.5f) * static_cast<float>(config.tileSize) /
                                      static_cast<float>(renderWidth);
            const float du = (tileCenterU - outPlan.center.u) * aspect;
            const float dist2 = du * du + dv * dv;

            uint8_t rate = kShadingRate1x1;
            float weight = 1.0f;
            if (dist2 > midR2) {
                rate = outerRate;
                weight = outerWeight;
            } else if (dist2 > innerR2) {
                rate = kShadingRate2x2;
                weight = 0.25f;
            }
            outPlan.tiles[static_cast<size_t>(ty) * tilesW + tx] = rate;
            weightedCost += static_cast<double>(weight);
        }
    }

    const size_t totalTiles = outPlan.tiles.size();
    outPlan.estimatedShadingCostRatio = totalTiles > 0
        ? static_cast<float>(weightedCost / static_cast<double>(totalTiles))
        : 1.0f;
    return true;
}

} // namespace ugevr::vrs
