#ifndef UGEVR_IL2CPP_TIME_PHYSICS_ABI_EXPORTS
#define UGEVR_IL2CPP_TIME_PHYSICS_ABI_EXPORTS
#endif
#include "Il2CppTimeAndPhysicsAbi.h"

#include "Il2CppTimeAndPhysicsBridge.h"
#include "Il2CppAbiSupport.h"

namespace {

using namespace ugevr::il2cpp;

struct AbiTimeState {
    // Declared in dependency order so destruction tears down time -> runtimeApi.
    Il2CppRuntimeApi runtimeApi{};
    Il2CppTimeAndPhysicsBridge time{};
    uint32_t ownerThreadId = 0u;
    bool shuttingDown = false;

    UgevrIl2CppTimeStatus DuplicateInitStatus() const noexcept {
        return shuttingDown ? UgevrIl2CppTime_ShuttingDown : UgevrIl2CppTime_AlreadyInitialized;
    }
};

AbiModule<AbiTimeState, UgevrIl2CppTimeStatus> abi{
    UGEVR_IL2CPP_TIME_PHYSICS_ABI_VERSION, UgevrIl2CppTime_Ok,
    UgevrIl2CppTime_InvalidArgument, UgevrIl2CppTime_AbiVersionMismatch, UgevrIl2CppTime_StructSizeMismatch,
    UgevrIl2CppTime_Busy, UgevrIl2CppTime_NotInitialized, UgevrIl2CppTime_WrongThread,
    UgevrIl2CppTime_OutOfMemory, UgevrIl2CppTime_MissingCapabilities, UgevrIl2CppTime_InternalError
};

UgevrIl2CppTimeStatus MapTimeStatus(Il2CppTimeStatus st) noexcept {
    switch (st) {
    case Il2CppTimeStatus::Ok: return UgevrIl2CppTime_Ok;
    case Il2CppTimeStatus::NotInitialized: return UgevrIl2CppTime_NotInitialized;
    case Il2CppTimeStatus::WrongThread: return UgevrIl2CppTime_WrongThread;
    case Il2CppTimeStatus::InvalidArgument: return UgevrIl2CppTime_InvalidArgument;
    case Il2CppTimeStatus::InvalidValue: return UgevrIl2CppTime_InvalidValue;
    case Il2CppTimeStatus::MissingExport: return UgevrIl2CppTime_MissingCapabilities;
    case Il2CppTimeStatus::ReadFault: return UgevrIl2CppTime_ReadFault;
    case Il2CppTimeStatus::WriteVerificationFailed: return UgevrIl2CppTime_WriteVerificationFailed;
    default: return UgevrIl2CppTime_InternalError;
    }
}

void CopyTelemetryToC(const Il2CppTimeTelemetry& src, UgevrIl2CppTimeTelemetryC& dst) noexcept {
    dst.deltaTime = src.deltaTime;
    dst.unscaledDeltaTime = src.unscaledDeltaTime;
    dst.fixedDeltaTime = src.fixedDeltaTime;
    dst.timeScale = src.timeScale;
    dst.frameCount = src.frameCount;
    dst.hasDeltaTime = src.hasDeltaTime ? 1u : 0u;
    dst.hasUnscaledDeltaTime = src.hasUnscaledDeltaTime ? 1u : 0u;
    dst.hasFixedDeltaTime = src.hasFixedDeltaTime ? 1u : 0u;
    dst.hasTimeScale = src.hasTimeScale ? 1u : 0u;
    dst.hasFrameCount = src.hasFrameCount ? 1u : 0u;
    dst.reserved[0] = 0u;
    dst.reserved[1] = 0u;
    dst.reserved[2] = 0u;
}

} // namespace

UGEVR_IL2CPP_TIME_API uint32_t __cdecl UgevrIl2CppTime_GetAbiVersion() noexcept {
    return UGEVR_IL2CPP_TIME_PHYSICS_ABI_VERSION;
}

UGEVR_IL2CPP_TIME_API int32_t __cdecl UgevrIl2CppTime_Initialize(
    const UgevrIl2CppTimeInitParams* params) noexcept {
    if (const auto status = abi.ValidateInit(params); status != UgevrIl2CppTime_Ok) return status;
    if (params->abiOverride > static_cast<uint32_t>(Il2CppTimeAbiMode::Marshalled6000)) {
        return UgevrIl2CppTime_InvalidValue;
    }
    return abi.Initialize(params->gameAssemblyModule, [&](AbiTimeState* state) {
        const auto modeOverride = static_cast<Il2CppTimeAbiMode>(params->abiOverride);
        const Il2CppTimeStatus timeSt = state->time.Initialize(state->runtimeApi, modeOverride);
        return MapTimeStatus(timeSt);
    });
}

UGEVR_IL2CPP_TIME_API int32_t __cdecl UgevrIl2CppTime_Shutdown() noexcept {
    return abi.Shutdown([](AbiTimeState* state) {
        state->shuttingDown = true;
        return MapTimeStatus(state->time.Reset());
    });
}

UGEVR_IL2CPP_TIME_API int32_t __cdecl UgevrIl2CppTime_ReadDiagnostics(
    UgevrIl2CppTimeDiagnosticsC* outDiagnostics) noexcept {
    return abi.ReadDiagnostics(outDiagnostics, [&](AbiTimeState* state) {
        const auto& d = state->time.Diagnostics();
        outDiagnostics->abiMode = static_cast<uint32_t>(d.abiMode);
        outDiagnostics->resolvedIcallCount = d.resolvedIcallCount;
        outDiagnostics->originalFixedDeltaTime = d.originalFixedDeltaTime;
        outDiagnostics->appliedFixedDeltaTime = d.appliedFixedDeltaTime;
        outDiagnostics->initialized = d.initialized ? 1u : 0u;
        outDiagnostics->shuttingDown = state->shuttingDown ? 1u : 0u;
        outDiagnostics->hasGetDeltaTime = d.hasGetDeltaTime ? 1u : 0u;
        outDiagnostics->hasGetUnscaledDeltaTime = d.hasGetUnscaledDeltaTime ? 1u : 0u;
        outDiagnostics->hasGetFixedDeltaTime = d.hasGetFixedDeltaTime ? 1u : 0u;
        outDiagnostics->hasSetFixedDeltaTime = d.hasSetFixedDeltaTime ? 1u : 0u;
        outDiagnostics->hasGetTimeScale = d.hasGetTimeScale ? 1u : 0u;
        outDiagnostics->hasGetFrameCount = d.hasGetFrameCount ? 1u : 0u;
        outDiagnostics->supportsTelemetry = d.supportsTelemetry ? 1u : 0u;
        outDiagnostics->supportsReversibleFixedDeltaTime = d.supportsReversibleFixedDeltaTime ? 1u : 0u;
        outDiagnostics->overrideActive = d.overrideActive ? 1u : 0u;
        outDiagnostics->totalTelemetryReads = d.totalTelemetryReads;
        outDiagnostics->totalFixedDeltaWrites = d.totalFixedDeltaWrites;
        outDiagnostics->totalRestorations = d.totalRestorations;
        outDiagnostics->readFaults = d.readFaults;
        outDiagnostics->verificationFailures = d.verificationFailures;
    });
}

UGEVR_IL2CPP_TIME_API int32_t __cdecl UgevrIl2CppTime_ReadTelemetry(
    UgevrIl2CppTimeTelemetryC* outTelemetry) noexcept {
    return abi.Read(outTelemetry, [&](AbiTimeState* state) {
        Il2CppTimeTelemetry tel;
        const Il2CppTimeStatus st = state->time.ReadTelemetry(&tel);
        if (st != Il2CppTimeStatus::Ok) {
            return MapTimeStatus(st);
        }

        CopyTelemetryToC(tel, *outTelemetry);
        return UgevrIl2CppTime_Ok;
    });
}

UGEVR_IL2CPP_TIME_API int32_t __cdecl UgevrIl2CppTime_ApplyFixedDeltaTime(
    float targetSeconds) noexcept {
    if (!Il2CppTimeAndPhysicsBridge::IsValidFixedDeltaTime(targetSeconds)) {
        return UgevrIl2CppTime_InvalidValue;
    }
    return abi.Invoke([&](AbiTimeState* state) {
        if (state->shuttingDown) return UgevrIl2CppTime_ShuttingDown;

        const Il2CppTimeStatus st = state->time.ApplyFixedDeltaTime(targetSeconds);
        return MapTimeStatus(st);
    });
}

UGEVR_IL2CPP_TIME_API int32_t __cdecl UgevrIl2CppTime_ApplyRefreshRateHz(
    float refreshHz) noexcept {
    if (!Il2CppTimeAndPhysicsBridge::IsValidRefreshHz(refreshHz)) {
        return UgevrIl2CppTime_InvalidValue;
    }
    return abi.Invoke([&](AbiTimeState* state) {
        if (state->shuttingDown) return UgevrIl2CppTime_ShuttingDown;

        const Il2CppTimeStatus st = state->time.ApplyRefreshRateHz(refreshHz);
        return MapTimeStatus(st);
    });
}

UGEVR_IL2CPP_TIME_API int32_t __cdecl UgevrIl2CppTime_RestoreFixedDeltaTime() noexcept {
    return abi.Invoke([&](AbiTimeState* state) {
        const Il2CppTimeStatus st = state->time.RestoreFixedDeltaTime();
        return MapTimeStatus(st);
    });
}
