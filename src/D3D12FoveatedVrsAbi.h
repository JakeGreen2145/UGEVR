#pragma once

#include <cstdint>

#ifdef UGEVR_BUILD_VRS_ABI
#define UGEVR_VRS_API extern "C" __declspec(dllexport)
#else
#define UGEVR_VRS_API extern "C"
#endif

constexpr uint32_t UGEVR_VRS_ABI_VERSION = 1u;

constexpr int32_t UGEVR_VRS_OK = 0;
constexpr int32_t UGEVR_VRS_INVALID_ARGUMENT = -1;
constexpr int32_t UGEVR_VRS_UNSUPPORTED_VERSION = -2;
constexpr int32_t UGEVR_VRS_STRUCT_SIZE_MISMATCH = -3;
constexpr int32_t UGEVR_VRS_NOT_ACTIVE = -4;
constexpr int32_t UGEVR_VRS_IN_FLIGHT_WORK = -5;
constexpr int32_t UGEVR_VRS_INTERNAL_ERROR = -6;
constexpr int32_t UGEVR_VRS_FAILED = -7;
constexpr int32_t UGEVR_VRS_COMMAND_LIST5_UNSUPPORTED = -9;
constexpr int32_t UGEVR_VRS_HOOK_FAILED = -10;

// Render-thread callback. A null list queries the next Unity frame fence,
// otherwise submit the immutable upload list and return its completion value.
struct UgevrVrsUnityBinding {
    void* fence;
    uint64_t (__cdecl *frame)(void* device, void* fence, void* upload);
    int32_t eventId;
};
struct UgevrVrsSceneEye {
    uint32_t eye, width, height, preset;
    float left, right, up, down;
};
using UgevrVrsEvent = void (__stdcall *)(int32_t, void*);
static_assert(sizeof(UgevrVrsUnityBinding) == sizeof(void*) * 3);
static_assert(sizeof(UgevrVrsSceneEye) == 32);
UGEVR_VRS_API int32_t __cdecl UgevrVrs_EnableSceneHook(
    const UgevrVrsUnityBinding* binding, UgevrVrsEvent* callback) noexcept;
UGEVR_VRS_API uintptr_t __cdecl UgevrVrs_QueueSceneEye(const UgevrVrsSceneEye* eye) noexcept;

namespace ugevr::vrs {
struct VrsCommandSink;
// Internal contract seam. Capability overrides cannot enable hardware calls.
int32_t EnableSceneHook(const UgevrVrsUnityBinding*, UgevrVrsEvent*, const VrsCommandSink*) noexcept;
}

// Preset values matching ugevr::vrs::FoveationPreset:
// 0 = Off, 1 = Conservative, 2 = Balanced, 3 = Performance.
struct UgevrVrsInitConfigAbi {
    uint32_t structSize;
    uint32_t abiVersion;
    uint32_t preset;
    uint32_t eyeGazeExtensionAdvertised;
    uint32_t eyeGazeSystemSupported;
    uint32_t eyeGazeActive;
    uint32_t useCapabilitiesOverride;
    uint32_t overrideTier2Supported;
    uint32_t overrideAdditionalRatesSupported;
    uint32_t overrideTileSize;
};

// Eye packet v1 uses a quaternion. v2 uses the same four floats for
// centerX, centerY, dirtyThreshold and reserved. gazeValid reports active tracking.
struct UgevrVrsPrepareEyeAbi {
    uint32_t structSize;
    uint32_t abiVersion;
    uint32_t eyeIndex;
    uint32_t renderWidth;
    uint32_t renderHeight;
    uint32_t gazeValid;
    float fovAngleLeft;
    float fovAngleRight;
    float fovAngleUp;
    float fovAngleDown;
    float gazeOriX;
    float gazeOriY;
    float gazeOriZ;
    float gazeOriW;
    uint64_t uploadCompletionFenceValue;
};

struct UgevrVrsDiagnosticsAbi {
    uint32_t structSize;
    uint32_t abiVersion;
    uint32_t preset;
    uint32_t active;
    uint32_t tier2Supported;
    uint32_t additionalShadingRatesSupported;
    uint32_t tileSize;
    uint32_t eyeGazeActive;
    uint32_t eyePrepared[2];
    uint32_t eyeUsedEtfr[2];
    float estimatedShadingCostRatio[2];
    uint64_t inFlightResources;
};

static_assert(sizeof(UgevrVrsInitConfigAbi) == 40, "UgevrVrsInitConfigAbi ABI size");
static_assert(sizeof(UgevrVrsPrepareEyeAbi) == 64, "UgevrVrsPrepareEyeAbi ABI size");
static_assert(sizeof(UgevrVrsDiagnosticsAbi) == 64, "UgevrVrsDiagnosticsAbi ABI size");

UGEVR_VRS_API uint32_t __cdecl UgevrVrs_GetAbiVersion() noexcept;
UGEVR_VRS_API int32_t __cdecl UgevrVrs_Initialize(
    void* d3d12Device,
    const UgevrVrsInitConfigAbi* config) noexcept;
UGEVR_VRS_API int32_t __cdecl UgevrVrs_PrepareEye(
    void* d3d12CmdList,
    const UgevrVrsPrepareEyeAbi* input) noexcept;
UGEVR_VRS_API int32_t __cdecl UgevrVrs_BindEye(
    void* d3d12CmdList5,
    uint32_t eyeIndex,
    uint32_t passKind,
    uint64_t drawCompletionFenceValue) noexcept;
UGEVR_VRS_API int32_t __cdecl UgevrVrs_NotifyCompletedFence(
    uint64_t completedFenceValue,
    uint64_t* outRemainingInFlight) noexcept;
UGEVR_VRS_API int32_t __cdecl UgevrVrs_DiscardPendingEyeUpload(
    uint32_t eyeIndex) noexcept;
UGEVR_VRS_API int32_t __cdecl UgevrVrs_InvalidateEye(
    uint32_t eyeIndex) noexcept;
UGEVR_VRS_API int32_t __cdecl UgevrVrs_Shutdown(
    uint64_t completedFenceValue) noexcept;
UGEVR_VRS_API int32_t __cdecl UgevrVrs_ReadDiagnostics(
    UgevrVrsDiagnosticsAbi* outDiagnostics) noexcept;
