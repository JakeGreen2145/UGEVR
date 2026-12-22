#ifndef UGEVR_IL2CPP_DEPTH_TEXTURE_ABI_EXPORTS
#define UGEVR_IL2CPP_DEPTH_TEXTURE_ABI_EXPORTS
#endif
#include "Il2CppDepthTextureAbi.h"

#include "Il2CppDepthTextureDiscovery.h"

#include <atomic>
#include <cstring>
#include <new>

namespace {

using namespace ugevr::il2cpp;

struct AbiDepthState {
    // Declared in dependency order so destruction tears down depth -> runtimeApi.
    Il2CppRuntimeApi runtimeApi{};
    Il2CppDepthTextureDiscovery depth{};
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
AbiDepthState* g_state = nullptr;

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
UgevrIl2CppDepthStatus ValidateHeader(const T* ptr) noexcept {
    if (!ptr) return UgevrIl2CppDepth_InvalidArgument;
    if (ptr->abiVersion != UGEVR_IL2CPP_DEPTH_TEXTURE_ABI_VERSION) return UgevrIl2CppDepth_AbiVersionMismatch;
    if (ptr->structSize != sizeof(T)) return UgevrIl2CppDepth_StructSizeMismatch;
    return UgevrIl2CppDepth_Ok;
}

template <typename T>
void ClearOutputKeepingHeader(T* ptr) noexcept {
    const uint32_t sz = ptr->structSize;
    const uint32_t ver = ptr->abiVersion;
    std::memset(ptr, 0, sizeof(T));
    ptr->structSize = sz;
    ptr->abiVersion = ver;
}

UgevrIl2CppDepthStatus MapDepthStatus(Il2CppDepthStatus st) noexcept {
    switch (st) {
    case Il2CppDepthStatus::Ok: return UgevrIl2CppDepth_Ok;
    case Il2CppDepthStatus::NotInitialized: return UgevrIl2CppDepth_NotInitialized;
    case Il2CppDepthStatus::WrongThread: return UgevrIl2CppDepth_WrongThread;
    case Il2CppDepthStatus::InvalidArgument: return UgevrIl2CppDepth_InvalidArgument;
    case Il2CppDepthStatus::InvalidValue: return UgevrIl2CppDepth_InvalidValue;
    case Il2CppDepthStatus::MissingExport: return UgevrIl2CppDepth_MissingCapabilities;
    case Il2CppDepthStatus::InvalidObjectType: return UgevrIl2CppDepth_InvalidObjectType;
    case Il2CppDepthStatus::DestroyedObject: return UgevrIl2CppDepth_DestroyedObject;
    case Il2CppDepthStatus::ReadFault: return UgevrIl2CppDepth_ReadFault;
    case Il2CppDepthStatus::CapacityReached: return UgevrIl2CppDepth_CapacityReached;
    case Il2CppDepthStatus::NotTracked: return UgevrIl2CppDepth_NotTracked;
    case Il2CppDepthStatus::WriteVerificationFailed: return UgevrIl2CppDepth_WriteVerificationFailed;
    case Il2CppDepthStatus::AllocationFailed: return UgevrIl2CppDepth_AllocationFailed;
    default: return UgevrIl2CppDepth_InternalError;
    }
}

void CopyGlobalTexInfo(const Il2CppGlobalTextureInfo& src, UgevrIl2CppDepthGlobalTexInfoC& dst) noexcept {
    dst.managedObject = static_cast<void*>(src.managedObject);
    dst.unityNativePtr = src.unityNativePtr;
    dst.nativeGpuTexturePtr = src.nativeGpuTexturePtr;
    dst.width = src.width;
    dst.height = src.height;
    dst.available = src.available ? 1u : 0u;
    std::memset(dst.reserved, 0, sizeof(dst.reserved));
}

} // namespace

UGEVR_IL2CPP_DEPTH_API uint32_t __cdecl UgevrIl2CppDepth_GetAbiVersion() noexcept {
    return UGEVR_IL2CPP_DEPTH_TEXTURE_ABI_VERSION;
}

UGEVR_IL2CPP_DEPTH_API int32_t __cdecl UgevrIl2CppDepth_Initialize(
    const UgevrIl2CppDepthInitParams* params) noexcept {
    try {
        const UgevrIl2CppDepthStatus hdrSt = ValidateHeader(params);
        if (hdrSt != UgevrIl2CppDepth_Ok) return hdrSt;
        if (!params->gameAssemblyModule) return UgevrIl2CppDepth_InvalidArgument;
        if (params->abiOverride > static_cast<uint32_t>(Il2CppDepthAbiMode::Marshalled6000)) {
            return UgevrIl2CppDepth_InvalidValue;
        }

        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppDepth_Busy;
        if (g_state != nullptr) {
            return g_state->shuttingDown ? UgevrIl2CppDepth_ShuttingDown : UgevrIl2CppDepth_AlreadyInitialized;
        }

        auto* state = new (std::nothrow) AbiDepthState();
        if (!state) return UgevrIl2CppDepth_OutOfMemory;

        state->ownerThreadId = guard.CallerThreadId();

        const Il2CppRuntimeStatus rtSt =
            state->runtimeApi.Initialize(static_cast<HMODULE>(params->gameAssemblyModule));
        if (rtSt != Il2CppRuntimeStatus::Ok) {
            delete state;
            return (rtSt == Il2CppRuntimeStatus::MissingExport)
                ? UgevrIl2CppDepth_MissingCapabilities
                : UgevrIl2CppDepth_InvalidArgument;
        }

        const auto modeOverride = static_cast<Il2CppDepthAbiMode>(params->abiOverride);
        const auto marshalFn = reinterpret_cast<Il2CppDepthMarshalObjectFn>(params->marshalObject);
        const Il2CppDepthStatus depthSt =
            state->depth.Initialize(state->runtimeApi, modeOverride, marshalFn, params->marshalUser);
        if (depthSt != Il2CppDepthStatus::Ok) {
            state->runtimeApi.Reset();
            delete state;
            return MapDepthStatus(depthSt);
        }

        g_state = state;
        return UgevrIl2CppDepth_Ok;
    } catch (...) {
        return UgevrIl2CppDepth_InternalError;
    }
}

UGEVR_IL2CPP_DEPTH_API int32_t __cdecl UgevrIl2CppDepth_Shutdown() noexcept {
    try {
        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppDepth_Busy;
        if (!g_state) return UgevrIl2CppDepth_Ok;
        if (guard.CallerThreadId() != g_state->ownerThreadId) return UgevrIl2CppDepth_WrongThread;

        g_state->shuttingDown = true;

        const Il2CppDepthStatus resetSt = g_state->depth.Reset();
        if (resetSt != Il2CppDepthStatus::Ok) {
            // Fail closed: keep g_state alive with shuttingDown=true so caller can retry.
            return MapDepthStatus(resetSt);
        }

        g_state->runtimeApi.Reset();
        delete g_state;
        g_state = nullptr;
        return UgevrIl2CppDepth_Ok;
    } catch (...) {
        return UgevrIl2CppDepth_InternalError;
    }
}

UGEVR_IL2CPP_DEPTH_API int32_t __cdecl UgevrIl2CppDepth_ReadDiagnostics(
    UgevrIl2CppDepthDiagnosticsC* outDiagnostics) noexcept {
    try {
        const UgevrIl2CppDepthStatus hdrSt = ValidateHeader(outDiagnostics);
        if (hdrSt != UgevrIl2CppDepth_Ok) return hdrSt;
        ClearOutputKeepingHeader(outDiagnostics);

        SrwSharedGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppDepth_Busy;
        if (!g_state) {
            return UgevrIl2CppDepth_Ok;
        }

        const auto& d = g_state->depth.Diagnostics();
        outDiagnostics->ownerThreadId = g_state->ownerThreadId;
        outDiagnostics->abiMode = static_cast<uint32_t>(d.abiMode);
        outDiagnostics->resolvedIcallCount = d.resolvedIcallCount;
        outDiagnostics->trackedCameraCount = d.trackedCameraCount;
        outDiagnostics->depthPropertyId = d.depthPropertyId;
        outDiagnostics->motionVectorsPropertyId = d.motionVectorsPropertyId;
        outDiagnostics->initialized = d.initialized ? 1u : 0u;
        outDiagnostics->shuttingDown = g_state->shuttingDown ? 1u : 0u;
        outDiagnostics->hasGetDepthTextureMode = d.hasGetDepthTextureMode ? 1u : 0u;
        outDiagnostics->hasSetDepthTextureMode = d.hasSetDepthTextureMode ? 1u : 0u;
        outDiagnostics->hasPropertyToId = d.hasPropertyToId ? 1u : 0u;
        outDiagnostics->hasGetGlobalTexture = d.hasGetGlobalTexture ? 1u : 0u;
        outDiagnostics->hasGetNativeTexturePtr = d.hasGetNativeTexturePtr ? 1u : 0u;
        outDiagnostics->hasTextureDimensions = d.hasTextureDimensions ? 1u : 0u;
        outDiagnostics->supportsDepthModeControl = d.supportsDepthModeControl ? 1u : 0u;
        outDiagnostics->supportsGlobalTextureQuery = d.supportsGlobalTextureQuery ? 1u : 0u;
        outDiagnostics->totalModeReads = d.totalModeReads;
        outDiagnostics->totalModeWrites = d.totalModeWrites;
        outDiagnostics->totalRestorations = d.totalRestorations;
        outDiagnostics->totalTextureQueries = d.totalTextureQueries;
        outDiagnostics->destroyedOrReplacedSkips = d.destroyedOrReplacedSkips;
        outDiagnostics->readFaults = d.readFaults;
        outDiagnostics->verificationFailures = d.verificationFailures;
        return UgevrIl2CppDepth_Ok;
    } catch (...) {
        return UgevrIl2CppDepth_InternalError;
    }
}

UGEVR_IL2CPP_DEPTH_API int32_t __cdecl UgevrIl2CppDepth_ReadDepthTextureMode(
    void* cameraObject,
    uint32_t* outModeFlags) noexcept {
    try {
        if (!outModeFlags) return UgevrIl2CppDepth_InvalidArgument;
        *outModeFlags = 0u;
        if (!cameraObject) return UgevrIl2CppDepth_InvalidArgument;

        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppDepth_Busy;
        if (!g_state) return UgevrIl2CppDepth_NotInitialized;
        if (guard.CallerThreadId() != g_state->ownerThreadId) return UgevrIl2CppDepth_WrongThread;

        const Il2CppDepthStatus st =
            g_state->depth.ReadDepthTextureMode(static_cast<Il2CppObject*>(cameraObject), outModeFlags);
        return MapDepthStatus(st);
    } catch (...) {
        return UgevrIl2CppDepth_InternalError;
    }
}

UGEVR_IL2CPP_DEPTH_API int32_t __cdecl UgevrIl2CppDepth_ConfigureDepthTextureMode(
    void* cameraObject,
    uint32_t modeFlags,
    uint8_t replaceExisting) noexcept {
    try {
        if (!cameraObject) return UgevrIl2CppDepth_InvalidArgument;
        if (!Il2CppDepthTextureDiscovery::IsValidDepthModeFlags(modeFlags)) {
            return UgevrIl2CppDepth_InvalidValue;
        }

        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppDepth_Busy;
        if (!g_state) return UgevrIl2CppDepth_NotInitialized;
        if (guard.CallerThreadId() != g_state->ownerThreadId) return UgevrIl2CppDepth_WrongThread;
        if (g_state->shuttingDown) return UgevrIl2CppDepth_ShuttingDown;

        const Il2CppDepthStatus st = g_state->depth.ConfigureDepthTextureMode(
            static_cast<Il2CppObject*>(cameraObject),
            modeFlags,
            replaceExisting != 0u);
        return MapDepthStatus(st);
    } catch (...) {
        return UgevrIl2CppDepth_InternalError;
    }
}

UGEVR_IL2CPP_DEPTH_API int32_t __cdecl UgevrIl2CppDepth_RestoreCamera(
    void* cameraObject) noexcept {
    try {
        if (!cameraObject) return UgevrIl2CppDepth_InvalidArgument;

        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppDepth_Busy;
        if (!g_state) return UgevrIl2CppDepth_NotInitialized;
        if (guard.CallerThreadId() != g_state->ownerThreadId) return UgevrIl2CppDepth_WrongThread;

        const Il2CppDepthStatus st =
            g_state->depth.RestoreCamera(static_cast<Il2CppObject*>(cameraObject));
        return MapDepthStatus(st);
    } catch (...) {
        return UgevrIl2CppDepth_InternalError;
    }
}

UGEVR_IL2CPP_DEPTH_API int32_t __cdecl UgevrIl2CppDepth_RestoreAll(
    UgevrIl2CppDepthRestoreSummaryC* outSummary) noexcept {
    try {
        if (outSummary != nullptr) {
            const UgevrIl2CppDepthStatus hdrSt = ValidateHeader(outSummary);
            if (hdrSt != UgevrIl2CppDepth_Ok) return hdrSt;
            ClearOutputKeepingHeader(outSummary);
        }

        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppDepth_Busy;
        if (!g_state) return UgevrIl2CppDepth_NotInitialized;
        if (guard.CallerThreadId() != g_state->ownerThreadId) return UgevrIl2CppDepth_WrongThread;

        Il2CppDepthRestoreSummary summary{};
        const Il2CppDepthStatus st = g_state->depth.RestoreAll(&summary);
        if (outSummary != nullptr) {
            outSummary->attemptedCount = summary.attemptedCount;
            outSummary->restoredCount = summary.restoredCount;
            outSummary->skippedDestroyedOrReplacedCount = summary.skippedDestroyedOrReplacedCount;
            outSummary->faultCount = summary.faultCount;
        }
        return MapDepthStatus(st);
    } catch (...) {
        return UgevrIl2CppDepth_InternalError;
    }
}

UGEVR_IL2CPP_DEPTH_API int32_t __cdecl UgevrIl2CppDepth_QueryGlobalTextures(
    UgevrIl2CppDepthGlobalSnapshotC* outSnapshot) noexcept {
    try {
        const UgevrIl2CppDepthStatus hdrSt = ValidateHeader(outSnapshot);
        if (hdrSt != UgevrIl2CppDepth_Ok) return hdrSt;

        auto fail = [outSnapshot](UgevrIl2CppDepthStatus status) noexcept -> int32_t {
            ClearOutputKeepingHeader(outSnapshot);
            return status;
        };

        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) return fail(UgevrIl2CppDepth_Busy);
        if (!g_state) return fail(UgevrIl2CppDepth_NotInitialized);
        if (guard.CallerThreadId() != g_state->ownerThreadId) return fail(UgevrIl2CppDepth_WrongThread);
        if (g_state->shuttingDown) return fail(UgevrIl2CppDepth_ShuttingDown);

        Il2CppGlobalDepthMotionSnapshot snap;
        const Il2CppDepthStatus st = g_state->depth.QueryGlobalTextures(&snap);
        if (st != Il2CppDepthStatus::Ok) {
            return fail(MapDepthStatus(st));
        }

        outSnapshot->depthPropertyId = snap.depthPropertyId;
        outSnapshot->motionVectorsPropertyId = snap.motionVectorsPropertyId;
        CopyGlobalTexInfo(snap.depthTexture, outSnapshot->depthTexture);
        CopyGlobalTexInfo(snap.motionVectorsTexture, outSnapshot->motionVectorsTexture);
        return UgevrIl2CppDepth_Ok;
    } catch (...) {
        return UgevrIl2CppDepth_InternalError;
    }
}
