#define WIN32_LEAN_AND_MEAN
#include <windows.h>

#include <cstdint>
#include <cstring>

namespace {

constexpr uint32_t kFlagStripAll = 1u << 0;
constexpr uint32_t kFlagStripVSyncSetter = 1u << 1;
constexpr uint32_t kFlagStripTargetFpsSetter = 1u << 2;
constexpr uint32_t kFlagStripMsaaSetter = 1u << 3;
constexpr uint32_t kFlagFaultOnRead = 1u << 4;
constexpr uint32_t kFlagFaultOnWrite = 1u << 5;
constexpr uint32_t kFlagRejectVSyncRestore = 1u << 6;
constexpr uint32_t kFlagRejectTargetFpsRestore = 1u << 7;
constexpr uint32_t kFlagClampMsaaRestoreTo4 = 1u << 8;
constexpr uint32_t kFlagRejectFirstMsaaWriteNoChange = 1u << 9;
constexpr uint32_t kFlagMutateWrongOnFirstMsaaWrite = 1u << 10;
constexpr uint32_t kFlagStripGetQualityLevel = 1u << 11;

constexpr int32_t kMaxQualityLevels = 4;

struct MockDomain {};
struct MockAssembly {};
struct MockImage {};
struct MockClass { const char* ns; const char* name; };

MockDomain g_domain{};
MockImage g_coreImage{};
MockAssembly g_coreAssembly{};
MockClass g_objectClass{ "UnityEngine", "Object" };

uint32_t g_flags = 0u;
int32_t g_activeQualityLevel = 0;
int32_t g_vSyncByLevel[kMaxQualityLevels] = { 1, 2, 1, 0 };
int32_t g_aaByLevel[kMaxQualityLevels] = { 8, 4, 2, 0 };
float g_shadowByLevel[kMaxQualityLevels] = { 150.0f, 75.0f, 50.0f, 25.0f };
int32_t g_targetFrameRate = 60;

uint32_t g_vSyncSetterCalls = 0u;
uint32_t g_targetFpsSetterCalls = 0u;
uint32_t g_msaaSetterCalls = 0u;
uint32_t g_getterCalls = 0u;

using ReentrancyHookFn = void (*)();
ReentrancyHookFn g_reentrancyHook = nullptr;

int32_t ClampLevel(int32_t level) {
    if (level < 0) return 0;
    if (level >= kMaxQualityLevels) return kMaxQualityLevels - 1;
    return level;
}

void InvokeReentrancyHook() {
    if (g_reentrancyHook) {
        g_reentrancyHook();
    }
}

void TriggerAccessViolation() {
    volatile int* bad = nullptr;
    *bad = 42;
}

int32_t IcallGetQualityLevel() {
    g_getterCalls++;
    if ((g_flags & kFlagFaultOnRead) != 0u) TriggerAccessViolation();
    return g_activeQualityLevel;
}

int32_t IcallGetVSyncCount() {
    g_getterCalls++;
    InvokeReentrancyHook();
    if ((g_flags & kFlagFaultOnRead) != 0u) TriggerAccessViolation();
    return g_vSyncByLevel[ClampLevel(g_activeQualityLevel)];
}

void IcallSetVSyncCount(int32_t value) {
    g_vSyncSetterCalls++;
    InvokeReentrancyHook();
    if ((g_flags & kFlagFaultOnWrite) != 0u) TriggerAccessViolation();
    if ((g_flags & kFlagRejectVSyncRestore) != 0u && value != 0) {
        // Simulate driver/engine rejecting restore back to non-zero VSync.
        return;
    }
    g_vSyncByLevel[ClampLevel(g_activeQualityLevel)] = value;
}

int32_t IcallGetAntiAliasing() {
    g_getterCalls++;
    InvokeReentrancyHook();
    if ((g_flags & kFlagFaultOnRead) != 0u) TriggerAccessViolation();
    return g_aaByLevel[ClampLevel(g_activeQualityLevel)];
}

void IcallSetAntiAliasing(int32_t value) {
    g_msaaSetterCalls++;
    InvokeReentrancyHook();
    if ((g_flags & kFlagFaultOnWrite) != 0u) TriggerAccessViolation();
    const int32_t lvl = ClampLevel(g_activeQualityLevel);
    if ((g_flags & kFlagRejectFirstMsaaWriteNoChange) != 0u) {
        return;
    }
    if ((g_flags & kFlagMutateWrongOnFirstMsaaWrite) != 0u) {
        // Mutates to a different value than requested AND different from original!
        g_aaByLevel[lvl] = 2;
        return;
    }
    if ((g_flags & kFlagClampMsaaRestoreTo4) != 0u && value == 8) {
        // Engine clamps restore of 8x MSAA down to 4x (not exact original 8x!).
        g_aaByLevel[lvl] = 4;
        return;
    }
    g_aaByLevel[lvl] = value;
}

float IcallGetShadowDistance() {
    g_getterCalls++;
    if ((g_flags & kFlagFaultOnRead) != 0u) TriggerAccessViolation();
    return g_shadowByLevel[ClampLevel(g_activeQualityLevel)];
}

int32_t IcallGetTargetFrameRate() {
    g_getterCalls++;
    if ((g_flags & kFlagFaultOnRead) != 0u) TriggerAccessViolation();
    return g_targetFrameRate;
}

void IcallSetTargetFrameRate(int32_t value) {
    g_targetFpsSetterCalls++;
    InvokeReentrancyHook();
    if ((g_flags & kFlagFaultOnWrite) != 0u) TriggerAccessViolation();
    if ((g_flags & kFlagRejectTargetFpsRestore) != 0u && value != -1) {
        // Simulate engine rounding/rejecting restore of 60 -> 59 (not exact!).
        g_targetFrameRate = value - 1;
        return;
    }
    g_targetFrameRate = value;
}

} // namespace

extern "C" {

__declspec(dllexport) void MockResetState(uint32_t flags) {
    g_flags = flags;
    g_activeQualityLevel = 0;
    g_vSyncByLevel[0] = 1; g_vSyncByLevel[1] = 2; g_vSyncByLevel[2] = 1; g_vSyncByLevel[3] = 0;
    g_aaByLevel[0] = 8;    g_aaByLevel[1] = 4;    g_aaByLevel[2] = 2;    g_aaByLevel[3] = 0;
    g_shadowByLevel[0] = 150.0f; g_shadowByLevel[1] = 75.0f; g_shadowByLevel[2] = 50.0f; g_shadowByLevel[3] = 25.0f;
    g_targetFrameRate = 60;
    g_vSyncSetterCalls = 0u;
    g_targetFpsSetterCalls = 0u;
    g_msaaSetterCalls = 0u;
    g_getterCalls = 0u;
    g_reentrancyHook = nullptr;
}

__declspec(dllexport) void MockSetFlags(uint32_t flags) { g_flags = flags; }
__declspec(dllexport) void MockSetQualityLevel(int32_t level) { g_activeQualityLevel = ClampLevel(level); }
__declspec(dllexport) int32_t MockGetQualityLevelDirect() { return g_activeQualityLevel; }
__declspec(dllexport) void MockSetValues(int32_t vsync, int32_t aa, int32_t targetFps, float shadowDist) {
    const int32_t lvl = ClampLevel(g_activeQualityLevel);
    g_vSyncByLevel[lvl] = vsync;
    g_aaByLevel[lvl] = aa;
    g_targetFrameRate = targetFps;
    g_shadowByLevel[lvl] = shadowDist;
}
__declspec(dllexport) void MockSetReentrancyHook(ReentrancyHookFn hook) { g_reentrancyHook = hook; }
__declspec(dllexport) int32_t MockGetVSyncDirect() { return g_vSyncByLevel[ClampLevel(g_activeQualityLevel)]; }
__declspec(dllexport) int32_t MockGetVSyncForLevel(int32_t level) { return g_vSyncByLevel[ClampLevel(level)]; }
__declspec(dllexport) int32_t MockGetAntiAliasingDirect() { return g_aaByLevel[ClampLevel(g_activeQualityLevel)]; }
__declspec(dllexport) int32_t MockGetAntiAliasingForLevel(int32_t level) { return g_aaByLevel[ClampLevel(level)]; }
__declspec(dllexport) int32_t MockGetTargetFrameRateDirect() { return g_targetFrameRate; }
__declspec(dllexport) float MockGetShadowDistanceDirect() { return g_shadowByLevel[ClampLevel(g_activeQualityLevel)]; }
__declspec(dllexport) uint32_t MockGetVSyncSetterCalls() { return g_vSyncSetterCalls; }
__declspec(dllexport) uint32_t MockGetTargetFpsSetterCalls() { return g_targetFpsSetterCalls; }
__declspec(dllexport) uint32_t MockGetMsaaSetterCalls() { return g_msaaSetterCalls; }
__declspec(dllexport) uint32_t MockGetTotalSetterCalls() {
    return g_vSyncSetterCalls + g_targetFpsSetterCalls + g_msaaSetterCalls;
}
__declspec(dllexport) uint32_t MockGetGetterCalls() { return g_getterCalls; }

// Minimal IL2CPP runtime exports required by Il2CppRuntimeApi.
__declspec(dllexport) void* il2cpp_domain_get() { return &g_domain; }

__declspec(dllexport) void** il2cpp_domain_get_assemblies(void*, size_t* size) {
    static void* assemblies[1] = { &g_coreAssembly };
    if (size) *size = 1;
    return assemblies;
}

__declspec(dllexport) void* il2cpp_assembly_get_image(void* assembly) {
    return (assembly == &g_coreAssembly) ? &g_coreImage : nullptr;
}

__declspec(dllexport) const char* il2cpp_image_get_name(void* image) {
    return (image == &g_coreImage) ? "UnityEngine.CoreModule.dll" : nullptr;
}

__declspec(dllexport) void* il2cpp_class_from_name(void* image, const char* ns, const char* name) {
    if (image == &g_coreImage && ns && name &&
        std::strcmp(ns, "UnityEngine") == 0 && std::strcmp(name, "Object") == 0) {
        return &g_objectClass;
    }
    return nullptr;
}

__declspec(dllexport) const char* il2cpp_class_get_name(void* klass) {
    return klass ? static_cast<MockClass*>(klass)->name : nullptr;
}

__declspec(dllexport) const char* il2cpp_class_get_namespace(void* klass) {
    return klass ? static_cast<MockClass*>(klass)->ns : nullptr;
}

__declspec(dllexport) void* il2cpp_class_get_parent(void*) { return nullptr; }
__declspec(dllexport) void* il2cpp_object_get_class(void*) { return &g_objectClass; }
__declspec(dllexport) uint32_t il2cpp_gchandle_new(void*, int) { return 1u; }
__declspec(dllexport) void* il2cpp_gchandle_get_target(uint32_t) { return nullptr; }
__declspec(dllexport) void il2cpp_gchandle_free(uint32_t) {}

__declspec(dllexport) void* il2cpp_resolve_icall(const char* name) {
    if (!name || (g_flags & kFlagStripAll) != 0u) return nullptr;

#ifdef MOCK_UNITY_6000
    if (std::strcmp(name, "UnityEngine.QualitySettings::GetQualityLevel_Injected") == 0) {
        return (g_flags & kFlagStripGetQualityLevel) != 0u ? nullptr : reinterpret_cast<void*>(&IcallGetQualityLevel);
    }
    if (std::strcmp(name, "UnityEngine.QualitySettings::get_vSyncCount_Injected") == 0) return reinterpret_cast<void*>(&IcallGetVSyncCount);
    if (std::strcmp(name, "UnityEngine.QualitySettings::set_vSyncCount_Injected") == 0) {
        return (g_flags & kFlagStripVSyncSetter) != 0u ? nullptr : reinterpret_cast<void*>(&IcallSetVSyncCount);
    }
    if (std::strcmp(name, "UnityEngine.QualitySettings::get_antiAliasing_Injected") == 0) return reinterpret_cast<void*>(&IcallGetAntiAliasing);
    if (std::strcmp(name, "UnityEngine.QualitySettings::set_antiAliasing_Injected") == 0) {
        return (g_flags & kFlagStripMsaaSetter) != 0u ? nullptr : reinterpret_cast<void*>(&IcallSetAntiAliasing);
    }
    if (std::strcmp(name, "UnityEngine.QualitySettings::get_shadowDistance_Injected") == 0) return reinterpret_cast<void*>(&IcallGetShadowDistance);
    if (std::strcmp(name, "UnityEngine.Application::get_targetFrameRate_Injected") == 0) return reinterpret_cast<void*>(&IcallGetTargetFrameRate);
    if (std::strcmp(name, "UnityEngine.Application::set_targetFrameRate_Injected") == 0) {
        return (g_flags & kFlagStripTargetFpsSetter) != 0u ? nullptr : reinterpret_cast<void*>(&IcallSetTargetFrameRate);
    }
    return nullptr;
#else
    if (std::strcmp(name, "UnityEngine.QualitySettings::GetQualityLevel") == 0) {
        return (g_flags & kFlagStripGetQualityLevel) != 0u ? nullptr : reinterpret_cast<void*>(&IcallGetQualityLevel);
    }
    if (std::strcmp(name, "UnityEngine.QualitySettings::get_vSyncCount") == 0) return reinterpret_cast<void*>(&IcallGetVSyncCount);
    if (std::strcmp(name, "UnityEngine.QualitySettings::set_vSyncCount") == 0) {
        return (g_flags & kFlagStripVSyncSetter) != 0u ? nullptr : reinterpret_cast<void*>(&IcallSetVSyncCount);
    }
    if (std::strcmp(name, "UnityEngine.QualitySettings::get_antiAliasing") == 0) return reinterpret_cast<void*>(&IcallGetAntiAliasing);
    if (std::strcmp(name, "UnityEngine.QualitySettings::set_antiAliasing") == 0) {
        return (g_flags & kFlagStripMsaaSetter) != 0u ? nullptr : reinterpret_cast<void*>(&IcallSetAntiAliasing);
    }
    if (std::strcmp(name, "UnityEngine.QualitySettings::get_shadowDistance") == 0) return reinterpret_cast<void*>(&IcallGetShadowDistance);
    if (std::strcmp(name, "UnityEngine.Application::get_targetFrameRate") == 0) return reinterpret_cast<void*>(&IcallGetTargetFrameRate);
    if (std::strcmp(name, "UnityEngine.Application::set_targetFrameRate") == 0) {
        return (g_flags & kFlagStripTargetFpsSetter) != 0u ? nullptr : reinterpret_cast<void*>(&IcallSetTargetFrameRate);
    }
    return nullptr;
#endif
}

} // extern "C"
