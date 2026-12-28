#ifndef UGEVR_IL2CPP_CANVAS_INPUT_ABI_EXPORTS
#define UGEVR_IL2CPP_CANVAS_INPUT_ABI_EXPORTS
#endif
#include "Il2CppCanvasInputAbi.h"

#include "Il2CppCanvasDiscovery.h"
#include "Il2CppInputBridge.h"
#include "Il2CppAbiSupport.h"

namespace {

using namespace ugevr::il2cpp;

struct AbiCanvasInputState {
    // Declared in dependency order so destruction tears down inputBridge -> canvasDiscovery -> runtimeApi.
    Il2CppRuntimeApi runtimeApi{};
    Il2CppCanvasDiscovery canvasDiscovery{};
    Il2CppInputBridge inputBridge{};
    UgevrIl2CppCIMarshalObjectFn userMarshalFn = nullptr;
    void* userMarshalCtx = nullptr;
    uint32_t ownerThreadId = 0u;
    bool hasCanvasDiscovery = false;
    bool hasInputBridge = false;
    bool shuttingDown = false;

    UgevrIl2CppCIStatus DuplicateInitStatus() const noexcept {
        return shuttingDown ? UgevrIl2CppCI_ShuttingDown : UgevrIl2CppCI_AlreadyInitialized;
    }
};

AbiModule<AbiCanvasInputState, UgevrIl2CppCIStatus> abi{
    UGEVR_IL2CPP_CANVAS_INPUT_ABI_VERSION, UgevrIl2CppCI_Ok,
    UgevrIl2CppCI_InvalidArgument, UgevrIl2CppCI_AbiVersionMismatch, UgevrIl2CppCI_StructSizeMismatch,
    UgevrIl2CppCI_Busy, UgevrIl2CppCI_NotInitialized, UgevrIl2CppCI_WrongThread,
    UgevrIl2CppCI_OutOfMemory, UgevrIl2CppCI_MissingCapabilities, UgevrIl2CppCI_InternalError
};

Il2CppObject* TrampolineMarshalCanvas(void* nativeObj, void* user) {
    auto* state = static_cast<AbiCanvasInputState*>(user);
    if (!state || !state->userMarshalFn || !nativeObj) return nullptr;
    return static_cast<Il2CppObject*>(state->userMarshalFn(nativeObj, state->userMarshalCtx));
}

UgevrIl2CppCIStatus MapCanvasStatus(Il2CppCanvasStatus st) noexcept {
    switch (st) {
    case Il2CppCanvasStatus::Ok: return UgevrIl2CppCI_Ok;
    case Il2CppCanvasStatus::NotInitialized: return UgevrIl2CppCI_NotInitialized;
    case Il2CppCanvasStatus::InvalidArgument: return UgevrIl2CppCI_InvalidArgument;
    case Il2CppCanvasStatus::MissingExport: return UgevrIl2CppCI_MissingCapabilities;
    case Il2CppCanvasStatus::InvalidObjectType: return UgevrIl2CppCI_InvalidObjectType;
    case Il2CppCanvasStatus::DestroyedObject: return UgevrIl2CppCI_DestroyedObject;
    case Il2CppCanvasStatus::ReadFault: return UgevrIl2CppCI_ReadFault;
    case Il2CppCanvasStatus::NotOverlayCanvas: return UgevrIl2CppCI_NotOverlayCanvas;
    case Il2CppCanvasStatus::NotRootCanvas: return UgevrIl2CppCI_NotRootCanvas;
    case Il2CppCanvasStatus::UnmarshalledCamera: return UgevrIl2CppCI_UnmarshalledCamera;
    case Il2CppCanvasStatus::CapacityReached: return UgevrIl2CppCI_CapacityReached;
    case Il2CppCanvasStatus::MutationVerificationFailed: return UgevrIl2CppCI_MutationVerificationFailed;
    case Il2CppCanvasStatus::NotAdapted: return UgevrIl2CppCI_NotAdapted;
    default: return UgevrIl2CppCI_InternalError;
    }
}

UgevrIl2CppCIStatus MapInputStatus(Il2CppInputStatus st) noexcept {
    switch (st) {
    case Il2CppInputStatus::Ok: return UgevrIl2CppCI_Ok;
    case Il2CppInputStatus::NotInitialized: return UgevrIl2CppCI_NotInitialized;
    case Il2CppInputStatus::InvalidArgument: return UgevrIl2CppCI_InvalidArgument;
    case Il2CppInputStatus::InvalidValue: return UgevrIl2CppCI_InvalidValue;
    case Il2CppInputStatus::MissingExport: return UgevrIl2CppCI_MissingCapabilities;
    case Il2CppInputStatus::CacheFull: return UgevrIl2CppCI_CapacityReached;
    case Il2CppInputStatus::AllocationFailed: return UgevrIl2CppCI_AllocationFailed;
    case Il2CppInputStatus::Fault: return UgevrIl2CppCI_ReadFault;
    case Il2CppInputStatus::WrongThread: return UgevrIl2CppCI_WrongThread;
    default: return UgevrIl2CppCI_InternalError;
    }
}

} // namespace

UGEVR_IL2CPP_CI_API uint32_t __cdecl UgevrIl2CppCI_GetAbiVersion() noexcept {
    return UGEVR_IL2CPP_CANVAS_INPUT_ABI_VERSION;
}

UGEVR_IL2CPP_CI_API int32_t __cdecl UgevrIl2CppCI_Initialize(
    const UgevrIl2CppCIInitParams* params) noexcept {
    if (const auto status = abi.ValidateInit(params); status != UgevrIl2CppCI_Ok) return status;
    return abi.Initialize(params->gameAssemblyModule, [&](AbiCanvasInputState* state) {
        state->userMarshalFn = params->marshalObject;
        state->userMarshalCtx = params->marshalUser;

        const Il2CppCanvasStatus canvasSt = state->canvasDiscovery.Initialize(
            state->runtimeApi,
            params->marshalObject ? &TrampolineMarshalCanvas : nullptr,
            state);
        state->hasCanvasDiscovery = (canvasSt == Il2CppCanvasStatus::Ok);

        const Il2CppInputStatus inputSt = state->inputBridge.Initialize(state->runtimeApi);
        state->hasInputBridge = (inputSt == Il2CppInputStatus::Ok);

        if (!state->hasCanvasDiscovery && !state->hasInputBridge) {
            return UgevrIl2CppCI_MissingCapabilities;
        }
        return UgevrIl2CppCI_Ok;
    });
}

UGEVR_IL2CPP_CI_API int32_t __cdecl UgevrIl2CppCI_Shutdown() noexcept {
    return abi.Shutdown([](AbiCanvasInputState* state) {
        state->shuttingDown = true;
        if (state->hasCanvasDiscovery) {
            const Il2CppCanvasStatus canvasResetSt = state->canvasDiscovery.Reset();
            if (canvasResetSt != Il2CppCanvasStatus::Ok) {
                // Fail closed: keep state, icalls, and adapted GC handles intact so caller can retry.
                return MapCanvasStatus(canvasResetSt);
            }
            state->hasCanvasDiscovery = false;
        }

        if (state->hasInputBridge) {
            const Il2CppInputStatus inputResetSt = state->inputBridge.Reset();
            if (inputResetSt != Il2CppInputStatus::Ok) {
                return MapInputStatus(inputResetSt);
            }
            state->hasInputBridge = false;
        }
        return UgevrIl2CppCI_Ok;
    });
}

UGEVR_IL2CPP_CI_API int32_t __cdecl UgevrIl2CppCI_ReadDiagnostics(
    UgevrIl2CppCIDiagnosticsC* outDiagnostics) noexcept {
    return abi.ReadDiagnostics(outDiagnostics, [&](AbiCanvasInputState* state) {
        outDiagnostics->initialized = 1u;
        outDiagnostics->shuttingDown = state->shuttingDown ? 1u : 0u;
        outDiagnostics->hasCanvasDiscovery = state->hasCanvasDiscovery ? 1u : 0u;
        outDiagnostics->hasInputBridge = state->hasInputBridge ? 1u : 0u;

        if (state->hasCanvasDiscovery) {
            const auto& cd = state->canvasDiscovery.Diagnostics();
            outDiagnostics->canvasAbiMode = static_cast<uint32_t>(cd.abiMode);
            outDiagnostics->adaptedCanvasCount = cd.adaptedCanvasCount;
            outDiagnostics->canvasResolvedIcallCount = cd.resolvedIcallCount;
            outDiagnostics->supportsOverlayAdaptation = cd.supportsOverlayAdaptation ? 1u : 0u;
            outDiagnostics->canvasTotalInspections = cd.totalInspections;
            outDiagnostics->canvasTotalAdaptations = cd.totalAdaptations;
            outDiagnostics->canvasTotalRestorations = cd.totalRestorations;
            outDiagnostics->canvasRollbackFailures = cd.totalRollbackFailures;
            outDiagnostics->canvasDestroyedSkips = cd.destroyedCanvasSkips;
            outDiagnostics->canvasReadFaults = cd.readFaults;
        }

        if (state->hasInputBridge) {
            const auto& id = state->inputBridge.Diagnostics();
            outDiagnostics->inputAbiMode = static_cast<uint32_t>(id.abiMode);
            outDiagnostics->inputResolvedIcallCount = id.resolvedIcallCount;
            outDiagnostics->cachedAxisCount = id.cachedAxisCount;
            outDiagnostics->hasGetAxisRaw = id.hasGetAxisRaw ? 1u : 0u;
            outDiagnostics->hasGetKeyInt = id.hasGetKeyInt ? 1u : 0u;
            outDiagnostics->hasGetMouseButton = id.hasGetMouseButton ? 1u : 0u;
            outDiagnostics->hasGetMousePosition = id.hasGetMousePosition ? 1u : 0u;
            outDiagnostics->hasResetInputAxes = id.hasResetInputAxes ? 1u : 0u;
            outDiagnostics->hasGetJoystickNames = id.hasGetJoystickNames ? 1u : 0u;
            outDiagnostics->inputAxisCacheHits = id.axisCacheHits;
            outDiagnostics->inputAxisCacheMisses = id.axisCacheMisses;
            outDiagnostics->inputSehFaults = id.sehFaults;
        }
    });
}

UGEVR_IL2CPP_CI_API int32_t __cdecl UgevrIl2CppCI_InspectCanvas(
    void* canvasObject,
    UgevrIl2CppCICanvasInfoC* outInfo) noexcept {
    const UgevrIl2CppCIStatus hdrSt = abi.ValidateHeader(outInfo);
    if (hdrSt != UgevrIl2CppCI_Ok) return hdrSt;
    ClearOutputKeepingHeader(outInfo);
    outInfo->renderMode = static_cast<int32_t>(Il2CppCanvasRenderMode::Unknown);
    if (!canvasObject) return UgevrIl2CppCI_InvalidArgument;
    return abi.Invoke([&](AbiCanvasInputState* state) {
        if (!state->hasCanvasDiscovery) return UgevrIl2CppCI_MissingCapabilities;

        Il2CppCanvasInfo info;
        const Il2CppCanvasStatus st = state->canvasDiscovery.Inspect(
            static_cast<Il2CppObject*>(canvasObject),
            &info);
        if (st != Il2CppCanvasStatus::Ok) {
            return MapCanvasStatus(st);
        }

        outInfo->renderMode = static_cast<int32_t>(info.renderMode);
        outInfo->planeDistance = info.planeDistance;
        outInfo->managedObject = info.managedObject;
        outInfo->nativePtr = info.nativePtr;
        outInfo->worldCameraManaged = info.worldCameraManaged;
        outInfo->worldCameraNativePtr = info.worldCameraNativePtr;
        outInfo->isRootCanvas = info.isRootCanvas ? 1u : 0u;
        outInfo->isActiveAndEnabled = info.isActiveAndEnabled ? 1u : 0u;
        outInfo->hasRenderMode = info.hasRenderMode ? 1u : 0u;
        outInfo->hasWorldCamera = info.hasWorldCamera ? 1u : 0u;
        outInfo->hasPlaneDistance = info.hasPlaneDistance ? 1u : 0u;
        outInfo->hasIsRootCanvas = info.hasIsRootCanvas ? 1u : 0u;
        outInfo->hasIsActiveAndEnabled = info.hasIsActiveAndEnabled ? 1u : 0u;
        outInfo->isCurrentlyAdapted = info.isCurrentlyAdapted ? 1u : 0u;
        if (info.name[0] != '\0') CopyFixed(outInfo->name, info.name);
        return UgevrIl2CppCI_Ok;
    });
}

UGEVR_IL2CPP_CI_API int32_t __cdecl UgevrIl2CppCI_ConvertOverlayToCamera(
    void* canvasObject,
    void* uiCameraObject,
    float optionalPlaneDistance) noexcept {
    if (!canvasObject || !uiCameraObject) return UgevrIl2CppCI_InvalidArgument;
    return abi.Invoke([&](AbiCanvasInputState* state) {
        if (state->shuttingDown) return UgevrIl2CppCI_ShuttingDown;
        if (!state->hasCanvasDiscovery) return UgevrIl2CppCI_MissingCapabilities;

        return MapCanvasStatus(state->canvasDiscovery.ConvertOverlayToCamera(
            static_cast<Il2CppObject*>(canvasObject),
            static_cast<Il2CppObject*>(uiCameraObject),
            optionalPlaneDistance));
    });
}

UGEVR_IL2CPP_CI_API int32_t __cdecl UgevrIl2CppCI_RestoreCanvas(
    void* canvasObject,
    uint8_t* outSkippedDestroyedCamera) noexcept {
    if (outSkippedDestroyedCamera) *outSkippedDestroyedCamera = 0u;
    if (!canvasObject) return UgevrIl2CppCI_InvalidArgument;
    return abi.Invoke([&](AbiCanvasInputState* state) {
        if (!state->hasCanvasDiscovery) return UgevrIl2CppCI_MissingCapabilities;

        bool skippedCam = false;
        const Il2CppCanvasStatus st = state->canvasDiscovery.RestoreCanvas(
            static_cast<Il2CppObject*>(canvasObject),
            &skippedCam);
        if (outSkippedDestroyedCamera) *outSkippedDestroyedCamera = skippedCam ? 1u : 0u;
        return MapCanvasStatus(st);
    });
}

UGEVR_IL2CPP_CI_API int32_t __cdecl UgevrIl2CppCI_RestoreAllCanvases(
    UgevrIl2CppCIRestoreSummaryC* outSummary) noexcept {
    if (outSummary) {
        const UgevrIl2CppCIStatus hdrSt = abi.ValidateHeader(outSummary);
        if (hdrSt != UgevrIl2CppCI_Ok) return hdrSt;
        ClearOutputKeepingHeader(outSummary);
    }
    return abi.Invoke([&](AbiCanvasInputState* state) {
        if (!state->hasCanvasDiscovery) return UgevrIl2CppCI_MissingCapabilities;

        Il2CppCanvasRestoreSummary summary{};
        const Il2CppCanvasStatus st = state->canvasDiscovery.RestoreAll(&summary);
        if (outSummary) {
            outSummary->attemptedCount = summary.attemptedCount;
            outSummary->restoredCount = summary.restoredCount;
            outSummary->skippedDestroyedCanvases = summary.skippedDestroyedCanvases;
            outSummary->skippedDestroyedCameras = summary.skippedDestroyedCameras;
            outSummary->faultCount = summary.faultCount;
        }
        return MapCanvasStatus(st);
    });
}

UGEVR_IL2CPP_CI_API int32_t __cdecl UgevrIl2CppCI_GetAxisRaw(
    const char* axisName,
    float* outValue) noexcept {
    if (!outValue) return UgevrIl2CppCI_InvalidArgument;
    *outValue = 0.0f;
    if (!axisName) return UgevrIl2CppCI_InvalidArgument;
    return abi.Invoke([&](AbiCanvasInputState* state) {
        if (state->shuttingDown) return UgevrIl2CppCI_ShuttingDown;
        if (!state->hasInputBridge) return UgevrIl2CppCI_MissingCapabilities;

        return MapInputStatus(state->inputBridge.GetAxisRaw(axisName, outValue));
    });
}

UGEVR_IL2CPP_CI_API int32_t __cdecl UgevrIl2CppCI_GetKeyInt(
    int32_t keyCode,
    uint8_t* outPressed) noexcept {
    if (!outPressed) return UgevrIl2CppCI_InvalidArgument;
    *outPressed = 0u;
    return abi.Invoke([&](AbiCanvasInputState* state) {
        if (state->shuttingDown) return UgevrIl2CppCI_ShuttingDown;
        if (!state->hasInputBridge) return UgevrIl2CppCI_MissingCapabilities;

        bool pressed = false;
        const Il2CppInputStatus st = state->inputBridge.GetKeyInt(keyCode, &pressed);
        if (st == Il2CppInputStatus::Ok) *outPressed = pressed ? 1u : 0u;
        return MapInputStatus(st);
    });
}

UGEVR_IL2CPP_CI_API int32_t __cdecl UgevrIl2CppCI_GetMouseButton(
    int32_t button,
    uint8_t* outPressed) noexcept {
    if (!outPressed) return UgevrIl2CppCI_InvalidArgument;
    *outPressed = 0u;
    return abi.Invoke([&](AbiCanvasInputState* state) {
        if (state->shuttingDown) return UgevrIl2CppCI_ShuttingDown;
        if (!state->hasInputBridge) return UgevrIl2CppCI_MissingCapabilities;

        bool pressed = false;
        const Il2CppInputStatus st = state->inputBridge.GetMouseButton(button, &pressed);
        if (st == Il2CppInputStatus::Ok) *outPressed = pressed ? 1u : 0u;
        return MapInputStatus(st);
    });
}

UGEVR_IL2CPP_CI_API int32_t __cdecl UgevrIl2CppCI_GetMousePosition(
    UgevrIl2CppCIVec3C* outPosition) noexcept {
    if (!outPosition) return UgevrIl2CppCI_InvalidArgument;
    *outPosition = {};
    return abi.Invoke([&](AbiCanvasInputState* state) {
        if (state->shuttingDown) return UgevrIl2CppCI_ShuttingDown;
        if (!state->hasInputBridge) return UgevrIl2CppCI_MissingCapabilities;

        Il2CppInputVec3 pos{};
        const Il2CppInputStatus st = state->inputBridge.GetMousePosition(&pos);
        if (st == Il2CppInputStatus::Ok) {
            outPosition->x = pos.x;
            outPosition->y = pos.y;
            outPosition->z = pos.z;
        }
        return MapInputStatus(st);
    });
}

UGEVR_IL2CPP_CI_API int32_t __cdecl UgevrIl2CppCI_ResetInputAxes() noexcept {
    return abi.Invoke([&](AbiCanvasInputState* state) {
        if (state->shuttingDown) return UgevrIl2CppCI_ShuttingDown;
        if (!state->hasInputBridge) return UgevrIl2CppCI_MissingCapabilities;

        return MapInputStatus(state->inputBridge.ResetInputAxes());
    });
}

UGEVR_IL2CPP_CI_API int32_t __cdecl UgevrIl2CppCI_ProbeJoystickCount(
    uint32_t* outCount) noexcept {
    if (!outCount) return UgevrIl2CppCI_InvalidArgument;
    *outCount = 0u;
    return abi.Invoke([&](AbiCanvasInputState* state) {
        if (state->shuttingDown) return UgevrIl2CppCI_ShuttingDown;
        if (!state->hasInputBridge) return UgevrIl2CppCI_MissingCapabilities;

        return MapInputStatus(state->inputBridge.ProbeJoystickCount(outCount));
    });
}
