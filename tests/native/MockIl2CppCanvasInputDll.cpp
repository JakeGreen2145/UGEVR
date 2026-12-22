// Combined Mock IL2CPP GameAssembly DLL for UgevrIl2CppCanvasInput.dll contract tests.
// Supports both Unity 2018-2023 direct and Unity 6000 _Injected ABIs across
// UnityEngine.Canvas discovery/adaptation and UnityEngine.Input legacy icalls,
// plus reentrancy callback hooks, restore-write rejection, and GC-handle tracking.
#include <atomic>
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
struct MockSpan { const void* begin; int32_t length; int32_t padding; };
struct MockClass { const char* ns; const char* name; MockClass* parent; };
struct MockField { const char* name; size_t offset; };
struct MockImage { const char* name; };
struct MockAssembly { MockImage* image; };
struct MockDomain { int id; };
struct MockArray { uint32_t length; };

struct MockIl2CppString {
    void* klass;
    void* monitor;
    int32_t length;
    wchar_t chars[64];
};

struct MockManagedObject {
    MockClass* klass;
    void* monitor;
    void* cachedPtr;
};
static_assert(offsetof(MockManagedObject, cachedPtr) == 16u, "m_CachedPtr must be at offset 16");

struct MockNativeCamera {
    MockManagedObject* managedSelf;
    int id;
};

struct MockNativeCanvas {
    MockManagedObject* managedSelf;
    int32_t renderMode;
    MockManagedObject* worldCamera;
    float planeDistance;
    uint8_t isRootCanvas;
    uint8_t isActiveAndEnabled;
    MockIl2CppString nameStr;
};

constexpr uint32_t kStripAll = 1u << 0;
constexpr uint32_t kRejectRestoreRenderMode = 1u << 1;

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

MockField g_cachedPtrField{"m_CachedPtr", offsetof(MockManagedObject, cachedPtr)};

MockNativeCamera g_uiCamNative{};
MockNativeCamera g_origCamNative{};
MockManagedObject g_uiCamObj{&g_cameraClass, nullptr, &g_uiCamNative};
MockManagedObject g_origCamObj{&g_cameraClass, nullptr, &g_origCamNative};

MockNativeCanvas g_overlayHudNative{};
MockNativeCanvas g_overlayWithCamNative{};
MockManagedObject g_overlayHudObj{&g_canvasClass, nullptr, &g_overlayHudNative};
MockManagedObject g_overlayWithCamObj{&g_canvasClass, nullptr, &g_overlayWithCamNative};

MockArray g_joystickArray{3u};
constexpr uint32_t kMaxStrings = 128u;
MockIl2CppString g_stringPool[kMaxStrings]{};
uint32_t g_nextStringIdx = 0u;
std::atomic<uint32_t> g_stringAllocCalls{0u};

void* g_gcHandles[128]{};
uint32_t g_nextGcSlot = 1u;
std::atomic<uint32_t> g_activeGcHandles{0u};
std::atomic<uint32_t> g_gcHandleFreeCalls{0u};

uint32_t g_flags = 0u;
float g_axisH = 0.6f;
float g_axisV = -0.4f;
uint8_t g_keys[513]{};
uint8_t g_mouseButtons[7]{};
MockVec3 g_mousePos{640.0f, 360.0f, 0.0f};
uint32_t g_resetAxesCalls = 0u;

using ReentrancyHookFn = void(__cdecl*)();
ReentrancyHookFn g_reentrancyHook = nullptr;

void InitString(MockIl2CppString& dst, const wchar_t* text) {
    dst.klass = nullptr;
    dst.monitor = nullptr;
    int32_t len = 0;
    while (text[len] != L'\0' && len < 63) { dst.chars[len] = text[len]; ++len; }
    dst.chars[len] = L'\0';
    dst.length = len;
}

bool WideEqualsAscii(const wchar_t* wide, int32_t len, const char* ascii) noexcept {
    if (!wide || !ascii || len < 0) return false;
    const size_t asciiLen = std::strlen(ascii);
    if (static_cast<size_t>(len) != asciiLen) return false;
    for (int32_t i = 0; i < len; ++i) {
        if (wide[i] != static_cast<wchar_t>(static_cast<unsigned char>(ascii[i]))) return false;
    }
    return true;
}

MockManagedObject* LookupManagedFromNative(void* nativePtr) noexcept {
    if (!nativePtr) return nullptr;
    if (nativePtr == &g_uiCamNative) return &g_uiCamObj;
    if (nativePtr == &g_origCamNative) return &g_origCamObj;
    if (nativePtr == &g_overlayHudNative) return &g_overlayHudObj;
    if (nativePtr == &g_overlayWithCamNative) return &g_overlayWithCamObj;
    return nullptr;
}

MockNativeCanvas* UnwrapCanvas(void* self) noexcept {
    if (!self) return nullptr;
#ifdef MOCK_UNITY_6000
    auto* c = static_cast<MockNativeCanvas*>(self);
    return (c->managedSelf && c->managedSelf->cachedPtr) ? c : nullptr;
#else
    auto* obj = static_cast<MockManagedObject*>(self);
    return obj->cachedPtr ? static_cast<MockNativeCanvas*>(obj->cachedPtr) : nullptr;
#endif
}

// --- Canvas icalls ---
int32_t Icall_GetRenderMode(void* self) {
    auto* c = UnwrapCanvas(self);
    return c ? c->renderMode : -1;
}
void Icall_SetRenderMode(void* self, int32_t mode) {
    auto* c = UnwrapCanvas(self);
    if (!c) return;
    if ((g_flags & kRejectRestoreRenderMode) && mode == 0) return;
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
    if (!cam) { c->worldCamera = nullptr; return; }
#ifdef MOCK_UNITY_6000
    c->worldCamera = LookupManagedFromNative(cam);
#else
    c->worldCamera = static_cast<MockManagedObject*>(cam);
#endif
}
float Icall_GetPlaneDistance(void* self) { auto* c = UnwrapCanvas(self); return c ? c->planeDistance : 0.0f; }
void Icall_SetPlaneDistance(void* self, float d) { if (auto* c = UnwrapCanvas(self)) c->planeDistance = d; }
uint8_t Icall_GetIsRootCanvas(void* self) { auto* c = UnwrapCanvas(self); return c ? c->isRootCanvas : 0u; }
uint8_t Icall_GetIsActiveAndEnabled(void* self) { auto* c = UnwrapCanvas(self); return c ? c->isActiveAndEnabled : 0u; }
MockIl2CppString* Icall_GetObjectName(void* self) { auto* c = UnwrapCanvas(self); return c ? &c->nameStr : nullptr; }

// --- Input icalls ---
float LookupAxis(const wchar_t* wide, int32_t len) noexcept {
    if (g_reentrancyHook) g_reentrancyHook();
    if (WideEqualsAscii(wide, len, "Horizontal")) return g_axisH;
    if (WideEqualsAscii(wide, len, "Vertical")) return g_axisV;
    return 0.0f;
}

#ifndef MOCK_UNITY_6000
float Icall_GetAxisRawDirect(MockIl2CppString* str) {
    return str ? LookupAxis(str->chars, str->length) : 0.0f;
}
#else
float Icall_GetAxisRawInjected(const MockSpan* span) {
    return (span && span->begin)
        ? LookupAxis(static_cast<const wchar_t*>(span->begin), span->length)
        : 0.0f;
}
#endif

uint8_t Icall_GetKeyInt(int32_t keyCode) {
    return (keyCode >= 0 && keyCode <= 512) ? g_keys[keyCode] : 0u;
}
uint8_t Icall_GetMouseButton(int32_t btn) {
    return (btn >= 0 && btn <= 6) ? g_mouseButtons[btn] : 0u;
}
void Icall_GetMousePosition(MockVec3* outPos) {
    if (outPos) *outPos = g_mousePos;
}
void Icall_ResetInputAxes() {
    ++g_resetAxesCalls;
    g_axisH = 0.0f;
    g_axisV = 0.0f;
    std::memset(g_keys, 0, sizeof(g_keys));
    std::memset(g_mouseButtons, 0, sizeof(g_mouseButtons));
}
void* Icall_GetJoystickNames() { return &g_joystickArray; }

} // namespace

// --- IL2CPP Runtime C-API exports ---
MOCK_EXPORT void* il2cpp_domain_get() { return &g_domain; }
MOCK_EXPORT const void** il2cpp_domain_get_assemblies(const void* d, size_t* sz) {
    if (!d || !sz) return nullptr;
    *sz = 2u;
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
        if (img == &g_uiImage && std::strcmp(name, "Canvas") == 0) return &g_canvasClass;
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

MOCK_EXPORT void* il2cpp_string_new(const char* utf8) {
    if (!utf8 || g_nextStringIdx >= kMaxStrings) return nullptr;
    g_stringAllocCalls.fetch_add(1u, std::memory_order_relaxed);
    MockIl2CppString& s = g_stringPool[g_nextStringIdx++];
    s = {};
    int32_t len = 0;
    while (utf8[len] != '\0' && len < 63) {
        s.chars[len] = static_cast<wchar_t>(static_cast<unsigned char>(utf8[len]));
        ++len;
    }
    s.chars[len] = L'\0';
    s.length = len;
    return &s;
}
MOCK_EXPORT const wchar_t* il2cpp_string_chars(void* s) { return s ? static_cast<MockIl2CppString*>(s)->chars : nullptr; }
MOCK_EXPORT int32_t il2cpp_string_length(void* s) { return s ? static_cast<MockIl2CppString*>(s)->length : 0; }
MOCK_EXPORT uint32_t il2cpp_array_length(void* a) { return a ? static_cast<MockArray*>(a)->length : 0u; }

MOCK_EXPORT uint32_t il2cpp_gchandle_new(void* obj, bool) {
    if (!obj) return 0u;
    for (uint32_t a = 0u; a < 127u; ++a) {
        const uint32_t slot = ((g_nextGcSlot - 1u + a) % 127u) + 1u;
        if (g_gcHandles[slot] == nullptr) {
            g_gcHandles[slot] = obj;
            g_nextGcSlot = (slot % 127u) + 1u;
            g_activeGcHandles.fetch_add(1u, std::memory_order_relaxed);
            return slot;
        }
    }
    return 0u;
}
MOCK_EXPORT void* il2cpp_gchandle_get_target(uint32_t h) { return (h > 0u && h < 128u) ? g_gcHandles[h] : nullptr; }
MOCK_EXPORT void il2cpp_gchandle_free(uint32_t h) {
    g_gcHandleFreeCalls.fetch_add(1u, std::memory_order_relaxed);
    if (h > 0u && h < 128u && g_gcHandles[h] != nullptr) {
        g_gcHandles[h] = nullptr;
        uint32_t cur = g_activeGcHandles.load(std::memory_order_relaxed);
        while (cur > 0u && !g_activeGcHandles.compare_exchange_weak(cur, cur - 1u, std::memory_order_relaxed)) {}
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
    if (matches("UnityEngine.Canvas::set_renderMode")) return reinterpret_cast<void*>(&Icall_SetRenderMode);
    if (matches("UnityEngine.Canvas::get_worldCamera")) return reinterpret_cast<void*>(&Icall_GetWorldCamera);
    if (matches("UnityEngine.Canvas::set_worldCamera")) return reinterpret_cast<void*>(&Icall_SetWorldCamera);
    if (matches("UnityEngine.Canvas::get_planeDistance")) return reinterpret_cast<void*>(&Icall_GetPlaneDistance);
    if (matches("UnityEngine.Canvas::set_planeDistance")) return reinterpret_cast<void*>(&Icall_SetPlaneDistance);
    if (matches("UnityEngine.Canvas::get_isRootCanvas")) return reinterpret_cast<void*>(&Icall_GetIsRootCanvas);
    if (matches("UnityEngine.Behaviour::get_isActiveAndEnabled")) return reinterpret_cast<void*>(&Icall_GetIsActiveAndEnabled);
    if (matches("UnityEngine.Object::GetName")) return reinterpret_cast<void*>(&Icall_GetObjectName);

#ifdef MOCK_UNITY_6000
    if (std::strcmp(name, "UnityEngine.Input::GetAxisRaw_Injected") == 0) return reinterpret_cast<void*>(&Icall_GetAxisRawInjected);
#else
    if (std::strcmp(name, "UnityEngine.Input::GetAxisRaw") == 0) return reinterpret_cast<void*>(&Icall_GetAxisRawDirect);
#endif
    if (std::strcmp(name, "UnityEngine.Input::GetKeyInt") == 0) return reinterpret_cast<void*>(&Icall_GetKeyInt);
    if (std::strcmp(name, "UnityEngine.Input::GetMouseButton") == 0) return reinterpret_cast<void*>(&Icall_GetMouseButton);
    if (std::strcmp(name, "UnityEngine.Input::get_mousePosition_Injected") == 0) return reinterpret_cast<void*>(&Icall_GetMousePosition);
    if (std::strcmp(name, "UnityEngine.Input::ResetInputAxes") == 0) return reinterpret_cast<void*>(&Icall_ResetInputAxes);
    if (std::strcmp(name, "UnityEngine.Input::GetJoystickNames") == 0) return reinterpret_cast<void*>(&Icall_GetJoystickNames);
    return nullptr;
}

// --- Test controls ---
MOCK_EXPORT void* __cdecl MockMarshalNativeToManaged(void* nativePtr, void*) {
    return LookupManagedFromNative(nativePtr);
}

MOCK_EXPORT void MockResetAll(uint32_t flags) {
    g_flags = flags;
    g_reentrancyHook = nullptr;
    g_nextStringIdx = 0u;
    g_stringAllocCalls.store(0u, std::memory_order_relaxed);
    g_gcHandleFreeCalls.store(0u, std::memory_order_relaxed);
    g_axisH = 0.6f;
    g_axisV = -0.4f;
    std::memset(g_keys, 0, sizeof(g_keys));
    g_keys[32] = 1u;
    std::memset(g_mouseButtons, 0, sizeof(g_mouseButtons));
    g_mouseButtons[0] = 1u;
    g_mousePos = {640.0f, 360.0f, 0.0f};
    g_joystickArray.length = 3u;
    g_resetAxesCalls = 0u;

    g_uiCamNative = {&g_uiCamObj, 1};
    g_origCamNative = {&g_origCamObj, 2};
    g_uiCamObj.cachedPtr = &g_uiCamNative;
    g_origCamObj.cachedPtr = &g_origCamNative;

    g_overlayHudNative = {&g_overlayHudObj, 0, nullptr, 100.0f, 1u, 1u, {}};
    InitString(g_overlayHudNative.nameStr, L"HUDCanvas");
    g_overlayHudObj.cachedPtr = &g_overlayHudNative;

    g_overlayWithCamNative = {&g_overlayWithCamObj, 0, &g_origCamObj, 50.0f, 1u, 1u, {}};
    InitString(g_overlayWithCamNative.nameStr, L"MenuCanvas");
    g_overlayWithCamObj.cachedPtr = &g_overlayWithCamNative;
}

MOCK_EXPORT void MockSetFlags(uint32_t flags) { g_flags = flags; }
MOCK_EXPORT void MockSetReentrancyHook(ReentrancyHookFn hook) { g_reentrancyHook = hook; }
MOCK_EXPORT void* MockGetOverlayHud() { return &g_overlayHudObj; }
MOCK_EXPORT void* MockGetOverlayWithCam() { return &g_overlayWithCamObj; }
MOCK_EXPORT void* MockGetUiCam() { return &g_uiCamObj; }
MOCK_EXPORT void* MockGetOrigCam() { return &g_origCamObj; }
MOCK_EXPORT uint32_t MockStringAllocCalls() { return g_stringAllocCalls.load(std::memory_order_relaxed); }
MOCK_EXPORT uint32_t MockActiveGcHandles() { return g_activeGcHandles.load(std::memory_order_relaxed); }
MOCK_EXPORT uint32_t MockGcHandleFreeCalls() { return g_gcHandleFreeCalls.load(std::memory_order_relaxed); }
MOCK_EXPORT uint32_t MockResetAxesCalls() { return g_resetAxesCalls; }
