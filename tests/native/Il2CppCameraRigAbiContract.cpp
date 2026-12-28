#include "../../src/Il2CppCameraRigAbi.h"

#include "Il2CppAbiContract.h"

#include <cmath>

#include "MockIl2CppRigFlags.h"

namespace {

using ReentrancyHookFn = void(__cdecl*)();

struct MockExports {
    HMODULE mod;
    void (*resetState)(uint32_t) = Symbol<decltype(resetState)>(mod, "MockResetState");
    void (*setFlags)(uint32_t) = Symbol<decltype(setFlags)>(mod, "MockSetFlags");
    void (*setReentrancyHook)(ReentrancyHookFn) = Symbol<decltype(setReentrancyHook)>(mod, "MockSetReentrancyHook");
    void* (*getRigRoot)() = Symbol<decltype(getRigRoot)>(mod, "MockGetRigRoot");
    void* (*getLeftHand)() = Symbol<decltype(getLeftHand)>(mod, "MockGetLeftHand");
    uint32_t (*activeGcHandles)() = Symbol<decltype(activeGcHandles)>(mod, "MockActiveGcHandles");
    uint32_t (*gcHandleFreeCalls)() = Symbol<decltype(gcHandleFreeCalls)>(mod, "MockGcHandleFreeCalls");
    uint32_t (*totalIcallCalls)() = Symbol<decltype(totalIcallCalls)>(mod, "MockTotalIcallCalls");
};

bool Near(float a, float b) noexcept { return std::fabs(a - b) <= 1e-3f; }

int RunSuite(const AbiExports& abi, HMODULE mockMod, bool isUnity6000) {
    MockExports mock{mockMod};
    mock.resetState(0u);
    const float invSqrt2 = 0.70710678f;
    UgevrIl2CppRigPoseC vrRoot{2.0f, 1.85f, 3.0f, 0.0f, invSqrt2, 0.0f, invSqrt2};
    UgevrIl2CppRigPoseC vrLeft{-0.25f, -0.2f, 0.45f, 0.0f, 0.0f, invSqrt2, invSqrt2};

    {
        UgevrIl2CppRigInitParams badMode{sizeof(UgevrIl2CppRigInitParams), UGEVR_IL2CPP_CAMERA_RIG_ABI_VERSION, mockMod, 9u, 0u};
        if (abi.Initialize(&badMode) != UgevrIl2CppRig_InvalidValue) { return 15; }
    }

    // Clean Initialize + Diagnostics
    {
        UgevrIl2CppRigInitParams p{sizeof(p), UGEVR_IL2CPP_CAMERA_RIG_ABI_VERSION, mockMod, 0u, 0u};
        if (abi.Initialize(&p) != UgevrIl2CppRig_Ok) { return 16; }
        if (abi.Initialize(&p) != UgevrIl2CppRig_AlreadyInitialized) { return 17; }

        UgevrIl2CppRigDiagnosticsC diag{sizeof(diag), UGEVR_IL2CPP_CAMERA_RIG_ABI_VERSION};
        if (abi.ReadDiagnostics(&diag) != UgevrIl2CppRig_Ok ||
            diag.initialized != 1u || diag.abiMode != (isUnity6000 ? 2u : 1u) ||
            diag.supportsReversibleWorldWrite != 1u || diag.supportsReversibleLocalWrite != 1u) {
            return 18;
        }
    }

    // World + Local pose read/write + single-mount RestoreMount
    {
        UgevrIl2CppRigPoseC cur{};
        if (abi.ReadWorldPose(mock.getRigRoot(), &cur) != UgevrIl2CppRig_Ok || !Near(cur.posX, 1.0f)) { return 20; }
        if (abi.WriteWorldPose(mock.getRigRoot(), &vrRoot) != UgevrIl2CppRig_Ok ||
            abi.WriteLocalPose(mock.getLeftHand(), &vrLeft) != UgevrIl2CppRig_Ok) {
            return 21;
        }
        if (abi.ReadWorldPose(mock.getRigRoot(), &cur) != UgevrIl2CppRig_Ok || !Near(cur.posX, 2.0f)) { return 22; }
        if (abi.RestoreMount(mock.getLeftHand()) != UgevrIl2CppRig_Ok) { return 23; }
        if (abi.ReadLocalPose(mock.getLeftHand(), &cur) != UgevrIl2CppRig_Ok || !Near(cur.posX, -0.3f)) { return 24; }
    }

    // Same-thread reentrancy Busy guard (exclusive + shared ReadDiagnostics)
    {
        void* mount = mock.getLeftHand();
        UgevrIl2CppRigPoseC world{};
        CheckReentry<UgevrIl2CppRigDiagnosticsC>(abi, UgevrIl2CppRig_Busy, mock.setReentrancyHook,
            [&] { return abi.ReadWorldPose(mock.getRigRoot(), &world); }, [&] {
                UgevrIl2CppRigPoseC local{};
                Require(abi.ReadLocalPose(mount, &local) == UgevrIl2CppRig_Busy, "reentrant local pose read");
                Require(abi.RestoreAll(nullptr) == UgevrIl2CppRig_Busy, "reentrant mount restore");
            });
    }

    // Wrong-thread refusal on Unity/lifecycle exports + concurrent shared-lock ReadDiagnostics
    {
        CheckWorker<UgevrIl2CppRigDiagnosticsC>(abi, UgevrIl2CppRig_WrongThread, [&] {
            UgevrIl2CppRigPoseC p{};
            UgevrIl2CppRigRestoreSummaryC sum{sizeof(sum), UGEVR_IL2CPP_CAMERA_RIG_ABI_VERSION};
            Require(abi.ReadWorldPose(mock.getRigRoot(), &p) == UgevrIl2CppRig_WrongThread, "worker ReadWorldPose");
            Require(abi.ReadLocalPose(mock.getLeftHand(), &p) == UgevrIl2CppRig_WrongThread, "worker ReadLocalPose");
            Require(abi.WriteWorldPose(mock.getRigRoot(), &vrRoot) == UgevrIl2CppRig_WrongThread, "worker WriteWorldPose");
            Require(abi.WriteLocalPose(mock.getLeftHand(), &vrLeft) == UgevrIl2CppRig_WrongThread, "worker WriteLocalPose");
            Require(abi.RestoreMount(mock.getRigRoot()) == UgevrIl2CppRig_WrongThread, "worker RestoreMount");
            Require(abi.RestoreAll(&sum) == UgevrIl2CppRig_WrongThread, "worker RestoreAll");
        });
    }

    // 1,000-frame steady-state 0-alloc probe through C-ABI surface
    {
        CheckSteadyState([&](int f) {
            UgevrIl2CppRigPoseC cur{};
            UgevrIl2CppRigDiagnosticsC diag{sizeof(diag), UGEVR_IL2CPP_CAMERA_RIG_ABI_VERSION};
            UgevrIl2CppRigPoseC nextRoot{2.0f + static_cast<float>(f % 5) * 0.01f, 1.85f, 3.0f, 0.0f, invSqrt2, 0.0f, invSqrt2};
            Require(abi.ReadWorldPose(mock.getRigRoot(), &cur) == UgevrIl2CppRig_Ok &&
                    abi.WriteWorldPose(mock.getRigRoot(), &nextRoot) == UgevrIl2CppRig_Ok &&
                    abi.ReadDiagnostics(&diag) == UgevrIl2CppRig_Ok,
                "steady-state CameraRig operation");
        });
    }

    // Failed-restore quiescing Shutdown() retry
    {
        mock.setFlags(kRejectRestoreWrite);
        if (abi.Shutdown() != UgevrIl2CppRig_WriteVerificationFailed) { return 50; }
        UgevrIl2CppRigInitParams p{sizeof(p), abi.GetAbiVersion(), mockMod};
        Require(abi.Initialize(&p) == UgevrIl2CppRig_ShuttingDown, "cannot replace a draining owner");

        UgevrIl2CppRigDiagnosticsC diag{sizeof(diag), UGEVR_IL2CPP_CAMERA_RIG_ABI_VERSION};
        if (abi.ReadDiagnostics(&diag) != UgevrIl2CppRig_Ok ||
            diag.initialized != 1u || diag.shuttingDown != 1u || diag.trackedMountCount != 1u) {
            return 51;
        }
        if (abi.WriteWorldPose(mock.getRigRoot(), &vrRoot) != UgevrIl2CppRig_ShuttingDown ||
            abi.WriteLocalPose(mock.getLeftHand(), &vrLeft) != UgevrIl2CppRig_ShuttingDown) {
            return 52;
        }

        mock.setFlags(0u);
        if (abi.Shutdown() != UgevrIl2CppRig_Ok) { return 53; }
        if (mock.activeGcHandles() != 0u) { return 54; }
        if (abi.ReadDiagnostics(&diag) != UgevrIl2CppRig_Ok || diag.initialized != 0u) { return 55; }
    }

    // Stripped icalls fail-closed
    {
        mock.resetState(kStripAll);
        UgevrIl2CppRigInitParams p{sizeof(p), UGEVR_IL2CPP_CAMERA_RIG_ABI_VERSION, mockMod, 0u, 0u};
        if (abi.Initialize(&p) != UgevrIl2CppRig_MissingCapabilities) { return 60; }
    }

    return 0;
}

void TestUnload(const AbiExports& abi, HMODULE mockMod, HMODULE dll) {
    MockExports mock{mockMod};
    mock.resetState(0u);
    UgevrIl2CppRigInitParams p{sizeof(p), UGEVR_IL2CPP_CAMERA_RIG_ABI_VERSION, mockMod, 0u, 0u};
    Require(abi.Initialize(&p) == UgevrIl2CppRig_Ok, "prepare unload");

    UgevrIl2CppRigPoseC vrRoot{2.0f, 1.85f, 3.0f, 0.0f, 0.0f, 0.0f, 1.0f};
    Require(abi.WriteWorldPose(mock.getRigRoot(), &vrRoot) == UgevrIl2CppRig_Ok, "prepare unload");

    const auto active = mock.activeGcHandles();
    const auto freed = mock.gcHandleFreeCalls();
    Require(active == 1u, "missing active handles before unload");
    UnloadOffThread(dll);
    Require(mock.activeGcHandles() == active && mock.gcHandleFreeCalls() == freed, "off-thread GC handle release");
}

} // namespace

int wmain(int argc, wchar_t** argv) {
    return RunAbiContract<UgevrIl2CppRigInitParams, UgevrIl2CppRigDiagnosticsC>(argc, argv,
        {UGEVR_IL2CPP_CAMERA_RIG_ABI_VERSION, UgevrIl2CppRig_InvalidArgument,
         UgevrIl2CppRig_AbiVersionMismatch, UgevrIl2CppRig_StructSizeMismatch},
        RunSuite, TestUnload);
}
