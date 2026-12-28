// Combined Mock IL2CPP GameAssembly DLL for offline stereo host, ABI and managed session tests.
// Supports Unity 2018-2023 direct and Unity 6000 _Injected marshalled ABIs across
// RuntimeApi + RenderTextureBridge + EyeTexturePool + CameraDiscovery + TransformHierarchy + IcallBridge.
#include "MockIl2CppStereoFlags.h"
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <cstring>

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <Windows.h>

#define MOCK_EXPORT extern "C" __declspec(dllexport)

namespace {

struct MockVec3 { float x, y, z; };
struct MockQuat { float x, y, z, w; };
struct MockMat4 { float m[16]; };

struct MockClass {
    const char* ns;
    const char* name;
    MockClass* parent;
};

struct MockField {
    const char* name;
    size_t offset;
};

struct MockImage { const char* name; };
struct MockAssembly { MockImage* image; };
struct MockDomain { int id; };

struct MockIl2CppString {
    void* klass;
    void* monitor;
    int32_t length;
    wchar_t chars[64];
};

struct MockManagedObject {
    MockClass* klass;
    void* monitor;
    void* cachedPtr; // offset 16 == Il2CppRuntimeApi::kMinCachedPtrOffset
};
static_assert(offsetof(MockManagedObject, cachedPtr) == 16u, "m_CachedPtr must be at offset 16");

struct MockCameraArray {
    void* klass;
    void* monitor;
    void* bounds;
    uintptr_t maxLength;
    MockManagedObject* items[16];
};
static_assert(offsetof(MockCameraArray, items) == 0x20u, "Array data offset must be 0x20");

struct MockNativeTransform {
    MockManagedObject* managedSelf;
    MockNativeTransform* parent;
    MockVec3 pos;
    MockQuat rot;
    MockVec3 localPos;
    MockQuat localRot;
    MockVec3 scale;
    int32_t childCount;
    uint8_t active;
    MockIl2CppString nameStr;
};

struct MockNativeRenderTexture {
    MockManagedObject* managedSelf;
    int32_t width;
    int32_t height;
    int32_t graphicsFormat;
    int32_t legacyFormat;
    int32_t depthStencilFormat;
    int32_t depthBits;
    int32_t antiAliasing;
    uint8_t srgb;
    uint8_t created;
    uint8_t alive;
    void* gpuColorPtr;
    void* gpuDepthPtr;
};

struct MockNativeCamera {
    MockManagedObject* managedSelf;
    MockNativeTransform* transform;
    void* targetTexture; // managed wrapper
    float depth;
    float fov;
    float nearClip;
    float farClip;
    int32_t clearFlags;
    int32_t cullingMask;
    uint8_t activeAndEnabled;
    uint8_t orthographic;
    uint8_t explicitView;
    uint8_t explicitProj;
    MockMat4 viewMatrix;
    MockMat4 projMatrix;
    MockIl2CppString nameStr;
    uint32_t renderCalls;
    void* lastLeftTarget;
    void* lastRightTarget;
};

using namespace stereo_mock;

MockDomain g_domain{1};
MockImage g_coreImage{"UnityEngine.CoreModule.dll"};
MockAssembly g_coreAssembly{&g_coreImage};
const MockAssembly* g_assemblies[] = {&g_coreAssembly};

MockClass g_systemObjectClass{"System", "Object", nullptr};
MockClass g_unityObjectClass{"UnityEngine", "Object", &g_systemObjectClass};
MockClass g_scriptableObjectClass{"UnityEngine", "ScriptableObject", &g_unityObjectClass};
MockClass g_componentClass{"UnityEngine", "Component", &g_unityObjectClass};
MockClass g_behaviourClass{"UnityEngine", "Behaviour", &g_componentClass};
MockClass g_cameraClass{"UnityEngine", "Camera", &g_behaviourClass};
MockClass g_transformClass{"UnityEngine", "Transform", &g_componentClass};
MockClass g_textureClass{"UnityEngine", "Texture", &g_unityObjectClass};
MockClass g_renderTextureClass{"UnityEngine", "RenderTexture", &g_textureClass};
MockClass g_rpAssetBaseClass{"UnityEngine.Rendering", "RenderPipelineAsset", &g_scriptableObjectClass};
MockClass g_rpBaseClass{"UnityEngine.Rendering", "RenderPipeline", &g_systemObjectClass};
MockClass g_urpAssetClass{"UnityEngine.Rendering.Universal", "UniversalRenderPipelineAsset", &g_rpAssetBaseClass};
MockClass g_hdrpAssetClass{"UnityEngine.Rendering.HighDefinition", "HDRenderPipelineAsset", &g_rpAssetBaseClass};

MockField g_cachedPtrField{"m_CachedPtr", offsetof(MockManagedObject, cachedPtr)};
MockIl2CppString g_unityVersionStr{};

// SRP assets
int g_nativeUrpAsset = 1;
int g_nativeHdrpAsset = 2;
MockManagedObject g_urpAssetObj{&g_urpAssetClass, nullptr, &g_nativeUrpAsset};
MockManagedObject g_hdrpAssetObj{&g_hdrpAssetClass, nullptr, &g_nativeHdrpAsset};
void* g_activeSrpRaw = nullptr;

// Transforms: MainCamera -> VRRig
MockNativeTransform g_rigTransformNative{};
MockNativeTransform g_camTransformNative{};
MockManagedObject g_rigTransformObj{&g_transformClass, nullptr, &g_rigTransformNative};
MockManagedObject g_camTransformObj{&g_transformClass, nullptr, &g_camTransformNative};

// Dynamic RenderTexture pool
constexpr uint32_t kRtPoolCap = 64u;
MockManagedObject g_rtManagedPool[kRtPoolCap]{};
MockNativeRenderTexture g_rtNativePool[kRtPoolCap]{};
uint32_t g_nextRtIndex = 0u;

// Camera
MockNativeCamera g_mainCamNative{};
MockManagedObject g_mainCamObj{&g_cameraClass, nullptr, &g_mainCamNative};
MockCameraArray g_scratchArray{};

// GC handle table
void* g_gcHandles[128]{};
uint32_t g_nextGcSlot = 1u;
uint32_t g_activeGcHandles = 0u;
uint32_t g_rtGcHandles = 0u; // tracks RenderTexture GC handles separately from discovery scratch array

uint32_t g_flags = 0u;
uint32_t g_releaseCalls = 0u;
uint32_t g_destroyImmediateCalls = 0u;
uint32_t g_liveGpuResources = 0u;
uint32_t g_liveNativeRts = 0u;
uint32_t g_deadIcallCount = 0u;
uint64_t g_nextGpuId = 1u;

void InitString(MockIl2CppString& dst, const wchar_t* text) {
    dst.klass = nullptr;
    dst.monitor = nullptr;
    int32_t len = 0;
    while (text[len] != L'\0' && len < 63) {
        dst.chars[len] = text[len];
        ++len;
    }
    dst.chars[len] = L'\0';
    dst.length = len;
}

MockManagedObject* LookupManagedFromNative(void* nativePtr) noexcept {
    if (!nativePtr) return nullptr;
    if (nativePtr == &g_nativeUrpAsset) return &g_urpAssetObj;
    if (nativePtr == &g_nativeHdrpAsset) return &g_hdrpAssetObj;
    if (nativePtr == &g_mainCamNative) return &g_mainCamObj;
    if (nativePtr == &g_camTransformNative) return &g_camTransformObj;
    if (nativePtr == &g_rigTransformNative) return &g_rigTransformObj;
    for (uint32_t i = 0u; i < g_nextRtIndex; ++i) {
        if (nativePtr == &g_rtNativePool[i]) return &g_rtManagedPool[i];
    }
    return nullptr;
}

template <typename NativeT>
NativeT* Unwrap(void* self) noexcept {
    if (!self) return nullptr;
#ifdef MOCK_UNITY_6000
    return static_cast<NativeT*>(self);
#else
    auto* obj = static_cast<MockManagedObject*>(self);
    if (!obj->cachedPtr) {
        ++g_deadIcallCount;
        return nullptr;
    }
    return static_cast<NativeT*>(obj->cachedPtr);
#endif
}

MockNativeRenderTexture* UnwrapRt(void* self) noexcept {
    auto* rt = Unwrap<MockNativeRenderTexture>(self);
    if (!rt) return nullptr;
    if (!rt->alive) {
        ++g_deadIcallCount;
        return nullptr;
    }
    return rt;
}

void* WrapObjectReturn(MockManagedObject* obj) noexcept {
    if (!obj) return nullptr;
#ifdef MOCK_UNITY_6000
    return obj->cachedPtr;
#else
    return obj;
#endif
}

// --- Icalls ---
MockIl2CppString* Icall_ApplicationGetUnityVersion() { return &g_unityVersionStr; }
void* Icall_GraphicsCurrentPipeline() { return g_activeSrpRaw; }
int32_t Icall_GetAllCamerasCount() { return (g_flags & kNoPrimaryCamera) ? 0 : 1; }
int32_t Icall_GetAllCamerasImpl(MockCameraArray* arr) {
    if ((g_flags & kNoPrimaryCamera) || !arr || arr->maxLength < 1u) return 0;
    arr->items[0] = &g_mainCamObj;
    return 1;
}
void* Icall_CameraGetMain() {
    if (g_flags & kNoPrimaryCamera) return nullptr;
    return g_mainCamObj.cachedPtr ? WrapObjectReturn(&g_mainCamObj) : nullptr;
}
uint8_t Icall_BehaviourGetIsActiveAndEnabled(void* s) { auto* c = Unwrap<MockNativeCamera>(s); return c ? c->activeAndEnabled : 0u; }
float Icall_CameraGetDepth(void* s) { auto* c = Unwrap<MockNativeCamera>(s); return c ? c->depth : 0.0f; }
uint8_t Icall_CameraGetOrthographic(void* s) { auto* c = Unwrap<MockNativeCamera>(s); return c ? c->orthographic : 0u; }
int32_t Icall_CameraGetClearFlags(void* s) { auto* c = Unwrap<MockNativeCamera>(s); return c ? c->clearFlags : 0; }
int32_t Icall_CameraGetCullingMask(void* s) { auto* c = Unwrap<MockNativeCamera>(s); return c ? c->cullingMask : 0; }
float Icall_CameraGetFieldOfView(void* s) { auto* c = Unwrap<MockNativeCamera>(s); return c ? c->fov : 0.0f; }
float Icall_CameraGetNearClip(void* s) { auto* c = Unwrap<MockNativeCamera>(s); return c ? c->nearClip : 0.0f; }
float Icall_CameraGetFarClip(void* s) { auto* c = Unwrap<MockNativeCamera>(s); return c ? c->farClip : 0.0f; }

void* Icall_CameraGetTargetTexture(void* s) {
    auto* c = Unwrap<MockNativeCamera>(s);
    if (!c || !c->targetTexture) return nullptr;
    return WrapObjectReturn(static_cast<MockManagedObject*>(c->targetTexture));
}
void Icall_CameraSetTargetTexture(void* s, void* tex) {
    auto* c = Unwrap<MockNativeCamera>(s);
    if (!c) return;
    if (!tex) { c->targetTexture = nullptr; return; }
#ifdef MOCK_UNITY_6000
    c->targetTexture = LookupManagedFromNative(tex);
#else
    c->targetTexture = tex;
#endif
}
void Icall_CameraGetView(void* s, MockMat4* out) { auto* c = Unwrap<MockNativeCamera>(s); if (c && out) *out = c->viewMatrix; }
void Icall_CameraSetView(void* s, const MockMat4* m) { auto* c = Unwrap<MockNativeCamera>(s); if (c && m) { c->viewMatrix = *m; c->explicitView = 1u; } }
void Icall_CameraResetView(void* s) { auto* c = Unwrap<MockNativeCamera>(s); if (c) c->explicitView = 0u; }
void Icall_CameraGetProj(void* s, MockMat4* out) { auto* c = Unwrap<MockNativeCamera>(s); if (c && out) *out = c->projMatrix; }
void Icall_CameraSetProj(void* s, const MockMat4* m) { auto* c = Unwrap<MockNativeCamera>(s); if (c && m) { c->projMatrix = *m; c->explicitProj = 1u; } }
void Icall_CameraResetProj(void* s) { auto* c = Unwrap<MockNativeCamera>(s); if (c) c->explicitProj = 0u; }

void Icall_CameraRender(void* s) {
    auto* c = Unwrap<MockNativeCamera>(s);
    if (!c) return;
    if ((c->renderCalls & 1u) == 0u) c->lastLeftTarget = c->targetTexture;
    else c->lastRightTarget = c->targetTexture;
    ++c->renderCalls;
    if (c->renderCalls == 1u && (g_flags & kDestroyCameraOnFirstRender)) {
        g_mainCamObj.cachedPtr = nullptr;
    }
}

void* Icall_ComponentGetTransform(void* s) {
    auto* c = Unwrap<MockNativeCamera>(s);
    return (c && c->transform) ? WrapObjectReturn(c->transform->managedSelf) : nullptr;
}

MockIl2CppString* Icall_ObjectGetName(void* s) {
    if (!s) return nullptr;
#ifdef MOCK_UNITY_6000
    MockManagedObject* obj = LookupManagedFromNative(s);
#else
    auto* obj = static_cast<MockManagedObject*>(s);
#endif
    if (!obj || !obj->cachedPtr) return nullptr;
    if (obj->klass == &g_cameraClass) return &static_cast<MockNativeCamera*>(obj->cachedPtr)->nameStr;
    if (obj->klass == &g_transformClass) return &static_cast<MockNativeTransform*>(obj->cachedPtr)->nameStr;
    return nullptr;
}

void* Icall_TransformGetParent(void* s) {
    auto* t = Unwrap<MockNativeTransform>(s);
    return (t && t->parent) ? WrapObjectReturn(t->parent->managedSelf) : nullptr;
}
int32_t Icall_TransformGetChildCount(void* s) { auto* t = Unwrap<MockNativeTransform>(s); return t ? t->childCount : 0; }
void Icall_TransformGetPos(void* s, MockVec3* o) { auto* t = Unwrap<MockNativeTransform>(s); if (t && o) *o = t->pos; }
void Icall_TransformGetRot(void* s, MockQuat* o) { auto* t = Unwrap<MockNativeTransform>(s); if (t && o) *o = t->rot; }
void Icall_TransformGetLocalPos(void* s, MockVec3* o) { auto* t = Unwrap<MockNativeTransform>(s); if (t && o) *o = t->localPos; }
void Icall_TransformGetLocalRot(void* s, MockQuat* o) { auto* t = Unwrap<MockNativeTransform>(s); if (t && o) *o = t->localRot; }
void Icall_TransformGetLossyScale(void* s, MockVec3* o) { auto* t = Unwrap<MockNativeTransform>(s); if (t && o) *o = t->scale; }

// RenderTexture icalls
void Icall_RtInternalCreate(void* managedObj) {
    if (!managedObj) return;
    auto* obj = static_cast<MockManagedObject*>(managedObj);
    const ptrdiff_t idx = obj - g_rtManagedPool;
    if (idx < 0 || idx >= static_cast<ptrdiff_t>(kRtPoolCap)) return;
    MockNativeRenderTexture& rt = g_rtNativePool[idx];
    rt = {};
    rt.managedSelf = obj;
    rt.antiAliasing = 1;
    rt.alive = 1u;
    obj->cachedPtr = &rt;
    ++g_liveNativeRts;
}

void Icall_RtSetWidth(void* s, int32_t v) { if (auto* rt = UnwrapRt(s)) rt->width = v; }
void Icall_RtSetHeight(void* s, int32_t v) { if (auto* rt = UnwrapRt(s)) rt->height = v; }
void Icall_RtSetColorFormat(void* s, int32_t v) { if (auto* rt = UnwrapRt(s)) rt->graphicsFormat = v; }
void Icall_RtSetLegacyFormat(void* s, int32_t v) { if (auto* rt = UnwrapRt(s)) rt->legacyFormat = v; }
void Icall_RtSetDepthStencilFormat(void* s, int32_t v) { if (auto* rt = UnwrapRt(s)) rt->depthStencilFormat = v; }
void Icall_RtSetDepthBits(void* s, int32_t v) { if (auto* rt = UnwrapRt(s)) rt->depthBits = v; }
void Icall_RtSetAA(void* s, int32_t v) { if (auto* rt = UnwrapRt(s)) rt->antiAliasing = v; }
void Icall_RtSetSrgb(void* s, uint8_t v) { if (auto* rt = UnwrapRt(s)) rt->srgb = v ? 1u : 0u; }

int32_t Icall_RtGetWidth(void* s) { auto* rt = UnwrapRt(s); return rt ? rt->width : 0; }
int32_t Icall_RtGetHeight(void* s) { auto* rt = UnwrapRt(s); return rt ? rt->height : 0; }
int32_t Icall_RtGetColorFormat(void* s, uint8_t) { auto* rt = UnwrapRt(s); return rt ? rt->graphicsFormat : 0; }
int32_t Icall_RtGetLegacyFormat(void* s) { auto* rt = UnwrapRt(s); return rt ? rt->legacyFormat : 0; }
int32_t Icall_RtGetDepthStencilFormat(void* s) { auto* rt = UnwrapRt(s); return rt ? rt->depthStencilFormat : 0; }
int32_t Icall_RtGetAA(void* s) { auto* rt = UnwrapRt(s); return rt ? rt->antiAliasing : 0; }
uint8_t Icall_RtGetSrgb(void* s) { auto* rt = UnwrapRt(s); return rt ? rt->srgb : 0u; }

uint8_t Icall_RtCreate(void* s) {
    auto* rt = UnwrapRt(s);
    if (!rt) return 0u;
    if (!rt->created) {
        rt->created = 1u;
        ++g_liveGpuResources;
        rt->gpuColorPtr = reinterpret_cast<void*>(0x0000C000D3D12000ull + g_nextGpuId++);
        rt->gpuDepthPtr = reinterpret_cast<void*>(0x0000C000D3D12D00ull + g_nextGpuId);
    }
    return 1u;
}
void Icall_RtRelease(void* s) {
    auto* rt = UnwrapRt(s);
    if (!rt) return;
    ++g_releaseCalls;
    if (rt->created) {
        rt->created = 0u;
        rt->gpuColorPtr = nullptr;
        rt->gpuDepthPtr = nullptr;
        if (g_liveGpuResources > 0u) --g_liveGpuResources;
    }
}
uint8_t Icall_RtIsCreated(void* s) { auto* rt = UnwrapRt(s); return rt ? rt->created : 0u; }
void* Icall_TexGetNativePtr(void* s) { auto* rt = UnwrapRt(s); return (rt && rt->created) ? rt->gpuColorPtr : nullptr; }
void* Icall_RtGetNativeDepthPtr(void* s) { auto* rt = UnwrapRt(s); return (rt && rt->created) ? rt->gpuDepthPtr : nullptr; }
void Icall_DestroyImmediate(void* s, uint8_t) {
    auto* rt = UnwrapRt(s);
    if (!rt) return;
    ++g_destroyImmediateCalls;
    if (rt->created) {
        rt->created = 0u;
        if (g_liveGpuResources > 0u) --g_liveGpuResources;
    }
    if (rt->alive) {
        rt->alive = 0u;
        if (g_liveNativeRts > 0u) --g_liveNativeRts;
    }
    if (rt->managedSelf) rt->managedSelf->cachedPtr = nullptr;
}

} // namespace

// --- IL2CPP Runtime C-API exports ---
MOCK_EXPORT void* il2cpp_domain_get() { return &g_domain; }
MOCK_EXPORT const void** il2cpp_domain_get_assemblies(const void* domain, size_t* size) {
    if (!domain || !size) return nullptr;
    *size = 1u;
    return reinterpret_cast<const void**>(g_assemblies);
}
MOCK_EXPORT const void* il2cpp_assembly_get_image(const void* a) { return a ? static_cast<const MockAssembly*>(a)->image : nullptr; }
MOCK_EXPORT const char* il2cpp_image_get_name(const void* i) { return i ? static_cast<const MockImage*>(i)->name : nullptr; }
MOCK_EXPORT void* il2cpp_class_from_name(const void* img, const char* ns, const char* name) {
    if (!img || !ns || !name) return nullptr;
    if (std::strcmp(ns, "UnityEngine") == 0) {
        if (std::strcmp(name, "Object") == 0) return &g_unityObjectClass;
        if (std::strcmp(name, "ScriptableObject") == 0) return &g_scriptableObjectClass;
        if (std::strcmp(name, "Component") == 0) return &g_componentClass;
        if (std::strcmp(name, "Behaviour") == 0) return &g_behaviourClass;
        if (std::strcmp(name, "Camera") == 0) return &g_cameraClass;
        if (std::strcmp(name, "Transform") == 0) return &g_transformClass;
        if (std::strcmp(name, "Texture") == 0) return &g_textureClass;
        if (std::strcmp(name, "RenderTexture") == 0) return &g_renderTextureClass;
    }
    if (std::strcmp(ns, "UnityEngine.Rendering") == 0) {
        if (std::strcmp(name, "RenderPipelineAsset") == 0) return &g_rpAssetBaseClass;
        if (std::strcmp(name, "RenderPipeline") == 0) return &g_rpBaseClass;
    }
    return nullptr;
}
MOCK_EXPORT const char* il2cpp_class_get_name(void* k) { return k ? static_cast<MockClass*>(k)->name : nullptr; }
MOCK_EXPORT const char* il2cpp_class_get_namespace(void* k) { return k ? static_cast<MockClass*>(k)->ns : nullptr; }
MOCK_EXPORT void* il2cpp_class_get_parent(void* k) { return k ? static_cast<MockClass*>(k)->parent : nullptr; }
MOCK_EXPORT bool il2cpp_class_is_subclass_of(void* k, void* b, bool) {
    for (auto* c = static_cast<MockClass*>(k); c; c = c->parent) {
        if (c == static_cast<MockClass*>(b)) return true;
    }
    return false;
}
MOCK_EXPORT void* il2cpp_class_get_field_from_name(void* k, const char* n) {
    return (k == &g_unityObjectClass && n && std::strcmp(n, "m_CachedPtr") == 0) ? &g_cachedPtrField : nullptr;
}
MOCK_EXPORT size_t il2cpp_field_get_offset(void* f) { return f ? static_cast<MockField*>(f)->offset : 0u; }
MOCK_EXPORT void* il2cpp_object_get_class(void* o) { return o ? static_cast<MockManagedObject*>(o)->klass : nullptr; }
MOCK_EXPORT const wchar_t* il2cpp_string_chars(void* s) { return s ? static_cast<MockIl2CppString*>(s)->chars : nullptr; }
MOCK_EXPORT int32_t il2cpp_string_length(void* s) { return s ? static_cast<MockIl2CppString*>(s)->length : 0; }
MOCK_EXPORT void* il2cpp_array_new(void*, uintptr_t len) {
    g_scratchArray.maxLength = len <= 16u ? len : 16u;
    std::memset(g_scratchArray.items, 0, sizeof(g_scratchArray.items));
    return &g_scratchArray;
}
MOCK_EXPORT uint32_t il2cpp_array_length(void* a) { return a ? static_cast<uint32_t>(static_cast<MockCameraArray*>(a)->maxLength) : 0u; }
MOCK_EXPORT void* il2cpp_object_new(void* k) {
    if (k != &g_renderTextureClass || g_nextRtIndex >= kRtPoolCap) return nullptr;
    MockManagedObject& obj = g_rtManagedPool[g_nextRtIndex++];
    obj = {&g_renderTextureClass, nullptr, nullptr};
    return &obj;
}
MOCK_EXPORT uint32_t il2cpp_gchandle_new(void* obj, bool) {
    if (!obj) return 0u;
    for (uint32_t a = 0u; a < 127u; ++a) {
        const uint32_t slot = ((g_nextGcSlot - 1u + a) % 127u) + 1u;
        if (g_gcHandles[slot] == nullptr) {
            g_gcHandles[slot] = obj;
            g_nextGcSlot = (slot % 127u) + 1u;
            ++g_activeGcHandles;
            if (obj >= &g_rtManagedPool[0] && obj < &g_rtManagedPool[kRtPoolCap]) ++g_rtGcHandles;
            return slot;
        }
    }
    return 0u;
}
MOCK_EXPORT void* il2cpp_gchandle_get_target(uint32_t h) { return (h > 0u && h < 128u) ? g_gcHandles[h] : nullptr; }
MOCK_EXPORT void il2cpp_gchandle_free(uint32_t h) {
    if (h > 0u && h < 128u && g_gcHandles[h] != nullptr) {
        void* obj = g_gcHandles[h];
        g_gcHandles[h] = nullptr;
        if (g_activeGcHandles > 0u) --g_activeGcHandles;
        if (obj >= &g_rtManagedPool[0] && obj < &g_rtManagedPool[kRtPoolCap] && g_rtGcHandles > 0u) --g_rtGcHandles;
    }
}

MOCK_EXPORT void* il2cpp_resolve_icall(const char* name) {
    if (!name) return nullptr;
#ifdef MOCK_UNITY_6000
    constexpr const char* kSuffix = "_Injected";
#else
    constexpr const char* kSuffix = "";
#endif
    auto matches = [name, kSuffix](const char* baseName) noexcept -> bool {
        const size_t baseLen = std::strlen(baseName);
        const size_t sufLen = std::strlen(kSuffix);
        return std::strncmp(name, baseName, baseLen) == 0 &&
               std::strcmp(name + baseLen, kSuffix) == 0 &&
               std::strlen(name) == baseLen + sufLen;
    };

    if (std::strcmp(name, "UnityEngine.Application::get_unityVersion") == 0) return reinterpret_cast<void*>(&Icall_ApplicationGetUnityVersion);
    if (matches("UnityEngine.Rendering.GraphicsSettings::get_INTERNAL_currentRenderPipeline")) return reinterpret_cast<void*>(&Icall_GraphicsCurrentPipeline);
    if (std::strcmp(name, "UnityEngine.Camera::GetAllCamerasCount") == 0) return reinterpret_cast<void*>(&Icall_GetAllCamerasCount);
    if (std::strcmp(name, "UnityEngine.Camera::GetAllCamerasImpl") == 0) return reinterpret_cast<void*>(&Icall_GetAllCamerasImpl);
    if (matches("UnityEngine.Camera::get_main")) return reinterpret_cast<void*>(&Icall_CameraGetMain);
    if (matches("UnityEngine.Behaviour::get_isActiveAndEnabled")) return reinterpret_cast<void*>(&Icall_BehaviourGetIsActiveAndEnabled);
    if (matches("UnityEngine.Camera::get_depth")) return reinterpret_cast<void*>(&Icall_CameraGetDepth);
    if (matches("UnityEngine.Camera::get_orthographic")) return reinterpret_cast<void*>(&Icall_CameraGetOrthographic);
    if (matches("UnityEngine.Camera::get_clearFlags")) return reinterpret_cast<void*>(&Icall_CameraGetClearFlags);
    if (matches("UnityEngine.Camera::get_cullingMask")) return reinterpret_cast<void*>(&Icall_CameraGetCullingMask);
    if (matches("UnityEngine.Camera::get_fieldOfView")) return reinterpret_cast<void*>(&Icall_CameraGetFieldOfView);
    if (matches("UnityEngine.Component::get_transform")) return reinterpret_cast<void*>(&Icall_ComponentGetTransform);
    if (matches("UnityEngine.Object::GetName")) return reinterpret_cast<void*>(&Icall_ObjectGetName);
    if (matches("UnityEngine.Transform::GetParent")) return reinterpret_cast<void*>(&Icall_TransformGetParent);
    if (matches("UnityEngine.Transform::get_childCount")) return reinterpret_cast<void*>(&Icall_TransformGetChildCount);
    if (std::strcmp(name, "UnityEngine.Transform::get_position_Injected") == 0) return reinterpret_cast<void*>(&Icall_TransformGetPos);
    if (std::strcmp(name, "UnityEngine.Transform::get_rotation_Injected") == 0) return reinterpret_cast<void*>(&Icall_TransformGetRot);
    if (std::strcmp(name, "UnityEngine.Transform::get_localPosition_Injected") == 0) return reinterpret_cast<void*>(&Icall_TransformGetLocalPos);
    if (std::strcmp(name, "UnityEngine.Transform::get_localRotation_Injected") == 0) return reinterpret_cast<void*>(&Icall_TransformGetLocalRot);
    if (std::strcmp(name, "UnityEngine.Transform::get_lossyScale_Injected") == 0) return reinterpret_cast<void*>(&Icall_TransformGetLossyScale);

    if (!(g_flags & kStripRtInternalCreate) && std::strcmp(name, "UnityEngine.RenderTexture::Internal_Create") == 0) {
        return reinterpret_cast<void*>(&Icall_RtInternalCreate);
    }
    if (matches("UnityEngine.RenderTexture::set_width")) return reinterpret_cast<void*>(&Icall_RtSetWidth);
    if (matches("UnityEngine.RenderTexture::set_height")) return reinterpret_cast<void*>(&Icall_RtSetHeight);
    if (matches("UnityEngine.RenderTexture::SetColorFormat")) return reinterpret_cast<void*>(&Icall_RtSetColorFormat);
    if (matches("UnityEngine.RenderTexture::set_format")) return reinterpret_cast<void*>(&Icall_RtSetLegacyFormat);
    if (matches("UnityEngine.RenderTexture::set_depthStencilFormat")) return reinterpret_cast<void*>(&Icall_RtSetDepthStencilFormat);
    if (matches("UnityEngine.RenderTexture::set_depth")) return reinterpret_cast<void*>(&Icall_RtSetDepthBits);
    if (matches("UnityEngine.RenderTexture::set_antiAliasing")) return reinterpret_cast<void*>(&Icall_RtSetAA);
    if (matches("UnityEngine.RenderTexture::SetSRGBReadWrite")) return reinterpret_cast<void*>(&Icall_RtSetSrgb);
    if (matches("UnityEngine.RenderTexture::get_width")) return reinterpret_cast<void*>(&Icall_RtGetWidth);
    if (matches("UnityEngine.RenderTexture::get_height")) return reinterpret_cast<void*>(&Icall_RtGetHeight);
    if (matches("UnityEngine.RenderTexture::GetColorFormat")) return reinterpret_cast<void*>(&Icall_RtGetColorFormat);
    if (matches("UnityEngine.RenderTexture::get_format")) return reinterpret_cast<void*>(&Icall_RtGetLegacyFormat);
    if (matches("UnityEngine.RenderTexture::get_depthStencilFormat")) return reinterpret_cast<void*>(&Icall_RtGetDepthStencilFormat);
    if (matches("UnityEngine.RenderTexture::get_antiAliasing")) return reinterpret_cast<void*>(&Icall_RtGetAA);
    if (matches("UnityEngine.RenderTexture::get_sRGB")) return reinterpret_cast<void*>(&Icall_RtGetSrgb);
    if (matches("UnityEngine.RenderTexture::Create")) return reinterpret_cast<void*>(&Icall_RtCreate);
    if (matches("UnityEngine.RenderTexture::Release")) return reinterpret_cast<void*>(&Icall_RtRelease);
    if (matches("UnityEngine.RenderTexture::IsCreated")) return reinterpret_cast<void*>(&Icall_RtIsCreated);
    if (matches("UnityEngine.Texture::GetNativeTexturePtr")) return reinterpret_cast<void*>(&Icall_TexGetNativePtr);
    if (matches("UnityEngine.RenderTexture::GetNativeDepthBufferPtr")) return reinterpret_cast<void*>(&Icall_RtGetNativeDepthPtr);
    if (matches("UnityEngine.Object::DestroyImmediate")) return reinterpret_cast<void*>(&Icall_DestroyImmediate);

    if (!(g_flags & kStripCoreStereo)) {
        if (matches("UnityEngine.Camera::get_nearClipPlane")) return reinterpret_cast<void*>(&Icall_CameraGetNearClip);
        if (matches("UnityEngine.Camera::get_farClipPlane")) return reinterpret_cast<void*>(&Icall_CameraGetFarClip);
        if (matches("UnityEngine.Camera::get_targetTexture")) return reinterpret_cast<void*>(&Icall_CameraGetTargetTexture);
        if (matches("UnityEngine.Camera::set_targetTexture")) return reinterpret_cast<void*>(&Icall_CameraSetTargetTexture);
        if (std::strcmp(name, "UnityEngine.Camera::get_worldToCameraMatrix_Injected") == 0) return reinterpret_cast<void*>(&Icall_CameraGetView);
        if (std::strcmp(name, "UnityEngine.Camera::set_worldToCameraMatrix_Injected") == 0) return reinterpret_cast<void*>(&Icall_CameraSetView);
        if (matches("UnityEngine.Camera::ResetWorldToCameraMatrix")) return reinterpret_cast<void*>(&Icall_CameraResetView);
        if (std::strcmp(name, "UnityEngine.Camera::get_projectionMatrix_Injected") == 0) return reinterpret_cast<void*>(&Icall_CameraGetProj);
        if (std::strcmp(name, "UnityEngine.Camera::set_projectionMatrix_Injected") == 0) return reinterpret_cast<void*>(&Icall_CameraSetProj);
        if (matches("UnityEngine.Camera::ResetProjectionMatrix")) return reinterpret_cast<void*>(&Icall_CameraResetProj);
        if (!(g_flags & kStripCameraRenderOnly) && matches("UnityEngine.Camera::Render")) {
            return reinterpret_cast<void*>(&Icall_CameraRender);
        }
    }
    return nullptr;
}

// --- Test controls ---
MOCK_EXPORT void* MockMarshalNativeToManaged(void* nativeObj, void*) {
    return LookupManagedFromNative(nativeObj);
}

MOCK_EXPORT void MockResetAll(uint32_t flags) {
    g_flags = flags;
    g_activeSrpRaw = nullptr;
    g_nextRtIndex = 0u;
    g_releaseCalls = 0u;
    g_destroyImmediateCalls = 0u;
    g_liveGpuResources = 0u;
    g_liveNativeRts = 0u;
    g_deadIcallCount = 0u;
    g_nextGpuId = 1u;
    std::memset(g_rtManagedPool, 0, sizeof(g_rtManagedPool));
    std::memset(g_rtNativePool, 0, sizeof(g_rtNativePool));

#ifdef MOCK_UNITY_6000
    InitString(g_unityVersionStr, L"6000.0.23f1");
#else
    InitString(g_unityVersionStr, L"2022.3.18f1");
#endif

    g_rigTransformNative = {&g_rigTransformObj, nullptr, {2.0f, 1.7f, -3.0f}, {0, 0, 0, 1}, {2, 1.7f, -3}, {0, 0, 0, 1}, {1, 1, 1}, 1, 1u, {}};
    InitString(g_rigTransformNative.nameStr, L"VRRig");
    g_camTransformNative = {&g_camTransformObj, &g_rigTransformNative, {2.0f, 1.75f, -2.9f}, {0, 0, 0, 1}, {0, 0.05f, 0.1f}, {0, 0, 0, 1}, {1, 1, 1}, 0, 1u, {}};
    InitString(g_camTransformNative.nameStr, L"MainCamera");
    g_rigTransformObj.cachedPtr = &g_rigTransformNative;
    g_camTransformObj.cachedPtr = &g_camTransformNative;

    g_mainCamNative = {};
    g_mainCamNative.managedSelf = &g_mainCamObj;
    g_mainCamNative.transform = &g_camTransformNative;
    g_mainCamNative.fov = 60.0f;
    g_mainCamNative.nearClip = 0.1f;
    g_mainCamNative.farClip = 1000.0f;
    g_mainCamNative.clearFlags = 1;
    g_mainCamNative.cullingMask = -1;
    g_mainCamNative.activeAndEnabled = 1u;
    InitString(g_mainCamNative.nameStr, L"MainCamera");
    g_mainCamObj.cachedPtr = &g_mainCamNative;
}

MOCK_EXPORT void MockSetSrpMode(int32_t mode) {
    // 0 = BuiltIn, 1 = URP, 2 = HDRP
    if (mode == 1) g_activeSrpRaw = WrapObjectReturn(&g_urpAssetObj);
    else if (mode == 2) g_activeSrpRaw = WrapObjectReturn(&g_hdrpAssetObj);
    else g_activeSrpRaw = nullptr;
}

MOCK_EXPORT uint32_t MockReleaseCalls() { return g_releaseCalls; }
MOCK_EXPORT uint32_t MockDestroyImmediateCalls() { return g_destroyImmediateCalls; }
MOCK_EXPORT uint32_t MockLiveGpuResources() { return g_liveGpuResources; }
MOCK_EXPORT uint32_t MockLiveNativeRts() { return g_liveNativeRts; }
MOCK_EXPORT uint32_t MockRtGcHandles() { return g_rtGcHandles; }
MOCK_EXPORT uint32_t MockRenderCalls() { return g_mainCamNative.renderCalls; }
MOCK_EXPORT uint32_t MockDeadIcallCount() { return g_deadIcallCount; }
