// Mock IL2CPP GameAssembly DLL for offline Il2CppSceneObjectDiscovery contract tests.
// Supports Unity 2018-2023 direct (Il2CppString* return) and Unity 6000 _Injected
// (ManagedSpanWrapper out-param) ABIs across single-scene loads, additive loads/unloads,
// same-frame additive swaps, SEH fault simulation, negative count rejection, and stripped icalls.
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

struct MockSceneHandle { int32_t handle; };
struct MockSpan { const void* begin; int32_t length; int32_t padding; };
struct MockDomain { int id; };

struct MockIl2CppString {
    void* klass;
    void* monitor;
    int32_t length;
    wchar_t chars[128];
};

struct MockSceneData {
    int32_t handle;
    uint8_t isLoaded;
    int32_t rootCount;
    MockIl2CppString name;
    MockIl2CppString path;
};

constexpr uint32_t kStripAll = 1u << 0;
constexpr uint32_t kStripMetadataOnly = 1u << 1;
constexpr uint32_t kFaultOnActiveScene = 1u << 2;
constexpr uint32_t kFaultOnGetName = 1u << 3;
constexpr uint32_t kReturnNegativeCount = 1u << 4;

MockDomain g_domain{1};

constexpr size_t kMaxMockScenes = 40u;
MockSceneData g_scenes[kMaxMockScenes]{};
int32_t g_sceneCount = 0;
int32_t g_activeHandle = 0;
uint32_t g_flags = 0u;
using ReentrancyHookFn = void(__cdecl*)();
ReentrancyHookFn g_reentrancyHook = nullptr;
std::atomic<uint32_t> g_nameQueryCalls{0u};
std::atomic<uint32_t> g_totalIcallCalls{0u};

void InitString(MockIl2CppString& dst, const wchar_t* text) {
    dst.klass = nullptr;
    dst.monitor = nullptr;
    int32_t len = 0;
    while (text[len] != L'\0' && len < 127) { dst.chars[len] = text[len]; ++len; }
    dst.chars[len] = L'\0';
    dst.length = len;
}

MockSceneData* FindScene(int32_t handle) noexcept {
    for (int32_t i = 0; i < g_sceneCount && i < static_cast<int32_t>(kMaxMockScenes); ++i) {
        if (g_scenes[i].handle == handle) return &g_scenes[i];
    }
    return nullptr;
}

void Icall_GetActiveScene(MockSceneHandle* outHandle) {
    g_totalIcallCalls.fetch_add(1u, std::memory_order_relaxed);
    if (g_reentrancyHook) g_reentrancyHook();
    if (g_flags & kFaultOnActiveScene) {
        volatile int* bad = nullptr;
        (void)*bad;
    }
    if (outHandle) outHandle->handle = g_activeHandle;
}

int32_t Icall_GetSceneCount() {
    g_totalIcallCalls.fetch_add(1u, std::memory_order_relaxed);
    if (g_flags & kReturnNegativeCount) return -3;
    return g_sceneCount;
}

void Icall_GetSceneAt(int32_t index, MockSceneHandle* outHandle) {
    g_totalIcallCalls.fetch_add(1u, std::memory_order_relaxed);
    if (!outHandle) return;
    if (index >= 0 && index < g_sceneCount && index < static_cast<int32_t>(kMaxMockScenes)) {
        outHandle->handle = g_scenes[index].handle;
    } else {
        outHandle->handle = 0;
    }
}

uint8_t Icall_GetIsLoaded(int32_t handle) {
    g_totalIcallCalls.fetch_add(1u, std::memory_order_relaxed);
    auto* s = FindScene(handle);
    return s ? s->isLoaded : 0u;
}

int32_t Icall_GetRootCount(int32_t handle) {
    g_totalIcallCalls.fetch_add(1u, std::memory_order_relaxed);
    auto* s = FindScene(handle);
    return s ? s->rootCount : 0;
}

#ifndef MOCK_UNITY_6000
MockIl2CppString* Icall_GetNameDirect(int32_t handle) {
    g_totalIcallCalls.fetch_add(1u, std::memory_order_relaxed);
    g_nameQueryCalls.fetch_add(1u, std::memory_order_relaxed);
    if (g_flags & kFaultOnGetName) {
        volatile int* bad = nullptr;
        (void)*bad;
    }
    auto* s = FindScene(handle);
    return s ? &s->name : nullptr;
}

MockIl2CppString* Icall_GetPathDirect(int32_t handle) {
    g_totalIcallCalls.fetch_add(1u, std::memory_order_relaxed);
    auto* s = FindScene(handle);
    return s ? &s->path : nullptr;
}
#else
void Icall_GetNameInjected(int32_t handle, MockSpan* outSpan) {
    g_totalIcallCalls.fetch_add(1u, std::memory_order_relaxed);
    g_nameQueryCalls.fetch_add(1u, std::memory_order_relaxed);
    if (g_flags & kFaultOnGetName) {
        volatile int* bad = nullptr;
        (void)*bad;
    }
    if (!outSpan) return;
    auto* s = FindScene(handle);
    if (s) {
        outSpan->begin = s->name.chars;
        outSpan->length = s->name.length;
    } else {
        outSpan->begin = nullptr;
        outSpan->length = 0;
    }
}

void Icall_GetPathInjected(int32_t handle, MockSpan* outSpan) {
    g_totalIcallCalls.fetch_add(1u, std::memory_order_relaxed);
    if (!outSpan) return;
    auto* s = FindScene(handle);
    if (s) {
        outSpan->begin = s->path.chars;
        outSpan->length = s->path.length;
    } else {
        outSpan->begin = nullptr;
        outSpan->length = 0;
    }
}
#endif

} // namespace

MOCK_EXPORT void* il2cpp_domain_get() { return &g_domain; }
MOCK_EXPORT const wchar_t* il2cpp_string_chars(void* s) { return s ? static_cast<MockIl2CppString*>(s)->chars : nullptr; }
MOCK_EXPORT int32_t il2cpp_string_length(void* s) { return s ? static_cast<MockIl2CppString*>(s)->length : 0; }

MOCK_EXPORT void* il2cpp_resolve_icall(const char* name) {
    if (!name || (g_flags & kStripAll)) return nullptr;

    if (std::strcmp(name, "UnityEngine.SceneManagement.SceneManager::GetActiveScene_Injected") == 0)
        return reinterpret_cast<void*>(&Icall_GetActiveScene);
    if (std::strcmp(name, "UnityEngine.SceneManagement.SceneManager::get_sceneCount") == 0)
        return reinterpret_cast<void*>(&Icall_GetSceneCount);
    if (std::strcmp(name, "UnityEngine.SceneManagement.SceneManager::GetSceneAt_Injected") == 0)
        return reinterpret_cast<void*>(&Icall_GetSceneAt);

    if (!(g_flags & kStripMetadataOnly)) {
        if (std::strcmp(name, "UnityEngine.SceneManagement.Scene::GetIsLoadedInternal") == 0)
            return reinterpret_cast<void*>(&Icall_GetIsLoaded);
        if (std::strcmp(name, "UnityEngine.SceneManagement.Scene::GetRootCountInternal") == 0)
            return reinterpret_cast<void*>(&Icall_GetRootCount);
#ifdef MOCK_UNITY_6000
        if (std::strcmp(name, "UnityEngine.SceneManagement.Scene::GetNameInternal_Injected") == 0)
            return reinterpret_cast<void*>(&Icall_GetNameInjected);
        if (std::strcmp(name, "UnityEngine.SceneManagement.Scene::GetPathInternal_Injected") == 0)
            return reinterpret_cast<void*>(&Icall_GetPathInjected);
#else
        if (std::strcmp(name, "UnityEngine.SceneManagement.Scene::GetNameInternal") == 0)
            return reinterpret_cast<void*>(&Icall_GetNameDirect);
        if (std::strcmp(name, "UnityEngine.SceneManagement.Scene::GetPathInternal") == 0)
            return reinterpret_cast<void*>(&Icall_GetPathDirect);
#endif
    }
    return nullptr;
}

// --- Test controls ---
MOCK_EXPORT void MockResetState(uint32_t flags) {
    g_flags = flags;
    g_reentrancyHook = nullptr;
    g_nameQueryCalls.store(0u, std::memory_order_relaxed);
    g_totalIcallCalls.store(0u, std::memory_order_relaxed);
    std::memset(g_scenes, 0, sizeof(g_scenes));

    g_sceneCount = 1;
    g_activeHandle = 100;
    g_scenes[0].handle = 100;
    g_scenes[0].isLoaded = 1u;
    g_scenes[0].rootCount = 12;
    InitString(g_scenes[0].name, L"MainMenu");
    InitString(g_scenes[0].path, L"Assets/Scenes/MainMenu.unity");
}

MOCK_EXPORT void MockSetFlags(uint32_t flags) { g_flags = flags; }
MOCK_EXPORT void MockSetReentrancyHook(ReentrancyHookFn hook) { g_reentrancyHook = hook; }

MOCK_EXPORT void MockLoadSingleScene(int32_t handle, const wchar_t* name, const wchar_t* path, int32_t roots) {
    std::memset(g_scenes, 0, sizeof(g_scenes));
    g_sceneCount = 1;
    g_activeHandle = handle;
    g_scenes[0].handle = handle;
    g_scenes[0].isLoaded = 1u;
    g_scenes[0].rootCount = roots;
    InitString(g_scenes[0].name, name ? name : L"");
    InitString(g_scenes[0].path, path ? path : L"");
}

MOCK_EXPORT void MockSetAdditiveScene(int32_t slot, int32_t handle, const wchar_t* name, const wchar_t* path, int32_t roots) {
    if (slot < 0 || slot >= static_cast<int32_t>(kMaxMockScenes)) return;
    g_scenes[slot].handle = handle;
    g_scenes[slot].isLoaded = 1u;
    g_scenes[slot].rootCount = roots;
    InitString(g_scenes[slot].name, name ? name : L"");
    InitString(g_scenes[slot].path, path ? path : L"");
    if (slot + 1 > g_sceneCount) g_sceneCount = slot + 1;
}

MOCK_EXPORT void MockSetSceneCount(int32_t count) { g_sceneCount = count; }
MOCK_EXPORT uint32_t MockNameQueryCalls() { return g_nameQueryCalls.load(std::memory_order_relaxed); }
MOCK_EXPORT uint32_t MockTotalIcallCalls() { return g_totalIcallCalls.load(std::memory_order_relaxed); }
