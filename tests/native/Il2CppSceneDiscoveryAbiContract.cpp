#include "../../src/Il2CppSceneDiscoveryAbi.h"

#include "Il2CppAbiContract.h"

namespace {

constexpr uint32_t kStripAll = 1u << 0;

using ReentrancyHookFn = void(__cdecl*)();

struct MockExports {
    HMODULE mod;
    void (*resetState)(uint32_t) = Symbol<decltype(resetState)>(mod, "MockResetState");
    void (*setReentrancyHook)(ReentrancyHookFn) = Symbol<decltype(setReentrancyHook)>(mod, "MockSetReentrancyHook");
    void (*loadSingleScene)(int32_t, const wchar_t*, const wchar_t*, int32_t) = Symbol<decltype(loadSingleScene)>(mod, "MockLoadSingleScene");
    void (*setAdditiveScene)(int32_t, int32_t, const wchar_t*, const wchar_t*, int32_t) = Symbol<decltype(setAdditiveScene)>(mod, "MockSetAdditiveScene");
    void (*setSceneCount)(int32_t) = Symbol<decltype(setSceneCount)>(mod, "MockSetSceneCount");
    uint32_t (*nameQueryCalls)() = Symbol<decltype(nameQueryCalls)>(mod, "MockNameQueryCalls");
};

int RunSuite(const AbiExports& abi, HMODULE mockMod, bool isUnity6000) {
    MockExports mock{mockMod};
    mock.resetState(0u);

    // Clean Initialize + Diagnostics
    {
        UgevrIl2CppSceneInitParams p{sizeof(p), UGEVR_IL2CPP_SCENE_DISCOVERY_ABI_VERSION, mockMod};
        if (abi.Initialize(&p) != UgevrIl2CppScene_Ok) { return 15; }
        if (abi.Initialize(&p) != UgevrIl2CppScene_AlreadyInitialized) { return 16; }

        UgevrIl2CppSceneDiagnosticsC diag{sizeof(diag), UGEVR_IL2CPP_SCENE_DISCOVERY_ABI_VERSION};
        if (abi.ReadDiagnostics(&diag) != UgevrIl2CppScene_Ok ||
            diag.initialized != 1u || diag.abiMode != (isUnity6000 ? 2u : 1u) ||
            diag.hasGetActiveScene != 1u || diag.hasGetSceneCount != 1u) {
            return 17;
        }
    }

    // Baseline -> single-scene load -> additive load -> same-frame additive swap -> unload
    {
        UgevrIl2CppSceneSnapshotC snap{sizeof(snap), UGEVR_IL2CPP_SCENE_DISCOVERY_ABI_VERSION};
        if (abi.PollScene(&snap) != UgevrIl2CppScene_Ok ||
            snap.sceneGeneration != 1u || snap.changed != 1u ||
            snap.activeSceneHandle != 100 || std::strcmp(snap.activeSceneName, "MainMenu") != 0) {
            return 20;
        }

        mock.loadSingleScene(200, L"Level01", L"Assets/Scenes/Level01.unity", 45);
        if (abi.PollScene(&snap) != UgevrIl2CppScene_Ok ||
            snap.sceneGeneration != 2u || snap.changed != 1u ||
            snap.activeSceneHandle != 200 || std::strcmp(snap.activeSceneName, "Level01") != 0) {
            return 21;
        }

        mock.setAdditiveScene(1, 201, L"ChunkA", L"Assets/Scenes/ChunkA.unity", 6);
        if (abi.PollScene(&snap) != UgevrIl2CppScene_Ok ||
            snap.sceneGeneration != 3u || snap.changed != 1u || snap.sceneCount != 2) {
            return 22;
        }

        // Same-frame additive swap (same activeHandle=200 & sceneCount=2, handle 201->202)
        mock.setAdditiveScene(1, 202, L"ChunkB", L"Assets/Scenes/ChunkB.unity", 7);
        if (abi.PollScene(&snap) != UgevrIl2CppScene_Ok ||
            snap.sceneGeneration != 4u || snap.changed != 1u ||
            snap.scenes[1].handle != 202 || std::strcmp(snap.scenes[1].name, "ChunkB") != 0) {
            return 23;
        }

        mock.setSceneCount(1);
        if (abi.PollScene(&snap) != UgevrIl2CppScene_Ok ||
            snap.sceneGeneration != 5u || snap.changed != 1u || snap.sceneCount != 1) {
            return 24;
        }
    }

    // Same-thread reentrancy Busy guard (exclusive + shared ReadDiagnostics)
    {
        UgevrIl2CppSceneSnapshotC snap{sizeof(snap), UGEVR_IL2CPP_SCENE_DISCOVERY_ABI_VERSION};
        CheckReentry<UgevrIl2CppSceneDiagnosticsC>(abi, UgevrIl2CppScene_Busy, mock.setReentrancyHook,
            [&] { return abi.PollScene(&snap); }, [&] {
                UgevrIl2CppSceneSnapshotC other{sizeof(other), UGEVR_IL2CPP_SCENE_DISCOVERY_ABI_VERSION};
                Require(abi.PollScene(&other) == UgevrIl2CppScene_Busy, "reentrant scene poll");
            });
    }

    // Wrong-thread refusal on PollScene & Shutdown + concurrent shared-lock ReadDiagnostics
    {
        CheckWorker<UgevrIl2CppSceneDiagnosticsC>(abi, UgevrIl2CppScene_WrongThread, [&] {
            UgevrIl2CppSceneSnapshotC snap{sizeof(snap), UGEVR_IL2CPP_SCENE_DISCOVERY_ABI_VERSION};
            snap.activeSceneHandle = 999; // Verify WrongThread zeroes payload while preserving header.
            Require(abi.PollScene(&snap) == UgevrIl2CppScene_WrongThread && snap.activeSceneHandle == 0 &&
                snap.structSize == sizeof(snap) && snap.abiVersion == UGEVR_IL2CPP_SCENE_DISCOVERY_ABI_VERSION,
                "worker PollScene clears payload and keeps header");
        });
    }

    // 1,000-frame steady-state 0-alloc & 0-name-icall probe through C-ABI surface
    {
        const uint32_t nameCallsBefore = mock.nameQueryCalls();
        CheckSteadyState([&](int) {
            UgevrIl2CppSceneSnapshotC snap{sizeof(snap), UGEVR_IL2CPP_SCENE_DISCOVERY_ABI_VERSION};
            snap.changed = 1u;
            snap.scenes[1].handle = 777; // Verify cached memcpy cleanly overwrites dirty caller buffers.
            UgevrIl2CppSceneDiagnosticsC diag{sizeof(diag), UGEVR_IL2CPP_SCENE_DISCOVERY_ABI_VERSION};
            Require(abi.PollScene(&snap) == UgevrIl2CppScene_Ok &&
                    snap.changed == 0u && snap.sceneGeneration == 5u &&
                    snap.activeSceneHandle == 200 &&
                    std::strcmp(snap.activeSceneName, "Level01") == 0 &&
                    snap.scenes[1].handle == 0 &&
                    abi.ReadDiagnostics(&diag) == UgevrIl2CppScene_Ok,
                "steady-state SceneDiscovery operation");
        });
        if (mock.nameQueryCalls() != nameCallsBefore) { return 43; }
    }

    // Clean Shutdown + Stripped icalls fail-closed
    {
        if (abi.Shutdown() != UgevrIl2CppScene_Ok) { return 50; }
        UgevrIl2CppSceneDiagnosticsC diag{sizeof(diag), UGEVR_IL2CPP_SCENE_DISCOVERY_ABI_VERSION};
        if (abi.ReadDiagnostics(&diag) != UgevrIl2CppScene_Ok || diag.initialized != 0u) { return 51; }

        mock.resetState(kStripAll);
        UgevrIl2CppSceneInitParams p{sizeof(p), UGEVR_IL2CPP_SCENE_DISCOVERY_ABI_VERSION, mockMod};
        if (abi.Initialize(&p) != UgevrIl2CppScene_MissingCapabilities) { return 52; }
    }

    return 0;
}

} // namespace

int wmain(int argc, wchar_t** argv) {
    return RunAbiContract<UgevrIl2CppSceneInitParams, UgevrIl2CppSceneDiagnosticsC>(argc, argv,
        {UGEVR_IL2CPP_SCENE_DISCOVERY_ABI_VERSION, UgevrIl2CppScene_InvalidArgument,
         UgevrIl2CppScene_AbiVersionMismatch, UgevrIl2CppScene_StructSizeMismatch},
        RunSuite);
}
