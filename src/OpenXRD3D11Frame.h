#pragma once
#include "OpenXRStereoFrame.h"
#include "OpenXrDepthSpaceWarpHandoff.h"
#include "OpenXRD3D11Transfer.h"
#include <d3d11.h>
#ifndef XR_USE_GRAPHICS_API_D3D11
#define XR_USE_GRAPHICS_API_D3D11
#endif
#include "../vendor/openxr/openxr_platform.h"

namespace ugevr::openxr {

struct RunningStereo {
    XrSession session;
    XrSpace space;
    XrSwapchain color;
    ID3D11Device* device;
    XrEnvironmentBlendMode blend;
    DXGI_FORMAT format = DXGI_FORMAT_UNKNOWN;
    SceneColor fallback = SceneColor::Exact;
    XrSwapchain depth{};
    uint32_t width = 0, height = 0;
    bool runtimeSharedColorCopy = false;
    XrSwapchain motion{}, warpDepth{};
    XrExtent2Di warpExtent{};
    DXGI_FORMAT warpFormat = DXGI_FORMAT_UNKNOWN;
};

struct DepthPair {
    ID3D11Texture2D* left = nullptr;
    ID3D11Texture2D* right = nullptr;
    float nearMeters = 0, farMeters = 0;
    uint32_t reversed = 0;
    bool verifyResolved = false;
};

// The producer must verify the per-eye camera and motion convention.
// Zero is unverified, 1 seeds a new history, 2 permits consecutive reprojection.
struct WarpSample {
    XrPosef delta{};
    uint32_t continuity = 0;
};
static_assert(sizeof(WarpSample) == 32);

struct Eyes {
    ID3D11Texture2D* left;
    ID3D11Texture2D* right;
    EyeEncoding encoding = EyeEncoding::Typed;
    DepthPair depth{};
    WarpSample warp{};
    EyeOrientation orientation = EyeOrientation::TopDown;
    XrExtent2Di subRectExtent{};
};

struct StereoSource {
    virtual ~StereoSource() = default;
    // Borrowed through Run. Return {} if the predicted pair is unavailable.
    virtual Eyes Render(const Frame&, const std::array<XrView, 2>&) noexcept = 0;
};

using StereoReport = detail::StereoReport<TransferResult>;

// Borrow all session resources. Initialize once on the serialized frame owner.
class D3D11Frame final : public detail::StereoFrame<
    RunningStereo, XrSwapchainImageD3D11KHR, StereoSource, TransferResult> {
public:
    D3D11Frame(Dispatch api, RunningStereo binding, uint64_t generation,
               SrgbTransfer::Finish finishCommands = nullptr) noexcept
        : StereoFrame(api, binding, generation), converter(finishCommands), conversion(finishCommands) {}
    [[nodiscard]] XrResult Initialize();
    void Stop() noexcept { loop.Stop(); }
    bool WarpEnabled() const noexcept { return !motionImages.empty() && !warpDepthImages.empty(); }
    bool WarpSubmitted() const noexcept { return converted; }
    void ResetWarpHistory() noexcept { previous = {}; }
    void CaptureMotion(const Frame&, unsigned eye) noexcept;
private:
    bool WriteStereo(const Frame&, uint32_t) noexcept override;
    bool TransferFailed(const Report&) const noexcept override;
    void ChainExtensions(const Frame&, detail::Projection&) noexcept override;
    friend class D3D11Session;
    ImageAdapter* Depth() noexcept override { return owner.depth ? &depth : nullptr; }
    XrResult Images(XrSwapchain, std::vector<XrSwapchainImageD3D11KHR>&, std::vector<VerifiedD3D11Target>* = nullptr);

    ImageAdapter* Motion() noexcept override { return eligible ? &motion : nullptr; }
    ImageAdapter* WarpDepth() noexcept override { return eligible ? &warpDepth : nullptr; }
    void WriteWarp() noexcept override;
    void PrepareWarp(const Frame&, const Eyes&) noexcept;
    XrResult WarpImages(XrSwapchain, std::vector<XrSwapchainImageD3D11KHR>&);
    detail::Swapchain motion{xr, owner.motion}, warpDepth{xr, owner.warpDepth};
    std::vector<XrSwapchainImageD3D11KHR> motionImages, warpDepthImages;
    D3D11SpaceWarpMotionConverter converter;
    Microsoft::WRL::ComPtr<ID3D11Texture2D> vectors[2], history[2];
    uintptr_t capturedDepth[2]{}; // identity only, never dereferenced
    ID3D11Texture2D* current[2]{}; // borrowed until ChainExtensions
    Frame captured{}, previous{};
    unsigned seen = 0, valid = 0;
    bool eligible = false, converted = false, seed = false;
    DXGI_FORMAT previousFormat = DXGI_FORMAT_UNKNOWN, previousMotion = DXGI_FORMAT_UNKNOWN;
    XrPosef delta{};
    float warpNear = 0, warpFar = 0;
    detail::Swapchain depth{xr, owner.depth};
    bool submitDepth = false;
    float nearZ = 0, farZ = 0;
    SrgbTransfer conversion;
    FloatDepthTransfer floatDepth;
    Microsoft::WRL::ComPtr<ID3D11Texture2D> readback;
    bool Resolved(ID3D11Texture2D*, D3D11_TEXTURE2D_DESC, bool floating) noexcept;
    std::vector<VerifiedD3D11Target> imageTargets;
    std::vector<XrSwapchainImageD3D11KHR> depthImages;
    VerifiedD3D11Context immediateContext;
};

}
