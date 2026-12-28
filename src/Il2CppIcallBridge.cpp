#define WIN32_LEAN_AND_MEAN
#include <windows.h>

#include "Il2CppIcallBridge.h"

#include <atomic>
#include <cmath>
#include <cstring>
#include <mutex>
#include <type_traits>

namespace ugevr {

namespace {

struct SymbolDescriptor {
    const char* displayName;
    const char* icall2018Primary;
    const char* icall2018Alternate;
    const char* icall6000Primary;
    const char* icall6000Alternate;
    bool needsNativeSelf;
    bool returnsObject;
};

// Unity 6 always uses the injected entry point. Earlier versions use it
// for struct arguments and results. Only texture lookups have aliases.
#define UnityName(type, method) "UnityEngine." #type "::" #method
#define Member(type, method) {#type "." #method, UnityName(type, method), nullptr, UnityName(type, method) "_Injected", nullptr, true, false}
#define Injected(type, method) {#type "." #method, UnityName(type, method) "_Injected", nullptr, UnityName(type, method) "_Injected", nullptr, true, false}
#define ObjectResult(type, method) {#type "." #method, UnityName(type, method), nullptr, UnityName(type, method) "_Injected", nullptr, true, true}
#define StaticObject(type, method) {#type "." #method, UnityName(type, method), nullptr, UnityName(type, method) "_Injected", nullptr, false, true}
#define Alias(label, first, second) {label, first, second, first "_Injected", second "_Injected", true, false}
constexpr SymbolDescriptor kSymbols[] = {
    {"Application.get_unityVersion", "UnityEngine.Application::get_unityVersion", nullptr,
     nullptr, nullptr, false, false},
#define UGEVR_ICALL(name, field, rule, args, ...) rule,
#include "Il2CppIcallMethods.h"
#undef UGEVR_ICALL
};
#undef Alias
#undef StaticObject
#undef ObjectResult
#undef Injected
#undef Member
#undef UnityName

static_assert(sizeof(kSymbols) / sizeof(kSymbols[0]) == Il2CppSymCount, "Symbol table mismatch");

bool ParseUintDigits(const char*& p, uint32_t& out) {
    if (*p < '0' || *p > '9') return false;
    uint64_t value = 0;
    size_t digits = 0;
    while (*p >= '0' && *p <= '9') {
        value = value * 10 + static_cast<uint64_t>(*p - '0');
        if (value > 999999ull || ++digits > 6) return false;
        ++p;
    }
    out = static_cast<uint32_t>(value);
    return true;
}

bool IsFiniteVec3(const Il2CppVec3& v) {
    return std::isfinite(v.x) && std::isfinite(v.y) && std::isfinite(v.z);
}

bool IsValidUnitQuat(const Il2CppQuat& q) {
    if (!std::isfinite(q.x) || !std::isfinite(q.y) || !std::isfinite(q.z) || !std::isfinite(q.w))
        return false;
    const float normSq = q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w;
    return std::abs(normSq - 1.0f) <= 0.002f;
}

bool IsFiniteMat4(const Il2CppMat4& mat) {
    for (int i = 0; i < 16; ++i) {
        if (!std::isfinite(mat.m[i])) return false;
    }
    return true;
}

bool IsValidRect(const Il2CppRect& r) {
    return std::isfinite(r.x) && std::isfinite(r.y) &&
           std::isfinite(r.width) && std::isfinite(r.height) &&
           r.width >= 0.0f && r.height >= 0.0f;
}

bool IsValidFov(float fov) {
    return std::isfinite(fov) && fov > 0.0f && fov < 180.0f;
}

bool IsDirectSource(uint8_t src) {
    return src == Il2CppSourceDirectIcall ||
           src == Il2CppSourceAlternateIcall ||
           src == Il2CppSourceMarshalledIcall;
}

} // namespace

bool ParseUnityVersion(const char* text, Il2CppUnityVersion* outVersion) {
    if (!text || !outVersion) return false;
    const size_t len = std::strlen(text);
    if (len == 0 || len >= sizeof(outVersion->raw)) return false;

    Il2CppUnityVersion parsed{};
    const char* p = text;
    if (!ParseUintDigits(p, parsed.major)) return false;
    if (*p++ != '.') return false;
    if (!ParseUintDigits(p, parsed.minor)) return false;
    if (*p++ != '.') return false;
    if (!ParseUintDigits(p, parsed.patch)) return false;

    if (*p != '\0') {
        if (*p == 'f' || *p == 'p' || *p == 'b' || *p == 'a' || *p == 'c') {
            parsed.releaseType = *p++;
            if (!ParseUintDigits(p, parsed.build)) return false;
        } else if (*p == '.') {
            ++p;
            if (!ParseUintDigits(p, parsed.build)) return false;
        } else {
            return false;
        }
    }
    if (*p != '\0') return false;

    std::memcpy(parsed.raw, text, len + 1);
    *outVersion = parsed;
    return true;
}

Il2CppUnityAbiTier ClassifyUnityIcallAbi(const Il2CppUnityVersion& version) {
    if (version.major >= 2018 && version.major <= 2023) {
        if (version.major == 2018 && version.minor < 2) return Il2CppAbiUnsupported;
        return Il2CppAbiUnity2018To2023;
    }
    if (version.major >= 6000 && version.major < 7000) {
        return Il2CppAbiUnity6000Marshalled;
    }
    return Il2CppAbiUnsupported;
}

const char* SymbolDisplayName(Il2CppSymbolId id) {
    if (id >= Il2CppSymCount) return "Unknown";
    return kSymbols[id].displayName;
}

Il2CppIcallBridge::Il2CppIcallBridge()
    : bound_(false),
      drained_(false),
      ownerThreadId_(0),
      version_{},
      abiTier_(Il2CppAbiUnknown),
      exports_{},
      fallbacks_{},
      hasFallbacks_(false),
      resolved_{},
      sources_{} {}

Il2CppStatus Il2CppIcallBridge::BindFromModule(
    void* gameAssemblyModule,
    const char* unityVersionOverride,
    const Il2CppFallbackTable* fallbacks,
    Il2CppUnmarshallObjectFn unmarshallObject,
    Il2CppMarshalObjectFn marshalObject,
    void* marshallUser) {
    if (!gameAssemblyModule) return Il2CppInvalidArgument;
    auto module = reinterpret_cast<HMODULE>(gameAssemblyModule);
    Il2CppRuntimeExports exports{};
    exports.size = sizeof(Il2CppRuntimeExports);
    exports.resolveIcall = reinterpret_cast<Il2CppResolveIcallFn>(
        GetProcAddress(module, "il2cpp_resolve_icall"));
    exports.stringChars = reinterpret_cast<Il2CppStringCharsFn>(
        GetProcAddress(module, "il2cpp_string_chars"));
    exports.stringLength = reinterpret_cast<Il2CppStringLengthFn>(
        GetProcAddress(module, "il2cpp_string_length"));
    exports.unmarshallObject = unmarshallObject;
    exports.marshalObject = marshalObject;
    exports.user = marshallUser;
    return BindWithExports(exports, unityVersionOverride, fallbacks);
}

Il2CppStatus Il2CppIcallBridge::BindWithExports(
    const Il2CppRuntimeExports& exports,
    const char* unityVersionOverride,
    const Il2CppFallbackTable* fallbacks) {
    if (drained_) return Il2CppDrained;
    if (bound_) return Il2CppAlreadyBound;
    if (exports.size != sizeof(Il2CppRuntimeExports)) return Il2CppAbiMismatch;
    if (!exports.resolveIcall) return Il2CppExportMissing;
    if (fallbacks && fallbacks->size != sizeof(Il2CppFallbackTable)) return Il2CppAbiMismatch;

    Il2CppUnityVersion parsedVersion{};
    bool versionResolvedFromIcall = false;
    if (unityVersionOverride && unityVersionOverride[0] != '\0') {
        if (!ParseUnityVersion(unityVersionOverride, &parsedVersion)) {
            return Il2CppUnsupportedUnityVersion;
        }
    } else {
        if (!exports.stringChars || !exports.stringLength) return Il2CppExportMissing;
        using GetVersionFn = void* (__cdecl*)();
        auto getVersion = reinterpret_cast<GetVersionFn>(
            exports.resolveIcall(kSymbols[Il2CppSymApplicationGetUnityVersion].icall2018Primary));
        if (!getVersion) return Il2CppExportMissing;
        void* il2cppStr = getVersion();
        if (!il2cppStr) return Il2CppUnsupportedUnityVersion;
        const int32_t len = exports.stringLength(il2cppStr);
        const uint16_t* chars = exports.stringChars(il2cppStr);
        if (!chars || len <= 0 || len >= static_cast<int32_t>(sizeof(parsedVersion.raw))) {
            return Il2CppUnsupportedUnityVersion;
        }
        char ascii[sizeof(parsedVersion.raw)]{};
        for (int32_t i = 0; i < len; ++i) {
            if (chars[i] < 0x20u || chars[i] > 0x7Eu) return Il2CppUnsupportedUnityVersion;
            ascii[i] = static_cast<char>(chars[i]);
        }
        ascii[len] = '\0';
        if (!ParseUnityVersion(ascii, &parsedVersion)) return Il2CppUnsupportedUnityVersion;
        versionResolvedFromIcall = true;
    }

    const Il2CppUnityAbiTier tier = ClassifyUnityIcallAbi(parsedVersion);
    if (tier != Il2CppAbiUnity2018To2023 && tier != Il2CppAbiUnity6000Marshalled) {
        return Il2CppUnsupportedUnityVersion;
    }

    version_ = parsedVersion;
    abiTier_ = tier;
    exports_ = exports;
    if (fallbacks) {
        fallbacks_ = *fallbacks;
        hasFallbacks_ = true;
    } else {
        fallbacks_ = {};
        hasFallbacks_ = false;
    }
    ownerThreadId_ = GetCurrentThreadId();
    std::memset(resolved_, 0, sizeof(resolved_));
    std::memset(sources_, 0, sizeof(sources_));

    if (versionResolvedFromIcall) {
        resolved_[Il2CppSymApplicationGetUnityVersion] =
            exports_.resolveIcall(kSymbols[Il2CppSymApplicationGetUnityVersion].icall2018Primary);
        sources_[Il2CppSymApplicationGetUnityVersion] = Il2CppSourceDirectIcall;
    }

    ResolveSymbols();
    bound_ = true;
    return Il2CppOk;
}

bool Il2CppIcallBridge::HasFallback(Il2CppSymbolId id) const {
    if (!hasFallbacks_) return false;
    switch (id) {
#define UGEVR_ICALL(name, field, rule, args, ...) case Il2CppSym##name: return fallbacks_.field != nullptr;
#include "Il2CppIcallMethods.h"
#undef UGEVR_ICALL
        default: return false;
    }
}

void Il2CppIcallBridge::ResolveSymbols() {
    for (uint32_t i = 0; i < Il2CppSymCount; ++i) {
        const auto id = static_cast<Il2CppSymbolId>(i);
        if (sources_[i] != Il2CppSourceMissing) continue;
        const auto& desc = kSymbols[i];

        const bool modern = abiTier_ == Il2CppAbiUnity6000Marshalled;
        const bool supported = modern
            ? (!desc.needsNativeSelf || exports_.unmarshallObject) && (!desc.returnsObject || exports_.marshalObject)
            : abiTier_ == Il2CppAbiUnity2018To2023;
        if (supported) {
            const auto primary = modern ? desc.icall6000Primary : desc.icall2018Primary;
            const auto alternate = modern ? desc.icall6000Alternate : desc.icall2018Alternate;
            void* fn = primary ? exports_.resolveIcall(primary) : nullptr;
            const bool useAlternate = !fn && alternate;
            if (useAlternate) fn = exports_.resolveIcall(alternate);
            if (fn) {
                resolved_[i] = fn;
                sources_[i] = modern ? Il2CppSourceMarshalledIcall :
                    (useAlternate ? Il2CppSourceAlternateIcall : Il2CppSourceDirectIcall);
                continue;
            }
        }
        if (HasFallback(id)) sources_[i] = Il2CppSourceFallback;
    }
}

uint64_t Il2CppIcallBridge::ComputeCapabilities() const {
    auto has = [this](Il2CppSymbolId id) { return sources_[id] != Il2CppSourceMissing; };
    uint64_t caps = 0;

    if (has(Il2CppSymComponentGetTransform) &&
        has(Il2CppSymTransformGetPosition) && has(Il2CppSymTransformSetPosition) &&
        has(Il2CppSymTransformGetRotation) && has(Il2CppSymTransformSetRotation)) {
        caps |= Il2CppCapCameraPose;
    }
    if (has(Il2CppSymTransformGetLocalPosition) && has(Il2CppSymTransformSetLocalPosition) &&
        has(Il2CppSymTransformGetLocalRotation) && has(Il2CppSymTransformSetLocalRotation)) {
        caps |= Il2CppCapCameraLocalPose;
    }
    if (has(Il2CppSymCameraGetProjectionMatrix) && has(Il2CppSymCameraSetProjectionMatrix) &&
        has(Il2CppSymCameraResetProjectionMatrix) &&
        has(Il2CppSymCameraGetWorldToCameraMatrix) && has(Il2CppSymCameraSetWorldToCameraMatrix) &&
        has(Il2CppSymCameraResetWorldToCameraMatrix) &&
        has(Il2CppSymCameraGetCullingMatrix) && has(Il2CppSymCameraSetCullingMatrix) &&
        has(Il2CppSymCameraResetCullingMatrix)) {
        caps |= Il2CppCapCameraMatrices;
    }
    if (has(Il2CppSymCameraGetTargetTexture) && has(Il2CppSymCameraSetTargetTexture) &&
        has(Il2CppSymCameraGetRect) && has(Il2CppSymCameraSetRect) &&
        has(Il2CppSymCameraGetFieldOfView) && has(Il2CppSymCameraSetFieldOfView) &&
        has(Il2CppSymCameraGetNearClipPlane) && has(Il2CppSymCameraGetFarClipPlane) &&
        has(Il2CppSymCameraGetCullingMask) && has(Il2CppSymCameraSetCullingMask) &&
        has(Il2CppSymCameraRender)) {
        caps |= Il2CppCapCameraRender;
    }
    if (has(Il2CppSymCameraGetMain) && has(Il2CppSymBehaviourGetIsActiveAndEnabled)) {
        caps |= Il2CppCapCameraDiscovery;
    }
    if (has(Il2CppSymRenderTextureCreate) && has(Il2CppSymRenderTextureRelease) &&
        has(Il2CppSymRenderTextureIsCreated) && has(Il2CppSymTextureGetNativeTexturePtr) &&
        has(Il2CppSymTextureGetWidth) && has(Il2CppSymTextureGetHeight)) {
        caps |= Il2CppCapRenderTexture;
    }
    return caps;
}

Il2CppStatus Il2CppIcallBridge::Drain() {
    if (drained_) return Il2CppOk;
    if (bound_ && ownerThreadId_ != GetCurrentThreadId()) return Il2CppWrongThread;
    drained_ = true;
    bound_ = false;
    ownerThreadId_ = 0;
    exports_ = {};
    fallbacks_ = {};
    hasFallbacks_ = false;
    std::memset(resolved_, 0, sizeof(resolved_));
    std::memset(sources_, 0, sizeof(sources_));
    return Il2CppOk;
}

Il2CppStatus Il2CppIcallBridge::ReadDiagnostics(Il2CppBridgeDiagnostics* outDiagnostics) const {
    if (!outDiagnostics) return Il2CppInvalidArgument;
    Il2CppBridgeDiagnostics diag{};
    diag.size = sizeof(Il2CppBridgeDiagnostics);
    diag.version = Il2CppBridgeDiagnosticsVersion;
    diag.unityVersion = version_;
    diag.abiTier = static_cast<uint32_t>(abiTier_);
    diag.ownerThreadId = ownerThreadId_;
    diag.bound = bound_ ? 1u : 0u;
    diag.drained = drained_ ? 1u : 0u;
    for (uint32_t i = 0; i < Il2CppSymCount; ++i) {
        diag.sources[i] = sources_[i];
        switch (sources_[i]) {
            case Il2CppSourceDirectIcall:
                ++diag.directIcallCount;
                ++diag.resolvedCount;
                break;
            case Il2CppSourceAlternateIcall:
                ++diag.alternateIcallCount;
                ++diag.resolvedCount;
                break;
            case Il2CppSourceMarshalledIcall:
                ++diag.marshalledIcallCount;
                ++diag.resolvedCount;
                break;
            case Il2CppSourceFallback:
                ++diag.fallbackCount;
                ++diag.resolvedCount;
                break;
            default:
                ++diag.missingCount;
                break;
        }
    }
    diag.capabilities = bound_ ? ComputeCapabilities() : 0ull;
    *outDiagnostics = diag;
    return Il2CppOk;
}

Il2CppStatus Il2CppIcallBridge::CheckActiveMainThread() const {
    if (drained_) return Il2CppDrained;
    if (!bound_) return Il2CppNotBound;
    if (ownerThreadId_ != GetCurrentThreadId()) return Il2CppWrongThread;
    return Il2CppOk;
}

Il2CppStatus Il2CppIcallBridge::PrepareTargetSelf(void* managedObj, void** outNativeSelf) const {
    if (!managedObj || !outNativeSelf) return Il2CppInvalidArgument;
    if (abiTier_ == Il2CppAbiUnity6000Marshalled) {
        if (!exports_.unmarshallObject) return Il2CppSymbolUnavailable;
        void* nativePtr = exports_.unmarshallObject(managedObj, exports_.user);
        if (!nativePtr) return Il2CppDestroyedObject;
        *outNativeSelf = nativePtr;
        return Il2CppOk;
    }
    *outNativeSelf = managedObj;
    return Il2CppOk;
}

Il2CppStatus Il2CppIcallBridge::FinishReturnedObject(void* rawReturn, void** outManagedObj) const {
    if (!outManagedObj) return Il2CppInvalidArgument;
    if (!rawReturn) {
        *outManagedObj = nullptr;
        return Il2CppOk;
    }
    if (abiTier_ == Il2CppAbiUnity6000Marshalled) {
        if (!exports_.marshalObject) return Il2CppSymbolUnavailable;
        *outManagedObj = exports_.marshalObject(rawReturn, exports_.user);
        return Il2CppOk;
    }
    *outManagedObj = rawReturn;
    return Il2CppOk;
}

// Only direct calls take native Unity 6 objects. Fallbacks always use the
// original managed handle and own their output and status.
Il2CppStatus Il2CppIcallBridge::ReadManagedObject(Il2CppSymbolId id, void* target, void** result,
    Il2CppStatus(__cdecl* fallback)(void*, void*, void**)) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!target || !result) return Il2CppInvalidArgument;
    *result = nullptr;
    if (sources_[id] == Il2CppSourceFallback) return fallback(fallbacks_.user, target, result);
    if (!IsDirectSource(sources_[id])) return Il2CppSymbolUnavailable;

    void* self = nullptr;
    if (const auto status = PrepareTargetSelf(target, &self); status != Il2CppOk) return status;
    using Fn = void* (__cdecl*)(void*);
    return FinishReturnedObject(reinterpret_cast<Fn>(resolved_[id])(self), result);
}

template<class T>
Il2CppStatus Il2CppIcallBridge::ReadScalar(Il2CppSymbolId id, void* target, T* result,
    Il2CppStatus(__cdecl* fallback)(void*, void*, T*)) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!target || !result) return Il2CppInvalidArgument;
    if (sources_[id] == Il2CppSourceFallback) return fallback(fallbacks_.user, target, result);
    if (!IsDirectSource(sources_[id])) return Il2CppSymbolUnavailable;

    void* self = nullptr;
    if (const auto status = PrepareTargetSelf(target, &self); status != Il2CppOk) return status;
    using Fn = T(__cdecl*)(void*);
    const T value = reinterpret_cast<Fn>(resolved_[id])(self);
    if constexpr (std::is_same_v<T, uint8_t>) {
        *result = value ? 1u : 0u;
    } else {
        *result = value;
    }
    return Il2CppOk;
}

// Setters, injected struct reads and parameterless commands all return void.
// The caller checks lifecycle, arguments and value ranges before dispatch.
template<class... Args>
Il2CppStatus Il2CppIcallBridge::InvokeCheckedVoid(Il2CppSymbolId id, void* target,
    Il2CppStatus(__cdecl* fallback)(void*, void*, Args...), Args... args) const {
    if (sources_[id] == Il2CppSourceFallback) return fallback(fallbacks_.user, target, args...);
    if (!IsDirectSource(sources_[id])) return Il2CppSymbolUnavailable;

    void* self = nullptr;
    if (const auto status = PrepareTargetSelf(target, &self); status != Il2CppOk) return status;
    using Fn = void(__cdecl*)(void*, Args...);
    reinterpret_cast<Fn>(resolved_[id])(self, args...);
    return Il2CppOk;
}

Il2CppStatus Il2CppIcallBridge::ComponentGetTransform(void* component, void** outTransform) const {
    return ReadManagedObject(Il2CppSymComponentGetTransform, component, outTransform,
        fallbacks_.componentGetTransform);
}

Il2CppStatus Il2CppIcallBridge::ComponentGetGameObject(void* component, void** outGameObject) const {
    return ReadManagedObject(Il2CppSymComponentGetGameObject, component, outGameObject,
        fallbacks_.componentGetGameObject);
}

Il2CppStatus Il2CppIcallBridge::BehaviourGetEnabled(void* behaviour, uint8_t* outEnabled) const {
    return ReadScalar(Il2CppSymBehaviourGetEnabled, behaviour, outEnabled,
        fallbacks_.behaviourGetEnabled);
}

Il2CppStatus Il2CppIcallBridge::BehaviourSetEnabled(void* behaviour, uint8_t enabled) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!behaviour) return Il2CppInvalidArgument;
    const uint8_t norm = enabled ? 1u : 0u;
    return InvokeCheckedVoid(Il2CppSymBehaviourSetEnabled, behaviour,
        fallbacks_.behaviourSetEnabled, norm);
}

Il2CppStatus Il2CppIcallBridge::BehaviourGetIsActiveAndEnabled(void* behaviour, uint8_t* outActive) const {
    return ReadScalar(Il2CppSymBehaviourGetIsActiveAndEnabled, behaviour, outActive,
        fallbacks_.behaviourGetIsActiveAndEnabled);
}

Il2CppStatus Il2CppIcallBridge::CameraGetMain(void** outCamera) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!outCamera) return Il2CppInvalidArgument;
    *outCamera = nullptr;
    if (IsDirectSource(sources_[Il2CppSymCameraGetMain])) {
        using Fn = void* (__cdecl*)();
        void* raw = reinterpret_cast<Fn>(resolved_[Il2CppSymCameraGetMain])();
        return FinishReturnedObject(raw, outCamera);
    }
    if (sources_[Il2CppSymCameraGetMain] == Il2CppSourceFallback) {
        return fallbacks_.cameraGetMain(fallbacks_.user, outCamera);
    }
    return Il2CppSymbolUnavailable;
}

Il2CppStatus Il2CppIcallBridge::CameraGetTargetTexture(void* camera, void** outTexture) const {
    return ReadManagedObject(Il2CppSymCameraGetTargetTexture, camera, outTexture,
        fallbacks_.cameraGetTargetTexture);
}

Il2CppStatus Il2CppIcallBridge::CameraSetTargetTexture(void* camera, void* texture) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!camera) return Il2CppInvalidArgument;
    if (IsDirectSource(sources_[Il2CppSymCameraSetTargetTexture])) {
        void* self = nullptr;
        if (const auto s = PrepareTargetSelf(camera, &self); s != Il2CppOk) return s;
        void* targetArg = nullptr;
        if (texture) {
            if (const auto s = PrepareTargetSelf(texture, &targetArg); s != Il2CppOk) return s;
        }
        using Fn = void(__cdecl*)(void*, void*);
        reinterpret_cast<Fn>(resolved_[Il2CppSymCameraSetTargetTexture])(self, targetArg);
        return Il2CppOk;
    }
    if (sources_[Il2CppSymCameraSetTargetTexture] == Il2CppSourceFallback) {
        return fallbacks_.cameraSetTargetTexture(fallbacks_.user, camera, texture);
    }
    return Il2CppSymbolUnavailable;
}

Il2CppStatus Il2CppIcallBridge::CameraGetProjectionMatrix(void* camera, Il2CppMat4* outMatrix) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!camera || !outMatrix) return Il2CppInvalidArgument;
    return InvokeCheckedVoid(Il2CppSymCameraGetProjectionMatrix, camera,
        fallbacks_.cameraGetProjectionMatrix, outMatrix);
}

Il2CppStatus Il2CppIcallBridge::CameraSetProjectionMatrix(void* camera, const Il2CppMat4* matrix) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!camera || !matrix) return Il2CppInvalidArgument;
    if (!IsFiniteMat4(*matrix)) return Il2CppInvalidValue;
    return InvokeCheckedVoid(Il2CppSymCameraSetProjectionMatrix, camera,
        fallbacks_.cameraSetProjectionMatrix, matrix);
}

Il2CppStatus Il2CppIcallBridge::CameraResetProjectionMatrix(void* camera) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!camera) return Il2CppInvalidArgument;
    return InvokeCheckedVoid(Il2CppSymCameraResetProjectionMatrix, camera,
        fallbacks_.cameraResetProjectionMatrix);
}

Il2CppStatus Il2CppIcallBridge::CameraGetWorldToCameraMatrix(void* camera, Il2CppMat4* outMatrix) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!camera || !outMatrix) return Il2CppInvalidArgument;
    return InvokeCheckedVoid(Il2CppSymCameraGetWorldToCameraMatrix, camera,
        fallbacks_.cameraGetWorldToCameraMatrix, outMatrix);
}

Il2CppStatus Il2CppIcallBridge::CameraSetWorldToCameraMatrix(void* camera, const Il2CppMat4* matrix) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!camera || !matrix) return Il2CppInvalidArgument;
    if (!IsFiniteMat4(*matrix)) return Il2CppInvalidValue;
    return InvokeCheckedVoid(Il2CppSymCameraSetWorldToCameraMatrix, camera,
        fallbacks_.cameraSetWorldToCameraMatrix, matrix);
}

Il2CppStatus Il2CppIcallBridge::CameraResetWorldToCameraMatrix(void* camera) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!camera) return Il2CppInvalidArgument;
    return InvokeCheckedVoid(Il2CppSymCameraResetWorldToCameraMatrix, camera,
        fallbacks_.cameraResetWorldToCameraMatrix);
}

Il2CppStatus Il2CppIcallBridge::CameraGetCullingMatrix(void* camera, Il2CppMat4* outMatrix) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!camera || !outMatrix) return Il2CppInvalidArgument;
    return InvokeCheckedVoid(Il2CppSymCameraGetCullingMatrix, camera,
        fallbacks_.cameraGetCullingMatrix, outMatrix);
}

Il2CppStatus Il2CppIcallBridge::CameraSetCullingMatrix(void* camera, const Il2CppMat4* matrix) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!camera || !matrix) return Il2CppInvalidArgument;
    if (!IsFiniteMat4(*matrix)) return Il2CppInvalidValue;
    return InvokeCheckedVoid(Il2CppSymCameraSetCullingMatrix, camera,
        fallbacks_.cameraSetCullingMatrix, matrix);
}

Il2CppStatus Il2CppIcallBridge::CameraResetCullingMatrix(void* camera) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!camera) return Il2CppInvalidArgument;
    return InvokeCheckedVoid(Il2CppSymCameraResetCullingMatrix, camera,
        fallbacks_.cameraResetCullingMatrix);
}

Il2CppStatus Il2CppIcallBridge::CameraGetRect(void* camera, Il2CppRect* outRect) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!camera || !outRect) return Il2CppInvalidArgument;
    return InvokeCheckedVoid(Il2CppSymCameraGetRect, camera,
        fallbacks_.cameraGetRect, outRect);
}

Il2CppStatus Il2CppIcallBridge::CameraSetRect(void* camera, const Il2CppRect* rect) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!camera || !rect) return Il2CppInvalidArgument;
    if (!IsValidRect(*rect)) return Il2CppInvalidValue;
    return InvokeCheckedVoid(Il2CppSymCameraSetRect, camera,
        fallbacks_.cameraSetRect, rect);
}

Il2CppStatus Il2CppIcallBridge::CameraGetFieldOfView(void* camera, float* outFov) const {
    return ReadScalar(Il2CppSymCameraGetFieldOfView, camera, outFov,
        fallbacks_.cameraGetFieldOfView);
}

Il2CppStatus Il2CppIcallBridge::CameraSetFieldOfView(void* camera, float fov) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!camera) return Il2CppInvalidArgument;
    if (!IsValidFov(fov)) return Il2CppInvalidValue;
    return InvokeCheckedVoid(Il2CppSymCameraSetFieldOfView, camera,
        fallbacks_.cameraSetFieldOfView, fov);
}

Il2CppStatus Il2CppIcallBridge::CameraGetNearClipPlane(void* camera, float* outNear) const {
    return ReadScalar(Il2CppSymCameraGetNearClipPlane, camera, outNear,
        fallbacks_.cameraGetNearClipPlane);
}

Il2CppStatus Il2CppIcallBridge::CameraGetFarClipPlane(void* camera, float* outFar) const {
    return ReadScalar(Il2CppSymCameraGetFarClipPlane, camera, outFar,
        fallbacks_.cameraGetFarClipPlane);
}

Il2CppStatus Il2CppIcallBridge::CameraGetCullingMask(void* camera, int32_t* outMask) const {
    return ReadScalar(Il2CppSymCameraGetCullingMask, camera, outMask,
        fallbacks_.cameraGetCullingMask);
}

Il2CppStatus Il2CppIcallBridge::CameraSetCullingMask(void* camera, int32_t mask) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!camera) return Il2CppInvalidArgument;
    return InvokeCheckedVoid(Il2CppSymCameraSetCullingMask, camera,
        fallbacks_.cameraSetCullingMask, mask);
}

Il2CppStatus Il2CppIcallBridge::CameraRender(void* camera) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!camera) return Il2CppInvalidArgument;
    return InvokeCheckedVoid(Il2CppSymCameraRender, camera,
        fallbacks_.cameraRender);
}

Il2CppStatus Il2CppIcallBridge::TransformGetPosition(void* transform, Il2CppVec3* outPosition) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!transform || !outPosition) return Il2CppInvalidArgument;
    return InvokeCheckedVoid(Il2CppSymTransformGetPosition, transform,
        fallbacks_.transformGetPosition, outPosition);
}

Il2CppStatus Il2CppIcallBridge::TransformSetPosition(void* transform, const Il2CppVec3* position) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!transform || !position) return Il2CppInvalidArgument;
    if (!IsFiniteVec3(*position)) return Il2CppInvalidValue;
    return InvokeCheckedVoid(Il2CppSymTransformSetPosition, transform,
        fallbacks_.transformSetPosition, position);
}

Il2CppStatus Il2CppIcallBridge::TransformGetRotation(void* transform, Il2CppQuat* outRotation) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!transform || !outRotation) return Il2CppInvalidArgument;
    return InvokeCheckedVoid(Il2CppSymTransformGetRotation, transform,
        fallbacks_.transformGetRotation, outRotation);
}

Il2CppStatus Il2CppIcallBridge::TransformSetRotation(void* transform, const Il2CppQuat* rotation) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!transform || !rotation) return Il2CppInvalidArgument;
    if (!IsValidUnitQuat(*rotation)) return Il2CppInvalidValue;
    return InvokeCheckedVoid(Il2CppSymTransformSetRotation, transform,
        fallbacks_.transformSetRotation, rotation);
}

Il2CppStatus Il2CppIcallBridge::TransformGetLocalPosition(void* transform, Il2CppVec3* outPosition) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!transform || !outPosition) return Il2CppInvalidArgument;
    return InvokeCheckedVoid(Il2CppSymTransformGetLocalPosition, transform,
        fallbacks_.transformGetLocalPosition, outPosition);
}

Il2CppStatus Il2CppIcallBridge::TransformSetLocalPosition(void* transform, const Il2CppVec3* position) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!transform || !position) return Il2CppInvalidArgument;
    if (!IsFiniteVec3(*position)) return Il2CppInvalidValue;
    return InvokeCheckedVoid(Il2CppSymTransformSetLocalPosition, transform,
        fallbacks_.transformSetLocalPosition, position);
}

Il2CppStatus Il2CppIcallBridge::TransformGetLocalRotation(void* transform, Il2CppQuat* outRotation) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!transform || !outRotation) return Il2CppInvalidArgument;
    return InvokeCheckedVoid(Il2CppSymTransformGetLocalRotation, transform,
        fallbacks_.transformGetLocalRotation, outRotation);
}

Il2CppStatus Il2CppIcallBridge::TransformSetLocalRotation(void* transform, const Il2CppQuat* rotation) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!transform || !rotation) return Il2CppInvalidArgument;
    if (!IsValidUnitQuat(*rotation)) return Il2CppInvalidValue;
    return InvokeCheckedVoid(Il2CppSymTransformSetLocalRotation, transform,
        fallbacks_.transformSetLocalRotation, rotation);
}

Il2CppStatus Il2CppIcallBridge::RenderTextureCreate(void* renderTexture, uint8_t* outCreated) const {
    return ReadScalar(Il2CppSymRenderTextureCreate, renderTexture, outCreated,
        fallbacks_.renderTextureCreate);
}

Il2CppStatus Il2CppIcallBridge::RenderTextureRelease(void* renderTexture) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!renderTexture) return Il2CppInvalidArgument;
    return InvokeCheckedVoid(Il2CppSymRenderTextureRelease, renderTexture,
        fallbacks_.renderTextureRelease);
}

Il2CppStatus Il2CppIcallBridge::RenderTextureIsCreated(void* renderTexture, uint8_t* outCreated) const {
    return ReadScalar(Il2CppSymRenderTextureIsCreated, renderTexture, outCreated,
        fallbacks_.renderTextureIsCreated);
}

Il2CppStatus Il2CppIcallBridge::TextureGetNativeTexturePtr(void* texture, void** outPtr) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!texture || !outPtr) return Il2CppInvalidArgument;
    *outPtr = nullptr;
    if (IsDirectSource(sources_[Il2CppSymTextureGetNativeTexturePtr])) {
        void* self = nullptr;
        if (const auto s = PrepareTargetSelf(texture, &self); s != Il2CppOk) return s;
        using Fn = void* (__cdecl*)(void*);
        *outPtr = reinterpret_cast<Fn>(resolved_[Il2CppSymTextureGetNativeTexturePtr])(self);
        return Il2CppOk;
    }
    if (sources_[Il2CppSymTextureGetNativeTexturePtr] == Il2CppSourceFallback) {
        return fallbacks_.textureGetNativeTexturePtr(fallbacks_.user, texture, outPtr);
    }
    return Il2CppSymbolUnavailable;
}

Il2CppStatus Il2CppIcallBridge::TextureGetWidth(void* texture, int32_t* outWidth) const {
    return ReadScalar(Il2CppSymTextureGetWidth, texture, outWidth,
        fallbacks_.textureGetWidth);
}

Il2CppStatus Il2CppIcallBridge::TextureGetHeight(void* texture, int32_t* outHeight) const {
    return ReadScalar(Il2CppSymTextureGetHeight, texture, outHeight,
        fallbacks_.textureGetHeight);
}

} // namespace ugevr

#ifndef UGEVR_IL2CPP_ICALL_NO_GLOBAL_EXPORTS
namespace {

constexpr uint32_t kExclusiveBit = 0x80000000u;
constexpr uint32_t kActiveMask = 0x7FFFFFFFu;

// Zero-static-constructor synchronization so process teardown never runs
// a global std::mutex destructor under the Windows loader lock.
SRWLOCK g_gate = SRWLOCK_INIT;
ugevr::Il2CppIcallBridge g_bridge;
// Bit 31: exclusive lifecycle mutation (Bind/Drain) active under g_gate.
// Bits 0..30: active InvokeGuarded call count (lock-free on steady-state hot path).
std::atomic<uint32_t> g_callState{0};

struct SrwGateGuard {
    explicit SrwGateGuard(SRWLOCK& lock) noexcept : lock_(lock) { AcquireSRWLockExclusive(&lock_); }
    ~SrwGateGuard() noexcept { ReleaseSRWLockExclusive(&lock_); }
    SrwGateGuard(const SrwGateGuard&) = delete;
    SrwGateGuard& operator=(const SrwGateGuard&) = delete;
private:
    SRWLOCK& lock_;
};

template <typename Fn>
Il2CppStatus InvokeGuarded(Fn&& fn) {
    uint32_t state = g_callState.load(std::memory_order_relaxed);
    for (;;) {
        if ((state & kExclusiveBit) != 0) {
            SrwGateGuard lock(g_gate);
            state = g_callState.load(std::memory_order_acquire);
            continue;
        }
        if ((state & kActiveMask) == kActiveMask) {
            return Il2CppBusy;
        }
        if (g_callState.compare_exchange_weak(
                state, state + 1u, std::memory_order_acquire, std::memory_order_relaxed)) {
            break;
        }
    }
    struct Release {
        ~Release() {
            g_callState.fetch_sub(1u, std::memory_order_release);
        }
    } release;
    return fn(g_bridge);
}

struct ExclusiveLifecycleGuard {
    bool acquired = false;
    ExclusiveLifecycleGuard() {
        uint32_t expected = 0;
        acquired = g_callState.compare_exchange_strong(
            expected, kExclusiveBit, std::memory_order_acq_rel, std::memory_order_acquire);
    }
    ~ExclusiveLifecycleGuard() {
        if (acquired) {
            g_callState.store(0u, std::memory_order_release);
        }
    }
};

} // namespace

UGEVR_IL2CPP_API int32_t __cdecl UgevrIl2CppParseUnityVersion(const char* text, Il2CppUnityVersion* outVersion) {
    return ugevr::ParseUnityVersion(text, outVersion) ? 1 : 0;
}

UGEVR_IL2CPP_API uint32_t __cdecl UgevrIl2CppClassifyAbi(const Il2CppUnityVersion* version) {
    if (!version) return static_cast<uint32_t>(Il2CppAbiUnknown);
    return static_cast<uint32_t>(ugevr::ClassifyUnityIcallAbi(*version));
}

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppBindModule(
    void* gameAssemblyModule,
    const char* unityVersionOverride,
    const Il2CppFallbackTable* fallbacks,
    Il2CppUnmarshallObjectFn unmarshallObject,
    Il2CppMarshalObjectFn marshalObject,
    void* marshallUser) {
    SrwGateGuard lock(g_gate);
    ExclusiveLifecycleGuard exclusive;
    if (!exclusive.acquired) return Il2CppBusy;
    return g_bridge.BindFromModule(
        gameAssemblyModule, unityVersionOverride, fallbacks,
        unmarshallObject, marshalObject, marshallUser);
}

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppBindExports(
    const Il2CppRuntimeExports* exports,
    const char* unityVersionOverride,
    const Il2CppFallbackTable* fallbacks) {
    if (!exports) return Il2CppInvalidArgument;
    SrwGateGuard lock(g_gate);
    ExclusiveLifecycleGuard exclusive;
    if (!exclusive.acquired) return Il2CppBusy;
    return g_bridge.BindWithExports(*exports, unityVersionOverride, fallbacks);
}

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppDrain() {
    SrwGateGuard lock(g_gate);
    ExclusiveLifecycleGuard exclusive;
    if (!exclusive.acquired) return Il2CppBusy;
    return g_bridge.Drain();
}

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppReadDiagnostics(
    Il2CppBridgeDiagnostics* outDiagnostics,
    uint32_t size) {
    if (!outDiagnostics || size != sizeof(Il2CppBridgeDiagnostics)) return Il2CppAbiMismatch;
    SrwGateGuard lock(g_gate);
    return g_bridge.ReadDiagnostics(outDiagnostics);
}

#define UGEVR_ICALL(name, field, rule, args, ...) \
    UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2Cpp##name(__VA_ARGS__) { \
        return InvokeGuarded([&](const ugevr::Il2CppIcallBridge& bridge) { return bridge.name args; }); \
    }
#include "Il2CppIcallMethods.h"
#undef UGEVR_ICALL
#endif // UGEVR_IL2CPP_ICALL_NO_GLOBAL_EXPORTS
