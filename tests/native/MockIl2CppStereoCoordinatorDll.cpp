// Mock IL2CPP GameAssembly DLL for offline Il2CppStereoCoordinator contract tests.
// Composes RuntimeApi + CameraDiscovery + TransformHierarchy + IcallBridge exports
// in both Unity 2018-2023 direct and Unity 6000 _Injected marshalled ABI modes.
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
    uint8_t created;
    uint8_t failCreate;
    void* gpuPtr;
    uint32_t createCalls;
};

struct MockNativeCamera {
    MockManagedObject* managedSelf;
    MockNativeTransform* transform;
    void* targetTexture; // managed or native depending on ABI; stored as managed wrapper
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
    uint32_t resetViewCalls;
    uint32_t resetProjCalls;
    MockMat4 renderedViews[4];
    MockMat4 renderedProjs[4];
    void* renderedTargets[4];
};

// Strip & fault control flags
constexpr uint32_t kStripCoreStereo = 1u << 0;
constexpr uint32_t kStripResetMatrices = 1u << 1;
constexpr uint32_t kStripRtLifecycle = 1u << 2;
constexpr uint32_t kDestroyCameraOnFirstRender = 1u << 3;
constexpr uint32_t kDestroyRightRtOnFirstRender = 1u << 4;
constexpr uint32_t kDestroyOriginalTargetOnFirstRender = 1u << 5;
constexpr uint32_t kDestroyCameraOnSecondRender = 1u << 6;

MockDomain g_domain{1};
MockImage g_coreImage{"UnityEngine.CoreModule.dll"};
MockAssembly g_coreAssembly{&g_coreImage};
const MockAssembly* g_assemblies[] = {&g_coreAssembly};

MockClass g_systemObjectClass{"System", "Object", nullptr};
MockClass g_unityObjectClass{"UnityEngine", "Object", &g_systemObjectClass};
MockClass g_componentClass{"UnityEngine", "Component", &g_unityObjectClass};
MockClass g_behaviourClass{"UnityEngine", "Behaviour", &g_componentClass};
MockClass g_cameraClass{"UnityEngine", "Camera", &g_behaviourClass};
MockClass g_transformClass{"UnityEngine", "Transform", &g_componentClass};
MockClass g_textureClass{"UnityEngine", "Texture", &g_unityObjectClass};
MockClass g_renderTextureClass{"UnityEngine", "RenderTexture", &g_textureClass};
MockClass g_texture2dClass{"UnityEngine", "Texture2D", &g_textureClass};
MockClass g_plainClass{"Game", "PlainObject", &g_systemObjectClass};

MockField g_cachedPtrField{"m_CachedPtr", offsetof(MockManagedObject, cachedPtr)};

MockIl2CppString g_unityVersionStr{};

// Scene transforms: MainCamera -> HeadOffset -> VRRig -> PlayerRoot
MockNativeTransform g_rootTransformNative{};
MockNativeTransform g_rigTransformNative{};
MockNativeTransform g_headTransformNative{};
MockNativeTransform g_camTransformNative{};

MockManagedObject g_rootTransformObj{&g_transformClass, nullptr, &g_rootTransformNative};
MockManagedObject g_rigTransformObj{&g_transformClass, nullptr, &g_rigTransformNative};
MockManagedObject g_headTransformObj{&g_transformClass, nullptr, &g_headTransformNative};
MockManagedObject g_camTransformObj{&g_transformClass, nullptr, &g_camTransformNative};

// RenderTextures
MockNativeRenderTexture g_leftRtNative{};
MockNativeRenderTexture g_rightRtNative{};
MockNativeRenderTexture g_origRtNative{};
MockNativeRenderTexture g_failCreateRtNative{};
MockNativeRenderTexture g_tex2dNative{};

MockManagedObject g_leftRtObj{&g_renderTextureClass, nullptr, &g_leftRtNative};
MockManagedObject g_leftRtAliasObj{&g_renderTextureClass, nullptr, &g_leftRtNative};
MockManagedObject g_rightRtObj{&g_renderTextureClass, nullptr, &g_rightRtNative};
MockManagedObject g_origRtObj{&g_renderTextureClass, nullptr, &g_origRtNative};
MockManagedObject g_failCreateRtObj{&g_renderTextureClass, nullptr, &g_failCreateRtNative};
MockManagedObject g_tex2dObj{&g_texture2dClass, nullptr, &g_tex2dNative};
MockManagedObject g_plainObj{&g_plainClass, nullptr, &g_leftRtNative};

// Cameras: MainCamera (world primary), UiCamera (orthographic), OffscreenCamera (has targetTexture), InactiveCamera
MockNativeCamera g_mainCamNative{};
MockNativeCamera g_uiCamNative{};
MockNativeCamera g_offscreenCamNative{};
MockNativeCamera g_inactiveCamNative{};

MockManagedObject g_mainCamObj{&g_cameraClass, nullptr, &g_mainCamNative};
MockManagedObject g_uiCamObj{&g_cameraClass, nullptr, &g_uiCamNative};
MockManagedObject g_offscreenCamObj{&g_cameraClass, nullptr, &g_offscreenCamNative};
MockManagedObject g_inactiveCamObj{&g_cameraClass, nullptr, &g_inactiveCamNative};

MockCameraArray g_scratchArray{};
void* g_gcHandleTargets[64]{};
uint32_t g_nextGcHandle = 1u;

uint32_t g_flags = 0u;
uint32_t g_destroyedIcallCount = 0u;
uint32_t g_totalIcallCount = 0u;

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

MockMat4 MakeDiagMat(float d0, float d1, float d2, float d3, float tx = 0.0f) {
    MockMat4 m{};
    m.m[0] = d0;
    m.m[5] = d1;
    m.m[10] = d2;
    m.m[15] = d3;
    m.m[12] = tx;
    return m;
}

void RecomputeAutoMatrices(MockNativeCamera& cam) {
    if (!cam.explicitView && cam.transform) {
        cam.viewMatrix = MakeDiagMat(1.0f, 1.0f, -1.0f, 1.0f, -cam.transform->pos.x);
    }
    if (!cam.explicitProj) {
        const float f = 1.0f / std::tan((cam.fov * 0.5f) * 3.14159265f / 180.0f);
        cam.projMatrix = MakeDiagMat(f, f, -1.0f, 0.0f, 0.0f);
        cam.projMatrix.m[11] = -1.0f;
    }
}

template <typename NativeT>
NativeT* Unwrap(void* self) noexcept {
    if (!self) return nullptr;
#ifdef MOCK_UNITY_6000
    return static_cast<NativeT*>(self);
#else
    auto* obj = static_cast<MockManagedObject*>(self);
    if (!obj->cachedPtr) {
        ++g_destroyedIcallCount;
        return nullptr;
    }
    return static_cast<NativeT*>(obj->cachedPtr);
#endif
}

void* WrapObjectReturn(MockManagedObject* obj) noexcept {
    if (!obj) return nullptr;
#ifdef MOCK_UNITY_6000
    return obj->cachedPtr;
#else
    return obj;
#endif
}

MockManagedObject* LookupManagedFromNative(void* nativePtr) noexcept {
    if (!nativePtr) return nullptr;
    if (nativePtr == &g_mainCamNative) return &g_mainCamObj;
    if (nativePtr == &g_uiCamNative) return &g_uiCamObj;
    if (nativePtr == &g_offscreenCamNative) return &g_offscreenCamObj;
    if (nativePtr == &g_inactiveCamNative) return &g_inactiveCamObj;
    if (nativePtr == &g_camTransformNative) return &g_camTransformObj;
    if (nativePtr == &g_headTransformNative) return &g_headTransformObj;
    if (nativePtr == &g_rigTransformNative) return &g_rigTransformObj;
    if (nativePtr == &g_rootTransformNative) return &g_rootTransformObj;
    if (nativePtr == &g_leftRtNative) return &g_leftRtObj;
    if (nativePtr == &g_rightRtNative) return &g_rightRtObj;
    if (nativePtr == &g_origRtNative) return &g_origRtObj;
    if (nativePtr == &g_failCreateRtNative) return &g_failCreateRtObj;
    if (nativePtr == &g_tex2dNative) return &g_tex2dObj;
    return nullptr;
}

// --- Icalls ---
MockIl2CppString* Icall_ApplicationGetUnityVersion() {
    ++g_totalIcallCount;
    return &g_unityVersionStr;
}

int32_t Icall_GetAllCamerasCount() {
    ++g_totalIcallCount;
    return 4;
}

constexpr uint32_t kDestroyMainDuringLaterDiscovery = 1u << 7;

int32_t Icall_GetAllCamerasImpl(MockCameraArray* arr) {
    ++g_totalIcallCount;
    if (!arr || arr->maxLength < 4u) return 0;
    if ((g_flags & kDestroyMainDuringLaterDiscovery) != 0u) {
        arr->items[0] = &g_mainCamObj;
        arr->items[1] = &g_uiCamObj;
        arr->items[2] = &g_offscreenCamObj;
        arr->items[3] = &g_inactiveCamObj;
        return 4;
    }
    arr->items[0] = &g_inactiveCamObj;
    arr->items[1] = &g_uiCamObj;
    arr->items[2] = &g_offscreenCamObj;
    arr->items[3] = &g_mainCamObj;
    return 4;
}

void* Icall_CameraGetMain() {
    ++g_totalIcallCount;
    return g_mainCamObj.cachedPtr ? WrapObjectReturn(&g_mainCamObj) : nullptr;
}

uint8_t Icall_BehaviourGetIsActiveAndEnabled(void* self) {
    ++g_totalIcallCount;
    auto* cam = Unwrap<MockNativeCamera>(self);
    return cam ? cam->activeAndEnabled : 0u;
}

float Icall_CameraGetDepth(void* self) {
    ++g_totalIcallCount;
    auto* cam = Unwrap<MockNativeCamera>(self);
    if (cam == &g_uiCamNative && (g_flags & kDestroyMainDuringLaterDiscovery) != 0u) {
        g_mainCamObj.cachedPtr = nullptr;
    }
    return cam ? cam->depth : 0.0f;
}

uint8_t Icall_CameraGetOrthographic(void* self) {
    ++g_totalIcallCount;
    auto* cam = Unwrap<MockNativeCamera>(self);
    return cam ? cam->orthographic : 0u;
}

int32_t Icall_CameraGetClearFlags(void* self) {
    ++g_totalIcallCount;
    auto* cam = Unwrap<MockNativeCamera>(self);
    return cam ? cam->clearFlags : 0;
}

int32_t Icall_CameraGetCullingMask(void* self) {
    ++g_totalIcallCount;
    auto* cam = Unwrap<MockNativeCamera>(self);
    return cam ? cam->cullingMask : 0;
}

float Icall_CameraGetFieldOfView(void* self) {
    ++g_totalIcallCount;
    auto* cam = Unwrap<MockNativeCamera>(self);
    return cam ? cam->fov : 0.0f;
}

void Icall_CameraSetFieldOfView(void* self, float fov) {
    ++g_totalIcallCount;
    auto* cam = Unwrap<MockNativeCamera>(self);
    if (!cam) return;
    cam->fov = fov;
    RecomputeAutoMatrices(*cam);
}

float Icall_CameraGetNearClip(void* self) {
    ++g_totalIcallCount;
    auto* cam = Unwrap<MockNativeCamera>(self);
    return cam ? cam->nearClip : 0.0f;
}

float Icall_CameraGetFarClip(void* self) {
    ++g_totalIcallCount;
    auto* cam = Unwrap<MockNativeCamera>(self);
    return cam ? cam->farClip : 0.0f;
}

void* Icall_CameraGetTargetTexture(void* self) {
    ++g_totalIcallCount;
    auto* cam = Unwrap<MockNativeCamera>(self);
    if (!cam || !cam->targetTexture) return nullptr;
    return WrapObjectReturn(static_cast<MockManagedObject*>(cam->targetTexture));
}

void Icall_CameraSetTargetTexture(void* self, void* targetTex) {
    ++g_totalIcallCount;
    auto* cam = Unwrap<MockNativeCamera>(self);
    if (!cam) return;
    if (!targetTex) {
        cam->targetTexture = nullptr;
        return;
    }
#ifdef MOCK_UNITY_6000
    cam->targetTexture = LookupManagedFromNative(targetTex);
#else
    cam->targetTexture = targetTex;
#endif
}

void Icall_CameraGetWorldToCameraMatrix(void* self, MockMat4* outMat) {
    ++g_totalIcallCount;
    auto* cam = Unwrap<MockNativeCamera>(self);
    if (!cam || !outMat) return;
    RecomputeAutoMatrices(*cam);
    *outMat = cam->viewMatrix;
}

void Icall_CameraSetWorldToCameraMatrix(void* self, const MockMat4* mat) {
    ++g_totalIcallCount;
    auto* cam = Unwrap<MockNativeCamera>(self);
    if (!cam || !mat) return;
    cam->viewMatrix = *mat;
    cam->explicitView = 1u;
}

void Icall_CameraResetWorldToCameraMatrix(void* self) {
    ++g_totalIcallCount;
    auto* cam = Unwrap<MockNativeCamera>(self);
    if (!cam) return;
    cam->explicitView = 0u;
    ++cam->resetViewCalls;
    RecomputeAutoMatrices(*cam);
}

void Icall_CameraGetProjectionMatrix(void* self, MockMat4* outMat) {
    ++g_totalIcallCount;
    auto* cam = Unwrap<MockNativeCamera>(self);
    if (!cam || !outMat) return;
    RecomputeAutoMatrices(*cam);
    *outMat = cam->projMatrix;
}

void Icall_CameraSetProjectionMatrix(void* self, const MockMat4* mat) {
    ++g_totalIcallCount;
    auto* cam = Unwrap<MockNativeCamera>(self);
    if (!cam || !mat) return;
    cam->projMatrix = *mat;
    cam->explicitProj = 1u;
}

void Icall_CameraResetProjectionMatrix(void* self) {
    ++g_totalIcallCount;
    auto* cam = Unwrap<MockNativeCamera>(self);
    if (!cam) return;
    cam->explicitProj = 0u;
    ++cam->resetProjCalls;
    RecomputeAutoMatrices(*cam);
}

void Icall_CameraRender(void* self) {
    ++g_totalIcallCount;
    auto* cam = Unwrap<MockNativeCamera>(self);
    if (!cam) return;
    const uint32_t idx = cam->renderCalls;
    if (idx < 4u) {
        cam->renderedViews[idx] = cam->viewMatrix;
        cam->renderedProjs[idx] = cam->projMatrix;
        cam->renderedTargets[idx] = cam->targetTexture;
    }
    ++cam->renderCalls;

    if (idx == 0u) {
        if (g_flags & kDestroyCameraOnFirstRender) {
            g_mainCamObj.cachedPtr = nullptr;
        }
        if (g_flags & kDestroyRightRtOnFirstRender) {
            g_rightRtObj.cachedPtr = nullptr;
        }
        if (g_flags & kDestroyOriginalTargetOnFirstRender) {
            g_origRtObj.cachedPtr = nullptr;
        }
    } else if (idx == 1u) {
        if (g_flags & kDestroyCameraOnSecondRender) {
            g_mainCamObj.cachedPtr = nullptr;
        }
    }
}

void* Icall_ComponentGetTransform(void* self) {
    ++g_totalIcallCount;
    auto* cam = Unwrap<MockNativeCamera>(self);
    if (!cam || !cam->transform) return nullptr;
    return WrapObjectReturn(cam->transform->managedSelf);
}

MockIl2CppString* Icall_ObjectGetName(void* self) {
    ++g_totalIcallCount;
    if (!self) return nullptr;
#ifdef MOCK_UNITY_6000
    MockManagedObject* obj = LookupManagedFromNative(self);
#else
    auto* obj = static_cast<MockManagedObject*>(self);
#endif
    if (!obj || !obj->cachedPtr) {
        ++g_destroyedIcallCount;
        return nullptr;
    }
    if (obj->klass == &g_cameraClass) {
        return &static_cast<MockNativeCamera*>(obj->cachedPtr)->nameStr;
    }
    if (obj->klass == &g_transformClass) {
        return &static_cast<MockNativeTransform*>(obj->cachedPtr)->nameStr;
    }
    return nullptr;
}

void* Icall_TransformGetParent(void* self) {
    ++g_totalIcallCount;
    auto* t = Unwrap<MockNativeTransform>(self);
    if (!t || !t->parent) return nullptr;
    return WrapObjectReturn(t->parent->managedSelf);
}

int32_t Icall_TransformGetChildCount(void* self) {
    ++g_totalIcallCount;
    auto* t = Unwrap<MockNativeTransform>(self);
    return t ? t->childCount : 0;
}

void Icall_TransformGetPosition(void* self, MockVec3* outPos) {
    ++g_totalIcallCount;
    auto* t = Unwrap<MockNativeTransform>(self);
    if (t && outPos) *outPos = t->pos;
}

void Icall_TransformSetPosition(void* self, const MockVec3* pos) {
    ++g_totalIcallCount;
    auto* t = Unwrap<MockNativeTransform>(self);
    if (!t || !pos) return;
    t->pos = *pos;
    if (t == &g_camTransformNative) {
        RecomputeAutoMatrices(g_mainCamNative);
    }
}

void Icall_TransformGetRotation(void* self, MockQuat* outRot) {
    ++g_totalIcallCount;
    auto* t = Unwrap<MockNativeTransform>(self);
    if (t && outRot) *outRot = t->rot;
}

void Icall_TransformGetLocalPosition(void* self, MockVec3* outPos) {
    ++g_totalIcallCount;
    auto* t = Unwrap<MockNativeTransform>(self);
    if (t && outPos) *outPos = t->localPos;
}

void Icall_TransformGetLocalRotation(void* self, MockQuat* outRot) {
    ++g_totalIcallCount;
    auto* t = Unwrap<MockNativeTransform>(self);
    if (t && outRot) *outRot = t->localRot;
}

void Icall_TransformGetLossyScale(void* self, MockVec3* outScale) {
    ++g_totalIcallCount;
    auto* t = Unwrap<MockNativeTransform>(self);
    if (t && outScale) *outScale = t->scale;
}

uint8_t Icall_RenderTextureIsCreated(void* self) {
    ++g_totalIcallCount;
    auto* rt = Unwrap<MockNativeRenderTexture>(self);
    return rt ? rt->created : 0u;
}

uint8_t Icall_RenderTextureCreate(void* self) {
    ++g_totalIcallCount;
    auto* rt = Unwrap<MockNativeRenderTexture>(self);
    if (!rt) return 0u;
    ++rt->createCalls;
    if (rt->failCreate) return 0u;
    rt->created = 1u;
    return 1u;
}

void* Icall_TextureGetNativeTexturePtr(void* self) {
    ++g_totalIcallCount;
    auto* rt = Unwrap<MockNativeRenderTexture>(self);
    if (!rt || !rt->created) return nullptr;
    return rt->gpuPtr;
}

int32_t Icall_RenderTextureGetWidth(void* self) {
    ++g_totalIcallCount;
    auto* rt = Unwrap<MockNativeRenderTexture>(self);
    return rt ? rt->width : 0;
}

int32_t Icall_RenderTextureGetHeight(void* self) {
    ++g_totalIcallCount;
    auto* rt = Unwrap<MockNativeRenderTexture>(self);
    return rt ? rt->height : 0;
}

} // namespace

// --- IL2CPP Runtime C-API exports ---
MOCK_EXPORT void* il2cpp_domain_get() { return &g_domain; }

MOCK_EXPORT const void** il2cpp_domain_get_assemblies(const void* domain, size_t* size) {
    if (!domain || !size) return nullptr;
    *size = 1u;
    return reinterpret_cast<const void**>(g_assemblies);
}

MOCK_EXPORT const void* il2cpp_assembly_get_image(const void* assembly) {
    return assembly ? static_cast<const MockAssembly*>(assembly)->image : nullptr;
}

MOCK_EXPORT const char* il2cpp_image_get_name(const void* image) {
    return image ? static_cast<const MockImage*>(image)->name : nullptr;
}

MOCK_EXPORT void* il2cpp_class_from_name(const void* image, const char* ns, const char* name) {
    if (!image || !ns || !name) return nullptr;
    if (std::strcmp(ns, "UnityEngine") == 0) {
        if (std::strcmp(name, "Object") == 0) return &g_unityObjectClass;
        if (std::strcmp(name, "Component") == 0) return &g_componentClass;
        if (std::strcmp(name, "Behaviour") == 0) return &g_behaviourClass;
        if (std::strcmp(name, "Camera") == 0) return &g_cameraClass;
        if (std::strcmp(name, "Transform") == 0) return &g_transformClass;
        if (std::strcmp(name, "Texture") == 0) return &g_textureClass;
        if (std::strcmp(name, "RenderTexture") == 0) return &g_renderTextureClass;
        if (std::strcmp(name, "Texture2D") == 0) return &g_texture2dClass;
    }
    return nullptr;
}

MOCK_EXPORT const char* il2cpp_class_get_name(void* klass) {
    return klass ? static_cast<MockClass*>(klass)->name : nullptr;
}
MOCK_EXPORT const char* il2cpp_class_get_namespace(void* klass) {
    return klass ? static_cast<MockClass*>(klass)->ns : nullptr;
}
MOCK_EXPORT void* il2cpp_class_get_parent(void* klass) {
    return klass ? static_cast<MockClass*>(klass)->parent : nullptr;
}
MOCK_EXPORT bool il2cpp_class_is_subclass_of(void* klass, void* baseClass, bool) {
    auto* cur = static_cast<MockClass*>(klass);
    auto* target = static_cast<MockClass*>(baseClass);
    while (cur) {
        if (cur == target) return true;
        cur = cur->parent;
    }
    return false;
}
MOCK_EXPORT void* il2cpp_class_get_field_from_name(void* klass, const char* name) {
    if (klass == &g_unityObjectClass && name && std::strcmp(name, "m_CachedPtr") == 0) {
        return &g_cachedPtrField;
    }
    return nullptr;
}
MOCK_EXPORT size_t il2cpp_field_get_offset(void* field) {
    return field ? static_cast<MockField*>(field)->offset : 0u;
}
MOCK_EXPORT void* il2cpp_object_get_class(void* obj) {
    return obj ? static_cast<MockManagedObject*>(obj)->klass : nullptr;
}
MOCK_EXPORT const wchar_t* il2cpp_string_chars(void* str) {
    return str ? static_cast<MockIl2CppString*>(str)->chars : nullptr;
}
MOCK_EXPORT int32_t il2cpp_string_length(void* str) {
    return str ? static_cast<MockIl2CppString*>(str)->length : 0;
}

MOCK_EXPORT void* il2cpp_array_new(void*, uintptr_t length) {
    g_scratchArray.maxLength = length <= 16u ? length : 16u;
    std::memset(g_scratchArray.items, 0, sizeof(g_scratchArray.items));
    return &g_scratchArray;
}

MOCK_EXPORT uint32_t il2cpp_array_length(void* arr) {
    return arr ? static_cast<uint32_t>(static_cast<MockCameraArray*>(arr)->maxLength) : 0u;
}

MOCK_EXPORT uint32_t il2cpp_gchandle_new(void* obj, bool) {
    if (!obj) return 0u;
    for (uint32_t attempt = 0u; attempt < 63u; ++attempt) {
        const uint32_t slot = ((g_nextGcHandle - 1u + attempt) % 63u) + 1u;
        if (g_gcHandleTargets[slot] == nullptr) {
            g_gcHandleTargets[slot] = obj;
            g_nextGcHandle = (slot % 63u) + 1u;
            return slot;
        }
    }
    return 0u;
}

MOCK_EXPORT void* il2cpp_gchandle_get_target(uint32_t h) {
    return (h > 0u && h < 64u) ? g_gcHandleTargets[h] : nullptr;
}

MOCK_EXPORT void il2cpp_gchandle_free(uint32_t h) {
    if (h > 0u && h < 64u) g_gcHandleTargets[h] = nullptr;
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

    // Always-available version + discovery + hierarchy icalls
    if (std::strcmp(name, "UnityEngine.Application::get_unityVersion") == 0) {
        return reinterpret_cast<void*>(&Icall_ApplicationGetUnityVersion);
    }
    if (std::strcmp(name, "UnityEngine.Camera::GetAllCamerasCount") == 0) {
        return reinterpret_cast<void*>(&Icall_GetAllCamerasCount);
    }
    if (std::strcmp(name, "UnityEngine.Camera::GetAllCamerasImpl") == 0) {
        return reinterpret_cast<void*>(&Icall_GetAllCamerasImpl);
    }
    if (matches("UnityEngine.Camera::get_main")) return reinterpret_cast<void*>(&Icall_CameraGetMain);
    if (matches("UnityEngine.Behaviour::get_isActiveAndEnabled")) return reinterpret_cast<void*>(&Icall_BehaviourGetIsActiveAndEnabled);
    if (matches("UnityEngine.Camera::get_depth")) return reinterpret_cast<void*>(&Icall_CameraGetDepth);
    if (matches("UnityEngine.Camera::get_orthographic")) return reinterpret_cast<void*>(&Icall_CameraGetOrthographic);
    if (matches("UnityEngine.Camera::get_clearFlags")) return reinterpret_cast<void*>(&Icall_CameraGetClearFlags);
    if (matches("UnityEngine.Camera::get_cullingMask")) return reinterpret_cast<void*>(&Icall_CameraGetCullingMask);
    if (matches("UnityEngine.Camera::get_fieldOfView")) return reinterpret_cast<void*>(&Icall_CameraGetFieldOfView);
    if (matches("UnityEngine.Camera::set_fieldOfView")) return reinterpret_cast<void*>(&Icall_CameraSetFieldOfView);
    if (matches("UnityEngine.Component::get_transform")) return reinterpret_cast<void*>(&Icall_ComponentGetTransform);
    if (matches("UnityEngine.Object::GetName")) return reinterpret_cast<void*>(&Icall_ObjectGetName);

    // Transform hierarchy icalls (Unity uses _Injected for vec3/quat on BOTH 2018-2023 and 6000)
    if (matches("UnityEngine.Transform::GetParent")) return reinterpret_cast<void*>(&Icall_TransformGetParent);
    if (matches("UnityEngine.Transform::get_childCount")) return reinterpret_cast<void*>(&Icall_TransformGetChildCount);
    if (std::strcmp(name, "UnityEngine.Transform::get_position_Injected") == 0) return reinterpret_cast<void*>(&Icall_TransformGetPosition);
    if (std::strcmp(name, "UnityEngine.Transform::set_position_Injected") == 0) return reinterpret_cast<void*>(&Icall_TransformSetPosition);
    if (std::strcmp(name, "UnityEngine.Transform::get_rotation_Injected") == 0) return reinterpret_cast<void*>(&Icall_TransformGetRotation);
    if (std::strcmp(name, "UnityEngine.Transform::get_localPosition_Injected") == 0) return reinterpret_cast<void*>(&Icall_TransformGetLocalPosition);
    if (std::strcmp(name, "UnityEngine.Transform::get_localRotation_Injected") == 0) return reinterpret_cast<void*>(&Icall_TransformGetLocalRotation);
    if (std::strcmp(name, "UnityEngine.Transform::get_lossyScale_Injected") == 0) return reinterpret_cast<void*>(&Icall_TransformGetLossyScale);

    // RenderTexture / Texture icalls
    if (!(g_flags & kStripRtLifecycle)) {
        if (matches("UnityEngine.RenderTexture::IsCreated")) return reinterpret_cast<void*>(&Icall_RenderTextureIsCreated);
        if (matches("UnityEngine.RenderTexture::Create")) return reinterpret_cast<void*>(&Icall_RenderTextureCreate);
    }
    if (matches("UnityEngine.Texture::GetNativeTexturePtr")) return reinterpret_cast<void*>(&Icall_TextureGetNativeTexturePtr);
    if (matches("UnityEngine.RenderTexture::get_width")) return reinterpret_cast<void*>(&Icall_RenderTextureGetWidth);
    if (matches("UnityEngine.RenderTexture::get_height")) return reinterpret_cast<void*>(&Icall_RenderTextureGetHeight);

    // Core stereo Camera icalls
    if (!(g_flags & kStripCoreStereo)) {
        if (matches("UnityEngine.Camera::get_nearClipPlane")) return reinterpret_cast<void*>(&Icall_CameraGetNearClip);
        if (matches("UnityEngine.Camera::get_farClipPlane")) return reinterpret_cast<void*>(&Icall_CameraGetFarClip);
        if (matches("UnityEngine.Camera::get_targetTexture")) return reinterpret_cast<void*>(&Icall_CameraGetTargetTexture);
        if (matches("UnityEngine.Camera::set_targetTexture")) return reinterpret_cast<void*>(&Icall_CameraSetTargetTexture);
        if (std::strcmp(name, "UnityEngine.Camera::get_worldToCameraMatrix_Injected") == 0) return reinterpret_cast<void*>(&Icall_CameraGetWorldToCameraMatrix);
        if (std::strcmp(name, "UnityEngine.Camera::set_worldToCameraMatrix_Injected") == 0) return reinterpret_cast<void*>(&Icall_CameraSetWorldToCameraMatrix);
        if (std::strcmp(name, "UnityEngine.Camera::get_projectionMatrix_Injected") == 0) return reinterpret_cast<void*>(&Icall_CameraGetProjectionMatrix);
        if (std::strcmp(name, "UnityEngine.Camera::set_projectionMatrix_Injected") == 0) return reinterpret_cast<void*>(&Icall_CameraSetProjectionMatrix);
        if (matches("UnityEngine.Camera::Render")) return reinterpret_cast<void*>(&Icall_CameraRender);
    }

    if (!(g_flags & kStripResetMatrices)) {
        if (matches("UnityEngine.Camera::ResetWorldToCameraMatrix")) return reinterpret_cast<void*>(&Icall_CameraResetWorldToCameraMatrix);
        if (matches("UnityEngine.Camera::ResetProjectionMatrix")) return reinterpret_cast<void*>(&Icall_CameraResetProjectionMatrix);
    }

    return nullptr;
}

// --- Unity 6000 marshalling callbacks & test controls ---
MOCK_EXPORT void* MockMarshalNativeToManaged(void* nativeObj, void*) {
    return LookupManagedFromNative(nativeObj);
}

MOCK_EXPORT void MockResetScene(uint32_t flags) {
    g_flags = flags;
    g_destroyedIcallCount = 0u;
    g_totalIcallCount = 0u;

#ifdef MOCK_UNITY_6000
    InitString(g_unityVersionStr, L"6000.0.23f1");
#else
    InitString(g_unityVersionStr, L"2022.3.18f1");
#endif

    // Transforms
    g_rootTransformNative = {&g_rootTransformObj, nullptr, {10.0f, 0.0f, 5.0f}, {0, 0, 0, 1}, {10, 0, 5}, {0, 0, 0, 1}, {1, 1, 1}, 1, 1u, {}};
    InitString(g_rootTransformNative.nameStr, L"PlayerRoot");

    g_rigTransformNative = {&g_rigTransformObj, &g_rootTransformNative, {10.5f, 1.6f, 5.0f}, {0, 0, 0, 1}, {0.5f, 1.6f, 0}, {0, 0, 0, 1}, {1, 1, 1}, 1, 1u, {}};
    InitString(g_rigTransformNative.nameStr, L"VRRig");

    g_headTransformNative = {&g_headTransformObj, &g_rigTransformNative, {10.5f, 1.75f, 5.0f}, {0, 0, 0, 1}, {0, 0.15f, 0}, {0, 0, 0, 1}, {1, 1, 1}, 1, 1u, {}};
    InitString(g_headTransformNative.nameStr, L"HeadOffset");

    g_camTransformNative = {&g_camTransformObj, &g_headTransformNative, {10.5f, 1.75f, 5.1f}, {0, 0, 0, 1}, {0, 0, 0.1f}, {0, 0, 0, 1}, {1, 1, 1}, 0, 1u, {}};
    InitString(g_camTransformNative.nameStr, L"MainCamera");

    g_rootTransformObj.cachedPtr = &g_rootTransformNative;
    g_rigTransformObj.cachedPtr = &g_rigTransformNative;
    g_headTransformObj.cachedPtr = &g_headTransformNative;
    g_camTransformObj.cachedPtr = &g_camTransformNative;

    // RenderTextures
    g_leftRtNative = {&g_leftRtObj, 2048, 2048, 1u, 0u, reinterpret_cast<void*>(0x0000A000D3D12001ull), 0u};
    g_rightRtNative = {&g_rightRtObj, 2048, 2048, 0u /*uncreated*/, 0u, reinterpret_cast<void*>(0x0000A000D3D12002ull), 0u};
    g_origRtNative = {&g_origRtObj, 1920, 1080, 1u, 0u, reinterpret_cast<void*>(0x0000A000D3D12009ull), 0u};
    g_failCreateRtNative = {&g_failCreateRtObj, 1024, 1024, 0u, 1u, nullptr, 0u};
    g_tex2dNative = {&g_tex2dObj, 256, 256, 1u, 0u, reinterpret_cast<void*>(0x0000A000D3D11004ull), 0u};

    g_leftRtObj.cachedPtr = &g_leftRtNative;
    g_leftRtAliasObj.cachedPtr = &g_leftRtNative;
    g_rightRtObj.cachedPtr = &g_rightRtNative;
    g_origRtObj.cachedPtr = &g_origRtNative;
    g_failCreateRtObj.cachedPtr = &g_failCreateRtNative;
    g_tex2dObj.cachedPtr = &g_tex2dNative;
    g_plainObj.cachedPtr = &g_leftRtNative;

    // Cameras
    g_mainCamNative = {};
    g_mainCamNative.managedSelf = &g_mainCamObj;
    g_mainCamNative.transform = &g_camTransformNative;
    g_mainCamNative.depth = 0.0f;
    g_mainCamNative.fov = 60.0f;
    g_mainCamNative.nearClip = 0.1f;
    g_mainCamNative.farClip = 1000.0f;
    g_mainCamNative.clearFlags = 1;
    g_mainCamNative.cullingMask = -1;
    g_mainCamNative.activeAndEnabled = 1u;
    InitString(g_mainCamNative.nameStr, L"MainCamera");
    RecomputeAutoMatrices(g_mainCamNative);

    g_uiCamNative = {};
    g_uiCamNative.managedSelf = &g_uiCamObj;
    g_uiCamNative.depth = 10.0f;
    g_uiCamNative.fov = 60.0f;
    g_uiCamNative.nearClip = 0.1f;
    g_uiCamNative.farClip = 100.0f;
    g_uiCamNative.clearFlags = 3;
    g_uiCamNative.cullingMask = 32;
    g_uiCamNative.activeAndEnabled = 1u;
    g_uiCamNative.orthographic = 1u;
    InitString(g_uiCamNative.nameStr, L"UICamera");

    g_offscreenCamNative = {};
    g_offscreenCamNative.managedSelf = &g_offscreenCamObj;
    g_offscreenCamNative.targetTexture = &g_origRtObj;
    g_offscreenCamNative.depth = -1.0f;
    g_offscreenCamNative.fov = 60.0f;
    g_offscreenCamNative.nearClip = 0.1f;
    g_offscreenCamNative.farClip = 500.0f;
    g_offscreenCamNative.clearFlags = 1;
    g_offscreenCamNative.cullingMask = -1;
    g_offscreenCamNative.activeAndEnabled = 1u;
    InitString(g_offscreenCamNative.nameStr, L"MinimapCamera");

    g_inactiveCamNative = {};
    g_inactiveCamNative.managedSelf = &g_inactiveCamObj;
    g_inactiveCamNative.activeAndEnabled = 0u;
    InitString(g_inactiveCamNative.nameStr, L"DisabledCamera");

    g_mainCamObj.cachedPtr = &g_mainCamNative;
    g_uiCamObj.cachedPtr = &g_uiCamNative;
    g_offscreenCamObj.cachedPtr = &g_offscreenCamNative;
    g_inactiveCamObj.cachedPtr = &g_inactiveCamNative;
}

MOCK_EXPORT void* MockGetMainCamera() { return &g_mainCamObj; }
MOCK_EXPORT void* MockGetLeftRt() { return &g_leftRtObj; }
MOCK_EXPORT void* MockGetLeftRtAlias() { return &g_leftRtAliasObj; }
MOCK_EXPORT void* MockGetRightRt() { return &g_rightRtObj; }
MOCK_EXPORT void* MockGetOrigRt() { return &g_origRtObj; }
MOCK_EXPORT void* MockGetFailCreateRt() { return &g_failCreateRtObj; }
MOCK_EXPORT void* MockGetTexture2D() { return &g_tex2dObj; }
MOCK_EXPORT void* MockGetPlainObject() { return &g_plainObj; }
MOCK_EXPORT void* MockGetRigTransform() { return &g_rigTransformObj; }

MOCK_EXPORT void MockSetMainCameraOriginalTarget(void* rtObj) {
    g_mainCamNative.targetTexture = rtObj;
}

MOCK_EXPORT void MockSetMainCameraExplicitMatrices(const MockMat4* view, const MockMat4* proj) {
    if (view) {
        g_mainCamNative.viewMatrix = *view;
        g_mainCamNative.explicitView = 1u;
    }
    if (proj) {
        g_mainCamNative.projMatrix = *proj;
        g_mainCamNative.explicitProj = 1u;
    }
}

MOCK_EXPORT void MockMoveMainCameraAndChangeFov(float newPosX, float newFov) {
    g_camTransformNative.pos.x = newPosX;
    g_mainCamNative.fov = newFov;
    RecomputeAutoMatrices(g_mainCamNative);
}

MOCK_EXPORT void MockMoveRigRoot(float newX, float newY, float newZ) {
    g_rigTransformNative.pos = {newX, newY, newZ};
}

MOCK_EXPORT uint8_t MockMainCameraIsExplicitView() { return g_mainCamNative.explicitView; }
MOCK_EXPORT uint8_t MockMainCameraIsExplicitProj() { return g_mainCamNative.explicitProj; }
MOCK_EXPORT void* MockMainCameraCurrentTarget() { return g_mainCamNative.targetTexture; }
MOCK_EXPORT uint32_t MockMainCameraRenderCalls() { return g_mainCamNative.renderCalls; }
MOCK_EXPORT uint32_t MockMainCameraResetViewCalls() { return g_mainCamNative.resetViewCalls; }
MOCK_EXPORT uint32_t MockMainCameraResetProjCalls() { return g_mainCamNative.resetProjCalls; }
MOCK_EXPORT uint32_t MockRightRtCreateCalls() { return g_rightRtNative.createCalls; }
MOCK_EXPORT uint32_t MockDestroyedIcallCount() { return g_destroyedIcallCount; }
MOCK_EXPORT uint32_t MockTotalIcallCount() { return g_totalIcallCount; }
MOCK_EXPORT void MockGetMainCameraMatrices(MockMat4* outView, MockMat4* outProj) {
    RecomputeAutoMatrices(g_mainCamNative);
    if (outView) *outView = g_mainCamNative.viewMatrix;
    if (outProj) *outProj = g_mainCamNative.projMatrix;
}
MOCK_EXPORT void MockGetRenderedEyeTarget(uint32_t idx, void** outTarget, MockMat4* outView, MockMat4* outProj) {
    if (idx >= 4u) return;
    if (outTarget) *outTarget = g_mainCamNative.renderedTargets[idx];
    if (outView) *outView = g_mainCamNative.renderedViews[idx];
    if (outProj) *outProj = g_mainCamNative.renderedProjs[idx];
}
