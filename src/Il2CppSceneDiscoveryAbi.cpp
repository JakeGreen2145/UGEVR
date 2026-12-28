#ifndef UGEVR_IL2CPP_SCENE_DISCOVERY_ABI_EXPORTS
#define UGEVR_IL2CPP_SCENE_DISCOVERY_ABI_EXPORTS
#endif
#include "Il2CppSceneDiscoveryAbi.h"

#include "Il2CppSceneObjectDiscovery.h"
#include "Il2CppAbiSupport.h"

#include <cstring>
#include <new>

namespace {

using namespace ugevr::il2cpp;

struct AbiSceneState {
    // Declared in dependency order so destruction tears down discovery -> runtimeApi.
    Il2CppRuntimeApi runtimeApi{};
    Il2CppSceneObjectDiscovery discovery{};
    uint32_t ownerThreadId = 0u;
    UgevrIl2CppSceneSnapshotC cachedSnapshotC{};
    uint32_t cachedGeneration = 0u;
    bool hasCachedSnapshotC = false;
};

// Pure aggregate zero-static-constructor synchronization and raw heap state pointer.
// No DllMain, no global C++ constructors/destructors, no global hooks.
AbiStateLock g_stateLock{};
AbiSceneState* g_state = nullptr;

constexpr AbiChecks<UgevrIl2CppSceneStatus> abi{
    UGEVR_IL2CPP_SCENE_DISCOVERY_ABI_VERSION, UgevrIl2CppScene_Ok,
    UgevrIl2CppScene_InvalidArgument, UgevrIl2CppScene_AbiVersionMismatch, UgevrIl2CppScene_StructSizeMismatch,
    UgevrIl2CppScene_Busy, UgevrIl2CppScene_NotInitialized, UgevrIl2CppScene_WrongThread
};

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
        const UgevrIl2CppSceneStatus hdrSt = abi.ValidateHeader(params);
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
        const UgevrIl2CppSceneStatus hdrSt = abi.ValidateHeader(outSnapshot);
        if (hdrSt != UgevrIl2CppScene_Ok) return hdrSt;

        auto fail = [outSnapshot](UgevrIl2CppSceneStatus status) noexcept -> int32_t {
            ClearOutputKeepingHeader(outSnapshot);
            return status;
        };

        SrwExclusiveGuard guard(g_stateLock);
        if (const auto status = abi.RequireOwner(guard, g_state); status != UgevrIl2CppScene_Ok) return fail(status);

        Il2CppSceneSnapshot snap;
        const Il2CppSceneStatus st = g_state->discovery.Poll(&snap);
        if (st != Il2CppSceneStatus::Ok) {
            return fail(MapSceneStatus(st));
        }

        if (!snap.changed &&
            g_state->hasCachedSnapshotC &&
            g_state->cachedGeneration == snap.sceneGeneration) {
            // Steady-state fast path: single memcpy from pre-marshalled C snapshot
            // (skips ~2.66 KB pre-zero memset and all field/string marshalling).
            std::memcpy(outSnapshot, &g_state->cachedSnapshotC, sizeof(UgevrIl2CppSceneSnapshotC));
            return UgevrIl2CppScene_Ok;
        }

        UgevrIl2CppSceneSnapshotC& cached = g_state->cachedSnapshotC;
        std::memset(&cached, 0, sizeof(cached));
        cached.structSize = sizeof(UgevrIl2CppSceneSnapshotC);
        cached.abiVersion = UGEVR_IL2CPP_SCENE_DISCOVERY_ABI_VERSION;
        cached.sceneGeneration = snap.sceneGeneration;
        cached.activeSceneHandle = snap.activeSceneHandle;
        cached.activeSceneRootCount = snap.activeSceneRootCount;
        cached.sceneCount = snap.sceneCount;
        const uint32_t copyCount = (snap.enumeratedCount <= UGEVR_IL2CPP_SCENE_MAX_ENUMERATED)
            ? snap.enumeratedCount
            : UGEVR_IL2CPP_SCENE_MAX_ENUMERATED;
        cached.enumeratedCount = copyCount;
        cached.changed = 0u;
        cached.activeSceneLoaded = snap.activeSceneLoaded ? 1u : 0u;
        cached.truncated = snap.truncated ? 1u : 0u;
        cached.loadedScenesHash = snap.loadedScenesHash;
        if (snap.activeSceneName[0] != '\0') CopyFixed(cached.activeSceneName, snap.activeSceneName);
        if (snap.activeScenePath[0] != '\0') CopyFixed(cached.activeScenePath, snap.activeScenePath);

        for (uint32_t i = 0u; i < copyCount; ++i) {
            UgevrIl2CppSceneEntryC& dst = cached.scenes[i];
            const Il2CppSceneEntry& src = snap.scenes[i];
            dst.handle = src.handle;
            dst.rootCount = src.rootCount;
            dst.isLoaded = src.isLoaded ? 1u : 0u;
            if (src.name[0] != '\0') CopyFixed(dst.name, src.name);
        }

        g_state->cachedGeneration = snap.sceneGeneration;
        g_state->hasCachedSnapshotC = true;

        std::memcpy(outSnapshot, &cached, sizeof(UgevrIl2CppSceneSnapshotC));
        outSnapshot->changed = snap.changed ? 1u : 0u;
        return UgevrIl2CppScene_Ok;
    } catch (...) {
        return UgevrIl2CppScene_InternalError;
    }
}

UGEVR_IL2CPP_SCENE_API int32_t __cdecl UgevrIl2CppScene_ReadDiagnostics(
    UgevrIl2CppSceneDiagnosticsC* outDiagnostics) noexcept {
    try {
        const UgevrIl2CppSceneStatus hdrSt = abi.ValidateHeader(outDiagnostics);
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
