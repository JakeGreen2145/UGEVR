#ifndef UGEVR_IL2CPP_AUDIO_LISTENER_ABI_EXPORTS
#define UGEVR_IL2CPP_AUDIO_LISTENER_ABI_EXPORTS
#endif
#include "Il2CppAudioListenerAbi.h"

#include "Il2CppAudioListenerBridge.h"
#include "Il2CppAbiSupport.h"

#include <cstring>

namespace {

using namespace ugevr::il2cpp;

struct AbiAudioState {
    // Declared in dependency order so destruction tears down audio -> runtimeApi.
    Il2CppRuntimeApi runtimeApi{};
    Il2CppAudioListenerBridge audio{};
    uint32_t ownerThreadId = 0u;
    bool shuttingDown = false;

    UgevrIl2CppAudioStatus DuplicateInitStatus() const noexcept {
        return shuttingDown ? UgevrIl2CppAudio_ShuttingDown : UgevrIl2CppAudio_AlreadyInitialized;
    }
};

AbiModule<AbiAudioState, UgevrIl2CppAudioStatus> abi{
    UGEVR_IL2CPP_AUDIO_LISTENER_ABI_VERSION, UgevrIl2CppAudio_Ok,
    UgevrIl2CppAudio_InvalidArgument, UgevrIl2CppAudio_AbiVersionMismatch, UgevrIl2CppAudio_StructSizeMismatch,
    UgevrIl2CppAudio_Busy, UgevrIl2CppAudio_NotInitialized, UgevrIl2CppAudio_WrongThread,
    UgevrIl2CppAudio_OutOfMemory, UgevrIl2CppAudio_MissingCapabilities, UgevrIl2CppAudio_InternalError
};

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
    if (const auto status = abi.ValidateInit(params); status != UgevrIl2CppAudio_Ok) return status;
    if (params->abiOverride > static_cast<uint32_t>(Il2CppAudioAbiMode::Marshalled6000)) {
        return UgevrIl2CppAudio_InvalidValue;
    }
    const size_t arrayDataOffset = (params->arrayDataOffset == 0u)
        ? 32u
        : static_cast<size_t>(params->arrayDataOffset);
    if (arrayDataOffset < 16u || arrayDataOffset > 128u) {
        return UgevrIl2CppAudio_InvalidArgument;
    }
    return abi.Initialize(params->gameAssemblyModule, [&](AbiAudioState* state) {
        const auto modeOverride = static_cast<Il2CppAudioAbiMode>(params->abiOverride);
        const auto marshalFn = reinterpret_cast<Il2CppAudioMarshalObjectFn>(params->marshalObject);
        const Il2CppAudioStatus audioSt = state->audio.Initialize(
            state->runtimeApi,
            modeOverride,
            marshalFn,
            params->marshalUser,
            arrayDataOffset);
        return MapAudioStatus(audioSt);
    });
}

UGEVR_IL2CPP_AUDIO_API int32_t __cdecl UgevrIl2CppAudio_Shutdown() noexcept {
    return abi.Shutdown([](AbiAudioState* state) {
        state->shuttingDown = true;
        return MapAudioStatus(state->audio.Reset());
    });
}

UGEVR_IL2CPP_AUDIO_API int32_t __cdecl UgevrIl2CppAudio_ReadDiagnostics(
    UgevrIl2CppAudioDiagnosticsC* outDiagnostics) noexcept {
    return abi.ReadDiagnostics(outDiagnostics, [&](AbiAudioState* state) {
        const auto& d = state->audio.Diagnostics();
        outDiagnostics->abiMode = static_cast<uint32_t>(d.abiMode);
        outDiagnostics->resolvedIcallCount = d.resolvedIcallCount;
        outDiagnostics->trackedListenerCount = d.trackedListenerCount;
        outDiagnostics->initialized = d.initialized ? 1u : 0u;
        outDiagnostics->shuttingDown = state->shuttingDown ? 1u : 0u;
        outDiagnostics->hasFindObjectsOfType = d.hasFindObjectsOfType ? 1u : 0u;
        outDiagnostics->hasIsActiveAndEnabled = d.hasIsActiveAndEnabled ? 1u : 0u;
        outDiagnostics->hasGetTransform = d.hasGetTransform ? 1u : 0u;
        outDiagnostics->hasWorldPoseRead = d.hasWorldPoseRead ? 1u : 0u;
        outDiagnostics->hasWorldPoseWrite = d.hasWorldPoseWrite ? 1u : 0u;
        outDiagnostics->supportsDiscovery = d.supportsDiscovery ? 1u : 0u;
        outDiagnostics->supportsReversibleSync = d.supportsReversibleSync ? 1u : 0u;
        outDiagnostics->discoveryScans = d.discoveryScans;
        outDiagnostics->totalPoseReads = d.totalPoseReads;
        outDiagnostics->totalPoseSyncs = d.totalPoseSyncs;
        outDiagnostics->totalRestorations = d.totalRestorations;
        outDiagnostics->destroyedOrReplacedSkips = d.destroyedOrReplacedSkips;
        outDiagnostics->readFaults = d.readFaults;
        outDiagnostics->verificationFailures = d.verificationFailures;
    });
}

UGEVR_IL2CPP_AUDIO_API int32_t __cdecl UgevrIl2CppAudio_DiscoverActiveListener(
    uint8_t forceRediscover,
    UgevrIl2CppAudioListenerInfoC* outInfo) noexcept {
    return abi.Read(outInfo, [&](AbiAudioState* state) {
        if (state->shuttingDown) return UgevrIl2CppAudio_ShuttingDown;

        Il2CppAudioListenerInfo info{};
        const Il2CppAudioStatus st = state->audio.DiscoverActiveListener(&info, forceRediscover != 0u);
        if (st != Il2CppAudioStatus::Ok) {
            return MapAudioStatus(st);
        }

        CopyListenerInfoToC(info, *outInfo);
        return UgevrIl2CppAudio_Ok;
    });
}

UGEVR_IL2CPP_AUDIO_API int32_t __cdecl UgevrIl2CppAudio_ReadListenerPose(
    void* listenerObject,
    UgevrIl2CppAudioPoseC* outPose) noexcept {
    if (!outPose) return UgevrIl2CppAudio_InvalidArgument;
    *outPose = {};
    if (!listenerObject) return UgevrIl2CppAudio_InvalidArgument;
    return abi.Invoke([&](AbiAudioState* state) {
        Il2CppAudioPose pose{};
        const Il2CppAudioStatus st = state->audio.ReadListenerPose(
            static_cast<Il2CppObject*>(listenerObject),
            &pose);
        if (st != Il2CppAudioStatus::Ok) {
            return MapAudioStatus(st);
        }

        CopyPoseToC(pose, *outPose);
        return UgevrIl2CppAudio_Ok;
    });
}

UGEVR_IL2CPP_AUDIO_API int32_t __cdecl UgevrIl2CppAudio_SyncActiveListenerPose(
    const UgevrIl2CppAudioPoseC* hmdWorldPose,
    uint8_t forceRediscover,
    UgevrIl2CppAudioListenerInfoC* outSyncedInfo) noexcept {
    if (outSyncedInfo != nullptr) {
        const UgevrIl2CppAudioStatus hdrSt = abi.ValidateHeader(outSyncedInfo);
        if (hdrSt != UgevrIl2CppAudio_Ok) return hdrSt;
        ClearOutputKeepingHeader(outSyncedInfo);
    }
    if (!hmdWorldPose) {
        return UgevrIl2CppAudio_InvalidArgument;
    }

    const Il2CppAudioPose pose = FromCPose(*hmdWorldPose);
    if (!Il2CppAudioListenerBridge::IsFiniteVec3(pose.position) ||
        !Il2CppAudioListenerBridge::IsValidUnitQuat(pose.rotation)) {
        return UgevrIl2CppAudio_InvalidValue;
    }
    return abi.Invoke([&](AbiAudioState* state) {
        if (state->shuttingDown) {
            return UgevrIl2CppAudio_ShuttingDown;
        }

        Il2CppAudioListenerInfo info{};
        const Il2CppAudioStatus st = state->audio.SyncActiveListenerPose(
            pose,
            outSyncedInfo ? &info : nullptr,
            forceRediscover != 0u);
        if (st != Il2CppAudioStatus::Ok) {
            return MapAudioStatus(st);
        }

        if (outSyncedInfo) {
            CopyListenerInfoToC(info, *outSyncedInfo);
        }
        return UgevrIl2CppAudio_Ok;
    });
}

UGEVR_IL2CPP_AUDIO_API int32_t __cdecl UgevrIl2CppAudio_SyncListenerPose(
    void* listenerObject,
    const UgevrIl2CppAudioPoseC* hmdWorldPose) noexcept {
    if (!listenerObject || !hmdWorldPose) return UgevrIl2CppAudio_InvalidArgument;

    const Il2CppAudioPose pose = FromCPose(*hmdWorldPose);
    if (!Il2CppAudioListenerBridge::IsFiniteVec3(pose.position) ||
        !Il2CppAudioListenerBridge::IsValidUnitQuat(pose.rotation)) {
        return UgevrIl2CppAudio_InvalidValue;
    }
    return abi.Invoke([&](AbiAudioState* state) {
        if (state->shuttingDown) return UgevrIl2CppAudio_ShuttingDown;

        const Il2CppAudioStatus st = state->audio.SyncListenerPose(
            static_cast<Il2CppObject*>(listenerObject),
            pose);
        return MapAudioStatus(st);
    });
}

UGEVR_IL2CPP_AUDIO_API int32_t __cdecl UgevrIl2CppAudio_RestoreListener(
    void* listenerObject) noexcept {
    if (!listenerObject) return UgevrIl2CppAudio_InvalidArgument;
    return abi.Invoke([&](AbiAudioState* state) {
        const Il2CppAudioStatus st = state->audio.RestoreListener(
            static_cast<Il2CppObject*>(listenerObject));
        return MapAudioStatus(st);
    });
}

UGEVR_IL2CPP_AUDIO_API int32_t __cdecl UgevrIl2CppAudio_RestoreAll(
    UgevrIl2CppAudioRestoreSummaryC* outSummary) noexcept {
    if (outSummary != nullptr) {
        const UgevrIl2CppAudioStatus hdrSt = abi.ValidateHeader(outSummary);
        if (hdrSt != UgevrIl2CppAudio_Ok) return hdrSt;
        ClearOutputKeepingHeader(outSummary);
    }
    return abi.Invoke([&](AbiAudioState* state) {
        Il2CppAudioRestoreSummary summary{};
        const Il2CppAudioStatus st = state->audio.RestoreAll(&summary);
        if (outSummary != nullptr) {
            outSummary->attemptedCount = summary.attemptedCount;
            outSummary->restoredCount = summary.restoredCount;
            outSummary->skippedDestroyedOrReplacedCount = summary.skippedDestroyedOrReplacedCount;
            outSummary->faultCount = summary.faultCount;
        }
        return MapAudioStatus(st);
    });
}
