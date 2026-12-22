#pragma once

#include <cstdint>

#ifndef _M_X64
#error Il2CppCanvasInputAbi requires Windows x64
#endif

#ifdef UGEVR_IL2CPP_CANVAS_INPUT_ABI_EXPORTS
#define UGEVR_IL2CPP_CI_API extern "C" __declspec(dllexport)
#else
#define UGEVR_IL2CPP_CI_API extern "C"
#endif

constexpr uint32_t UGEVR_IL2CPP_CANVAS_INPUT_ABI_VERSION = 1u;

enum UgevrIl2CppCIStatus : int32_t {
    UgevrIl2CppCI_Ok = 0,
    UgevrIl2CppCI_NotInitialized = 1,
    UgevrIl2CppCI_AlreadyInitialized = 2,
    UgevrIl2CppCI_ShuttingDown = 3,
    UgevrIl2CppCI_WrongThread = 4,
    UgevrIl2CppCI_InvalidArgument = 5,
    UgevrIl2CppCI_InvalidValue = 6,
    UgevrIl2CppCI_AbiVersionMismatch = 7,
    UgevrIl2CppCI_StructSizeMismatch = 8,
    UgevrIl2CppCI_MissingCapabilities = 9,
    UgevrIl2CppCI_InvalidObjectType = 10,
    UgevrIl2CppCI_DestroyedObject = 11,
    UgevrIl2CppCI_ReadFault = 12,
    UgevrIl2CppCI_NotOverlayCanvas = 13,
    UgevrIl2CppCI_NotRootCanvas = 14,
    UgevrIl2CppCI_UnmarshalledCamera = 15,
    UgevrIl2CppCI_CapacityReached = 16,
    UgevrIl2CppCI_MutationVerificationFailed = 17,
    UgevrIl2CppCI_NotAdapted = 18,
    UgevrIl2CppCI_AllocationFailed = 19,
    UgevrIl2CppCI_OutOfMemory = 20,
    UgevrIl2CppCI_InternalError = 21,
    UgevrIl2CppCI_Busy = 22,
};

using UgevrIl2CppCIMarshalObjectFn = void* (__cdecl*)(void* nativeObject, void* user);

struct UgevrIl2CppCIInitParams {
    uint32_t structSize;
    uint32_t abiVersion;
    void* gameAssemblyModule;
    // Optional on Unity 6000 _Injected when canvases may hold a pre-existing worldCamera.
    UgevrIl2CppCIMarshalObjectFn marshalObject;
    void* marshalUser;
};
static_assert(sizeof(UgevrIl2CppCIInitParams) == 32u, "UgevrIl2CppCIInitParams layout mismatch");

struct UgevrIl2CppCIVec3C {
    float x;
    float y;
    float z;
};
static_assert(sizeof(UgevrIl2CppCIVec3C) == 12u, "UgevrIl2CppCIVec3C layout mismatch");

struct UgevrIl2CppCICanvasInfoC {
    uint32_t structSize;
    uint32_t abiVersion;
    int32_t renderMode;
    float planeDistance;
    void* managedObject;
    void* nativePtr;
    void* worldCameraManaged;
    void* worldCameraNativePtr;
    uint8_t isRootCanvas;
    uint8_t isActiveAndEnabled;
    uint8_t hasRenderMode;
    uint8_t hasWorldCamera;
    uint8_t hasPlaneDistance;
    uint8_t hasIsRootCanvas;
    uint8_t hasIsActiveAndEnabled;
    uint8_t isCurrentlyAdapted;
    char name[64];
};
static_assert(sizeof(UgevrIl2CppCICanvasInfoC) == 120u, "UgevrIl2CppCICanvasInfoC layout mismatch");

struct UgevrIl2CppCIRestoreSummaryC {
    uint32_t structSize;
    uint32_t abiVersion;
    uint32_t attemptedCount;
    uint32_t restoredCount;
    uint32_t skippedDestroyedCanvases;
    uint32_t skippedDestroyedCameras;
    uint32_t faultCount;
    uint32_t reserved;
};
static_assert(sizeof(UgevrIl2CppCIRestoreSummaryC) == 32u, "UgevrIl2CppCIRestoreSummaryC layout mismatch");

struct UgevrIl2CppCIDiagnosticsC {
    uint32_t structSize;
    uint32_t abiVersion;
    uint32_t ownerThreadId;
    uint32_t canvasAbiMode;
    uint32_t inputAbiMode;
    uint32_t adaptedCanvasCount;
    uint32_t canvasResolvedIcallCount;
    uint32_t inputResolvedIcallCount;
    uint32_t cachedAxisCount;
    uint8_t initialized;
    uint8_t shuttingDown;
    uint8_t hasCanvasDiscovery;
    uint8_t hasInputBridge;
    uint8_t supportsOverlayAdaptation;
    uint8_t hasGetAxisRaw;
    uint8_t hasGetKeyInt;
    uint8_t hasGetMouseButton;
    uint8_t hasGetMousePosition;
    uint8_t hasResetInputAxes;
    uint8_t hasGetJoystickNames;
    uint8_t reserved;
    uint64_t canvasTotalInspections;
    uint64_t canvasTotalAdaptations;
    uint64_t canvasTotalRestorations;
    uint64_t canvasRollbackFailures;
    uint64_t canvasDestroyedSkips;
    uint64_t canvasReadFaults;
    uint64_t inputAxisCacheHits;
    uint64_t inputAxisCacheMisses;
    uint64_t inputSehFaults;
};
static_assert(sizeof(UgevrIl2CppCIDiagnosticsC) == 120u, "UgevrIl2CppCIDiagnosticsC layout mismatch");

// Version-gated, noexcept C-ABI surface for stripped-IL2CPP UnityEngine.Canvas discovery/adaptation
// and UnityEngine.Input legacy icall reading.
// Zero DllMain, zero static constructors/destructors, zero global hooks.
UGEVR_IL2CPP_CI_API uint32_t __cdecl UgevrIl2CppCI_GetAbiVersion() noexcept;

UGEVR_IL2CPP_CI_API int32_t __cdecl UgevrIl2CppCI_Initialize(
    const UgevrIl2CppCIInitParams* params) noexcept;

UGEVR_IL2CPP_CI_API int32_t __cdecl UgevrIl2CppCI_Shutdown() noexcept;

UGEVR_IL2CPP_CI_API int32_t __cdecl UgevrIl2CppCI_ReadDiagnostics(
    UgevrIl2CppCIDiagnosticsC* outDiagnostics) noexcept;

UGEVR_IL2CPP_CI_API int32_t __cdecl UgevrIl2CppCI_InspectCanvas(
    void* canvasObject,
    UgevrIl2CppCICanvasInfoC* outInfo) noexcept;

UGEVR_IL2CPP_CI_API int32_t __cdecl UgevrIl2CppCI_ConvertOverlayToCamera(
    void* canvasObject,
    void* uiCameraObject,
    float optionalPlaneDistance) noexcept;

UGEVR_IL2CPP_CI_API int32_t __cdecl UgevrIl2CppCI_RestoreCanvas(
    void* canvasObject,
    uint8_t* outSkippedDestroyedCamera) noexcept;

UGEVR_IL2CPP_CI_API int32_t __cdecl UgevrIl2CppCI_RestoreAllCanvases(
    UgevrIl2CppCIRestoreSummaryC* outSummary) noexcept;

UGEVR_IL2CPP_CI_API int32_t __cdecl UgevrIl2CppCI_GetAxisRaw(
    const char* axisName,
    float* outValue) noexcept;

UGEVR_IL2CPP_CI_API int32_t __cdecl UgevrIl2CppCI_GetKeyInt(
    int32_t keyCode,
    uint8_t* outPressed) noexcept;

UGEVR_IL2CPP_CI_API int32_t __cdecl UgevrIl2CppCI_GetMouseButton(
    int32_t button,
    uint8_t* outPressed) noexcept;

UGEVR_IL2CPP_CI_API int32_t __cdecl UgevrIl2CppCI_GetMousePosition(
    UgevrIl2CppCIVec3C* outPosition) noexcept;

UGEVR_IL2CPP_CI_API int32_t __cdecl UgevrIl2CppCI_ResetInputAxes() noexcept;

UGEVR_IL2CPP_CI_API int32_t __cdecl UgevrIl2CppCI_ProbeJoystickCount(
    uint32_t* outCount) noexcept;
