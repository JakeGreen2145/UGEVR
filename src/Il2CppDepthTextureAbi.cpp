#ifndef UGEVR_IL2CPP_DEPTH_TEXTURE_ABI_EXPORTS
#define UGEVR_IL2CPP_DEPTH_TEXTURE_ABI_EXPORTS
#endif
#include "Il2CppDepthTextureAbi.h"

#include "Il2CppDepthTextureDiscovery.h"
#include "Il2CppAbiSupport.h"

#include <cstring>

namespace {

using namespace ugevr::il2cpp;

struct AbiDepthState {
    // Declared in dependency order so destruction tears down depth -> runtimeApi.
    Il2CppRuntimeApi runtimeApi{};
    Il2CppDepthTextureDiscovery depth{};
    uint32_t ownerThreadId = 0u;
    bool shuttingDown = false;

    UgevrIl2CppDepthStatus DuplicateInitStatus() const noexcept {
        return shuttingDown ? UgevrIl2CppDepth_ShuttingDown : UgevrIl2CppDepth_AlreadyInitialized;
    }
};

AbiModule<AbiDepthState, UgevrIl2CppDepthStatus> abi{
    UGEVR_IL2CPP_DEPTH_TEXTURE_ABI_VERSION, UgevrIl2CppDepth_Ok,
    UgevrIl2CppDepth_InvalidArgument, UgevrIl2CppDepth_AbiVersionMismatch, UgevrIl2CppDepth_StructSizeMismatch,
    UgevrIl2CppDepth_Busy, UgevrIl2CppDepth_NotInitialized, UgevrIl2CppDepth_WrongThread,
    UgevrIl2CppDepth_OutOfMemory, UgevrIl2CppDepth_MissingCapabilities, UgevrIl2CppDepth_InternalError
};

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
    if (const auto status = abi.ValidateInit(params); status != UgevrIl2CppDepth_Ok) return status;
    if (params->abiOverride > static_cast<uint32_t>(Il2CppDepthAbiMode::Marshalled6000)) {
        return UgevrIl2CppDepth_InvalidValue;
    }
    return abi.Initialize(params->gameAssemblyModule, [&](AbiDepthState* state) {
        const auto modeOverride = static_cast<Il2CppDepthAbiMode>(params->abiOverride);
        const auto marshalFn = reinterpret_cast<Il2CppDepthMarshalObjectFn>(params->marshalObject);
        const Il2CppDepthStatus depthSt =
            state->depth.Initialize(state->runtimeApi, modeOverride, marshalFn, params->marshalUser);
        return MapDepthStatus(depthSt);
    });
}

UGEVR_IL2CPP_DEPTH_API int32_t __cdecl UgevrIl2CppDepth_Shutdown() noexcept {
    return abi.Shutdown([](AbiDepthState* state) {
        state->shuttingDown = true;
        return MapDepthStatus(state->depth.Reset());
    });
}

UGEVR_IL2CPP_DEPTH_API int32_t __cdecl UgevrIl2CppDepth_ReadDiagnostics(
    UgevrIl2CppDepthDiagnosticsC* outDiagnostics) noexcept {
    return abi.ReadDiagnostics(outDiagnostics, [&](AbiDepthState* state) {
        const auto& d = state->depth.Diagnostics();
        outDiagnostics->abiMode = static_cast<uint32_t>(d.abiMode);
        outDiagnostics->resolvedIcallCount = d.resolvedIcallCount;
        outDiagnostics->trackedCameraCount = d.trackedCameraCount;
        outDiagnostics->depthPropertyId = d.depthPropertyId;
        outDiagnostics->motionVectorsPropertyId = d.motionVectorsPropertyId;
        outDiagnostics->initialized = d.initialized ? 1u : 0u;
        outDiagnostics->shuttingDown = state->shuttingDown ? 1u : 0u;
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
    });
}

UGEVR_IL2CPP_DEPTH_API int32_t __cdecl UgevrIl2CppDepth_ReadDepthTextureMode(
    void* cameraObject,
    uint32_t* outModeFlags) noexcept {
    if (!outModeFlags) return UgevrIl2CppDepth_InvalidArgument;
    *outModeFlags = 0u;
    if (!cameraObject) return UgevrIl2CppDepth_InvalidArgument;
    return abi.Invoke([&](AbiDepthState* state) {
        const Il2CppDepthStatus st =
            state->depth.ReadDepthTextureMode(static_cast<Il2CppObject*>(cameraObject), outModeFlags);
        return MapDepthStatus(st);
    });
}

UGEVR_IL2CPP_DEPTH_API int32_t __cdecl UgevrIl2CppDepth_ConfigureDepthTextureMode(
    void* cameraObject,
    uint32_t modeFlags,
    uint8_t replaceExisting) noexcept {
    if (!cameraObject) return UgevrIl2CppDepth_InvalidArgument;
    if (!Il2CppDepthTextureDiscovery::IsValidDepthModeFlags(modeFlags)) {
        return UgevrIl2CppDepth_InvalidValue;
    }
    return abi.Invoke([&](AbiDepthState* state) {
        if (state->shuttingDown) return UgevrIl2CppDepth_ShuttingDown;

        const Il2CppDepthStatus st = state->depth.ConfigureDepthTextureMode(
            static_cast<Il2CppObject*>(cameraObject),
            modeFlags,
            replaceExisting != 0u);
        return MapDepthStatus(st);
    });
}

UGEVR_IL2CPP_DEPTH_API int32_t __cdecl UgevrIl2CppDepth_RestoreCamera(
    void* cameraObject) noexcept {
    if (!cameraObject) return UgevrIl2CppDepth_InvalidArgument;
    return abi.Invoke([&](AbiDepthState* state) {
        const Il2CppDepthStatus st =
            state->depth.RestoreCamera(static_cast<Il2CppObject*>(cameraObject));
        return MapDepthStatus(st);
    });
}

UGEVR_IL2CPP_DEPTH_API int32_t __cdecl UgevrIl2CppDepth_RestoreAll(
    UgevrIl2CppDepthRestoreSummaryC* outSummary) noexcept {
    if (outSummary != nullptr) {
        const UgevrIl2CppDepthStatus hdrSt = abi.ValidateHeader(outSummary);
        if (hdrSt != UgevrIl2CppDepth_Ok) return hdrSt;
        ClearOutputKeepingHeader(outSummary);
    }
    return abi.Invoke([&](AbiDepthState* state) {
        Il2CppDepthRestoreSummary summary{};
        const Il2CppDepthStatus st = state->depth.RestoreAll(&summary);
        if (outSummary != nullptr) {
            outSummary->attemptedCount = summary.attemptedCount;
            outSummary->restoredCount = summary.restoredCount;
            outSummary->skippedDestroyedOrReplacedCount = summary.skippedDestroyedOrReplacedCount;
            outSummary->faultCount = summary.faultCount;
        }
        return MapDepthStatus(st);
    });
}

UGEVR_IL2CPP_DEPTH_API int32_t __cdecl UgevrIl2CppDepth_QueryGlobalTextures(
    UgevrIl2CppDepthGlobalSnapshotC* outSnapshot) noexcept {
    return abi.Read(outSnapshot, [&](AbiDepthState* state) {
        if (state->shuttingDown) return UgevrIl2CppDepth_ShuttingDown;

        Il2CppGlobalDepthMotionSnapshot snap;
        const Il2CppDepthStatus st = state->depth.QueryGlobalTextures(&snap);
        if (st != Il2CppDepthStatus::Ok) {
            return MapDepthStatus(st);
        }

        outSnapshot->depthPropertyId = snap.depthPropertyId;
        outSnapshot->motionVectorsPropertyId = snap.motionVectorsPropertyId;
        CopyGlobalTexInfo(snap.depthTexture, outSnapshot->depthTexture);
        CopyGlobalTexInfo(snap.motionVectorsTexture, outSnapshot->motionVectorsTexture);
        return UgevrIl2CppDepth_Ok;
    });
}
