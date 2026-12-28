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

#include "MockIl2CppDomain.h"
#include "MockIl2CppIcalls.h"
#define MOCK_HANDLE_CAPACITY 128u
#define MOCK_REUSE_FIRST_HANDLE
#include "MockIl2CppHandles.h"

namespace {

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

constexpr uint32_t kStripAll = 1u << 0;
constexpr uint32_t kStripGlobalTexturesOnly = 1u << 1;
constexpr uint32_t kRejectSetDepthMode = 1u << 2;
constexpr uint32_t kRejectRestoreWriteOnly = 1u << 3;
constexpr uint32_t kFaultOnGetDepthMode = 1u << 4;
constexpr uint32_t kFaultOnGetGlobalTexture = 1u << 5;
constexpr uint32_t kNoBoundGlobalTextures = 1u << 6;

MockNativeCamera g_nativeCamMain{1, 0, 0};
MockNativeCamera g_nativeCamOverlay{2, 1, 0};
MockNativeCamera g_nativeCamReplacement{3, 2, 0};

MockManagedObject g_camMain{&g_cameraClass, nullptr, &g_nativeCamMain};
MockManagedObject g_camOverlay{&g_cameraClass, nullptr, &g_nativeCamOverlay};
MockManagedObject g_wrongTypeObj{&g_transformClass, nullptr, &g_nativeCamMain};

MockNativeTexture g_nativeDepthTex{10, reinterpret_cast<void*>(0xDEADBEEF0001ull), 1920, 1080};
MockNativeTexture g_nativeMotionTex{11, reinterpret_cast<void*>(0xDEADBEEF0002ull), 1920, 1080};
MockManagedObject g_depthTexObj{&g_renderTextureClass, nullptr, &g_nativeDepthTex};
MockManagedObject g_motionTexObj{&g_renderTextureClass, nullptr, &g_nativeMotionTex};

constexpr size_t kMaxExtraCams = 40u;
MockNativeCamera g_extraNativeCams[kMaxExtraCams]{};
MockManagedObject g_extraCamObjs[kMaxExtraCams]{};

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
    auto* obj = static_cast<MockManagedObject*>(arg);
    return static_cast<MockNativeCamera*>(obj->cachedPtr);
#endif
}

MockNativeTexture* ResolveTextureNative(void* arg) noexcept {
    if (!arg) return nullptr;
#ifdef MOCK_UNITY_6000
    return static_cast<MockNativeTexture*>(arg);
#else
    auto* obj = static_cast<MockManagedObject*>(arg);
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
int32_t Icall_Shader_PropertyToId(const MockSpan* span) {
    if (g_reentrancyHook) g_reentrancyHook();
    g_propertyToIdCalls.fetch_add(1u, std::memory_order_relaxed);
    if (!span || !span->begin || span->length <= 0) return 0;
    const auto* w = static_cast<const wchar_t*>(span->begin);
    if (span->length == 19 && std::wcsncmp(w, L"_CameraDepthTexture", 19) == 0) return kDepthPropId;
    if (span->length == 27 && std::wcsncmp(w, L"_CameraMotionVectorsTexture", 27) == 0) return kMotionPropId;
    return 0;
}
#else
int32_t Icall_Shader_PropertyToId(MockIl2CppString* str) {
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
MOCK_EXPORT void* il2cpp_class_from_name(const void* image, const char* ns, const char* name) {
    if (image != &g_coreImage) return nullptr;
    return FindMockClass(ns, name, {&g_unityObjectClass, &g_cameraClass, &g_textureClass});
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

    const auto matches = MockIcallMatcher(name);
    if (matches("UnityEngine.Camera::get_depthTextureMode"))
        return reinterpret_cast<void*>(&Icall_Camera_GetDepthTextureMode);
    if (matches("UnityEngine.Camera::set_depthTextureMode"))
        return reinterpret_cast<void*>(&Icall_Camera_SetDepthTextureMode);
    if (!(g_flags & kStripGlobalTexturesOnly)) {
        if (matches("UnityEngine.Shader::PropertyToID"))
            return reinterpret_cast<void*>(&Icall_Shader_PropertyToId);
        if (matches("UnityEngine.Shader::GetGlobalTextureImpl"))
            return reinterpret_cast<void*>(&Icall_Shader_GetGlobalTexture);
        if (matches("UnityEngine.Texture::GetNativeTexturePtr"))
            return reinterpret_cast<void*>(&Icall_Texture_GetNativeTexturePtr);
        if (matches("UnityEngine.Texture::GetDataWidth"))
            return reinterpret_cast<void*>(&Icall_Texture_GetDataWidth);
        if (matches("UnityEngine.Texture::GetDataHeight"))
            return reinterpret_cast<void*>(&Icall_Texture_GetDataHeight);
    }
    return nullptr;
}

// --- Test controls ---
MOCK_EXPORT void MockResetState(uint32_t flags) {
    g_flags = flags;
    g_reentrancyHook = nullptr;
    std::memset(g_gcHandles, 0, sizeof(g_gcHandles));
    g_activeGcHandles.store(0u, std::memory_order_relaxed);
    g_gcHandleFreeCalls.store(0u, std::memory_order_relaxed);
    g_stringNewCalls.store(0u, std::memory_order_relaxed);
    g_propertyToIdCalls.store(0u, std::memory_order_relaxed);
    g_stringCursor = 0u;

    g_nativeCamMain = { 1, 0, 0 };
    g_nativeCamOverlay = { 2, 1, 0 };
    g_nativeCamReplacement = { 3, 2, 0 };
    g_camMain = { &g_cameraClass, nullptr, &g_nativeCamMain };
    g_camOverlay = { &g_cameraClass, nullptr, &g_nativeCamOverlay };
    g_wrongTypeObj = { &g_transformClass, nullptr, &g_nativeCamMain };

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
MOCK_EXPORT uint32_t MockFreeGcHandleCalls() { return MockGcHandleFreeCalls(); }
MOCK_EXPORT uint32_t MockStringNewCalls() { return g_stringNewCalls.load(std::memory_order_relaxed); }
MOCK_EXPORT uint32_t MockPropertyToIdCalls() { return g_propertyToIdCalls.load(std::memory_order_relaxed); }
MOCK_EXPORT void* MockMarshalNativeToManaged(void* nativePtr, void*) {
    if (nativePtr == &g_nativeDepthTex) return &g_depthTexObj;
    if (nativePtr == &g_nativeMotionTex) return &g_motionTexObj;
    return nullptr;
}
