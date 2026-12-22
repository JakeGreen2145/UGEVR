#ifndef UGEVR_IL2CPP_AUDIO_LISTENER_ABI_EXPORTS
#define UGEVR_IL2CPP_AUDIO_LISTENER_ABI_EXPORTS
#endif
#include "Il2CppAudioListenerAbi.h"

#include "Il2CppAudioListenerBridge.h"

#include <atomic>
#include <cstring>
#include <new>

namespace {

using namespace ugevr::il2cpp;

struct AbiAudioState {
    // Declared in dependency order so destruction tears down audio -> runtimeApi.
    Il2CppRuntimeApi runtimeApi{};
    Il2CppAudioListenerBridge audio{};
    uint32_t ownerThreadId = 0u;
    bool shuttingDown = false;
};

// Pure aggregate zero-static-constructor synchronization and raw state pointer.
// No DllMain, no global C++ constructors/destructors, no global hooks.
// If the DLL is unloaded off-thread without Shutdown(), g_state is intentionally not
// deleted so il2cpp_gchandle_free is never called on a non-owner thread.
SRWLOCK g_stateLock = SRWLOCK_INIT;
std::atomic<uint32_t> g_lockHolderTid{0u};
static_assert(std::atomic<uint32_t>::is_always_lock_free, "g_lockHolderTid must be lock-free");
AbiAudioState* g_state = nullptr;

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
UgevrIl2CppAudioStatus ValidateHeader(const T* ptr) noexcept {
    if (!ptr) return UgevrIl2CppAudio_InvalidArgument;
    if (ptr->abiVersion != UGEVR_IL2CPP_AUDIO_LISTENER_ABI_VERSION) return UgevrIl2CppAudio_AbiVersionMismatch;
    if (ptr->structSize != sizeof(T)) return UgevrIl2CppAudio_StructSizeMismatch;
    return UgevrIl2CppAudio_Ok;
}

template <typename T>
void ClearOutputKeepingHeader(T* ptr) noexcept {
    const uint32_t sz = ptr->structSize;
    const uint32_t ver = ptr->abiVersion;
    std::memset(ptr, 0, sizeof(T));
    ptr->structSize = sz;
    ptr->abiVersion = ver;
}

UgevrIl2CppAudioStatus MapAudioStatus(Il2CppAudioStatus st) noexcept {
    switch (st) {
    case Il2CppAudioStatus::Ok: return UgevrIl2CppAudio_Ok;
    case Il2CppAudioStatus::NotInitialized: return UgevrIl2CppAudio_NotInitialized;
    case Il2CppAudioStatus::WrongThread: return UgevrIl2CppAudio_WrongThread;
    case Il2CppAudioStatus::InvalidArgument: return UgevrIl2CppAudio_InvalidArgument;
    case Il2CppAudioStatus::InvalidValue: return UgevrIl2CppAudio_InvalidValue;
    case Il2CppAudioStatus::MissingExport: return UgevrIl2CppAudio_MissingCapabilities;
    case Il2CppAudioStatus::InvalidObjectType: return UgevrIl2CppAudio_InvalidObjectType;
    case Il2CppAudioStatus::DestroyedObject: return UgevrIl2CppAudio_DestroyedObject;
    case Il2CppAudioStatus::NoActiveListener: return UgevrIl2CppAudio_NoActiveListener;
    case Il2CppAudioStatus::ReadFault: return UgevrIl2CppAudio_ReadFault;
    case Il2CppAudioStatus::CapacityReached: return UgevrIl2CppAudio_CapacityReached;
    case Il2CppAudioStatus::NotTracked: return UgevrIl2CppAudio_NotTracked;
    case Il2CppAudioStatus::WriteVerificationFailed: return UgevrIl2CppAudio_WriteVerificationFailed;
    case Il2CppAudioStatus::AllocationFailed: return UgevrIl2CppAudio_AllocationFailed;
    default: return UgevrIl2CppAudio_InternalError;
    }
}

Il2CppAudioPose FromCPose(const UgevrIl2CppAudioPoseC& c) noexcept {
    Il2CppAudioPose p{};
    p.position.x = c.posX;
    p.position.y = c.posY;
    p.position.z = c.posZ;
    p.rotation.x = c.rotX;
    p.rotation.y = c.rotY;
    p.rotation.z = c.rotZ;
    p.rotation.w = c.rotW;
    return p;
}

void CopyPoseToC(const Il2CppAudioPose& src, UgevrIl2CppAudioPoseC& dst) noexcept {
    dst.posX = src.position.x;
    dst.posY = src.position.y;
    dst.posZ = src.position.z;
    dst.rotX = src.rotation.x;
    dst.rotY = src.rotation.y;
    dst.rotZ = src.rotation.z;
    dst.rotW = src.rotation.w;
}

void CopyListenerInfoToC(const Il2CppAudioListenerInfo& src, UgevrIl2CppAudioListenerInfoC& dst) noexcept {
    dst.listenerObject = static_cast<void*>(src.listenerObject);
    dst.listenerNativePtr = src.listenerNativePtr;
    dst.transformObject = static_cast<void*>(src.transformObject);
    dst.transformNativePtr = src.transformNativePtr;
    CopyPoseToC(src.worldPose, dst.worldPose);
    dst.found = src.found ? 1u : 0u;
    dst.isActiveAndEnabled = src.isActiveAndEnabled ? 1u : 0u;
    dst.reserved[0] = 0u;
    dst.reserved[1] = 0u;
}

} // namespace

UGEVR_IL2CPP_AUDIO_API uint32_t __cdecl UgevrIl2CppAudio_GetAbiVersion() noexcept {
    return UGEVR_IL2CPP_AUDIO_LISTENER_ABI_VERSION;
}

UGEVR_IL2CPP_AUDIO_API int32_t __cdecl UgevrIl2CppAudio_Initialize(
    const UgevrIl2CppAudioInitParams* params) noexcept {
    try {
        const UgevrIl2CppAudioStatus hdrSt = ValidateHeader(params);
        if (hdrSt != UgevrIl2CppAudio_Ok) return hdrSt;
        if (!params->gameAssemblyModule) return UgevrIl2CppAudio_InvalidArgument;
        if (params->abiOverride > static_cast<uint32_t>(Il2CppAudioAbiMode::Marshalled6000)) {
            return UgevrIl2CppAudio_InvalidValue;
        }
        const size_t arrayDataOffset = (params->arrayDataOffset == 0u)
            ? 32u
            : static_cast<size_t>(params->arrayDataOffset);
        if (arrayDataOffset < 16u || arrayDataOffset > 128u) {
            return UgevrIl2CppAudio_InvalidArgument;
        }

        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppAudio_Busy;
        if (g_state != nullptr) {
            return g_state->shuttingDown ? UgevrIl2CppAudio_ShuttingDown : UgevrIl2CppAudio_AlreadyInitialized;
        }

        auto* state = new (std::nothrow) AbiAudioState();
        if (!state) return UgevrIl2CppAudio_OutOfMemory;

        state->ownerThreadId = guard.CallerThreadId();

        const Il2CppRuntimeStatus rtSt =
            state->runtimeApi.Initialize(static_cast<HMODULE>(params->gameAssemblyModule));
        if (rtSt != Il2CppRuntimeStatus::Ok) {
            delete state;
            return (rtSt == Il2CppRuntimeStatus::MissingExport)
                ? UgevrIl2CppAudio_MissingCapabilities
                : UgevrIl2CppAudio_InvalidArgument;
        }

        const auto modeOverride = static_cast<Il2CppAudioAbiMode>(params->abiOverride);
        const auto marshalFn = reinterpret_cast<Il2CppAudioMarshalObjectFn>(params->marshalObject);
        const Il2CppAudioStatus audioSt = state->audio.Initialize(
            state->runtimeApi,
            modeOverride,
            marshalFn,
            params->marshalUser,
            arrayDataOffset);
        if (audioSt != Il2CppAudioStatus::Ok) {
            state->runtimeApi.Reset();
            delete state;
            return MapAudioStatus(audioSt);
        }

        g_state = state;
        return UgevrIl2CppAudio_Ok;
    } catch (...) {
        return UgevrIl2CppAudio_InternalError;
    }
}

UGEVR_IL2CPP_AUDIO_API int32_t __cdecl UgevrIl2CppAudio_Shutdown() noexcept {
    try {
        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppAudio_Busy;
        if (!g_state) return UgevrIl2CppAudio_Ok;
        if (guard.CallerThreadId() != g_state->ownerThreadId) return UgevrIl2CppAudio_WrongThread;

        g_state->shuttingDown = true;

        const Il2CppAudioStatus resetSt = g_state->audio.Reset();
        if (resetSt != Il2CppAudioStatus::Ok) {
            // Fail closed: keep g_state alive with shuttingDown=true so caller can retry.
            return MapAudioStatus(resetSt);
        }

        g_state->runtimeApi.Reset();
        delete g_state;
        g_state = nullptr;
        return UgevrIl2CppAudio_Ok;
    } catch (...) {
        return UgevrIl2CppAudio_InternalError;
    }
}

UGEVR_IL2CPP_AUDIO_API int32_t __cdecl UgevrIl2CppAudio_ReadDiagnostics(
    UgevrIl2CppAudioDiagnosticsC* outDiagnostics) noexcept {
    try {
        const UgevrIl2CppAudioStatus hdrSt = ValidateHeader(outDiagnostics);
        if (hdrSt != UgevrIl2CppAudio_Ok) return hdrSt;

        SrwSharedGuard guard(g_stateLock);
        if (guard.IsReentrant()) {
            ClearOutputKeepingHeader(outDiagnostics);
            return UgevrIl2CppAudio_Busy;
        }
        if (!g_state) {
            ClearOutputKeepingHeader(outDiagnostics);
            return UgevrIl2CppAudio_Ok;
        }

        const auto& d = g_state->audio.Diagnostics();
        outDiagnostics->ownerThreadId = g_state->ownerThreadId;
        outDiagnostics->abiMode = static_cast<uint32_t>(d.abiMode);
        outDiagnostics->resolvedIcallCount = d.resolvedIcallCount;
        outDiagnostics->trackedListenerCount = d.trackedListenerCount;
        outDiagnostics->initialized = d.initialized ? 1u : 0u;
        outDiagnostics->shuttingDown = g_state->shuttingDown ? 1u : 0u;
        outDiagnostics->hasFindObjectsOfType = d.hasFindObjectsOfType ? 1u : 0u;
        outDiagnostics->hasIsActiveAndEnabled = d.hasIsActiveAndEnabled ? 1u : 0u;
        outDiagnostics->hasGetTransform = d.hasGetTransform ? 1u : 0u;
        outDiagnostics->hasWorldPoseRead = d.hasWorldPoseRead ? 1u : 0u;
        outDiagnostics->hasWorldPoseWrite = d.hasWorldPoseWrite ? 1u : 0u;
        outDiagnostics->supportsDiscovery = d.supportsDiscovery ? 1u : 0u;
        outDiagnostics->supportsReversibleSync = d.supportsReversibleSync ? 1u : 0u;
        std::memset(outDiagnostics->reserved, 0, sizeof(outDiagnostics->reserved));
        outDiagnostics->discoveryScans = d.discoveryScans;
        outDiagnostics->totalPoseReads = d.totalPoseReads;
        outDiagnostics->totalPoseSyncs = d.totalPoseSyncs;
        outDiagnostics->totalRestorations = d.totalRestorations;
        outDiagnostics->destroyedOrReplacedSkips = d.destroyedOrReplacedSkips;
        outDiagnostics->readFaults = d.readFaults;
        outDiagnostics->verificationFailures = d.verificationFailures;
        return UgevrIl2CppAudio_Ok;
    } catch (...) {
        if (outDiagnostics) ClearOutputKeepingHeader(outDiagnostics);
        return UgevrIl2CppAudio_InternalError;
    }
}

UGEVR_IL2CPP_AUDIO_API int32_t __cdecl UgevrIl2CppAudio_DiscoverActiveListener(
    uint8_t forceRediscover,
    UgevrIl2CppAudioListenerInfoC* outInfo) noexcept {
    try {
        const UgevrIl2CppAudioStatus hdrSt = ValidateHeader(outInfo);
        if (hdrSt != UgevrIl2CppAudio_Ok) return hdrSt;

        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) {
            ClearOutputKeepingHeader(outInfo);
            return UgevrIl2CppAudio_Busy;
        }
        if (!g_state) {
            ClearOutputKeepingHeader(outInfo);
            return UgevrIl2CppAudio_NotInitialized;
        }
        if (guard.CallerThreadId() != g_state->ownerThreadId) {
            ClearOutputKeepingHeader(outInfo);
            return UgevrIl2CppAudio_WrongThread;
        }
        if (g_state->shuttingDown) {
            ClearOutputKeepingHeader(outInfo);
            return UgevrIl2CppAudio_ShuttingDown;
        }

        Il2CppAudioListenerInfo info{};
        const Il2CppAudioStatus st = g_state->audio.DiscoverActiveListener(&info, forceRediscover != 0u);
        if (st != Il2CppAudioStatus::Ok) {
            ClearOutputKeepingHeader(outInfo);
            return MapAudioStatus(st);
        }

        CopyListenerInfoToC(info, *outInfo);
        return UgevrIl2CppAudio_Ok;
    } catch (...) {
        if (outInfo) ClearOutputKeepingHeader(outInfo);
        return UgevrIl2CppAudio_InternalError;
    }
}

UGEVR_IL2CPP_AUDIO_API int32_t __cdecl UgevrIl2CppAudio_ReadListenerPose(
    void* listenerObject,
    UgevrIl2CppAudioPoseC* outPose) noexcept {
    try {
        if (!outPose) return UgevrIl2CppAudio_InvalidArgument;
        if (!listenerObject) {
            std::memset(outPose, 0, sizeof(*outPose));
            return UgevrIl2CppAudio_InvalidArgument;
        }

        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) {
            std::memset(outPose, 0, sizeof(*outPose));
            return UgevrIl2CppAudio_Busy;
        }
        if (!g_state) {
            std::memset(outPose, 0, sizeof(*outPose));
            return UgevrIl2CppAudio_NotInitialized;
        }
        if (guard.CallerThreadId() != g_state->ownerThreadId) {
            std::memset(outPose, 0, sizeof(*outPose));
            return UgevrIl2CppAudio_WrongThread;
        }

        Il2CppAudioPose pose{};
        const Il2CppAudioStatus st = g_state->audio.ReadListenerPose(
            static_cast<Il2CppObject*>(listenerObject),
            &pose);
        if (st != Il2CppAudioStatus::Ok) {
            std::memset(outPose, 0, sizeof(*outPose));
            return MapAudioStatus(st);
        }

        CopyPoseToC(pose, *outPose);
        return UgevrIl2CppAudio_Ok;
    } catch (...) {
        if (outPose) std::memset(outPose, 0, sizeof(*outPose));
        return UgevrIl2CppAudio_InternalError;
    }
}

UGEVR_IL2CPP_AUDIO_API int32_t __cdecl UgevrIl2CppAudio_SyncActiveListenerPose(
    const UgevrIl2CppAudioPoseC* hmdWorldPose,
    uint8_t forceRediscover,
    UgevrIl2CppAudioListenerInfoC* outSyncedInfo) noexcept {
    try {
        if (outSyncedInfo != nullptr) {
            const UgevrIl2CppAudioStatus hdrSt = ValidateHeader(outSyncedInfo);
            if (hdrSt != UgevrIl2CppAudio_Ok) return hdrSt;
        }
        if (!hmdWorldPose) {
            if (outSyncedInfo) ClearOutputKeepingHeader(outSyncedInfo);
            return UgevrIl2CppAudio_InvalidArgument;
        }

        const Il2CppAudioPose pose = FromCPose(*hmdWorldPose);
        if (!Il2CppAudioListenerBridge::IsFiniteVec3(pose.position) ||
            !Il2CppAudioListenerBridge::IsValidUnitQuat(pose.rotation)) {
            if (outSyncedInfo) ClearOutputKeepingHeader(outSyncedInfo);
            return UgevrIl2CppAudio_InvalidValue;
        }

        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) {
            if (outSyncedInfo) ClearOutputKeepingHeader(outSyncedInfo);
            return UgevrIl2CppAudio_Busy;
        }
        if (!g_state) {
            if (outSyncedInfo) ClearOutputKeepingHeader(outSyncedInfo);
            return UgevrIl2CppAudio_NotInitialized;
        }
        if (guard.CallerThreadId() != g_state->ownerThreadId) {
            if (outSyncedInfo) ClearOutputKeepingHeader(outSyncedInfo);
            return UgevrIl2CppAudio_WrongThread;
        }
        if (g_state->shuttingDown) {
            if (outSyncedInfo) ClearOutputKeepingHeader(outSyncedInfo);
            return UgevrIl2CppAudio_ShuttingDown;
        }

        Il2CppAudioListenerInfo info{};
        const Il2CppAudioStatus st = g_state->audio.SyncActiveListenerPose(
            pose,
            outSyncedInfo ? &info : nullptr,
            forceRediscover != 0u);
        if (st != Il2CppAudioStatus::Ok) {
            if (outSyncedInfo) ClearOutputKeepingHeader(outSyncedInfo);
            return MapAudioStatus(st);
        }

        if (outSyncedInfo) {
            CopyListenerInfoToC(info, *outSyncedInfo);
        }
        return UgevrIl2CppAudio_Ok;
    } catch (...) {
        if (outSyncedInfo) ClearOutputKeepingHeader(outSyncedInfo);
        return UgevrIl2CppAudio_InternalError;
    }
}

UGEVR_IL2CPP_AUDIO_API int32_t __cdecl UgevrIl2CppAudio_SyncListenerPose(
    void* listenerObject,
    const UgevrIl2CppAudioPoseC* hmdWorldPose) noexcept {
    try {
        if (!listenerObject || !hmdWorldPose) return UgevrIl2CppAudio_InvalidArgument;

        const Il2CppAudioPose pose = FromCPose(*hmdWorldPose);
        if (!Il2CppAudioListenerBridge::IsFiniteVec3(pose.position) ||
            !Il2CppAudioListenerBridge::IsValidUnitQuat(pose.rotation)) {
            return UgevrIl2CppAudio_InvalidValue;
        }

        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppAudio_Busy;
        if (!g_state) return UgevrIl2CppAudio_NotInitialized;
        if (guard.CallerThreadId() != g_state->ownerThreadId) return UgevrIl2CppAudio_WrongThread;
        if (g_state->shuttingDown) return UgevrIl2CppAudio_ShuttingDown;

        const Il2CppAudioStatus st = g_state->audio.SyncListenerPose(
            static_cast<Il2CppObject*>(listenerObject),
            pose);
        return MapAudioStatus(st);
    } catch (...) {
        return UgevrIl2CppAudio_InternalError;
    }
}

UGEVR_IL2CPP_AUDIO_API int32_t __cdecl UgevrIl2CppAudio_RestoreListener(
    void* listenerObject) noexcept {
    try {
        if (!listenerObject) return UgevrIl2CppAudio_InvalidArgument;

        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppAudio_Busy;
        if (!g_state) return UgevrIl2CppAudio_NotInitialized;
        if (guard.CallerThreadId() != g_state->ownerThreadId) return UgevrIl2CppAudio_WrongThread;

        const Il2CppAudioStatus st = g_state->audio.RestoreListener(
            static_cast<Il2CppObject*>(listenerObject));
        return MapAudioStatus(st);
    } catch (...) {
        return UgevrIl2CppAudio_InternalError;
    }
}

UGEVR_IL2CPP_AUDIO_API int32_t __cdecl UgevrIl2CppAudio_RestoreAll(
    UgevrIl2CppAudioRestoreSummaryC* outSummary) noexcept {
    try {
        if (outSummary != nullptr) {
            const UgevrIl2CppAudioStatus hdrSt = ValidateHeader(outSummary);
            if (hdrSt != UgevrIl2CppAudio_Ok) return hdrSt;
        }

        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) {
            if (outSummary) ClearOutputKeepingHeader(outSummary);
            return UgevrIl2CppAudio_Busy;
        }
        if (!g_state) {
            if (outSummary) ClearOutputKeepingHeader(outSummary);
            return UgevrIl2CppAudio_NotInitialized;
        }
        if (guard.CallerThreadId() != g_state->ownerThreadId) {
            if (outSummary) ClearOutputKeepingHeader(outSummary);
            return UgevrIl2CppAudio_WrongThread;
        }

        Il2CppAudioRestoreSummary summary{};
        const Il2CppAudioStatus st = g_state->audio.RestoreAll(&summary);
        if (outSummary != nullptr) {
            outSummary->attemptedCount = summary.attemptedCount;
            outSummary->restoredCount = summary.restoredCount;
            outSummary->skippedDestroyedOrReplacedCount = summary.skippedDestroyedOrReplacedCount;
            outSummary->faultCount = summary.faultCount;
        }
        return MapAudioStatus(st);
    } catch (...) {
        if (outSummary) ClearOutputKeepingHeader(outSummary);
        return UgevrIl2CppAudio_InternalError;
    }
}
