#pragma once

#include "OpenXrDepthMotionCoordinator.h"
#include <array>
#include <cstdint>
#include <vector>
#include <wrl/client.h>

namespace ugevr::openxr {

struct OpenXrDepthMotionExtensionSupport {
    bool depthSupported = false;
    bool spaceWarpSupported = false;
};

struct OpenXrDepthSessionBinding {
    // Explicit opt-in gate; OFF by default (zero GPU work, zero allocations).
    bool optInEnabled = false;
    XrSession session = XR_NULL_HANDLE;
    // Extensions actually enabled on the active XrInstance.
    OpenXrDepthMotionExtensionSupport enabledExtensions{};
    XrSwapchain depthSwapchain = XR_NULL_HANDLE;
    // Optional; SpaceWarp activates only when spaceWarpSupported && motionSwapchain != XR_NULL_HANDLE.
    XrSwapchain motionSwapchain = XR_NULL_HANDLE;
    uint32_t expectedWidth = 0;
    uint32_t expectedHeight = 0;
    uint32_t minSceneDrawCalls = 2;
};

struct OpenXrD3D11LayerAssemblyInput : ProjectionImages {
    XrSession activeSession = XR_NULL_HANDLE;
    XrTime predictedDisplayTime = 0;
    bool depthImageReleasedForFrame = false;
    bool motionImageReleasedForFrame = false;
};

struct OpenXrDepthSessionProviderDiagnostics {
    OpenXrDepthCoordinatorDiagnostics coordinator{};
    bool bound = false;
    bool depthExtensionEnabled = false;
    bool spaceWarpExtensionEnabled = false;
    uint64_t layerAssemblies = 0;
    uint64_t depthLayersEmitted = 0;
    uint64_t spaceWarpLayersEmitted = 0;
    uint64_t providerFailClosedCount = 0;
};

// Pure extension discovery over OpenXR runtime-advertised XrExtensionProperties.
[[nodiscard]] OpenXrDepthMotionExtensionSupport DiscoverOpenXrDepthMotionExtensions(
    const XrExtensionProperties* properties,
    uint32_t propertyCount) noexcept;

// Returns the extension names to request at xrCreateInstance time.
// Returns empty when optInEnabled == false or XR_KHR_composition_layer_depth is absent.
[[nodiscard]] std::vector<const char*> SelectOpenXrDepthMotionExtensions(
    bool optInEnabled,
    const OpenXrDepthMotionExtensionSupport& advertised) noexcept;

// Encapsulates OpenXR extension gating, D3D11/D3D12 device/queue/swapchain session
// binding, and per-frame depth + SpaceWarp composition-layer assembly on top of
// OpenXrDepthMotionCoordinator.
class OpenXrDepthMotionSessionProvider final {
public:
    OpenXrDepthMotionSessionProvider() noexcept = default;
    ~OpenXrDepthMotionSessionProvider();
    OpenXrDepthMotionSessionProvider(const OpenXrDepthMotionSessionProvider&) = delete;
    OpenXrDepthMotionSessionProvider& operator=(const OpenXrDepthMotionSessionProvider&) = delete;

    // Binds a D3D11 OpenXR session.
    // Returns true (clean disabled no-op) when !binding.optInEnabled or !depthSupported.
    // Fails closed (returns false) when enabled + depthSupported but device/session/swapchain is missing.
    [[nodiscard]] bool BindD3D11Session(
        ID3D11Device* device,
        const OpenXrDepthSessionBinding& binding) noexcept;

    // Binds a D3D12 OpenXR session.
    // Returns true (clean disabled no-op) when !binding.optInEnabled or !depthSupported.
    // Fails closed (returns false) when enabled + depthSupported but device/queue/session/swapchain is missing.
    [[nodiscard]] bool BindD3D12Session(
        ID3D12Device* device,
        ID3D12CommandQueue* submitQueue,
        const OpenXrDepthSessionBinding& binding) noexcept;

    [[nodiscard]] bool Active() const noexcept { return session_ && coordinator_.Active(); }
    [[nodiscard]] bool Draining() const noexcept { return coordinator_.Draining(); }
    [[nodiscard]] bool DepthActive() const noexcept { return session_ && coordinator_.DepthActive(); }
    [[nodiscard]] bool SpaceWarpActive() const noexcept { return session_ && coordinator_.SpaceWarpActive(); }

    [[nodiscard]] ugevr::d3d11::D3D11DepthMotionSubmitBridge* D3D11Bridge() noexcept {
        return session_ ? coordinator_.D3D11Bridge() : nullptr;
    }
    [[nodiscard]] ugevr::d3d12::D3D12DepthMotionSubmitBridge* D3D12Bridge() noexcept {
        return session_ ? coordinator_.D3D12Bridge() : nullptr;
    }

    // Assembles XR_KHR_composition_layer_depth (+ optional XR_FB_space_warp) onto
    // `views[0..1].next` for a bound D3D11 session after verifying session ownership
    // and current-frame image release. Zero-cost no-op when disabled.
    [[nodiscard]] bool AssembleD3D11FrameLayers(
        const OpenXrD3D11LayerAssemblyInput& input,
        std::array<XrCompositionLayerProjectionView, 2>& views,
        OpenXrProjectionExtensions::AttachResult& outResult) noexcept;

    // Assembles XR_KHR_composition_layer_depth (+ optional XR_FB_space_warp) onto
    // `views[0..1].next` for a bound D3D12 session from the staged D3D12 bridge frame.
    // Zero-cost no-op when disabled.
    [[nodiscard]] bool AssembleD3D12FrameLayers(
        XrSession activeSession,
        const Frame& frame,
        std::array<XrCompositionLayerProjectionView, 2>& views,
        OpenXrProjectionExtensions::AttachResult& outResult) noexcept;

    // Unlinks all provider-owned D3D11 and D3D12 depth/SpaceWarp extension nodes
    // from reused projection views while preserving unrelated caller `next` nodes.
    void DetachProjectionLayers(std::array<XrCompositionLayerProjectionView, 2>& views) noexcept;

    // Retryable shutdown. For D3D12, uses `submitQueueOverride` if non-null (refusing
    // any mismatched queue while preserving custody), or the bound submit queue when null.
    [[nodiscard]] bool Shutdown(
        ID3D12CommandQueue* submitQueueOverride = nullptr,
        uint32_t timeoutMs = 5000) noexcept;

    [[nodiscard]] OpenXrDepthSessionProviderDiagnostics Diagnostics() const noexcept;

private:
    static bool SameComObject(IUnknown* a, IUnknown* b) noexcept;

    template<class Device>
    bool Bind(Device* device, ID3D12CommandQueue* queue, const OpenXrDepthSessionBinding& binding) noexcept;

    template<class Emit>
    bool Assemble(XrSession session, XrTime displayTime, bool backendReady,
                  std::array<XrCompositionLayerProjectionView, 2>& views,
                  OpenXrProjectionExtensions::AttachResult& result, Emit emit) noexcept;

    OpenXrDepthMotionCoordinator coordinator_{};
    XrSession session_ = XR_NULL_HANDLE;
    bool spaceWarpEnabled_ = false; // Remains bound during a retryable drain.
    Microsoft::WRL::ComPtr<ID3D12CommandQueue> boundD3D12Queue_;
    uint64_t layerAssemblies_ = 0;
    uint64_t depthLayersEmitted_ = 0;
    uint64_t spaceWarpLayersEmitted_ = 0;
    uint64_t providerFailClosedCount_ = 0;
};

} // namespace ugevr::openxr
