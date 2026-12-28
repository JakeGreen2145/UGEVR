#pragma once

#include "NativeDepthMotionContract.h"
#include <cstdint>
#include <vector>

namespace ugevr::vrs {

// Matches D3D12_SHADING_RATE values for DXGI_FORMAT_R8_UINT Shading Rate Images.
constexpr uint8_t kShadingRate1x1 = 0x0u;
constexpr uint8_t kShadingRate2x2 = 0x5u;
constexpr uint8_t kShadingRate4x4 = 0xAu;
// D3D12 maximum Texture2D dimension (D3D12_REQ_TEXTURE2D_U_OR_V_DIMENSION) and tile cap.
constexpr uint32_t kMaxRenderTargetDimension = 16384u;
constexpr size_t kMaxShadingRateTiles = 1u << 20; // 1 MiB max R8_UINT SRI buffer

enum class FoveationPreset : uint32_t {
    Off = 0,
    Conservative = 1,
    Balanced = 2,
    Performance = 3,
};

enum class FoveationMode : uint32_t {
    FixedFoveated = 0,       // Use the texture midpoint (FFR)
    EyeTrackedWithFfrFallback = 1, // Use XR_EXT_eye_gaze_interaction when valid, else FFR
};

struct FoveationConfig {
    FoveationPreset preset = FoveationPreset::Balanced;
    FoveationMode mode = FoveationMode::EyeTrackedWithFfrFallback;
    uint32_t tileSize = 16; // D3D12 Tier-2 VRS tile size (typically 8, 16, or 32)
    bool allow4x4Outer = true;
    // Optional custom normalized radii (0 => use preset defaults).
    float innerRadiusOverride = 0.0f;
    float midRadiusOverride = 0.0f;
};

struct GazeSample {
    XrPosef pose{{0.0f, 0.0f, 0.0f, 1.0f}, {0.0f, 0.0f, 0.0f}};
    bool valid = false;
    // Version 2 eye packets carry the filtered D3D UV directly. During a
    // tracking dropout it can still be easing back to the midpoint.
    bool projected = false;
    float centerX = 0.5f, centerY = 0.5f, dirtyThreshold = 0.005f;

    static GazeSample FromCenter(float x, float y, float threshold, bool tracked) noexcept {
        GazeSample gaze{};
        gaze.projected = true;
        gaze.valid = tracked;
        gaze.centerX = x;
        gaze.centerY = y;
        gaze.dirtyThreshold = threshold;
        return gaze;
    }
};

struct EyeFoveationCenter {
    float u = 0.5f; // [0, 1], left -> right
    float v = 0.5f; // [0, 1], top -> bottom (D3D texture space)
    bool usedEyeTracking = false;
};

// Compare against the last upload, never the previous sample.
bool ReuseCenter(const EyeFoveationCenter& uploaded, const EyeFoveationCenter& requested,
                 float threshold) noexcept;

struct ShadingRateImagePlan {
    uint32_t tilesWidth = 0;
    uint32_t tilesHeight = 0;
    uint32_t tileSize = 0;
    EyeFoveationCenter center{};
    float estimatedShadingCostRatio = 1.0f; // 1.0 = full 1x1 cost, 0.5 = ~50% pixel shading work
    std::vector<uint8_t> tiles;             // Row-major DXGI_FORMAT_R8_UINT D3D12_SHADING_RATE bytes
};

// Projects an OpenXR head-space eye gaze pose onto D3D eye texture UV [0,1]^2
// for an asymmetric XrFovf projection frustum. Falls back to (0.5, 0.5)
// in texture space (FFR) when gaze is unavailable, invalid, or in FFR mode.
[[nodiscard]] EyeFoveationCenter ResolveEyeFoveationCenter(
    const GazeSample& gaze,
    const XrFovf& eyeFov,
    FoveationMode mode) noexcept;

// Generates a D3D12 Tier-2 VRS Shading Rate Image (R8_UINT) for one stereo eye.
// Returns false on invalid dimensions, tile size, or FOV.
[[nodiscard]] bool GenerateShadingRateImage(
    uint32_t renderWidth,
    uint32_t renderHeight,
    const XrFovf& eyeFov,
    const GazeSample& gaze,
    const FoveationConfig& config,
    ShadingRateImagePlan& outPlan) noexcept;

// Returns true ONLY for 3D scene/lighting passes where foveated VRS is safe.
// Returns false for UiOverlay, PostProcess, MotionVector, ShadowMap, and Unknown
// so HUD/uGUI/IMGUI text is always rendered at crisp 1x1 shading rate (Issue #786).
[[nodiscard]] constexpr bool ShouldApplyFoveatedVrs(
    ugevr::depth::CapturePassKind passKind,
    FoveationPreset preset) noexcept {
    return preset != FoveationPreset::Off && passKind == ugevr::depth::CapturePassKind::SceneOpaque;
}

} // namespace ugevr::vrs
