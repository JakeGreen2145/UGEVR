#pragma once
#include "OpenXRStereoFrame.h"
#include "D3D12Transfer.h"
#ifndef XR_USE_GRAPHICS_API_D3D12
#define XR_USE_GRAPHICS_API_D3D12
#endif
#include "../vendor/openxr/openxr_platform.h"

namespace ugevr::openxr {

using D3D12Dispatch = Dispatch;

struct D3D12RunningStereo {
    XrSession session;
    XrSpace space;
    XrSwapchain color;
    XrGraphicsBindingD3D12KHR graphics;
    XrEnvironmentBlendMode blend;
    DXGI_FORMAT runtimeFormat = DXGI_FORMAT_UNKNOWN;
    bool depthExtensionEnabled = false;
    bool spaceWarpExtensionEnabled = false;
    unsigned flightSlots = 1;
    XrExtent2Di warpExtent{};
};

struct D3D12ProjectionExtensions : OpenXrProjectionExtensions::AttachInput {
    // Explicit session ownership and current-frame swapchain image release
    // attestation; EndFrame refuses pNext attachment on any mismatch.
    XrSession ownerSession = XR_NULL_HANDLE;
    XrTime frameDisplayTime = 0;
    bool depthImageReleasedForFrame = false;
    bool motionImageReleasedForFrame = false;

    // Only narrow the producer's claims. A missing motion image still permits depth.
    bool Admit(XrSession session, XrTime displayTime, bool depthEnabled, bool warpEnabled) noexcept {
        if (!session || ownerSession != session || frameDisplayTime != displayTime ||
            !depthImageReleasedForFrame) return false;
        enableDepthLayer &= depthEnabled;
        enableSpaceWarp &= warpEnabled && motionImageReleasedForFrame;
        return enableDepthLayer || enableSpaceWarp;
    }
};

struct D3D12Eyes {
    ID3D12CommandQueue* producer;
    d3d12::Texture left, right;
};

struct D3D12StereoSource {
    virtual ~D3D12StereoSource() = default;
    // Borrowed through Finish. Submit eye work on the session queue first. Return {} if the predicted pair is unavailable.
    virtual D3D12Eyes Render(const Frame&, const std::array<XrView, 2>&) noexcept = 0;
    virtual bool IsStaged() const noexcept { return false; }
    // Opt-in hook for verified depth / SpaceWarp projection layer extensions.
    // Default returns false (color-only submission).
    virtual bool FillProjectionExtensions(const Frame&, D3D12ProjectionExtensions&) noexcept { return false; }
};

// Opt in only after producer completion and exclusive handoff. Both eyes
// must be private COPY_SOURCE textures with no render-target flags.
struct D3D12StagedSource : D3D12StereoSource {
    bool IsStaged() const noexcept override final { return true; }
};

using D3D12StereoReport = detail::StereoReport<d3d12::Result>;

// Borrow all session resources. Initialize once on the serialized frame owner.
class D3D12Frame final : public detail::StereoFrame<
    D3D12RunningStereo, XrSwapchainImageD3D12KHR, D3D12StereoSource, d3d12::Result> {
public:
    D3D12Frame(D3D12Dispatch api, D3D12RunningStereo binding, uint64_t generation) noexcept
        : StereoFrame(api, binding, generation),
          copy(binding.graphics.device, binding.graphics.queue, generation, binding.flightSlots) {}
    [[nodiscard]] XrResult Initialize();
    // Keep the swapchain alive while Pending or SignalFailed. Poll again on the owner.
    [[nodiscard]] d3d12::Result Stop() noexcept { loop.Stop(); return copy.Poll(); }
    void ResetWarpHistory() noexcept { previous = {}; }
    void AbandonPrediction() noexcept { loop.Abandon(); }
    [[nodiscard]] d3d12::Result Poll() noexcept { return copy.Poll(); }
    [[nodiscard]] d3d12::Result SlotReady() noexcept { return copy.SlotReady(); }
private:
    bool WriteStereo(const Frame&, uint32_t) noexcept override;
    bool TransferFailed(const Report&) const noexcept override;
    void ChainExtensions(const Frame&, detail::Projection&) noexcept override;
    Frame previous{};
    float previousNear = 0, previousFar = 0;
    d3d12::Transfer copy;
    std::vector<XrExtent2Di> imageExtents;
};

}
