#ifndef UGEVR_IL2CPP_CAMERA_RIG_ABI_EXPORTS
#define UGEVR_IL2CPP_CAMERA_RIG_ABI_EXPORTS
#endif
#include "Il2CppCameraRigAbi.h"

#include "Il2CppCameraRigBridge.h"
#include "Il2CppAbiSupport.h"

namespace {

using namespace ugevr::il2cpp;

struct AbiRigState {
    // Declared in dependency order so destruction tears down rig -> runtimeApi.
    Il2CppRuntimeApi runtimeApi{};
    Il2CppCameraRigBridge rig{};
    uint32_t ownerThreadId = 0u;
    bool shuttingDown = false;

    UgevrIl2CppRigStatus DuplicateInitStatus() const noexcept {
        return shuttingDown ? UgevrIl2CppRig_ShuttingDown : UgevrIl2CppRig_AlreadyInitialized;
    }
};

AbiModule<AbiRigState, UgevrIl2CppRigStatus> abi{
    UGEVR_IL2CPP_CAMERA_RIG_ABI_VERSION, UgevrIl2CppRig_Ok,
    UgevrIl2CppRig_InvalidArgument, UgevrIl2CppRig_AbiVersionMismatch, UgevrIl2CppRig_StructSizeMismatch,
    UgevrIl2CppRig_Busy, UgevrIl2CppRig_NotInitialized, UgevrIl2CppRig_WrongThread,
    UgevrIl2CppRig_OutOfMemory, UgevrIl2CppRig_MissingCapabilities, UgevrIl2CppRig_InternalError
};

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
    if (const auto status = abi.ValidateInit(params); status != UgevrIl2CppRig_Ok) return status;
    if (params->abiOverride > static_cast<uint32_t>(Il2CppRigAbiMode::Marshalled6000)) {
        return UgevrIl2CppRig_InvalidValue;
    }
    return abi.Initialize(params->gameAssemblyModule, [&](AbiRigState* state) {
        const Il2CppRigStatus rigSt = state->rig.Initialize(
            state->runtimeApi,
            static_cast<Il2CppRigAbiMode>(params->abiOverride));
        return MapRigStatus(rigSt);
    });
}

UGEVR_IL2CPP_RIG_API int32_t __cdecl UgevrIl2CppRig_Shutdown() noexcept {
    return abi.Shutdown([](AbiRigState* state) {
        state->shuttingDown = true;
        return MapRigStatus(state->rig.Reset());
    });
}

UGEVR_IL2CPP_RIG_API int32_t __cdecl UgevrIl2CppRig_ReadDiagnostics(
    UgevrIl2CppRigDiagnosticsC* outDiagnostics) noexcept {
    return abi.ReadDiagnostics(outDiagnostics, [&](AbiRigState* state) {
        const auto& rd = state->rig.Diagnostics();
        outDiagnostics->abiMode = static_cast<uint32_t>(rd.abiMode);
        outDiagnostics->resolvedIcallCount = rd.resolvedIcallCount;
        outDiagnostics->trackedMountCount = rd.trackedMountCount;
        outDiagnostics->initialized = rd.initialized ? 1u : 0u;
        outDiagnostics->shuttingDown = state->shuttingDown ? 1u : 0u;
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
    });
}

UGEVR_IL2CPP_RIG_API int32_t __cdecl UgevrIl2CppRig_ReadWorldPose(
    void* transformObject,
    UgevrIl2CppRigPoseC* outPose) noexcept {
    if (!outPose) return UgevrIl2CppRig_InvalidArgument;
    *outPose = {};
    if (!transformObject) return UgevrIl2CppRig_InvalidArgument;
    return abi.Invoke([&](AbiRigState* state) {
        Il2CppRigPose pose{};
        const Il2CppRigStatus st = state->rig.ReadWorldPose(
            static_cast<Il2CppObject*>(transformObject), &pose);
        if (st == Il2CppRigStatus::Ok) ToCPose(pose, outPose);
        return MapRigStatus(st);
    });
}

UGEVR_IL2CPP_RIG_API int32_t __cdecl UgevrIl2CppRig_ReadLocalPose(
    void* transformObject,
    UgevrIl2CppRigPoseC* outPose) noexcept {
    if (!outPose) return UgevrIl2CppRig_InvalidArgument;
    *outPose = {};
    if (!transformObject) return UgevrIl2CppRig_InvalidArgument;
    return abi.Invoke([&](AbiRigState* state) {
        Il2CppRigPose pose{};
        const Il2CppRigStatus st = state->rig.ReadLocalPose(
            static_cast<Il2CppObject*>(transformObject), &pose);
        if (st == Il2CppRigStatus::Ok) ToCPose(pose, outPose);
        return MapRigStatus(st);
    });
}

UGEVR_IL2CPP_RIG_API int32_t __cdecl UgevrIl2CppRig_WriteWorldPose(
    void* transformObject,
    const UgevrIl2CppRigPoseC* pose) noexcept {
    if (!transformObject || !pose) return UgevrIl2CppRig_InvalidArgument;
    return abi.Invoke([&](AbiRigState* state) {
        if (state->shuttingDown) return UgevrIl2CppRig_ShuttingDown;

        return MapRigStatus(state->rig.WriteWorldPose(
            static_cast<Il2CppObject*>(transformObject), FromCPose(*pose)));
    });
}

UGEVR_IL2CPP_RIG_API int32_t __cdecl UgevrIl2CppRig_WriteLocalPose(
    void* transformObject,
    const UgevrIl2CppRigPoseC* pose) noexcept {
    if (!transformObject || !pose) return UgevrIl2CppRig_InvalidArgument;
    return abi.Invoke([&](AbiRigState* state) {
        if (state->shuttingDown) return UgevrIl2CppRig_ShuttingDown;

        return MapRigStatus(state->rig.WriteLocalPose(
            static_cast<Il2CppObject*>(transformObject), FromCPose(*pose)));
    });
}

UGEVR_IL2CPP_RIG_API int32_t __cdecl UgevrIl2CppRig_RestoreMount(
    void* transformObject) noexcept {
    if (!transformObject) return UgevrIl2CppRig_InvalidArgument;
    return abi.Invoke([&](AbiRigState* state) {
        return MapRigStatus(state->rig.RestoreMount(
            static_cast<Il2CppObject*>(transformObject)));
    });
}

UGEVR_IL2CPP_RIG_API int32_t __cdecl UgevrIl2CppRig_RestoreAll(
    UgevrIl2CppRigRestoreSummaryC* outSummary) noexcept {
    if (outSummary) {
        const UgevrIl2CppRigStatus hdrSt = abi.ValidateHeader(outSummary);
        if (hdrSt != UgevrIl2CppRig_Ok) return hdrSt;
        ClearOutputKeepingHeader(outSummary);
    }
    return abi.Invoke([&](AbiRigState* state) {
        Il2CppRigRestoreSummary summary{};
        const Il2CppRigStatus st = state->rig.RestoreAll(&summary);
        if (outSummary) {
            outSummary->attemptedCount = summary.attemptedCount;
            outSummary->restoredCount = summary.restoredCount;
            outSummary->skippedDestroyedCount = summary.skippedDestroyedCount;
            outSummary->faultCount = summary.faultCount;
        }
        return MapRigStatus(st);
    });
}
