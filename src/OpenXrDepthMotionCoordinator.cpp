#include "OpenXrDepthMotionCoordinator.h"
#include <cstdlib>
#include <cstring>

namespace ugevr::openxr {

bool ResolveOpenXrDepthSubmitEnabledFromEnv() noexcept {
    char buf[16]{};
    size_t len = 0;
    if (getenv_s(&len, buf, sizeof(buf), "UGEVR_OPENXR_DEPTH_SUBMIT") != 0 || len == 0) {
        return false;
    }
    return std::strcmp(buf, "1") == 0;
}

OpenXrDepthMotionCoordinator::~OpenXrDepthMotionCoordinator() {
    (void)Shutdown(nullptr, 0);
}

bool OpenXrDepthMotionCoordinator::InitializeD3D11(
    ID3D11Device* device,
    const OpenXrDepthCoordinatorConfig& config) noexcept {
    if (draining_ || (d3d12Bridge_ && d3d12Bridge_->HasPendingOrQuarantinedWork())) {
        return false;
    }
    if (!Shutdown(nullptr, 0)) {
        return false;
    }
    config_ = config;
    backend_ = ugevr::depth::GraphicsApi::D3D11;

    // Fail-closed & zero-cost when disabled or when XR_KHR_composition_layer_depth is absent.
    if (!config.enabled || !config.depthExtensionEnabled) {
        return true;
    }
    if (!device) {
        backend_ = ugevr::depth::GraphicsApi::Unknown;
        return false;
    }

    ugevr::d3d11::D3D11DepthSubmitConfig cfg{};
    cfg.enabled = true;
    cfg.enableSpaceWarp = config.spaceWarpExtensionEnabled;
    cfg.capture.expectedWidth = config.expectedWidth;
    cfg.capture.expectedHeight = config.expectedHeight;
    cfg.capture.minSceneDrawCalls = config.minSceneDrawCalls;

    try {
        d3d11Bridge_ = std::make_unique<ugevr::d3d11::D3D11DepthMotionSubmitBridge>(device, cfg);
    } catch (...) {
        d3d11Bridge_.reset();
        backend_ = ugevr::depth::GraphicsApi::Unknown;
        return false;
    }

    active_ = true;
    depthActive_ = true;
    spaceWarpActive_ = config.spaceWarpExtensionEnabled;
    return true;
}

bool OpenXrDepthMotionCoordinator::InitializeD3D12(
    ID3D12Device* device,
    const OpenXrDepthCoordinatorConfig& config) noexcept {
    if (draining_ || (d3d12Bridge_ && d3d12Bridge_->HasPendingOrQuarantinedWork())) {
        return false;
    }
    if (!Shutdown(nullptr, 0)) {
        return false;
    }
    config_ = config;
    backend_ = ugevr::depth::GraphicsApi::D3D12;

    // Fail-closed & zero-cost when disabled or when XR_KHR_composition_layer_depth is absent.
    if (!config.enabled || !config.depthExtensionEnabled) {
        return true;
    }
    if (!device) {
        backend_ = ugevr::depth::GraphicsApi::Unknown;
        return false;
    }

    ugevr::d3d12::DepthMotionSubmitConfig cfg{};
    cfg.enabled = true;
    cfg.enableSpaceWarp = config.spaceWarpExtensionEnabled;
    cfg.capture.expectedWidth = config.expectedWidth;
    cfg.capture.expectedHeight = config.expectedHeight;
    cfg.capture.minSceneDrawCalls = config.minSceneDrawCalls;

    try {
        auto bridge = std::make_unique<ugevr::d3d12::D3D12DepthMotionSubmitBridge>(device, cfg);
        if (!bridge->Ready()) {
            backend_ = ugevr::depth::GraphicsApi::Unknown;
            return false;
        }
        d3d12Bridge_ = std::move(bridge);
    } catch (...) {
        d3d12Bridge_.reset();
        backend_ = ugevr::depth::GraphicsApi::Unknown;
        return false;
    }

    active_ = true;
    depthActive_ = true;
    spaceWarpActive_ = config.spaceWarpExtensionEnabled;
    return true;
}

void OpenXrDepthMotionCoordinator::DetachProjectionLayers(
    std::array<XrCompositionLayerProjectionView, 2>& views) noexcept {
    if (views[0].next == nullptr && views[1].next == nullptr) {
        return;
    }
    OpenXrProjectionExtensions::AttachInput disabled{};
    (void)projectionExtensions_.AttachToViews(views, disabled);
}

bool OpenXrDepthMotionCoordinator::EmitD3D12ProjectionLayers(
    const Frame& frame,
    std::array<XrCompositionLayerProjectionView, 2>& views,
    OpenXrProjectionExtensions::AttachResult& outResult) noexcept {
    if (!active_ || !depthActive_ || !d3d12Bridge_) {
        outResult = {};
        DetachProjectionLayers(views);
        return false;
    }

    D3D12ProjectionExtensions ext{};
    if (!d3d12Bridge_->FillProjectionExtensions(frame, ext)) {
        outResult = {};
        DetachProjectionLayers(views);
        return false;
    }

    OpenXrProjectionExtensions::AttachInput input{};
    input.depthSwapchain = ext.depthSwapchain;
    input.motionSwapchain = ext.motionSwapchain;
    input.depthRect = ext.depthRect;
    input.motionRect = ext.motionRect;
    input.enableDepthLayer = depthActive_ && ext.enableDepthLayer && ext.depthImageReleasedForFrame;
    input.enableSpaceWarp = spaceWarpActive_ && input.enableDepthLayer &&
                            ext.enableSpaceWarp && ext.motionImageReleasedForFrame;
    input.depth[0] = ext.depth[0];
    input.depth[1] = ext.depth[1];
    input.motion[0] = ext.motion[0];
    input.motion[1] = ext.motion[1];
    input.appSpaceDelta = ext.appSpaceDelta;

    outResult = projectionExtensions_.AttachToViews(views, input);
    return outResult.depthAttached;
}

bool OpenXrDepthMotionCoordinator::Shutdown(
    ID3D12CommandQueue* d3d12SubmitQueue,
    uint32_t timeoutMs) noexcept {
    active_ = false;
    depthActive_ = false;
    spaceWarpActive_ = false;

    if (d3d12Bridge_) {
        draining_ = true;
        if (d3d12Bridge_->HasPendingOrQuarantinedWork() &&
            !d3d12Bridge_->DrainForShutdown(d3d12SubmitQueue, timeoutMs)) {
            // Keep d3d12Bridge_ and its GPU custody intact so a subsequent retry
            // with the submitting queue can prove drain and release cleanly.
            return false;
        }
        d3d12Bridge_->Reset();
        d3d12Bridge_.reset();
    }
    if (d3d11Bridge_) {
        d3d11Bridge_->Reset();
        d3d11Bridge_.reset();
    }
    draining_ = false;
    backend_ = ugevr::depth::GraphicsApi::Unknown;
    config_ = {};
    return true;
}

OpenXrDepthCoordinatorDiagnostics OpenXrDepthMotionCoordinator::Diagnostics() const noexcept {
    OpenXrDepthCoordinatorDiagnostics d{};
    d.backend = backend_;
    d.active = active_;
    d.depthActive = depthActive_;
    d.spaceWarpActive = spaceWarpActive_;
    if (d3d12Bridge_) {
        const auto bd = d3d12Bridge_->Diagnostics();
        d.framesPrepared = bd.framesPrepared;
        d.depthSubmissions = bd.depthSubmissions;
        d.spaceWarpSubmissions = bd.spaceWarpSubmissions;
        d.failClosedCount = bd.failClosedCount;
        d.inFlightCopyResources = bd.inFlightCopyResources;
        d.hasUnprovenGpuWork = d3d12Bridge_->HasPendingOrQuarantinedWork();
    } else if (d3d11Bridge_) {
        const auto bd = d3d11Bridge_->Diagnostics();
        d.framesPrepared = bd.depthPairsBuilt;
        d.depthSubmissions = bd.depthPairsBuilt;
        d.spaceWarpSubmissions = bd.spaceWarpConversions;
        d.failClosedCount = bd.failClosedCount;
    }
    return d;
}

} // namespace ugevr::openxr
