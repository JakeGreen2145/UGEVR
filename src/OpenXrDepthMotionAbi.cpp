#define UGEVR_BUILD_DEPTH_MOTION_ABI
#include "OpenXrDepthMotionAbi.h"
#include "OpenXrDepthMotionCoordinator.h"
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
        const auto d = Coordinator().Diagnostics();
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
