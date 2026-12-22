// Dynamic-DLL contract tests for UgevrIl2CppSceneDiscovery.dll (Il2CppSceneDiscoveryAbi).
// Loads the compiled C-ABI DLL dynamically via LoadLibraryW + GetProcAddress and exercises
// Direct 2018-2023 and Unity 6000 _Injected mocks end-to-end.
// When compiled with -DUGEVR_STATIC_ZERO_ALLOC_PROBE, also verifies 0 heap allocations
// across 1,000 steady-state C-ABI calls via global operator new override.
#include "../../src/Il2CppSceneDiscoveryAbi.h"

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <Windows.h>

#include <atomic>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <new>
#include <thread>

#ifdef UGEVR_STATIC_ZERO_ALLOC_PROBE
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
#endif

namespace {

constexpr uint32_t kStripAll = 1u << 0;

struct AbiExports {
    uint32_t (__cdecl* getAbiVersion)() = nullptr;
    int32_t (__cdecl* initialize)(const UgevrIl2CppSceneInitParams*) = nullptr;
    int32_t (__cdecl* pollScene)(UgevrIl2CppSceneSnapshotC*) = nullptr;
    int32_t (__cdecl* readDiagnostics)(UgevrIl2CppSceneDiagnosticsC*) = nullptr;
    int32_t (__cdecl* shutdown)() = nullptr;
};

using ReentrancyHookFn = void(__cdecl*)();

struct MockExports {
    void (*resetState)(uint32_t) = nullptr;
    void (*setReentrancyHook)(ReentrancyHookFn) = nullptr;
    void (*loadSingleScene)(int32_t, const wchar_t*, const wchar_t*, int32_t) = nullptr;
    void (*setAdditiveScene)(int32_t, int32_t, const wchar_t*, const wchar_t*, int32_t) = nullptr;
    void (*setSceneCount)(int32_t) = nullptr;
    uint32_t (*nameQueryCalls)() = nullptr;
};

bool LoadAbiExports(HMODULE dll, AbiExports& out) {
#ifdef UGEVR_STATIC_ZERO_ALLOC_PROBE
    (void)dll;
    out.getAbiVersion = &UgevrIl2CppScene_GetAbiVersion;
    out.initialize = &UgevrIl2CppScene_Initialize;
    out.pollScene = &UgevrIl2CppScene_PollScene;
    out.readDiagnostics = &UgevrIl2CppScene_ReadDiagnostics;
    out.shutdown = &UgevrIl2CppScene_Shutdown;
    return true;
#else
    auto load = [dll](const char* name) -> void* {
        return reinterpret_cast<void*>(GetProcAddress(dll, name));
    };
    out.getAbiVersion = reinterpret_cast<decltype(out.getAbiVersion)>(load("UgevrIl2CppScene_GetAbiVersion"));
    out.initialize = reinterpret_cast<decltype(out.initialize)>(load("UgevrIl2CppScene_Initialize"));
    out.pollScene = reinterpret_cast<decltype(out.pollScene)>(load("UgevrIl2CppScene_PollScene"));
    out.readDiagnostics = reinterpret_cast<decltype(out.readDiagnostics)>(load("UgevrIl2CppScene_ReadDiagnostics"));
    out.shutdown = reinterpret_cast<decltype(out.shutdown)>(load("UgevrIl2CppScene_Shutdown"));
    return out.getAbiVersion && out.initialize && out.pollScene && out.readDiagnostics && out.shutdown;
#endif
}

bool LoadMockExports(HMODULE mod, MockExports& out) {
    auto load = [mod](const char* name) -> void* {
        return reinterpret_cast<void*>(GetProcAddress(mod, name));
    };
    out.resetState = reinterpret_cast<decltype(out.resetState)>(load("MockResetState"));
    out.setReentrancyHook = reinterpret_cast<decltype(out.setReentrancyHook)>(load("MockSetReentrancyHook"));
    out.loadSingleScene = reinterpret_cast<decltype(out.loadSingleScene)>(load("MockLoadSingleScene"));
    out.setAdditiveScene = reinterpret_cast<decltype(out.setAdditiveScene)>(load("MockSetAdditiveScene"));
    out.setSceneCount = reinterpret_cast<decltype(out.setSceneCount)>(load("MockSetSceneCount"));
    out.nameQueryCalls = reinterpret_cast<decltype(out.nameQueryCalls)>(load("MockNameQueryCalls"));
    return out.resetState && out.setReentrancyHook && out.loadSingleScene &&
           out.setAdditiveScene && out.setSceneCount && out.nameQueryCalls;
}

const AbiExports* g_reenterAbi = nullptr;
bool g_reenterRan = false;
bool g_reenterDiagBusy = false;
bool g_reenterPollBusy = false;
bool g_reenterShutdownBusy = false;

void __cdecl ReentrancyCallback() {
    if (!g_reenterAbi) return;
    g_reenterRan = true;
    UgevrIl2CppSceneDiagnosticsC diag{sizeof(diag), UGEVR_IL2CPP_SCENE_DISCOVERY_ABI_VERSION};
    UgevrIl2CppSceneSnapshotC snap{sizeof(snap), UGEVR_IL2CPP_SCENE_DISCOVERY_ABI_VERSION};
    g_reenterDiagBusy = (g_reenterAbi->readDiagnostics(&diag) == UgevrIl2CppScene_Busy);
    g_reenterPollBusy = (g_reenterAbi->pollScene(&snap) == UgevrIl2CppScene_Busy);
    g_reenterShutdownBusy = (g_reenterAbi->shutdown() == UgevrIl2CppScene_Busy);
}

int RunAbiSuite(const AbiExports& abi, const wchar_t* mockDllName, uint32_t expectedAbiMode) {
    HMODULE mockMod = LoadLibraryW(mockDllName);
    if (!mockMod) return 10;

    MockExports mock{};
    if (!LoadMockExports(mockMod, mock)) {
        FreeLibrary(mockMod);
        return 11;
    }

    int rc = 0;
    mock.resetState(0u);

    // 1. ABI version & struct-size mismatch refusal
    if (abi.getAbiVersion() != UGEVR_IL2CPP_SCENE_DISCOVERY_ABI_VERSION) { rc = 12; goto cleanup; }
    {
        UgevrIl2CppSceneInitParams badVer{sizeof(UgevrIl2CppSceneInitParams), 99u, mockMod};
        if (abi.initialize(&badVer) != UgevrIl2CppScene_AbiVersionMismatch) { rc = 13; goto cleanup; }

        UgevrIl2CppSceneInitParams badSz{8u, UGEVR_IL2CPP_SCENE_DISCOVERY_ABI_VERSION, mockMod};
        if (abi.initialize(&badSz) != UgevrIl2CppScene_StructSizeMismatch) { rc = 14; goto cleanup; }
    }

    // 2. Clean Initialize + Diagnostics
    {
        UgevrIl2CppSceneInitParams p{sizeof(p), UGEVR_IL2CPP_SCENE_DISCOVERY_ABI_VERSION, mockMod};
        if (abi.initialize(&p) != UgevrIl2CppScene_Ok) { rc = 15; goto cleanup; }
        if (abi.initialize(&p) != UgevrIl2CppScene_AlreadyInitialized) { rc = 16; goto cleanup; }

        UgevrIl2CppSceneDiagnosticsC diag{sizeof(diag), UGEVR_IL2CPP_SCENE_DISCOVERY_ABI_VERSION};
        if (abi.readDiagnostics(&diag) != UgevrIl2CppScene_Ok ||
            diag.initialized != 1u || diag.abiMode != expectedAbiMode ||
            diag.hasGetActiveScene != 1u || diag.hasGetSceneCount != 1u) {
            rc = 17; goto cleanup;
        }
    }

    // 3. Baseline -> single-scene load -> additive load -> same-frame additive swap -> unload
    {
        UgevrIl2CppSceneSnapshotC snap{sizeof(snap), UGEVR_IL2CPP_SCENE_DISCOVERY_ABI_VERSION};
        if (abi.pollScene(&snap) != UgevrIl2CppScene_Ok ||
            snap.sceneGeneration != 1u || snap.changed != 1u ||
            snap.activeSceneHandle != 100 || std::strcmp(snap.activeSceneName, "MainMenu") != 0) {
            rc = 20; goto cleanup;
        }

        mock.loadSingleScene(200, L"Level01", L"Assets/Scenes/Level01.unity", 45);
        if (abi.pollScene(&snap) != UgevrIl2CppScene_Ok ||
            snap.sceneGeneration != 2u || snap.changed != 1u ||
            snap.activeSceneHandle != 200 || std::strcmp(snap.activeSceneName, "Level01") != 0) {
            rc = 21; goto cleanup;
        }

        mock.setAdditiveScene(1, 201, L"ChunkA", L"Assets/Scenes/ChunkA.unity", 6);
        if (abi.pollScene(&snap) != UgevrIl2CppScene_Ok ||
            snap.sceneGeneration != 3u || snap.changed != 1u || snap.sceneCount != 2) {
            rc = 22; goto cleanup;
        }

        // Same-frame additive swap (same activeHandle=200 & sceneCount=2, handle 201->202)
        mock.setAdditiveScene(1, 202, L"ChunkB", L"Assets/Scenes/ChunkB.unity", 7);
        if (abi.pollScene(&snap) != UgevrIl2CppScene_Ok ||
            snap.sceneGeneration != 4u || snap.changed != 1u ||
            snap.scenes[1].handle != 202 || std::strcmp(snap.scenes[1].name, "ChunkB") != 0) {
            rc = 23; goto cleanup;
        }

        mock.setSceneCount(1);
        if (abi.pollScene(&snap) != UgevrIl2CppScene_Ok ||
            snap.sceneGeneration != 5u || snap.changed != 1u || snap.sceneCount != 1) {
            rc = 24; goto cleanup;
        }
    }

    // 4. Same-thread reentrancy Busy guard (exclusive + shared ReadDiagnostics)
    {
        g_reenterAbi = &abi;
        g_reenterRan = false;
        g_reenterDiagBusy = false;
        g_reenterPollBusy = false;
        g_reenterShutdownBusy = false;
        mock.setReentrancyHook(&ReentrancyCallback);

        UgevrIl2CppSceneSnapshotC snap{sizeof(snap), UGEVR_IL2CPP_SCENE_DISCOVERY_ABI_VERSION};
        const int32_t st = abi.pollScene(&snap);
        mock.setReentrancyHook(nullptr);
        g_reenterAbi = nullptr;

        if (st != UgevrIl2CppScene_Ok || !g_reenterRan ||
            !g_reenterDiagBusy || !g_reenterPollBusy || !g_reenterShutdownBusy) {
            rc = 30; goto cleanup;
        }
    }

    // 5. Wrong-thread refusal on PollScene & Shutdown + concurrent shared-lock ReadDiagnostics
    {
        std::atomic<int> wtRc{0};
        std::thread worker([&]() {
            UgevrIl2CppSceneSnapshotC snap{sizeof(snap), UGEVR_IL2CPP_SCENE_DISCOVERY_ABI_VERSION};
            snap.activeSceneHandle = 999; // Verify WrongThread zeroes payload while preserving header.
            UgevrIl2CppSceneDiagnosticsC diag{sizeof(diag), UGEVR_IL2CPP_SCENE_DISCOVERY_ABI_VERSION};
            if (abi.pollScene(&snap) != UgevrIl2CppScene_WrongThread ||
                snap.activeSceneHandle != 0 ||
                snap.structSize != sizeof(snap) ||
                snap.abiVersion != UGEVR_IL2CPP_SCENE_DISCOVERY_ABI_VERSION) { wtRc = 1; return; }
            if (abi.shutdown() != UgevrIl2CppScene_WrongThread) { wtRc = 2; return; }
            if (abi.readDiagnostics(&diag) != UgevrIl2CppScene_Ok || diag.initialized != 1u) { wtRc = 3; return; }
        });
        worker.join();
        if (wtRc.load() != 0) { rc = 35; goto cleanup; }
    }

    // 6. 1,000-frame steady-state 0-alloc & 0-name-icall probe through C-ABI surface
    {
        const uint32_t nameCallsBefore = mock.nameQueryCalls();
#ifdef UGEVR_STATIC_ZERO_ALLOC_PROBE
        g_allocationCount.store(0u, std::memory_order_relaxed);
        g_trackAllocations.store(true, std::memory_order_release);
        int* probe = new int(31);
        delete probe;
        g_trackAllocations.store(false, std::memory_order_release);
        if (g_allocationCount.load(std::memory_order_acquire) == 0u) { rc = 40; goto cleanup; }
        g_allocationCount.store(0u, std::memory_order_relaxed);
        g_trackAllocations.store(true, std::memory_order_release);
#endif
        for (int f = 0; f < 1000; ++f) {
            UgevrIl2CppSceneSnapshotC snap{sizeof(snap), UGEVR_IL2CPP_SCENE_DISCOVERY_ABI_VERSION};
            snap.changed = 1u;
            snap.scenes[1].handle = 777; // Verify cached memcpy cleanly overwrites dirty caller buffers.
            UgevrIl2CppSceneDiagnosticsC diag{sizeof(diag), UGEVR_IL2CPP_SCENE_DISCOVERY_ABI_VERSION};
            if (abi.pollScene(&snap) != UgevrIl2CppScene_Ok ||
                snap.changed != 0u || snap.sceneGeneration != 5u ||
                snap.activeSceneHandle != 200 ||
                std::strcmp(snap.activeSceneName, "Level01") != 0 ||
                snap.scenes[1].handle != 0 ||
                abi.readDiagnostics(&diag) != UgevrIl2CppScene_Ok) {
#ifdef UGEVR_STATIC_ZERO_ALLOC_PROBE
                g_trackAllocations.store(false, std::memory_order_release);
#endif
                rc = 41; goto cleanup;
            }
        }
#ifdef UGEVR_STATIC_ZERO_ALLOC_PROBE
        g_trackAllocations.store(false, std::memory_order_release);
        if (g_allocationCount.load(std::memory_order_acquire) != 0u) {
            std::fprintf(stderr, "1000-frame C-ABI steady-state allocated %llu times\n",
                         static_cast<unsigned long long>(g_allocationCount.load()));
            rc = 42; goto cleanup;
        }
#endif
        if (mock.nameQueryCalls() != nameCallsBefore) { rc = 43; goto cleanup; }
    }

    // 7. Clean Shutdown + Stripped icalls fail-closed
    {
        if (abi.shutdown() != UgevrIl2CppScene_Ok) { rc = 50; goto cleanup; }
        UgevrIl2CppSceneDiagnosticsC diag{sizeof(diag), UGEVR_IL2CPP_SCENE_DISCOVERY_ABI_VERSION};
        if (abi.readDiagnostics(&diag) != UgevrIl2CppScene_Ok || diag.initialized != 0u) { rc = 51; goto cleanup; }

        mock.resetState(kStripAll);
        UgevrIl2CppSceneInitParams p{sizeof(p), UGEVR_IL2CPP_SCENE_DISCOVERY_ABI_VERSION, mockMod};
        if (abi.initialize(&p) != UgevrIl2CppScene_MissingCapabilities) { rc = 52; goto cleanup; }
    }

cleanup:
    (void)abi.shutdown();
    FreeLibrary(mockMod);
    return rc;
}

} // namespace

int main() {
    HMODULE runtimeDll = nullptr;
#ifndef UGEVR_STATIC_ZERO_ALLOC_PROBE
    runtimeDll = LoadLibraryW(L"UgevrIl2CppSceneDiscovery.dll");
    if (!runtimeDll) {
        std::fprintf(stderr, "Failed to load UgevrIl2CppSceneDiscovery.dll (err=%lu)\n", GetLastError());
        return 1;
    }
#endif

    AbiExports abi{};
    if (!LoadAbiExports(runtimeDll, abi)) {
        if (runtimeDll) FreeLibrary(runtimeDll);
        return 2;
    }

    if (const int rc = RunAbiSuite(abi, L"MockIl2CppScene2021.dll", 1u)) {
        std::fprintf(stderr, "Direct2018To2023 suite failed: %d\n", rc);
        if (runtimeDll) FreeLibrary(runtimeDll);
        return rc;
    }
    if (const int rc = RunAbiSuite(abi, L"MockIl2CppScene6000.dll", 2u)) {
        std::fprintf(stderr, "Unity6000 suite failed: %d\n", rc);
        if (runtimeDll) FreeLibrary(runtimeDll);
        return rc;
    }

    if (runtimeDll) FreeLibrary(runtimeDll);

#ifndef UGEVR_STATIC_ZERO_ALLOC_PROBE
    std::printf("Il2CppSceneDiscoveryAbi dynamic-DLL contract tests passed (Direct 2018-2023 + Unity 6000 _Injected)\n");
#else
    std::printf("Il2CppSceneDiscoveryAbi 1000-frame 0-alloc probe passed (Direct 2018-2023 + Unity 6000 _Injected)\n");
#endif
    return 0;
}
