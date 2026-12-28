#pragma once

#include "D3D11DepthMotionCapture.h"
#include "NativeDepthMotionContract.h"
#include "OpenXRD3D11Frame.h"
#include "OpenXrDepthSpaceWarpHandoff.h"
#include <array>
#include <cstdint>
#include <d3d11.h>
#include <wrl/client.h>

namespace ugevr::d3d11 {

struct D3D11DepthSubmitConfig {
    // Opt-in only; OFF by default so default D3D11 submission is unchanged and fail-closed.
    bool enabled = false;
    bool enableSpaceWarp = false;
    DepthMotionCaptureConfig capture{};
};

// Reads UGEVR_D3D11_DEPTH_CAPTURE_SUBMIT ("1" enables; unset/anything else is false).
[[nodiscard]] bool ResolveD3D11DepthSubmitEnabledFromEnv() noexcept;

struct D3D11DepthSubmitDiagnostics {
    bool enabled = false;
    bool spaceWarpConverterReady = false;
    uint64_t depthPairsBuilt = 0;
    uint64_t spaceWarpConversions = 0;
    uint64_t failClosedCount = 0;
};

// Opt-in, fail-closed native bridge connecting per-eye D3D11DepthMotionCapture
// snapshots to OpenXR D3D11Frame (Eyes::depth -> XR_KHR_composition_layer_depth)
// and optional D3D11SpaceWarpMotionConverter (XR_FB_space_warp).
class D3D11DepthMotionSubmitBridge final {
public:
    D3D11DepthMotionSubmitBridge(
        ID3D11Device* device,
        const D3D11DepthSubmitConfig& config = {}) noexcept;
    ~D3D11DepthMotionSubmitBridge() = default;
    D3D11DepthMotionSubmitBridge(const D3D11DepthMotionSubmitBridge&) = delete;
    D3D11DepthMotionSubmitBridge& operator=(const D3D11DepthMotionSubmitBridge&) = delete;

    [[nodiscard]] bool Enabled() const noexcept { return config_.enabled; }

    // Access per-eye D3D11DepthMotionCapture instance (eyeIndex 0 = Left, 1 = Right).
    [[nodiscard]] D3D11DepthMotionCapture* EyeCapture(uint32_t eyeIndex) noexcept {
        return eyeIndex < 2 ? &captures_[eyeIndex] : nullptr;
    }

    // Finalizes per-eye capture via D3D11DepthMotionCapture::EndEye and validates
    // clip planes. Clears the eye slot and returns false on any validation error.
    [[nodiscard]] bool FinishEyeCapture(
        uint32_t eyeIndex,
        uint64_t frameNumber,
        ID3D11DeviceContext* context,
        float nearMeters,
        float farMeters) noexcept;

    // Populates `outDepth` (for openxr::Eyes::depth) ONLY when enabled and both
    // eyes have matching, valid depth snapshots for `frameNumber`.
    [[nodiscard]] bool BuildDepthPair(
        uint64_t frameNumber,
        openxr::DepthPair& outDepth) noexcept;

    // Converts captured per-eye 2-channel motion vectors + current/previous depth
    // into a 2-slice RGBA16F SpaceWarp destination texture using a private D3D11
    // deferred context. Fail-closed: sets `outFrameSkip = true` when depth history
    // is missing, non-consecutive, or unverified.
    [[nodiscard]] bool ConvertSpaceWarpMotion(
        uint64_t frameNumber,
        ID3D11DeviceContext* immediateContext,
        ID3D11Texture2D* destRgba16fArray,
        const openxr::SpaceWarpConvertOptions& options,
        ugevr::depth::MotionVectorCaptureDescriptor outDescriptors[2],
        bool& outFrameSkip) noexcept;

    void Reset() noexcept;
    [[nodiscard]] D3D11DepthSubmitDiagnostics Diagnostics() const noexcept;

private:
    struct EyeSlot {
        uint64_t frameNumber = 0;
        CapturedD3D11Snapshot snapshot{};
        float nearMeters = 0.0f;
        float farMeters = 0.0f;
        bool valid = false;

        uint64_t prevDepthFrame = 0;
        float prevNearMeters = 0, prevFarMeters = 0;
        bool prevReversed = false;
        Microsoft::WRL::ComPtr<ID3D11Texture2D> prevDepthCopy;
        D3D11_TEXTURE2D_DESC prevDepthDesc{};

        Microsoft::WRL::ComPtr<ID3D11Texture2D> submitDepthCopy;
        D3D11_TEXTURE2D_DESC submitDepthDesc{};
        bool submitDepthOwned = false;
    };

    bool EnsureSubmitDepthCopy(
        uint32_t eyeIndex,
        ID3D11DeviceContext* context,
        ID3D11Texture2D* srcDepth,
        const D3D11_TEXTURE2D_DESC& desc) noexcept;

    bool SaveDepthHistory(
        uint32_t eyeIndex,
        uint64_t frameNumber,
        ID3D11DeviceContext* context,
        ID3D11Texture2D* currDepth,
        const D3D11_TEXTURE2D_DESC& desc) noexcept;

    Microsoft::WRL::ComPtr<ID3D11Device> device_;
    D3D11DepthSubmitConfig config_{};
    std::array<D3D11DepthMotionCapture, 2> captures_;
    std::array<EyeSlot, 2> slots_{};
    openxr::D3D11SpaceWarpMotionConverter converter_;

    uint64_t depthPairsBuilt_ = 0;
    uint64_t spaceWarpConversions_ = 0;
    uint64_t failClosedCount_ = 0;
};

} // namespace ugevr::d3d11
