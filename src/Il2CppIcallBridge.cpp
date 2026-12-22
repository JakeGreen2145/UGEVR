#define WIN32_LEAN_AND_MEAN
#include <windows.h>

#include "Il2CppIcallBridge.h"

#include <atomic>
#include <cmath>
#include <cstring>
#include <mutex>

namespace ugevr {

namespace {

struct SymbolDescriptor {
    const char* displayName;
    const char* icall2018Primary;
    const char* icall2018Alternate;
    const char* icall6000Primary;
    const char* icall6000Alternate;
    bool takesObjectSelf;
    bool takesObjectArg;
    bool returnsObject;
};

constexpr SymbolDescriptor kSymbols[Il2CppSymCount] = {
    {"Application.get_unityVersion",
     "UnityEngine.Application::get_unityVersion", nullptr,
     nullptr, nullptr,
     false, false, false},
    {"Component.get_transform",
     "UnityEngine.Component::get_transform", nullptr,
     "UnityEngine.Component::get_transform_Injected", nullptr,
     true, false, true},
    {"Component.get_gameObject",
     "UnityEngine.Component::get_gameObject", nullptr,
     "UnityEngine.Component::get_gameObject_Injected", nullptr,
     true, false, true},
    {"Behaviour.get_enabled",
     "UnityEngine.Behaviour::get_enabled", nullptr,
     "UnityEngine.Behaviour::get_enabled_Injected", nullptr,
     true, false, false},
    {"Behaviour.set_enabled",
     "UnityEngine.Behaviour::set_enabled", nullptr,
     "UnityEngine.Behaviour::set_enabled_Injected", nullptr,
     true, false, false},
    {"Behaviour.get_isActiveAndEnabled",
     "UnityEngine.Behaviour::get_isActiveAndEnabled", nullptr,
     "UnityEngine.Behaviour::get_isActiveAndEnabled_Injected", nullptr,
     true, false, false},
    {"Camera.get_main",
     "UnityEngine.Camera::get_main", nullptr,
     "UnityEngine.Camera::get_main_Injected", nullptr,
     false, false, true},
    {"Camera.get_targetTexture",
     "UnityEngine.Camera::get_targetTexture", nullptr,
     "UnityEngine.Camera::get_targetTexture_Injected", nullptr,
     true, false, true},
    {"Camera.set_targetTexture",
     "UnityEngine.Camera::set_targetTexture", nullptr,
     "UnityEngine.Camera::set_targetTexture_Injected", nullptr,
     true, true, false},
    {"Camera.get_projectionMatrix",
     "UnityEngine.Camera::get_projectionMatrix_Injected", nullptr,
     "UnityEngine.Camera::get_projectionMatrix_Injected", nullptr,
     true, false, false},
    {"Camera.set_projectionMatrix",
     "UnityEngine.Camera::set_projectionMatrix_Injected", nullptr,
     "UnityEngine.Camera::set_projectionMatrix_Injected", nullptr,
     true, false, false},
    {"Camera.ResetProjectionMatrix",
     "UnityEngine.Camera::ResetProjectionMatrix", nullptr,
     "UnityEngine.Camera::ResetProjectionMatrix_Injected", nullptr,
     true, false, false},
    {"Camera.get_worldToCameraMatrix",
     "UnityEngine.Camera::get_worldToCameraMatrix_Injected", nullptr,
     "UnityEngine.Camera::get_worldToCameraMatrix_Injected", nullptr,
     true, false, false},
    {"Camera.set_worldToCameraMatrix",
     "UnityEngine.Camera::set_worldToCameraMatrix_Injected", nullptr,
     "UnityEngine.Camera::set_worldToCameraMatrix_Injected", nullptr,
     true, false, false},
    {"Camera.ResetWorldToCameraMatrix",
     "UnityEngine.Camera::ResetWorldToCameraMatrix", nullptr,
     "UnityEngine.Camera::ResetWorldToCameraMatrix_Injected", nullptr,
     true, false, false},
    {"Camera.get_cullingMatrix",
     "UnityEngine.Camera::get_cullingMatrix_Injected", nullptr,
     "UnityEngine.Camera::get_cullingMatrix_Injected", nullptr,
     true, false, false},
    {"Camera.set_cullingMatrix",
     "UnityEngine.Camera::set_cullingMatrix_Injected", nullptr,
     "UnityEngine.Camera::set_cullingMatrix_Injected", nullptr,
     true, false, false},
    {"Camera.ResetCullingMatrix",
     "UnityEngine.Camera::ResetCullingMatrix", nullptr,
     "UnityEngine.Camera::ResetCullingMatrix_Injected", nullptr,
     true, false, false},
    {"Camera.get_rect",
     "UnityEngine.Camera::get_rect_Injected", nullptr,
     "UnityEngine.Camera::get_rect_Injected", nullptr,
     true, false, false},
    {"Camera.set_rect",
     "UnityEngine.Camera::set_rect_Injected", nullptr,
     "UnityEngine.Camera::set_rect_Injected", nullptr,
     true, false, false},
    {"Camera.get_fieldOfView",
     "UnityEngine.Camera::get_fieldOfView", nullptr,
     "UnityEngine.Camera::get_fieldOfView_Injected", nullptr,
     true, false, false},
    {"Camera.set_fieldOfView",
     "UnityEngine.Camera::set_fieldOfView", nullptr,
     "UnityEngine.Camera::set_fieldOfView_Injected", nullptr,
     true, false, false},
    {"Camera.get_nearClipPlane",
     "UnityEngine.Camera::get_nearClipPlane", nullptr,
     "UnityEngine.Camera::get_nearClipPlane_Injected", nullptr,
     true, false, false},
    {"Camera.get_farClipPlane",
     "UnityEngine.Camera::get_farClipPlane", nullptr,
     "UnityEngine.Camera::get_farClipPlane_Injected", nullptr,
     true, false, false},
    {"Camera.get_cullingMask",
     "UnityEngine.Camera::get_cullingMask", nullptr,
     "UnityEngine.Camera::get_cullingMask_Injected", nullptr,
     true, false, false},
    {"Camera.set_cullingMask",
     "UnityEngine.Camera::set_cullingMask", nullptr,
     "UnityEngine.Camera::set_cullingMask_Injected", nullptr,
     true, false, false},
    {"Camera.Render",
     "UnityEngine.Camera::Render", nullptr,
     "UnityEngine.Camera::Render_Injected", nullptr,
     true, false, false},
    {"Transform.get_position",
     "UnityEngine.Transform::get_position_Injected", nullptr,
     "UnityEngine.Transform::get_position_Injected", nullptr,
     true, false, false},
    {"Transform.set_position",
     "UnityEngine.Transform::set_position_Injected", nullptr,
     "UnityEngine.Transform::set_position_Injected", nullptr,
     true, false, false},
    {"Transform.get_rotation",
     "UnityEngine.Transform::get_rotation_Injected", nullptr,
     "UnityEngine.Transform::get_rotation_Injected", nullptr,
     true, false, false},
    {"Transform.set_rotation",
     "UnityEngine.Transform::set_rotation_Injected", nullptr,
     "UnityEngine.Transform::set_rotation_Injected", nullptr,
     true, false, false},
    {"Transform.get_localPosition",
     "UnityEngine.Transform::get_localPosition_Injected", nullptr,
     "UnityEngine.Transform::get_localPosition_Injected", nullptr,
     true, false, false},
    {"Transform.set_localPosition",
     "UnityEngine.Transform::set_localPosition_Injected", nullptr,
     "UnityEngine.Transform::set_localPosition_Injected", nullptr,
     true, false, false},
    {"Transform.get_localRotation",
     "UnityEngine.Transform::get_localRotation_Injected", nullptr,
     "UnityEngine.Transform::get_localRotation_Injected", nullptr,
     true, false, false},
    {"Transform.set_localRotation",
     "UnityEngine.Transform::set_localRotation_Injected", nullptr,
     "UnityEngine.Transform::set_localRotation_Injected", nullptr,
     true, false, false},
    {"RenderTexture.Create",
     "UnityEngine.RenderTexture::Create", nullptr,
     "UnityEngine.RenderTexture::Create_Injected", nullptr,
     true, false, false},
    {"RenderTexture.Release",
     "UnityEngine.RenderTexture::Release", nullptr,
     "UnityEngine.RenderTexture::Release_Injected", nullptr,
     true, false, false},
    {"RenderTexture.IsCreated",
     "UnityEngine.RenderTexture::IsCreated", nullptr,
     "UnityEngine.RenderTexture::IsCreated_Injected", nullptr,
     true, false, false},
    {"Texture.GetNativeTexturePtr",
     "UnityEngine.Texture::GetNativeTexturePtr", "UnityEngine.RenderTexture::GetNativeTexturePtr",
     "UnityEngine.Texture::GetNativeTexturePtr_Injected", "UnityEngine.RenderTexture::GetNativeTexturePtr_Injected",
     true, false, false},
    {"Texture.get_width",
     "UnityEngine.RenderTexture::get_width", "UnityEngine.Texture::GetDataWidth",
     "UnityEngine.RenderTexture::get_width_Injected", "UnityEngine.Texture::GetDataWidth_Injected",
     true, false, false},
    {"Texture.get_height",
     "UnityEngine.RenderTexture::get_height", "UnityEngine.Texture::GetDataHeight",
     "UnityEngine.RenderTexture::get_height_Injected", "UnityEngine.Texture::GetDataHeight_Injected",
     true, false, false},
};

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
        case Il2CppSymComponentGetTransform: return fallbacks_.componentGetTransform != nullptr;
        case Il2CppSymComponentGetGameObject: return fallbacks_.componentGetGameObject != nullptr;
        case Il2CppSymBehaviourGetEnabled: return fallbacks_.behaviourGetEnabled != nullptr;
        case Il2CppSymBehaviourSetEnabled: return fallbacks_.behaviourSetEnabled != nullptr;
        case Il2CppSymBehaviourGetIsActiveAndEnabled: return fallbacks_.behaviourGetIsActiveAndEnabled != nullptr;
        case Il2CppSymCameraGetMain: return fallbacks_.cameraGetMain != nullptr;
        case Il2CppSymCameraGetTargetTexture: return fallbacks_.cameraGetTargetTexture != nullptr;
        case Il2CppSymCameraSetTargetTexture: return fallbacks_.cameraSetTargetTexture != nullptr;
        case Il2CppSymCameraGetProjectionMatrix: return fallbacks_.cameraGetProjectionMatrix != nullptr;
        case Il2CppSymCameraSetProjectionMatrix: return fallbacks_.cameraSetProjectionMatrix != nullptr;
        case Il2CppSymCameraResetProjectionMatrix: return fallbacks_.cameraResetProjectionMatrix != nullptr;
        case Il2CppSymCameraGetWorldToCameraMatrix: return fallbacks_.cameraGetWorldToCameraMatrix != nullptr;
        case Il2CppSymCameraSetWorldToCameraMatrix: return fallbacks_.cameraSetWorldToCameraMatrix != nullptr;
        case Il2CppSymCameraResetWorldToCameraMatrix: return fallbacks_.cameraResetWorldToCameraMatrix != nullptr;
        case Il2CppSymCameraGetCullingMatrix: return fallbacks_.cameraGetCullingMatrix != nullptr;
        case Il2CppSymCameraSetCullingMatrix: return fallbacks_.cameraSetCullingMatrix != nullptr;
        case Il2CppSymCameraResetCullingMatrix: return fallbacks_.cameraResetCullingMatrix != nullptr;
        case Il2CppSymCameraGetRect: return fallbacks_.cameraGetRect != nullptr;
        case Il2CppSymCameraSetRect: return fallbacks_.cameraSetRect != nullptr;
        case Il2CppSymCameraGetFieldOfView: return fallbacks_.cameraGetFieldOfView != nullptr;
        case Il2CppSymCameraSetFieldOfView: return fallbacks_.cameraSetFieldOfView != nullptr;
        case Il2CppSymCameraGetNearClipPlane: return fallbacks_.cameraGetNearClipPlane != nullptr;
        case Il2CppSymCameraGetFarClipPlane: return fallbacks_.cameraGetFarClipPlane != nullptr;
        case Il2CppSymCameraGetCullingMask: return fallbacks_.cameraGetCullingMask != nullptr;
        case Il2CppSymCameraSetCullingMask: return fallbacks_.cameraSetCullingMask != nullptr;
        case Il2CppSymCameraRender: return fallbacks_.cameraRender != nullptr;
        case Il2CppSymTransformGetPosition: return fallbacks_.transformGetPosition != nullptr;
        case Il2CppSymTransformSetPosition: return fallbacks_.transformSetPosition != nullptr;
        case Il2CppSymTransformGetRotation: return fallbacks_.transformGetRotation != nullptr;
        case Il2CppSymTransformSetRotation: return fallbacks_.transformSetRotation != nullptr;
        case Il2CppSymTransformGetLocalPosition: return fallbacks_.transformGetLocalPosition != nullptr;
        case Il2CppSymTransformSetLocalPosition: return fallbacks_.transformSetLocalPosition != nullptr;
        case Il2CppSymTransformGetLocalRotation: return fallbacks_.transformGetLocalRotation != nullptr;
        case Il2CppSymTransformSetLocalRotation: return fallbacks_.transformSetLocalRotation != nullptr;
        case Il2CppSymRenderTextureCreate: return fallbacks_.renderTextureCreate != nullptr;
        case Il2CppSymRenderTextureRelease: return fallbacks_.renderTextureRelease != nullptr;
        case Il2CppSymRenderTextureIsCreated: return fallbacks_.renderTextureIsCreated != nullptr;
        case Il2CppSymTextureGetNativeTexturePtr: return fallbacks_.textureGetNativeTexturePtr != nullptr;
        case Il2CppSymTextureGetWidth: return fallbacks_.textureGetWidth != nullptr;
        case Il2CppSymTextureGetHeight: return fallbacks_.textureGetHeight != nullptr;
        default: return false;
    }
}

void Il2CppIcallBridge::ResolveSymbols() {
    for (uint32_t i = 0; i < Il2CppSymCount; ++i) {
        const auto id = static_cast<Il2CppSymbolId>(i);
        if (sources_[i] != Il2CppSourceMissing) continue;
        const auto& desc = kSymbols[i];

        if (abiTier_ == Il2CppAbiUnity2018To2023) {
            if (desc.icall2018Primary) {
                if (void* fn = exports_.resolveIcall(desc.icall2018Primary)) {
                    resolved_[i] = fn;
                    sources_[i] = Il2CppSourceDirectIcall;
                    continue;
                }
            }
            if (desc.icall2018Alternate) {
                if (void* fn = exports_.resolveIcall(desc.icall2018Alternate)) {
                    resolved_[i] = fn;
                    sources_[i] = Il2CppSourceAlternateIcall;
                    continue;
                }
            }
        } else if (abiTier_ == Il2CppAbiUnity6000Marshalled) {
            const bool canUnmarshall = (!desc.takesObjectSelf && !desc.takesObjectArg) ||
                                       exports_.unmarshallObject != nullptr;
            const bool canMarshal = !desc.returnsObject || exports_.marshalObject != nullptr;
            if (canUnmarshall && canMarshal) {
                if (desc.icall6000Primary) {
                    if (void* fn = exports_.resolveIcall(desc.icall6000Primary)) {
                        resolved_[i] = fn;
                        sources_[i] = Il2CppSourceMarshalledIcall;
                        continue;
                    }
                }
                if (desc.icall6000Alternate) {
                    if (void* fn = exports_.resolveIcall(desc.icall6000Alternate)) {
                        resolved_[i] = fn;
                        sources_[i] = Il2CppSourceMarshalledIcall;
                        continue;
                    }
                }
            }
        }

        if (HasFallback(id)) {
            sources_[i] = Il2CppSourceFallback;
        }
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

Il2CppStatus Il2CppIcallBridge::ComponentGetTransform(void* component, void** outTransform) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!component || !outTransform) return Il2CppInvalidArgument;
    *outTransform = nullptr;
    if (IsDirectSource(sources_[Il2CppSymComponentGetTransform])) {
        void* self = nullptr;
        if (const auto s = PrepareTargetSelf(component, &self); s != Il2CppOk) return s;
        using Fn = void* (__cdecl*)(void*);
        void* raw = reinterpret_cast<Fn>(resolved_[Il2CppSymComponentGetTransform])(self);
        return FinishReturnedObject(raw, outTransform);
    }
    if (sources_[Il2CppSymComponentGetTransform] == Il2CppSourceFallback) {
        return fallbacks_.componentGetTransform(fallbacks_.user, component, outTransform);
    }
    return Il2CppSymbolUnavailable;
}

Il2CppStatus Il2CppIcallBridge::ComponentGetGameObject(void* component, void** outGameObject) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!component || !outGameObject) return Il2CppInvalidArgument;
    *outGameObject = nullptr;
    if (IsDirectSource(sources_[Il2CppSymComponentGetGameObject])) {
        void* self = nullptr;
        if (const auto s = PrepareTargetSelf(component, &self); s != Il2CppOk) return s;
        using Fn = void* (__cdecl*)(void*);
        void* raw = reinterpret_cast<Fn>(resolved_[Il2CppSymComponentGetGameObject])(self);
        return FinishReturnedObject(raw, outGameObject);
    }
    if (sources_[Il2CppSymComponentGetGameObject] == Il2CppSourceFallback) {
        return fallbacks_.componentGetGameObject(fallbacks_.user, component, outGameObject);
    }
    return Il2CppSymbolUnavailable;
}

Il2CppStatus Il2CppIcallBridge::BehaviourGetEnabled(void* behaviour, uint8_t* outEnabled) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!behaviour || !outEnabled) return Il2CppInvalidArgument;
    if (IsDirectSource(sources_[Il2CppSymBehaviourGetEnabled])) {
        void* self = nullptr;
        if (const auto s = PrepareTargetSelf(behaviour, &self); s != Il2CppOk) return s;
        using Fn = uint8_t(__cdecl*)(void*);
        *outEnabled = reinterpret_cast<Fn>(resolved_[Il2CppSymBehaviourGetEnabled])(self) ? 1u : 0u;
        return Il2CppOk;
    }
    if (sources_[Il2CppSymBehaviourGetEnabled] == Il2CppSourceFallback) {
        return fallbacks_.behaviourGetEnabled(fallbacks_.user, behaviour, outEnabled);
    }
    return Il2CppSymbolUnavailable;
}

Il2CppStatus Il2CppIcallBridge::BehaviourSetEnabled(void* behaviour, uint8_t enabled) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!behaviour) return Il2CppInvalidArgument;
    const uint8_t norm = enabled ? 1u : 0u;
    if (IsDirectSource(sources_[Il2CppSymBehaviourSetEnabled])) {
        void* self = nullptr;
        if (const auto s = PrepareTargetSelf(behaviour, &self); s != Il2CppOk) return s;
        using Fn = void(__cdecl*)(void*, uint8_t);
        reinterpret_cast<Fn>(resolved_[Il2CppSymBehaviourSetEnabled])(self, norm);
        return Il2CppOk;
    }
    if (sources_[Il2CppSymBehaviourSetEnabled] == Il2CppSourceFallback) {
        return fallbacks_.behaviourSetEnabled(fallbacks_.user, behaviour, norm);
    }
    return Il2CppSymbolUnavailable;
}

Il2CppStatus Il2CppIcallBridge::BehaviourGetIsActiveAndEnabled(void* behaviour, uint8_t* outActive) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!behaviour || !outActive) return Il2CppInvalidArgument;
    if (IsDirectSource(sources_[Il2CppSymBehaviourGetIsActiveAndEnabled])) {
        void* self = nullptr;
        if (const auto s = PrepareTargetSelf(behaviour, &self); s != Il2CppOk) return s;
        using Fn = uint8_t(__cdecl*)(void*);
        *outActive = reinterpret_cast<Fn>(resolved_[Il2CppSymBehaviourGetIsActiveAndEnabled])(self) ? 1u : 0u;
        return Il2CppOk;
    }
    if (sources_[Il2CppSymBehaviourGetIsActiveAndEnabled] == Il2CppSourceFallback) {
        return fallbacks_.behaviourGetIsActiveAndEnabled(fallbacks_.user, behaviour, outActive);
    }
    return Il2CppSymbolUnavailable;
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
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!camera || !outTexture) return Il2CppInvalidArgument;
    *outTexture = nullptr;
    if (IsDirectSource(sources_[Il2CppSymCameraGetTargetTexture])) {
        void* self = nullptr;
        if (const auto s = PrepareTargetSelf(camera, &self); s != Il2CppOk) return s;
        using Fn = void* (__cdecl*)(void*);
        void* raw = reinterpret_cast<Fn>(resolved_[Il2CppSymCameraGetTargetTexture])(self);
        return FinishReturnedObject(raw, outTexture);
    }
    if (sources_[Il2CppSymCameraGetTargetTexture] == Il2CppSourceFallback) {
        return fallbacks_.cameraGetTargetTexture(fallbacks_.user, camera, outTexture);
    }
    return Il2CppSymbolUnavailable;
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
    if (IsDirectSource(sources_[Il2CppSymCameraGetProjectionMatrix])) {
        void* self = nullptr;
        if (const auto s = PrepareTargetSelf(camera, &self); s != Il2CppOk) return s;
        using Fn = void(__cdecl*)(void*, Il2CppMat4*);
        reinterpret_cast<Fn>(resolved_[Il2CppSymCameraGetProjectionMatrix])(self, outMatrix);
        return Il2CppOk;
    }
    if (sources_[Il2CppSymCameraGetProjectionMatrix] == Il2CppSourceFallback) {
        return fallbacks_.cameraGetProjectionMatrix(fallbacks_.user, camera, outMatrix);
    }
    return Il2CppSymbolUnavailable;
}

Il2CppStatus Il2CppIcallBridge::CameraSetProjectionMatrix(void* camera, const Il2CppMat4* matrix) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!camera || !matrix) return Il2CppInvalidArgument;
    if (!IsFiniteMat4(*matrix)) return Il2CppInvalidValue;
    if (IsDirectSource(sources_[Il2CppSymCameraSetProjectionMatrix])) {
        void* self = nullptr;
        if (const auto s = PrepareTargetSelf(camera, &self); s != Il2CppOk) return s;
        using Fn = void(__cdecl*)(void*, const Il2CppMat4*);
        reinterpret_cast<Fn>(resolved_[Il2CppSymCameraSetProjectionMatrix])(self, matrix);
        return Il2CppOk;
    }
    if (sources_[Il2CppSymCameraSetProjectionMatrix] == Il2CppSourceFallback) {
        return fallbacks_.cameraSetProjectionMatrix(fallbacks_.user, camera, matrix);
    }
    return Il2CppSymbolUnavailable;
}

Il2CppStatus Il2CppIcallBridge::CameraResetProjectionMatrix(void* camera) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!camera) return Il2CppInvalidArgument;
    if (IsDirectSource(sources_[Il2CppSymCameraResetProjectionMatrix])) {
        void* self = nullptr;
        if (const auto s = PrepareTargetSelf(camera, &self); s != Il2CppOk) return s;
        using Fn = void(__cdecl*)(void*);
        reinterpret_cast<Fn>(resolved_[Il2CppSymCameraResetProjectionMatrix])(self);
        return Il2CppOk;
    }
    if (sources_[Il2CppSymCameraResetProjectionMatrix] == Il2CppSourceFallback) {
        return fallbacks_.cameraResetProjectionMatrix(fallbacks_.user, camera);
    }
    return Il2CppSymbolUnavailable;
}

Il2CppStatus Il2CppIcallBridge::CameraGetWorldToCameraMatrix(void* camera, Il2CppMat4* outMatrix) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!camera || !outMatrix) return Il2CppInvalidArgument;
    if (IsDirectSource(sources_[Il2CppSymCameraGetWorldToCameraMatrix])) {
        void* self = nullptr;
        if (const auto s = PrepareTargetSelf(camera, &self); s != Il2CppOk) return s;
        using Fn = void(__cdecl*)(void*, Il2CppMat4*);
        reinterpret_cast<Fn>(resolved_[Il2CppSymCameraGetWorldToCameraMatrix])(self, outMatrix);
        return Il2CppOk;
    }
    if (sources_[Il2CppSymCameraGetWorldToCameraMatrix] == Il2CppSourceFallback) {
        return fallbacks_.cameraGetWorldToCameraMatrix(fallbacks_.user, camera, outMatrix);
    }
    return Il2CppSymbolUnavailable;
}

Il2CppStatus Il2CppIcallBridge::CameraSetWorldToCameraMatrix(void* camera, const Il2CppMat4* matrix) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!camera || !matrix) return Il2CppInvalidArgument;
    if (!IsFiniteMat4(*matrix)) return Il2CppInvalidValue;
    if (IsDirectSource(sources_[Il2CppSymCameraSetWorldToCameraMatrix])) {
        void* self = nullptr;
        if (const auto s = PrepareTargetSelf(camera, &self); s != Il2CppOk) return s;
        using Fn = void(__cdecl*)(void*, const Il2CppMat4*);
        reinterpret_cast<Fn>(resolved_[Il2CppSymCameraSetWorldToCameraMatrix])(self, matrix);
        return Il2CppOk;
    }
    if (sources_[Il2CppSymCameraSetWorldToCameraMatrix] == Il2CppSourceFallback) {
        return fallbacks_.cameraSetWorldToCameraMatrix(fallbacks_.user, camera, matrix);
    }
    return Il2CppSymbolUnavailable;
}

Il2CppStatus Il2CppIcallBridge::CameraResetWorldToCameraMatrix(void* camera) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!camera) return Il2CppInvalidArgument;
    if (IsDirectSource(sources_[Il2CppSymCameraResetWorldToCameraMatrix])) {
        void* self = nullptr;
        if (const auto s = PrepareTargetSelf(camera, &self); s != Il2CppOk) return s;
        using Fn = void(__cdecl*)(void*);
        reinterpret_cast<Fn>(resolved_[Il2CppSymCameraResetWorldToCameraMatrix])(self);
        return Il2CppOk;
    }
    if (sources_[Il2CppSymCameraResetWorldToCameraMatrix] == Il2CppSourceFallback) {
        return fallbacks_.cameraResetWorldToCameraMatrix(fallbacks_.user, camera);
    }
    return Il2CppSymbolUnavailable;
}

Il2CppStatus Il2CppIcallBridge::CameraGetCullingMatrix(void* camera, Il2CppMat4* outMatrix) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!camera || !outMatrix) return Il2CppInvalidArgument;
    if (IsDirectSource(sources_[Il2CppSymCameraGetCullingMatrix])) {
        void* self = nullptr;
        if (const auto s = PrepareTargetSelf(camera, &self); s != Il2CppOk) return s;
        using Fn = void(__cdecl*)(void*, Il2CppMat4*);
        reinterpret_cast<Fn>(resolved_[Il2CppSymCameraGetCullingMatrix])(self, outMatrix);
        return Il2CppOk;
    }
    if (sources_[Il2CppSymCameraGetCullingMatrix] == Il2CppSourceFallback) {
        return fallbacks_.cameraGetCullingMatrix(fallbacks_.user, camera, outMatrix);
    }
    return Il2CppSymbolUnavailable;
}

Il2CppStatus Il2CppIcallBridge::CameraSetCullingMatrix(void* camera, const Il2CppMat4* matrix) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!camera || !matrix) return Il2CppInvalidArgument;
    if (!IsFiniteMat4(*matrix)) return Il2CppInvalidValue;
    if (IsDirectSource(sources_[Il2CppSymCameraSetCullingMatrix])) {
        void* self = nullptr;
        if (const auto s = PrepareTargetSelf(camera, &self); s != Il2CppOk) return s;
        using Fn = void(__cdecl*)(void*, const Il2CppMat4*);
        reinterpret_cast<Fn>(resolved_[Il2CppSymCameraSetCullingMatrix])(self, matrix);
        return Il2CppOk;
    }
    if (sources_[Il2CppSymCameraSetCullingMatrix] == Il2CppSourceFallback) {
        return fallbacks_.cameraSetCullingMatrix(fallbacks_.user, camera, matrix);
    }
    return Il2CppSymbolUnavailable;
}

Il2CppStatus Il2CppIcallBridge::CameraResetCullingMatrix(void* camera) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!camera) return Il2CppInvalidArgument;
    if (IsDirectSource(sources_[Il2CppSymCameraResetCullingMatrix])) {
        void* self = nullptr;
        if (const auto s = PrepareTargetSelf(camera, &self); s != Il2CppOk) return s;
        using Fn = void(__cdecl*)(void*);
        reinterpret_cast<Fn>(resolved_[Il2CppSymCameraResetCullingMatrix])(self);
        return Il2CppOk;
    }
    if (sources_[Il2CppSymCameraResetCullingMatrix] == Il2CppSourceFallback) {
        return fallbacks_.cameraResetCullingMatrix(fallbacks_.user, camera);
    }
    return Il2CppSymbolUnavailable;
}

Il2CppStatus Il2CppIcallBridge::CameraGetRect(void* camera, Il2CppRect* outRect) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!camera || !outRect) return Il2CppInvalidArgument;
    if (IsDirectSource(sources_[Il2CppSymCameraGetRect])) {
        void* self = nullptr;
        if (const auto s = PrepareTargetSelf(camera, &self); s != Il2CppOk) return s;
        using Fn = void(__cdecl*)(void*, Il2CppRect*);
        reinterpret_cast<Fn>(resolved_[Il2CppSymCameraGetRect])(self, outRect);
        return Il2CppOk;
    }
    if (sources_[Il2CppSymCameraGetRect] == Il2CppSourceFallback) {
        return fallbacks_.cameraGetRect(fallbacks_.user, camera, outRect);
    }
    return Il2CppSymbolUnavailable;
}

Il2CppStatus Il2CppIcallBridge::CameraSetRect(void* camera, const Il2CppRect* rect) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!camera || !rect) return Il2CppInvalidArgument;
    if (!IsValidRect(*rect)) return Il2CppInvalidValue;
    if (IsDirectSource(sources_[Il2CppSymCameraSetRect])) {
        void* self = nullptr;
        if (const auto s = PrepareTargetSelf(camera, &self); s != Il2CppOk) return s;
        using Fn = void(__cdecl*)(void*, const Il2CppRect*);
        reinterpret_cast<Fn>(resolved_[Il2CppSymCameraSetRect])(self, rect);
        return Il2CppOk;
    }
    if (sources_[Il2CppSymCameraSetRect] == Il2CppSourceFallback) {
        return fallbacks_.cameraSetRect(fallbacks_.user, camera, rect);
    }
    return Il2CppSymbolUnavailable;
}

Il2CppStatus Il2CppIcallBridge::CameraGetFieldOfView(void* camera, float* outFov) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!camera || !outFov) return Il2CppInvalidArgument;
    if (IsDirectSource(sources_[Il2CppSymCameraGetFieldOfView])) {
        void* self = nullptr;
        if (const auto s = PrepareTargetSelf(camera, &self); s != Il2CppOk) return s;
        using Fn = float(__cdecl*)(void*);
        *outFov = reinterpret_cast<Fn>(resolved_[Il2CppSymCameraGetFieldOfView])(self);
        return Il2CppOk;
    }
    if (sources_[Il2CppSymCameraGetFieldOfView] == Il2CppSourceFallback) {
        return fallbacks_.cameraGetFieldOfView(fallbacks_.user, camera, outFov);
    }
    return Il2CppSymbolUnavailable;
}

Il2CppStatus Il2CppIcallBridge::CameraSetFieldOfView(void* camera, float fov) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!camera) return Il2CppInvalidArgument;
    if (!IsValidFov(fov)) return Il2CppInvalidValue;
    if (IsDirectSource(sources_[Il2CppSymCameraSetFieldOfView])) {
        void* self = nullptr;
        if (const auto s = PrepareTargetSelf(camera, &self); s != Il2CppOk) return s;
        using Fn = void(__cdecl*)(void*, float);
        reinterpret_cast<Fn>(resolved_[Il2CppSymCameraSetFieldOfView])(self, fov);
        return Il2CppOk;
    }
    if (sources_[Il2CppSymCameraSetFieldOfView] == Il2CppSourceFallback) {
        return fallbacks_.cameraSetFieldOfView(fallbacks_.user, camera, fov);
    }
    return Il2CppSymbolUnavailable;
}

Il2CppStatus Il2CppIcallBridge::CameraGetNearClipPlane(void* camera, float* outNear) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!camera || !outNear) return Il2CppInvalidArgument;
    if (IsDirectSource(sources_[Il2CppSymCameraGetNearClipPlane])) {
        void* self = nullptr;
        if (const auto s = PrepareTargetSelf(camera, &self); s != Il2CppOk) return s;
        using Fn = float(__cdecl*)(void*);
        *outNear = reinterpret_cast<Fn>(resolved_[Il2CppSymCameraGetNearClipPlane])(self);
        return Il2CppOk;
    }
    if (sources_[Il2CppSymCameraGetNearClipPlane] == Il2CppSourceFallback) {
        return fallbacks_.cameraGetNearClipPlane(fallbacks_.user, camera, outNear);
    }
    return Il2CppSymbolUnavailable;
}

Il2CppStatus Il2CppIcallBridge::CameraGetFarClipPlane(void* camera, float* outFar) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!camera || !outFar) return Il2CppInvalidArgument;
    if (IsDirectSource(sources_[Il2CppSymCameraGetFarClipPlane])) {
        void* self = nullptr;
        if (const auto s = PrepareTargetSelf(camera, &self); s != Il2CppOk) return s;
        using Fn = float(__cdecl*)(void*);
        *outFar = reinterpret_cast<Fn>(resolved_[Il2CppSymCameraGetFarClipPlane])(self);
        return Il2CppOk;
    }
    if (sources_[Il2CppSymCameraGetFarClipPlane] == Il2CppSourceFallback) {
        return fallbacks_.cameraGetFarClipPlane(fallbacks_.user, camera, outFar);
    }
    return Il2CppSymbolUnavailable;
}

Il2CppStatus Il2CppIcallBridge::CameraGetCullingMask(void* camera, int32_t* outMask) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!camera || !outMask) return Il2CppInvalidArgument;
    if (IsDirectSource(sources_[Il2CppSymCameraGetCullingMask])) {
        void* self = nullptr;
        if (const auto s = PrepareTargetSelf(camera, &self); s != Il2CppOk) return s;
        using Fn = int32_t(__cdecl*)(void*);
        *outMask = reinterpret_cast<Fn>(resolved_[Il2CppSymCameraGetCullingMask])(self);
        return Il2CppOk;
    }
    if (sources_[Il2CppSymCameraGetCullingMask] == Il2CppSourceFallback) {
        return fallbacks_.cameraGetCullingMask(fallbacks_.user, camera, outMask);
    }
    return Il2CppSymbolUnavailable;
}

Il2CppStatus Il2CppIcallBridge::CameraSetCullingMask(void* camera, int32_t mask) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!camera) return Il2CppInvalidArgument;
    if (IsDirectSource(sources_[Il2CppSymCameraSetCullingMask])) {
        void* self = nullptr;
        if (const auto s = PrepareTargetSelf(camera, &self); s != Il2CppOk) return s;
        using Fn = void(__cdecl*)(void*, int32_t);
        reinterpret_cast<Fn>(resolved_[Il2CppSymCameraSetCullingMask])(self, mask);
        return Il2CppOk;
    }
    if (sources_[Il2CppSymCameraSetCullingMask] == Il2CppSourceFallback) {
        return fallbacks_.cameraSetCullingMask(fallbacks_.user, camera, mask);
    }
    return Il2CppSymbolUnavailable;
}

Il2CppStatus Il2CppIcallBridge::CameraRender(void* camera) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!camera) return Il2CppInvalidArgument;
    if (IsDirectSource(sources_[Il2CppSymCameraRender])) {
        void* self = nullptr;
        if (const auto s = PrepareTargetSelf(camera, &self); s != Il2CppOk) return s;
        using Fn = void(__cdecl*)(void*);
        reinterpret_cast<Fn>(resolved_[Il2CppSymCameraRender])(self);
        return Il2CppOk;
    }
    if (sources_[Il2CppSymCameraRender] == Il2CppSourceFallback) {
        return fallbacks_.cameraRender(fallbacks_.user, camera);
    }
    return Il2CppSymbolUnavailable;
}

Il2CppStatus Il2CppIcallBridge::TransformGetPosition(void* transform, Il2CppVec3* outPosition) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!transform || !outPosition) return Il2CppInvalidArgument;
    if (IsDirectSource(sources_[Il2CppSymTransformGetPosition])) {
        void* self = nullptr;
        if (const auto s = PrepareTargetSelf(transform, &self); s != Il2CppOk) return s;
        using Fn = void(__cdecl*)(void*, Il2CppVec3*);
        reinterpret_cast<Fn>(resolved_[Il2CppSymTransformGetPosition])(self, outPosition);
        return Il2CppOk;
    }
    if (sources_[Il2CppSymTransformGetPosition] == Il2CppSourceFallback) {
        return fallbacks_.transformGetPosition(fallbacks_.user, transform, outPosition);
    }
    return Il2CppSymbolUnavailable;
}

Il2CppStatus Il2CppIcallBridge::TransformSetPosition(void* transform, const Il2CppVec3* position) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!transform || !position) return Il2CppInvalidArgument;
    if (!IsFiniteVec3(*position)) return Il2CppInvalidValue;
    if (IsDirectSource(sources_[Il2CppSymTransformSetPosition])) {
        void* self = nullptr;
        if (const auto s = PrepareTargetSelf(transform, &self); s != Il2CppOk) return s;
        using Fn = void(__cdecl*)(void*, const Il2CppVec3*);
        reinterpret_cast<Fn>(resolved_[Il2CppSymTransformSetPosition])(self, position);
        return Il2CppOk;
    }
    if (sources_[Il2CppSymTransformSetPosition] == Il2CppSourceFallback) {
        return fallbacks_.transformSetPosition(fallbacks_.user, transform, position);
    }
    return Il2CppSymbolUnavailable;
}

Il2CppStatus Il2CppIcallBridge::TransformGetRotation(void* transform, Il2CppQuat* outRotation) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!transform || !outRotation) return Il2CppInvalidArgument;
    if (IsDirectSource(sources_[Il2CppSymTransformGetRotation])) {
        void* self = nullptr;
        if (const auto s = PrepareTargetSelf(transform, &self); s != Il2CppOk) return s;
        using Fn = void(__cdecl*)(void*, Il2CppQuat*);
        reinterpret_cast<Fn>(resolved_[Il2CppSymTransformGetRotation])(self, outRotation);
        return Il2CppOk;
    }
    if (sources_[Il2CppSymTransformGetRotation] == Il2CppSourceFallback) {
        return fallbacks_.transformGetRotation(fallbacks_.user, transform, outRotation);
    }
    return Il2CppSymbolUnavailable;
}

Il2CppStatus Il2CppIcallBridge::TransformSetRotation(void* transform, const Il2CppQuat* rotation) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!transform || !rotation) return Il2CppInvalidArgument;
    if (!IsValidUnitQuat(*rotation)) return Il2CppInvalidValue;
    if (IsDirectSource(sources_[Il2CppSymTransformSetRotation])) {
        void* self = nullptr;
        if (const auto s = PrepareTargetSelf(transform, &self); s != Il2CppOk) return s;
        using Fn = void(__cdecl*)(void*, const Il2CppQuat*);
        reinterpret_cast<Fn>(resolved_[Il2CppSymTransformSetRotation])(self, rotation);
        return Il2CppOk;
    }
    if (sources_[Il2CppSymTransformSetRotation] == Il2CppSourceFallback) {
        return fallbacks_.transformSetRotation(fallbacks_.user, transform, rotation);
    }
    return Il2CppSymbolUnavailable;
}

Il2CppStatus Il2CppIcallBridge::TransformGetLocalPosition(void* transform, Il2CppVec3* outPosition) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!transform || !outPosition) return Il2CppInvalidArgument;
    if (IsDirectSource(sources_[Il2CppSymTransformGetLocalPosition])) {
        void* self = nullptr;
        if (const auto s = PrepareTargetSelf(transform, &self); s != Il2CppOk) return s;
        using Fn = void(__cdecl*)(void*, Il2CppVec3*);
        reinterpret_cast<Fn>(resolved_[Il2CppSymTransformGetLocalPosition])(self, outPosition);
        return Il2CppOk;
    }
    if (sources_[Il2CppSymTransformGetLocalPosition] == Il2CppSourceFallback) {
        return fallbacks_.transformGetLocalPosition(fallbacks_.user, transform, outPosition);
    }
    return Il2CppSymbolUnavailable;
}

Il2CppStatus Il2CppIcallBridge::TransformSetLocalPosition(void* transform, const Il2CppVec3* position) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!transform || !position) return Il2CppInvalidArgument;
    if (!IsFiniteVec3(*position)) return Il2CppInvalidValue;
    if (IsDirectSource(sources_[Il2CppSymTransformSetLocalPosition])) {
        void* self = nullptr;
        if (const auto s = PrepareTargetSelf(transform, &self); s != Il2CppOk) return s;
        using Fn = void(__cdecl*)(void*, const Il2CppVec3*);
        reinterpret_cast<Fn>(resolved_[Il2CppSymTransformSetLocalPosition])(self, position);
        return Il2CppOk;
    }
    if (sources_[Il2CppSymTransformSetLocalPosition] == Il2CppSourceFallback) {
        return fallbacks_.transformSetLocalPosition(fallbacks_.user, transform, position);
    }
    return Il2CppSymbolUnavailable;
}

Il2CppStatus Il2CppIcallBridge::TransformGetLocalRotation(void* transform, Il2CppQuat* outRotation) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!transform || !outRotation) return Il2CppInvalidArgument;
    if (IsDirectSource(sources_[Il2CppSymTransformGetLocalRotation])) {
        void* self = nullptr;
        if (const auto s = PrepareTargetSelf(transform, &self); s != Il2CppOk) return s;
        using Fn = void(__cdecl*)(void*, Il2CppQuat*);
        reinterpret_cast<Fn>(resolved_[Il2CppSymTransformGetLocalRotation])(self, outRotation);
        return Il2CppOk;
    }
    if (sources_[Il2CppSymTransformGetLocalRotation] == Il2CppSourceFallback) {
        return fallbacks_.transformGetLocalRotation(fallbacks_.user, transform, outRotation);
    }
    return Il2CppSymbolUnavailable;
}

Il2CppStatus Il2CppIcallBridge::TransformSetLocalRotation(void* transform, const Il2CppQuat* rotation) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!transform || !rotation) return Il2CppInvalidArgument;
    if (!IsValidUnitQuat(*rotation)) return Il2CppInvalidValue;
    if (IsDirectSource(sources_[Il2CppSymTransformSetLocalRotation])) {
        void* self = nullptr;
        if (const auto s = PrepareTargetSelf(transform, &self); s != Il2CppOk) return s;
        using Fn = void(__cdecl*)(void*, const Il2CppQuat*);
        reinterpret_cast<Fn>(resolved_[Il2CppSymTransformSetLocalRotation])(self, rotation);
        return Il2CppOk;
    }
    if (sources_[Il2CppSymTransformSetLocalRotation] == Il2CppSourceFallback) {
        return fallbacks_.transformSetLocalRotation(fallbacks_.user, transform, rotation);
    }
    return Il2CppSymbolUnavailable;
}

Il2CppStatus Il2CppIcallBridge::RenderTextureCreate(void* renderTexture, uint8_t* outCreated) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!renderTexture || !outCreated) return Il2CppInvalidArgument;
    if (IsDirectSource(sources_[Il2CppSymRenderTextureCreate])) {
        void* self = nullptr;
        if (const auto s = PrepareTargetSelf(renderTexture, &self); s != Il2CppOk) return s;
        using Fn = uint8_t(__cdecl*)(void*);
        *outCreated = reinterpret_cast<Fn>(resolved_[Il2CppSymRenderTextureCreate])(self) ? 1u : 0u;
        return Il2CppOk;
    }
    if (sources_[Il2CppSymRenderTextureCreate] == Il2CppSourceFallback) {
        return fallbacks_.renderTextureCreate(fallbacks_.user, renderTexture, outCreated);
    }
    return Il2CppSymbolUnavailable;
}

Il2CppStatus Il2CppIcallBridge::RenderTextureRelease(void* renderTexture) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!renderTexture) return Il2CppInvalidArgument;
    if (IsDirectSource(sources_[Il2CppSymRenderTextureRelease])) {
        void* self = nullptr;
        if (const auto s = PrepareTargetSelf(renderTexture, &self); s != Il2CppOk) return s;
        using Fn = void(__cdecl*)(void*);
        reinterpret_cast<Fn>(resolved_[Il2CppSymRenderTextureRelease])(self);
        return Il2CppOk;
    }
    if (sources_[Il2CppSymRenderTextureRelease] == Il2CppSourceFallback) {
        return fallbacks_.renderTextureRelease(fallbacks_.user, renderTexture);
    }
    return Il2CppSymbolUnavailable;
}

Il2CppStatus Il2CppIcallBridge::RenderTextureIsCreated(void* renderTexture, uint8_t* outCreated) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!renderTexture || !outCreated) return Il2CppInvalidArgument;
    if (IsDirectSource(sources_[Il2CppSymRenderTextureIsCreated])) {
        void* self = nullptr;
        if (const auto s = PrepareTargetSelf(renderTexture, &self); s != Il2CppOk) return s;
        using Fn = uint8_t(__cdecl*)(void*);
        *outCreated = reinterpret_cast<Fn>(resolved_[Il2CppSymRenderTextureIsCreated])(self) ? 1u : 0u;
        return Il2CppOk;
    }
    if (sources_[Il2CppSymRenderTextureIsCreated] == Il2CppSourceFallback) {
        return fallbacks_.renderTextureIsCreated(fallbacks_.user, renderTexture, outCreated);
    }
    return Il2CppSymbolUnavailable;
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
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!texture || !outWidth) return Il2CppInvalidArgument;
    if (IsDirectSource(sources_[Il2CppSymTextureGetWidth])) {
        void* self = nullptr;
        if (const auto s = PrepareTargetSelf(texture, &self); s != Il2CppOk) return s;
        using Fn = int32_t(__cdecl*)(void*);
        *outWidth = reinterpret_cast<Fn>(resolved_[Il2CppSymTextureGetWidth])(self);
        return Il2CppOk;
    }
    if (sources_[Il2CppSymTextureGetWidth] == Il2CppSourceFallback) {
        return fallbacks_.textureGetWidth(fallbacks_.user, texture, outWidth);
    }
    return Il2CppSymbolUnavailable;
}

Il2CppStatus Il2CppIcallBridge::TextureGetHeight(void* texture, int32_t* outHeight) const {
    if (const auto status = CheckActiveMainThread(); status != Il2CppOk) return status;
    if (!texture || !outHeight) return Il2CppInvalidArgument;
    if (IsDirectSource(sources_[Il2CppSymTextureGetHeight])) {
        void* self = nullptr;
        if (const auto s = PrepareTargetSelf(texture, &self); s != Il2CppOk) return s;
        using Fn = int32_t(__cdecl*)(void*);
        *outHeight = reinterpret_cast<Fn>(resolved_[Il2CppSymTextureGetHeight])(self);
        return Il2CppOk;
    }
    if (sources_[Il2CppSymTextureGetHeight] == Il2CppSourceFallback) {
        return fallbacks_.textureGetHeight(fallbacks_.user, texture, outHeight);
    }
    return Il2CppSymbolUnavailable;
}

} // namespace ugevr

#ifndef UGEVR_IL2CPP_ICALL_NO_GLOBAL_EXPORTS
namespace {

constexpr uint32_t kExclusiveBit = 0x80000000u;
constexpr uint32_t kActiveMask = 0x7FFFFFFFu;

std::mutex g_gate;
ugevr::Il2CppIcallBridge g_bridge;
// Bit 31: exclusive lifecycle mutation (Bind/Drain) active under g_gate.
// Bits 0..30: active InvokeGuarded call count (lock-free on steady-state hot path).
std::atomic<uint32_t> g_callState{0};

template <typename Fn>
Il2CppStatus InvokeGuarded(Fn&& fn) {
    uint32_t state = g_callState.load(std::memory_order_relaxed);
    for (;;) {
        if ((state & kExclusiveBit) != 0) {
            std::lock_guard<std::mutex> lock(g_gate);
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
    std::lock_guard<std::mutex> lock(g_gate);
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
    std::lock_guard<std::mutex> lock(g_gate);
    ExclusiveLifecycleGuard exclusive;
    if (!exclusive.acquired) return Il2CppBusy;
    return g_bridge.BindWithExports(*exports, unityVersionOverride, fallbacks);
}

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppDrain() {
    std::lock_guard<std::mutex> lock(g_gate);
    ExclusiveLifecycleGuard exclusive;
    if (!exclusive.acquired) return Il2CppBusy;
    return g_bridge.Drain();
}

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppReadDiagnostics(
    Il2CppBridgeDiagnostics* outDiagnostics,
    uint32_t size) {
    if (!outDiagnostics || size != sizeof(Il2CppBridgeDiagnostics)) return Il2CppAbiMismatch;
    std::lock_guard<std::mutex> lock(g_gate);
    return g_bridge.ReadDiagnostics(outDiagnostics);
}

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppComponentGetTransform(void* component, void** outTransform) {
    return InvokeGuarded([&](const ugevr::Il2CppIcallBridge& b) {
        return b.ComponentGetTransform(component, outTransform);
    });
}

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppComponentGetGameObject(void* component, void** outGameObject) {
    return InvokeGuarded([&](const ugevr::Il2CppIcallBridge& b) {
        return b.ComponentGetGameObject(component, outGameObject);
    });
}

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppBehaviourGetEnabled(void* behaviour, uint8_t* outEnabled) {
    return InvokeGuarded([&](const ugevr::Il2CppIcallBridge& b) {
        return b.BehaviourGetEnabled(behaviour, outEnabled);
    });
}

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppBehaviourSetEnabled(void* behaviour, uint8_t enabled) {
    return InvokeGuarded([&](const ugevr::Il2CppIcallBridge& b) {
        return b.BehaviourSetEnabled(behaviour, enabled);
    });
}

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppBehaviourGetIsActiveAndEnabled(void* behaviour, uint8_t* outActive) {
    return InvokeGuarded([&](const ugevr::Il2CppIcallBridge& b) {
        return b.BehaviourGetIsActiveAndEnabled(behaviour, outActive);
    });
}

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppCameraGetMain(void** outCamera) {
    return InvokeGuarded([&](const ugevr::Il2CppIcallBridge& b) {
        return b.CameraGetMain(outCamera);
    });
}

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppCameraGetTargetTexture(void* camera, void** outTexture) {
    return InvokeGuarded([&](const ugevr::Il2CppIcallBridge& b) {
        return b.CameraGetTargetTexture(camera, outTexture);
    });
}

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppCameraSetTargetTexture(void* camera, void* texture) {
    return InvokeGuarded([&](const ugevr::Il2CppIcallBridge& b) {
        return b.CameraSetTargetTexture(camera, texture);
    });
}

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppCameraGetProjectionMatrix(void* camera, Il2CppMat4* outMatrix) {
    return InvokeGuarded([&](const ugevr::Il2CppIcallBridge& b) {
        return b.CameraGetProjectionMatrix(camera, outMatrix);
    });
}

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppCameraSetProjectionMatrix(void* camera, const Il2CppMat4* matrix) {
    return InvokeGuarded([&](const ugevr::Il2CppIcallBridge& b) {
        return b.CameraSetProjectionMatrix(camera, matrix);
    });
}

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppCameraResetProjectionMatrix(void* camera) {
    return InvokeGuarded([&](const ugevr::Il2CppIcallBridge& b) {
        return b.CameraResetProjectionMatrix(camera);
    });
}

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppCameraGetWorldToCameraMatrix(void* camera, Il2CppMat4* outMatrix) {
    return InvokeGuarded([&](const ugevr::Il2CppIcallBridge& b) {
        return b.CameraGetWorldToCameraMatrix(camera, outMatrix);
    });
}

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppCameraSetWorldToCameraMatrix(void* camera, const Il2CppMat4* matrix) {
    return InvokeGuarded([&](const ugevr::Il2CppIcallBridge& b) {
        return b.CameraSetWorldToCameraMatrix(camera, matrix);
    });
}

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppCameraResetWorldToCameraMatrix(void* camera) {
    return InvokeGuarded([&](const ugevr::Il2CppIcallBridge& b) {
        return b.CameraResetWorldToCameraMatrix(camera);
    });
}

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppCameraGetCullingMatrix(void* camera, Il2CppMat4* outMatrix) {
    return InvokeGuarded([&](const ugevr::Il2CppIcallBridge& b) {
        return b.CameraGetCullingMatrix(camera, outMatrix);
    });
}

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppCameraSetCullingMatrix(void* camera, const Il2CppMat4* matrix) {
    return InvokeGuarded([&](const ugevr::Il2CppIcallBridge& b) {
        return b.CameraSetCullingMatrix(camera, matrix);
    });
}

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppCameraResetCullingMatrix(void* camera) {
    return InvokeGuarded([&](const ugevr::Il2CppIcallBridge& b) {
        return b.CameraResetCullingMatrix(camera);
    });
}

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppCameraGetRect(void* camera, Il2CppRect* outRect) {
    return InvokeGuarded([&](const ugevr::Il2CppIcallBridge& b) {
        return b.CameraGetRect(camera, outRect);
    });
}

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppCameraSetRect(void* camera, const Il2CppRect* rect) {
    return InvokeGuarded([&](const ugevr::Il2CppIcallBridge& b) {
        return b.CameraSetRect(camera, rect);
    });
}

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppCameraGetFieldOfView(void* camera, float* outFov) {
    return InvokeGuarded([&](const ugevr::Il2CppIcallBridge& b) {
        return b.CameraGetFieldOfView(camera, outFov);
    });
}

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppCameraSetFieldOfView(void* camera, float fov) {
    return InvokeGuarded([&](const ugevr::Il2CppIcallBridge& b) {
        return b.CameraSetFieldOfView(camera, fov);
    });
}

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppCameraGetNearClipPlane(void* camera, float* outNear) {
    return InvokeGuarded([&](const ugevr::Il2CppIcallBridge& b) {
        return b.CameraGetNearClipPlane(camera, outNear);
    });
}

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppCameraGetFarClipPlane(void* camera, float* outFar) {
    return InvokeGuarded([&](const ugevr::Il2CppIcallBridge& b) {
        return b.CameraGetFarClipPlane(camera, outFar);
    });
}

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppCameraGetCullingMask(void* camera, int32_t* outMask) {
    return InvokeGuarded([&](const ugevr::Il2CppIcallBridge& b) {
        return b.CameraGetCullingMask(camera, outMask);
    });
}

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppCameraSetCullingMask(void* camera, int32_t mask) {
    return InvokeGuarded([&](const ugevr::Il2CppIcallBridge& b) {
        return b.CameraSetCullingMask(camera, mask);
    });
}

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppCameraRender(void* camera) {
    return InvokeGuarded([&](const ugevr::Il2CppIcallBridge& b) {
        return b.CameraRender(camera);
    });
}

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppTransformGetPosition(void* transform, Il2CppVec3* outPosition) {
    return InvokeGuarded([&](const ugevr::Il2CppIcallBridge& b) {
        return b.TransformGetPosition(transform, outPosition);
    });
}

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppTransformSetPosition(void* transform, const Il2CppVec3* position) {
    return InvokeGuarded([&](const ugevr::Il2CppIcallBridge& b) {
        return b.TransformSetPosition(transform, position);
    });
}

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppTransformGetRotation(void* transform, Il2CppQuat* outRotation) {
    return InvokeGuarded([&](const ugevr::Il2CppIcallBridge& b) {
        return b.TransformGetRotation(transform, outRotation);
    });
}

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppTransformSetRotation(void* transform, const Il2CppQuat* rotation) {
    return InvokeGuarded([&](const ugevr::Il2CppIcallBridge& b) {
        return b.TransformSetRotation(transform, rotation);
    });
}

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppTransformGetLocalPosition(void* transform, Il2CppVec3* outPosition) {
    return InvokeGuarded([&](const ugevr::Il2CppIcallBridge& b) {
        return b.TransformGetLocalPosition(transform, outPosition);
    });
}

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppTransformSetLocalPosition(void* transform, const Il2CppVec3* position) {
    return InvokeGuarded([&](const ugevr::Il2CppIcallBridge& b) {
        return b.TransformSetLocalPosition(transform, position);
    });
}

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppTransformGetLocalRotation(void* transform, Il2CppQuat* outRotation) {
    return InvokeGuarded([&](const ugevr::Il2CppIcallBridge& b) {
        return b.TransformGetLocalRotation(transform, outRotation);
    });
}

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppTransformSetLocalRotation(void* transform, const Il2CppQuat* rotation) {
    return InvokeGuarded([&](const ugevr::Il2CppIcallBridge& b) {
        return b.TransformSetLocalRotation(transform, rotation);
    });
}

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppRenderTextureCreate(void* renderTexture, uint8_t* outCreated) {
    return InvokeGuarded([&](const ugevr::Il2CppIcallBridge& b) {
        return b.RenderTextureCreate(renderTexture, outCreated);
    });
}

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppRenderTextureRelease(void* renderTexture) {
    return InvokeGuarded([&](const ugevr::Il2CppIcallBridge& b) {
        return b.RenderTextureRelease(renderTexture);
    });
}

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppRenderTextureIsCreated(void* renderTexture, uint8_t* outCreated) {
    return InvokeGuarded([&](const ugevr::Il2CppIcallBridge& b) {
        return b.RenderTextureIsCreated(renderTexture, outCreated);
    });
}

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppTextureGetNativeTexturePtr(void* texture, void** outPtr) {
    return InvokeGuarded([&](const ugevr::Il2CppIcallBridge& b) {
        return b.TextureGetNativeTexturePtr(texture, outPtr);
    });
}

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppTextureGetWidth(void* texture, int32_t* outWidth) {
    return InvokeGuarded([&](const ugevr::Il2CppIcallBridge& b) {
        return b.TextureGetWidth(texture, outWidth);
    });
}

UGEVR_IL2CPP_API Il2CppStatus __cdecl UgevrIl2CppTextureGetHeight(void* texture, int32_t* outHeight) {
    return InvokeGuarded([&](const ugevr::Il2CppIcallBridge& b) {
        return b.TextureGetHeight(texture, outHeight);
    });
}
#endif // UGEVR_IL2CPP_ICALL_NO_GLOBAL_EXPORTS
