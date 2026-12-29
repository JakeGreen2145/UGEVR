#pragma once

#include "Il2CppIcallBridge.h"

#include <cstdint>

#if !defined(_M_X64) && !defined(_M_IX86)
#error Il2CppStereoRuntimeAbi requires Windows x64 or x86
#endif

#ifdef UGEVR_IL2CPP_STEREO_ABI_EXPORTS
#define UGEVR_IL2CPP_STEREO_API extern "C" __declspec(dllexport)
#else
#define UGEVR_IL2CPP_STEREO_API extern "C"
#endif

constexpr uint32_t UGEVR_IL2CPP_STEREO_ABI_VERSION = 1u;

enum UgevrIl2CppAbiStatus : int32_t {
    UgevrIl2CppAbi_Ok = 0,
    UgevrIl2CppAbi_NotInitialized = 1,
    UgevrIl2CppAbi_AlreadyInitialized = 2,
    UgevrIl2CppAbi_ShuttingDown = 3,
    UgevrIl2CppAbi_WrongThread = 4,
    UgevrIl2CppAbi_InvalidArgument = 5,
    UgevrIl2CppAbi_InvalidValue = 6,
    UgevrIl2CppAbi_AbiVersionMismatch = 7,
    UgevrIl2CppAbi_StructSizeMismatch = 8,
    UgevrIl2CppAbi_MissingCapabilities = 9,
    UgevrIl2CppAbi_PoolError = 10,
    UgevrIl2CppAbi_QuarantineFull = 11,
    UgevrIl2CppAbi_LeaseCapacityReached = 12,
    UgevrIl2CppAbi_InFlightLeaseActive = 13,
    UgevrIl2CppAbi_NoPrimaryCamera = 14,
    UgevrIl2CppAbi_DestroyedObject = 15,
    UgevrIl2CppAbi_ReadFault = 16,
    UgevrIl2CppAbi_RenderFailed = 17,
    UgevrIl2CppAbi_RollbackFailed = 18,
    UgevrIl2CppAbi_OutOfMemory = 19,
    UgevrIl2CppAbi_InternalError = 20,
    UgevrIl2CppAbi_Busy = 21,
};

struct UgevrIl2CppInitParams {
    uint32_t structSize;
    uint32_t abiVersion;
    void* gameAssemblyModule;
    const char* unityVersionOverride;
    const Il2CppFallbackTable* fallbacks;
    // Optional on Unity 6000: if null, the ABI host supplies an SEH-guarded m_CachedPtr unmarshaller.
    Il2CppUnmarshallObjectFn unmarshallObject;
    // Required on Unity 6000 for icalls returning UnityEngine.Object* and SRP asset marshalling.
    Il2CppMarshalObjectFn marshalObject;
    void* marshalUser;
    // 0 selects Il2CppCameraDiscovery::kDefaultArrayDataOffset (four pointers).
    uint64_t cameraArrayDataOffset;
};
static_assert(sizeof(UgevrIl2CppInitParams) == (sizeof(void*) == 8 ? 64u : 40u), "UgevrIl2CppInitParams layout mismatch");

struct UgevrIl2CppSrpInfoC {
    uint32_t structSize;
    uint32_t abiVersion;
    int32_t discoveryStatus;
    uint32_t kind;
    uint32_t source;
    uint32_t pipelineGeneration;
    uint8_t changed;
    uint8_t isLightweightLegacyUrp;
    uint8_t isCustomSubclassOfStandardSrp;
    uint8_t reserved;
    uint32_t reserved2;
    void* pipelineAssetObject;
    void* pipelineAssetNativePtr;
    void* pipelineInstanceObject;
    char classNamespace[128];
    char className[128];
};
static_assert(sizeof(UgevrIl2CppSrpInfoC) == (sizeof(void*) == 8 ? 312u : 300u), "UgevrIl2CppSrpInfoC layout mismatch");

struct UgevrIl2CppFrameDescC {
    uint32_t structSize;
    uint32_t abiVersion;
    int32_t width;
    int32_t height;
    int32_t graphicsFormat;
    int32_t legacyFormat;
    int32_t depthStencilFormat;
    int32_t depthBits;
    int32_t antiAliasing;
    uint8_t configureSrgb;
    uint8_t srgb;
    uint8_t viewMatrixRestoreMode;
    uint8_t projectionMatrixRestoreMode;
    uint8_t lookupRigRoot;
    uint8_t rigRootCaseInsensitive;
    uint8_t forceRediscover;
    uint8_t reserved;
    uint32_t maxRigRootAscent;
    uint32_t reserved2;
    void* overrideCamera;
    const char* rigRootName;
    Il2CppMat4 leftWorldToCameraMatrix;
    Il2CppMat4 leftProjectionMatrix;
    Il2CppMat4 rightWorldToCameraMatrix;
    Il2CppMat4 rightProjectionMatrix;
};
static_assert(sizeof(UgevrIl2CppFrameDescC) == (sizeof(void*) == 8 ? 328u : 316u), "UgevrIl2CppFrameDescC layout mismatch");

struct UgevrIl2CppSubmissionC {
    uint32_t structSize;
    uint32_t abiVersion;
    int32_t hostStatus;
    int32_t poolStatus;
    int32_t coordinatorStatus;
    uint32_t textureGeneration;
    uint64_t leaseToken;
    uint8_t hasValidLease;
    uint8_t leaseRetained;
    uint8_t reallocatedTextures;
    uint8_t leftEyeRenderAttempted;
    uint8_t leftEyeRendered;
    uint8_t rightEyeRenderAttempted;
    uint8_t rightEyeRendered;
    uint8_t restoredCleanly;
    uint8_t cameraDestroyedMidFrame;
    uint8_t hasRigRoot;
    uint8_t hasRigRootPose;
    uint8_t srgb;
    int32_t width;
    int32_t height;
    int32_t graphicsFormat;
    int32_t antiAliasing;
    void* leftNativeTexturePtr;
    void* rightNativeTexturePtr;
    void* leftNativeDepthBufferPtr;
    void* rightNativeDepthBufferPtr;
    void* cameraObject;
    float nearClip;
    float farClip;
    Il2CppVec3 rigRootPosition;
    Il2CppQuat rigRootRotation;
    char cameraName[64];
    char rigRootName[64];
};
static_assert(sizeof(UgevrIl2CppSubmissionC) == (sizeof(void*) == 8 ? 272u : 248u), "UgevrIl2CppSubmissionC layout mismatch");

struct UgevrIl2CppDiagnosticsC {
    uint32_t structSize;
    uint32_t abiVersion;
    uint32_t ownerThreadId;
    uint32_t renderTextureAbi;
    uint32_t srpAbi;
    uint32_t activeLeaseCount;
    uint32_t quarantinedPairCount;
    uint32_t srpGeneration;
    uint8_t initialized;
    uint8_t shuttingDown;
    uint8_t hasSrpDiscovery;
    uint8_t hasOutstandingLeases;
    uint32_t reserved;
    uint64_t framesAttempted;
    uint64_t framesSucceeded;
    uint64_t framesFailed;
    uint64_t autoReleasedFailedLeases;
    uint64_t retainedPartialFailureLeases;
    uint64_t rejectedWhilePairLeased;
    uint64_t retiredLeases;
    uint64_t rejectedWhileShuttingDown;
    uint64_t srpTotalPolls;
    uint64_t srpSwapCount;
};
static_assert(sizeof(UgevrIl2CppDiagnosticsC) == 120u, "UgevrIl2CppDiagnosticsC layout mismatch");

// Version-gated, noexcept C-ABI surface for stripped-IL2CPP native stereo runtime.
// Zero DllMain, zero static constructors, zero global hooks.
struct UgevrIl2CppEyeEventsC {
    void* hiddenAreaCallback;
    void* vrsCallback;
    int32_t hiddenAreaEvent;
    int32_t vrsBeginEvent;
    int32_t vrsEndEvent;
    int32_t vrsRetireEvent;
    int32_t vrsCleanupEvent;
};

// Called on the owner thread. Install events for this eye's Camera.Render
// when afterRender is 0. Schedule hidden area after depth clear and before
// depth/opaque draws, and VRS only around opaque draws. When afterRender is 1,
// detach the hooks and enqueue retirement followed by cleanup after all eye
// work, even on failure. A zero VRS event ID means no event.
// All supplied events must execute via the graphics command stream.
// When d3d11 is zero a supplied callback receives empty events around
// Camera.Render for CPU scheduling only, including on D3D12.
using UgevrIl2CppScheduleEyeFn = void (__cdecl *)(void* user, void* camera, uint32_t eye,
    uint32_t afterRender, const UgevrIl2CppEyeEventsC* events);

struct UgevrIl2CppPerformanceOptionsC {
    uint32_t structSize;
    uint32_t abiVersion;
    float eyeScale;
    uint32_t foveatedRendering;
    uint32_t d3d11;
    uint32_t reversedZ;
    const float* leftHiddenAreaXY;
    const float* rightHiddenAreaXY;
    uint32_t leftHiddenAreaFloatCount;
    uint32_t rightHiddenAreaFloatCount;
    void* scheduleEye;
    void* scheduleUser;
};
static_assert(sizeof(UgevrIl2CppEyeEventsC) == (sizeof(void*) == 8 ? 40u : 28u), "UgevrIl2CppEyeEventsC layout mismatch");
static_assert(sizeof(UgevrIl2CppPerformanceOptionsC) == (sizeof(void*) == 8 ? 64u : 48u), "UgevrIl2CppPerformanceOptionsC layout mismatch");

// The v1 entry point validates an exact options size. Set this bit in
// foveatedRendering to pass a versioned extension through scheduleUser.
// The extension carries the original callback user. Legacy callers never
// opt in and an older runtime rejects the unknown preset before rendering.
constexpr uint32_t UGEVR_IL2CPP_PERFORMANCE_EXTENDED = 0x80000000u;
enum UgevrIl2CppUpscaler : uint32_t {
    UgevrIl2CppUpscaler_Auto = 0,
    UgevrIl2CppUpscaler_Bilinear = 1,
    UgevrIl2CppUpscaler_Cas = 2,
};

// Run the supplied work exactly once, synchronously on the exclusive D3D11
// immediate-context thread after both eyes. Never retain work or its data.
using UgevrIl2CppRunGraphicsFn = void (__cdecl *)(void* user, void (__cdecl *work)(void*), void* data);
// Enqueue callback(eventId, ticket | op) through Unity's graphics stream.
// Before render install op 0/1 around opaque draws. After render detach
// the hooks and enqueue op 2 to retire the ticket, even on render failure.
using UgevrIl2CppScheduleVrsFn = void (__cdecl *)(void* user, void* camera, uint32_t eye,
    uint32_t afterRender, void* callback, int32_t eventId, uintptr_t ticket);

struct UgevrIl2CppPerformanceResultC {
    float currentScale;
    uint32_t casActive;
    uint32_t casBypassed;
    uint32_t spaceWarpActive;
    int32_t d3d12VrsStatus;
    uint32_t d3d12VrsTier2;
    uint64_t stepDowns;
    uint64_t stepUps;
    void* leftMotionTexturePtr;
    void* rightMotionTexturePtr;
};
static_assert(sizeof(UgevrIl2CppPerformanceResultC) == (sizeof(void*) == 8 ? 56u : 48u), "UgevrIl2CppPerformanceResultC layout mismatch");

struct UgevrIl2CppPerformanceExtensionC {
    uint32_t structSize;
    uint32_t abiVersion;
    void* scheduleUser;
    void* runGraphics;
    uint32_t upscalerMode;
    float casSharpness;
    // Zero-initialized options select 0.6. Set this flag for explicit zero.
    uint32_t overrideSharpness;
    uint32_t dynamicResolutionEnabled;
    // Zero bounds and refresh select 0.85, 1.0 and 90 Hz respectively.
    float minScale;
    float maxScale;
    float targetRefreshHz;
    float lastFrameTimeMs;
    // 0 off, 1 auto, 2 always. Supply distinct per-eye motion snapshots
    // matching the depth attachments and retained until lease retirement.
    uint32_t spaceWarpEnabled;
    uint32_t motionWidth;
    uint32_t motionHeight;
    uint32_t d3d12VrsEnabled;
    void* leftMotionTexturePtr;
    void* rightMotionTexturePtr;
    void* d3d12Device;
    // Borrowed UgevrVrsUnityBinding and UgevrIl2CppScheduleVrsFn.
    void* d3d12UnityBinding;
    void* scheduleVrs;
    UgevrIl2CppPerformanceResultC* result;
};
static_assert(sizeof(UgevrIl2CppPerformanceExtensionC) == (sizeof(void*) == 8 ? 120u : 88u), "UgevrIl2CppPerformanceExtensionC layout mismatch");

UGEVR_IL2CPP_STEREO_API uint32_t __cdecl UgevrIl2Cpp_GetAbiVersion() noexcept;

UGEVR_IL2CPP_STEREO_API int32_t __cdecl UgevrIl2Cpp_Initialize(
    const UgevrIl2CppInitParams* params) noexcept;

UGEVR_IL2CPP_STEREO_API int32_t __cdecl UgevrIl2Cpp_PollSrp(
    UgevrIl2CppSrpInfoC* outInfo) noexcept;

UGEVR_IL2CPP_STEREO_API int32_t __cdecl UgevrIl2Cpp_RenderStereoFrame(
    const UgevrIl2CppFrameDescC* frameDesc,
    UgevrIl2CppSubmissionC* outSubmission) noexcept;

// The options and clip-space XY triangle lists are borrowed for this call.
// Eye scale is 0.5 to 1.0. Foveated rendering is 0 Off, 1 Quality,
// 2 Balanced, or 3 Performance. Set d3d11 only for live D3D11 eye resources.
UGEVR_IL2CPP_STEREO_API int32_t __cdecl UgevrIl2Cpp_RenderStereoFrameWithPerformance(
    const UgevrIl2CppFrameDescC* frameDesc,
    const UgevrIl2CppPerformanceOptionsC* options,
    UgevrIl2CppSubmissionC* outSubmission) noexcept;

UGEVR_IL2CPP_STEREO_API int32_t __cdecl UgevrIl2Cpp_RetireFrameLease(
    uint64_t leaseToken) noexcept;

UGEVR_IL2CPP_STEREO_API int32_t __cdecl UgevrIl2Cpp_Shutdown() noexcept;

UGEVR_IL2CPP_STEREO_API int32_t __cdecl UgevrIl2Cpp_ReadDiagnostics(
    UgevrIl2CppDiagnosticsC* outDiagnostics) noexcept;
