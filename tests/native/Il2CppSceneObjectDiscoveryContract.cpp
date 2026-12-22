// Native contract tests for Il2CppSceneObjectDiscovery across Unity 2018-2023 direct
// and Unity 6000 _Injected marshalled ABIs.
#include "../../src/Il2CppSceneObjectDiscovery.h"

#include <atomic>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <new>
#include <thread>

namespace {

std::atomic<bool> g_trackAllocations{false};
std::atomic<uint64_t> g_allocationCount{0u};

} // namespace

void* operator new(std::size_t size) {
    if (g_trackAllocations.load(std::memory_order_relaxed)) {
        g_allocationCount.fetch_add(1u, std::memory_order_relaxed);
    }
    void* p = std::malloc(size ? size : 1u);
    if (!p) throw std::bad_alloc();
    return p;
}

void operator delete(void* p) noexcept { std::free(p); }
void operator delete(void* p, std::size_t) noexcept { std::free(p); }

namespace {

using namespace ugevr::il2cpp;

constexpr uint32_t kStripAll = 1u << 0;
constexpr uint32_t kStripMetadataOnly = 1u << 1;
constexpr uint32_t kFaultOnActiveScene = 1u << 2;
constexpr uint32_t kFaultOnGetName = 1u << 3;
constexpr uint32_t kReturnNegativeCount = 1u << 4;

struct MockApi {
    void (*resetState)(uint32_t) = nullptr;
    void (*setFlags)(uint32_t) = nullptr;
    void (*loadSingleScene)(int32_t, const wchar_t*, const wchar_t*, int32_t) = nullptr;
    void (*setAdditiveScene)(int32_t, int32_t, const wchar_t*, const wchar_t*, int32_t) = nullptr;
    void (*setSceneCount)(int32_t) = nullptr;
    uint32_t (*nameQueryCalls)() = nullptr;
    uint32_t (*totalIcallCalls)() = nullptr;
};

bool LoadMockApi(HMODULE mod, MockApi& m) {
    auto load = [mod](const char* name) -> void* {
        return reinterpret_cast<void*>(GetProcAddress(mod, name));
    };
    m.resetState = reinterpret_cast<decltype(m.resetState)>(load("MockResetState"));
    m.setFlags = reinterpret_cast<decltype(m.setFlags)>(load("MockSetFlags"));
    m.loadSingleScene = reinterpret_cast<decltype(m.loadSingleScene)>(load("MockLoadSingleScene"));
    m.setAdditiveScene = reinterpret_cast<decltype(m.setAdditiveScene)>(load("MockSetAdditiveScene"));
    m.setSceneCount = reinterpret_cast<decltype(m.setSceneCount)>(load("MockSetSceneCount"));
    m.nameQueryCalls = reinterpret_cast<decltype(m.nameQueryCalls)>(load("MockNameQueryCalls"));
    m.totalIcallCalls = reinterpret_cast<decltype(m.totalIcallCalls)>(load("MockTotalIcallCalls"));
    return m.resetState && m.setFlags && m.loadSingleScene && m.setAdditiveScene &&
           m.setSceneCount && m.nameQueryCalls && m.totalIcallCalls;
}

int RunAbiSuite(const char* dllName, Il2CppSceneAbiMode expectedAbi) {
    HMODULE mod = LoadLibraryA(dllName);
    if (!mod) {
        std::fprintf(stderr, "Failed to load %s (err=%lu)\n", dllName, GetLastError());
        return 1;
    }

    MockApi mock{};
    if (!LoadMockApi(mod, mock)) {
        FreeLibrary(mod);
        return 2;
    }

    int suiteRc = 0;
    {
        mock.resetState(0u);
        Il2CppRuntimeApi api;
        if (api.Initialize(mod) != Il2CppRuntimeStatus::Ok) { suiteRc = 3; goto cleanup; }

        Il2CppSceneObjectDiscovery scene;
        if (scene.Initialize(api) != Il2CppSceneStatus::Ok) { suiteRc = 4; goto cleanup; }
        if (!scene.IsInitialized() || scene.AbiMode() != expectedAbi ||
            scene.OwnerThreadId() != GetCurrentThreadId() ||
            !scene.Diagnostics().hasGetActiveScene || !scene.Diagnostics().hasGetSceneCount ||
            !scene.Diagnostics().hasGetSceneAt || !scene.Diagnostics().hasGetName ||
            !scene.Diagnostics().hasGetPath || !scene.Diagnostics().hasGetIsLoaded ||
            !scene.Diagnostics().hasGetRootCount) {
            suiteRc = 5; goto cleanup;
        }

        // --- 1. Baseline poll -> gen 1, changed=true, metadata populated (active scene deduplicated: 1 name call) ---
        Il2CppSceneSnapshot snap{};
        if (scene.Poll(&snap) != Il2CppSceneStatus::Ok ||
            snap.sceneGeneration != 1u || !snap.changed ||
            snap.activeSceneHandle != 100 || !snap.activeSceneLoaded ||
            snap.activeSceneRootCount != 12 || snap.sceneCount != 1 ||
            snap.enumeratedCount != 1u || snap.truncated ||
            std::strcmp(snap.activeSceneName, "MainMenu") != 0 ||
            std::strcmp(snap.activeScenePath, "Assets/Scenes/MainMenu.unity") != 0 ||
            std::strcmp(snap.scenes[0].name, "MainMenu") != 0 ||
            snap.scenes[0].rootCount != 12 ||
            mock.nameQueryCalls() != 1u) {
            suiteRc = 10; goto cleanup;
        }

        // --- 2. Steady-state 1,000-frame 0-alloc, 0-name-icall, deduplicated GetIsLoaded (4 icalls/frame) ---
        g_allocationCount.store(0u, std::memory_order_relaxed);
        g_trackAllocations.store(true, std::memory_order_release);
        int* probe = new int(29);
        delete probe;
        g_trackAllocations.store(false, std::memory_order_release);
        if (g_allocationCount.load(std::memory_order_acquire) == 0u) { suiteRc = 12; goto cleanup; }

        const uint32_t nameCallsBefore = mock.nameQueryCalls();
        const uint32_t totalCallsBefore = mock.totalIcallCalls();
        g_allocationCount.store(0u, std::memory_order_relaxed);
        g_trackAllocations.store(true, std::memory_order_release);
        for (int frame = 0; frame < 1000; ++frame) {
            Il2CppSceneSnapshot steady{};
            steady.scenes[1].handle = 999; // Verify dirty caller buffer is cleanly overwritten.
            if (scene.Poll(&steady) != Il2CppSceneStatus::Ok ||
                steady.sceneGeneration != 1u || steady.changed ||
                steady.activeSceneHandle != 100 ||
                steady.scenes[1].handle != 0) {
                g_trackAllocations.store(false, std::memory_order_release);
                suiteRc = 13; goto cleanup;
            }
        }
        g_trackAllocations.store(false, std::memory_order_release);
        if (g_allocationCount.load(std::memory_order_acquire) != 0u ||
            mock.nameQueryCalls() != nameCallsBefore ||
            (mock.totalIcallCalls() - totalCallsBefore) != 4000u) {
            std::fprintf(stderr, "%s 1000-frame steady-state failed (allocs=%llu, nameCalls=%u->%u, icalls=%u)\n",
                         dllName, static_cast<unsigned long long>(g_allocationCount.load()),
                         nameCallsBefore, mock.nameQueryCalls(),
                         mock.totalIcallCalls() - totalCallsBefore);
            suiteRc = 14; goto cleanup;
        }

        // --- 3. Single-scene load transition -> gen 2, changed=true ---
        mock.loadSingleScene(200, L"Level01", L"Assets/Scenes/Level01.unity", 45);
        if (scene.Poll(&snap) != Il2CppSceneStatus::Ok ||
            snap.sceneGeneration != 2u || !snap.changed ||
            snap.activeSceneHandle != 200 || snap.activeSceneRootCount != 45 ||
            std::strcmp(snap.activeSceneName, "Level01") != 0) {
            suiteRc = 20; goto cleanup;
        }

        // --- 4. Additive load transition -> gen 3, changed=true ---
        mock.setAdditiveScene(1, 201, L"LightingChunkA", L"Assets/Scenes/LightingChunkA.unity", 8);
        if (scene.Poll(&snap) != Il2CppSceneStatus::Ok ||
            snap.sceneGeneration != 3u || !snap.changed ||
            snap.activeSceneHandle != 200 || snap.sceneCount != 2 || snap.enumeratedCount != 2u ||
            std::strcmp(snap.scenes[1].name, "LightingChunkA") != 0) {
            suiteRc = 21; goto cleanup;
        }

        // --- 5. Same-frame additive swap (same activeHandle=200 & sceneCount=2, different handle 201->202!) -> gen 4 ---
        mock.setAdditiveScene(1, 202, L"LightingChunkB", L"Assets/Scenes/LightingChunkB.unity", 9);
        if (scene.Poll(&snap) != Il2CppSceneStatus::Ok ||
            snap.sceneGeneration != 4u || !snap.changed ||
            snap.activeSceneHandle != 200 || snap.sceneCount != 2 ||
            snap.scenes[1].handle != 202 ||
            std::strcmp(snap.scenes[1].name, "LightingChunkB") != 0) {
            suiteRc = 22; goto cleanup;
        }

        // --- 6. Additive unload transition (sceneCount 2->1) -> gen 5 ---
        mock.setSceneCount(1);
        if (scene.Poll(&snap) != Il2CppSceneStatus::Ok ||
            snap.sceneGeneration != 5u || !snap.changed || snap.sceneCount != 1 ||
            scene.Diagnostics().transitionCount != 4ull) {
            suiteRc = 23; goto cleanup;
        }

        // --- 7. Owner-thread guard regression: wrong thread touches 0 icalls ---
        {
            const uint32_t icallsBefore = mock.totalIcallCalls();
            std::atomic<int> wtRc{0};
            std::thread worker([&]() {
                Il2CppSceneSnapshot ws{};
                if (scene.Poll(&ws) != Il2CppSceneStatus::WrongThread) { wtRc = 1; return; }
                if (scene.Reset() != Il2CppSceneStatus::WrongThread) { wtRc = 2; return; }
                if (scene.Initialize(api) != Il2CppSceneStatus::WrongThread) { wtRc = 3; return; }
            });
            worker.join();
            if (wtRc.load() != 0 || mock.totalIcallCalls() != icallsBefore || !scene.IsInitialized()) {
                suiteRc = 25; goto cleanup;
            }
        }

        // --- 8. SEH fault protection & negative sceneCount rejection (zeroes dirty outSnapshot) ---
        mock.setFlags(kFaultOnActiveScene);
        snap.activeSceneHandle = 777;
        if (scene.Poll(&snap) != Il2CppSceneStatus::Fault ||
            snap.activeSceneHandle != 0 ||
            scene.Diagnostics().sehFaults != 1ull) {
            suiteRc = 30; goto cleanup;
        }
        mock.setFlags(kReturnNegativeCount);
        snap.activeSceneHandle = 777;
        if (scene.Poll(&snap) != Il2CppSceneStatus::InvalidValue || snap.activeSceneHandle != 0) {
            suiteRc = 31; goto cleanup;
        }
        mock.setFlags(kFaultOnGetName);
        mock.loadSingleScene(300, L"FaultScene", L"Assets/Scenes/FaultScene.unity", 5);
        snap.activeSceneHandle = 777;
        if (scene.Poll(&snap) != Il2CppSceneStatus::Fault ||
            snap.activeSceneHandle != 0 ||
            scene.Diagnostics().sehFaults != 2ull) {
            suiteRc = 32; goto cleanup;
        }
        mock.setFlags(0u);

        // Clean Reset()
        if (scene.Reset() != Il2CppSceneStatus::Ok || scene.IsInitialized()) {
            suiteRc = 35; goto cleanup;
        }

        // --- 9. Stripped metadata still detects transitions; full strip fails closed ---
        mock.resetState(kStripMetadataOnly);
        Il2CppSceneObjectDiscovery minimal;
        if (minimal.Initialize(api) != Il2CppSceneStatus::Ok ||
            minimal.Diagnostics().hasGetName || !minimal.Diagnostics().hasGetActiveScene) {
            suiteRc = 40; goto cleanup;
        }
        if (minimal.Poll(&snap) != Il2CppSceneStatus::Ok || snap.sceneGeneration != 1u ||
            snap.activeSceneHandle != 100 || snap.activeSceneName[0] != '\0') {
            suiteRc = 41; goto cleanup;
        }
        mock.loadSingleScene(400, L"Next", L"Assets/Next.unity", 1);
        if (minimal.Poll(&snap) != Il2CppSceneStatus::Ok || snap.sceneGeneration != 2u || !snap.changed) {
            suiteRc = 42; goto cleanup;
        }

        mock.resetState(kStripAll);
        Il2CppSceneObjectDiscovery stripped;
        if (stripped.Initialize(api) != Il2CppSceneStatus::MissingExport ||
            stripped.IsInitialized() || stripped.Diagnostics().resolvedIcallCount != 0u) {
            suiteRc = 43; goto cleanup;
        }
    }
cleanup:
    FreeLibrary(mod);
    return suiteRc;
}

int TestUninitialized() {
    Il2CppSceneObjectDiscovery scene;
    Il2CppRuntimeApi uninitApi;
    if (scene.Initialize(uninitApi) != Il2CppSceneStatus::NotInitialized) return 100;
    Il2CppSceneSnapshot snap{};
    if (scene.Poll(&snap) != Il2CppSceneStatus::NotInitialized) return 101;
    if (scene.Poll(nullptr) != Il2CppSceneStatus::InvalidArgument) return 102;
    return 0;
}

} // namespace

int main() {
    if (const int rc = TestUninitialized()) {
        std::fprintf(stderr, "TestUninitialized failed: %d\n", rc);
        return rc;
    }
    if (const int rc = RunAbiSuite("MockIl2CppScene2021.dll", Il2CppSceneAbiMode::Direct2018To2023)) {
        std::fprintf(stderr, "Direct2018To2023 suite failed: %d\n", rc);
        return rc;
    }
    if (const int rc = RunAbiSuite("MockIl2CppScene6000.dll", Il2CppSceneAbiMode::Marshalled6000)) {
        std::fprintf(stderr, "Marshalled6000 suite failed: %d\n", rc);
        return rc;
    }
    std::printf("Il2CppSceneObjectDiscovery contract tests passed (Direct 2018-2023 + Marshalled 6000, 1000-frame 0-alloc)\n");
    return 0;
}
