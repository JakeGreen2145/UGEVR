// Native contract tests for Il2CppCanvasDiscovery across Unity 2018-2023 direct
// and Unity 6000 _Injected marshalled ABIs: inspection, reversible Overlay -> Camera
// adaptation, mid-session Canvas/Camera destruction, partial mutation rollback,
// wrong-type / PAGE_NOACCESS SEH safety, stripped icalls, and 1,000-frame 0-alloc inspection.
#include "../../src/Il2CppCanvasDiscovery.h"

#include <atomic>
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <new>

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
constexpr uint32_t kStripSetters = 1u << 1;
constexpr uint32_t kStripPlaneDistanceSetter = 1u << 2;
constexpr uint32_t kRejectRenderModeChange = 1u << 3;
constexpr uint32_t kDestroyCanvasOnSetRenderMode = 1u << 4;
constexpr uint32_t kDestroyCanvasOnSetPlaneDistance = 1u << 5;
constexpr uint32_t kRejectRestoreRenderMode = 1u << 6;

struct MockApi {
    void (*resetState)(uint32_t) = nullptr;
    void (*setFlags)(uint32_t) = nullptr;
    Il2CppObject* (*marshalNative)(void*, void*) = nullptr;
    void (*destroyObject)(void*) = nullptr;
    void* (*getOverlayHud)() = nullptr;
    void* (*getOverlayWithOrigCam)() = nullptr;
    void* (*getNestedChild)() = nullptr;
    void* (*getWorldSpace)() = nullptr;
    void* (*getDestroyedCanvas)() = nullptr;
    void* (*getPlainObject)() = nullptr;
    void* (*getUiCam1)() = nullptr;
    void* (*getUiCam2)() = nullptr;
    void* (*getOrigCam)() = nullptr;
    uint32_t (*activeGcHandles)() = nullptr;
    uint32_t (*deadIcallCount)() = nullptr;
};

bool LoadMockApi(HMODULE mod, MockApi& m) {
    auto load = [mod](const char* name) -> void* {
        return reinterpret_cast<void*>(GetProcAddress(mod, name));
    };
    m.resetState = reinterpret_cast<decltype(m.resetState)>(load("MockResetState"));
    m.setFlags = reinterpret_cast<decltype(m.setFlags)>(load("MockSetFlags"));
    m.marshalNative = reinterpret_cast<decltype(m.marshalNative)>(load("MockMarshalNativeToManaged"));
    m.destroyObject = reinterpret_cast<decltype(m.destroyObject)>(load("MockDestroyObject"));
    m.getOverlayHud = reinterpret_cast<decltype(m.getOverlayHud)>(load("MockGetOverlayHud"));
    m.getOverlayWithOrigCam = reinterpret_cast<decltype(m.getOverlayWithOrigCam)>(load("MockGetOverlayWithOrigCam"));
    m.getNestedChild = reinterpret_cast<decltype(m.getNestedChild)>(load("MockGetNestedChild"));
    m.getWorldSpace = reinterpret_cast<decltype(m.getWorldSpace)>(load("MockGetWorldSpace"));
    m.getDestroyedCanvas = reinterpret_cast<decltype(m.getDestroyedCanvas)>(load("MockGetDestroyedCanvas"));
    m.getPlainObject = reinterpret_cast<decltype(m.getPlainObject)>(load("MockGetPlainObject"));
    m.getUiCam1 = reinterpret_cast<decltype(m.getUiCam1)>(load("MockGetUiCam1"));
    m.getUiCam2 = reinterpret_cast<decltype(m.getUiCam2)>(load("MockGetUiCam2"));
    m.getOrigCam = reinterpret_cast<decltype(m.getOrigCam)>(load("MockGetOrigCam"));
    m.activeGcHandles = reinterpret_cast<decltype(m.activeGcHandles)>(load("MockActiveGcHandles"));
    m.deadIcallCount = reinterpret_cast<decltype(m.deadIcallCount)>(load("MockDeadIcallCount"));
    return m.resetState && m.setFlags && m.marshalNative && m.destroyObject && m.getOverlayHud &&
           m.getOverlayWithOrigCam && m.getNestedChild && m.getWorldSpace &&
           m.getDestroyedCanvas && m.getPlainObject && m.getUiCam1 && m.getUiCam2 &&
           m.getOrigCam && m.activeGcHandles && m.deadIcallCount;
}

int RunAbiSuite(const char* dllName, Il2CppCanvasAbiMode expectedAbi) {
    const bool is6000 = (expectedAbi == Il2CppCanvasAbiMode::Marshalled6000);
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

        Il2CppCanvasDiscovery canvasDisc;
        if (canvasDisc.Initialize(api, is6000 ? mock.marshalNative : nullptr, nullptr) != Il2CppCanvasStatus::Ok) {
            suiteRc = 4; goto cleanup;
        }
        if (!canvasDisc.IsInitialized() || canvasDisc.AbiMode() != expectedAbi ||
            !canvasDisc.SupportsOverlayAdaptation()) {
            suiteRc = 5; goto cleanup;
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
        if (canvasDisc.Inspect(hudCanvas, &info) != Il2CppCanvasStatus::Ok) { suiteRc = 10; goto cleanup; }
        if (info.renderMode != Il2CppCanvasRenderMode::ScreenSpaceOverlay ||
            info.worldCameraManaged != nullptr || !info.isRootCanvas ||
            std::fabs(info.planeDistance - 100.0f) > 1e-4f ||
            std::strcmp(info.name, "HUDCanvas") != 0 || info.isCurrentlyAdapted) {
            suiteRc = 11; goto cleanup;
        }

        // Nested child and WorldSpace canvases MUST be rejected fail-closed by ConvertOverlayToCamera.
        if (canvasDisc.ConvertOverlayToCamera(nestedCanvas, uiCam1) != Il2CppCanvasStatus::NotRootCanvas) {
            suiteRc = 12; goto cleanup;
        }
        if (canvasDisc.ConvertOverlayToCamera(worldCanvas, uiCam1) != Il2CppCanvasStatus::NotOverlayCanvas) {
            suiteRc = 13; goto cleanup;
        }
        if (canvasDisc.AdaptedCanvasCount() != 0u || mock.activeGcHandles() != 0u) { suiteRc = 14; goto cleanup; }

        // --- 2. ScreenSpaceOverlay -> ScreenSpaceCamera adaptation, idempotent update, and exact RestoreAll ---
        if (canvasDisc.ConvertOverlayToCamera(hudCanvas, uiCam1, 1.5f) != Il2CppCanvasStatus::Ok) {
            suiteRc = 15; goto cleanup;
        }
        if (canvasDisc.ConvertOverlayToCamera(menuCanvas, uiCam1, 2.0f) != Il2CppCanvasStatus::Ok) {
            suiteRc = 16; goto cleanup;
        }
        if (canvasDisc.AdaptedCanvasCount() != 2u) { suiteRc = 17; goto cleanup; }

        // Verify adapted state via Inspect().
        if (canvasDisc.Inspect(hudCanvas, &info) != Il2CppCanvasStatus::Ok ||
            info.renderMode != Il2CppCanvasRenderMode::ScreenSpaceCamera ||
            info.worldCameraManaged != uiCam1 || std::fabs(info.planeDistance - 1.5f) > 1e-4f ||
            !info.isCurrentlyAdapted) {
            suiteRc = 18; goto cleanup;
        }

        // Idempotent re-adapt to uiCam2 must update camera WITHOUT clobbering saved original renderMode/worldCamera/planeDistance!
        if (canvasDisc.ConvertOverlayToCamera(menuCanvas, uiCam2, 3.0f) != Il2CppCanvasStatus::Ok ||
            canvasDisc.AdaptedCanvasCount() != 2u) {
            suiteRc = 19; goto cleanup;
        }
        if (canvasDisc.Inspect(menuCanvas, &info) != Il2CppCanvasStatus::Ok ||
            info.worldCameraManaged != uiCam2 || std::fabs(info.planeDistance - 3.0f) > 1e-4f) {
            suiteRc = 20; goto cleanup;
        }

        // --- 3. 1,000-frame steady-state 0-allocation inspection verification ---
        g_allocationCount.store(0u, std::memory_order_relaxed);
        g_trackAllocations.store(true, std::memory_order_release);
        int* probe = new int(55);
        delete probe;
        g_trackAllocations.store(false, std::memory_order_release);
        if (g_allocationCount.load(std::memory_order_acquire) == 0u) { suiteRc = 21; goto cleanup; }

        g_allocationCount.store(0u, std::memory_order_relaxed);
        g_trackAllocations.store(true, std::memory_order_release);
        for (int frame = 0; frame < 1000; ++frame) {
            if (canvasDisc.Inspect(hudCanvas, &info) != Il2CppCanvasStatus::Ok ||
                info.renderMode != Il2CppCanvasRenderMode::ScreenSpaceCamera) {
                g_trackAllocations.store(false, std::memory_order_release);
                suiteRc = 22; goto cleanup;
            }
        }
        g_trackAllocations.store(false, std::memory_order_release);
        if (g_allocationCount.load(std::memory_order_acquire) != 0u) {
            std::fprintf(stderr, "%s 1000-frame Inspect allocated %llu times\n",
                         dllName, static_cast<unsigned long long>(g_allocationCount.load()));
            suiteRc = 23; goto cleanup;
        }

        // RestoreAll restores EXACT original renderMode, worldCamera, and planeDistance + frees all GC handles!
        Il2CppCanvasRestoreSummary summary{};
        if (canvasDisc.RestoreAll(&summary) != Il2CppCanvasStatus::Ok) { suiteRc = 25; goto cleanup; }
        if (summary.attemptedCount != 2u || summary.restoredCount != 2u ||
            summary.skippedDestroyedCanvases != 0u || summary.skippedDestroyedCameras != 0u ||
            canvasDisc.AdaptedCanvasCount() != 0u || mock.activeGcHandles() != 0u) {
            suiteRc = 26; goto cleanup;
        }
        if (canvasDisc.Inspect(hudCanvas, &info) != Il2CppCanvasStatus::Ok ||
            info.renderMode != Il2CppCanvasRenderMode::ScreenSpaceOverlay ||
            info.worldCameraManaged != nullptr || std::fabs(info.planeDistance - 100.0f) > 1e-4f ||
            info.isCurrentlyAdapted) {
            suiteRc = 27; goto cleanup;
        }
        if (canvasDisc.Inspect(menuCanvas, &info) != Il2CppCanvasStatus::Ok ||
            info.renderMode != Il2CppCanvasRenderMode::ScreenSpaceOverlay ||
            info.worldCameraManaged != origCam || std::fabs(info.planeDistance - 50.0f) > 1e-4f ||
            info.isCurrentlyAdapted) {
            suiteRc = 28; goto cleanup;
        }

        // --- 4. Mid-session Canvas AND original worldCamera destruction safety on RestoreAll ---
        if (canvasDisc.ConvertOverlayToCamera(hudCanvas, uiCam1) != Il2CppCanvasStatus::Ok ||
            canvasDisc.ConvertOverlayToCamera(menuCanvas, uiCam1) != Il2CppCanvasStatus::Ok) {
            suiteRc = 30; goto cleanup;
        }
        mock.destroyObject(hudCanvas); // HUD canvas destroyed mid-session
        mock.destroyObject(origCam);   // Menu's original worldCamera destroyed mid-session
        summary = {};
        if (canvasDisc.RestoreAll(&summary) != Il2CppCanvasStatus::Ok) { suiteRc = 31; goto cleanup; }
        if (summary.attemptedCount != 2u || summary.restoredCount != 1u ||
            summary.skippedDestroyedCanvases != 1u || summary.skippedDestroyedCameras != 1u ||
            mock.deadIcallCount() != 0u || mock.activeGcHandles() != 0u) {
            suiteRc = 32; goto cleanup;
        }
        // Menu canvas restored to Overlay with null worldCamera (instead of dangling origCam)!
        if (canvasDisc.Inspect(menuCanvas, &info) != Il2CppCanvasStatus::Ok ||
            info.renderMode != Il2CppCanvasRenderMode::ScreenSpaceOverlay ||
            info.worldCameraManaged != nullptr) {
            suiteRc = 33; goto cleanup;
        }

        // --- 5. Wrong-type, destroyed, and unreadable PAGE_NOACCESS SEH safety ---
        mock.resetState(0u);
        if (canvasDisc.Inspect(static_cast<Il2CppObject*>(mock.getPlainObject()), &info) != Il2CppCanvasStatus::InvalidObjectType) {
            suiteRc = 35; goto cleanup;
        }
        if (canvasDisc.Inspect(uiCam1, &info) != Il2CppCanvasStatus::InvalidObjectType) {
            suiteRc = 36; goto cleanup;
        }
        if (canvasDisc.Inspect(static_cast<Il2CppObject*>(mock.getDestroyedCanvas()), &info) != Il2CppCanvasStatus::DestroyedObject) {
            suiteRc = 37; goto cleanup;
        }
        if (canvasDisc.ConvertOverlayToCamera(hudCanvas, static_cast<Il2CppObject*>(mock.getPlainObject())) != Il2CppCanvasStatus::InvalidObjectType) {
            suiteRc = 38; goto cleanup;
        }

        void* noAccessPage = VirtualAlloc(nullptr, 4096u, MEM_COMMIT | MEM_RESERVE, PAGE_NOACCESS);
        if (!noAccessPage) { suiteRc = 39; goto cleanup; }
        const auto inspectFault = canvasDisc.Inspect(static_cast<Il2CppObject*>(noAccessPage), &info);
        const auto adaptFault = canvasDisc.ConvertOverlayToCamera(static_cast<Il2CppObject*>(noAccessPage), uiCam1);
        const auto restoreFault = canvasDisc.RestoreCanvas(static_cast<Il2CppObject*>(noAccessPage));
        VirtualFree(noAccessPage, 0u, MEM_RELEASE);
        if (inspectFault != Il2CppCanvasStatus::ReadFault ||
            adaptFault != Il2CppCanvasStatus::ReadFault ||
            restoreFault != Il2CppCanvasStatus::ReadFault) {
            suiteRc = 40; goto cleanup;
        }

        // --- 6. Partial mutation rollback when set_renderMode is rejected or destroys canvas ---
        mock.resetState(kRejectRenderModeChange);
        if (canvasDisc.ConvertOverlayToCamera(menuCanvas, uiCam1, 5.0f) != Il2CppCanvasStatus::MutationVerificationFailed) {
            suiteRc = 45; goto cleanup;
        }
        // worldCamera & planeDistance MUST be rolled back to origCam & 50.0f with 0 leaked entries/GC handles!
        if (canvasDisc.AdaptedCanvasCount() != 0u || mock.activeGcHandles() != 0u) { suiteRc = 46; goto cleanup; }
        if (canvasDisc.Inspect(menuCanvas, &info) != Il2CppCanvasStatus::Ok ||
            info.renderMode != Il2CppCanvasRenderMode::ScreenSpaceOverlay ||
            info.worldCameraManaged != origCam || std::fabs(info.planeDistance - 50.0f) > 1e-4f) {
            suiteRc = 47; goto cleanup;
        }

        mock.resetState(kDestroyCanvasOnSetRenderMode);
        if (canvasDisc.ConvertOverlayToCamera(hudCanvas, uiCam1) != Il2CppCanvasStatus::DestroyedObject ||
            canvasDisc.AdaptedCanvasCount() != 0u || mock.activeGcHandles() != 0u || mock.deadIcallCount() != 0u) {
            suiteRc = 48; goto cleanup;
        }

        // --- 6b. Restore-time mid-setter destruction: revalidation skips remaining setters (0 dead icalls) ---
        mock.resetState(0u);
        if (canvasDisc.ConvertOverlayToCamera(hudCanvas, uiCam1, 2.5f) != Il2CppCanvasStatus::Ok) {
            suiteRc = 62; goto cleanup;
        }
        // Destroy canvas inside set_planeDistance during RestoreCanvas() -> set_renderMode & set_worldCamera MUST NOT run!
        mock.setFlags(kDestroyCanvasOnSetPlaneDistance);
        summary = {};
        if (canvasDisc.RestoreAll(&summary) != Il2CppCanvasStatus::Ok ||
            summary.skippedDestroyedCanvases != 1u || summary.restoredCount != 0u ||
            canvasDisc.AdaptedCanvasCount() != 0u || mock.activeGcHandles() != 0u || mock.deadIcallCount() != 0u) {
            suiteRc = 63; goto cleanup;
        }

        // --- 6c. Rejected restore write retains entry for retry instead of falsely reporting Ok ---
        mock.resetState(0u);
        if (canvasDisc.ConvertOverlayToCamera(menuCanvas, uiCam1, 4.0f) != Il2CppCanvasStatus::Ok) {
            suiteRc = 64; goto cleanup;
        }
        mock.setFlags(kRejectRestoreRenderMode);
        if (canvasDisc.RestoreCanvas(menuCanvas) != Il2CppCanvasStatus::MutationVerificationFailed ||
            canvasDisc.AdaptedCanvasCount() != 1u) {
            suiteRc = 65; goto cleanup;
        }
        if (canvasDisc.Inspect(menuCanvas, &info) != Il2CppCanvasStatus::Ok || !info.isCurrentlyAdapted) {
            suiteRc = 66; goto cleanup;
        }
        // Clearing rejection allows retry to succeed cleanly and release GC handles!
        mock.setFlags(0u);
        if (canvasDisc.RestoreCanvas(menuCanvas) != Il2CppCanvasStatus::Ok ||
            canvasDisc.AdaptedCanvasCount() != 0u || mock.activeGcHandles() != 0u) {
            suiteRc = 67; goto cleanup;
        }
        if (canvasDisc.Inspect(menuCanvas, &info) != Il2CppCanvasStatus::Ok ||
            info.renderMode != Il2CppCanvasRenderMode::ScreenSpaceOverlay ||
            info.worldCameraManaged != origCam || std::fabs(info.planeDistance - 50.0f) > 1e-4f) {
            suiteRc = 68; goto cleanup;
        }

        // --- 6d. Rejected restore during Reset() / re-Initialize() fails closed and preserves retry state ---
        mock.resetState(0u);
        if (canvasDisc.ConvertOverlayToCamera(menuCanvas, uiCam1, 4.0f) != Il2CppCanvasStatus::Ok) {
            suiteRc = 69; goto cleanup;
        }
        mock.setFlags(kRejectRestoreRenderMode);
        if (canvasDisc.Reset() != Il2CppCanvasStatus::MutationVerificationFailed ||
            !canvasDisc.IsInitialized() || canvasDisc.AdaptedCanvasCount() != 1u) {
            suiteRc = 70; goto cleanup;
        }
        if (canvasDisc.Initialize(api, is6000 ? mock.marshalNative : nullptr, nullptr) !=
            Il2CppCanvasStatus::MutationVerificationFailed ||
            !canvasDisc.IsInitialized() || canvasDisc.AdaptedCanvasCount() != 1u) {
            suiteRc = 71; goto cleanup;
        }
        // Clearing rejection lets a retry Reset() restore the canvas and tear down cleanly!
        mock.setFlags(0u);
        if (canvasDisc.Reset() != Il2CppCanvasStatus::Ok ||
            canvasDisc.IsInitialized() || canvasDisc.AdaptedCanvasCount() != 0u || mock.activeGcHandles() != 0u) {
            suiteRc = 72; goto cleanup;
        }
        if (canvasDisc.Initialize(api, is6000 ? mock.marshalNative : nullptr, nullptr) != Il2CppCanvasStatus::Ok) {
            suiteRc = 73; goto cleanup;
        }
        if (canvasDisc.Inspect(menuCanvas, &info) != Il2CppCanvasStatus::Ok ||
            info.renderMode != Il2CppCanvasRenderMode::ScreenSpaceOverlay ||
            info.worldCameraManaged != origCam || std::fabs(info.planeDistance - 50.0f) > 1e-4f) {
            suiteRc = 74; goto cleanup;
        }

        // --- 7. Unity 6000 without marshal callback rejects pre-existing non-null worldCamera fail-closed ---
        if (is6000) {
            mock.resetState(0u);
            Il2CppCanvasDiscovery noMarshalDisc;
            if (noMarshalDisc.Initialize(api, nullptr, nullptr) != Il2CppCanvasStatus::Ok) { suiteRc = 50; goto cleanup; }
            // HUD with worldCamera == nullptr STILL succeeds without marshal callback!
            if (noMarshalDisc.ConvertOverlayToCamera(hudCanvas, uiCam1) != Il2CppCanvasStatus::Ok) {
                suiteRc = 51; goto cleanup;
            }
            // Menu with non-null origCam MUST fail closed with UnmarshalledCamera before mutating!
            if (noMarshalDisc.ConvertOverlayToCamera(menuCanvas, uiCam1) != Il2CppCanvasStatus::UnmarshalledCamera) {
                suiteRc = 52; goto cleanup;
            }
            noMarshalDisc.Reset(); // Automatic restore on Reset()!
            if (canvasDisc.Inspect(hudCanvas, &info) != Il2CppCanvasStatus::Ok ||
                info.renderMode != Il2CppCanvasRenderMode::ScreenSpaceOverlay) {
                suiteRc = 53; goto cleanup;
            }
        }

        // --- 8. Stripped icalls fail closed cleanly ---
        mock.resetState(kStripSetters);
        Il2CppCanvasDiscovery readOnlyDisc;
        if (readOnlyDisc.Initialize(api, is6000 ? mock.marshalNative : nullptr, nullptr) != Il2CppCanvasStatus::Ok ||
            readOnlyDisc.SupportsOverlayAdaptation()) {
            suiteRc = 55; goto cleanup;
        }
        if (readOnlyDisc.Inspect(hudCanvas, &info) != Il2CppCanvasStatus::Ok) { suiteRc = 56; goto cleanup; }
        if (readOnlyDisc.ConvertOverlayToCamera(hudCanvas, uiCam1) != Il2CppCanvasStatus::MissingExport) {
            suiteRc = 57; goto cleanup;
        }

        mock.resetState(kStripPlaneDistanceSetter);
        Il2CppCanvasDiscovery noDistDisc;
        if (noDistDisc.Initialize(api, is6000 ? mock.marshalNative : nullptr, nullptr) != Il2CppCanvasStatus::Ok) {
            suiteRc = 58; goto cleanup;
        }
        if (noDistDisc.ConvertOverlayToCamera(hudCanvas, uiCam1, 2.0f) != Il2CppCanvasStatus::MissingExport) {
            suiteRc = 59; goto cleanup;
        }

        mock.resetState(kStripAll);
        Il2CppCanvasDiscovery strippedDisc;
        if (strippedDisc.Initialize(api) != Il2CppCanvasStatus::MissingExport ||
            strippedDisc.IsInitialized() || strippedDisc.Diagnostics().resolvedIcallCount != 0u) {
            suiteRc = 60; goto cleanup;
        }

        canvasDisc.Reset();
        if (mock.activeGcHandles() != 0u) { suiteRc = 61; goto cleanup; }
    }
cleanup:
    FreeLibrary(mod);
    return suiteRc;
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

int main() {
    if (const int rc = TestUninitialized()) {
        std::fprintf(stderr, "TestUninitialized failed: %d\n", rc);
        return rc;
    }
    if (const int rc = RunAbiSuite("MockIl2CppCanvas2021.dll", Il2CppCanvasAbiMode::Direct2018To2023)) {
        std::fprintf(stderr, "Direct2018To2023 suite failed: %d\n", rc);
        return rc;
    }
    if (const int rc = RunAbiSuite("MockIl2CppCanvas6000.dll", Il2CppCanvasAbiMode::Marshalled6000)) {
        std::fprintf(stderr, "Marshalled6000 suite failed: %d\n", rc);
        return rc;
    }
    std::printf("Il2CppCanvasDiscovery contract tests passed (Direct 2018-2023 + Marshalled 6000, 1000-frame 0-alloc)\n");
    return 0;
}
