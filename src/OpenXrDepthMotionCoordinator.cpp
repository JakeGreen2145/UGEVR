#include "OpenXrDepthMotionCoordinator.h"
#include <cstdlib>
#include <cstring>
#include <type_traits>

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

template<class Device, class Bridge>
bool OpenXrDepthMotionCoordinator::Initialize(
    Device* device, const OpenXrDepthCoordinatorConfig& config,
    depth::GraphicsApi api, std::unique_ptr<Bridge>& destination) noexcept {
    if (draining_ || (d3d12Bridge_ && d3d12Bridge_->HasPendingOrQuarantinedWork()) ||
        !Shutdown(nullptr, 0)) return false;

    if (config.enabled && config.depthExtensionEnabled) {
        if (!device) return false;
        depth::DepthMotionSubmitConfig submit{};
        submit.enabled = true;
        submit.enableSpaceWarp = config.spaceWarpExtensionEnabled;
        submit.capture.expectedWidth = config.expectedWidth;
        submit.capture.expectedHeight = config.expectedHeight;
        submit.capture.minSceneDrawCalls = config.minSceneDrawCalls;
        try {
            auto bridge = std::make_unique<Bridge>(device, submit);
            if constexpr (std::is_same_v<Device, ID3D12Device>) {
                if (!bridge->Ready()) return false;
            }
            destination = std::move(bridge);
        } catch (...) {
            return false;
        }
    }

    backend_ = api;
    config_ = config;
    return true;
}

bool OpenXrDepthMotionCoordinator::InitializeD3D11(
    ID3D11Device* device, const OpenXrDepthCoordinatorConfig& config) noexcept {
    return Initialize(device, config, depth::GraphicsApi::D3D11, d3d11Bridge_);
}

bool OpenXrDepthMotionCoordinator::InitializeD3D12(
    ID3D12Device* device, const OpenXrDepthCoordinatorConfig& config) noexcept {
    return Initialize(device, config, depth::GraphicsApi::D3D12, d3d12Bridge_);
}

void OpenXrDepthMotionCoordinator::DetachProjectionLayers(
    std::array<XrCompositionLayerProjectionView, 2>& views) noexcept {
    projectionExtensions_.Detach(views);
}

OpenXrProjectionExtensions::AttachResult OpenXrDepthMotionCoordinator::EmitD3D11ProjectionLayers(
    std::array<XrCompositionLayerProjectionView, 2>& views, const ProjectionImages& images,
    bool motionReleased) noexcept {
    OpenXrProjectionExtensions::AttachInput input{images};
    input.depthSwapchain = config_.depthSwapchain;
    input.motionSwapchain = config_.motionSwapchain;
    input.enableDepthLayer = D3D11Bridge() != nullptr;
    input.enableSpaceWarp = input.enableDepthLayer && SpaceWarpActive() && motionReleased;
    return projectionExtensions_.AttachToViews(views, input);
}

bool OpenXrDepthMotionCoordinator::EmitD3D12ProjectionLayers(
    const Frame& frame,
    std::array<XrCompositionLayerProjectionView, 2>& views,
    OpenXrProjectionExtensions::AttachResult& outResult) noexcept {
    D3D12ProjectionExtensions ext{};
    const auto session = config_.session;
    if (!D3D12Bridge() || !d3d12Bridge_->FillProjectionExtensions(frame, ext) ||
        (session && ext.depthSwapchain != config_.depthSwapchain) ||
        !ext.Admit(session ? session : ext.ownerSession, frame.displayTime, DepthActive(),
                   SpaceWarpActive() && (!session || ext.motionSwapchain == config_.motionSwapchain)) ||
        !ext.enableDepthLayer) {
        outResult = {};
        DetachProjectionLayers(views);
        return false;
    }
    outResult = projectionExtensions_.AttachToViews(views, ext);
    return outResult.depthAttached;
}

bool OpenXrDepthMotionCoordinator::Shutdown(
    ID3D12CommandQueue* d3d12SubmitQueue,
    uint32_t timeoutMs) noexcept {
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
    d.active = Active();
    d.depthActive = DepthActive();
    d.spaceWarpActive = SpaceWarpActive();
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
