#include "MockIl2CppCanvasInputFlags.h"
// Native contract tests for Il2CppCanvasDiscovery across Unity 2018-2023 direct
// and Unity 6000 _Injected marshalled ABIs: inspection, reversible Overlay -> Camera
// adaptation, mid-session Canvas/Camera destruction, partial mutation rollback,
// wrong-type / PAGE_NOACCESS SEH safety, stripped icalls, and 1,000-frame 0-alloc inspection.
#include "../../src/Il2CppCanvasDiscovery.h"

#include "AllocationProbe.h"
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <cstring>

namespace {

using namespace ugevr::il2cpp;

struct MockApi {
    HMODULE mod;
    void (*resetState)(uint32_t) = Symbol<decltype(resetState)>(mod, "MockResetState");
    void (*setFlags)(uint32_t) = Symbol<decltype(setFlags)>(mod, "MockSetFlags");
    Il2CppObject* (*marshalNative)(void*, void*) = Symbol<decltype(marshalNative)>(mod, "MockMarshalNativeToManaged");
    void (*destroyObject)(void*) = Symbol<decltype(destroyObject)>(mod, "MockDestroyObject");
    void* (*getOverlayHud)() = Symbol<decltype(getOverlayHud)>(mod, "MockGetOverlayHud");
    void* (*getOverlayWithOrigCam)() = Symbol<decltype(getOverlayWithOrigCam)>(mod, "MockGetOverlayWithOrigCam");
    void* (*getNestedChild)() = Symbol<decltype(getNestedChild)>(mod, "MockGetNestedChild");
    void* (*getWorldSpace)() = Symbol<decltype(getWorldSpace)>(mod, "MockGetWorldSpace");
    void* (*getDestroyedCanvas)() = Symbol<decltype(getDestroyedCanvas)>(mod, "MockGetDestroyedCanvas");
    void* (*getPlainObject)() = Symbol<decltype(getPlainObject)>(mod, "MockGetPlainObject");
    void* (*getUiCam1)() = Symbol<decltype(getUiCam1)>(mod, "MockGetUiCam1");
    void* (*getUiCam2)() = Symbol<decltype(getUiCam2)>(mod, "MockGetUiCam2");
    void* (*getOrigCam)() = Symbol<decltype(getOrigCam)>(mod, "MockGetOrigCam");
    uint32_t (*activeGcHandles)() = Symbol<decltype(activeGcHandles)>(mod, "MockActiveGcHandles");
    uint32_t (*deadIcallCount)() = Symbol<decltype(deadIcallCount)>(mod, "MockDeadIcallCount");
};

int RunAbiSuite(HMODULE mod, bool isUnity6000) {
    const auto expectedAbi = isUnity6000 ? Il2CppCanvasAbiMode::Marshalled6000 : Il2CppCanvasAbiMode::Direct2018To2023;
    const char* dllName = isUnity6000 ? "Unity 6000" : "Direct";
    const bool is6000 = (expectedAbi == Il2CppCanvasAbiMode::Marshalled6000);
    MockApi mock{mod};

    mock.resetState(0u);
    Il2CppRuntimeApi api;
    if (api.Initialize(mod) != Il2CppRuntimeStatus::Ok) { return 3; }

    Il2CppCanvasDiscovery canvasDisc;
    if (canvasDisc.Initialize(api, is6000 ? mock.marshalNative : nullptr, nullptr) != Il2CppCanvasStatus::Ok) {
        return 4;
    }
    if (!canvasDisc.IsInitialized() || canvasDisc.AbiMode() != expectedAbi ||
        !canvasDisc.SupportsOverlayAdaptation()) {
        return 5;
    }

    auto* hudCanvas = static_cast<Il2CppObject*>(mock.getOverlayHud());
    auto* menuCanvas = static_cast<Il2CppObject*>(mock.getOverlayWithOrigCam());
    auto* nestedCanvas = static_cast<Il2CppObject*>(mock.getNestedChild());
    auto* worldCanvas = static_cast<Il2CppObject*>(mock.getWorldSpace());
    auto* uiCam1 = static_cast<Il2CppObject*>(mock.getUiCam1());
    auto* uiCam2 = static_cast<Il2CppObject*>(mock.getUiCam2());
    auto* origCam = static_cast<Il2CppObject*>(mock.getOrigCam());

    // --- 1. Inspect HUD, Nested, and WorldSpace canvases ---
    Il2CppCanvasInfo info{};
    if (canvasDisc.Inspect(hudCanvas, &info) != Il2CppCanvasStatus::Ok) { return 10; }
    if (info.renderMode != Il2CppCanvasRenderMode::ScreenSpaceOverlay ||
        info.worldCameraManaged != nullptr || !info.isRootCanvas ||
        std::fabs(info.planeDistance - 100.0f) > 1e-4f ||
        std::strcmp(info.name, "HUDCanvas") != 0 || info.isCurrentlyAdapted) {
        return 11;
    }

    // Nested child and WorldSpace canvases MUST be rejected fail-closed by ConvertOverlayToCamera.
    if (canvasDisc.ConvertOverlayToCamera(nestedCanvas, uiCam1) != Il2CppCanvasStatus::NotRootCanvas) {
        return 12;
    }
    if (canvasDisc.ConvertOverlayToCamera(worldCanvas, uiCam1) != Il2CppCanvasStatus::NotOverlayCanvas) {
        return 13;
    }
    if (canvasDisc.AdaptedCanvasCount() != 0u || mock.activeGcHandles() != 0u) { return 14; }

    // --- 2. ScreenSpaceOverlay -> ScreenSpaceCamera adaptation, idempotent update, and exact RestoreAll ---
    if (canvasDisc.ConvertOverlayToCamera(hudCanvas, uiCam1, 1.5f) != Il2CppCanvasStatus::Ok) {
        return 15;
    }
    if (canvasDisc.ConvertOverlayToCamera(menuCanvas, uiCam1, 2.0f) != Il2CppCanvasStatus::Ok) {
        return 16;
    }
    if (canvasDisc.AdaptedCanvasCount() != 2u) { return 17; }

    // Verify adapted state via Inspect().
    if (canvasDisc.Inspect(hudCanvas, &info) != Il2CppCanvasStatus::Ok ||
        info.renderMode != Il2CppCanvasRenderMode::ScreenSpaceCamera ||
        info.worldCameraManaged != uiCam1 || std::fabs(info.planeDistance - 1.5f) > 1e-4f ||
        !info.isCurrentlyAdapted) {
        return 18;
    }

    // Idempotent re-adapt to uiCam2 must update camera WITHOUT clobbering saved original renderMode/worldCamera/planeDistance!
    if (canvasDisc.ConvertOverlayToCamera(menuCanvas, uiCam2, 3.0f) != Il2CppCanvasStatus::Ok ||
        canvasDisc.AdaptedCanvasCount() != 2u) {
        return 19;
    }
    if (canvasDisc.Inspect(menuCanvas, &info) != Il2CppCanvasStatus::Ok ||
        info.worldCameraManaged != uiCam2 || std::fabs(info.planeDistance - 3.0f) > 1e-4f) {
        return 20;
    }

    // --- 3. 1,000-frame steady-state 0-allocation inspection verification ---
    CheckAllocationProbe();

    g_allocCount.store(0u, std::memory_order_relaxed);
    g_countAllocs.store(true, std::memory_order_release);
    for (int frame = 0; frame < 1000; ++frame) {
        if (canvasDisc.Inspect(hudCanvas, &info) != Il2CppCanvasStatus::Ok ||
            info.renderMode != Il2CppCanvasRenderMode::ScreenSpaceCamera) {
            g_countAllocs.store(false, std::memory_order_release);
            return 22;
        }
    }
    g_countAllocs.store(false, std::memory_order_release);
    if (g_allocCount.load(std::memory_order_acquire) != 0u) {
        std::fprintf(stderr, "%s 1000-frame Inspect allocated %llu times\n",
                     dllName, static_cast<unsigned long long>(g_allocCount.load()));
        return 23;
    }

    // RestoreAll restores EXACT original renderMode, worldCamera, and planeDistance + frees all GC handles!
    Il2CppCanvasRestoreSummary summary{};
    if (canvasDisc.RestoreAll(&summary) != Il2CppCanvasStatus::Ok) { return 25; }
    if (summary.attemptedCount != 2u || summary.restoredCount != 2u ||
        summary.skippedDestroyedCanvases != 0u || summary.skippedDestroyedCameras != 0u ||
        canvasDisc.AdaptedCanvasCount() != 0u || mock.activeGcHandles() != 0u) {
        return 26;
    }
    if (canvasDisc.Inspect(hudCanvas, &info) != Il2CppCanvasStatus::Ok ||
        info.renderMode != Il2CppCanvasRenderMode::ScreenSpaceOverlay ||
        info.worldCameraManaged != nullptr || std::fabs(info.planeDistance - 100.0f) > 1e-4f ||
        info.isCurrentlyAdapted) {
        return 27;
    }
    if (canvasDisc.Inspect(menuCanvas, &info) != Il2CppCanvasStatus::Ok ||
        info.renderMode != Il2CppCanvasRenderMode::ScreenSpaceOverlay ||
        info.worldCameraManaged != origCam || std::fabs(info.planeDistance - 50.0f) > 1e-4f ||
        info.isCurrentlyAdapted) {
        return 28;
    }

    // --- 4. Mid-session Canvas AND original worldCamera destruction safety on RestoreAll ---
    if (canvasDisc.ConvertOverlayToCamera(hudCanvas, uiCam1) != Il2CppCanvasStatus::Ok ||
        canvasDisc.ConvertOverlayToCamera(menuCanvas, uiCam1) != Il2CppCanvasStatus::Ok) {
        return 30;
    }
    mock.destroyObject(hudCanvas); // HUD canvas destroyed mid-session
    mock.destroyObject(origCam);   // Menu's original worldCamera destroyed mid-session
    summary = {};
    if (canvasDisc.RestoreAll(&summary) != Il2CppCanvasStatus::Ok) { return 31; }
    if (summary.attemptedCount != 2u || summary.restoredCount != 1u ||
        summary.skippedDestroyedCanvases != 1u || summary.skippedDestroyedCameras != 1u ||
        mock.deadIcallCount() != 0u || mock.activeGcHandles() != 0u) {
        return 32;
    }
    // Menu canvas restored to Overlay with null worldCamera (instead of dangling origCam)!
    if (canvasDisc.Inspect(menuCanvas, &info) != Il2CppCanvasStatus::Ok ||
        info.renderMode != Il2CppCanvasRenderMode::ScreenSpaceOverlay ||
        info.worldCameraManaged != nullptr) {
        return 33;
    }

    // --- 5. Wrong-type, destroyed, and unreadable PAGE_NOACCESS SEH safety ---
    mock.resetState(0u);
    if (canvasDisc.Inspect(static_cast<Il2CppObject*>(mock.getPlainObject()), &info) != Il2CppCanvasStatus::InvalidObjectType) {
        return 35;
    }
    if (canvasDisc.Inspect(uiCam1, &info) != Il2CppCanvasStatus::InvalidObjectType) {
        return 36;
    }
    if (canvasDisc.Inspect(static_cast<Il2CppObject*>(mock.getDestroyedCanvas()), &info) != Il2CppCanvasStatus::DestroyedObject) {
        return 37;
    }
    if (canvasDisc.ConvertOverlayToCamera(hudCanvas, static_cast<Il2CppObject*>(mock.getPlainObject())) != Il2CppCanvasStatus::InvalidObjectType) {
        return 38;
    }

    void* noAccessPage = VirtualAlloc(nullptr, 4096u, MEM_COMMIT | MEM_RESERVE, PAGE_NOACCESS);
    if (!noAccessPage) { return 39; }
    const auto inspectFault = canvasDisc.Inspect(static_cast<Il2CppObject*>(noAccessPage), &info);
    const auto adaptFault = canvasDisc.ConvertOverlayToCamera(static_cast<Il2CppObject*>(noAccessPage), uiCam1);
    const auto restoreFault = canvasDisc.RestoreCanvas(static_cast<Il2CppObject*>(noAccessPage));
    VirtualFree(noAccessPage, 0u, MEM_RELEASE);
    if (inspectFault != Il2CppCanvasStatus::ReadFault ||
        adaptFault != Il2CppCanvasStatus::ReadFault ||
        restoreFault != Il2CppCanvasStatus::ReadFault) {
        return 40;
    }

    // --- 6. Partial mutation rollback when set_renderMode is rejected or destroys canvas ---
    mock.resetState(kRejectRenderModeChange);
    if (canvasDisc.ConvertOverlayToCamera(menuCanvas, uiCam1, 5.0f) != Il2CppCanvasStatus::MutationVerificationFailed) {
        return 45;
    }
    // worldCamera & planeDistance MUST be rolled back to origCam & 50.0f with 0 leaked entries/GC handles!
    if (canvasDisc.AdaptedCanvasCount() != 0u || mock.activeGcHandles() != 0u) { return 46; }
    if (canvasDisc.Inspect(menuCanvas, &info) != Il2CppCanvasStatus::Ok ||
        info.renderMode != Il2CppCanvasRenderMode::ScreenSpaceOverlay ||
        info.worldCameraManaged != origCam || std::fabs(info.planeDistance - 50.0f) > 1e-4f) {
        return 47;
    }

    mock.resetState(kDestroyCanvasOnSetRenderMode);
    if (canvasDisc.ConvertOverlayToCamera(hudCanvas, uiCam1) != Il2CppCanvasStatus::DestroyedObject ||
        canvasDisc.AdaptedCanvasCount() != 0u || mock.activeGcHandles() != 0u || mock.deadIcallCount() != 0u) {
        return 48;
    }

    // --- 6b. Restore-time mid-setter destruction: revalidation skips remaining setters (0 dead icalls) ---
    mock.resetState(0u);
    if (canvasDisc.ConvertOverlayToCamera(hudCanvas, uiCam1, 2.5f) != Il2CppCanvasStatus::Ok) {
        return 62;
    }
    // Destroy canvas inside set_planeDistance during RestoreCanvas() -> set_renderMode & set_worldCamera MUST NOT run!
    mock.setFlags(kDestroyCanvasOnSetPlaneDistance);
    summary = {};
    if (canvasDisc.RestoreAll(&summary) != Il2CppCanvasStatus::Ok ||
        summary.skippedDestroyedCanvases != 1u || summary.restoredCount != 0u ||
        canvasDisc.AdaptedCanvasCount() != 0u || mock.activeGcHandles() != 0u || mock.deadIcallCount() != 0u) {
        return 63;
    }

    // --- 6c. Rejected restore write retains entry for retry instead of falsely reporting Ok ---
    mock.resetState(0u);
    if (canvasDisc.ConvertOverlayToCamera(menuCanvas, uiCam1, 4.0f) != Il2CppCanvasStatus::Ok) {
        return 64;
    }
    mock.setFlags(kRejectRestoreRenderMode);
    if (canvasDisc.RestoreCanvas(menuCanvas) != Il2CppCanvasStatus::MutationVerificationFailed ||
        canvasDisc.AdaptedCanvasCount() != 1u) {
        return 65;
    }
    if (canvasDisc.Inspect(menuCanvas, &info) != Il2CppCanvasStatus::Ok || !info.isCurrentlyAdapted) {
        return 66;
    }
    // Clearing rejection allows retry to succeed cleanly and release GC handles!
    mock.setFlags(0u);
    if (canvasDisc.RestoreCanvas(menuCanvas) != Il2CppCanvasStatus::Ok ||
        canvasDisc.AdaptedCanvasCount() != 0u || mock.activeGcHandles() != 0u) {
        return 67;
    }
    if (canvasDisc.Inspect(menuCanvas, &info) != Il2CppCanvasStatus::Ok ||
        info.renderMode != Il2CppCanvasRenderMode::ScreenSpaceOverlay ||
        info.worldCameraManaged != origCam || std::fabs(info.planeDistance - 50.0f) > 1e-4f) {
        return 68;
    }

    // --- 6d. Rejected restore during Reset() / re-Initialize() fails closed and preserves retry state ---
    mock.resetState(0u);
    if (canvasDisc.ConvertOverlayToCamera(menuCanvas, uiCam1, 4.0f) != Il2CppCanvasStatus::Ok) {
        return 69;
    }
    mock.setFlags(kRejectRestoreRenderMode);
    if (canvasDisc.Reset() != Il2CppCanvasStatus::MutationVerificationFailed ||
        !canvasDisc.IsInitialized() || canvasDisc.AdaptedCanvasCount() != 1u) {
        return 70;
    }
    if (canvasDisc.Initialize(api, is6000 ? mock.marshalNative : nullptr, nullptr) !=
        Il2CppCanvasStatus::MutationVerificationFailed ||
        !canvasDisc.IsInitialized() || canvasDisc.AdaptedCanvasCount() != 1u) {
        return 71;
    }
    // Clearing rejection lets a retry Reset() restore the canvas and tear down cleanly!
    mock.setFlags(0u);
    if (canvasDisc.Reset() != Il2CppCanvasStatus::Ok ||
        canvasDisc.IsInitialized() || canvasDisc.AdaptedCanvasCount() != 0u || mock.activeGcHandles() != 0u) {
        return 72;
    }
    if (canvasDisc.Initialize(api, is6000 ? mock.marshalNative : nullptr, nullptr) != Il2CppCanvasStatus::Ok) {
        return 73;
    }
    if (canvasDisc.Inspect(menuCanvas, &info) != Il2CppCanvasStatus::Ok ||
        info.renderMode != Il2CppCanvasRenderMode::ScreenSpaceOverlay ||
        info.worldCameraManaged != origCam || std::fabs(info.planeDistance - 50.0f) > 1e-4f) {
        return 74;
    }

    // --- 7. Unity 6000 without marshal callback rejects pre-existing non-null worldCamera fail-closed ---
    if (is6000) {
        mock.resetState(0u);
        Il2CppCanvasDiscovery noMarshalDisc;
        if (noMarshalDisc.Initialize(api, nullptr, nullptr) != Il2CppCanvasStatus::Ok) { return 50; }
        // HUD with worldCamera == nullptr STILL succeeds without marshal callback!
        if (noMarshalDisc.ConvertOverlayToCamera(hudCanvas, uiCam1) != Il2CppCanvasStatus::Ok) {
            return 51;
        }
        // Menu with non-null origCam MUST fail closed with UnmarshalledCamera before mutating!
        if (noMarshalDisc.ConvertOverlayToCamera(menuCanvas, uiCam1) != Il2CppCanvasStatus::UnmarshalledCamera) {
            return 52;
        }
        noMarshalDisc.Reset(); // Automatic restore on Reset()!
        if (canvasDisc.Inspect(hudCanvas, &info) != Il2CppCanvasStatus::Ok ||
            info.renderMode != Il2CppCanvasRenderMode::ScreenSpaceOverlay) {
            return 53;
        }
    }

    // --- 8. Stripped icalls fail closed cleanly ---
    mock.resetState(kStripSetters);
    Il2CppCanvasDiscovery readOnlyDisc;
    if (readOnlyDisc.Initialize(api, is6000 ? mock.marshalNative : nullptr, nullptr) != Il2CppCanvasStatus::Ok ||
        readOnlyDisc.SupportsOverlayAdaptation()) {
        return 55;
    }
    if (readOnlyDisc.Inspect(hudCanvas, &info) != Il2CppCanvasStatus::Ok) { return 56; }
    if (readOnlyDisc.ConvertOverlayToCamera(hudCanvas, uiCam1) != Il2CppCanvasStatus::MissingExport) {
        return 57;
    }

    mock.resetState(kStripPlaneDistanceSetter);
    Il2CppCanvasDiscovery noDistDisc;
    if (noDistDisc.Initialize(api, is6000 ? mock.marshalNative : nullptr, nullptr) != Il2CppCanvasStatus::Ok) {
        return 58;
    }
    if (noDistDisc.ConvertOverlayToCamera(hudCanvas, uiCam1, 2.0f) != Il2CppCanvasStatus::MissingExport) {
        return 59;
    }

    mock.resetState(kStripAll);
    Il2CppCanvasDiscovery strippedDisc;
    if (strippedDisc.Initialize(api) != Il2CppCanvasStatus::MissingExport ||
        strippedDisc.IsInitialized() || strippedDisc.Diagnostics().resolvedIcallCount != 0u) {
        return 60;
    }

    canvasDisc.Reset();
    if (mock.activeGcHandles() != 0u) { return 61; }
    return 0;
}

int TestUninitialized() {
    Il2CppCanvasDiscovery disc;
    Il2CppRuntimeApi uninitApi;
    if (disc.Initialize(uninitApi) != Il2CppCanvasStatus::NotInitialized) return 100;
    Il2CppCanvasInfo info{};
    if (disc.Inspect(nullptr, nullptr) != Il2CppCanvasStatus::InvalidArgument) return 101;
    if (disc.Inspect(nullptr, &info) != Il2CppCanvasStatus::NotInitialized) return 102;
    if (disc.RestoreAll() != Il2CppCanvasStatus::NotInitialized) return 103;
    return 0;
}

} // namespace

int wmain(int argc, wchar_t** argv) {
    return RunBridgeContract(argc, argv, RunAbiSuite, TestUninitialized);
}
