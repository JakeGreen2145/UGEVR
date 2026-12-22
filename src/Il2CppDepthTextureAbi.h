#pragma once

#include <cstdint>

#ifndef _M_X64
#error Il2CppDepthTextureAbi requires Windows x64
#endif

#ifdef UGEVR_IL2CPP_DEPTH_TEXTURE_ABI_EXPORTS
#define UGEVR_IL2CPP_DEPTH_API extern "C" __declspec(dllexport)
#else
#define UGEVR_IL2CPP_DEPTH_API extern "C"
#endif

constexpr uint32_t UGEVR_IL2CPP_DEPTH_TEXTURE_ABI_VERSION = 1u;

enum UgevrIl2CppDepthStatus : int32_t {
    UgevrIl2CppDepth_Ok = 0,
    UgevrIl2CppDepth_NotInitialized = 1,
    UgevrIl2CppDepth_AlreadyInitialized = 2,
    UgevrIl2CppDepth_ShuttingDown = 3,
    UgevrIl2CppDepth_WrongThread = 4,
    UgevrIl2CppDepth_InvalidArgument = 5,
    UgevrIl2CppDepth_InvalidValue = 6,
    UgevrIl2CppDepth_AbiVersionMismatch = 7,
    UgevrIl2CppDepth_StructSizeMismatch = 8,
    UgevrIl2CppDepth_MissingCapabilities = 9,
    UgevrIl2CppDepth_InvalidObjectType = 10,
    UgevrIl2CppDepth_DestroyedObject = 11,
    UgevrIl2CppDepth_ReadFault = 12,
    UgevrIl2CppDepth_CapacityReached = 13,
    UgevrIl2CppDepth_NotTracked = 14,
    UgevrIl2CppDepth_WriteVerificationFailed = 15,
    UgevrIl2CppDepth_AllocationFailed = 16,
    UgevrIl2CppDepth_OutOfMemory = 17,
    UgevrIl2CppDepth_InternalError = 18,
    UgevrIl2CppDepth_Busy = 19,
};

struct UgevrIl2CppDepthInitParams {
    uint32_t structSize;
    uint32_t abiVersion;
    void* gameAssemblyModule;
    // 0 = Auto-detect, 1 = Direct2018To2023, 2 = Marshalled6000.
    uint32_t abiOverride;
    uint32_t reserved;
    void* marshalObject;
    void* marshalUser;
};
static_assert(sizeof(UgevrIl2CppDepthInitParams) == 40u, "UgevrIl2CppDepthInitParams layout mismatch");

struct UgevrIl2CppDepthGlobalTexInfoC {
    void* managedObject;
    void* unityNativePtr;
    void* nativeGpuTexturePtr;
    int32_t width;
    int32_t height;
    uint8_t available;
    uint8_t reserved[7];
};
static_assert(sizeof(UgevrIl2CppDepthGlobalTexInfoC) == 40u, "UgevrIl2CppDepthGlobalTexInfoC layout mismatch");

struct UgevrIl2CppDepthGlobalSnapshotC {
    uint32_t structSize;
    uint32_t abiVersion;
    int32_t depthPropertyId;
    int32_t motionVectorsPropertyId;
    UgevrIl2CppDepthGlobalTexInfoC depthTexture;
    UgevrIl2CppDepthGlobalTexInfoC motionVectorsTexture;
};
static_assert(sizeof(UgevrIl2CppDepthGlobalSnapshotC) == 96u, "UgevrIl2CppDepthGlobalSnapshotC layout mismatch");

struct UgevrIl2CppDepthRestoreSummaryC {
    uint32_t structSize;
    uint32_t abiVersion;
    uint32_t attemptedCount;
    uint32_t restoredCount;
    uint32_t skippedDestroyedOrReplacedCount;
    uint32_t faultCount;
};
static_assert(sizeof(UgevrIl2CppDepthRestoreSummaryC) == 24u, "UgevrIl2CppDepthRestoreSummaryC layout mismatch");

struct UgevrIl2CppDepthDiagnosticsC {
    uint32_t structSize;
    uint32_t abiVersion;
    uint32_t ownerThreadId;
    uint32_t abiMode;
    uint32_t resolvedIcallCount;
    uint32_t trackedCameraCount;
    int32_t depthPropertyId;
    int32_t motionVectorsPropertyId;
    uint8_t initialized;
    uint8_t shuttingDown;
    uint8_t hasGetDepthTextureMode;
    uint8_t hasSetDepthTextureMode;
    uint8_t hasPropertyToId;
    uint8_t hasGetGlobalTexture;
    uint8_t hasGetNativeTexturePtr;
    uint8_t hasTextureDimensions;
    uint8_t supportsDepthModeControl;
    uint8_t supportsGlobalTextureQuery;
    uint8_t reserved[6];
    uint64_t totalModeReads;
    uint64_t totalModeWrites;
    uint64_t totalRestorations;
    uint64_t totalTextureQueries;
    uint64_t destroyedOrReplacedSkips;
    uint64_t readFaults;
    uint64_t verificationFailures;
};
static_assert(sizeof(UgevrIl2CppDepthDiagnosticsC) == 104u, "UgevrIl2CppDepthDiagnosticsC layout mismatch");

// Version-gated, noexcept C-ABI surface for stripped-IL2CPP Camera.depthTextureMode control
// and global _CameraDepthTexture / _CameraMotionVectorsTexture native GPU texture discovery.
// Zero DllMain, zero static constructors/destructors, zero global hooks.
UGEVR_IL2CPP_DEPTH_API uint32_t __cdecl UgevrIl2CppDepth_GetAbiVersion() noexcept;

UGEVR_IL2CPP_DEPTH_API int32_t __cdecl UgevrIl2CppDepth_Initialize(
    const UgevrIl2CppDepthInitParams* params) noexcept;

UGEVR_IL2CPP_DEPTH_API int32_t __cdecl UgevrIl2CppDepth_Shutdown() noexcept;

UGEVR_IL2CPP_DEPTH_API int32_t __cdecl UgevrIl2CppDepth_ReadDiagnostics(
    UgevrIl2CppDepthDiagnosticsC* outDiagnostics) noexcept;

UGEVR_IL2CPP_DEPTH_API int32_t __cdecl UgevrIl2CppDepth_ReadDepthTextureMode(
    void* cameraObject,
    uint32_t* outModeFlags) noexcept;

UGEVR_IL2CPP_DEPTH_API int32_t __cdecl UgevrIl2CppDepth_ConfigureDepthTextureMode(
    void* cameraObject,
    uint32_t modeFlags,
    uint8_t replaceExisting) noexcept;

UGEVR_IL2CPP_DEPTH_API int32_t __cdecl UgevrIl2CppDepth_RestoreCamera(
    void* cameraObject) noexcept;

UGEVR_IL2CPP_DEPTH_API int32_t __cdecl UgevrIl2CppDepth_RestoreAll(
    UgevrIl2CppDepthRestoreSummaryC* outSummary) noexcept;

UGEVR_IL2CPP_DEPTH_API int32_t __cdecl UgevrIl2CppDepth_QueryGlobalTextures(
    UgevrIl2CppDepthGlobalSnapshotC* outSnapshot) noexcept;
