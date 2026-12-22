// Mock IL2CPP GameAssembly DLL for offline Il2CppCanvasDiscovery contract tests.
// Supports Unity 2018-2023 direct and Unity 6000 _Injected marshalled ABIs:
// ScreenSpaceOverlay / ScreenSpaceCamera / WorldSpace / nested child Canvas,
// pre-existing worldCamera preservation, mid-session Canvas & Camera destruction,
// partial mutation rejection rollback, stripped icalls, and GC handle leak tracking.
#include <cstddef>
#include <cstdint>
#include <cstring>

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <Windows.h>

#define MOCK_EXPORT extern "C" __declspec(dllexport)

namespace {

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

struct MockNativeCamera {
    MockManagedObject* managedSelf;
    int id;
};

struct MockNativeCanvas {
    MockManagedObject* managedSelf;
    int32_t renderMode; // 0=Overlay, 1=Camera, 2=WorldSpace
    MockManagedObject* worldCamera; // stored as managed wrapper
    float planeDistance;
    uint8_t isRootCanvas;
    uint8_t isActiveAndEnabled;
    MockIl2CppString nameStr;
};

constexpr uint32_t kStripAll = 1u << 0;
constexpr uint32_t kStripSetters = 1u << 1;
constexpr uint32_t kStripPlaneDistanceSetter = 1u << 2;
constexpr uint32_t kRejectRenderModeChange = 1u << 3;
constexpr uint32_t kDestroyCanvasOnSetRenderMode = 1u << 4;
constexpr uint32_t kDestroyCanvasOnSetPlaneDistance = 1u << 5;
constexpr uint32_t kRejectRestoreRenderMode = 1u << 6;

MockDomain g_domain{1};
MockImage g_coreImage{"UnityEngine.CoreModule.dll"};
MockImage g_uiImage{"UnityEngine.UIModule.dll"};
MockAssembly g_coreAssembly{&g_coreImage};
MockAssembly g_uiAssembly{&g_uiImage};
const MockAssembly* g_assemblies[] = {&g_coreAssembly, &g_uiAssembly};

MockClass g_systemObjectClass{"System", "Object", nullptr};
MockClass g_unityObjectClass{"UnityEngine", "Object", &g_systemObjectClass};
MockClass g_componentClass{"UnityEngine", "Component", &g_unityObjectClass};
MockClass g_behaviourClass{"UnityEngine", "Behaviour", &g_componentClass};
MockClass g_cameraClass{"UnityEngine", "Camera", &g_behaviourClass};
MockClass g_canvasClass{"UnityEngine", "Canvas", &g_behaviourClass};
MockClass g_plainClass{"Game", "PlainObject", &g_systemObjectClass};

MockField g_cachedPtrField{"m_CachedPtr", offsetof(MockManagedObject, cachedPtr)};

MockNativeCamera g_uiCam1Native{};
MockNativeCamera g_uiCam2Native{};
MockNativeCamera g_origCamNative{};

MockManagedObject g_uiCam1Obj{&g_cameraClass, nullptr, &g_uiCam1Native};
MockManagedObject g_uiCam2Obj{&g_cameraClass, nullptr, &g_uiCam2Native};
MockManagedObject g_origCamObj{&g_cameraClass, nullptr, &g_origCamNative};

MockNativeCanvas g_overlayHudNative{};
MockNativeCanvas g_overlayWithOrigCamNative{};
MockNativeCanvas g_nestedChildNative{};
MockNativeCanvas g_worldSpaceNative{};

MockManagedObject g_overlayHudObj{&g_canvasClass, nullptr, &g_overlayHudNative};
MockManagedObject g_overlayWithOrigCamObj{&g_canvasClass, nullptr, &g_overlayWithOrigCamNative};
MockManagedObject g_nestedChildObj{&g_canvasClass, nullptr, &g_nestedChildNative};
MockManagedObject g_worldSpaceObj{&g_canvasClass, nullptr, &g_worldSpaceNative};
MockManagedObject g_destroyedCanvasObj{&g_canvasClass, nullptr, nullptr};
MockManagedObject g_plainObj{&g_plainClass, nullptr, &g_uiCam1Native};

void* g_gcHandles[128]{};
uint32_t g_nextGcSlot = 1u;
uint32_t g_activeGcHandles = 0u;

uint32_t g_flags = 0u;
uint32_t g_deadIcallCount = 0u;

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
    if (nativePtr == &g_uiCam1Native) return &g_uiCam1Obj;
    if (nativePtr == &g_uiCam2Native) return &g_uiCam2Obj;
    if (nativePtr == &g_origCamNative) return &g_origCamObj;
    if (nativePtr == &g_overlayHudNative) return &g_overlayHudObj;
    if (nativePtr == &g_overlayWithOrigCamNative) return &g_overlayWithOrigCamObj;
    if (nativePtr == &g_nestedChildNative) return &g_nestedChildObj;
    if (nativePtr == &g_worldSpaceNative) return &g_worldSpaceObj;
    return nullptr;
}

MockNativeCanvas* UnwrapCanvas(void* self) noexcept {
    if (!self) return nullptr;
#ifdef MOCK_UNITY_6000
    auto* c = static_cast<MockNativeCanvas*>(self);
    if (!c->managedSelf || !c->managedSelf->cachedPtr) {
        ++g_deadIcallCount;
        return nullptr;
    }
    return c;
#else
    auto* obj = static_cast<MockManagedObject*>(self);
    if (!obj->cachedPtr) {
        ++g_deadIcallCount;
        return nullptr;
    }
    return static_cast<MockNativeCanvas*>(obj->cachedPtr);
#endif
}

// --- Icalls ---
int32_t Icall_GetRenderMode(void* self) {
    auto* c = UnwrapCanvas(self);
    return c ? c->renderMode : -1;
}

void Icall_SetRenderMode(void* self, int32_t mode) {
    auto* c = UnwrapCanvas(self);
    if (!c) return;
    if (g_flags & kDestroyCanvasOnSetRenderMode) {
        if (c->managedSelf) c->managedSelf->cachedPtr = nullptr;
        return;
    }
    if ((g_flags & kRejectRenderModeChange) && mode == 1) {
        return; // Simulate Unity rejecting the forward mode transition
    }
    if ((g_flags & kRejectRestoreRenderMode) && mode == 0) {
        return; // Simulate Unity rejecting the restore mode transition
    }
    c->renderMode = mode;
}

void* Icall_GetWorldCamera(void* self) {
    auto* c = UnwrapCanvas(self);
    if (!c || !c->worldCamera) return nullptr;
#ifdef MOCK_UNITY_6000
    return c->worldCamera->cachedPtr;
#else
    return c->worldCamera;
#endif
}

void Icall_SetWorldCamera(void* self, void* cam) {
    auto* c = UnwrapCanvas(self);
    if (!c) return;
    if (!cam) {
        c->worldCamera = nullptr;
        return;
    }
#ifdef MOCK_UNITY_6000
    MockManagedObject* camObj = LookupManagedFromNative(cam);
    if (!camObj || !camObj->cachedPtr) {
        ++g_deadIcallCount;
        return;
    }
    c->worldCamera = camObj;
#else
    auto* camObj = static_cast<MockManagedObject*>(cam);
    if (!camObj->cachedPtr) {
        ++g_deadIcallCount;
        return;
    }
    c->worldCamera = camObj;
#endif
}

float Icall_GetPlaneDistance(void* self) {
    auto* c = UnwrapCanvas(self);
    return c ? c->planeDistance : 0.0f;
}

void Icall_SetPlaneDistance(void* self, float dist) {
    auto* c = UnwrapCanvas(self);
    if (!c) return;
    if (g_flags & kDestroyCanvasOnSetPlaneDistance) {
        if (c->managedSelf) c->managedSelf->cachedPtr = nullptr;
        return;
    }
    c->planeDistance = dist;
}

uint8_t Icall_GetIsRootCanvas(void* self) {
    auto* c = UnwrapCanvas(self);
    return c ? c->isRootCanvas : 0u;
}

uint8_t Icall_GetIsActiveAndEnabled(void* self) {
    auto* c = UnwrapCanvas(self);
    return c ? c->isActiveAndEnabled : 0u;
}

MockIl2CppString* Icall_GetObjectName(void* self) {
    auto* c = UnwrapCanvas(self);
    return c ? &c->nameStr : nullptr;
}

} // namespace

// --- IL2CPP Runtime C-API exports ---
MOCK_EXPORT void* il2cpp_domain_get() { return &g_domain; }
MOCK_EXPORT const void** il2cpp_domain_get_assemblies(const void* domain, size_t* size) {
    if (!domain || !size) return nullptr;
    *size = 2u;
    return reinterpret_cast<const void**>(g_assemblies);
}
MOCK_EXPORT const void* il2cpp_assembly_get_image(const void* a) { return a ? static_cast<const MockAssembly*>(a)->image : nullptr; }
MOCK_EXPORT const char* il2cpp_image_get_name(const void* i) { return i ? static_cast<const MockImage*>(i)->name : nullptr; }
MOCK_EXPORT void* il2cpp_class_from_name(const void* img, const char* ns, const char* name) {
    if (!img || !ns || !name) return nullptr;
    if (std::strcmp(ns, "UnityEngine") == 0) {
        if (img == &g_coreImage) {
            if (std::strcmp(name, "Object") == 0) return &g_unityObjectClass;
            if (std::strcmp(name, "Component") == 0) return &g_componentClass;
            if (std::strcmp(name, "Behaviour") == 0) return &g_behaviourClass;
            if (std::strcmp(name, "Camera") == 0) return &g_cameraClass;
        }
        if (img == &g_uiImage && std::strcmp(name, "Canvas") == 0) {
            return &g_canvasClass;
        }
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

MOCK_EXPORT uint32_t il2cpp_gchandle_new(void* obj, bool) {
    if (!obj) return 0u;
    for (uint32_t a = 0u; a < 127u; ++a) {
        const uint32_t slot = ((g_nextGcSlot - 1u + a) % 127u) + 1u;
        if (g_gcHandles[slot] == nullptr) {
            g_gcHandles[slot] = obj;
            g_nextGcSlot = (slot % 127u) + 1u;
            ++g_activeGcHandles;
            return slot;
        }
    }
    return 0u;
}
MOCK_EXPORT void* il2cpp_gchandle_get_target(uint32_t h) { return (h > 0u && h < 128u) ? g_gcHandles[h] : nullptr; }
MOCK_EXPORT void il2cpp_gchandle_free(uint32_t h) {
    if (h > 0u && h < 128u && g_gcHandles[h] != nullptr) {
        g_gcHandles[h] = nullptr;
        if (g_activeGcHandles > 0u) --g_activeGcHandles;
    }
}

MOCK_EXPORT void* il2cpp_resolve_icall(const char* name) {
    if (!name || (g_flags & kStripAll)) return nullptr;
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

    if (matches("UnityEngine.Canvas::get_renderMode")) return reinterpret_cast<void*>(&Icall_GetRenderMode);
    if (matches("UnityEngine.Canvas::get_worldCamera")) return reinterpret_cast<void*>(&Icall_GetWorldCamera);
    if (matches("UnityEngine.Canvas::get_planeDistance")) return reinterpret_cast<void*>(&Icall_GetPlaneDistance);
    if (matches("UnityEngine.Canvas::get_isRootCanvas")) return reinterpret_cast<void*>(&Icall_GetIsRootCanvas);
    if (matches("UnityEngine.Behaviour::get_isActiveAndEnabled")) return reinterpret_cast<void*>(&Icall_GetIsActiveAndEnabled);
    if (matches("UnityEngine.Object::GetName")) return reinterpret_cast<void*>(&Icall_GetObjectName);

    if (!(g_flags & kStripSetters)) {
        if (matches("UnityEngine.Canvas::set_renderMode")) return reinterpret_cast<void*>(&Icall_SetRenderMode);
        if (matches("UnityEngine.Canvas::set_worldCamera")) return reinterpret_cast<void*>(&Icall_SetWorldCamera);
        if (!(g_flags & kStripPlaneDistanceSetter) && matches("UnityEngine.Canvas::set_planeDistance")) {
            return reinterpret_cast<void*>(&Icall_SetPlaneDistance);
        }
    }
    return nullptr;
}

// --- Test controls ---
MOCK_EXPORT void* MockMarshalNativeToManaged(void* nativePtr, void*) {
    return LookupManagedFromNative(nativePtr);
}

MOCK_EXPORT void MockResetState(uint32_t flags) {
    g_flags = flags;
    g_deadIcallCount = 0u;

    g_uiCam1Native = {&g_uiCam1Obj, 1};
    g_uiCam2Native = {&g_uiCam2Obj, 2};
    g_origCamNative = {&g_origCamObj, 3};
    g_uiCam1Obj.cachedPtr = &g_uiCam1Native;
    g_uiCam2Obj.cachedPtr = &g_uiCam2Native;
    g_origCamObj.cachedPtr = &g_origCamNative;

    g_overlayHudNative = {&g_overlayHudObj, 0 /*Overlay*/, nullptr, 100.0f, 1u, 1u, {}};
    InitString(g_overlayHudNative.nameStr, L"HUDCanvas");
    g_overlayHudObj.cachedPtr = &g_overlayHudNative;

    g_overlayWithOrigCamNative = {&g_overlayWithOrigCamObj, 0 /*Overlay*/, &g_origCamObj, 50.0f, 1u, 1u, {}};
    InitString(g_overlayWithOrigCamNative.nameStr, L"MenuCanvas");
    g_overlayWithOrigCamObj.cachedPtr = &g_overlayWithOrigCamNative;

    g_nestedChildNative = {&g_nestedChildObj, 0 /*Overlay*/, nullptr, 100.0f, 0u /*not root*/, 1u, {}};
    InitString(g_nestedChildNative.nameStr, L"NestedCanvas");
    g_nestedChildObj.cachedPtr = &g_nestedChildNative;

    g_worldSpaceNative = {&g_worldSpaceObj, 2 /*WorldSpace*/, &g_origCamObj, 10.0f, 1u, 1u, {}};
    InitString(g_worldSpaceNative.nameStr, L"WorldCanvas");
    g_worldSpaceObj.cachedPtr = &g_worldSpaceNative;

    g_destroyedCanvasObj.cachedPtr = nullptr;
    g_plainObj.cachedPtr = &g_uiCam1Native;
}

MOCK_EXPORT void MockSetFlags(uint32_t flags) { g_flags = flags; }
MOCK_EXPORT void MockDestroyObject(void* managedObj) {
    if (managedObj) static_cast<MockManagedObject*>(managedObj)->cachedPtr = nullptr;
}

MOCK_EXPORT void* MockGetOverlayHud() { return &g_overlayHudObj; }
MOCK_EXPORT void* MockGetOverlayWithOrigCam() { return &g_overlayWithOrigCamObj; }
MOCK_EXPORT void* MockGetNestedChild() { return &g_nestedChildObj; }
MOCK_EXPORT void* MockGetWorldSpace() { return &g_worldSpaceObj; }
MOCK_EXPORT void* MockGetDestroyedCanvas() { return &g_destroyedCanvasObj; }
MOCK_EXPORT void* MockGetPlainObject() { return &g_plainObj; }
MOCK_EXPORT void* MockGetUiCam1() { return &g_uiCam1Obj; }
MOCK_EXPORT void* MockGetUiCam2() { return &g_uiCam2Obj; }
MOCK_EXPORT void* MockGetOrigCam() { return &g_origCamObj; }
MOCK_EXPORT uint32_t MockActiveGcHandles() { return g_activeGcHandles; }
MOCK_EXPORT uint32_t MockDeadIcallCount() { return g_deadIcallCount; }
