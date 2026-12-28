#pragma once

#include "NativeDepthMotionContract.h"
#include <array>
#include <cstdint>
#include <d3d11.h>
#include <wrl/client.h>

namespace ugevr::openxr {

struct SpaceWarpConvertOptions {
    bool flipY = true;             // Unity D3D screen UV (+Y down) -> OpenXR NDC (+Y up)
    bool invertMotionSign = false; // Set true if game stores (prev - curr) instead of (curr - prev)
    float scaleX = 2.0f;           // UV [0,1] delta -> NDC [-1,1] delta
    float scaleY = 2.0f;
    float maxDepthDelta = 0.15f;   // Reject disocclusion jumps |currZ - prevZ| > maxDepthDelta -> dz = 0
    // Fail-closed by default: caller/pipeline must explicitly attest continuous
    // same-surface depth history (no camera cut/teleport/unverified reprojection)
    // before the output is marked SpaceWarpRgba16F with outFrameSkip = false.
    bool hasVerifiedSameSurfaceDepthHistory = false;
};

// Converts Unity 2-channel screen-space motion vectors (RG16F/RG32F/RG16_SNORM)
// plus current & previous depth textures into an XR_FB_space_warp-compliant
// RGBA16F texture containing RGB NDC deltas (dx, dy, dz, 0).
// Uses a private D3D11 deferred context so Unity's immediate context state is preserved.
class D3D11SpaceWarpMotionConverter final {
public:
    using Finish = HRESULT (*)(ID3D11DeviceContext*, ID3D11CommandList**);
    explicit D3D11SpaceWarpMotionConverter(Finish finish = nullptr) noexcept : finish_(finish) {}
    ~D3D11SpaceWarpMotionConverter() = default;
    D3D11SpaceWarpMotionConverter(const D3D11SpaceWarpMotionConverter&) = delete;
    D3D11SpaceWarpMotionConverter& operator=(const D3D11SpaceWarpMotionConverter&) = delete;

    [[nodiscard]] bool Initialize(ID3D11Device* device) noexcept;
    void Reset() noexcept;
    [[nodiscard]] bool Ready() const noexcept { return deferred_ != nullptr; }

    // Converts `motionSrc` (2ch UV delta) + `currDepth` + optional `prevDepth`
    // into `destRgba16f` (single-slice or 2-slice array at `destArraySlice`).
    // Populates `outDescriptor` with verified SpaceWarpRgba16F metadata on success.
    // If `prevDepth` is null, dz is written as 0 and `outFrameSkip` is set to true.
    [[nodiscard]] bool Convert(
        ID3D11Device* device,
        ID3D11DeviceContext* immediateContext,
        ID3D11Texture2D* motionSrc,
        ID3D11Texture2D* currDepth,
        ID3D11Texture2D* prevDepth,
        ID3D11Texture2D* destRgba16f,
        UINT destArraySlice,
        const SpaceWarpConvertOptions& options,
        ugevr::depth::MotionVectorCaptureDescriptor& outDescriptor,
        bool& outFrameSkip,
        ID3D11Texture2D* destDepth = nullptr,
        DXGI_FORMAT depthFormat = DXGI_FORMAT_UNKNOWN) noexcept;

private:
    const Finish finish_;
    bool EnsureScratchDepthSrv(
        ID3D11Device* device,
        const D3D11_TEXTURE2D_DESC& depthDesc,
        Microsoft::WRL::ComPtr<ID3D11Texture2D>& scratch,
        Microsoft::WRL::ComPtr<ID3D11ShaderResourceView>& srv,
        DXGI_FORMAT& cachedFormat,
        UINT& cachedW,
        UINT& cachedH) noexcept;

    Microsoft::WRL::ComPtr<ID3D11VertexShader> vs_;
    Microsoft::WRL::ComPtr<ID3D11PixelShader> ps_;
    Microsoft::WRL::ComPtr<ID3D11Buffer> paramsCb_;
    Microsoft::WRL::ComPtr<ID3D11DepthStencilState> writeDepth_;
    Microsoft::WRL::ComPtr<ID3D11SamplerState> pointClamp_;
    Microsoft::WRL::ComPtr<ID3D11DeviceContext> deferred_;

    Microsoft::WRL::ComPtr<ID3D11Texture2D> currDepthScratch_;
    Microsoft::WRL::ComPtr<ID3D11ShaderResourceView> currDepthSrv_;
    DXGI_FORMAT currScratchFmt_ = DXGI_FORMAT_UNKNOWN;
    UINT currScratchW_ = 0;
    UINT currScratchH_ = 0;

    Microsoft::WRL::ComPtr<ID3D11Texture2D> prevDepthScratch_;
    Microsoft::WRL::ComPtr<ID3D11ShaderResourceView> prevDepthSrv_;
    DXGI_FORMAT prevScratchFmt_ = DXGI_FORMAT_UNKNOWN;
    UINT prevScratchW_ = 0;
    UINT prevScratchH_ = 0;
};

// Zero-allocation owner of per-frame OpenXR projection view extension structs
// (XR_KHR_composition_layer_depth and XR_FB_space_warp) for both stereo eyes.
// Must remain alive through xrEndFrame().
class OpenXrProjectionExtensions final {
public:
    struct AttachInput {
        XrSwapchain depthSwapchain = XR_NULL_HANDLE;
        XrSwapchain motionSwapchain = XR_NULL_HANDLE;
        XrRect2Di depthRect{};
        XrRect2Di motionRect{};
        bool enableDepthLayer = false;
        bool enableSpaceWarp = false;
        ugevr::depth::DepthCaptureDescriptor depth[2]{};
        ugevr::depth::MotionVectorCaptureDescriptor motion[2]{};
        ugevr::depth::SpaceWarpPoseDelta appSpaceDelta{};
    };

    struct AttachResult {
        bool depthAttached = false;
        bool spaceWarpAttached = false;
    };

    // Builds and chains depth and/or SpaceWarp structs onto `views[0..1].next`.
    // Preserves any existing `views[eye].next` tail pointer safely.
    [[nodiscard]] AttachResult AttachToViews(
        std::array<XrCompositionLayerProjectionView, 2>& views,
        const AttachInput& input) noexcept;

private:
    std::array<XrCompositionLayerDepthInfoKHR, 2> depthInfos_{};
    std::array<XrCompositionLayerSpaceWarpInfoFB, 2> spaceWarpInfos_{};
};

} // namespace ugevr::openxr
