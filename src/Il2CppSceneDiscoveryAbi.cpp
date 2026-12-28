#ifndef UGEVR_IL2CPP_SCENE_DISCOVERY_ABI_EXPORTS
#define UGEVR_IL2CPP_SCENE_DISCOVERY_ABI_EXPORTS
#endif
#include "Il2CppSceneDiscoveryAbi.h"

#include "Il2CppSceneObjectDiscovery.h"
#include "Il2CppAbiSupport.h"

#include <cstring>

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

    UgevrIl2CppSceneStatus DuplicateInitStatus() const noexcept {
        return UgevrIl2CppScene_AlreadyInitialized;
    }
};

AbiModule<AbiSceneState, UgevrIl2CppSceneStatus> abi{
    UGEVR_IL2CPP_SCENE_DISCOVERY_ABI_VERSION, UgevrIl2CppScene_Ok,
    UgevrIl2CppScene_InvalidArgument, UgevrIl2CppScene_AbiVersionMismatch, UgevrIl2CppScene_StructSizeMismatch,
    UgevrIl2CppScene_Busy, UgevrIl2CppScene_NotInitialized, UgevrIl2CppScene_WrongThread,
    UgevrIl2CppScene_OutOfMemory, UgevrIl2CppScene_MissingCapabilities, UgevrIl2CppScene_InternalError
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
    if (const auto status = abi.ValidateInit(params); status != UgevrIl2CppScene_Ok) return status;
    return abi.Initialize(params->gameAssemblyModule, [&](AbiSceneState* state) {
        const Il2CppSceneStatus sceneSt = state->discovery.Initialize(state->runtimeApi);
        return MapSceneStatus(sceneSt);
    });
}

UGEVR_IL2CPP_SCENE_API int32_t __cdecl UgevrIl2CppScene_PollScene(
    UgevrIl2CppSceneSnapshotC* outSnapshot) noexcept {
    return abi.Read(outSnapshot, [&](AbiSceneState* state) {
        Il2CppSceneSnapshot snap;
        const Il2CppSceneStatus st = state->discovery.Poll(&snap);
        if (st != Il2CppSceneStatus::Ok) {
            return MapSceneStatus(st);
        }

        if (!snap.changed &&
            state->hasCachedSnapshotC &&
            state->cachedGeneration == snap.sceneGeneration) {
            // Steady-state fast path: single memcpy from pre-marshalled C snapshot
            // (skips ~2.66 KB pre-zero memset and all field/string marshalling).
            std::memcpy(outSnapshot, &state->cachedSnapshotC, sizeof(UgevrIl2CppSceneSnapshotC));
            return UgevrIl2CppScene_Ok;
        }

        UgevrIl2CppSceneSnapshotC& cached = state->cachedSnapshotC;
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

        state->cachedGeneration = snap.sceneGeneration;
        state->hasCachedSnapshotC = true;

        std::memcpy(outSnapshot, &cached, sizeof(UgevrIl2CppSceneSnapshotC));
        outSnapshot->changed = snap.changed ? 1u : 0u;
        return UgevrIl2CppScene_Ok;
    });
}

UGEVR_IL2CPP_SCENE_API int32_t __cdecl UgevrIl2CppScene_ReadDiagnostics(
    UgevrIl2CppSceneDiagnosticsC* outDiagnostics) noexcept {
    return abi.ReadDiagnostics(outDiagnostics, [&](AbiSceneState* state) {
        const auto& sd = state->discovery.Diagnostics();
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
    });
}

UGEVR_IL2CPP_SCENE_API int32_t __cdecl UgevrIl2CppScene_Shutdown() noexcept {
    return abi.Shutdown([](AbiSceneState* state) {
        (void)state->discovery.Reset();
        return UgevrIl2CppScene_Ok;
    });
}
