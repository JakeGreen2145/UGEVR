#pragma once

#include <d3d11.h>
#include <d3d12.h>
#ifndef XR_USE_GRAPHICS_API_D3D11
#define XR_USE_GRAPHICS_API_D3D11
#endif
#ifndef XR_USE_GRAPHICS_API_D3D12
#define XR_USE_GRAPHICS_API_D3D12
#endif
#include "D3D11DepthMotionSubmitBridge.h"
#include "D3D12DepthMotionSubmitBridge.h"
#include "OpenXrDepthSpaceWarpHandoff.h"
#include <array>
#include <cstdint>
#include <memory>

namespace ugevr::openxr {

struct OpenXrDepthCoordinatorConfig {
    // Opt-in only; OFF by default so default runtime behavior is 100% unchanged.
    bool enabled = false;
    // OpenXR runtime extension gates (fail-closed when absent).
    bool depthExtensionEnabled = false;
    bool spaceWarpExtensionEnabled = false;
    uint32_t expectedWidth = 0;
    uint32_t expectedHeight = 0;
    uint32_t minSceneDrawCalls = 2;
    // A session provider restricts staged images to these exact handles.
    XrSession session = XR_NULL_HANDLE;
    XrSwapchain depthSwapchain = XR_NULL_HANDLE;
    XrSwapchain motionSwapchain = XR_NULL_HANDLE;
};

// Reads UGEVR_OPENXR_DEPTH_SUBMIT ("1" enables; unset/anything else is false).
[[nodiscard]] bool ResolveOpenXrDepthSubmitEnabledFromEnv() noexcept;

struct OpenXrDepthCoordinatorDiagnostics {
    ugevr::depth::GraphicsApi backend = ugevr::depth::GraphicsApi::Unknown;
    bool active = false;
    bool depthActive = false;
    bool spaceWarpActive = false;
    uint64_t framesPrepared = 0;
    uint64_t depthSubmissions = 0;
    uint64_t spaceWarpSubmissions = 0;
    uint64_t failClosedCount = 0;
    size_t inFlightCopyResources = 0;
    bool hasUnprovenGpuWork = false;
};

// Unified, opt-in, zero-cost-when-disabled coordinator for OpenXR depth
// (XR_KHR_composition_layer_depth) and SpaceWarp (XR_FB_space_warp) across
// D3D11 and D3D12 native submission paths.
class OpenXrDepthMotionCoordinator final {
public:
    OpenXrDepthMotionCoordinator() noexcept = default;
    ~OpenXrDepthMotionCoordinator();
    OpenXrDepthMotionCoordinator(const OpenXrDepthMotionCoordinator&) = delete;
    OpenXrDepthMotionCoordinator& operator=(const OpenXrDepthMotionCoordinator&) = delete;

    // Initializes the D3D11 backend ONLY when config.enabled && config.depthExtensionEnabled.
    // Returns true on valid initialization (including clean disabled no-op).
    [[nodiscard]] bool InitializeD3D11(
        ID3D11Device* device,
        const OpenXrDepthCoordinatorConfig& config) noexcept;

    // Initializes the D3D12 backend ONLY when config.enabled && config.depthExtensionEnabled.
    // Returns true on valid initialization (including clean disabled no-op).
    [[nodiscard]] bool InitializeD3D12(
        ID3D12Device* device,
        const OpenXrDepthCoordinatorConfig& config) noexcept;

    [[nodiscard]] bool Active() const noexcept { return !draining_ && (d3d11Bridge_ || d3d12Bridge_); }
    [[nodiscard]] bool Draining() const noexcept { return draining_; }
    [[nodiscard]] bool DepthActive() const noexcept { return Active(); }
    [[nodiscard]] bool SpaceWarpActive() const noexcept { return Active() && config_.spaceWarpExtensionEnabled; }

    // Non-null ONLY when active (not draining) on the corresponding graphics API.
    [[nodiscard]] ugevr::d3d11::D3D11DepthMotionSubmitBridge* D3D11Bridge() noexcept {
        return !draining_ ? d3d11Bridge_.get() : nullptr;
    }
    [[nodiscard]] ugevr::d3d12::D3D12DepthMotionSubmitBridge* D3D12Bridge() noexcept {
        return !draining_ ? d3d12Bridge_.get() : nullptr;
    }

    [[nodiscard]] OpenXrProjectionExtensions::AttachResult EmitD3D11ProjectionLayers(
        std::array<XrCompositionLayerProjectionView, 2>& views, const ProjectionImages& images,
        bool motionReleased) noexcept;

    // Emits verified XR_KHR_composition_layer_depth and optional XR_FB_space_warp
    // structs onto `views[0..1].next` from the staged D3D12 bridge frame.
    // Unlinks any previously attached coordinator-owned nodes on refusal while
    // preserving unrelated caller extension nodes.
    [[nodiscard]] bool EmitD3D12ProjectionLayers(
        const Frame& frame,
        std::array<XrCompositionLayerProjectionView, 2>& views,
        OpenXrProjectionExtensions::AttachResult& outResult) noexcept;

    // Unlinks any coordinator-owned depth/SpaceWarp nodes from reused `views`
    // while preserving unrelated caller extension nodes in the `next` chain.
    void DetachProjectionLayers(std::array<XrCompositionLayerProjectionView, 2>& views) noexcept;

    // Cleanly shuts down the active backend. For D3D12, requires `d3d12SubmitQueue`
    // to prove queue drain when work is pending or quarantined.
    [[nodiscard]] bool Shutdown(
        ID3D12CommandQueue* d3d12SubmitQueue = nullptr,
        uint32_t timeoutMs = 5000) noexcept;

    [[nodiscard]] OpenXrDepthCoordinatorDiagnostics Diagnostics() const noexcept;

private:
    template<class Device, class Bridge>
    bool Initialize(Device* device, const OpenXrDepthCoordinatorConfig& config,
                    depth::GraphicsApi api, std::unique_ptr<Bridge>& destination) noexcept;

    ugevr::depth::GraphicsApi backend_ = ugevr::depth::GraphicsApi::Unknown;
    OpenXrDepthCoordinatorConfig config_{};
    bool draining_ = false;

    std::unique_ptr<ugevr::d3d11::D3D11DepthMotionSubmitBridge> d3d11Bridge_;
    std::unique_ptr<ugevr::d3d12::D3D12DepthMotionSubmitBridge> d3d12Bridge_;
    OpenXrProjectionExtensions projectionExtensions_{};
};

} // namespace ugevr::openxr
