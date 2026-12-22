#ifndef UGEVR_IL2CPP_CAMERA_RIG_ABI_EXPORTS
#define UGEVR_IL2CPP_CAMERA_RIG_ABI_EXPORTS
#endif
#include "Il2CppCameraRigAbi.h"

#include "Il2CppCameraRigBridge.h"

#include <atomic>
#include <cstring>
#include <new>

namespace {

using namespace ugevr::il2cpp;

struct AbiRigState {
    // Declared in dependency order so destruction tears down rig -> runtimeApi.
    Il2CppRuntimeApi runtimeApi{};
    Il2CppCameraRigBridge rig{};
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
AbiRigState* g_state = nullptr;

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
UgevrIl2CppRigStatus ValidateHeader(const T* ptr) noexcept {
    if (!ptr) return UgevrIl2CppRig_InvalidArgument;
    if (ptr->abiVersion != UGEVR_IL2CPP_CAMERA_RIG_ABI_VERSION) return UgevrIl2CppRig_AbiVersionMismatch;
    if (ptr->structSize != sizeof(T)) return UgevrIl2CppRig_StructSizeMismatch;
    return UgevrIl2CppRig_Ok;
}

template <typename T>
void ClearOutputKeepingHeader(T* ptr) noexcept {
    const uint32_t sz = ptr->structSize;
    const uint32_t ver = ptr->abiVersion;
    std::memset(ptr, 0, sizeof(T));
    ptr->structSize = sz;
    ptr->abiVersion = ver;
}

UgevrIl2CppRigStatus MapRigStatus(Il2CppRigStatus st) noexcept {
    switch (st) {
    case Il2CppRigStatus::Ok: return UgevrIl2CppRig_Ok;
    case Il2CppRigStatus::NotInitialized: return UgevrIl2CppRig_NotInitialized;
    case Il2CppRigStatus::WrongThread: return UgevrIl2CppRig_WrongThread;
    case Il2CppRigStatus::InvalidArgument: return UgevrIl2CppRig_InvalidArgument;
    case Il2CppRigStatus::InvalidValue: return UgevrIl2CppRig_InvalidValue;
    case Il2CppRigStatus::MissingExport: return UgevrIl2CppRig_MissingCapabilities;
    case Il2CppRigStatus::InvalidObjectType: return UgevrIl2CppRig_InvalidObjectType;
    case Il2CppRigStatus::DestroyedObject: return UgevrIl2CppRig_DestroyedObject;
    case Il2CppRigStatus::ReadFault: return UgevrIl2CppRig_ReadFault;
    case Il2CppRigStatus::CapacityReached: return UgevrIl2CppRig_CapacityReached;
    case Il2CppRigStatus::NotTracked: return UgevrIl2CppRig_NotTracked;
    case Il2CppRigStatus::WriteVerificationFailed: return UgevrIl2CppRig_WriteVerificationFailed;
    case Il2CppRigStatus::AllocationFailed: return UgevrIl2CppRig_AllocationFailed;
    default: return UgevrIl2CppRig_InternalError;
    }
}

Il2CppRigPose FromCPose(const UgevrIl2CppRigPoseC& p) noexcept {
    Il2CppRigPose out{};
    out.position = {p.posX, p.posY, p.posZ};
    out.rotation = {p.rotX, p.rotY, p.rotZ, p.rotW};
    return out;
}

void ToCPose(const Il2CppRigPose& p, UgevrIl2CppRigPoseC* out) noexcept {
    out->posX = p.position.x;
    out->posY = p.position.y;
    out->posZ = p.position.z;
    out->rotX = p.rotation.x;
    out->rotY = p.rotation.y;
    out->rotZ = p.rotation.z;
    out->rotW = p.rotation.w;
}

} // namespace

UGEVR_IL2CPP_RIG_API uint32_t __cdecl UgevrIl2CppRig_GetAbiVersion() noexcept {
    return UGEVR_IL2CPP_CAMERA_RIG_ABI_VERSION;
}

UGEVR_IL2CPP_RIG_API int32_t __cdecl UgevrIl2CppRig_Initialize(
    const UgevrIl2CppRigInitParams* params) noexcept {
    try {
        const UgevrIl2CppRigStatus hdrSt = ValidateHeader(params);
        if (hdrSt != UgevrIl2CppRig_Ok) return hdrSt;
        if (!params->gameAssemblyModule) return UgevrIl2CppRig_InvalidArgument;
        if (params->abiOverride > static_cast<uint32_t>(Il2CppRigAbiMode::Marshalled6000)) {
            return UgevrIl2CppRig_InvalidValue;
        }

        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppRig_Busy;
        if (g_state != nullptr) {
            return g_state->shuttingDown ? UgevrIl2CppRig_ShuttingDown : UgevrIl2CppRig_AlreadyInitialized;
        }

        auto* state = new (std::nothrow) AbiRigState();
        if (!state) return UgevrIl2CppRig_OutOfMemory;

        state->ownerThreadId = guard.CallerThreadId();

        const Il2CppRuntimeStatus rtSt =
            state->runtimeApi.Initialize(static_cast<HMODULE>(params->gameAssemblyModule));
        if (rtSt != Il2CppRuntimeStatus::Ok) {
            delete state;
            return (rtSt == Il2CppRuntimeStatus::MissingExport)
                ? UgevrIl2CppRig_MissingCapabilities
                : UgevrIl2CppRig_InvalidArgument;
        }

        const Il2CppRigStatus rigSt = state->rig.Initialize(
            state->runtimeApi,
            static_cast<Il2CppRigAbiMode>(params->abiOverride));
        if (rigSt != Il2CppRigStatus::Ok) {
            state->runtimeApi.Reset();
            delete state;
            return MapRigStatus(rigSt);
        }

        g_state = state;
        return UgevrIl2CppRig_Ok;
    } catch (...) {
        return UgevrIl2CppRig_InternalError;
    }
}

UGEVR_IL2CPP_RIG_API int32_t __cdecl UgevrIl2CppRig_Shutdown() noexcept {
    try {
        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppRig_Busy;
        if (!g_state) return UgevrIl2CppRig_Ok;
        if (guard.CallerThreadId() != g_state->ownerThreadId) return UgevrIl2CppRig_WrongThread;

        g_state->shuttingDown = true;

        const Il2CppRigStatus resetSt = g_state->rig.Reset();
        if (resetSt != Il2CppRigStatus::Ok) {
            // Fail closed: keep state, icalls, and tracked GC handles intact for retry.
            return MapRigStatus(resetSt);
        }

        g_state->runtimeApi.Reset();
        delete g_state;
        g_state = nullptr;
        return UgevrIl2CppRig_Ok;
    } catch (...) {
        return UgevrIl2CppRig_InternalError;
    }
}

UGEVR_IL2CPP_RIG_API int32_t __cdecl UgevrIl2CppRig_ReadDiagnostics(
    UgevrIl2CppRigDiagnosticsC* outDiagnostics) noexcept {
    try {
        const UgevrIl2CppRigStatus hdrSt = ValidateHeader(outDiagnostics);
        if (hdrSt != UgevrIl2CppRig_Ok) return hdrSt;
        ClearOutputKeepingHeader(outDiagnostics);

        SrwSharedGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppRig_Busy;
        if (!g_state) {
            return UgevrIl2CppRig_Ok;
        }

        const auto& rd = g_state->rig.Diagnostics();
        outDiagnostics->ownerThreadId = g_state->ownerThreadId;
        outDiagnostics->abiMode = static_cast<uint32_t>(rd.abiMode);
        outDiagnostics->resolvedIcallCount = rd.resolvedIcallCount;
        outDiagnostics->trackedMountCount = rd.trackedMountCount;
        outDiagnostics->initialized = rd.initialized ? 1u : 0u;
        outDiagnostics->shuttingDown = g_state->shuttingDown ? 1u : 0u;
        outDiagnostics->hasWorldRead = rd.hasWorldRead ? 1u : 0u;
        outDiagnostics->hasWorldWrite = rd.hasWorldWrite ? 1u : 0u;
        outDiagnostics->hasLocalRead = rd.hasLocalRead ? 1u : 0u;
        outDiagnostics->hasLocalWrite = rd.hasLocalWrite ? 1u : 0u;
        outDiagnostics->supportsReversibleWorldWrite = rd.supportsReversibleWorldWrite ? 1u : 0u;
        outDiagnostics->supportsReversibleLocalWrite = rd.supportsReversibleLocalWrite ? 1u : 0u;
        outDiagnostics->totalPoseReads = rd.totalPoseReads;
        outDiagnostics->totalPoseWrites = rd.totalPoseWrites;
        outDiagnostics->totalRestorations = rd.totalRestorations;
        outDiagnostics->destroyedSkips = rd.destroyedSkips;
        outDiagnostics->readFaults = rd.readFaults;
        outDiagnostics->verificationFailures = rd.verificationFailures;
        return UgevrIl2CppRig_Ok;
    } catch (...) {
        return UgevrIl2CppRig_InternalError;
    }
}

UGEVR_IL2CPP_RIG_API int32_t __cdecl UgevrIl2CppRig_ReadWorldPose(
    void* transformObject,
    UgevrIl2CppRigPoseC* outPose) noexcept {
    try {
        if (!outPose) return UgevrIl2CppRig_InvalidArgument;
        *outPose = {};
        if (!transformObject) return UgevrIl2CppRig_InvalidArgument;

        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppRig_Busy;
        if (!g_state) return UgevrIl2CppRig_NotInitialized;
        if (guard.CallerThreadId() != g_state->ownerThreadId) return UgevrIl2CppRig_WrongThread;

        Il2CppRigPose pose{};
        const Il2CppRigStatus st = g_state->rig.ReadWorldPose(
            static_cast<Il2CppObject*>(transformObject), &pose);
        if (st == Il2CppRigStatus::Ok) ToCPose(pose, outPose);
        return MapRigStatus(st);
    } catch (...) {
        return UgevrIl2CppRig_InternalError;
    }
}

UGEVR_IL2CPP_RIG_API int32_t __cdecl UgevrIl2CppRig_ReadLocalPose(
    void* transformObject,
    UgevrIl2CppRigPoseC* outPose) noexcept {
    try {
        if (!outPose) return UgevrIl2CppRig_InvalidArgument;
        *outPose = {};
        if (!transformObject) return UgevrIl2CppRig_InvalidArgument;

        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppRig_Busy;
        if (!g_state) return UgevrIl2CppRig_NotInitialized;
        if (guard.CallerThreadId() != g_state->ownerThreadId) return UgevrIl2CppRig_WrongThread;

        Il2CppRigPose pose{};
        const Il2CppRigStatus st = g_state->rig.ReadLocalPose(
            static_cast<Il2CppObject*>(transformObject), &pose);
        if (st == Il2CppRigStatus::Ok) ToCPose(pose, outPose);
        return MapRigStatus(st);
    } catch (...) {
        return UgevrIl2CppRig_InternalError;
    }
}

UGEVR_IL2CPP_RIG_API int32_t __cdecl UgevrIl2CppRig_WriteWorldPose(
    void* transformObject,
    const UgevrIl2CppRigPoseC* pose) noexcept {
    try {
        if (!transformObject || !pose) return UgevrIl2CppRig_InvalidArgument;

        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppRig_Busy;
        if (!g_state) return UgevrIl2CppRig_NotInitialized;
        if (guard.CallerThreadId() != g_state->ownerThreadId) return UgevrIl2CppRig_WrongThread;
        if (g_state->shuttingDown) return UgevrIl2CppRig_ShuttingDown;

        return MapRigStatus(g_state->rig.WriteWorldPose(
            static_cast<Il2CppObject*>(transformObject), FromCPose(*pose)));
    } catch (...) {
        return UgevrIl2CppRig_InternalError;
    }
}

UGEVR_IL2CPP_RIG_API int32_t __cdecl UgevrIl2CppRig_WriteLocalPose(
    void* transformObject,
    const UgevrIl2CppRigPoseC* pose) noexcept {
    try {
        if (!transformObject || !pose) return UgevrIl2CppRig_InvalidArgument;

        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppRig_Busy;
        if (!g_state) return UgevrIl2CppRig_NotInitialized;
        if (guard.CallerThreadId() != g_state->ownerThreadId) return UgevrIl2CppRig_WrongThread;
        if (g_state->shuttingDown) return UgevrIl2CppRig_ShuttingDown;

        return MapRigStatus(g_state->rig.WriteLocalPose(
            static_cast<Il2CppObject*>(transformObject), FromCPose(*pose)));
    } catch (...) {
        return UgevrIl2CppRig_InternalError;
    }
}

UGEVR_IL2CPP_RIG_API int32_t __cdecl UgevrIl2CppRig_RestoreMount(
    void* transformObject) noexcept {
    try {
        if (!transformObject) return UgevrIl2CppRig_InvalidArgument;

        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppRig_Busy;
        if (!g_state) return UgevrIl2CppRig_NotInitialized;
        if (guard.CallerThreadId() != g_state->ownerThreadId) return UgevrIl2CppRig_WrongThread;

        return MapRigStatus(g_state->rig.RestoreMount(
            static_cast<Il2CppObject*>(transformObject)));
    } catch (...) {
        return UgevrIl2CppRig_InternalError;
    }
}

UGEVR_IL2CPP_RIG_API int32_t __cdecl UgevrIl2CppRig_RestoreAll(
    UgevrIl2CppRigRestoreSummaryC* outSummary) noexcept {
    try {
        if (outSummary) {
            const UgevrIl2CppRigStatus hdrSt = ValidateHeader(outSummary);
            if (hdrSt != UgevrIl2CppRig_Ok) return hdrSt;
            ClearOutputKeepingHeader(outSummary);
        }

        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppRig_Busy;
        if (!g_state) return UgevrIl2CppRig_NotInitialized;
        if (guard.CallerThreadId() != g_state->ownerThreadId) return UgevrIl2CppRig_WrongThread;

        Il2CppRigRestoreSummary summary{};
        const Il2CppRigStatus st = g_state->rig.RestoreAll(&summary);
        if (outSummary) {
            outSummary->attemptedCount = summary.attemptedCount;
            outSummary->restoredCount = summary.restoredCount;
            outSummary->skippedDestroyedCount = summary.skippedDestroyedCount;
            outSummary->faultCount = summary.faultCount;
        }
        return MapRigStatus(st);
    } catch (...) {
        return UgevrIl2CppRig_InternalError;
    }
}
