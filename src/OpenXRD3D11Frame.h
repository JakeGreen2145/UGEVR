#pragma once
#include "OpenXRStereoFrame.h"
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
};

struct DepthPair {
    ID3D11Texture2D* left = nullptr;
    ID3D11Texture2D* right = nullptr;
    float nearMeters = 0, farMeters = 0;
    uint32_t reversed = 0;
    bool verifyResolved = false;
};

struct Eyes {
    ID3D11Texture2D* left;
    ID3D11Texture2D* right;
    EyeEncoding encoding = EyeEncoding::Typed;
    DepthPair depth{};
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
        : StereoFrame(api, binding, generation), conversion(finishCommands) {}
    [[nodiscard]] XrResult Initialize();
    void Stop() noexcept { loop.Stop(); }
private:
    bool WriteStereo(const Frame&, uint32_t) noexcept override;
    bool TransferFailed(const Report&) const noexcept override;
    void ChainExtensions(const Frame&, detail::Projection&) noexcept override;
    friend class D3D11Session;
    ImageAdapter* Depth() noexcept override { return owner.depth ? &depth : nullptr; }
    XrResult Images(XrSwapchain, std::vector<XrSwapchainImageD3D11KHR>&, std::vector<VerifiedD3D11Target>* = nullptr);

    detail::Swapchain depth{xr, owner.depth};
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
