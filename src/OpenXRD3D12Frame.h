#pragma once
#include "OpenXRFrame.h"
#include "D3D12Transfer.h"
#include "NativeDepthMotionContract.h"
#ifndef XR_USE_GRAPHICS_API_D3D12
#define XR_USE_GRAPHICS_API_D3D12
#endif
#include "../vendor/openxr/openxr_platform.h"
#include <array>
#include <vector>

namespace ugevr::openxr {

// Populate from the owning instance's loader dispatch.
struct D3D12Dispatch {
    PFN_xrEnumerateSwapchainImages enumerate;
    PFN_xrWaitFrame wait;
    PFN_xrBeginFrame begin;
    PFN_xrLocateViews locate;
    PFN_xrAcquireSwapchainImage acquire;
    PFN_xrWaitSwapchainImage waitImage;
    PFN_xrReleaseSwapchainImage release;
    PFN_xrEndFrame end;
};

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
};

struct D3D12ProjectionExtensions {
    // Explicit session ownership and current-frame swapchain image release
    // attestation; EndFrame refuses pNext attachment on any mismatch.
    XrSession ownerSession = XR_NULL_HANDLE;
    XrTime frameDisplayTime = 0;
    bool depthImageReleasedForFrame = false;
    bool motionImageReleasedForFrame = false;
    bool enableDepthLayer = false;
    bool enableSpaceWarp = false;
    XrSwapchain depthSwapchain = XR_NULL_HANDLE;
    XrSwapchain motionSwapchain = XR_NULL_HANDLE;
    XrRect2Di depthRect{};
    XrRect2Di motionRect{};
    ugevr::depth::DepthCaptureDescriptor depth[2]{};
    ugevr::depth::MotionVectorCaptureDescriptor motion[2]{};
    ugevr::depth::SpaceWarpPoseDelta appSpaceDelta{};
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

struct D3D12StereoReport {
    Report protocol;
    std::optional<uint32_t> index;
    std::optional<d3d12::Result> transfer;
};

// Borrow all session resources. Initialize once on the serialized frame owner.
class D3D12Frame final : private Adapter {
public:
    D3D12Frame(D3D12Dispatch api, D3D12RunningStereo binding, uint64_t generation) noexcept
        : xr(api), owner(binding), loop(*this, generation),
          copy(binding.graphics.device, binding.graphics.queue, generation, binding.flightSlots) {}
    [[nodiscard]] XrResult Initialize();
    [[nodiscard]] D3D12StereoReport Run(uint64_t generation, uint64_t number, D3D12StereoSource&) noexcept;
    [[nodiscard]] Report Predict(uint64_t generation, uint64_t number, std::array<XrView, 2>&,
                                 bool* positionTracked = nullptr) noexcept;
    [[nodiscard]] D3D12StereoReport Finish(const Frame&, D3D12StereoSource*) noexcept;
    // Keep the swapchain alive while Pending or SignalFailed. Poll again on the owner.
    [[nodiscard]] d3d12::Result Stop() noexcept { loop.Stop(); return copy.Poll(); }
    void AbandonPrediction() noexcept { loop.Abandon(); }
    [[nodiscard]] d3d12::Result Poll() noexcept { return copy.Poll(); }
    [[nodiscard]] d3d12::Result SlotReady() noexcept { return copy.SlotReady(); }
private:
    int32_t WaitFrame(int64_t&, bool&) noexcept override;
    int32_t BeginFrame() noexcept override;
    int32_t LocateStereo(const Frame&, bool&) noexcept override;
    int32_t Acquire(uint32_t&) noexcept override;
    int32_t WaitImage(int64_t) noexcept override;
    bool WriteStereo(const Frame&, uint32_t) noexcept override;
    int32_t Release() noexcept override;
    int32_t EndFrame(const Frame&, bool) noexcept override;

    const D3D12Dispatch xr;
    const D3D12RunningStereo owner;
    FrameLoop loop;
    d3d12::Transfer copy;
    std::vector<XrSwapchainImageD3D12KHR> images;
    std::vector<XrExtent2Di> imageExtents;
    std::array<XrView, 2> views{};
    bool trackedPosition{};
    XrExtent2Di extent{};
    D3D12StereoSource* source = nullptr;
    std::optional<uint32_t> acquired;
    std::optional<d3d12::Result> transfer;
};

}
