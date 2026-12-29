#pragma once
#include "OpenXRD3D12Frame.h"
#include "OpenXRSession.h"
#include "OpenXRHiddenAreaMesh.h"
#include <memory>

namespace ugevr::openxr {

struct D3D12SessionDispatch {
    PFN_xrGetD3D12GraphicsRequirementsKHR requirements;
    PFN_xrCreateSession create;
    PFN_xrCreateReferenceSpace createSpace;
    PFN_xrCreateSwapchain createColor;
    PFN_xrPollEvent poll;
    PFN_xrBeginSession begin;
    PFN_xrEndSession end;
    PFN_xrDestroySwapchain destroyColor;
    PFN_xrDestroySpace destroySpace;
    PFN_xrDestroySession destroy;
    D3D12Dispatch frames;
    PFN_xrEnumerateSwapchainFormats formats;
};

// Session-owned auxiliary swapchains must retire even when Poll or Finish
// encounters loss and starts teardown before returning to the Unity owner.
struct D3D12ProjectionProducer {
    virtual ~D3D12ProjectionProducer() = default;
    virtual bool Bind(XrSession, const D3D12SessionDispatch&) noexcept = 0;
    virtual bool Drain(bool destroy, XrResult& cleanup) noexcept = 0;
};

using D3D12Restart = Restart;
using D3D12Stage = Stage;

struct D3D12SessionStatus : detail::SessionState {
    bool draining = false;
    DXGI_FORMAT format = DXGI_FORMAT_UNKNOWN;
    std::optional<d3d12::Result> fence;
    bool depthExtensionEnabled = false;
    bool spaceWarpExtensionEnabled = false;
    std::optional<XrResult> endSession;
    XrResult projectionCleanup = XR_SUCCESS;

    bool SessionLost() const noexcept {
        return stopped && !generation && restart == Restart::Session &&
            ((reason == Stage::State && state == XR_SESSION_STATE_LOSS_PENDING && !failure) ||
             (reason == Stage::Frame && (failure == XR_ERROR_SESSION_LOST || failure == XR_SESSION_LOSS_PENDING)));
    }

    bool CleanForReplacement() const noexcept {
        return stopped && !generation && !draining && projectionCleanup == XR_SUCCESS &&
            (!fence || fence == d3d12::Result::Ready || fence == d3d12::Result::Complete) &&
            destroyColor == XR_SUCCESS && destroySpace == XR_SUCCESS && destroySession == XR_SUCCESS &&
            (!destroyInput || destroyInput == XR_SUCCESS) && (!endSession || endSession == XR_SUCCESS);
    }
};

// Serialized, non-reentrant owner of one session on a dedicated borrowed instance.
// Keep the monotonic counter alive across replacement owners.
class D3D12Session final {
public:
    D3D12Session(D3D12SessionDispatch, uint64_t& lastGeneration,
                 PFN_xrGetVisibilityMaskKHR getMask = nullptr) noexcept;
    ~D3D12Session();
    D3D12Session(const D3D12Session&) = delete;
    D3D12Session& operator=(const D3D12Session&) = delete;

    [[nodiscard]] bool Create(XrInstance, XrSystemId, ID3D12Device*, ID3D12CommandQueue*, uint32_t width,
                              uint32_t height, DXGI_FORMAT,
                              bool depthExtensionEnabled = false,
                              bool spaceWarpExtensionEnabled = false,
                              unsigned flightSlots = 1, XrExtent2Di warpExtent = {},
                              bool allowSrgbFallback = false);
    [[nodiscard]] bool AttachProjection(std::shared_ptr<D3D12ProjectionProducer>) noexcept;
    [[nodiscard]] bool AttachInput(std::unique_ptr<SessionInput>) noexcept;
    [[nodiscard]] XrResult SampleInput(const Frame&) noexcept;
    // Retire a prediction on external producer input failure.
    void FailInput(const Frame&, XrResult) noexcept;
    // Advance pending retirement, then consume at most one event. False also while draining.
    [[nodiscard]] bool Poll();
    // Issuer only, between frames. Continue polling for STOPPING and EndSession.
    [[nodiscard]] bool RequestExit(PFN_xrRequestExitSession request) noexcept;
    [[nodiscard]] Report Predict(uint64_t generation, uint64_t number, std::array<XrView, 2>&,
                                 bool* positionTracked = nullptr) noexcept;
    [[nodiscard]] D3D12StereoReport Finish(const Frame&, D3D12StereoSource*) noexcept;
    [[nodiscard]] d3d12::Result Fence() noexcept;
    [[nodiscard]] d3d12::Result SlotReady() noexcept;
    [[nodiscard]] D3D12StereoReport Run(uint64_t generation, uint64_t number, D3D12StereoSource&) noexcept;
    // False while GPU work is unaccounted for. Retry on a later owner tick.
    [[nodiscard]] bool Stop() noexcept;
    // Reap a destroyed owner's resources on this same thread before instance teardown.
    [[nodiscard]] static bool Collect(XrInstance, D3D12SessionStatus&) noexcept;
    const HiddenAreaMesh* Mask(unsigned eye) const noexcept {
        return eye < 2 && status.generation && !masks[eye].dirty &&
            masks[eye].sessionGeneration == status.generation ? &masks[eye].mesh : nullptr;
    }
    const D3D12SessionStatus& Status() const noexcept { return status; }

private:
    D3D12StereoReport Observe(D3D12StereoReport) noexcept;
    friend struct detail::SessionCore;
    bool StartFrames();
    bool EndFrames() noexcept;
    bool ReferenceChange(XrTime) noexcept { return Retire(Stage::ReferenceChange); }
    void MaskChanged(uint32_t eye) noexcept { masks[eye].dirty = true; }
    bool Drain() noexcept;
    bool Retire(D3D12Stage, std::optional<XrResult> = {}, D3D12Restart = D3D12Restart::Session) noexcept;

    const D3D12SessionDispatch xr;
    uint64_t& counter;
    PFN_xrGetVisibilityMaskKHR getVisibilityMask;
    VisibilityMask masks[2];
    D3D12SessionStatus status{};
    XrInstance instance{};
    struct Resources;
    std::unique_ptr<Resources> resources;
    static thread_local Resources* retired;
};

}
