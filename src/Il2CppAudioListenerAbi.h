#pragma once

#include <cstdint>

#ifndef _M_X64
#error Il2CppAudioListenerAbi requires Windows x64
#endif

#ifdef UGEVR_IL2CPP_AUDIO_LISTENER_ABI_EXPORTS
#define UGEVR_IL2CPP_AUDIO_API extern "C" __declspec(dllexport)
#else
#define UGEVR_IL2CPP_AUDIO_API extern "C"
#endif

constexpr uint32_t UGEVR_IL2CPP_AUDIO_LISTENER_ABI_VERSION = 1u;

enum UgevrIl2CppAudioStatus : int32_t {
    UgevrIl2CppAudio_Ok = 0,
    UgevrIl2CppAudio_NotInitialized = 1,
    UgevrIl2CppAudio_AlreadyInitialized = 2,
    UgevrIl2CppAudio_ShuttingDown = 3,
    UgevrIl2CppAudio_WrongThread = 4,
    UgevrIl2CppAudio_InvalidArgument = 5,
    UgevrIl2CppAudio_InvalidValue = 6,
    UgevrIl2CppAudio_AbiVersionMismatch = 7,
    UgevrIl2CppAudio_StructSizeMismatch = 8,
    UgevrIl2CppAudio_MissingCapabilities = 9,
    UgevrIl2CppAudio_InvalidObjectType = 10,
    UgevrIl2CppAudio_DestroyedObject = 11,
    UgevrIl2CppAudio_NoActiveListener = 12,
    UgevrIl2CppAudio_ReadFault = 13,
    UgevrIl2CppAudio_CapacityReached = 14,
    UgevrIl2CppAudio_NotTracked = 15,
    UgevrIl2CppAudio_WriteVerificationFailed = 16,
    UgevrIl2CppAudio_AllocationFailed = 17,
    UgevrIl2CppAudio_OutOfMemory = 18,
    UgevrIl2CppAudio_InternalError = 19,
    UgevrIl2CppAudio_Busy = 20,
};

struct UgevrIl2CppAudioInitParams {
    uint32_t structSize;
    uint32_t abiVersion;
    void* gameAssemblyModule;
    // 0 = Auto-detect, 1 = Direct2018To2023, 2 = Marshalled6000.
    uint32_t abiOverride;
    // 0 = default (32 bytes); otherwise explicit Il2CppArray data offset in [16, 128].
    uint32_t arrayDataOffset;
    void* marshalObject;
    void* marshalUser;
};
static_assert(sizeof(UgevrIl2CppAudioInitParams) == 40u, "UgevrIl2CppAudioInitParams layout mismatch");

struct UgevrIl2CppAudioPoseC {
    float posX;
    float posY;
    float posZ;
    float rotX;
    float rotY;
    float rotZ;
    float rotW;
};
static_assert(sizeof(UgevrIl2CppAudioPoseC) == 28u, "UgevrIl2CppAudioPoseC layout mismatch");

struct UgevrIl2CppAudioListenerInfoC {
    uint32_t structSize;
    uint32_t abiVersion;
    void* listenerObject;
    void* listenerNativePtr;
    void* transformObject;
    void* transformNativePtr;
    UgevrIl2CppAudioPoseC worldPose;
    uint8_t found;
    uint8_t isActiveAndEnabled;
    uint8_t reserved[2];
};
static_assert(sizeof(UgevrIl2CppAudioListenerInfoC) == 72u, "UgevrIl2CppAudioListenerInfoC layout mismatch");

struct UgevrIl2CppAudioRestoreSummaryC {
    uint32_t structSize;
    uint32_t abiVersion;
    uint32_t attemptedCount;
    uint32_t restoredCount;
    uint32_t skippedDestroyedOrReplacedCount;
    uint32_t faultCount;
};
static_assert(sizeof(UgevrIl2CppAudioRestoreSummaryC) == 24u, "UgevrIl2CppAudioRestoreSummaryC layout mismatch");

struct UgevrIl2CppAudioDiagnosticsC {
    uint32_t structSize;
    uint32_t abiVersion;
    uint32_t ownerThreadId;
    uint32_t abiMode;
    uint32_t resolvedIcallCount;
    uint32_t trackedListenerCount;
    uint8_t initialized;
    uint8_t shuttingDown;
    uint8_t hasFindObjectsOfType;
    uint8_t hasIsActiveAndEnabled;
    uint8_t hasGetTransform;
    uint8_t hasWorldPoseRead;
    uint8_t hasWorldPoseWrite;
    uint8_t supportsDiscovery;
    uint8_t supportsReversibleSync;
    uint8_t reserved[7];
    uint64_t discoveryScans;
    uint64_t totalPoseReads;
    uint64_t totalPoseSyncs;
    uint64_t totalRestorations;
    uint64_t destroyedOrReplacedSkips;
    uint64_t readFaults;
    uint64_t verificationFailures;
};
static_assert(sizeof(UgevrIl2CppAudioDiagnosticsC) == 96u, "UgevrIl2CppAudioDiagnosticsC layout mismatch");

// Version-gated, noexcept C-ABI surface for stripped-IL2CPP UnityEngine.AudioListener
// discovery and reversible 6DOF HMD world-pose synchronization.
// Zero DllMain, zero static constructors/destructors, zero global hooks.
UGEVR_IL2CPP_AUDIO_API uint32_t __cdecl UgevrIl2CppAudio_GetAbiVersion() noexcept;

UGEVR_IL2CPP_AUDIO_API int32_t __cdecl UgevrIl2CppAudio_Initialize(
    const UgevrIl2CppAudioInitParams* params) noexcept;

UGEVR_IL2CPP_AUDIO_API int32_t __cdecl UgevrIl2CppAudio_Shutdown() noexcept;

UGEVR_IL2CPP_AUDIO_API int32_t __cdecl UgevrIl2CppAudio_ReadDiagnostics(
    UgevrIl2CppAudioDiagnosticsC* outDiagnostics) noexcept;

UGEVR_IL2CPP_AUDIO_API int32_t __cdecl UgevrIl2CppAudio_DiscoverActiveListener(
    uint8_t forceRediscover,
    UgevrIl2CppAudioListenerInfoC* outInfo) noexcept;

UGEVR_IL2CPP_AUDIO_API int32_t __cdecl UgevrIl2CppAudio_ReadListenerPose(
    void* listenerObject,
    UgevrIl2CppAudioPoseC* outPose) noexcept;

UGEVR_IL2CPP_AUDIO_API int32_t __cdecl UgevrIl2CppAudio_SyncActiveListenerPose(
    const UgevrIl2CppAudioPoseC* hmdWorldPose,
    uint8_t forceRediscover,
    UgevrIl2CppAudioListenerInfoC* outSyncedInfo) noexcept;

UGEVR_IL2CPP_AUDIO_API int32_t __cdecl UgevrIl2CppAudio_SyncListenerPose(
    void* listenerObject,
    const UgevrIl2CppAudioPoseC* hmdWorldPose) noexcept;

UGEVR_IL2CPP_AUDIO_API int32_t __cdecl UgevrIl2CppAudio_RestoreListener(
    void* listenerObject) noexcept;

UGEVR_IL2CPP_AUDIO_API int32_t __cdecl UgevrIl2CppAudio_RestoreAll(
    UgevrIl2CppAudioRestoreSummaryC* outSummary) noexcept;
