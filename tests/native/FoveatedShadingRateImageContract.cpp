#include "../../src/FoveatedShadingRateImage.h"
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <limits>

using namespace ugevr::vrs;
using ugevr::depth::CapturePassKind;

namespace {

void Check(bool cond, const char* msg) {
    if (!cond) {
        std::fprintf(stderr, "FAIL: %s\n", msg);
        std::exit(1);
    }
}

void TestGazeProjectionAndAsymmetricFfrFallback() {
    // Realistic asymmetric VR left-eye frustum (wider temporal left, narrower nasal right).
    const XrFovf asymFov{-0.9f, 0.7f, 0.8f, -0.8f};

    // 1. Untracked gaze -> falls back to a centered texture even with asymmetric optics.
    GazeSample untracked{};
    untracked.valid = false;
    const auto ffr = ResolveEyeFoveationCenter(untracked, asymFov, FoveationMode::EyeTrackedWithFfrFallback);
    Check(!ffr.usedEyeTracking, "Untracked gaze falls back to FFR");
    Check(ffr.u == 0.5f && ffr.v == 0.5f, "Asymmetric FFR returns to texture center");
    GazeSample straight{};
    straight.valid = true;
    const auto optical = ResolveEyeFoveationCenter(straight, asymFov, FoveationMode::EyeTrackedWithFfrFallback);
    const float expectedFfrU = (0.0f - std::tan(-0.9f)) / (std::tan(0.7f) - std::tan(-0.9f));
    Check(std::fabs(optical.u - expectedFfrU) < 1e-4f && std::fabs(optical.v - 0.5f) < 1e-4f,
          "Straight gaze matches exact optical axis");

    // 2. Valid gaze pitched/yawed right (+Y rotation by -0.3 rad turns -Z ray toward +X right).
    GazeSample lookRight{};
    lookRight.valid = true;
    const float halfYaw = -0.15f; // -0.3 rad around +Y => ray goes right (+X)
    lookRight.pose.orientation = {0.0f, std::sin(halfYaw), 0.0f, std::cos(halfYaw)};
    const auto etfr = ResolveEyeFoveationCenter(lookRight, asymFov, FoveationMode::EyeTrackedWithFfrFallback);
    Check(etfr.usedEyeTracking, "Valid gaze uses ETFR");
    Check(etfr.u > ffr.u + 0.1f && std::fabs(etfr.v - 0.5f) < 1e-4f,
          "Rightward gaze shifts foveation center right in UV");

    // 3. Forced FFR mode ignores valid gaze.
    const auto forcedFfr = ResolveEyeFoveationCenter(lookRight, asymFov, FoveationMode::FixedFoveated);
    Check(!forcedFfr.usedEyeTracking && std::fabs(forcedFfr.u - ffr.u) < 1e-4f,
          "FixedFoveated mode ignores gaze and uses FFR texture center");

    // 4. Degenerate / backward gaze falls back safely to FFR.
    GazeSample backward{};
    backward.valid = true;
    backward.pose.orientation = {0.0f, 1.0f, 0.0f, 0.0f}; // 180 deg turn (+Z)
    const auto fallbackBack = ResolveEyeFoveationCenter(backward, asymFov, FoveationMode::EyeTrackedWithFfrFallback);
    Check(!fallbackBack.usedEyeTracking, "Backward gaze falls back safely to FFR");
}

void TestShadingRateImageGenerationAndPresets() {
    const XrFovf symFov{-0.8f, 0.8f, 0.8f, -0.8f};
    GazeSample centerGaze{};
    centerGaze.valid = true;
    centerGaze.pose.orientation = {0.0f, 0.0f, 0.0f, 1.0f};

    // 1. Balanced preset on 1920x1080 with 16x16 tiles -> 120x68 tiles.
    FoveationConfig cfg{};
    cfg.preset = FoveationPreset::Balanced;
    cfg.tileSize = 16;
    cfg.allow4x4Outer = true;
    ShadingRateImagePlan balanced{};
    Check(GenerateShadingRateImage(1920, 1080, symFov, centerGaze, cfg, balanced), "Generate balanced SRI");
    Check(balanced.tilesWidth == 120 && balanced.tilesHeight == 68 && balanced.tiles.size() == 120u * 68u,
          "Tile dimensions ceil(1920/16) x ceil(1080/16)");
    // Center tile must be 1x1, corner tile must be 4x4.
    Check(balanced.tiles[34 * 120 + 60] == kShadingRate1x1, "Foveal center tile is 1x1");
    Check(balanced.tiles[0] == kShadingRate4x4, "Outer corner tile is 4x4");
    Check(balanced.estimatedShadingCostRatio < 0.70f && balanced.estimatedShadingCostRatio > 0.15f,
          "Balanced preset achieves measurable shading reduction");

    // 2. Performance preset must save more shading work than Conservative preset.
    cfg.preset = FoveationPreset::Conservative;
    ShadingRateImagePlan conservative{};
    Check(GenerateShadingRateImage(1920, 1080, symFov, centerGaze, cfg, conservative), "Generate conservative SRI");
    cfg.preset = FoveationPreset::Performance;
    ShadingRateImagePlan perf{};
    Check(GenerateShadingRateImage(1920, 1080, symFov, centerGaze, cfg, perf), "Generate performance SRI");
    Check(perf.estimatedShadingCostRatio < balanced.estimatedShadingCostRatio &&
          balanced.estimatedShadingCostRatio < conservative.estimatedShadingCostRatio,
          "Monotonic shading savings: Performance < Balanced < Conservative");

    // 3. Hardware without 4x4 support clamps outer periphery to 2x2.
    cfg.allow4x4Outer = false;
    ShadingRateImagePlan no4x4{};
    Check(GenerateShadingRateImage(1920, 1080, symFov, centerGaze, cfg, no4x4), "Generate 2x2-max SRI");
    Check(no4x4.tiles[0] == kShadingRate2x2, "Outer corner clamped to 2x2 when allow4x4Outer=false");

    // 4. Off preset produces all 1x1 tiles and cost ratio == 1.0.
    cfg.preset = FoveationPreset::Off;
    ShadingRateImagePlan off{};
    Check(GenerateShadingRateImage(256, 256, symFov, centerGaze, cfg, off), "Generate Off SRI");
    Check(off.estimatedShadingCostRatio == 1.0f && off.tiles[0] == kShadingRate1x1, "Off preset is uniform 1x1");

    // 5. Invalid inputs, uint32_t overflow, and oversized dimensions rejected cleanly.
    cfg.tileSize = 12; // non-power-of-two
    Check(!GenerateShadingRateImage(256, 256, symFov, centerGaze, cfg, off), "Reject non-POT tile size");
    cfg.tileSize = 16;
    Check(!GenerateShadingRateImage(0, 256, symFov, centerGaze, cfg, off), "Reject zero width");
    Check(!GenerateShadingRateImage(UINT32_MAX, 1080, symFov, centerGaze, cfg, off) && off.tiles.empty(),
          "Reject UINT32_MAX width overflow without returning empty success");
    Check(!GenerateShadingRateImage(1920, UINT32_MAX, symFov, centerGaze, cfg, off) && off.tiles.empty(),
          "Reject UINT32_MAX height overflow");
    Check(!GenerateShadingRateImage(kMaxRenderTargetDimension + 1u, 1080, symFov, centerGaze, cfg, off),
          "Reject oversized width > kMaxRenderTargetDimension");
    cfg.tileSize = 4; // 16384x16384 / 4x4 = 16M tiles > kMaxShadingRateTiles (1M)
    Check(!GenerateShadingRateImage(kMaxRenderTargetDimension, kMaxRenderTargetDimension, symFov, centerGaze, cfg, off),
          "Reject tile count exceeding kMaxShadingRateTiles cap");
}

void TestUiAndHudPassPreservationGating() {
    Check(ShouldApplyFoveatedVrs(CapturePassKind::SceneOpaque, FoveationPreset::Balanced),
          "Apply foveated VRS on 3D SceneOpaque passes");
    Check(!ShouldApplyFoveatedVrs(CapturePassKind::SceneOpaque, FoveationPreset::Off),
          "Never apply VRS when preset is Off");
    Check(!ShouldApplyFoveatedVrs(CapturePassKind::UiOverlay, FoveationPreset::Performance),
          "Reset VRS to 1x1 on UiOverlay passes for razor-sharp HUD text");
    Check(!ShouldApplyFoveatedVrs(CapturePassKind::PostProcess, FoveationPreset::Performance),
          "Reset VRS to 1x1 on PostProcess passes");
    Check(!ShouldApplyFoveatedVrs(CapturePassKind::MotionVector, FoveationPreset::Performance),
          "Reset VRS to 1x1 on MotionVector passes");
    Check(!ShouldApplyFoveatedVrs(CapturePassKind::ShadowMap, FoveationPreset::Performance),
          "Reset VRS to 1x1 on ShadowMap passes");
}

} // namespace

int main() {
    TestGazeProjectionAndAsymmetricFfrFallback();
    TestShadingRateImageGenerationAndPresets();
    TestUiAndHudPassPreservationGating();
    std::printf("FoveatedShadingRateImageContract: ALL PASSED\n");
    return 0;
}
