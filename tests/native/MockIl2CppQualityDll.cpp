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

struct MockDomain {};
struct MockAssembly {};
struct MockImage {};
struct MockClass { const char* ns; const char* name; };

MockDomain g_domain{};
MockImage g_coreImage{};
MockAssembly g_coreAssembly{};
MockClass g_objectClass{ "UnityEngine", "Object" };

uint32_t g_flags = 0u;
int32_t g_vSyncCount = 1;
int32_t g_antiAliasing = 8;
int32_t g_targetFrameRate = 60;
float g_shadowDistance = 150.0f;

uint32_t g_vSyncSetterCalls = 0u;
uint32_t g_targetFpsSetterCalls = 0u;
uint32_t g_msaaSetterCalls = 0u;
uint32_t g_getterCalls = 0u;

using ReentrancyHookFn = void (*)();
ReentrancyHookFn g_reentrancyHook = nullptr;

void InvokeReentrancyHook() {
    if (g_reentrancyHook) {
        g_reentrancyHook();
    }
}

void TriggerAccessViolation() {
    volatile int* bad = nullptr;
    *bad = 42;
}

int32_t IcallGetVSyncCount() {
    g_getterCalls++;
    InvokeReentrancyHook();
    if ((g_flags & kFlagFaultOnRead) != 0u) TriggerAccessViolation();
    return g_vSyncCount;
}

void IcallSetVSyncCount(int32_t value) {
    g_vSyncSetterCalls++;
    InvokeReentrancyHook();
    if ((g_flags & kFlagFaultOnWrite) != 0u) TriggerAccessViolation();
    if ((g_flags & kFlagRejectVSyncRestore) != 0u && value != 0) {
        // Simulate driver/engine rejecting restore back to non-zero VSync.
        return;
    }
    g_vSyncCount = value;
}

int32_t IcallGetAntiAliasing() {
    g_getterCalls++;
    InvokeReentrancyHook();
    if ((g_flags & kFlagFaultOnRead) != 0u) TriggerAccessViolation();
    return g_antiAliasing;
}

void IcallSetAntiAliasing(int32_t value) {
    g_msaaSetterCalls++;
    InvokeReentrancyHook();
    if ((g_flags & kFlagFaultOnWrite) != 0u) TriggerAccessViolation();
    if ((g_flags & kFlagRejectFirstMsaaWriteNoChange) != 0u) {
        return;
    }
    if ((g_flags & kFlagMutateWrongOnFirstMsaaWrite) != 0u) {
        // Mutates to a different value than requested AND different from original!
        g_antiAliasing = 2;
        return;
    }
    if ((g_flags & kFlagClampMsaaRestoreTo4) != 0u && value == 8) {
        // Engine clamps restore of 8x MSAA down to 4x (not exact original 8x!).
        g_antiAliasing = 4;
        return;
    }
    g_antiAliasing = value;
}

float IcallGetShadowDistance() {
    g_getterCalls++;
    if ((g_flags & kFlagFaultOnRead) != 0u) TriggerAccessViolation();
    return g_shadowDistance;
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
    g_vSyncCount = 1;
    g_antiAliasing = 8;
    g_targetFrameRate = 60;
    g_shadowDistance = 150.0f;
    g_vSyncSetterCalls = 0u;
    g_targetFpsSetterCalls = 0u;
    g_msaaSetterCalls = 0u;
    g_getterCalls = 0u;
    g_reentrancyHook = nullptr;
}

__declspec(dllexport) void MockSetFlags(uint32_t flags) { g_flags = flags; }
__declspec(dllexport) void MockSetValues(int32_t vsync, int32_t aa, int32_t targetFps, float shadowDist) {
    g_vSyncCount = vsync;
    g_antiAliasing = aa;
    g_targetFrameRate = targetFps;
    g_shadowDistance = shadowDist;
}
__declspec(dllexport) void MockSetReentrancyHook(ReentrancyHookFn hook) { g_reentrancyHook = hook; }
__declspec(dllexport) int32_t MockGetVSyncDirect() { return g_vSyncCount; }
__declspec(dllexport) int32_t MockGetAntiAliasingDirect() { return g_antiAliasing; }
__declspec(dllexport) int32_t MockGetTargetFrameRateDirect() { return g_targetFrameRate; }
__declspec(dllexport) float MockGetShadowDistanceDirect() { return g_shadowDistance; }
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
