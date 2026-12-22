#pragma once

#include <cstdint>

#ifndef _M_X64
#error Il2CppCameraRigAbi requires Windows x64
#endif

#ifdef UGEVR_IL2CPP_CAMERA_RIG_ABI_EXPORTS
#define UGEVR_IL2CPP_RIG_API extern "C" __declspec(dllexport)
#else
#define UGEVR_IL2CPP_RIG_API extern "C"
#endif

constexpr uint32_t UGEVR_IL2CPP_CAMERA_RIG_ABI_VERSION = 1u;

enum UgevrIl2CppRigStatus : int32_t {
    UgevrIl2CppRig_Ok = 0,
    UgevrIl2CppRig_NotInitialized = 1,
    UgevrIl2CppRig_AlreadyInitialized = 2,
    UgevrIl2CppRig_ShuttingDown = 3,
    UgevrIl2CppRig_WrongThread = 4,
    UgevrIl2CppRig_InvalidArgument = 5,
    UgevrIl2CppRig_InvalidValue = 6,
    UgevrIl2CppRig_AbiVersionMismatch = 7,
    UgevrIl2CppRig_StructSizeMismatch = 8,
    UgevrIl2CppRig_MissingCapabilities = 9,
    UgevrIl2CppRig_InvalidObjectType = 10,
    UgevrIl2CppRig_DestroyedObject = 11,
    UgevrIl2CppRig_ReadFault = 12,
    UgevrIl2CppRig_CapacityReached = 13,
    UgevrIl2CppRig_NotTracked = 14,
    UgevrIl2CppRig_WriteVerificationFailed = 15,
    UgevrIl2CppRig_AllocationFailed = 16,
    UgevrIl2CppRig_OutOfMemory = 17,
    UgevrIl2CppRig_InternalError = 18,
    UgevrIl2CppRig_Busy = 19,
};

struct UgevrIl2CppRigInitParams {
    uint32_t structSize;
    uint32_t abiVersion;
    void* gameAssemblyModule;
    // 0 = Auto-detect, 1 = Direct2018To2023, 2 = Marshalled6000.
    uint32_t abiOverride;
    uint32_t reserved;
};
static_assert(sizeof(UgevrIl2CppRigInitParams) == 24u, "UgevrIl2CppRigInitParams layout mismatch");

struct UgevrIl2CppRigPoseC {
    float posX;
    float posY;
    float posZ;
    float rotX;
    float rotY;
    float rotZ;
    float rotW;
};
static_assert(sizeof(UgevrIl2CppRigPoseC) == 28u, "UgevrIl2CppRigPoseC layout mismatch");

struct UgevrIl2CppRigRestoreSummaryC {
    uint32_t structSize;
    uint32_t abiVersion;
    uint32_t attemptedCount;
    uint32_t restoredCount;
    uint32_t skippedDestroyedCount;
    uint32_t faultCount;
};
static_assert(sizeof(UgevrIl2CppRigRestoreSummaryC) == 24u, "UgevrIl2CppRigRestoreSummaryC layout mismatch");

struct UgevrIl2CppRigDiagnosticsC {
    uint32_t structSize;
    uint32_t abiVersion;
    uint32_t ownerThreadId;
    uint32_t abiMode;
    uint32_t resolvedIcallCount;
    uint32_t trackedMountCount;
    uint8_t initialized;
    uint8_t shuttingDown;
    uint8_t hasWorldRead;
    uint8_t hasWorldWrite;
    uint8_t hasLocalRead;
    uint8_t hasLocalWrite;
    uint8_t supportsReversibleWorldWrite;
    uint8_t supportsReversibleLocalWrite;
    uint64_t totalPoseReads;
    uint64_t totalPoseWrites;
    uint64_t totalRestorations;
    uint64_t destroyedSkips;
    uint64_t readFaults;
    uint64_t verificationFailures;
};
static_assert(sizeof(UgevrIl2CppRigDiagnosticsC) == 80u, "UgevrIl2CppRigDiagnosticsC layout mismatch");

// Version-gated, noexcept C-ABI surface for stripped-IL2CPP 6DOF UnityEngine.Transform pose bridge.
// Zero DllMain, zero static constructors/destructors, zero global hooks.
UGEVR_IL2CPP_RIG_API uint32_t __cdecl UgevrIl2CppRig_GetAbiVersion() noexcept;

UGEVR_IL2CPP_RIG_API int32_t __cdecl UgevrIl2CppRig_Initialize(
    const UgevrIl2CppRigInitParams* params) noexcept;

UGEVR_IL2CPP_RIG_API int32_t __cdecl UgevrIl2CppRig_Shutdown() noexcept;

UGEVR_IL2CPP_RIG_API int32_t __cdecl UgevrIl2CppRig_ReadDiagnostics(
    UgevrIl2CppRigDiagnosticsC* outDiagnostics) noexcept;

UGEVR_IL2CPP_RIG_API int32_t __cdecl UgevrIl2CppRig_ReadWorldPose(
    void* transformObject,
    UgevrIl2CppRigPoseC* outPose) noexcept;

UGEVR_IL2CPP_RIG_API int32_t __cdecl UgevrIl2CppRig_ReadLocalPose(
    void* transformObject,
    UgevrIl2CppRigPoseC* outPose) noexcept;

UGEVR_IL2CPP_RIG_API int32_t __cdecl UgevrIl2CppRig_WriteWorldPose(
    void* transformObject,
    const UgevrIl2CppRigPoseC* pose) noexcept;

UGEVR_IL2CPP_RIG_API int32_t __cdecl UgevrIl2CppRig_WriteLocalPose(
    void* transformObject,
    const UgevrIl2CppRigPoseC* pose) noexcept;

UGEVR_IL2CPP_RIG_API int32_t __cdecl UgevrIl2CppRig_RestoreMount(
    void* transformObject) noexcept;

UGEVR_IL2CPP_RIG_API int32_t __cdecl UgevrIl2CppRig_RestoreAll(
    UgevrIl2CppRigRestoreSummaryC* outSummary) noexcept;
