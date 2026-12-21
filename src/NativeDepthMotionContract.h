#pragma once

#include <cmath>
#include <cstdint>
#include <dxgiformat.h>
#include <limits>
#include "../vendor/openxr/openxr.h"

namespace ugevr::depth {

enum class GraphicsApi : uint32_t {
    Unknown = 0,
    D3D11 = 1,
    D3D12 = 2,
};

enum class DepthConvention : uint32_t {
    Unknown = 0,
    ForwardZeroToOne = 1,
    ReversedOneToZero = 2,
};

enum class DepthPrecision : uint32_t {
    Unknown = 0,
    D16Unorm = 1,
    D24UnormS8 = 2,
    D32Float = 3,
    D32FloatS8 = 4,
};

enum class MotionVectorEncoding : uint32_t {
    Unknown = 0,
    ScreenUvDelta = 1,
    NdcDelta = 2,
    PixelDelta = 3,
    SpaceWarpRgba16F = 4,
};

enum class CapturePassKind : uint32_t {
    Unknown = 0,
    ShadowMap = 1,
    SceneOpaque = 2,
    MotionVector = 3,
    PostProcess = 4,
    UiOverlay = 5,
};

enum class DepthCompareOp : uint32_t {
    Unknown = 0,
    Never = 1,
    Less = 2,
    Equal = 3,
    LessEqual = 4,
    Greater = 5,
    NotEqual = 6,
    GreaterEqual = 7,
    Always = 8,
};

enum TargetBindFlags : uint32_t {
    BindNone = 0u,
    BindDepthStencil = 1u << 0,
    BindRenderTarget = 1u << 1,
    BindShaderResource = 1u << 2,
    BindUnorderedAccess = 1u << 3,
};

struct TargetMetrics {
    uint64_t resourceId = 0;
    uint32_t width = 0;
    uint32_t height = 0;
    uint32_t arraySize = 1;
    uint32_t mipLevels = 1;
    uint32_t sampleCount = 1;
    uint32_t dxgiFormat = DXGI_FORMAT_UNKNOWN;
    uint32_t bindFlags = BindNone;
    uint32_t reserved = 0;
};

struct DepthCalibration {
    float nearMeters = 0.0f;
    float farMeters = 0.0f;
    float worldScale = 1.0f;
    DepthConvention convention = DepthConvention::Unknown;
    uint32_t infiniteFar = 0;
    uint32_t reserved = 0;
};

struct DepthCaptureDescriptor {
    TargetMetrics target{};
    DepthPrecision precision = DepthPrecision::Unknown;
    DepthCalibration calibration{};
    uint32_t sceneDrawCalls = 0;
    uint32_t clearCount = 0;
    float lastClearDepth = 0.0f;
    uint32_t score = 0;
    uint32_t valid = 0;
    uint32_t reserved = 0;
};

struct MotionVectorCaptureDescriptor {
    TargetMetrics target{};
    MotionVectorEncoding encoding = MotionVectorEncoding::Unknown;
    uint32_t drawCalls = 0;
    uint64_t pairedDepthResourceId = 0;
    float scaleX = 1.0f;
    float scaleY = 1.0f;
    uint32_t score = 0;
    uint32_t valid = 0;
};

struct SpaceWarpPoseDelta {
    float qx = 0.0f;
    float qy = 0.0f;
    float qz = 0.0f;
    float qw = 1.0f;
    float px = 0.0f;
    float py = 0.0f;
    float pz = 0.0f;
    uint32_t frameSkip = 0;
};

struct StereoDepthMotionHandoff {
    uint64_t generation = 0;
    uint64_t frameNumber = 0;
    GraphicsApi api = GraphicsApi::Unknown;
    uint32_t flags = 0;
    DepthCaptureDescriptor depth[2]{};
    MotionVectorCaptureDescriptor motionVectors[2]{};
    SpaceWarpPoseDelta appSpaceDelta{};
};

static_assert(sizeof(TargetMetrics) == 40, "TargetMetrics ABI size");
static_assert(sizeof(DepthCalibration) == 24, "DepthCalibration ABI size");
static_assert(sizeof(SpaceWarpPoseDelta) == 32, "SpaceWarpPoseDelta ABI size");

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

inline constexpr bool IsTypelessDepthFormat(DXGI_FORMAT format) noexcept {
    switch (format) {
    case DXGI_FORMAT_R16_TYPELESS:
    case DXGI_FORMAT_R24G8_TYPELESS:
    case DXGI_FORMAT_R32_TYPELESS:
    case DXGI_FORMAT_R32G8X24_TYPELESS:
        return true;
    default:
        return false;
    }
}

inline constexpr DXGI_FORMAT DepthSrvFormat(DXGI_FORMAT format) noexcept {
    switch (ClassifyDepthFormat(format)) {
    case DepthPrecision::D16Unorm:
        return DXGI_FORMAT_R16_UNORM;
    case DepthPrecision::D24UnormS8:
        return DXGI_FORMAT_R24_UNORM_X8_TYPELESS;
    case DepthPrecision::D32Float:
        return DXGI_FORMAT_R32_FLOAT;
    case DepthPrecision::D32FloatS8:
        return DXGI_FORMAT_R32_FLOAT_X8X24_TYPELESS;
    default:
        return DXGI_FORMAT_UNKNOWN;
    }
}

inline constexpr DXGI_FORMAT DepthDsvFormat(DXGI_FORMAT format) noexcept {
    switch (ClassifyDepthFormat(format)) {
    case DepthPrecision::D16Unorm:
        return DXGI_FORMAT_D16_UNORM;
    case DepthPrecision::D24UnormS8:
        return DXGI_FORMAT_D24_UNORM_S8_UINT;
    case DepthPrecision::D32Float:
        return DXGI_FORMAT_D32_FLOAT;
    case DepthPrecision::D32FloatS8:
        return DXGI_FORMAT_D32_FLOAT_S8X24_UINT;
    default:
        return DXGI_FORMAT_UNKNOWN;
    }
}

inline constexpr DXGI_FORMAT DepthTypelessStorageFormat(DXGI_FORMAT format) noexcept {
    switch (ClassifyDepthFormat(format)) {
    case DepthPrecision::D16Unorm:
        return DXGI_FORMAT_R16_TYPELESS;
    case DepthPrecision::D24UnormS8:
        return DXGI_FORMAT_R24G8_TYPELESS;
    case DepthPrecision::D32Float:
        return DXGI_FORMAT_R32_TYPELESS;
    case DepthPrecision::D32FloatS8:
        return DXGI_FORMAT_R32G8X24_TYPELESS;
    default:
        return DXGI_FORMAT_UNKNOWN;
    }
}

inline constexpr bool IsMotionVectorFormat(DXGI_FORMAT format) noexcept {
    switch (format) {
    case DXGI_FORMAT_R16G16_FLOAT:
    case DXGI_FORMAT_R32G32_FLOAT:
    case DXGI_FORMAT_R16G16_SNORM:
    case DXGI_FORMAT_R16G16B16A16_FLOAT:
        return true;
    default:
        return false;
    }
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

inline constexpr MotionVectorEncoding DefaultMotionVectorEncoding(DXGI_FORMAT format) noexcept {
    switch (format) {
    case DXGI_FORMAT_R16G16_FLOAT:
    case DXGI_FORMAT_R32G32_FLOAT:
    case DXGI_FORMAT_R16G16_SNORM:
        return MotionVectorEncoding::ScreenUvDelta;
    // Storage format RGBA16F alone does not guarantee XR_FB_space_warp RGB NDC
    // delta semantics; callers must explicitly convert/verify before setting SpaceWarpRgba16F.
    case DXGI_FORMAT_R16G16B16A16_FLOAT:
    default:
        return MotionVectorEncoding::Unknown;
    }
}

inline bool ValidateDepthCalibration(const DepthCalibration& cal) noexcept {
    if (!std::isfinite(cal.nearMeters) || cal.nearMeters <= 0.0f) return false;
    if (!std::isfinite(cal.worldScale) || cal.worldScale <= 0.0f) return false;
    if (cal.convention != DepthConvention::ForwardZeroToOne &&
        cal.convention != DepthConvention::ReversedOneToZero)
        return false;
    if (cal.infiniteFar) return true;
    return std::isfinite(cal.farMeters) && cal.farMeters > cal.nearMeters;
}

inline bool BuildDepthLayerInfo(
    const DepthCaptureDescriptor& depth,
    XrSwapchain depthSwapchain,
    uint32_t eyeIndex,
    XrRect2Di imageRect,
    XrCompositionLayerDepthInfoKHR& out) noexcept {
    if (!depth.valid || depthSwapchain == XR_NULL_HANDLE) return false;
    if (imageRect.extent.width <= 0 || imageRect.extent.height <= 0) return false;
    if (!ValidateDepthCalibration(depth.calibration)) return false;

    const float nearScaled = depth.calibration.nearMeters * depth.calibration.worldScale;
    const float farScaled = depth.calibration.infiniteFar
        ? std::numeric_limits<float>::infinity()
        : (depth.calibration.farMeters * depth.calibration.worldScale);
    if (!std::isfinite(nearScaled) || nearScaled <= 0.0f) return false;
    if (!depth.calibration.infiniteFar && (!std::isfinite(farScaled) || farScaled <= nearScaled))
        return false;

    const bool reversed = depth.calibration.convention == DepthConvention::ReversedOneToZero;
    out = {};
    out.type = XR_TYPE_COMPOSITION_LAYER_DEPTH_INFO_KHR;
    out.next = nullptr;
    out.subImage.swapchain = depthSwapchain;
    out.subImage.imageRect = imageRect;
    out.subImage.imageArrayIndex = eyeIndex;
    out.minDepth = 0.0f;
    out.maxDepth = 1.0f;
    out.nearZ = reversed ? farScaled : nearScaled;
    out.farZ = reversed ? nearScaled : farScaled;
    return true;
}

inline constexpr bool IsSpaceWarpCompatibleMotion(const MotionVectorCaptureDescriptor& motion) noexcept {
    // XR_FB_space_warp requires a 4-channel float swapchain (RGBA16F) containing
    // RGB motion deltas in normalized device coordinates (dx, dy, dz).
    // Raw 2-channel ScreenUvDelta / NdcDelta / PixelDelta targets must be
    // converted into a SpaceWarpRgba16F swapchain before layer submission.
    return motion.valid != 0 &&
           motion.encoding == MotionVectorEncoding::SpaceWarpRgba16F &&
           static_cast<DXGI_FORMAT>(motion.target.dxgiFormat) == DXGI_FORMAT_R16G16B16A16_FLOAT;
}

inline bool BuildSpaceWarpLayerInfo(
    const DepthCaptureDescriptor& depth,
    const MotionVectorCaptureDescriptor& motion,
    const SpaceWarpPoseDelta& deltaPose,
    XrSwapchain depthSwapchain,
    XrSwapchain motionVectorSwapchain,
    uint32_t eyeIndex,
    XrRect2Di depthRect,
    XrRect2Di motionRect,
    XrCompositionLayerSpaceWarpInfoFB& out) noexcept {
    if (!IsSpaceWarpCompatibleMotion(motion) || motionVectorSwapchain == XR_NULL_HANDLE) return false;
    if (motionRect.extent.width <= 0 || motionRect.extent.height <= 0) return false;

    XrCompositionLayerDepthInfoKHR depthInfo{};
    if (!BuildDepthLayerInfo(depth, depthSwapchain, eyeIndex, depthRect, depthInfo)) return false;

    if (!std::isfinite(deltaPose.qx) || !std::isfinite(deltaPose.qy) ||
        !std::isfinite(deltaPose.qz) || !std::isfinite(deltaPose.qw) ||
        !std::isfinite(deltaPose.px) || !std::isfinite(deltaPose.py) ||
        !std::isfinite(deltaPose.pz))
        return false;

    const float qLenSq = deltaPose.qx * deltaPose.qx + deltaPose.qy * deltaPose.qy +
                         deltaPose.qz * deltaPose.qz + deltaPose.qw * deltaPose.qw;
    if (!std::isfinite(qLenSq) || qLenSq < 1e-6f) return false;
    const float invLen = 1.0f / std::sqrt(qLenSq);

    out = {};
    out.type = XR_TYPE_COMPOSITION_LAYER_SPACE_WARP_INFO_FB;
    out.next = nullptr;
    out.layerFlags = deltaPose.frameSkip ? XR_COMPOSITION_LAYER_SPACE_WARP_INFO_FRAME_SKIP_BIT_FB : 0;
    out.motionVectorSubImage.swapchain = motionVectorSwapchain;
    out.motionVectorSubImage.imageRect = motionRect;
    out.motionVectorSubImage.imageArrayIndex = eyeIndex;
    out.appSpaceDeltaPose.orientation.x = deltaPose.qx * invLen;
    out.appSpaceDeltaPose.orientation.y = deltaPose.qy * invLen;
    out.appSpaceDeltaPose.orientation.z = deltaPose.qz * invLen;
    out.appSpaceDeltaPose.orientation.w = deltaPose.qw * invLen;
    out.appSpaceDeltaPose.position.x = deltaPose.px;
    out.appSpaceDeltaPose.position.y = deltaPose.py;
    out.appSpaceDeltaPose.position.z = deltaPose.pz;
    out.depthSubImage = depthInfo.subImage;
    out.minDepth = depthInfo.minDepth;
    out.maxDepth = depthInfo.maxDepth;
    out.nearZ = depthInfo.nearZ;
    out.farZ = depthInfo.farZ;
    return true;
}

} // namespace ugevr::depth
