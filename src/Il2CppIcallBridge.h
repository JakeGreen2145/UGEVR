#pragma once

#include <cstdint>
#include <cmath>

#if !defined(_M_X64) && !defined(_M_IX86)
#error Il2CppIcallBridge requires Windows x64 or x86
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
#define UGEVR_ICALL(name, field, dispatch, rule, args, ...) Il2CppSym##name,
#include "Il2CppIcallMethods.h"
#undef UGEVR_ICALL
    Il2CppSymCount
};
static_assert(Il2CppSymCount == 41, "Check native and managed diagnostics layouts when adding symbols");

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

    bool IsFinite() const noexcept {
        for (float v : m) if (!std::isfinite(v)) return false;
        return true;
    }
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
#define UGEVR_ICALL(name, field, dispatch, rule, args, ...) Il2CppStatus(__cdecl* field)(void* user, __VA_ARGS__);
#include "Il2CppIcallMethods.h"
#undef UGEVR_ICALL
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

#define UGEVR_ICALL(name, field, dispatch, rule, args, ...) Il2CppStatus name(__VA_ARGS__) const;
#include "Il2CppIcallMethods.h"
#undef UGEVR_ICALL

private:
    Il2CppStatus CheckActiveMainThread() const;
    Il2CppStatus PrepareTargetSelf(void* managedObj, void** outNativeSelf) const;
    Il2CppStatus FinishReturnedObject(void* rawReturn, void** outManagedObj) const;
    template<class T>
    Il2CppStatus ReadValue(Il2CppSymbolId id, Il2CppStatus(__cdecl* fallback)(void*, void*, T*),
        void* target, T* result) const;
    template<class... Args>
    Il2CppStatus InvokeVoid(Il2CppSymbolId id, Il2CppStatus(__cdecl* fallback)(void*, void*, Args...),
        void* target, Args... args) const;
    template<class T>
    Il2CppStatus InvokeStruct(Il2CppSymbolId id, Il2CppStatus(__cdecl* fallback)(void*, void*, T*),
        void* target, T* value) const;
    Il2CppStatus ReadStaticObject(Il2CppSymbolId id, decltype(Il2CppFallbackTable::cameraGetMain) fallback,
        void** result) const;
    Il2CppStatus SetTarget(Il2CppSymbolId id, decltype(Il2CppFallbackTable::cameraSetTargetTexture) fallback,
        void* camera, void* texture) const;
    Il2CppStatus SetFov(Il2CppSymbolId id, decltype(Il2CppFallbackTable::cameraSetFieldOfView) fallback,
        void* camera, float fov) const;
    Il2CppStatus SetEnabled(Il2CppSymbolId id, decltype(Il2CppFallbackTable::behaviourSetEnabled) fallback,
        void* behaviour, uint8_t enabled) const;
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

#define UGEVR_ICALL(name, field, dispatch, rule, args, ...) UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2Cpp##name(__VA_ARGS__);
#include "Il2CppIcallMethods.h"
#undef UGEVR_ICALL
