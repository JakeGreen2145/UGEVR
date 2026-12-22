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
constexpr int32_t UGEVR_DEPTH_NOT_READY = -8;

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

struct UgevrDepthExtensionSupportAbi {
    uint32_t structSize;
    uint32_t abiVersion;
    uint32_t depthSupported;
    uint32_t spaceWarpSupported;
};

struct UgevrDepthSessionBindingAbi {
    uint32_t structSize;
    uint32_t abiVersion;
    uint32_t optInEnabled;
    uint32_t depthExtensionEnabled;
    uint32_t spaceWarpExtensionEnabled;
    uint32_t expectedWidth;
    uint32_t expectedHeight;
    uint32_t minSceneDrawCalls;
    uint64_t xrSession;
    uint64_t depthSwapchain;
    uint64_t motionSwapchain;
};

struct UgevrDepthAttachResultAbi {
    uint32_t structSize;
    uint32_t abiVersion;
    uint32_t depthAttached;
    uint32_t spaceWarpAttached;
};

struct UgevrDepthD3D11AssembleInputAbi {
    uint32_t structSize;
    uint32_t abiVersion;
    uint32_t depthImageReleasedForFrame;
    uint32_t motionImageReleasedForFrame;
    uint64_t activeSession;
    int64_t predictedDisplayTime;
    int32_t depthRectX;
    int32_t depthRectY;
    int32_t depthRectW;
    int32_t depthRectH;
    int32_t motionRectX;
    int32_t motionRectY;
    int32_t motionRectW;
    int32_t motionRectH;
    uint32_t depthWidth[2];
    uint32_t depthHeight[2];
    float nearMeters[2];
    float farMeters[2];
    uint32_t reversedZ[2];
    uint32_t depthValid[2];
    uint32_t motionWidth[2];
    uint32_t motionHeight[2];
    uint32_t motionDxgiFormat[2];
    uint32_t motionEncoding[2];
    uint32_t motionValid[2];
    float deltaQx;
    float deltaQy;
    float deltaQz;
    float deltaQw;
    float deltaPx;
    float deltaPy;
    float deltaPz;
    uint32_t frameSkip;
};

static_assert(sizeof(UgevrDepthSubmitConfigAbi) == 32, "UgevrDepthSubmitConfigAbi ABI size");
static_assert(sizeof(UgevrDepthSubmitDiagnosticsAbi) == 72, "UgevrDepthSubmitDiagnosticsAbi ABI size");
static_assert(sizeof(UgevrDepthExtensionSupportAbi) == 16, "UgevrDepthExtensionSupportAbi ABI size");
static_assert(sizeof(UgevrDepthSessionBindingAbi) == 56, "UgevrDepthSessionBindingAbi ABI size");
static_assert(sizeof(UgevrDepthAttachResultAbi) == 16, "UgevrDepthAttachResultAbi ABI size");
static_assert(sizeof(UgevrDepthD3D11AssembleInputAbi) == 184, "UgevrDepthD3D11AssembleInputAbi ABI size");

// Existing coordinator C-ABI exports (100% backward compatible).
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

// Session-provider C-ABI exports (extension discovery, session binding, and layer assembly).
UGEVR_DEPTH_API int32_t __cdecl UgevrDepth_DiscoverExtensions(
    const void* xrExtensionProperties,
    uint32_t propertyCount,
    UgevrDepthExtensionSupportAbi* outSupport) noexcept;
UGEVR_DEPTH_API int32_t __cdecl UgevrDepth_SessionBindD3D11(
    void* d3d11Device,
    const UgevrDepthSessionBindingAbi* binding) noexcept;
UGEVR_DEPTH_API int32_t __cdecl UgevrDepth_SessionBindD3D12(
    void* d3d12Device,
    void* d3d12SubmitQueue,
    const UgevrDepthSessionBindingAbi* binding) noexcept;
UGEVR_DEPTH_API int32_t __cdecl UgevrDepth_SessionAssembleD3D11Layers(
    const UgevrDepthD3D11AssembleInputAbi* input,
    void* projectionViews2,
    UgevrDepthAttachResultAbi* outResult) noexcept;
UGEVR_DEPTH_API int32_t __cdecl UgevrDepth_SessionAssembleD3D12Layers(
    uint64_t activeSession,
    uint64_t frameGeneration,
    uint64_t frameNumber,
    int64_t displayTime,
    void* projectionViews2,
    UgevrDepthAttachResultAbi* outResult) noexcept;
UGEVR_DEPTH_API int32_t __cdecl UgevrDepth_SessionReadDiagnostics(
    UgevrDepthSubmitDiagnosticsAbi* outDiagnostics) noexcept;
UGEVR_DEPTH_API int32_t __cdecl UgevrDepth_SessionShutdown(
    void* d3d12SubmitQueueOverride,
    uint32_t timeoutMs) noexcept;
