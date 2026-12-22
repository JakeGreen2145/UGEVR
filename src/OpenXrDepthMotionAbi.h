#pragma once

#include <cstdint>

#ifdef UGEVR_BUILD_DEPTH_MOTION_ABI
#define UGEVR_DEPTH_API extern "C" __declspec(dllexport)
#else
#define UGEVR_DEPTH_API extern "C"
#endif

constexpr uint32_t UGEVR_DEPTH_ABI_VERSION = 1u;

constexpr int32_t UGEVR_DEPTH_OK = 0;
constexpr int32_t UGEVR_DEPTH_INVALID_ARGUMENT = -1;
constexpr int32_t UGEVR_DEPTH_UNSUPPORTED_VERSION = -2;
constexpr int32_t UGEVR_DEPTH_STRUCT_SIZE_MISMATCH = -3;
constexpr int32_t UGEVR_DEPTH_INIT_FAILED = -4;
constexpr int32_t UGEVR_DEPTH_DRAIN_INCOMPLETE = -5;
constexpr int32_t UGEVR_DEPTH_INTERNAL_ERROR = -6;

struct UgevrDepthSubmitConfigAbi {
    uint32_t structSize;
    uint32_t abiVersion;
    uint32_t enabled;
    uint32_t depthExtensionEnabled;
    uint32_t spaceWarpExtensionEnabled;
    uint32_t expectedWidth;
    uint32_t expectedHeight;
    uint32_t minSceneDrawCalls;
};

struct UgevrDepthSubmitDiagnosticsAbi {
    uint32_t structSize;
    uint32_t abiVersion;
    uint32_t backendApi;
    uint32_t active;
    uint32_t depthActive;
    uint32_t spaceWarpActive;
    uint32_t hasUnprovenGpuWork;
    uint32_t reserved;
    uint64_t framesPrepared;
    uint64_t depthSubmissions;
    uint64_t spaceWarpSubmissions;
    uint64_t failClosedCount;
    uint64_t inFlightCopyResources;
};

static_assert(sizeof(UgevrDepthSubmitConfigAbi) == 32, "UgevrDepthSubmitConfigAbi ABI size");
static_assert(sizeof(UgevrDepthSubmitDiagnosticsAbi) == 72, "UgevrDepthSubmitDiagnosticsAbi ABI size");

UGEVR_DEPTH_API int32_t __cdecl UgevrDepth_IsEnvEnabled() noexcept;
UGEVR_DEPTH_API int32_t __cdecl UgevrDepth_InitializeD3D11(
    void* d3d11Device,
    const UgevrDepthSubmitConfigAbi* config) noexcept;
UGEVR_DEPTH_API int32_t __cdecl UgevrDepth_InitializeD3D12(
    void* d3d12Device,
    const UgevrDepthSubmitConfigAbi* config) noexcept;
UGEVR_DEPTH_API int32_t __cdecl UgevrDepth_ReadDiagnostics(
    UgevrDepthSubmitDiagnosticsAbi* outDiagnostics) noexcept;
UGEVR_DEPTH_API int32_t __cdecl UgevrDepth_Shutdown(
    void* d3d12SubmitQueue,
    uint32_t timeoutMs) noexcept;
