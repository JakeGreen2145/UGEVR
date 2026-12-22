#define UGEVR_BUILD_DEPTH_MOTION_ABI
#include "OpenXrDepthMotionAbi.h"
#include "OpenXrDepthMotionCoordinator.h"
#include "OpenXrDepthMotionSessionProvider.h"
#include <array>
#include <mutex>

namespace {

std::mutex& AbiMutex() noexcept {
    static std::mutex m;
    return m;
}

ugevr::openxr::OpenXrDepthMotionCoordinator& Coordinator() noexcept {
    static ugevr::openxr::OpenXrDepthMotionCoordinator instance;
    return instance;
}

ugevr::openxr::OpenXrDepthMotionSessionProvider& SessionProvider() noexcept {
    static ugevr::openxr::OpenXrDepthMotionSessionProvider instance;
    return instance;
}

int32_t ValidateConfig(const UgevrDepthSubmitConfigAbi* cfg, ugevr::openxr::OpenXrDepthCoordinatorConfig& out) noexcept {
    if (!cfg) return UGEVR_DEPTH_INVALID_ARGUMENT;
    if (cfg->structSize != sizeof(UgevrDepthSubmitConfigAbi)) return UGEVR_DEPTH_STRUCT_SIZE_MISMATCH;
    if (cfg->abiVersion != UGEVR_DEPTH_ABI_VERSION) return UGEVR_DEPTH_UNSUPPORTED_VERSION;
    out.enabled = cfg->enabled != 0u;
    out.depthExtensionEnabled = cfg->depthExtensionEnabled != 0u;
    out.spaceWarpExtensionEnabled = cfg->spaceWarpExtensionEnabled != 0u;
    out.expectedWidth = cfg->expectedWidth;
    out.expectedHeight = cfg->expectedHeight;
    out.minSceneDrawCalls = cfg->minSceneDrawCalls > 0u ? cfg->minSceneDrawCalls : 2u;
    return UGEVR_DEPTH_OK;
}

int32_t ValidateSessionBinding(
    const UgevrDepthSessionBindingAbi* src,
    ugevr::openxr::OpenXrDepthSessionBinding& out) noexcept {
    if (!src) return UGEVR_DEPTH_INVALID_ARGUMENT;
    if (src->structSize != sizeof(UgevrDepthSessionBindingAbi)) return UGEVR_DEPTH_STRUCT_SIZE_MISMATCH;
    if (src->abiVersion != UGEVR_DEPTH_ABI_VERSION) return UGEVR_DEPTH_UNSUPPORTED_VERSION;
    out.optInEnabled = src->optInEnabled != 0u;
    out.enabledExtensions.depthSupported = src->depthExtensionEnabled != 0u;
    out.enabledExtensions.spaceWarpSupported = src->spaceWarpExtensionEnabled != 0u;
    out.expectedWidth = src->expectedWidth;
    out.expectedHeight = src->expectedHeight;
    out.minSceneDrawCalls = src->minSceneDrawCalls > 0u ? src->minSceneDrawCalls : 2u;
    out.session = reinterpret_cast<XrSession>(static_cast<uintptr_t>(src->xrSession));
    out.depthSwapchain = reinterpret_cast<XrSwapchain>(static_cast<uintptr_t>(src->depthSwapchain));
    out.motionSwapchain = reinterpret_cast<XrSwapchain>(static_cast<uintptr_t>(src->motionSwapchain));
    return UGEVR_DEPTH_OK;
}

void FillDiagnosticsAbi(
    const ugevr::openxr::OpenXrDepthCoordinatorDiagnostics& d,
    UgevrDepthSubmitDiagnosticsAbi* outDiagnostics) noexcept {
    outDiagnostics->backendApi = static_cast<uint32_t>(d.backend);
    outDiagnostics->active = d.active ? 1u : 0u;
    outDiagnostics->depthActive = d.depthActive ? 1u : 0u;
    outDiagnostics->spaceWarpActive = d.spaceWarpActive ? 1u : 0u;
    outDiagnostics->hasUnprovenGpuWork = d.hasUnprovenGpuWork ? 1u : 0u;
    outDiagnostics->reserved = 0u;
    outDiagnostics->framesPrepared = d.framesPrepared;
    outDiagnostics->depthSubmissions = d.depthSubmissions;
    outDiagnostics->spaceWarpSubmissions = d.spaceWarpSubmissions;
    outDiagnostics->failClosedCount = d.failClosedCount;
    outDiagnostics->inFlightCopyResources = static_cast<uint64_t>(d.inFlightCopyResources);
}

void DetachProviderNodesFromViews(void* projectionViews2) noexcept {
    if (!projectionViews2) return;
    try {
        std::lock_guard<std::mutex> lock(AbiMutex());
        auto* rawViews = static_cast<XrCompositionLayerProjectionView*>(projectionViews2);
        if (rawViews[0].next == nullptr && rawViews[1].next == nullptr) return;
        std::array<XrCompositionLayerProjectionView, 2> views{rawViews[0], rawViews[1]};
        SessionProvider().DetachProjectionLayers(views);
        rawViews[0].next = views[0].next;
        rawViews[1].next = views[1].next;
    } catch (...) {
    }
}

} // namespace

extern "C" __declspec(dllexport) int32_t __cdecl UgevrDepth_IsEnvEnabled() noexcept {
    return ugevr::openxr::ResolveOpenXrDepthSubmitEnabledFromEnv() ? 1 : 0;
}

extern "C" __declspec(dllexport) int32_t __cdecl UgevrDepth_InitializeD3D11(
    void* d3d11Device,
    const UgevrDepthSubmitConfigAbi* config) noexcept {
    ugevr::openxr::OpenXrDepthCoordinatorConfig cfg{};
    const int32_t valid = ValidateConfig(config, cfg);
    if (valid != UGEVR_DEPTH_OK) return valid;
    try {
        std::lock_guard<std::mutex> lock(AbiMutex());
        return Coordinator().InitializeD3D11(static_cast<ID3D11Device*>(d3d11Device), cfg)
                   ? UGEVR_DEPTH_OK
                   : UGEVR_DEPTH_INIT_FAILED;
    } catch (...) {
        return UGEVR_DEPTH_INTERNAL_ERROR;
    }
}

extern "C" __declspec(dllexport) int32_t __cdecl UgevrDepth_InitializeD3D12(
    void* d3d12Device,
    const UgevrDepthSubmitConfigAbi* config) noexcept {
    ugevr::openxr::OpenXrDepthCoordinatorConfig cfg{};
    const int32_t valid = ValidateConfig(config, cfg);
    if (valid != UGEVR_DEPTH_OK) return valid;
    try {
        std::lock_guard<std::mutex> lock(AbiMutex());
        return Coordinator().InitializeD3D12(static_cast<ID3D12Device*>(d3d12Device), cfg)
                   ? UGEVR_DEPTH_OK
                   : UGEVR_DEPTH_INIT_FAILED;
    } catch (...) {
        return UGEVR_DEPTH_INTERNAL_ERROR;
    }
}

extern "C" __declspec(dllexport) int32_t __cdecl UgevrDepth_ReadDiagnostics(
    UgevrDepthSubmitDiagnosticsAbi* outDiagnostics) noexcept {
    if (!outDiagnostics) return UGEVR_DEPTH_INVALID_ARGUMENT;
    if (outDiagnostics->structSize != sizeof(UgevrDepthSubmitDiagnosticsAbi)) {
        return UGEVR_DEPTH_STRUCT_SIZE_MISMATCH;
    }
    if (outDiagnostics->abiVersion != UGEVR_DEPTH_ABI_VERSION) {
        return UGEVR_DEPTH_UNSUPPORTED_VERSION;
    }
    try {
        std::lock_guard<std::mutex> lock(AbiMutex());
        FillDiagnosticsAbi(Coordinator().Diagnostics(), outDiagnostics);
        return UGEVR_DEPTH_OK;
    } catch (...) {
        return UGEVR_DEPTH_INTERNAL_ERROR;
    }
}

extern "C" __declspec(dllexport) int32_t __cdecl UgevrDepth_Shutdown(
    void* d3d12SubmitQueue,
    uint32_t timeoutMs) noexcept {
    try {
        std::lock_guard<std::mutex> lock(AbiMutex());
        return Coordinator().Shutdown(static_cast<ID3D12CommandQueue*>(d3d12SubmitQueue), timeoutMs)
                   ? UGEVR_DEPTH_OK
                   : UGEVR_DEPTH_DRAIN_INCOMPLETE;
    } catch (...) {
        return UGEVR_DEPTH_INTERNAL_ERROR;
    }
}

extern "C" __declspec(dllexport) int32_t __cdecl UgevrDepth_DiscoverExtensions(
    const void* xrExtensionProperties,
    uint32_t propertyCount,
    UgevrDepthExtensionSupportAbi* outSupport) noexcept {
    if (!outSupport) return UGEVR_DEPTH_INVALID_ARGUMENT;
    if (outSupport->structSize != sizeof(UgevrDepthExtensionSupportAbi)) {
        return UGEVR_DEPTH_STRUCT_SIZE_MISMATCH;
    }
    if (outSupport->abiVersion != UGEVR_DEPTH_ABI_VERSION) {
        return UGEVR_DEPTH_UNSUPPORTED_VERSION;
    }
    if (propertyCount > 0u && !xrExtensionProperties) {
        return UGEVR_DEPTH_INVALID_ARGUMENT;
    }
    const auto support = ugevr::openxr::DiscoverOpenXrDepthMotionExtensions(
        static_cast<const XrExtensionProperties*>(xrExtensionProperties),
        propertyCount);
    outSupport->depthSupported = support.depthSupported ? 1u : 0u;
    outSupport->spaceWarpSupported = support.spaceWarpSupported ? 1u : 0u;
    return UGEVR_DEPTH_OK;
}

extern "C" __declspec(dllexport) int32_t __cdecl UgevrDepth_SessionBindD3D11(
    void* d3d11Device,
    const UgevrDepthSessionBindingAbi* binding) noexcept {
    ugevr::openxr::OpenXrDepthSessionBinding b{};
    const int32_t valid = ValidateSessionBinding(binding, b);
    if (valid != UGEVR_DEPTH_OK) return valid;
    try {
        std::lock_guard<std::mutex> lock(AbiMutex());
        return SessionProvider().BindD3D11Session(static_cast<ID3D11Device*>(d3d11Device), b)
                   ? UGEVR_DEPTH_OK
                   : UGEVR_DEPTH_INIT_FAILED;
    } catch (...) {
        return UGEVR_DEPTH_INTERNAL_ERROR;
    }
}

extern "C" __declspec(dllexport) int32_t __cdecl UgevrDepth_SessionBindD3D12(
    void* d3d12Device,
    void* d3d12SubmitQueue,
    const UgevrDepthSessionBindingAbi* binding) noexcept {
    ugevr::openxr::OpenXrDepthSessionBinding b{};
    const int32_t valid = ValidateSessionBinding(binding, b);
    if (valid != UGEVR_DEPTH_OK) return valid;
    try {
        std::lock_guard<std::mutex> lock(AbiMutex());
        return SessionProvider().BindD3D12Session(
                   static_cast<ID3D12Device*>(d3d12Device),
                   static_cast<ID3D12CommandQueue*>(d3d12SubmitQueue),
                   b)
                   ? UGEVR_DEPTH_OK
                   : UGEVR_DEPTH_INIT_FAILED;
    } catch (...) {
        return UGEVR_DEPTH_INTERNAL_ERROR;
    }
}

extern "C" __declspec(dllexport) int32_t __cdecl UgevrDepth_SessionAssembleD3D11Layers(
    const UgevrDepthD3D11AssembleInputAbi* input,
    void* projectionViews2,
    UgevrDepthAttachResultAbi* outResult) noexcept {
    if (!input || !projectionViews2 || !outResult) {
        DetachProviderNodesFromViews(projectionViews2);
        return UGEVR_DEPTH_INVALID_ARGUMENT;
    }
    if (input->structSize != sizeof(UgevrDepthD3D11AssembleInputAbi) ||
        outResult->structSize != sizeof(UgevrDepthAttachResultAbi)) {
        DetachProviderNodesFromViews(projectionViews2);
        return UGEVR_DEPTH_STRUCT_SIZE_MISMATCH;
    }
    if (input->abiVersion != UGEVR_DEPTH_ABI_VERSION ||
        outResult->abiVersion != UGEVR_DEPTH_ABI_VERSION) {
        DetachProviderNodesFromViews(projectionViews2);
        return UGEVR_DEPTH_UNSUPPORTED_VERSION;
    }
    outResult->depthAttached = 0u;
    outResult->spaceWarpAttached = 0u;

    try {
        std::lock_guard<std::mutex> lock(AbiMutex());
        auto* rawViews = static_cast<XrCompositionLayerProjectionView*>(projectionViews2);
        auto& provider = SessionProvider();
        if (!provider.Active()) {
            if (rawViews[0].next != nullptr || rawViews[1].next != nullptr) {
                std::array<XrCompositionLayerProjectionView, 2> views{rawViews[0], rawViews[1]};
                provider.DetachProjectionLayers(views);
                rawViews[0].next = views[0].next;
                rawViews[1].next = views[1].next;
            }
            return UGEVR_DEPTH_NOT_READY;
        }

        ugevr::openxr::OpenXrD3D11LayerAssemblyInput in{};
        in.activeSession = reinterpret_cast<XrSession>(static_cast<uintptr_t>(input->activeSession));
        in.predictedDisplayTime = input->predictedDisplayTime;
        in.depthImageReleasedForFrame = input->depthImageReleasedForFrame != 0u;
        in.motionImageReleasedForFrame = input->motionImageReleasedForFrame != 0u;
        in.depthRect = {{input->depthRectX, input->depthRectY}, {input->depthRectW, input->depthRectH}};
        in.motionRect = {{input->motionRectX, input->motionRectY}, {input->motionRectW, input->motionRectH}};
        for (int i = 0; i < 2; ++i) {
            in.depth[i].valid = input->depthValid[i];
            in.depth[i].target.width = input->depthWidth[i];
            in.depth[i].target.height = input->depthHeight[i];
            in.depth[i].calibration.nearMeters = input->nearMeters[i];
            in.depth[i].calibration.farMeters = input->farMeters[i];
            in.depth[i].calibration.convention = input->reversedZ[i] != 0u
                ? ugevr::depth::DepthConvention::ReversedOneToZero
                : ugevr::depth::DepthConvention::ForwardZeroToOne;

            in.motion[i].valid = input->motionValid[i];
            in.motion[i].target.width = input->motionWidth[i];
            in.motion[i].target.height = input->motionHeight[i];
            in.motion[i].target.dxgiFormat = static_cast<DXGI_FORMAT>(input->motionDxgiFormat[i]);
            in.motion[i].encoding = static_cast<ugevr::depth::MotionVectorEncoding>(input->motionEncoding[i]);
        }
        in.appSpaceDelta.qx = input->deltaQx;
        in.appSpaceDelta.qy = input->deltaQy;
        in.appSpaceDelta.qz = input->deltaQz;
        in.appSpaceDelta.qw = input->deltaQw;
        in.appSpaceDelta.px = input->deltaPx;
        in.appSpaceDelta.py = input->deltaPy;
        in.appSpaceDelta.pz = input->deltaPz;
        in.appSpaceDelta.frameSkip = input->frameSkip;

        std::array<XrCompositionLayerProjectionView, 2> views{rawViews[0], rawViews[1]};
        ugevr::openxr::OpenXrProjectionExtensions::AttachResult attachRes{};
        const bool ok = provider.AssembleD3D11FrameLayers(in, views, attachRes);
        rawViews[0].next = views[0].next;
        rawViews[1].next = views[1].next;
        outResult->depthAttached = attachRes.depthAttached ? 1u : 0u;
        outResult->spaceWarpAttached = attachRes.spaceWarpAttached ? 1u : 0u;
        return ok ? UGEVR_DEPTH_OK : UGEVR_DEPTH_NOT_READY;
    } catch (...) {
        return UGEVR_DEPTH_INTERNAL_ERROR;
    }
}

extern "C" __declspec(dllexport) int32_t __cdecl UgevrDepth_SessionAssembleD3D12Layers(
    uint64_t activeSession,
    uint64_t frameGeneration,
    uint64_t frameNumber,
    int64_t displayTime,
    void* projectionViews2,
    UgevrDepthAttachResultAbi* outResult) noexcept {
    if (!projectionViews2 || !outResult) {
        DetachProviderNodesFromViews(projectionViews2);
        return UGEVR_DEPTH_INVALID_ARGUMENT;
    }
    if (outResult->structSize != sizeof(UgevrDepthAttachResultAbi)) {
        DetachProviderNodesFromViews(projectionViews2);
        return UGEVR_DEPTH_STRUCT_SIZE_MISMATCH;
    }
    if (outResult->abiVersion != UGEVR_DEPTH_ABI_VERSION) {
        DetachProviderNodesFromViews(projectionViews2);
        return UGEVR_DEPTH_UNSUPPORTED_VERSION;
    }
    outResult->depthAttached = 0u;
    outResult->spaceWarpAttached = 0u;

    try {
        std::lock_guard<std::mutex> lock(AbiMutex());
        auto* rawViews = static_cast<XrCompositionLayerProjectionView*>(projectionViews2);
        auto& provider = SessionProvider();
        if (!provider.Active()) {
            if (rawViews[0].next != nullptr || rawViews[1].next != nullptr) {
                std::array<XrCompositionLayerProjectionView, 2> views{rawViews[0], rawViews[1]};
                provider.DetachProjectionLayers(views);
                rawViews[0].next = views[0].next;
                rawViews[1].next = views[1].next;
            }
            return UGEVR_DEPTH_NOT_READY;
        }
        std::array<XrCompositionLayerProjectionView, 2> views{rawViews[0], rawViews[1]};
        const ugevr::openxr::Frame frame{frameGeneration, frameNumber, displayTime};
        ugevr::openxr::OpenXrProjectionExtensions::AttachResult attachRes{};
        const bool ok = provider.AssembleD3D12FrameLayers(
            reinterpret_cast<XrSession>(static_cast<uintptr_t>(activeSession)),
            frame,
            views,
            attachRes);
        rawViews[0].next = views[0].next;
        rawViews[1].next = views[1].next;
        outResult->depthAttached = attachRes.depthAttached ? 1u : 0u;
        outResult->spaceWarpAttached = attachRes.spaceWarpAttached ? 1u : 0u;
        return ok ? UGEVR_DEPTH_OK : UGEVR_DEPTH_NOT_READY;
    } catch (...) {
        return UGEVR_DEPTH_INTERNAL_ERROR;
    }
}

extern "C" __declspec(dllexport) int32_t __cdecl UgevrDepth_SessionReadDiagnostics(
    UgevrDepthSubmitDiagnosticsAbi* outDiagnostics) noexcept {
    if (!outDiagnostics) return UGEVR_DEPTH_INVALID_ARGUMENT;
    if (outDiagnostics->structSize != sizeof(UgevrDepthSubmitDiagnosticsAbi)) {
        return UGEVR_DEPTH_STRUCT_SIZE_MISMATCH;
    }
    if (outDiagnostics->abiVersion != UGEVR_DEPTH_ABI_VERSION) {
        return UGEVR_DEPTH_UNSUPPORTED_VERSION;
    }
    try {
        std::lock_guard<std::mutex> lock(AbiMutex());
        const auto sd = SessionProvider().Diagnostics();
        FillDiagnosticsAbi(sd.coordinator, outDiagnostics);
        outDiagnostics->framesPrepared = sd.layerAssemblies;
        outDiagnostics->depthSubmissions = sd.depthLayersEmitted;
        outDiagnostics->spaceWarpSubmissions = sd.spaceWarpLayersEmitted;
        outDiagnostics->failClosedCount = sd.providerFailClosedCount;
        return UGEVR_DEPTH_OK;
    } catch (...) {
        return UGEVR_DEPTH_INTERNAL_ERROR;
    }
}

extern "C" __declspec(dllexport) int32_t __cdecl UgevrDepth_SessionShutdown(
    void* d3d12SubmitQueueOverride,
    uint32_t timeoutMs) noexcept {
    try {
        std::lock_guard<std::mutex> lock(AbiMutex());
        return SessionProvider().Shutdown(
                   static_cast<ID3D12CommandQueue*>(d3d12SubmitQueueOverride),
                   timeoutMs)
                   ? UGEVR_DEPTH_OK
                   : UGEVR_DEPTH_DRAIN_INCOMPLETE;
    } catch (...) {
        return UGEVR_DEPTH_INTERNAL_ERROR;
    }
}
