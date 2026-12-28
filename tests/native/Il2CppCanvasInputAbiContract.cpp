#include "MockIl2CppCanvasInputFlags.h"
#include "../../src/Il2CppCanvasInputAbi.h"

#include "Il2CppAbiContract.h"

#include <cmath>

namespace {

using ReentrancyHookFn = void(__cdecl*)();

struct MockExports {
    HMODULE mod;
    void (*resetAll)(uint32_t) = Symbol<decltype(resetAll)>(mod, "MockResetAll");
    void (*setFlags)(uint32_t) = Symbol<decltype(setFlags)>(mod, "MockSetFlags");
    void (*setReentrancyHook)(ReentrancyHookFn) = Symbol<decltype(setReentrancyHook)>(mod, "MockSetReentrancyHook");
    UgevrIl2CppCIMarshalObjectFn marshalNative = Symbol<decltype(marshalNative)>(mod, "MockMarshalNativeToManaged");
    void* (*getOverlayHud)() = Symbol<decltype(getOverlayHud)>(mod, "MockGetOverlayHud");
    void* (*getOverlayWithCam)() = Symbol<decltype(getOverlayWithCam)>(mod, "MockGetOverlayWithOrigCam");
    void* (*getUiCam)() = Symbol<decltype(getUiCam)>(mod, "MockGetUiCam1");
    void* (*getOrigCam)() = Symbol<decltype(getOrigCam)>(mod, "MockGetOrigCam");
    uint32_t (*stringAllocCalls)() = Symbol<decltype(stringAllocCalls)>(mod, "MockStringAllocCalls");
    uint32_t (*activeGcHandles)() = Symbol<decltype(activeGcHandles)>(mod, "MockActiveGcHandles");
    uint32_t (*gcHandleFreeCalls)() = Symbol<decltype(gcHandleFreeCalls)>(mod, "MockGcHandleFreeCalls");
    uint32_t (*resetAxesCalls)() = Symbol<decltype(resetAxesCalls)>(mod, "MockResetAxesCalls");
};

int RunSuite(const AbiExports& abi, HMODULE mockMod, bool isUnity6000) {
    MockExports mock{mockMod};
    mock.resetAll(0u);

    // Clean Initialize
    {
        UgevrIl2CppCIInitParams p{};
        p.structSize = sizeof(p);
        p.abiVersion = UGEVR_IL2CPP_CANVAS_INPUT_ABI_VERSION;
        p.gameAssemblyModule = mockMod;
        p.marshalObject = isUnity6000 ? mock.marshalNative : nullptr;
        if (abi.Initialize(&p) != UgevrIl2CppCI_Ok) { return 15; }
        if (abi.Initialize(&p) != UgevrIl2CppCI_AlreadyInitialized) { return 16; }
    }

    // Canvas Inspect + ConvertOverlayToCamera + RestoreCanvas
    {
        UgevrIl2CppCICanvasInfoC info{};
        info.structSize = sizeof(info);
        info.abiVersion = UGEVR_IL2CPP_CANVAS_INPUT_ABI_VERSION;
        if (abi.InspectCanvas(mock.getOverlayHud(), &info) != UgevrIl2CppCI_Ok ||
            info.renderMode != 0 || info.isRootCanvas != 1u ||
            std::strcmp(info.name, "HUDCanvas") != 0) {
            return 20;
        }
        if (abi.ConvertOverlayToCamera(mock.getOverlayHud(), mock.getUiCam(), 2.5f) != UgevrIl2CppCI_Ok) {
            return 21;
        }
        if (abi.InspectCanvas(mock.getOverlayHud(), &info) != UgevrIl2CppCI_Ok ||
            info.renderMode != 1 || info.worldCameraManaged != mock.getUiCam() ||
            std::fabs(info.planeDistance - 2.5f) > 1e-3f || info.isCurrentlyAdapted != 1u) {
            return 22;
        }
        uint8_t skippedCam = 1u;
        if (abi.RestoreCanvas(mock.getOverlayHud(), &skippedCam) != UgevrIl2CppCI_Ok || skippedCam != 0u) {
            return 23;
        }
        if (abi.InspectCanvas(mock.getOverlayHud(), &info) != UgevrIl2CppCI_Ok ||
            info.renderMode != 0 || info.worldCameraManaged != nullptr ||
            std::fabs(info.planeDistance - 100.0f) > 1e-3f || info.isCurrentlyAdapted != 0u) {
            return 24;
        }
    }

    // Input reads (Axis, Key, MouseButton, MousePosition, JoystickCount) + Unity 6000 0-string-alloc
    {
        float h = 0.0f, v = 0.0f;
        uint8_t key = 0u, btn = 0u;
        UgevrIl2CppCIVec3C mp{};
        uint32_t joys = 0u;
        if (abi.GetAxisRaw("Horizontal", &h) != UgevrIl2CppCI_Ok || std::fabs(h - 0.6f) > 1e-4f) { return 30; }
        if (abi.GetAxisRaw("Vertical", &v) != UgevrIl2CppCI_Ok || std::fabs(v - (-0.4f)) > 1e-4f) { return 31; }
        if (abi.GetKeyInt(32, &key) != UgevrIl2CppCI_Ok || key != 1u) { return 32; }
        if (abi.GetMouseButton(0, &btn) != UgevrIl2CppCI_Ok || btn != 1u) { return 33; }
        if (abi.GetMousePosition(&mp) != UgevrIl2CppCI_Ok || std::fabs(mp.x - 640.0f) > 1e-3f) { return 34; }
        if (abi.ProbeJoystickCount(&joys) != UgevrIl2CppCI_Ok || joys != 3u) { return 35; }

        const uint32_t expectedStrAllocs = isUnity6000 ? 0u : 2u;
        if (mock.stringAllocCalls() != expectedStrAllocs) { return 36; }
    }

    // Same-thread reentrancy Busy guard (exclusive + shared ReadDiagnostics)
    {
        float h = 0;
        CheckReentry<UgevrIl2CppCIDiagnosticsC>(abi, UgevrIl2CppCI_Busy, mock.setReentrancyHook,
            [&] { return abi.GetAxisRaw("Horizontal", &h); }, [&] {
                uint8_t pressed = 0;
                Require(abi.GetKeyInt(32, &pressed) == UgevrIl2CppCI_Busy, "reentrant key read");
                Require(abi.RestoreAllCanvases(nullptr) == UgevrIl2CppCI_Busy, "reentrant canvas restore");
            });
    }

    // Wrong-thread refusal on Unity/lifecycle calls + safe concurrent ReadDiagnostics
    {
        CheckWorker<UgevrIl2CppCIDiagnosticsC>(abi, UgevrIl2CppCI_WrongThread, [&] {
            UgevrIl2CppCICanvasInfoC info{sizeof(info), UGEVR_IL2CPP_CANVAS_INPUT_ABI_VERSION};
            UgevrIl2CppCIRestoreSummaryC sum{sizeof(sum), UGEVR_IL2CPP_CANVAS_INPUT_ABI_VERSION};
            float f = 0.0f;
            uint8_t b = 0u;
            UgevrIl2CppCIVec3C mp{};
            uint32_t jc = 0u;
            Require(abi.InspectCanvas(mock.getOverlayHud(), &info) == UgevrIl2CppCI_WrongThread, "worker InspectCanvas");
            Require(abi.ConvertOverlayToCamera(mock.getOverlayHud(), mock.getUiCam(), 1.0f) == UgevrIl2CppCI_WrongThread, "worker ConvertOverlayToCamera");
            Require(abi.RestoreCanvas(mock.getOverlayHud(), nullptr) == UgevrIl2CppCI_WrongThread, "worker RestoreCanvas");
            Require(abi.RestoreAllCanvases(&sum) == UgevrIl2CppCI_WrongThread, "worker RestoreAllCanvases");
            Require(abi.GetAxisRaw("Horizontal", &f) == UgevrIl2CppCI_WrongThread, "worker GetAxisRaw");
            Require(abi.GetKeyInt(32, &b) == UgevrIl2CppCI_WrongThread, "worker GetKeyInt");
            Require(abi.GetMouseButton(0, &b) == UgevrIl2CppCI_WrongThread, "worker GetMouseButton");
            Require(abi.GetMousePosition(&mp) == UgevrIl2CppCI_WrongThread, "worker GetMousePosition");
            Require(abi.ResetInputAxes() == UgevrIl2CppCI_WrongThread, "worker ResetInputAxes");
            Require(abi.ProbeJoystickCount(&jc) == UgevrIl2CppCI_WrongThread, "worker ProbeJoystickCount");
        });
    }

    // 1,000-iteration steady-state 0-alloc & 0-IL2CPP-string-alloc check
    {
        const uint32_t strBefore = mock.stringAllocCalls();
        CheckSteadyState([&](int) {
            UgevrIl2CppCICanvasInfoC info{sizeof(info), UGEVR_IL2CPP_CANVAS_INPUT_ABI_VERSION};
            UgevrIl2CppCIDiagnosticsC diag{sizeof(diag), UGEVR_IL2CPP_CANVAS_INPUT_ABI_VERSION};
            float h = 0.0f;
            uint8_t k = 0u, mb = 0u;
            UgevrIl2CppCIVec3C mp{};
            Require(abi.InspectCanvas(mock.getOverlayHud(), &info) == UgevrIl2CppCI_Ok &&
                    abi.GetAxisRaw("Horizontal", &h) == UgevrIl2CppCI_Ok &&
                    abi.GetKeyInt(32, &k) == UgevrIl2CppCI_Ok &&
                    abi.GetMouseButton(0, &mb) == UgevrIl2CppCI_Ok &&
                    abi.GetMousePosition(&mp) == UgevrIl2CppCI_Ok &&
                    abi.ReadDiagnostics(&diag) == UgevrIl2CppCI_Ok,
                "steady-state CanvasInput operation");
        });
        if (mock.stringAllocCalls() != strBefore) { return 53; }
    }

    // ResetInputAxes + Failed-restore Shutdown() fail-closed retry
    {
        if (abi.ResetInputAxes() != UgevrIl2CppCI_Ok || mock.resetAxesCalls() != 1u) { return 60; }
        if (abi.ConvertOverlayToCamera(mock.getOverlayWithCam(), mock.getUiCam(), 3.0f) != UgevrIl2CppCI_Ok) {
            return 61;
        }
        mock.setFlags(kRejectRestoreRenderMode);
        if (abi.Shutdown() != UgevrIl2CppCI_MutationVerificationFailed) { return 62; }
        UgevrIl2CppCIInitParams p{sizeof(p), abi.GetAbiVersion(), mockMod};
        Require(abi.Initialize(&p) == UgevrIl2CppCI_ShuttingDown, "cannot replace a draining owner");

        // While shuttingDown, new adaptations are rejected while diagnostics still show state intact
        UgevrIl2CppCIDiagnosticsC diag{sizeof(diag), UGEVR_IL2CPP_CANVAS_INPUT_ABI_VERSION};
        if (abi.ReadDiagnostics(&diag) != UgevrIl2CppCI_Ok ||
            diag.initialized != 1u || diag.shuttingDown != 1u || diag.adaptedCanvasCount != 1u) {
            return 63;
        }
        if (abi.ConvertOverlayToCamera(mock.getOverlayHud(), mock.getUiCam(), 1.0f) != UgevrIl2CppCI_ShuttingDown) {
            return 64;
        }
        float shutAxis = 0.0f;
        if (abi.GetAxisRaw("NewAxisDuringShutdown", &shutAxis) != UgevrIl2CppCI_ShuttingDown) {
            return 640;
        }

        // Clear fault and retry Shutdown() -> restores MenuCanvas (including origCam) and releases all GC handles
        mock.setFlags(0u);
        if (abi.Shutdown() != UgevrIl2CppCI_Ok) { return 65; }
        if (mock.activeGcHandles() != 0u) { return 66; }
        if (abi.ReadDiagnostics(&diag) != UgevrIl2CppCI_Ok || diag.initialized != 0u) { return 67; }
    }

    // Stripped icalls fail-closed
    {
        mock.resetAll(kStripAll);
        UgevrIl2CppCIInitParams p{sizeof(p), UGEVR_IL2CPP_CANVAS_INPUT_ABI_VERSION, mockMod, nullptr, nullptr};
        if (abi.Initialize(&p) != UgevrIl2CppCI_MissingCapabilities) { return 70; }
    }

    return 0;
}

void TestUnload(const AbiExports& abi, HMODULE mockMod, HMODULE dll) {
    MockExports mock{mockMod};
    mock.resetAll(0u);
    UgevrIl2CppCIInitParams p{sizeof(p), UGEVR_IL2CPP_CANVAS_INPUT_ABI_VERSION, mockMod, nullptr, nullptr};
    Require(abi.Initialize(&p) == UgevrIl2CppCI_Ok, "prepare unload");

    float h = 0.0f;
    Require(abi.GetAxisRaw("Horizontal", &h) == UgevrIl2CppCI_Ok &&
        abi.ConvertOverlayToCamera(mock.getOverlayHud(), mock.getUiCam(), 1.0f) == UgevrIl2CppCI_Ok, "prepare unload");

    const auto active = mock.activeGcHandles();
    const auto freed = mock.gcHandleFreeCalls();
    Require(active >= 2u, "missing active handles before unload");
    UnloadOffThread(dll);
    Require(mock.activeGcHandles() == active && mock.gcHandleFreeCalls() == freed, "off-thread GC handle release");
}

} // namespace

int wmain(int argc, wchar_t** argv) {
    return RunAbiContract<UgevrIl2CppCIInitParams, UgevrIl2CppCIDiagnosticsC>(argc, argv,
        {UGEVR_IL2CPP_CANVAS_INPUT_ABI_VERSION, UgevrIl2CppCI_InvalidArgument,
         UgevrIl2CppCI_AbiVersionMismatch, UgevrIl2CppCI_StructSizeMismatch},
        RunSuite, TestUnload);
}
