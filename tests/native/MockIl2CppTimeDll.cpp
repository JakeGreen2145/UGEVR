// Mock IL2CPP GameAssembly DLL for offline Il2CppTimeAndPhysicsBridge contract tests.
// Supports Unity 2018-2023 direct and Unity 6000 _Injected ABIs, live UnityEngine.Time telemetry,
// reversible fixedDeltaTime mutation/restore, rejected writes, stripped icalls, SEH fault simulation,
// and setter call / reentrancy hook tracking.
#include <atomic>
#include <cmath>
#include <cstdint>
#include <cstring>

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <Windows.h>

#define MOCK_EXPORT extern "C" __declspec(dllexport)

namespace {

struct MockDomain { int id; };
struct MockImage { const char* name; };
struct MockAssembly { MockImage* image; };

constexpr uint32_t kStripAll = 1u << 0;
constexpr uint32_t kStripSetFixedDeltaOnly = 1u << 1;
constexpr uint32_t kRejectAllWrites = 1u << 2;
constexpr uint32_t kRejectRestoreWriteOnly = 1u << 3;
constexpr uint32_t kFaultOnGetDeltaTime = 1u << 4;
constexpr uint32_t kFaultOnSetFixedDeltaTime = 1u << 5;
constexpr uint32_t kFaultOnGetFixedDeltaTime = 1u << 6;
constexpr uint32_t kRoundRestoreNearby = 1u << 7;
constexpr uint32_t kNudgeFirstWriteNearby = 1u << 8;

MockDomain g_domain{1};
MockImage g_coreImage{"UnityEngine.CoreModule.dll"};
MockAssembly g_coreAssembly{&g_coreImage};
const MockAssembly* g_assemblies[] = { &g_coreAssembly };

float g_deltaTime = 1.0f / 90.0f;
float g_unscaledDeltaTime = 1.0f / 90.0f;
float g_fixedDeltaTime = 0.02f; // Unity default 50 Hz
float g_timeScale = 1.0f;
int32_t g_frameCount = 100;
uint32_t g_flags = 0u;
std::atomic<uint32_t> g_setterCalls{0u};

using MockReentrancyHookFn = void(__cdecl*)();
MockReentrancyHookFn g_reentrancyHook = nullptr;

float Icall_Time_GetDeltaTime() {
    if (g_reentrancyHook) g_reentrancyHook();
    if (g_flags & kFaultOnGetDeltaTime) {
        volatile int* bad = nullptr;
        (void)*bad;
    }
    return g_deltaTime;
}

float Icall_Time_GetUnscaledDeltaTime() {
    return g_unscaledDeltaTime;
}

float Icall_Time_GetFixedDeltaTime() {
    if (g_flags & kFaultOnGetFixedDeltaTime) {
        volatile int* bad = nullptr;
        (void)*bad;
    }
    return g_fixedDeltaTime;
}

void Icall_Time_SetFixedDeltaTime(float value) {
    g_setterCalls.fetch_add(1u, std::memory_order_relaxed);
    if (g_flags & kFaultOnSetFixedDeltaTime) {
        volatile int* bad = nullptr;
        (void)*bad;
    }
    if (g_flags & kRejectAllWrites) {
        return;
    }
    if ((g_flags & kRejectRestoreWriteOnly) && std::fabs(value - 0.02f) <= 1e-4f) {
        return;
    }
    if ((g_flags & kRoundRestoreNearby) && value == 0.02f) {
        // Leaves a nearby value within FloatClose tolerance (1e-4f) but not equal to exact baseline 0.02f.
        g_fixedDeltaTime = 0.02005f;
        return;
    }
    if (g_flags & kNudgeFirstWriteNearby) {
        // Simulates a partial/clamped mutation near baseline 0.02f (within 1e-4f) rather than target.
        g_fixedDeltaTime = 0.02005f;
        return;
    }
    g_fixedDeltaTime = value;
}

float Icall_Time_GetTimeScale() {
    return g_timeScale;
}

int32_t Icall_Time_GetFrameCount() {
    return ++g_frameCount;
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

MOCK_EXPORT void* il2cpp_resolve_icall(const char* name) {
    if (!name || (g_flags & kStripAll)) return nullptr;

#ifdef MOCK_UNITY_6000
    if (std::strcmp(name, "UnityEngine.Time::get_deltaTime_Injected") == 0)
        return reinterpret_cast<void*>(&Icall_Time_GetDeltaTime);
    if (std::strcmp(name, "UnityEngine.Time::get_unscaledDeltaTime_Injected") == 0)
        return reinterpret_cast<void*>(&Icall_Time_GetUnscaledDeltaTime);
    if (std::strcmp(name, "UnityEngine.Time::get_fixedDeltaTime_Injected") == 0)
        return reinterpret_cast<void*>(&Icall_Time_GetFixedDeltaTime);
    if (!(g_flags & kStripSetFixedDeltaOnly) &&
        std::strcmp(name, "UnityEngine.Time::set_fixedDeltaTime_Injected") == 0)
        return reinterpret_cast<void*>(&Icall_Time_SetFixedDeltaTime);
    if (std::strcmp(name, "UnityEngine.Time::get_timeScale_Injected") == 0)
        return reinterpret_cast<void*>(&Icall_Time_GetTimeScale);
    if (std::strcmp(name, "UnityEngine.Time::get_frameCount_Injected") == 0)
        return reinterpret_cast<void*>(&Icall_Time_GetFrameCount);
#else
    if (std::strcmp(name, "UnityEngine.Time::get_deltaTime") == 0)
        return reinterpret_cast<void*>(&Icall_Time_GetDeltaTime);
    if (std::strcmp(name, "UnityEngine.Time::get_unscaledDeltaTime") == 0)
        return reinterpret_cast<void*>(&Icall_Time_GetUnscaledDeltaTime);
    if (std::strcmp(name, "UnityEngine.Time::get_fixedDeltaTime") == 0)
        return reinterpret_cast<void*>(&Icall_Time_GetFixedDeltaTime);
    if (!(g_flags & kStripSetFixedDeltaOnly) &&
        std::strcmp(name, "UnityEngine.Time::set_fixedDeltaTime") == 0)
        return reinterpret_cast<void*>(&Icall_Time_SetFixedDeltaTime);
    if (std::strcmp(name, "UnityEngine.Time::get_timeScale") == 0)
        return reinterpret_cast<void*>(&Icall_Time_GetTimeScale);
    if (std::strcmp(name, "UnityEngine.Time::get_frameCount") == 0)
        return reinterpret_cast<void*>(&Icall_Time_GetFrameCount);
#endif
    return nullptr;
}

// --- Test controls ---
MOCK_EXPORT void MockResetState(uint32_t flags) {
    g_flags = flags;
    g_reentrancyHook = nullptr;
    g_deltaTime = 1.0f / 90.0f;
    g_unscaledDeltaTime = 1.0f / 90.0f;
    g_fixedDeltaTime = 0.02f;
    g_timeScale = 1.0f;
    g_frameCount = 100;
    g_setterCalls.store(0u, std::memory_order_relaxed);
}

MOCK_EXPORT void MockSetFlags(uint32_t flags) { g_flags = flags; }
MOCK_EXPORT void MockSetReentrancyHook(MockReentrancyHookFn fn) { g_reentrancyHook = fn; }
MOCK_EXPORT void MockSetFixedDeltaTimeDirect(float value) { g_fixedDeltaTime = value; }
MOCK_EXPORT float MockGetFixedDeltaTimeDirect() { return g_fixedDeltaTime; }
MOCK_EXPORT uint32_t MockGetSetterCalls() { return g_setterCalls.load(std::memory_order_relaxed); }
