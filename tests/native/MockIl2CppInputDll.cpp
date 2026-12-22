// Mock IL2CPP GameAssembly DLL for offline Il2CppInputBridge contract tests.
// Supports Unity 2018-2023 direct (Il2CppString*) and Unity 6000 _Injected
// (ManagedSpanWrapper*) ABIs, axis/key/mouse/joystick state, pinned string GC
// handle tracking, SEH fault simulation, and stripped icalls.
#include <atomic>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <limits>

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <Windows.h>

#define MOCK_EXPORT extern "C" __declspec(dllexport)

namespace {

struct MockVec3 { float x, y, z; };
struct MockSpan { const void* begin; int32_t length; int32_t padding; };
struct MockDomain { int id; };
struct MockArray { uint32_t length; };

struct MockIl2CppString {
    void* klass;
    void* monitor;
    int32_t length;
    wchar_t chars[64];
};

constexpr uint32_t kStripAll = 1u << 0;
constexpr uint32_t kStripAxisRaw = 1u << 1; // forces GetAxis fallback
constexpr uint32_t kStripAllAxis = 1u << 2;
constexpr uint32_t kStripMousePos = 1u << 3;
constexpr uint32_t kFaultOnGetKey = 1u << 4;
constexpr uint32_t kReturnNanAxis = 1u << 5;

MockDomain g_domain{1};
MockArray g_joystickArray{2u};

constexpr uint32_t kMaxStrings = 128u;
MockIl2CppString g_stringPool[kMaxStrings]{};
uint32_t g_nextStringIdx = 0u;
uint32_t g_stringAllocCalls = 0u;

void* g_gcHandles[128]{};
uint32_t g_nextGcSlot = 1u;
uint32_t g_activeGcHandles = 0u;
std::atomic<uint32_t> g_gcHandleFreeCalls{0u};

uint32_t g_flags = 0u;
float g_axisHorizontal = 0.0f;
float g_axisVertical = 0.0f;
uint8_t g_keys[513]{};
uint8_t g_mouseButtons[7]{};
MockVec3 g_mousePos{0.0f, 0.0f, 0.0f};
uint32_t g_resetAxesCalls = 0u;
std::atomic<uint32_t> g_totalIcallCalls{0u};

bool WideEqualsAscii(const wchar_t* wide, int32_t len, const char* ascii) noexcept {
    if (!wide || !ascii || len < 0) return false;
    const size_t asciiLen = std::strlen(ascii);
    if (static_cast<size_t>(len) != asciiLen) return false;
    for (int32_t i = 0; i < len; ++i) {
        if (wide[i] != static_cast<wchar_t>(static_cast<unsigned char>(ascii[i]))) return false;
    }
    return true;
}

float LookupAxisValue(const wchar_t* wide, int32_t len) noexcept {
    if (g_flags & kReturnNanAxis) return std::numeric_limits<float>::quiet_NaN();
    if (WideEqualsAscii(wide, len, "Horizontal")) return g_axisHorizontal;
    if (WideEqualsAscii(wide, len, "Vertical")) return g_axisVertical;
    return 0.0f;
}

#ifndef MOCK_UNITY_6000
float Icall_GetAxisRawDirect(MockIl2CppString* str) {
    g_totalIcallCalls.fetch_add(1u, std::memory_order_relaxed);
    if (!str) return 0.0f;
    return LookupAxisValue(str->chars, str->length);
}
#else
float Icall_GetAxisRawInjected(const MockSpan* span) {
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
MOCK_EXPORT void* il2cpp_domain_get() { return &g_domain; }

MOCK_EXPORT void* il2cpp_string_new(const char* utf8) {
    if (!utf8 || g_nextStringIdx >= kMaxStrings) return nullptr;
    ++g_stringAllocCalls;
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

MOCK_EXPORT const wchar_t* il2cpp_string_chars(void* str) {
    return str ? static_cast<MockIl2CppString*>(str)->chars : nullptr;
}

MOCK_EXPORT int32_t il2cpp_string_length(void* str) {
    return str ? static_cast<MockIl2CppString*>(str)->length : 0;
}

MOCK_EXPORT uint32_t il2cpp_array_length(void* arr) {
    return arr ? static_cast<MockArray*>(arr)->length : 0u;
}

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

MOCK_EXPORT void* il2cpp_gchandle_get_target(uint32_t h) {
    return (h > 0u && h < 128u) ? g_gcHandles[h] : nullptr;
}

MOCK_EXPORT void il2cpp_gchandle_free(uint32_t h) {
    g_gcHandleFreeCalls.fetch_add(1u, std::memory_order_relaxed);
    if (h > 0u && h < 128u && g_gcHandles[h] != nullptr) {
        g_gcHandles[h] = nullptr;
        if (g_activeGcHandles > 0u) --g_activeGcHandles;
    }
}

MOCK_EXPORT void* il2cpp_resolve_icall(const char* name) {
    if (!name || (g_flags & kStripAll)) return nullptr;

    if (!(g_flags & kStripAllAxis)) {
#ifdef MOCK_UNITY_6000
        if (!(g_flags & kStripAxisRaw) && std::strcmp(name, "UnityEngine.Input::GetAxisRaw_Injected") == 0) {
            return reinterpret_cast<void*>(&Icall_GetAxisRawInjected);
        }
        if (std::strcmp(name, "UnityEngine.Input::GetAxis_Injected") == 0) {
            return reinterpret_cast<void*>(&Icall_GetAxisRawInjected);
        }
#else
        if (!(g_flags & kStripAxisRaw) && std::strcmp(name, "UnityEngine.Input::GetAxisRaw") == 0) {
            return reinterpret_cast<void*>(&Icall_GetAxisRawDirect);
        }
        if (std::strcmp(name, "UnityEngine.Input::GetAxis") == 0) {
            return reinterpret_cast<void*>(&Icall_GetAxisRawDirect);
        }
#endif
    }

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
MOCK_EXPORT void MockResetState(uint32_t flags) {
    g_flags = flags;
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
}

MOCK_EXPORT void MockSetFlags(uint32_t flags) { g_flags = flags; }
MOCK_EXPORT void MockSetAxes(float h, float v) { g_axisHorizontal = h; g_axisVertical = v; }
MOCK_EXPORT uint32_t MockStringAllocCalls() { return g_stringAllocCalls; }
MOCK_EXPORT uint32_t MockActiveGcHandles() { return g_activeGcHandles; }
MOCK_EXPORT uint32_t MockResetAxesCalls() { return g_resetAxesCalls; }
MOCK_EXPORT uint32_t MockTotalIcallCalls() { return g_totalIcallCalls.load(std::memory_order_relaxed); }
MOCK_EXPORT uint32_t MockGcHandleFreeCalls() { return g_gcHandleFreeCalls.load(std::memory_order_relaxed); }
