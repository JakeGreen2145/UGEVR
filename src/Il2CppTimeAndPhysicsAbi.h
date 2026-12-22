#pragma once

#include <cstdint>

#ifndef _M_X64
#error Il2CppTimeAndPhysicsAbi requires Windows x64
#endif

#ifdef UGEVR_IL2CPP_TIME_PHYSICS_ABI_EXPORTS
#define UGEVR_IL2CPP_TIME_API extern "C" __declspec(dllexport)
#else
#define UGEVR_IL2CPP_TIME_API extern "C"
#endif

constexpr uint32_t UGEVR_IL2CPP_TIME_PHYSICS_ABI_VERSION = 1u;

enum UgevrIl2CppTimeStatus : int32_t {
    UgevrIl2CppTime_Ok = 0,
    UgevrIl2CppTime_NotInitialized = 1,
    UgevrIl2CppTime_AlreadyInitialized = 2,
    UgevrIl2CppTime_ShuttingDown = 3,
    UgevrIl2CppTime_WrongThread = 4,
    UgevrIl2CppTime_InvalidArgument = 5,
    UgevrIl2CppTime_InvalidValue = 6,
    UgevrIl2CppTime_AbiVersionMismatch = 7,
    UgevrIl2CppTime_StructSizeMismatch = 8,
    UgevrIl2CppTime_MissingCapabilities = 9,
    UgevrIl2CppTime_ReadFault = 10,
    UgevrIl2CppTime_WriteVerificationFailed = 11,
    UgevrIl2CppTime_OutOfMemory = 12,
    UgevrIl2CppTime_InternalError = 13,
    UgevrIl2CppTime_Busy = 14,
};

struct UgevrIl2CppTimeInitParams {
    uint32_t structSize;
    uint32_t abiVersion;
    void* gameAssemblyModule;
    // 0 = Auto-detect, 1 = Direct2018To2023, 2 = Marshalled6000.
    uint32_t abiOverride;
    uint32_t reserved;
};
static_assert(sizeof(UgevrIl2CppTimeInitParams) == 24u, "UgevrIl2CppTimeInitParams layout mismatch");

struct UgevrIl2CppTimeTelemetryC {
    uint32_t structSize;
    uint32_t abiVersion;
    float deltaTime;
    float unscaledDeltaTime;
    float fixedDeltaTime;
    float timeScale;
    int32_t frameCount;
    uint8_t hasDeltaTime;
    uint8_t hasUnscaledDeltaTime;
    uint8_t hasFixedDeltaTime;
    uint8_t hasTimeScale;
    uint8_t hasFrameCount;
    uint8_t reserved[3];
};
static_assert(sizeof(UgevrIl2CppTimeTelemetryC) == 36u, "UgevrIl2CppTimeTelemetryC layout mismatch");

struct UgevrIl2CppTimeDiagnosticsC {
    uint32_t structSize;
    uint32_t abiVersion;
    uint32_t ownerThreadId;
    uint32_t abiMode;
    uint32_t resolvedIcallCount;
    float originalFixedDeltaTime;
    float appliedFixedDeltaTime;
    uint8_t initialized;
    uint8_t shuttingDown;
    uint8_t hasGetDeltaTime;
    uint8_t hasGetUnscaledDeltaTime;
    uint8_t hasGetFixedDeltaTime;
    uint8_t hasSetFixedDeltaTime;
    uint8_t hasGetTimeScale;
    uint8_t hasGetFrameCount;
    uint8_t supportsTelemetry;
    uint8_t supportsReversibleFixedDeltaTime;
    uint8_t overrideActive;
    uint8_t reserved;
    uint64_t totalTelemetryReads;
    uint64_t totalFixedDeltaWrites;
    uint64_t totalRestorations;
    uint64_t readFaults;
    uint64_t verificationFailures;
};
static_assert(sizeof(UgevrIl2CppTimeDiagnosticsC) == 80u, "UgevrIl2CppTimeDiagnosticsC layout mismatch");

// Version-gated, noexcept C-ABI surface for stripped-IL2CPP UnityEngine.Time telemetry
// and reversible VR-refresh-aligned fixedDeltaTime control.
// Zero DllMain, zero static constructors/destructors, zero global hooks.
UGEVR_IL2CPP_TIME_API uint32_t __cdecl UgevrIl2CppTime_GetAbiVersion() noexcept;

UGEVR_IL2CPP_TIME_API int32_t __cdecl UgevrIl2CppTime_Initialize(
    const UgevrIl2CppTimeInitParams* params) noexcept;

UGEVR_IL2CPP_TIME_API int32_t __cdecl UgevrIl2CppTime_Shutdown() noexcept;

UGEVR_IL2CPP_TIME_API int32_t __cdecl UgevrIl2CppTime_ReadDiagnostics(
    UgevrIl2CppTimeDiagnosticsC* outDiagnostics) noexcept;

UGEVR_IL2CPP_TIME_API int32_t __cdecl UgevrIl2CppTime_ReadTelemetry(
    UgevrIl2CppTimeTelemetryC* outTelemetry) noexcept;

UGEVR_IL2CPP_TIME_API int32_t __cdecl UgevrIl2CppTime_ApplyFixedDeltaTime(
    float targetSeconds) noexcept;

UGEVR_IL2CPP_TIME_API int32_t __cdecl UgevrIl2CppTime_ApplyRefreshRateHz(
    float refreshHz) noexcept;

UGEVR_IL2CPP_TIME_API int32_t __cdecl UgevrIl2CppTime_RestoreFixedDeltaTime() noexcept;
