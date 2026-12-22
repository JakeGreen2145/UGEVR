#ifndef UGEVR_IL2CPP_SCENE_DISCOVERY_ABI_EXPORTS
#define UGEVR_IL2CPP_SCENE_DISCOVERY_ABI_EXPORTS
#endif
#include "Il2CppSceneDiscoveryAbi.h"

#include "Il2CppSceneObjectDiscovery.h"

#include <atomic>
#include <cstring>
#include <new>

namespace {

using namespace ugevr::il2cpp;

struct AbiSceneState {
    // Declared in dependency order so destruction tears down discovery -> runtimeApi.
    Il2CppRuntimeApi runtimeApi{};
    Il2CppSceneObjectDiscovery discovery{};
    uint32_t ownerThreadId = 0u;
};

// Pure aggregate zero-static-constructor synchronization and raw heap state pointer.
// No DllMain, no global C++ constructors/destructors, no global hooks.
SRWLOCK g_stateLock = SRWLOCK_INIT;
std::atomic<uint32_t> g_lockHolderTid{0u};
static_assert(std::atomic<uint32_t>::is_always_lock_free, "g_lockHolderTid must be lock-free");
AbiSceneState* g_state = nullptr;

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
UgevrIl2CppSceneStatus ValidateHeader(const T* ptr) noexcept {
    if (!ptr) return UgevrIl2CppScene_InvalidArgument;
    if (ptr->abiVersion != UGEVR_IL2CPP_SCENE_DISCOVERY_ABI_VERSION) return UgevrIl2CppScene_AbiVersionMismatch;
    if (ptr->structSize != sizeof(T)) return UgevrIl2CppScene_StructSizeMismatch;
    return UgevrIl2CppScene_Ok;
}

template <typename T>
void ClearOutputKeepingHeader(T* ptr) noexcept {
    const uint32_t sz = ptr->structSize;
    const uint32_t ver = ptr->abiVersion;
    std::memset(ptr, 0, sizeof(T));
    ptr->structSize = sz;
    ptr->abiVersion = ver;
}

template <size_t N>
void CopyFixed(char (&dst)[N], const char* src) noexcept {
    dst[0] = '\0';
    if (!src) return;
    size_t i = 0u;
    while (i + 1u < N && src[i] != '\0') {
        dst[i] = src[i];
        ++i;
    }
    dst[i] = '\0';
}

UgevrIl2CppSceneStatus MapSceneStatus(Il2CppSceneStatus st) noexcept {
    switch (st) {
    case Il2CppSceneStatus::Ok: return UgevrIl2CppScene_Ok;
    case Il2CppSceneStatus::NotInitialized: return UgevrIl2CppScene_NotInitialized;
    case Il2CppSceneStatus::WrongThread: return UgevrIl2CppScene_WrongThread;
    case Il2CppSceneStatus::InvalidArgument: return UgevrIl2CppScene_InvalidArgument;
    case Il2CppSceneStatus::InvalidValue: return UgevrIl2CppScene_InvalidValue;
    case Il2CppSceneStatus::MissingExport: return UgevrIl2CppScene_MissingCapabilities;
    case Il2CppSceneStatus::Fault: return UgevrIl2CppScene_Fault;
    default: return UgevrIl2CppScene_InternalError;
    }
}

} // namespace

UGEVR_IL2CPP_SCENE_API uint32_t __cdecl UgevrIl2CppScene_GetAbiVersion() noexcept {
    return UGEVR_IL2CPP_SCENE_DISCOVERY_ABI_VERSION;
}

UGEVR_IL2CPP_SCENE_API int32_t __cdecl UgevrIl2CppScene_Initialize(
    const UgevrIl2CppSceneInitParams* params) noexcept {
    try {
        const UgevrIl2CppSceneStatus hdrSt = ValidateHeader(params);
        if (hdrSt != UgevrIl2CppScene_Ok) return hdrSt;
        if (!params->gameAssemblyModule) return UgevrIl2CppScene_InvalidArgument;

        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppScene_Busy;
        if (g_state != nullptr) return UgevrIl2CppScene_AlreadyInitialized;

        auto* state = new (std::nothrow) AbiSceneState();
        if (!state) return UgevrIl2CppScene_OutOfMemory;

        state->ownerThreadId = guard.CallerThreadId();

        const Il2CppRuntimeStatus rtSt =
            state->runtimeApi.Initialize(static_cast<HMODULE>(params->gameAssemblyModule));
        if (rtSt != Il2CppRuntimeStatus::Ok) {
            delete state;
            return (rtSt == Il2CppRuntimeStatus::MissingExport)
                ? UgevrIl2CppScene_MissingCapabilities
                : UgevrIl2CppScene_InvalidArgument;
        }

        const Il2CppSceneStatus sceneSt = state->discovery.Initialize(state->runtimeApi);
        if (sceneSt != Il2CppSceneStatus::Ok) {
            state->runtimeApi.Reset();
            delete state;
            return MapSceneStatus(sceneSt);
        }

        g_state = state;
        return UgevrIl2CppScene_Ok;
    } catch (...) {
        return UgevrIl2CppScene_InternalError;
    }
}

UGEVR_IL2CPP_SCENE_API int32_t __cdecl UgevrIl2CppScene_PollScene(
    UgevrIl2CppSceneSnapshotC* outSnapshot) noexcept {
    try {
        const UgevrIl2CppSceneStatus hdrSt = ValidateHeader(outSnapshot);
        if (hdrSt != UgevrIl2CppScene_Ok) return hdrSt;
        ClearOutputKeepingHeader(outSnapshot);

        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppScene_Busy;
        if (!g_state) return UgevrIl2CppScene_NotInitialized;
        if (guard.CallerThreadId() != g_state->ownerThreadId) return UgevrIl2CppScene_WrongThread;

        Il2CppSceneSnapshot snap;
        const Il2CppSceneStatus st = g_state->discovery.Poll(&snap);
        if (st != Il2CppSceneStatus::Ok) {
            return MapSceneStatus(st);
        }

        outSnapshot->sceneGeneration = snap.sceneGeneration;
        outSnapshot->activeSceneHandle = snap.activeSceneHandle;
        outSnapshot->activeSceneRootCount = snap.activeSceneRootCount;
        outSnapshot->sceneCount = snap.sceneCount;
        const uint32_t copyCount = (snap.enumeratedCount <= UGEVR_IL2CPP_SCENE_MAX_ENUMERATED)
            ? snap.enumeratedCount
            : UGEVR_IL2CPP_SCENE_MAX_ENUMERATED;
        outSnapshot->enumeratedCount = copyCount;
        outSnapshot->changed = snap.changed ? 1u : 0u;
        outSnapshot->activeSceneLoaded = snap.activeSceneLoaded ? 1u : 0u;
        outSnapshot->truncated = snap.truncated ? 1u : 0u;
        outSnapshot->loadedScenesHash = snap.loadedScenesHash;
        if (snap.activeSceneName[0] != '\0') CopyFixed(outSnapshot->activeSceneName, snap.activeSceneName);
        if (snap.activeScenePath[0] != '\0') CopyFixed(outSnapshot->activeScenePath, snap.activeScenePath);

        for (uint32_t i = 0u; i < copyCount; ++i) {
            UgevrIl2CppSceneEntryC& dst = outSnapshot->scenes[i];
            const Il2CppSceneEntry& src = snap.scenes[i];
            dst.handle = src.handle;
            dst.rootCount = src.rootCount;
            dst.isLoaded = src.isLoaded ? 1u : 0u;
            if (src.name[0] != '\0') CopyFixed(dst.name, src.name);
        }

        return UgevrIl2CppScene_Ok;
    } catch (...) {
        return UgevrIl2CppScene_InternalError;
    }
}

UGEVR_IL2CPP_SCENE_API int32_t __cdecl UgevrIl2CppScene_ReadDiagnostics(
    UgevrIl2CppSceneDiagnosticsC* outDiagnostics) noexcept {
    try {
        const UgevrIl2CppSceneStatus hdrSt = ValidateHeader(outDiagnostics);
        if (hdrSt != UgevrIl2CppScene_Ok) return hdrSt;
        ClearOutputKeepingHeader(outDiagnostics);

        SrwSharedGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppScene_Busy;
        if (!g_state) {
            return UgevrIl2CppScene_Ok;
        }

        const auto& sd = g_state->discovery.Diagnostics();
        outDiagnostics->ownerThreadId = g_state->ownerThreadId;
        outDiagnostics->abiMode = static_cast<uint32_t>(sd.abiMode);
        outDiagnostics->resolvedIcallCount = sd.resolvedIcallCount;
        outDiagnostics->currentGeneration = sd.currentGeneration;
        outDiagnostics->initialized = sd.initialized ? 1u : 0u;
        outDiagnostics->hasGetActiveScene = sd.hasGetActiveScene ? 1u : 0u;
        outDiagnostics->hasGetSceneCount = sd.hasGetSceneCount ? 1u : 0u;
        outDiagnostics->hasGetSceneAt = sd.hasGetSceneAt ? 1u : 0u;
        outDiagnostics->hasGetName = sd.hasGetName ? 1u : 0u;
        outDiagnostics->hasGetPath = sd.hasGetPath ? 1u : 0u;
        outDiagnostics->hasGetIsLoaded = sd.hasGetIsLoaded ? 1u : 0u;
        outDiagnostics->hasGetRootCount = sd.hasGetRootCount ? 1u : 0u;
        outDiagnostics->totalPolls = sd.totalPolls;
        outDiagnostics->transitionCount = sd.transitionCount;
        outDiagnostics->sehFaults = sd.sehFaults;
        return UgevrIl2CppScene_Ok;
    } catch (...) {
        return UgevrIl2CppScene_InternalError;
    }
}

UGEVR_IL2CPP_SCENE_API int32_t __cdecl UgevrIl2CppScene_Shutdown() noexcept {
    try {
        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppScene_Busy;
        if (!g_state) return UgevrIl2CppScene_Ok;
        if (guard.CallerThreadId() != g_state->ownerThreadId) return UgevrIl2CppScene_WrongThread;

        (void)g_state->discovery.Reset();
        g_state->runtimeApi.Reset();
        delete g_state;
        g_state = nullptr;
        return UgevrIl2CppScene_Ok;
    } catch (...) {
        return UgevrIl2CppScene_InternalError;
    }
}
