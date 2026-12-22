#pragma once
#include "OpenXRFrame.h"
#include "OpenXRD3D11Transfer.h"
#include <d3d11.h>
#ifndef XR_USE_GRAPHICS_API_D3D11
#define XR_USE_GRAPHICS_API_D3D11
#endif
#include "../vendor/openxr/openxr_platform.h"
#include <array>
#include <vector>

namespace ugevr::openxr {

// Populate from the owning instance's loader dispatch.
struct Dispatch {
    PFN_xrEnumerateSwapchainImages enumerate;
    PFN_xrWaitFrame wait;
    PFN_xrBeginFrame begin;
    PFN_xrLocateViews locate;
    PFN_xrAcquireSwapchainImage acquire;
    PFN_xrWaitSwapchainImage waitImage;
    PFN_xrReleaseSwapchainImage release;
    PFN_xrEndFrame end;
};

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

struct StereoReport {
    Report protocol;
    std::optional<uint32_t> index;
    std::optional<TransferResult> transfer;
};

// Borrow all session resources. Initialize once on the serialized frame owner.
class D3D11Frame final : private Adapter {
public:
    D3D11Frame(Dispatch api, RunningStereo binding, uint64_t generation,
               SrgbTransfer::Finish finishCommands = nullptr) noexcept
        : xr(api), owner(binding), conversion(finishCommands), loop(*this, generation) {}
    [[nodiscard]] XrResult Initialize();
    [[nodiscard]] StereoReport Run(uint64_t generation, uint64_t number, StereoSource&) noexcept;
    [[nodiscard]] Report Predict(uint64_t generation, uint64_t number, std::array<XrView, 2>&) noexcept;
    [[nodiscard]] StereoReport Finish(const Frame&, StereoSource*) noexcept;
    void Stop() noexcept { loop.Stop(); }
private:
    struct DepthChain final : ImageAdapter {
        const Dispatch& xr;
        XrSwapchain handle;
        uint32_t index = 0;
        DepthChain(const Dispatch& api, XrSwapchain chain) : xr(api), handle(chain) {}
        int32_t Acquire(uint32_t&) noexcept override;
        int32_t WaitImage(int64_t) noexcept override;
        int32_t Release() noexcept override;
    };
    ImageAdapter* Depth() noexcept override { return owner.depth ? &depth : nullptr; }
    XrResult Images(XrSwapchain, std::vector<XrSwapchainImageD3D11KHR>&, std::vector<D3D11_TEXTURE2D_DESC>* = nullptr);
    int32_t WaitFrame(int64_t&, bool&) noexcept override;
    int32_t BeginFrame() noexcept override;
    int32_t LocateStereo(const Frame&, bool&) noexcept override;
    int32_t Acquire(uint32_t&) noexcept override;
    int32_t WaitImage(int64_t) noexcept override;
    bool WriteStereo(const Frame&, uint32_t) noexcept override;
    int32_t Release() noexcept override;
    int32_t EndFrame(const Frame&, bool) noexcept override;

    const Dispatch xr;
    const RunningStereo owner;
    DepthChain depth{xr, owner.depth};
    float nearZ = 0, farZ = 0;
    SrgbTransfer conversion;
    FloatDepthTransfer floatDepth;
    friend class D3D11Session;
    FrameLoop loop;
    XrTime localChange = 0;
    std::vector<XrSwapchainImageD3D11KHR> images;
    std::vector<D3D11_TEXTURE2D_DESC> imageDescs;
    std::vector<XrSwapchainImageD3D11KHR> depthImages;
    Microsoft::WRL::ComPtr<ID3D11DeviceContext> immediateContext;
    std::array<XrView, 2> views{};
    XrExtent2Di extent{};
    StereoSource* source = nullptr;
    std::optional<uint32_t> acquired;
    std::optional<TransferResult> transfer;
};

}
