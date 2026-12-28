#pragma once

#include <cstdint>

#ifndef _M_X64
#error Il2CppIcallBridge requires Windows x64
#endif

#ifdef UGEVR_IL2CPP_ICALL_EXPORTS
#define UGEVR_IL2CPP_API extern "C" __declspec(dllexport)
#else
#define UGEVR_IL2CPP_API extern "C"
#endif

enum Il2CppStatus : int32_t {
    Il2CppOk = 0,
    Il2CppNotBound = 1,
    Il2CppAlreadyBound = 2,
    Il2CppDrained = 3,
    Il2CppWrongThread = 4,
    Il2CppInvalidArgument = 5,
    Il2CppInvalidValue = 6,
    Il2CppUnsupportedUnityVersion = 7,
    Il2CppExportMissing = 8,
    Il2CppSymbolUnavailable = 9,
    Il2CppDestroyedObject = 10,
    Il2CppAbiMismatch = 11,
    Il2CppBusy = 12
};

enum Il2CppUnityAbiTier : uint32_t {
    Il2CppAbiUnknown = 0,
    Il2CppAbiUnsupported = 1,
    Il2CppAbiUnity2018To2023 = 2,
    Il2CppAbiUnity6000Marshalled = 3
};

enum Il2CppResolutionSource : uint8_t {
    Il2CppSourceMissing = 0,
    Il2CppSourceDirectIcall = 1,
    Il2CppSourceAlternateIcall = 2,
    Il2CppSourceMarshalledIcall = 3,
    Il2CppSourceFallback = 4
};

enum Il2CppSymbolId : uint32_t {
    Il2CppSymApplicationGetUnityVersion = 0,
    Il2CppSymComponentGetTransform,
    Il2CppSymComponentGetGameObject,
    Il2CppSymBehaviourGetEnabled,
    Il2CppSymBehaviourSetEnabled,
    Il2CppSymBehaviourGetIsActiveAndEnabled,
    Il2CppSymCameraGetMain,
    Il2CppSymCameraGetTargetTexture,
    Il2CppSymCameraSetTargetTexture,
    Il2CppSymCameraGetProjectionMatrix,
    Il2CppSymCameraSetProjectionMatrix,
    Il2CppSymCameraResetProjectionMatrix,
    Il2CppSymCameraGetWorldToCameraMatrix,
    Il2CppSymCameraSetWorldToCameraMatrix,
    Il2CppSymCameraResetWorldToCameraMatrix,
    Il2CppSymCameraGetCullingMatrix,
    Il2CppSymCameraSetCullingMatrix,
    Il2CppSymCameraResetCullingMatrix,
    Il2CppSymCameraGetRect,
    Il2CppSymCameraSetRect,
    Il2CppSymCameraGetFieldOfView,
    Il2CppSymCameraSetFieldOfView,
    Il2CppSymCameraGetNearClipPlane,
    Il2CppSymCameraGetFarClipPlane,
    Il2CppSymCameraGetCullingMask,
    Il2CppSymCameraSetCullingMask,
    Il2CppSymCameraRender,
    Il2CppSymTransformGetPosition,
    Il2CppSymTransformSetPosition,
    Il2CppSymTransformGetRotation,
    Il2CppSymTransformSetRotation,
    Il2CppSymTransformGetLocalPosition,
    Il2CppSymTransformSetLocalPosition,
    Il2CppSymTransformGetLocalRotation,
    Il2CppSymTransformSetLocalRotation,
    Il2CppSymRenderTextureCreate,
    Il2CppSymRenderTextureRelease,
    Il2CppSymRenderTextureIsCreated,
    Il2CppSymTextureGetNativeTexturePtr,
    Il2CppSymTextureGetWidth,
    Il2CppSymTextureGetHeight,
    Il2CppSymCount
};
static_assert(Il2CppSymCount == 41, "Update C# Il2CppSymbolId and Il2CppBridgeDiagnostics layout when adding symbols");

constexpr uint64_t Il2CppCapCameraPose = 1ull << 0;
constexpr uint64_t Il2CppCapCameraLocalPose = 1ull << 1;
constexpr uint64_t Il2CppCapCameraMatrices = 1ull << 2;
constexpr uint64_t Il2CppCapCameraRender = 1ull << 3;
constexpr uint64_t Il2CppCapCameraDiscovery = 1ull << 4;
constexpr uint64_t Il2CppCapRenderTexture = 1ull << 5;
constexpr uint64_t Il2CppCapCoreStereo =
    Il2CppCapCameraPose | Il2CppCapCameraMatrices | Il2CppCapCameraRender | Il2CppCapRenderTexture;

struct Il2CppVec3 {
    float x;
    float y;
    float z;
};
static_assert(sizeof(Il2CppVec3) == 12, "Il2CppVec3 must match UnityEngine.Vector3");

struct Il2CppQuat {
    float x;
    float y;
    float z;
    float w;
};
static_assert(sizeof(Il2CppQuat) == 16, "Il2CppQuat must match UnityEngine.Quaternion");

struct Il2CppRect {
    float x;
    float y;
    float width;
    float height;
};
static_assert(sizeof(Il2CppRect) == 16, "Il2CppRect must match UnityEngine.Rect");

struct Il2CppMat4 {
    float m[16];
};
static_assert(sizeof(Il2CppMat4) == 64, "Il2CppMat4 must match UnityEngine.Matrix4x4");

struct Il2CppUnityVersion {
    uint32_t major;
    uint32_t minor;
    uint32_t patch;
    uint32_t build;
    char releaseType;
    char reserved[3];
    char raw[32];
};
static_assert(sizeof(Il2CppUnityVersion) == 52, "Il2CppUnityVersion ABI layout mismatch");

using Il2CppResolveIcallFn = void* (__cdecl*)(const char* name);
using Il2CppStringCharsFn = const uint16_t* (__cdecl*)(const void* il2cppString);
using Il2CppStringLengthFn = int32_t(__cdecl*)(const void* il2cppString);
using Il2CppUnmarshallObjectFn = void* (__cdecl*)(void* managedObject, void* user);
using Il2CppMarshalObjectFn = void* (__cdecl*)(void* nativeObject, void* user);

struct Il2CppRuntimeExports {
    uint32_t size;
    uint32_t reserved;
    Il2CppResolveIcallFn resolveIcall;
    Il2CppStringCharsFn stringChars;
    Il2CppStringLengthFn stringLength;
    // Required only for Unity 6000.x direct icall marshalling; never guessed.
    Il2CppUnmarshallObjectFn unmarshallObject;
    Il2CppMarshalObjectFn marshalObject;
    void* user;
};

struct Il2CppFallbackTable {
    uint32_t size;
    uint32_t reserved;
    void* user;
    Il2CppStatus(__cdecl* componentGetTransform)(void* user, void* component, void** outTransform);
    Il2CppStatus(__cdecl* componentGetGameObject)(void* user, void* component, void** outGameObject);
    Il2CppStatus(__cdecl* behaviourGetEnabled)(void* user, void* behaviour, uint8_t* outEnabled);
    Il2CppStatus(__cdecl* behaviourSetEnabled)(void* user, void* behaviour, uint8_t enabled);
    Il2CppStatus(__cdecl* behaviourGetIsActiveAndEnabled)(void* user, void* behaviour, uint8_t* outActive);
    Il2CppStatus(__cdecl* cameraGetMain)(void* user, void** outCamera);
    Il2CppStatus(__cdecl* cameraGetTargetTexture)(void* user, void* camera, void** outTexture);
    Il2CppStatus(__cdecl* cameraSetTargetTexture)(void* user, void* camera, void* texture);
    Il2CppStatus(__cdecl* cameraGetProjectionMatrix)(void* user, void* camera, Il2CppMat4* outMatrix);
    Il2CppStatus(__cdecl* cameraSetProjectionMatrix)(void* user, void* camera, const Il2CppMat4* matrix);
    Il2CppStatus(__cdecl* cameraResetProjectionMatrix)(void* user, void* camera);
    Il2CppStatus(__cdecl* cameraGetWorldToCameraMatrix)(void* user, void* camera, Il2CppMat4* outMatrix);
    Il2CppStatus(__cdecl* cameraSetWorldToCameraMatrix)(void* user, void* camera, const Il2CppMat4* matrix);
    Il2CppStatus(__cdecl* cameraResetWorldToCameraMatrix)(void* user, void* camera);
    Il2CppStatus(__cdecl* cameraGetCullingMatrix)(void* user, void* camera, Il2CppMat4* outMatrix);
    Il2CppStatus(__cdecl* cameraSetCullingMatrix)(void* user, void* camera, const Il2CppMat4* matrix);
    Il2CppStatus(__cdecl* cameraResetCullingMatrix)(void* user, void* camera);
    Il2CppStatus(__cdecl* cameraGetRect)(void* user, void* camera, Il2CppRect* outRect);
    Il2CppStatus(__cdecl* cameraSetRect)(void* user, void* camera, const Il2CppRect* rect);
    Il2CppStatus(__cdecl* cameraGetFieldOfView)(void* user, void* camera, float* outFov);
    Il2CppStatus(__cdecl* cameraSetFieldOfView)(void* user, void* camera, float fov);
    Il2CppStatus(__cdecl* cameraGetNearClipPlane)(void* user, void* camera, float* outNear);
    Il2CppStatus(__cdecl* cameraGetFarClipPlane)(void* user, void* camera, float* outFar);
    Il2CppStatus(__cdecl* cameraGetCullingMask)(void* user, void* camera, int32_t* outMask);
    Il2CppStatus(__cdecl* cameraSetCullingMask)(void* user, void* camera, int32_t mask);
    Il2CppStatus(__cdecl* cameraRender)(void* user, void* camera);
    Il2CppStatus(__cdecl* transformGetPosition)(void* user, void* transform, Il2CppVec3* outPosition);
    Il2CppStatus(__cdecl* transformSetPosition)(void* user, void* transform, const Il2CppVec3* position);
    Il2CppStatus(__cdecl* transformGetRotation)(void* user, void* transform, Il2CppQuat* outRotation);
    Il2CppStatus(__cdecl* transformSetRotation)(void* user, void* transform, const Il2CppQuat* rotation);
    Il2CppStatus(__cdecl* transformGetLocalPosition)(void* user, void* transform, Il2CppVec3* outPosition);
    Il2CppStatus(__cdecl* transformSetLocalPosition)(void* user, void* transform, const Il2CppVec3* position);
    Il2CppStatus(__cdecl* transformGetLocalRotation)(void* user, void* transform, Il2CppQuat* outRotation);
    Il2CppStatus(__cdecl* transformSetLocalRotation)(void* user, void* transform, const Il2CppQuat* rotation);
    Il2CppStatus(__cdecl* renderTextureCreate)(void* user, void* renderTexture, uint8_t* outCreated);
    Il2CppStatus(__cdecl* renderTextureRelease)(void* user, void* renderTexture);
    Il2CppStatus(__cdecl* renderTextureIsCreated)(void* user, void* renderTexture, uint8_t* outCreated);
    Il2CppStatus(__cdecl* textureGetNativeTexturePtr)(void* user, void* texture, void** outPtr);
    Il2CppStatus(__cdecl* textureGetWidth)(void* user, void* texture, int32_t* outWidth);
    Il2CppStatus(__cdecl* textureGetHeight)(void* user, void* texture, int32_t* outHeight);
};

constexpr uint32_t Il2CppBridgeDiagnosticsVersion = 1;

struct Il2CppBridgeDiagnostics {
    uint32_t size;
    uint32_t version;
    Il2CppUnityVersion unityVersion;
    uint32_t abiTier;
    uint32_t ownerThreadId;
    uint32_t resolvedCount;
    uint32_t directIcallCount;
    uint32_t alternateIcallCount;
    uint32_t marshalledIcallCount;
    uint32_t fallbackCount;
    uint32_t missingCount;
    uint32_t reserved;
    uint64_t capabilities;
    uint8_t sources[Il2CppSymCount];
    uint8_t bound;
    uint8_t drained;
    uint8_t padding[5];
};
static_assert(sizeof(Il2CppBridgeDiagnostics) == 152, "Il2CppBridgeDiagnostics ABI layout mismatch");

#ifdef __cplusplus
namespace ugevr {

bool ParseUnityVersion(const char* text, Il2CppUnityVersion* outVersion);
Il2CppUnityAbiTier ClassifyUnityIcallAbi(const Il2CppUnityVersion& version);
const char* SymbolDisplayName(Il2CppSymbolId id);

class Il2CppIcallBridge {
public:
    Il2CppIcallBridge();

    // Binds to a loaded GameAssembly.dll module on the Unity main thread.
    // Pass unityVersionOverride when the host already verified UnityPlayer's version
    // (required for Unity 6000.x where Application::get_unityVersion changed signature).
    Il2CppStatus BindFromModule(
        void* gameAssemblyModule,
        const char* unityVersionOverride = nullptr,
        const Il2CppFallbackTable* fallbacks = nullptr,
        Il2CppUnmarshallObjectFn unmarshallObject = nullptr,
        Il2CppMarshalObjectFn marshalObject = nullptr,
        void* marshallUser = nullptr);

    // Binds using explicit export pointers (for tests and custom loaders).
    Il2CppStatus BindWithExports(
        const Il2CppRuntimeExports& exports,
        const char* unityVersionOverride = nullptr,
        const Il2CppFallbackTable* fallbacks = nullptr);

    Il2CppStatus Drain();
    Il2CppStatus ReadDiagnostics(Il2CppBridgeDiagnostics* outDiagnostics) const;

    // Component / Behaviour
    Il2CppStatus ComponentGetTransform(void* component, void** outTransform) const;
    Il2CppStatus ComponentGetGameObject(void* component, void** outGameObject) const;
    Il2CppStatus BehaviourGetEnabled(void* behaviour, uint8_t* outEnabled) const;
    Il2CppStatus BehaviourSetEnabled(void* behaviour, uint8_t enabled) const;
    Il2CppStatus BehaviourGetIsActiveAndEnabled(void* behaviour, uint8_t* outActive) const;

    // Camera
    Il2CppStatus CameraGetMain(void** outCamera) const;
    Il2CppStatus CameraGetTargetTexture(void* camera, void** outTexture) const;
    Il2CppStatus CameraSetTargetTexture(void* camera, void* texture) const;
    Il2CppStatus CameraGetProjectionMatrix(void* camera, Il2CppMat4* outMatrix) const;
    Il2CppStatus CameraSetProjectionMatrix(void* camera, const Il2CppMat4* matrix) const;
    Il2CppStatus CameraResetProjectionMatrix(void* camera) const;
    Il2CppStatus CameraGetWorldToCameraMatrix(void* camera, Il2CppMat4* outMatrix) const;
    Il2CppStatus CameraSetWorldToCameraMatrix(void* camera, const Il2CppMat4* matrix) const;
    Il2CppStatus CameraResetWorldToCameraMatrix(void* camera) const;
    Il2CppStatus CameraGetCullingMatrix(void* camera, Il2CppMat4* outMatrix) const;
    Il2CppStatus CameraSetCullingMatrix(void* camera, const Il2CppMat4* matrix) const;
    Il2CppStatus CameraResetCullingMatrix(void* camera) const;
    Il2CppStatus CameraGetRect(void* camera, Il2CppRect* outRect) const;
    Il2CppStatus CameraSetRect(void* camera, const Il2CppRect* rect) const;
    Il2CppStatus CameraGetFieldOfView(void* camera, float* outFov) const;
    Il2CppStatus CameraSetFieldOfView(void* camera, float fov) const;
    Il2CppStatus CameraGetNearClipPlane(void* camera, float* outNear) const;
    Il2CppStatus CameraGetFarClipPlane(void* camera, float* outFar) const;
    Il2CppStatus CameraGetCullingMask(void* camera, int32_t* outMask) const;
    Il2CppStatus CameraSetCullingMask(void* camera, int32_t mask) const;
    Il2CppStatus CameraRender(void* camera) const;

    // Transform
    Il2CppStatus TransformGetPosition(void* transform, Il2CppVec3* outPosition) const;
    Il2CppStatus TransformSetPosition(void* transform, const Il2CppVec3* position) const;
    Il2CppStatus TransformGetRotation(void* transform, Il2CppQuat* outRotation) const;
    Il2CppStatus TransformSetRotation(void* transform, const Il2CppQuat* rotation) const;
    Il2CppStatus TransformGetLocalPosition(void* transform, Il2CppVec3* outPosition) const;
    Il2CppStatus TransformSetLocalPosition(void* transform, const Il2CppVec3* position) const;
    Il2CppStatus TransformGetLocalRotation(void* transform, Il2CppQuat* outRotation) const;
    Il2CppStatus TransformSetLocalRotation(void* transform, const Il2CppQuat* rotation) const;

    // RenderTexture / Texture
    Il2CppStatus RenderTextureCreate(void* renderTexture, uint8_t* outCreated) const;
    Il2CppStatus RenderTextureRelease(void* renderTexture) const;
    Il2CppStatus RenderTextureIsCreated(void* renderTexture, uint8_t* outCreated) const;
    Il2CppStatus TextureGetNativeTexturePtr(void* texture, void** outPtr) const;
    Il2CppStatus TextureGetWidth(void* texture, int32_t* outWidth) const;
    Il2CppStatus TextureGetHeight(void* texture, int32_t* outHeight) const;

private:
    Il2CppStatus CheckActiveMainThread() const;
    Il2CppStatus PrepareTargetSelf(void* managedObj, void** outNativeSelf) const;
    Il2CppStatus FinishReturnedObject(void* rawReturn, void** outManagedObj) const;
    Il2CppStatus ReadManagedObject(Il2CppSymbolId id, void* target, void** result,
        Il2CppStatus(__cdecl* fallback)(void*, void*, void**)) const;
    template<class T>
    Il2CppStatus ReadScalar(Il2CppSymbolId id, void* target, T* result,
        Il2CppStatus(__cdecl* fallback)(void*, void*, T*)) const;
    template<class... Args>
    Il2CppStatus InvokeCheckedVoid(Il2CppSymbolId id, void* target,
        Il2CppStatus(__cdecl* fallback)(void*, void*, Args...), Args... args) const;
    bool HasFallback(Il2CppSymbolId id) const;
    void ResolveSymbols();
    uint64_t ComputeCapabilities() const;

    bool bound_;
    bool drained_;
    uint32_t ownerThreadId_;
    Il2CppUnityVersion version_;
    Il2CppUnityAbiTier abiTier_;
    Il2CppRuntimeExports exports_;
    Il2CppFallbackTable fallbacks_;
    bool hasFallbacks_;
    void* resolved_[Il2CppSymCount];
    uint8_t sources_[Il2CppSymCount];
};

} // namespace ugevr
#endif

// C ABI exports for managed P/Invoke and dynamic native loading.
UGEVR_IL2CPP_API int32_t __cdecl UgevrIl2CppParseUnityVersion(const char* text, Il2CppUnityVersion* outVersion);
UGEVR_IL2CPP_API uint32_t __cdecl UgevrIl2CppClassifyAbi(const Il2CppUnityVersion* version);
UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppBindModule(
    void* gameAssemblyModule,
    const char* unityVersionOverride,
    const Il2CppFallbackTable* fallbacks,
    Il2CppUnmarshallObjectFn unmarshallObject,
    Il2CppMarshalObjectFn marshalObject,
    void* marshallUser);
UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppBindExports(
    const Il2CppRuntimeExports* exports,
    const char* unityVersionOverride,
    const Il2CppFallbackTable* fallbacks);
UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppDrain();
UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppReadDiagnostics(Il2CppBridgeDiagnostics* outDiagnostics, uint32_t size);

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppComponentGetTransform(void* component, void** outTransform);
UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppComponentGetGameObject(void* component, void** outGameObject);
UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppBehaviourGetEnabled(void* behaviour, uint8_t* outEnabled);
UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppBehaviourSetEnabled(void* behaviour, uint8_t enabled);
UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppBehaviourGetIsActiveAndEnabled(void* behaviour, uint8_t* outActive);

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppCameraGetMain(void** outCamera);
UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppCameraGetTargetTexture(void* camera, void** outTexture);
UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppCameraSetTargetTexture(void* camera, void* texture);
UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppCameraGetProjectionMatrix(void* camera, Il2CppMat4* outMatrix);
UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppCameraSetProjectionMatrix(void* camera, const Il2CppMat4* matrix);
UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppCameraResetProjectionMatrix(void* camera);
UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppCameraGetWorldToCameraMatrix(void* camera, Il2CppMat4* outMatrix);
UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppCameraSetWorldToCameraMatrix(void* camera, const Il2CppMat4* matrix);
UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppCameraResetWorldToCameraMatrix(void* camera);
UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppCameraGetCullingMatrix(void* camera, Il2CppMat4* outMatrix);
UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppCameraSetCullingMatrix(void* camera, const Il2CppMat4* matrix);
UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppCameraResetCullingMatrix(void* camera);
UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppCameraGetRect(void* camera, Il2CppRect* outRect);
UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppCameraSetRect(void* camera, const Il2CppRect* rect);
UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppCameraGetFieldOfView(void* camera, float* outFov);
UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppCameraSetFieldOfView(void* camera, float fov);
UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppCameraGetNearClipPlane(void* camera, float* outNear);
UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppCameraGetFarClipPlane(void* camera, float* outFar);
UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppCameraGetCullingMask(void* camera, int32_t* outMask);
UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppCameraSetCullingMask(void* camera, int32_t mask);
UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppCameraRender(void* camera);

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppTransformGetPosition(void* transform, Il2CppVec3* outPosition);
UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppTransformSetPosition(void* transform, const Il2CppVec3* position);
UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppTransformGetRotation(void* transform, Il2CppQuat* outRotation);
UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppTransformSetRotation(void* transform, const Il2CppQuat* rotation);
UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppTransformGetLocalPosition(void* transform, Il2CppVec3* outPosition);
UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppTransformSetLocalPosition(void* transform, const Il2CppVec3* position);
UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppTransformGetLocalRotation(void* transform, Il2CppQuat* outRotation);
UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppTransformSetLocalRotation(void* transform, const Il2CppQuat* rotation);

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppRenderTextureCreate(void* renderTexture, uint8_t* outCreated);
UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppRenderTextureRelease(void* renderTexture);
UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppRenderTextureIsCreated(void* renderTexture, uint8_t* outCreated);
UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppTextureGetNativeTexturePtr(void* texture, void** outPtr);
UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppTextureGetWidth(void* texture, int32_t* outWidth);
UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppTextureGetHeight(void* texture, int32_t* outHeight);
