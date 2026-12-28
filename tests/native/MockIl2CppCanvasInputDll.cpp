// Combined Mock IL2CPP GameAssembly DLL for UgevrIl2CppCanvasInput.dll contract tests.
// Supports both Unity 2018-2023 direct and Unity 6000 _Injected ABIs across
// UnityEngine.Canvas discovery/adaptation and UnityEngine.Input legacy icalls,
// plus reentrancy callback hooks, restore-write rejection, and GC-handle tracking.
#include "MockIl2CppCanvasInputFlags.h"
#include <atomic>
#include <limits>
#include <cstddef>
#include <cstdint>
#include <cstring>

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <Windows.h>

#define MOCK_IL2CPP_UI_MODULE
#include "MockIl2CppDomain.h"

#include "MockIl2CppIcalls.h"
#include "MockIl2CppHandles.h"

namespace {

struct MockVec3 { float x, y, z; };
struct MockSpan { const void* begin; int32_t length; int32_t padding; };
struct MockArray { uint32_t length; };

struct MockIl2CppString {
    void* klass;
    void* monitor;
    int32_t length;
    wchar_t chars[64];
};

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

MockClass g_componentClass{"UnityEngine", "Component", &g_unityObjectClass};
MockClass g_behaviourClass{"UnityEngine", "Behaviour", &g_componentClass};
MockClass g_cameraClass{"UnityEngine", "Camera", &g_behaviourClass};
MockClass g_canvasClass{"UnityEngine", "Canvas", &g_behaviourClass};
MockClass g_plainClass{"Game", "PlainObject", &g_systemObjectClass};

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

uint32_t g_deadIcallCount = 0u;
MockArray g_joystickArray{2u};

constexpr uint32_t kMaxStrings = 128u;
MockIl2CppString g_stringPool[kMaxStrings]{};
uint32_t g_nextStringIdx = 0u;
std::atomic<uint32_t> g_stringAllocCalls{0u};

uint32_t g_flags = 0u;
float g_axisHorizontal = 0.0f;
float g_axisVertical = 0.0f;
uint8_t g_keys[513]{};
uint8_t g_mouseButtons[7]{};
MockVec3 g_mousePos{0.0f, 0.0f, 0.0f};
uint32_t g_resetAxesCalls = 0u;
std::atomic<uint32_t> g_totalIcallCalls{0u};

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

float LookupAxisValue(const wchar_t* wide, int32_t len) noexcept {
    if (g_reentrancyHook) g_reentrancyHook();
    if (g_flags & kReturnNanAxis) return std::numeric_limits<float>::quiet_NaN();
    if (WideEqualsAscii(wide, len, "Horizontal")) return g_axisHorizontal;
    if (WideEqualsAscii(wide, len, "Vertical")) return g_axisVertical;
    return 0.0f;
}

#ifndef MOCK_UNITY_6000
float Icall_GetAxisRaw(MockIl2CppString* str) {
    g_totalIcallCalls.fetch_add(1u, std::memory_order_relaxed);
    if (!str) return 0.0f;
    return LookupAxisValue(str->chars, str->length);
}
#else
float Icall_GetAxisRaw(const MockSpan* span) {
    g_totalIcallCalls.fetch_add(1u, std::memory_order_relaxed);
    if (!span || !span->begin) return 0.0f;
    return LookupAxisValue(static_cast<const wchar_t*>(span->begin), span->length);
}
#endif

uint8_t Icall_GetKeyInt(int32_t keyCode) {
    g_totalIcallCalls.fetch_add(1u, std::memory_order_relaxed);
    if (g_flags & kFaultOnGetKey) {
        volatile int* bad = nullptr;
        return static_cast<uint8_t>(*bad);
    }
    if (keyCode < 0 || keyCode > 512) return 0u;
    return g_keys[keyCode];
}

uint8_t Icall_GetMouseButton(int32_t btn) {
    g_totalIcallCalls.fetch_add(1u, std::memory_order_relaxed);
    if (btn < 0 || btn > 6) return 0u;
    return g_mouseButtons[btn];
}

void Icall_GetMousePosition(MockVec3* outPos) {
    g_totalIcallCalls.fetch_add(1u, std::memory_order_relaxed);
    if (outPos) *outPos = g_mousePos;
}

void Icall_ResetInputAxes() {
    g_totalIcallCalls.fetch_add(1u, std::memory_order_relaxed);
    ++g_resetAxesCalls;
    g_axisHorizontal = 0.0f;
    g_axisVertical = 0.0f;
    std::memset(g_keys, 0, sizeof(g_keys));
    std::memset(g_mouseButtons, 0, sizeof(g_mouseButtons));
}

void* Icall_GetJoystickNames() {
    g_totalIcallCalls.fetch_add(1u, std::memory_order_relaxed);
    return &g_joystickArray;
}

} // namespace

// --- IL2CPP Runtime C-API exports ---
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

MOCK_EXPORT void* il2cpp_resolve_icall(const char* name) {
    if (!name || (g_flags & kStripAll)) return nullptr;
    auto matches = MockIcallMatcher(name);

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
    if (!(g_flags & kStripAllAxis) && (matches("UnityEngine.Input::GetAxis") ||
        (!(g_flags & kStripAxisRaw) && matches("UnityEngine.Input::GetAxisRaw"))))
        return reinterpret_cast<void*>(&Icall_GetAxisRaw);
    if (std::strcmp(name, "UnityEngine.Input::GetKeyInt") == 0) return reinterpret_cast<void*>(&Icall_GetKeyInt);
    if (std::strcmp(name, "UnityEngine.Input::GetMouseButton") == 0) return reinterpret_cast<void*>(&Icall_GetMouseButton);
    if (!(g_flags & kStripMousePos) && std::strcmp(name, "UnityEngine.Input::get_mousePosition_Injected") == 0) {
        return reinterpret_cast<void*>(&Icall_GetMousePosition);
    }
    if (std::strcmp(name, "UnityEngine.Input::ResetInputAxes") == 0) return reinterpret_cast<void*>(&Icall_ResetInputAxes);
    if (std::strcmp(name, "UnityEngine.Input::GetJoystickNames") == 0) return reinterpret_cast<void*>(&Icall_GetJoystickNames);

    return nullptr;
}

// --- Test controls ---
MOCK_EXPORT void* MockMarshalNativeToManaged(void* nativePtr, void*) {
    return LookupManagedFromNative(nativePtr);
}

MOCK_EXPORT void MockResetState(uint32_t flags) {
    g_flags = flags;
    g_deadIcallCount = 0u;
    g_reentrancyHook = nullptr;
    g_nextStringIdx = 0u;
    g_stringAllocCalls = 0u;
    g_axisHorizontal = 0.75f;
    g_axisVertical = -0.5f;
    std::memset(g_keys, 0, sizeof(g_keys));
    g_keys[32] = 1u; // KeyCode.Space
    g_keys[119] = 1u; // KeyCode.W
    std::memset(g_mouseButtons, 0, sizeof(g_mouseButtons));
    g_mouseButtons[0] = 1u; // Left mouse
    g_mousePos = {960.0f, 540.0f, 0.0f};
    g_joystickArray.length = 2u;
    g_resetAxesCalls = 0u;
    g_totalIcallCalls.store(0u, std::memory_order_relaxed);
    g_gcHandleFreeCalls.store(0u, std::memory_order_relaxed);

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
MOCK_EXPORT uint32_t MockDeadIcallCount() { return g_deadIcallCount; }

// Session scenarios use a different controller sample from the bridge tests.
MOCK_EXPORT void MockResetAll(uint32_t flags) {
    MockResetState(flags);
    g_axisHorizontal = 0.6f;
    g_axisVertical = -0.4f;
    g_keys[119] = 0u;
    g_mousePos = {640.0f, 360.0f, 0.0f};
    g_joystickArray.length = 3u;
}
MOCK_EXPORT void MockSetReentrancyHook(ReentrancyHookFn hook) { g_reentrancyHook = hook; }
MOCK_EXPORT void MockSetAxes(float h, float v) { g_axisHorizontal = h; g_axisVertical = v; }
MOCK_EXPORT uint32_t MockStringAllocCalls() { return g_stringAllocCalls; }
MOCK_EXPORT uint32_t MockResetAxesCalls() { return g_resetAxesCalls; }
MOCK_EXPORT uint32_t MockTotalIcallCalls() { return g_totalIcallCalls.load(std::memory_order_relaxed); }
