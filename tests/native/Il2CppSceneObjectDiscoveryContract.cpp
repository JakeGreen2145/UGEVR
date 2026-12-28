// Native contract tests for Il2CppSceneObjectDiscovery across Unity 2018-2023 direct
// and Unity 6000 _Injected marshalled ABIs.
#include "../../src/Il2CppSceneObjectDiscovery.h"

#include "AllocationProbe.h"
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <thread>

namespace {

using namespace ugevr::il2cpp;

constexpr uint32_t kStripAll = 1u << 0;
constexpr uint32_t kStripMetadataOnly = 1u << 1;
constexpr uint32_t kFaultOnActiveScene = 1u << 2;
constexpr uint32_t kFaultOnGetName = 1u << 3;
constexpr uint32_t kReturnNegativeCount = 1u << 4;

struct MockApi {
    HMODULE mod;
    void (*resetState)(uint32_t) = Symbol<decltype(resetState)>(mod, "MockResetState");
    void (*setFlags)(uint32_t) = Symbol<decltype(setFlags)>(mod, "MockSetFlags");
    void (*loadSingleScene)(int32_t, const wchar_t*, const wchar_t*, int32_t) = Symbol<decltype(loadSingleScene)>(mod, "MockLoadSingleScene");
    void (*setAdditiveScene)(int32_t, int32_t, const wchar_t*, const wchar_t*, int32_t) = Symbol<decltype(setAdditiveScene)>(mod, "MockSetAdditiveScene");
    void (*setSceneCount)(int32_t) = Symbol<decltype(setSceneCount)>(mod, "MockSetSceneCount");
    uint32_t (*nameQueryCalls)() = Symbol<decltype(nameQueryCalls)>(mod, "MockNameQueryCalls");
    uint32_t (*totalIcallCalls)() = Symbol<decltype(totalIcallCalls)>(mod, "MockTotalIcallCalls");
};

int RunAbiSuite(HMODULE mod, bool isUnity6000) {
    const auto expectedAbi = isUnity6000 ? Il2CppSceneAbiMode::Marshalled6000 : Il2CppSceneAbiMode::Direct2018To2023;
    const char* dllName = isUnity6000 ? "Unity 6000" : "Direct";
    MockApi mock{mod};

    mock.resetState(0u);
    Il2CppRuntimeApi api;
    if (api.Initialize(mod) != Il2CppRuntimeStatus::Ok) { return 3; }

    Il2CppSceneObjectDiscovery scene;
    if (scene.Initialize(api) != Il2CppSceneStatus::Ok) { return 4; }
    if (!scene.IsInitialized() || scene.AbiMode() != expectedAbi ||
        scene.OwnerThreadId() != GetCurrentThreadId() ||
        !scene.Diagnostics().hasGetActiveScene || !scene.Diagnostics().hasGetSceneCount ||
        !scene.Diagnostics().hasGetSceneAt || !scene.Diagnostics().hasGetName ||
        !scene.Diagnostics().hasGetPath || !scene.Diagnostics().hasGetIsLoaded ||
        !scene.Diagnostics().hasGetRootCount) {
        return 5;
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
        return 10;
    }

    // --- 2. Steady-state 1,000-frame 0-alloc, 0-name-icall, deduplicated GetIsLoaded (4 icalls/frame) ---
    CheckAllocationProbe();

    const uint32_t nameCallsBefore = mock.nameQueryCalls();
    const uint32_t totalCallsBefore = mock.totalIcallCalls();
    g_allocCount.store(0u, std::memory_order_relaxed);
    g_countAllocs.store(true, std::memory_order_release);
    for (int frame = 0; frame < 1000; ++frame) {
        Il2CppSceneSnapshot steady{};
        steady.scenes[1].handle = 999; // Verify dirty caller buffer is cleanly overwritten.
        if (scene.Poll(&steady) != Il2CppSceneStatus::Ok ||
            steady.sceneGeneration != 1u || steady.changed ||
            steady.activeSceneHandle != 100 ||
            steady.scenes[1].handle != 0) {
            g_countAllocs.store(false, std::memory_order_release);
            return 13;
        }
    }
    g_countAllocs.store(false, std::memory_order_release);
    if (g_allocCount.load(std::memory_order_acquire) != 0u ||
        mock.nameQueryCalls() != nameCallsBefore ||
        (mock.totalIcallCalls() - totalCallsBefore) != 4000u) {
        std::fprintf(stderr, "%s 1000-frame steady-state failed (allocs=%llu, nameCalls=%u->%u, icalls=%u)\n",
                     dllName, static_cast<unsigned long long>(g_allocCount.load()),
                     nameCallsBefore, mock.nameQueryCalls(),
                     mock.totalIcallCalls() - totalCallsBefore);
        return 14;
    }

    // --- 3. Single-scene load transition -> gen 2, changed=true ---
    mock.loadSingleScene(200, L"Level01", L"Assets/Scenes/Level01.unity", 45);
    if (scene.Poll(&snap) != Il2CppSceneStatus::Ok ||
        snap.sceneGeneration != 2u || !snap.changed ||
        snap.activeSceneHandle != 200 || snap.activeSceneRootCount != 45 ||
        std::strcmp(snap.activeSceneName, "Level01") != 0) {
        return 20;
    }

    // --- 4. Additive load transition -> gen 3, changed=true ---
    mock.setAdditiveScene(1, 201, L"LightingChunkA", L"Assets/Scenes/LightingChunkA.unity", 8);
    if (scene.Poll(&snap) != Il2CppSceneStatus::Ok ||
        snap.sceneGeneration != 3u || !snap.changed ||
        snap.activeSceneHandle != 200 || snap.sceneCount != 2 || snap.enumeratedCount != 2u ||
        std::strcmp(snap.scenes[1].name, "LightingChunkA") != 0) {
        return 21;
    }

    // --- 5. Same-frame additive swap (same activeHandle=200 & sceneCount=2, different handle 201->202!) -> gen 4 ---
    mock.setAdditiveScene(1, 202, L"LightingChunkB", L"Assets/Scenes/LightingChunkB.unity", 9);
    if (scene.Poll(&snap) != Il2CppSceneStatus::Ok ||
        snap.sceneGeneration != 4u || !snap.changed ||
        snap.activeSceneHandle != 200 || snap.sceneCount != 2 ||
        snap.scenes[1].handle != 202 ||
        std::strcmp(snap.scenes[1].name, "LightingChunkB") != 0) {
        return 22;
    }

    // --- 6. Additive unload transition (sceneCount 2->1) -> gen 5 ---
    mock.setSceneCount(1);
    if (scene.Poll(&snap) != Il2CppSceneStatus::Ok ||
        snap.sceneGeneration != 5u || !snap.changed || snap.sceneCount != 1 ||
        scene.Diagnostics().transitionCount != 4ull) {
        return 23;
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
            return 25;
        }
    }

    // --- 8. SEH fault protection & negative sceneCount rejection (zeroes dirty outSnapshot) ---
    mock.setFlags(kFaultOnActiveScene);
    snap.activeSceneHandle = 777;
    if (scene.Poll(&snap) != Il2CppSceneStatus::Fault ||
        snap.activeSceneHandle != 0 ||
        scene.Diagnostics().sehFaults != 1ull) {
        return 30;
    }
    mock.setFlags(kReturnNegativeCount);
    snap.activeSceneHandle = 777;
    if (scene.Poll(&snap) != Il2CppSceneStatus::InvalidValue || snap.activeSceneHandle != 0) {
        return 31;
    }
    mock.setFlags(kFaultOnGetName);
    mock.loadSingleScene(300, L"FaultScene", L"Assets/Scenes/FaultScene.unity", 5);
    snap.activeSceneHandle = 777;
    if (scene.Poll(&snap) != Il2CppSceneStatus::Fault ||
        snap.activeSceneHandle != 0 ||
        scene.Diagnostics().sehFaults != 2ull) {
        return 32;
    }
    mock.setFlags(0u);

    // Clean Reset()
    if (scene.Reset() != Il2CppSceneStatus::Ok || scene.IsInitialized()) {
        return 35;
    }

    // --- 9. Stripped metadata still detects transitions; full strip fails closed ---
    mock.resetState(kStripMetadataOnly);
    Il2CppSceneObjectDiscovery minimal;
    if (minimal.Initialize(api) != Il2CppSceneStatus::Ok ||
        minimal.Diagnostics().hasGetName || !minimal.Diagnostics().hasGetActiveScene) {
        return 40;
    }
    if (minimal.Poll(&snap) != Il2CppSceneStatus::Ok || snap.sceneGeneration != 1u ||
        snap.activeSceneHandle != 100 || snap.activeSceneName[0] != '\0') {
        return 41;
    }
    mock.loadSingleScene(400, L"Next", L"Assets/Next.unity", 1);
    if (minimal.Poll(&snap) != Il2CppSceneStatus::Ok || snap.sceneGeneration != 2u || !snap.changed) {
        return 42;
    }

    mock.resetState(kStripAll);
    Il2CppSceneObjectDiscovery stripped;
    if (stripped.Initialize(api) != Il2CppSceneStatus::MissingExport ||
        stripped.IsInitialized() || stripped.Diagnostics().resolvedIcallCount != 0u) {
        return 43;
    }
    return 0;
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

int wmain(int argc, wchar_t** argv) {
    return RunBridgeContract(argc, argv, RunAbiSuite, TestUninitialized);
}
