// Mock IL2CPP GameAssembly DLL for offline Il2CppDepthTextureDiscovery contract tests.
// Supports Unity 2018-2023 direct and Unity 6000 _Injected ABIs, reversible Camera.depthTextureMode,
// replacement-camera nativePtr swap, Shader.PropertyToID + GetGlobalTexture + GetNativeTexturePtr,
// rejected restore writes, stripped icalls, SEH fault simulation, and GC handle / string alloc tracking.
#include <atomic>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <cwchar>

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <Windows.h>

#define MOCK_EXPORT extern "C" __declspec(dllexport)

namespace {

struct MockDomain { int id; };
struct MockImage { const char* name; };
struct MockAssembly { MockImage* image; };
struct MockField { const char* name; size_t offset; };
struct MockClass {
    const char* ns;
    const char* name;
    MockClass* parent;
    MockField* field;
};

struct MockSpan {
    const void* begin;
    int32_t length;
};

struct MockIl2CppString {
    MockClass* klass;
    void* monitor;
    int32_t length;
    wchar_t chars[128];
};

struct MockNativeCamera {
    int32_t id;
    int32_t depthTextureMode;
    uint32_t setterCalls;
};

struct MockNativeTexture {
    int32_t id;
    void* gpuResourcePtr;
    int32_t width;
    int32_t height;
};

struct MockUnityObject {
    MockClass* klass;
    void* monitor;
    void* cachedPtr;
};

constexpr uint32_t kStripAll = 1u << 0;
constexpr uint32_t kStripGlobalTexturesOnly = 1u << 1;
constexpr uint32_t kRejectSetDepthMode = 1u << 2;
constexpr uint32_t kRejectRestoreWriteOnly = 1u << 3;
constexpr uint32_t kFaultOnGetDepthMode = 1u << 4;
constexpr uint32_t kFaultOnGetGlobalTexture = 1u << 5;
constexpr uint32_t kNoBoundGlobalTextures = 1u << 6;

MockDomain g_domain{1};
MockImage g_coreImage{"UnityEngine.CoreModule.dll"};
MockAssembly g_coreAssembly{&g_coreImage};
const MockAssembly* g_assemblies[] = { &g_coreAssembly };

MockField g_cachedPtrField{"m_CachedPtr", offsetof(MockUnityObject, cachedPtr)};
MockClass g_objectClass{"UnityEngine", "Object", nullptr, &g_cachedPtrField};
MockClass g_componentClass{"UnityEngine", "Component", &g_objectClass, nullptr};
MockClass g_behaviourClass{"UnityEngine", "Behaviour", &g_componentClass, nullptr};
MockClass g_cameraClass{"UnityEngine", "Camera", &g_behaviourClass, nullptr};
MockClass g_textureClass{"UnityEngine", "Texture", &g_objectClass, nullptr};
MockClass g_renderTextureClass{"UnityEngine", "RenderTexture", &g_textureClass, nullptr};
MockClass g_nonCameraClass{"UnityEngine", "Transform", &g_componentClass, nullptr};

MockNativeCamera g_nativeCamMain{1, 0, 0};
MockNativeCamera g_nativeCamOverlay{2, 1, 0};
MockNativeCamera g_nativeCamReplacement{3, 2, 0};

MockUnityObject g_camMain{&g_cameraClass, nullptr, &g_nativeCamMain};
MockUnityObject g_camOverlay{&g_cameraClass, nullptr, &g_nativeCamOverlay};
MockUnityObject g_wrongTypeObj{&g_nonCameraClass, nullptr, &g_nativeCamMain};

MockNativeTexture g_nativeDepthTex{10, reinterpret_cast<void*>(0xDEADBEEF0001ull), 1920, 1080};
MockNativeTexture g_nativeMotionTex{11, reinterpret_cast<void*>(0xDEADBEEF0002ull), 1920, 1080};
MockUnityObject g_depthTexObj{&g_renderTextureClass, nullptr, &g_nativeDepthTex};
MockUnityObject g_motionTexObj{&g_renderTextureClass, nullptr, &g_nativeMotionTex};

constexpr size_t kMaxExtraCams = 40u;
MockNativeCamera g_extraNativeCams[kMaxExtraCams]{};
MockUnityObject g_extraCamObjs[kMaxExtraCams]{};

constexpr size_t kMaxGcSlots = 128u;
MockUnityObject* g_gcSlots[kMaxGcSlots]{};
std::atomic<uint32_t> g_activeGcHandles{0u};
std::atomic<uint32_t> g_freeGcHandleCalls{0u};
std::atomic<uint32_t> g_stringNewCalls{0u};
std::atomic<uint32_t> g_propertyToIdCalls{0u};

MockIl2CppString g_stringPool[8]{};
uint32_t g_stringCursor = 0u;
uint32_t g_flags = 0u;
using ReentrancyHookFn = void(__cdecl*)();
ReentrancyHookFn g_reentrancyHook = nullptr;

constexpr int32_t kDepthPropId = 401;
constexpr int32_t kMotionPropId = 402;

MockNativeCamera* ResolveCameraNative(void* arg) noexcept {
    if (!arg) return nullptr;
#ifdef MOCK_UNITY_6000
    return static_cast<MockNativeCamera*>(arg);
#else
    auto* obj = static_cast<MockUnityObject*>(arg);
    return static_cast<MockNativeCamera*>(obj->cachedPtr);
#endif
}

MockNativeTexture* ResolveTextureNative(void* arg) noexcept {
    if (!arg) return nullptr;
#ifdef MOCK_UNITY_6000
    return static_cast<MockNativeTexture*>(arg);
#else
    auto* obj = static_cast<MockUnityObject*>(arg);
    return static_cast<MockNativeTexture*>(obj->cachedPtr);
#endif
}

int32_t Icall_Camera_GetDepthTextureMode(void* camArg) {
    if (g_reentrancyHook) g_reentrancyHook();
    if (g_flags & kFaultOnGetDepthMode) {
        volatile int* bad = nullptr;
        (void)*bad;
    }
    auto* cam = ResolveCameraNative(camArg);
    return cam ? cam->depthTextureMode : 0;
}

void Icall_Camera_SetDepthTextureMode(void* camArg, int32_t value) {
    auto* cam = ResolveCameraNative(camArg);
    if (!cam) return;
    cam->setterCalls++;
    if (g_flags & kRejectSetDepthMode) {
        return;
    }
    if ((g_flags & kRejectRestoreWriteOnly) && value == 0) {
        return;
    }
    cam->depthTextureMode = value;
}

#ifdef MOCK_UNITY_6000
int32_t Icall_Shader_PropertyToIdInjected(const MockSpan* span) {
    if (g_reentrancyHook) g_reentrancyHook();
    g_propertyToIdCalls.fetch_add(1u, std::memory_order_relaxed);
    if (!span || !span->begin || span->length <= 0) return 0;
    const auto* w = static_cast<const wchar_t*>(span->begin);
    if (span->length == 19 && std::wcsncmp(w, L"_CameraDepthTexture", 19) == 0) return kDepthPropId;
    if (span->length == 27 && std::wcsncmp(w, L"_CameraMotionVectorsTexture", 27) == 0) return kMotionPropId;
    return 0;
}
#else
int32_t Icall_Shader_PropertyToIdDirect(MockIl2CppString* str) {
    if (g_reentrancyHook) g_reentrancyHook();
    g_propertyToIdCalls.fetch_add(1u, std::memory_order_relaxed);
    if (!str || str->length <= 0) return 0;
    if (str->length == 19 && std::wcsncmp(str->chars, L"_CameraDepthTexture", 19) == 0) return kDepthPropId;
    if (str->length == 27 && std::wcsncmp(str->chars, L"_CameraMotionVectorsTexture", 27) == 0) return kMotionPropId;
    return 0;
}
#endif

void* Icall_Shader_GetGlobalTexture(int32_t propId) {
    if (g_flags & kFaultOnGetGlobalTexture) {
        volatile int* bad = nullptr;
        (void)*bad;
    }
    if (g_flags & kNoBoundGlobalTextures) {
        return nullptr;
    }
    if (propId == kDepthPropId) {
#ifdef MOCK_UNITY_6000
        return &g_nativeDepthTex;
#else
        return &g_depthTexObj;
#endif
    }
    if (propId == kMotionPropId) {
#ifdef MOCK_UNITY_6000
        return &g_nativeMotionTex;
#else
        return &g_motionTexObj;
#endif
    }
    return nullptr;
}

void* Icall_Texture_GetNativeTexturePtr(void* texArg) {
    auto* tex = ResolveTextureNative(texArg);
    return tex ? tex->gpuResourcePtr : nullptr;
}

int32_t Icall_Texture_GetDataWidth(void* texArg) {
    auto* tex = ResolveTextureNative(texArg);
    return tex ? tex->width : 0;
}

int32_t Icall_Texture_GetDataHeight(void* texArg) {
    auto* tex = ResolveTextureNative(texArg);
    return tex ? tex->height : 0;
}

} // namespace

// --- Minimal IL2CPP runtime exports ---
MOCK_EXPORT MockDomain* il2cpp_domain_get() { return &g_domain; }
MOCK_EXPORT const MockAssembly** il2cpp_domain_get_assemblies(const MockDomain*, size_t* size) {
    if (size) *size = 1u;
    return g_assemblies;
}
MOCK_EXPORT const MockImage* il2cpp_assembly_get_image(const MockAssembly* a) { return a ? a->image : nullptr; }
MOCK_EXPORT const char* il2cpp_image_get_name(const MockImage* img) { return img ? img->name : nullptr; }
MOCK_EXPORT MockClass* il2cpp_class_from_name(const MockImage*, const char* ns, const char* name) {
    if (!ns || !name || std::strcmp(ns, "UnityEngine") != 0) return nullptr;
    if (std::strcmp(name, "Object") == 0) return &g_objectClass;
    if (std::strcmp(name, "Camera") == 0) return &g_cameraClass;
    if (std::strcmp(name, "Texture") == 0) return &g_textureClass;
    return nullptr;
}
MOCK_EXPORT const char* il2cpp_class_get_name(MockClass* c) { return c ? c->name : nullptr; }
MOCK_EXPORT const char* il2cpp_class_get_namespace(MockClass* c) { return c ? c->ns : nullptr; }
MOCK_EXPORT MockClass* il2cpp_class_get_parent(MockClass* c) { return c ? c->parent : nullptr; }
MOCK_EXPORT bool il2cpp_class_is_subclass_of(MockClass* cand, MockClass* base, bool) {
    for (MockClass* cur = cand; cur != nullptr; cur = cur->parent) {
        if (cur == base) return true;
    }
    return false;
}
MOCK_EXPORT MockField* il2cpp_class_get_field_from_name(MockClass* c, const char* name) {
    if (c == &g_objectClass && name && std::strcmp(name, "m_CachedPtr") == 0) return &g_cachedPtrField;
    return nullptr;
}
MOCK_EXPORT size_t il2cpp_field_get_offset(MockField* f) { return f ? f->offset : 0u; }
MOCK_EXPORT MockClass* il2cpp_object_get_class(MockUnityObject* o) { return o ? o->klass : nullptr; }

MOCK_EXPORT uint32_t il2cpp_gchandle_new(MockUnityObject* obj, bool) {
    for (size_t i = 0u; i < kMaxGcSlots; ++i) {
        if (g_gcSlots[i] == nullptr) {
            g_gcSlots[i] = obj;
            g_activeGcHandles.fetch_add(1u, std::memory_order_relaxed);
            return static_cast<uint32_t>(i + 1u);
        }
    }
    return 0u;
}
MOCK_EXPORT MockUnityObject* il2cpp_gchandle_get_target(uint32_t h) {
    if (h == 0u || h > kMaxGcSlots) return nullptr;
    return g_gcSlots[h - 1u];
}
MOCK_EXPORT void il2cpp_gchandle_free(uint32_t h) {
    g_freeGcHandleCalls.fetch_add(1u, std::memory_order_relaxed);
    if (h == 0u || h > kMaxGcSlots) return;
    if (g_gcSlots[h - 1u] != nullptr) {
        g_gcSlots[h - 1u] = nullptr;
        g_activeGcHandles.fetch_sub(1u, std::memory_order_relaxed);
    }
}

MOCK_EXPORT MockIl2CppString* il2cpp_string_new(const char* utf8) {
    g_stringNewCalls.fetch_add(1u, std::memory_order_relaxed);
    if (!utf8) return nullptr;
    MockIl2CppString& s = g_stringPool[g_stringCursor++ & 7u];
    s.klass = nullptr;
    s.monitor = nullptr;
    int32_t len = 0;
    while (utf8[len] != '\0' && len < 127) {
        s.chars[len] = static_cast<wchar_t>(static_cast<unsigned char>(utf8[len]));
        ++len;
    }
    s.chars[len] = L'\0';
    s.length = len;
    return &s;
}

MOCK_EXPORT void* il2cpp_resolve_icall(const char* name) {
    if (!name || (g_flags & kStripAll)) return nullptr;

#ifdef MOCK_UNITY_6000
    if (std::strcmp(name, "UnityEngine.Camera::get_depthTextureMode_Injected") == 0)
        return reinterpret_cast<void*>(&Icall_Camera_GetDepthTextureMode);
    if (std::strcmp(name, "UnityEngine.Camera::set_depthTextureMode_Injected") == 0)
        return reinterpret_cast<void*>(&Icall_Camera_SetDepthTextureMode);
    if (!(g_flags & kStripGlobalTexturesOnly)) {
        if (std::strcmp(name, "UnityEngine.Shader::PropertyToID_Injected") == 0)
            return reinterpret_cast<void*>(&Icall_Shader_PropertyToIdInjected);
        if (std::strcmp(name, "UnityEngine.Shader::GetGlobalTextureImpl_Injected") == 0)
            return reinterpret_cast<void*>(&Icall_Shader_GetGlobalTexture);
        if (std::strcmp(name, "UnityEngine.Texture::GetNativeTexturePtr_Injected") == 0)
            return reinterpret_cast<void*>(&Icall_Texture_GetNativeTexturePtr);
        if (std::strcmp(name, "UnityEngine.Texture::GetDataWidth_Injected") == 0)
            return reinterpret_cast<void*>(&Icall_Texture_GetDataWidth);
        if (std::strcmp(name, "UnityEngine.Texture::GetDataHeight_Injected") == 0)
            return reinterpret_cast<void*>(&Icall_Texture_GetDataHeight);
    }
#else
    if (std::strcmp(name, "UnityEngine.Camera::get_depthTextureMode") == 0)
        return reinterpret_cast<void*>(&Icall_Camera_GetDepthTextureMode);
    if (std::strcmp(name, "UnityEngine.Camera::set_depthTextureMode") == 0)
        return reinterpret_cast<void*>(&Icall_Camera_SetDepthTextureMode);
    if (!(g_flags & kStripGlobalTexturesOnly)) {
        if (std::strcmp(name, "UnityEngine.Shader::PropertyToID") == 0)
            return reinterpret_cast<void*>(&Icall_Shader_PropertyToIdDirect);
        if (std::strcmp(name, "UnityEngine.Shader::GetGlobalTextureImpl") == 0)
            return reinterpret_cast<void*>(&Icall_Shader_GetGlobalTexture);
        if (std::strcmp(name, "UnityEngine.Texture::GetNativeTexturePtr") == 0)
            return reinterpret_cast<void*>(&Icall_Texture_GetNativeTexturePtr);
        if (std::strcmp(name, "UnityEngine.Texture::GetDataWidth") == 0)
            return reinterpret_cast<void*>(&Icall_Texture_GetDataWidth);
        if (std::strcmp(name, "UnityEngine.Texture::GetDataHeight") == 0)
            return reinterpret_cast<void*>(&Icall_Texture_GetDataHeight);
    }
#endif
    return nullptr;
}

// --- Test controls ---
MOCK_EXPORT void MockResetState(uint32_t flags) {
    g_flags = flags;
    g_reentrancyHook = nullptr;
    std::memset(g_gcSlots, 0, sizeof(g_gcSlots));
    g_activeGcHandles.store(0u, std::memory_order_relaxed);
    g_freeGcHandleCalls.store(0u, std::memory_order_relaxed);
    g_stringNewCalls.store(0u, std::memory_order_relaxed);
    g_propertyToIdCalls.store(0u, std::memory_order_relaxed);
    g_stringCursor = 0u;

    g_nativeCamMain = { 1, 0, 0 };
    g_nativeCamOverlay = { 2, 1, 0 };
    g_nativeCamReplacement = { 3, 2, 0 };
    g_camMain = { &g_cameraClass, nullptr, &g_nativeCamMain };
    g_camOverlay = { &g_cameraClass, nullptr, &g_nativeCamOverlay };
    g_wrongTypeObj = { &g_nonCameraClass, nullptr, &g_nativeCamMain };

    g_nativeDepthTex = { 10, reinterpret_cast<void*>(0xDEADBEEF0001ull), 1920, 1080 };
    g_nativeMotionTex = { 11, reinterpret_cast<void*>(0xDEADBEEF0002ull), 1920, 1080 };
    g_depthTexObj = { &g_renderTextureClass, nullptr, &g_nativeDepthTex };
    g_motionTexObj = { &g_renderTextureClass, nullptr, &g_nativeMotionTex };

    for (size_t i = 0u; i < kMaxExtraCams; ++i) {
        g_extraNativeCams[i] = { static_cast<int32_t>(100 + i), 0, 0 };
        g_extraCamObjs[i] = { &g_cameraClass, nullptr, &g_extraNativeCams[i] };
    }
}

MOCK_EXPORT void MockSetFlags(uint32_t flags) { g_flags = flags; }
MOCK_EXPORT void MockSetReentrancyHook(ReentrancyHookFn hook) { g_reentrancyHook = hook; }
MOCK_EXPORT void* MockGetMainCamera() { return &g_camMain; }
MOCK_EXPORT void* MockGetOverlayCamera() { return &g_camOverlay; }
MOCK_EXPORT void* MockGetWrongTypeObject() { return &g_wrongTypeObj; }
MOCK_EXPORT void* MockGetExtraCamera(size_t idx) { return (idx < kMaxExtraCams) ? &g_extraCamObjs[idx] : nullptr; }
MOCK_EXPORT void MockDestroyMainCamera() { g_camMain.cachedPtr = nullptr; }
MOCK_EXPORT void MockReplaceMainCameraNativePtr() { g_camMain.cachedPtr = &g_nativeCamReplacement; }
MOCK_EXPORT int32_t MockGetReplacementCameraMode() { return g_nativeCamReplacement.depthTextureMode; }
MOCK_EXPORT uint32_t MockGetReplacementSetterCalls() { return g_nativeCamReplacement.setterCalls; }
MOCK_EXPORT uint32_t MockActiveGcHandles() { return g_activeGcHandles.load(std::memory_order_relaxed); }
MOCK_EXPORT uint32_t MockFreeGcHandleCalls() { return g_freeGcHandleCalls.load(std::memory_order_relaxed); }
MOCK_EXPORT uint32_t MockStringNewCalls() { return g_stringNewCalls.load(std::memory_order_relaxed); }
MOCK_EXPORT uint32_t MockPropertyToIdCalls() { return g_propertyToIdCalls.load(std::memory_order_relaxed); }
MOCK_EXPORT void* MockMarshalNativeToManaged(void* nativePtr, void*) {
    if (nativePtr == &g_nativeDepthTex) return &g_depthTexObj;
    if (nativePtr == &g_nativeMotionTex) return &g_motionTexObj;
    return nullptr;
}
