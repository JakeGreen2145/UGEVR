#ifndef UGEVR_IL2CPP_TIME_PHYSICS_ABI_EXPORTS
#define UGEVR_IL2CPP_TIME_PHYSICS_ABI_EXPORTS
#endif
#include "Il2CppTimeAndPhysicsAbi.h"

#include "Il2CppTimeAndPhysicsBridge.h"

#include <atomic>
#include <cstring>
#include <new>

namespace {

using namespace ugevr::il2cpp;

struct AbiTimeState {
    // Declared in dependency order so destruction tears down time -> runtimeApi.
    Il2CppRuntimeApi runtimeApi{};
    Il2CppTimeAndPhysicsBridge time{};
    uint32_t ownerThreadId = 0u;
    bool shuttingDown = false;
};

// Pure aggregate zero-static-constructor synchronization and raw state pointer.
// No DllMain, no global C++ constructors/destructors, no global hooks.
// If the DLL is unloaded off-thread without Shutdown(), g_state is intentionally not
// deleted so Unity icalls are never invoked on a non-owner thread.
SRWLOCK g_stateLock = SRWLOCK_INIT;
std::atomic<uint32_t> g_lockHolderTid{0u};
static_assert(std::atomic<uint32_t>::is_always_lock_free, "g_lockHolderTid must be lock-free");
AbiTimeState* g_state = nullptr;

class SrwExclusiveGuard final {
public:
    explicit SrwExclusiveGuard(SRWLOCK& lock) noexcept
        : lock_(lock), tid_(GetCurrentThreadId()) {
        if (g_lockHolderTid.load(std::memory_order_relaxed) == tid_) {
            reentrant_ = true;
            return;
        }
        AcquireSRWLockExclusive(&lock_);
        g_lockHolderTid.store(tid_, std::memory_order_relaxed);
        acquired_ = true;
    }
    ~SrwExclusiveGuard() noexcept {
        if (acquired_) {
            g_lockHolderTid.store(0u, std::memory_order_relaxed);
            ReleaseSRWLockExclusive(&lock_);
        }
    }
    bool IsReentrant() const noexcept { return reentrant_; }
    uint32_t CallerThreadId() const noexcept { return tid_; }
    SrwExclusiveGuard(const SrwExclusiveGuard&) = delete;
    SrwExclusiveGuard& operator=(const SrwExclusiveGuard&) = delete;

private:
    SRWLOCK& lock_;
    uint32_t tid_ = 0u;
    bool acquired_ = false;
    bool reentrant_ = false;
};

class SrwSharedGuard final {
public:
    explicit SrwSharedGuard(SRWLOCK& lock) noexcept
        : lock_(lock), tid_(GetCurrentThreadId()) {
        if (g_lockHolderTid.load(std::memory_order_relaxed) == tid_) {
            reentrant_ = true;
            return;
        }
        AcquireSRWLockShared(&lock_);
        acquired_ = true;
    }
    ~SrwSharedGuard() noexcept {
        if (acquired_) {
            ReleaseSRWLockShared(&lock_);
        }
    }
    bool IsReentrant() const noexcept { return reentrant_; }
    SrwSharedGuard(const SrwSharedGuard&) = delete;
    SrwSharedGuard& operator=(const SrwSharedGuard&) = delete;

private:
    SRWLOCK& lock_;
    uint32_t tid_ = 0u;
    bool acquired_ = false;
    bool reentrant_ = false;
};

template <typename T>
UgevrIl2CppTimeStatus ValidateHeader(const T* ptr) noexcept {
    if (!ptr) return UgevrIl2CppTime_InvalidArgument;
    if (ptr->abiVersion != UGEVR_IL2CPP_TIME_PHYSICS_ABI_VERSION) return UgevrIl2CppTime_AbiVersionMismatch;
    if (ptr->structSize != sizeof(T)) return UgevrIl2CppTime_StructSizeMismatch;
    return UgevrIl2CppTime_Ok;
}

template <typename T>
void ClearOutputKeepingHeader(T* ptr) noexcept {
    const uint32_t sz = ptr->structSize;
    const uint32_t ver = ptr->abiVersion;
    std::memset(ptr, 0, sizeof(T));
    ptr->structSize = sz;
    ptr->abiVersion = ver;
}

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
    try {
        const UgevrIl2CppTimeStatus hdrSt = ValidateHeader(params);
        if (hdrSt != UgevrIl2CppTime_Ok) return hdrSt;
        if (!params->gameAssemblyModule) return UgevrIl2CppTime_InvalidArgument;
        if (params->abiOverride > static_cast<uint32_t>(Il2CppTimeAbiMode::Marshalled6000)) {
            return UgevrIl2CppTime_InvalidValue;
        }

        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppTime_Busy;
        if (g_state != nullptr) {
            return g_state->shuttingDown ? UgevrIl2CppTime_ShuttingDown : UgevrIl2CppTime_AlreadyInitialized;
        }

        auto* state = new (std::nothrow) AbiTimeState();
        if (!state) return UgevrIl2CppTime_OutOfMemory;

        state->ownerThreadId = guard.CallerThreadId();

        const Il2CppRuntimeStatus rtSt =
            state->runtimeApi.Initialize(static_cast<HMODULE>(params->gameAssemblyModule));
        if (rtSt != Il2CppRuntimeStatus::Ok) {
            delete state;
            return (rtSt == Il2CppRuntimeStatus::MissingExport)
                ? UgevrIl2CppTime_MissingCapabilities
                : UgevrIl2CppTime_InvalidArgument;
        }

        const auto modeOverride = static_cast<Il2CppTimeAbiMode>(params->abiOverride);
        const Il2CppTimeStatus timeSt = state->time.Initialize(state->runtimeApi, modeOverride);
        if (timeSt != Il2CppTimeStatus::Ok) {
            state->runtimeApi.Reset();
            delete state;
            return MapTimeStatus(timeSt);
        }

        g_state = state;
        return UgevrIl2CppTime_Ok;
    } catch (...) {
        return UgevrIl2CppTime_InternalError;
    }
}

UGEVR_IL2CPP_TIME_API int32_t __cdecl UgevrIl2CppTime_Shutdown() noexcept {
    try {
        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppTime_Busy;
        if (!g_state) return UgevrIl2CppTime_Ok;
        if (guard.CallerThreadId() != g_state->ownerThreadId) return UgevrIl2CppTime_WrongThread;

        g_state->shuttingDown = true;

        const Il2CppTimeStatus resetSt = g_state->time.Reset();
        if (resetSt != Il2CppTimeStatus::Ok) {
            // Fail closed: keep g_state alive with shuttingDown=true so caller can retry.
            return MapTimeStatus(resetSt);
        }

        g_state->runtimeApi.Reset();
        delete g_state;
        g_state = nullptr;
        return UgevrIl2CppTime_Ok;
    } catch (...) {
        return UgevrIl2CppTime_InternalError;
    }
}

UGEVR_IL2CPP_TIME_API int32_t __cdecl UgevrIl2CppTime_ReadDiagnostics(
    UgevrIl2CppTimeDiagnosticsC* outDiagnostics) noexcept {
    try {
        const UgevrIl2CppTimeStatus hdrSt = ValidateHeader(outDiagnostics);
        if (hdrSt != UgevrIl2CppTime_Ok) return hdrSt;

        SrwSharedGuard guard(g_stateLock);
        if (guard.IsReentrant()) {
            ClearOutputKeepingHeader(outDiagnostics);
            return UgevrIl2CppTime_Busy;
        }
        if (!g_state) {
            ClearOutputKeepingHeader(outDiagnostics);
            return UgevrIl2CppTime_Ok;
        }

        const auto& d = g_state->time.Diagnostics();
        outDiagnostics->ownerThreadId = g_state->ownerThreadId;
        outDiagnostics->abiMode = static_cast<uint32_t>(d.abiMode);
        outDiagnostics->resolvedIcallCount = d.resolvedIcallCount;
        outDiagnostics->originalFixedDeltaTime = d.originalFixedDeltaTime;
        outDiagnostics->appliedFixedDeltaTime = d.appliedFixedDeltaTime;
        outDiagnostics->initialized = d.initialized ? 1u : 0u;
        outDiagnostics->shuttingDown = g_state->shuttingDown ? 1u : 0u;
        outDiagnostics->hasGetDeltaTime = d.hasGetDeltaTime ? 1u : 0u;
        outDiagnostics->hasGetUnscaledDeltaTime = d.hasGetUnscaledDeltaTime ? 1u : 0u;
        outDiagnostics->hasGetFixedDeltaTime = d.hasGetFixedDeltaTime ? 1u : 0u;
        outDiagnostics->hasSetFixedDeltaTime = d.hasSetFixedDeltaTime ? 1u : 0u;
        outDiagnostics->hasGetTimeScale = d.hasGetTimeScale ? 1u : 0u;
        outDiagnostics->hasGetFrameCount = d.hasGetFrameCount ? 1u : 0u;
        outDiagnostics->supportsTelemetry = d.supportsTelemetry ? 1u : 0u;
        outDiagnostics->supportsReversibleFixedDeltaTime = d.supportsReversibleFixedDeltaTime ? 1u : 0u;
        outDiagnostics->overrideActive = d.overrideActive ? 1u : 0u;
        outDiagnostics->reserved = 0u;
        outDiagnostics->totalTelemetryReads = d.totalTelemetryReads;
        outDiagnostics->totalFixedDeltaWrites = d.totalFixedDeltaWrites;
        outDiagnostics->totalRestorations = d.totalRestorations;
        outDiagnostics->readFaults = d.readFaults;
        outDiagnostics->verificationFailures = d.verificationFailures;
        return UgevrIl2CppTime_Ok;
    } catch (...) {
        if (outDiagnostics) ClearOutputKeepingHeader(outDiagnostics);
        return UgevrIl2CppTime_InternalError;
    }
}

UGEVR_IL2CPP_TIME_API int32_t __cdecl UgevrIl2CppTime_ReadTelemetry(
    UgevrIl2CppTimeTelemetryC* outTelemetry) noexcept {
    try {
        const UgevrIl2CppTimeStatus hdrSt = ValidateHeader(outTelemetry);
        if (hdrSt != UgevrIl2CppTime_Ok) return hdrSt;

        auto fail = [outTelemetry](UgevrIl2CppTimeStatus status) noexcept -> int32_t {
            ClearOutputKeepingHeader(outTelemetry);
            return status;
        };

        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) return fail(UgevrIl2CppTime_Busy);
        if (!g_state) return fail(UgevrIl2CppTime_NotInitialized);
        if (guard.CallerThreadId() != g_state->ownerThreadId) return fail(UgevrIl2CppTime_WrongThread);

        Il2CppTimeTelemetry tel;
        const Il2CppTimeStatus st = g_state->time.ReadTelemetry(&tel);
        if (st != Il2CppTimeStatus::Ok) {
            return fail(MapTimeStatus(st));
        }

        CopyTelemetryToC(tel, *outTelemetry);
        return UgevrIl2CppTime_Ok;
    } catch (...) {
        if (outTelemetry) ClearOutputKeepingHeader(outTelemetry);
        return UgevrIl2CppTime_InternalError;
    }
}

UGEVR_IL2CPP_TIME_API int32_t __cdecl UgevrIl2CppTime_ApplyFixedDeltaTime(
    float targetSeconds) noexcept {
    try {
        if (!Il2CppTimeAndPhysicsBridge::IsValidFixedDeltaTime(targetSeconds)) {
            return UgevrIl2CppTime_InvalidValue;
        }

        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppTime_Busy;
        if (!g_state) return UgevrIl2CppTime_NotInitialized;
        if (guard.CallerThreadId() != g_state->ownerThreadId) return UgevrIl2CppTime_WrongThread;
        if (g_state->shuttingDown) return UgevrIl2CppTime_ShuttingDown;

        const Il2CppTimeStatus st = g_state->time.ApplyFixedDeltaTime(targetSeconds);
        return MapTimeStatus(st);
    } catch (...) {
        return UgevrIl2CppTime_InternalError;
    }
}

UGEVR_IL2CPP_TIME_API int32_t __cdecl UgevrIl2CppTime_ApplyRefreshRateHz(
    float refreshHz) noexcept {
    try {
        if (!Il2CppTimeAndPhysicsBridge::IsValidRefreshHz(refreshHz)) {
            return UgevrIl2CppTime_InvalidValue;
        }

        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppTime_Busy;
        if (!g_state) return UgevrIl2CppTime_NotInitialized;
        if (guard.CallerThreadId() != g_state->ownerThreadId) return UgevrIl2CppTime_WrongThread;
        if (g_state->shuttingDown) return UgevrIl2CppTime_ShuttingDown;

        const Il2CppTimeStatus st = g_state->time.ApplyRefreshRateHz(refreshHz);
        return MapTimeStatus(st);
    } catch (...) {
        return UgevrIl2CppTime_InternalError;
    }
}

UGEVR_IL2CPP_TIME_API int32_t __cdecl UgevrIl2CppTime_RestoreFixedDeltaTime() noexcept {
    try {
        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppTime_Busy;
        if (!g_state) return UgevrIl2CppTime_NotInitialized;
        if (guard.CallerThreadId() != g_state->ownerThreadId) return UgevrIl2CppTime_WrongThread;

        const Il2CppTimeStatus st = g_state->time.RestoreFixedDeltaTime();
        return MapTimeStatus(st);
    } catch (...) {
        return UgevrIl2CppTime_InternalError;
    }
}
