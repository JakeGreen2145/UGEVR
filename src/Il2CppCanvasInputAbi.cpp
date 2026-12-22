#ifndef UGEVR_IL2CPP_CANVAS_INPUT_ABI_EXPORTS
#define UGEVR_IL2CPP_CANVAS_INPUT_ABI_EXPORTS
#endif
#include "Il2CppCanvasInputAbi.h"

#include "Il2CppCanvasDiscovery.h"
#include "Il2CppInputBridge.h"

#include <atomic>
#include <cstring>
#include <new>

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
};

// Pure aggregate zero-static-constructor synchronization and raw state pointer.
// No DllMain, no global C++ constructors/destructors, no global hooks.
// If the DLL is unloaded off-thread without Shutdown(), g_state is intentionally not
// deleted so il2cpp_gchandle_free is never called on a non-owner thread.
SRWLOCK g_stateLock = SRWLOCK_INIT;
std::atomic<uint32_t> g_lockHolderTid{0u};
static_assert(std::atomic<uint32_t>::is_always_lock_free, "g_lockHolderTid must be lock-free");
AbiCanvasInputState* g_state = nullptr;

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

Il2CppObject* TrampolineMarshalCanvas(void* nativeObj, void* user) {
    auto* state = static_cast<AbiCanvasInputState*>(user);
    if (!state || !state->userMarshalFn || !nativeObj) return nullptr;
    return static_cast<Il2CppObject*>(state->userMarshalFn(nativeObj, state->userMarshalCtx));
}

template <typename T>
UgevrIl2CppCIStatus ValidateHeader(const T* ptr) noexcept {
    if (!ptr) return UgevrIl2CppCI_InvalidArgument;
    if (ptr->abiVersion != UGEVR_IL2CPP_CANVAS_INPUT_ABI_VERSION) return UgevrIl2CppCI_AbiVersionMismatch;
    if (ptr->structSize != sizeof(T)) return UgevrIl2CppCI_StructSizeMismatch;
    return UgevrIl2CppCI_Ok;
}

template <typename T>
void ClearOutputKeepingHeader(T* ptr) noexcept {
    const uint32_t sz = ptr->structSize;
    const uint32_t ver = ptr->abiVersion;
    std::memset(ptr, 0, sizeof(T));
    ptr->structSize = sz;
    ptr->abiVersion = ver;
}

void CopyFixed64(char (&dst)[64], const char* src) noexcept {
    dst[0] = '\0';
    if (!src) return;
    size_t i = 0u;
    while (i < 63u && src[i] != '\0') {
        dst[i] = src[i];
        ++i;
    }
    dst[i] = '\0';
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
    try {
        const UgevrIl2CppCIStatus hdrSt = ValidateHeader(params);
        if (hdrSt != UgevrIl2CppCI_Ok) return hdrSt;
        if (!params->gameAssemblyModule) return UgevrIl2CppCI_InvalidArgument;

        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppCI_Busy;
        if (g_state != nullptr) {
            return g_state->shuttingDown ? UgevrIl2CppCI_ShuttingDown : UgevrIl2CppCI_AlreadyInitialized;
        }

        auto* state = new (std::nothrow) AbiCanvasInputState();
        if (!state) return UgevrIl2CppCI_OutOfMemory;

        state->ownerThreadId = guard.CallerThreadId();
        state->userMarshalFn = params->marshalObject;
        state->userMarshalCtx = params->marshalUser;

        const Il2CppRuntimeStatus rtSt =
            state->runtimeApi.Initialize(static_cast<HMODULE>(params->gameAssemblyModule));
        if (rtSt != Il2CppRuntimeStatus::Ok) {
            delete state;
            return (rtSt == Il2CppRuntimeStatus::MissingExport)
                ? UgevrIl2CppCI_MissingCapabilities
                : UgevrIl2CppCI_InvalidArgument;
        }

        const Il2CppCanvasStatus canvasSt = state->canvasDiscovery.Initialize(
            state->runtimeApi,
            params->marshalObject ? &TrampolineMarshalCanvas : nullptr,
            state);
        state->hasCanvasDiscovery = (canvasSt == Il2CppCanvasStatus::Ok);

        const Il2CppInputStatus inputSt = state->inputBridge.Initialize(state->runtimeApi);
        state->hasInputBridge = (inputSt == Il2CppInputStatus::Ok);

        if (!state->hasCanvasDiscovery && !state->hasInputBridge) {
            state->runtimeApi.Reset();
            delete state;
            return UgevrIl2CppCI_MissingCapabilities;
        }

        g_state = state;
        return UgevrIl2CppCI_Ok;
    } catch (...) {
        return UgevrIl2CppCI_InternalError;
    }
}

UGEVR_IL2CPP_CI_API int32_t __cdecl UgevrIl2CppCI_Shutdown() noexcept {
    try {
        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppCI_Busy;
        if (!g_state) return UgevrIl2CppCI_Ok;
        if (guard.CallerThreadId() != g_state->ownerThreadId) return UgevrIl2CppCI_WrongThread;

        g_state->shuttingDown = true;

        if (g_state->hasCanvasDiscovery) {
            const Il2CppCanvasStatus canvasResetSt = g_state->canvasDiscovery.Reset();
            if (canvasResetSt != Il2CppCanvasStatus::Ok) {
                // Fail closed: keep state, icalls, and adapted GC handles intact so caller can retry.
                return MapCanvasStatus(canvasResetSt);
            }
            g_state->hasCanvasDiscovery = false;
        }

        if (g_state->hasInputBridge) {
            const Il2CppInputStatus inputResetSt = g_state->inputBridge.Reset();
            if (inputResetSt != Il2CppInputStatus::Ok) {
                return MapInputStatus(inputResetSt);
            }
            g_state->hasInputBridge = false;
        }

        g_state->runtimeApi.Reset();
        delete g_state;
        g_state = nullptr;
        return UgevrIl2CppCI_Ok;
    } catch (...) {
        return UgevrIl2CppCI_InternalError;
    }
}

UGEVR_IL2CPP_CI_API int32_t __cdecl UgevrIl2CppCI_ReadDiagnostics(
    UgevrIl2CppCIDiagnosticsC* outDiagnostics) noexcept {
    try {
        const UgevrIl2CppCIStatus hdrSt = ValidateHeader(outDiagnostics);
        if (hdrSt != UgevrIl2CppCI_Ok) return hdrSt;
        ClearOutputKeepingHeader(outDiagnostics);

        SrwSharedGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppCI_Busy;
        if (!g_state) {
            return UgevrIl2CppCI_Ok;
        }

        outDiagnostics->ownerThreadId = g_state->ownerThreadId;
        outDiagnostics->initialized = 1u;
        outDiagnostics->shuttingDown = g_state->shuttingDown ? 1u : 0u;
        outDiagnostics->hasCanvasDiscovery = g_state->hasCanvasDiscovery ? 1u : 0u;
        outDiagnostics->hasInputBridge = g_state->hasInputBridge ? 1u : 0u;

        if (g_state->hasCanvasDiscovery) {
            const auto& cd = g_state->canvasDiscovery.Diagnostics();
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

        if (g_state->hasInputBridge) {
            const auto& id = g_state->inputBridge.Diagnostics();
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

        return UgevrIl2CppCI_Ok;
    } catch (...) {
        return UgevrIl2CppCI_InternalError;
    }
}

UGEVR_IL2CPP_CI_API int32_t __cdecl UgevrIl2CppCI_InspectCanvas(
    void* canvasObject,
    UgevrIl2CppCICanvasInfoC* outInfo) noexcept {
    try {
        const UgevrIl2CppCIStatus hdrSt = ValidateHeader(outInfo);
        if (hdrSt != UgevrIl2CppCI_Ok) return hdrSt;
        ClearOutputKeepingHeader(outInfo);
        outInfo->renderMode = static_cast<int32_t>(Il2CppCanvasRenderMode::Unknown);
        if (!canvasObject) return UgevrIl2CppCI_InvalidArgument;

        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppCI_Busy;
        if (!g_state) return UgevrIl2CppCI_NotInitialized;
        if (guard.CallerThreadId() != g_state->ownerThreadId) return UgevrIl2CppCI_WrongThread;
        if (!g_state->hasCanvasDiscovery) return UgevrIl2CppCI_MissingCapabilities;

        Il2CppCanvasInfo info;
        const Il2CppCanvasStatus st = g_state->canvasDiscovery.Inspect(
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
        if (info.name[0] != '\0') CopyFixed64(outInfo->name, info.name);
        return UgevrIl2CppCI_Ok;
    } catch (...) {
        return UgevrIl2CppCI_InternalError;
    }
}

UGEVR_IL2CPP_CI_API int32_t __cdecl UgevrIl2CppCI_ConvertOverlayToCamera(
    void* canvasObject,
    void* uiCameraObject,
    float optionalPlaneDistance) noexcept {
    try {
        if (!canvasObject || !uiCameraObject) return UgevrIl2CppCI_InvalidArgument;

        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppCI_Busy;
        if (!g_state) return UgevrIl2CppCI_NotInitialized;
        if (guard.CallerThreadId() != g_state->ownerThreadId) return UgevrIl2CppCI_WrongThread;
        if (g_state->shuttingDown) return UgevrIl2CppCI_ShuttingDown;
        if (!g_state->hasCanvasDiscovery) return UgevrIl2CppCI_MissingCapabilities;

        return MapCanvasStatus(g_state->canvasDiscovery.ConvertOverlayToCamera(
            static_cast<Il2CppObject*>(canvasObject),
            static_cast<Il2CppObject*>(uiCameraObject),
            optionalPlaneDistance));
    } catch (...) {
        return UgevrIl2CppCI_InternalError;
    }
}

UGEVR_IL2CPP_CI_API int32_t __cdecl UgevrIl2CppCI_RestoreCanvas(
    void* canvasObject,
    uint8_t* outSkippedDestroyedCamera) noexcept {
    try {
        if (outSkippedDestroyedCamera) *outSkippedDestroyedCamera = 0u;
        if (!canvasObject) return UgevrIl2CppCI_InvalidArgument;

        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppCI_Busy;
        if (!g_state) return UgevrIl2CppCI_NotInitialized;
        if (guard.CallerThreadId() != g_state->ownerThreadId) return UgevrIl2CppCI_WrongThread;
        if (!g_state->hasCanvasDiscovery) return UgevrIl2CppCI_MissingCapabilities;

        bool skippedCam = false;
        const Il2CppCanvasStatus st = g_state->canvasDiscovery.RestoreCanvas(
            static_cast<Il2CppObject*>(canvasObject),
            &skippedCam);
        if (outSkippedDestroyedCamera) *outSkippedDestroyedCamera = skippedCam ? 1u : 0u;
        return MapCanvasStatus(st);
    } catch (...) {
        return UgevrIl2CppCI_InternalError;
    }
}

UGEVR_IL2CPP_CI_API int32_t __cdecl UgevrIl2CppCI_RestoreAllCanvases(
    UgevrIl2CppCIRestoreSummaryC* outSummary) noexcept {
    try {
        if (outSummary) {
            const UgevrIl2CppCIStatus hdrSt = ValidateHeader(outSummary);
            if (hdrSt != UgevrIl2CppCI_Ok) return hdrSt;
            ClearOutputKeepingHeader(outSummary);
        }

        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppCI_Busy;
        if (!g_state) return UgevrIl2CppCI_NotInitialized;
        if (guard.CallerThreadId() != g_state->ownerThreadId) return UgevrIl2CppCI_WrongThread;
        if (!g_state->hasCanvasDiscovery) return UgevrIl2CppCI_MissingCapabilities;

        Il2CppCanvasRestoreSummary summary{};
        const Il2CppCanvasStatus st = g_state->canvasDiscovery.RestoreAll(&summary);
        if (outSummary) {
            outSummary->attemptedCount = summary.attemptedCount;
            outSummary->restoredCount = summary.restoredCount;
            outSummary->skippedDestroyedCanvases = summary.skippedDestroyedCanvases;
            outSummary->skippedDestroyedCameras = summary.skippedDestroyedCameras;
            outSummary->faultCount = summary.faultCount;
        }
        return MapCanvasStatus(st);
    } catch (...) {
        return UgevrIl2CppCI_InternalError;
    }
}

UGEVR_IL2CPP_CI_API int32_t __cdecl UgevrIl2CppCI_GetAxisRaw(
    const char* axisName,
    float* outValue) noexcept {
    try {
        if (!outValue) return UgevrIl2CppCI_InvalidArgument;
        *outValue = 0.0f;
        if (!axisName) return UgevrIl2CppCI_InvalidArgument;

        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppCI_Busy;
        if (!g_state) return UgevrIl2CppCI_NotInitialized;
        if (guard.CallerThreadId() != g_state->ownerThreadId) return UgevrIl2CppCI_WrongThread;
        if (g_state->shuttingDown) return UgevrIl2CppCI_ShuttingDown;
        if (!g_state->hasInputBridge) return UgevrIl2CppCI_MissingCapabilities;

        return MapInputStatus(g_state->inputBridge.GetAxisRaw(axisName, outValue));
    } catch (...) {
        return UgevrIl2CppCI_InternalError;
    }
}

UGEVR_IL2CPP_CI_API int32_t __cdecl UgevrIl2CppCI_GetKeyInt(
    int32_t keyCode,
    uint8_t* outPressed) noexcept {
    try {
        if (!outPressed) return UgevrIl2CppCI_InvalidArgument;
        *outPressed = 0u;

        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppCI_Busy;
        if (!g_state) return UgevrIl2CppCI_NotInitialized;
        if (guard.CallerThreadId() != g_state->ownerThreadId) return UgevrIl2CppCI_WrongThread;
        if (g_state->shuttingDown) return UgevrIl2CppCI_ShuttingDown;
        if (!g_state->hasInputBridge) return UgevrIl2CppCI_MissingCapabilities;

        bool pressed = false;
        const Il2CppInputStatus st = g_state->inputBridge.GetKeyInt(keyCode, &pressed);
        if (st == Il2CppInputStatus::Ok) *outPressed = pressed ? 1u : 0u;
        return MapInputStatus(st);
    } catch (...) {
        return UgevrIl2CppCI_InternalError;
    }
}

UGEVR_IL2CPP_CI_API int32_t __cdecl UgevrIl2CppCI_GetMouseButton(
    int32_t button,
    uint8_t* outPressed) noexcept {
    try {
        if (!outPressed) return UgevrIl2CppCI_InvalidArgument;
        *outPressed = 0u;

        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppCI_Busy;
        if (!g_state) return UgevrIl2CppCI_NotInitialized;
        if (guard.CallerThreadId() != g_state->ownerThreadId) return UgevrIl2CppCI_WrongThread;
        if (g_state->shuttingDown) return UgevrIl2CppCI_ShuttingDown;
        if (!g_state->hasInputBridge) return UgevrIl2CppCI_MissingCapabilities;

        bool pressed = false;
        const Il2CppInputStatus st = g_state->inputBridge.GetMouseButton(button, &pressed);
        if (st == Il2CppInputStatus::Ok) *outPressed = pressed ? 1u : 0u;
        return MapInputStatus(st);
    } catch (...) {
        return UgevrIl2CppCI_InternalError;
    }
}

UGEVR_IL2CPP_CI_API int32_t __cdecl UgevrIl2CppCI_GetMousePosition(
    UgevrIl2CppCIVec3C* outPosition) noexcept {
    try {
        if (!outPosition) return UgevrIl2CppCI_InvalidArgument;
        *outPosition = {};

        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppCI_Busy;
        if (!g_state) return UgevrIl2CppCI_NotInitialized;
        if (guard.CallerThreadId() != g_state->ownerThreadId) return UgevrIl2CppCI_WrongThread;
        if (g_state->shuttingDown) return UgevrIl2CppCI_ShuttingDown;
        if (!g_state->hasInputBridge) return UgevrIl2CppCI_MissingCapabilities;

        Il2CppInputVec3 pos{};
        const Il2CppInputStatus st = g_state->inputBridge.GetMousePosition(&pos);
        if (st == Il2CppInputStatus::Ok) {
            outPosition->x = pos.x;
            outPosition->y = pos.y;
            outPosition->z = pos.z;
        }
        return MapInputStatus(st);
    } catch (...) {
        return UgevrIl2CppCI_InternalError;
    }
}

UGEVR_IL2CPP_CI_API int32_t __cdecl UgevrIl2CppCI_ResetInputAxes() noexcept {
    try {
        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppCI_Busy;
        if (!g_state) return UgevrIl2CppCI_NotInitialized;
        if (guard.CallerThreadId() != g_state->ownerThreadId) return UgevrIl2CppCI_WrongThread;
        if (g_state->shuttingDown) return UgevrIl2CppCI_ShuttingDown;
        if (!g_state->hasInputBridge) return UgevrIl2CppCI_MissingCapabilities;

        return MapInputStatus(g_state->inputBridge.ResetInputAxes());
    } catch (...) {
        return UgevrIl2CppCI_InternalError;
    }
}

UGEVR_IL2CPP_CI_API int32_t __cdecl UgevrIl2CppCI_ProbeJoystickCount(
    uint32_t* outCount) noexcept {
    try {
        if (!outCount) return UgevrIl2CppCI_InvalidArgument;
        *outCount = 0u;

        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppCI_Busy;
        if (!g_state) return UgevrIl2CppCI_NotInitialized;
        if (guard.CallerThreadId() != g_state->ownerThreadId) return UgevrIl2CppCI_WrongThread;
        if (g_state->shuttingDown) return UgevrIl2CppCI_ShuttingDown;
        if (!g_state->hasInputBridge) return UgevrIl2CppCI_MissingCapabilities;

        return MapInputStatus(g_state->inputBridge.ProbeJoystickCount(outCount));
    } catch (...) {
        return UgevrIl2CppCI_InternalError;
    }
}
