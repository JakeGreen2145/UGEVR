// Dynamic-DLL contract tests for UgevrIl2CppCanvasInput.dll (Il2CppCanvasInputAbi).
// Loads the compiled C-ABI DLL via LoadLibraryW + GetProcAddress and exercises
// Direct 2018-2023 and Unity 6000 _Injected mocks end-to-end.
// When compiled with -DUGEVR_STATIC_ZERO_ALLOC_PROBE, also verifies 0 heap allocations
// across 1,000 steady-state C-ABI calls via global operator new override.
#include "../../src/Il2CppCanvasInputAbi.h"

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <Windows.h>

#include <atomic>
#include <cmath>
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
constexpr uint32_t kRejectRestoreRenderMode = 1u << 1;

struct AbiExports {
    uint32_t (__cdecl* getAbiVersion)() = nullptr;
    int32_t (__cdecl* initialize)(const UgevrIl2CppCIInitParams*) = nullptr;
    int32_t (__cdecl* shutdown)() = nullptr;
    int32_t (__cdecl* readDiagnostics)(UgevrIl2CppCIDiagnosticsC*) = nullptr;
    int32_t (__cdecl* inspectCanvas)(void*, UgevrIl2CppCICanvasInfoC*) = nullptr;
    int32_t (__cdecl* convertOverlayToCamera)(void*, void*, float) = nullptr;
    int32_t (__cdecl* restoreCanvas)(void*, uint8_t*) = nullptr;
    int32_t (__cdecl* restoreAllCanvases)(UgevrIl2CppCIRestoreSummaryC*) = nullptr;
    int32_t (__cdecl* getAxisRaw)(const char*, float*) = nullptr;
    int32_t (__cdecl* getKeyInt)(int32_t, uint8_t*) = nullptr;
    int32_t (__cdecl* getMouseButton)(int32_t, uint8_t*) = nullptr;
    int32_t (__cdecl* getMousePosition)(UgevrIl2CppCIVec3C*) = nullptr;
    int32_t (__cdecl* resetInputAxes)() = nullptr;
    int32_t (__cdecl* probeJoystickCount)(uint32_t*) = nullptr;
};

using ReentrancyHookFn = void(__cdecl*)();

struct MockExports {
    void (*resetAll)(uint32_t) = nullptr;
    void (*setFlags)(uint32_t) = nullptr;
    void (*setReentrancyHook)(ReentrancyHookFn) = nullptr;
    UgevrIl2CppCIMarshalObjectFn marshalNative = nullptr;
    void* (*getOverlayHud)() = nullptr;
    void* (*getOverlayWithCam)() = nullptr;
    void* (*getUiCam)() = nullptr;
    void* (*getOrigCam)() = nullptr;
    uint32_t (*stringAllocCalls)() = nullptr;
    uint32_t (*activeGcHandles)() = nullptr;
    uint32_t (*gcHandleFreeCalls)() = nullptr;
    uint32_t (*resetAxesCalls)() = nullptr;
};

bool LoadAbiExports(HMODULE dll, AbiExports& out) {
#ifdef UGEVR_STATIC_ZERO_ALLOC_PROBE
    (void)dll;
    out.getAbiVersion = &UgevrIl2CppCI_GetAbiVersion;
    out.initialize = &UgevrIl2CppCI_Initialize;
    out.shutdown = &UgevrIl2CppCI_Shutdown;
    out.readDiagnostics = &UgevrIl2CppCI_ReadDiagnostics;
    out.inspectCanvas = &UgevrIl2CppCI_InspectCanvas;
    out.convertOverlayToCamera = &UgevrIl2CppCI_ConvertOverlayToCamera;
    out.restoreCanvas = &UgevrIl2CppCI_RestoreCanvas;
    out.restoreAllCanvases = &UgevrIl2CppCI_RestoreAllCanvases;
    out.getAxisRaw = &UgevrIl2CppCI_GetAxisRaw;
    out.getKeyInt = &UgevrIl2CppCI_GetKeyInt;
    out.getMouseButton = &UgevrIl2CppCI_GetMouseButton;
    out.getMousePosition = &UgevrIl2CppCI_GetMousePosition;
    out.resetInputAxes = &UgevrIl2CppCI_ResetInputAxes;
    out.probeJoystickCount = &UgevrIl2CppCI_ProbeJoystickCount;
    return true;
#else
    auto load = [dll](const char* name) -> void* {
        return reinterpret_cast<void*>(GetProcAddress(dll, name));
    };
    out.getAbiVersion = reinterpret_cast<decltype(out.getAbiVersion)>(load("UgevrIl2CppCI_GetAbiVersion"));
    out.initialize = reinterpret_cast<decltype(out.initialize)>(load("UgevrIl2CppCI_Initialize"));
    out.shutdown = reinterpret_cast<decltype(out.shutdown)>(load("UgevrIl2CppCI_Shutdown"));
    out.readDiagnostics = reinterpret_cast<decltype(out.readDiagnostics)>(load("UgevrIl2CppCI_ReadDiagnostics"));
    out.inspectCanvas = reinterpret_cast<decltype(out.inspectCanvas)>(load("UgevrIl2CppCI_InspectCanvas"));
    out.convertOverlayToCamera = reinterpret_cast<decltype(out.convertOverlayToCamera)>(load("UgevrIl2CppCI_ConvertOverlayToCamera"));
    out.restoreCanvas = reinterpret_cast<decltype(out.restoreCanvas)>(load("UgevrIl2CppCI_RestoreCanvas"));
    out.restoreAllCanvases = reinterpret_cast<decltype(out.restoreAllCanvases)>(load("UgevrIl2CppCI_RestoreAllCanvases"));
    out.getAxisRaw = reinterpret_cast<decltype(out.getAxisRaw)>(load("UgevrIl2CppCI_GetAxisRaw"));
    out.getKeyInt = reinterpret_cast<decltype(out.getKeyInt)>(load("UgevrIl2CppCI_GetKeyInt"));
    out.getMouseButton = reinterpret_cast<decltype(out.getMouseButton)>(load("UgevrIl2CppCI_GetMouseButton"));
    out.getMousePosition = reinterpret_cast<decltype(out.getMousePosition)>(load("UgevrIl2CppCI_GetMousePosition"));
    out.resetInputAxes = reinterpret_cast<decltype(out.resetInputAxes)>(load("UgevrIl2CppCI_ResetInputAxes"));
    out.probeJoystickCount = reinterpret_cast<decltype(out.probeJoystickCount)>(load("UgevrIl2CppCI_ProbeJoystickCount"));
    return out.getAbiVersion && out.initialize && out.shutdown && out.readDiagnostics &&
           out.inspectCanvas && out.convertOverlayToCamera && out.restoreCanvas &&
           out.restoreAllCanvases && out.getAxisRaw && out.getKeyInt &&
           out.getMouseButton && out.getMousePosition && out.resetInputAxes &&
           out.probeJoystickCount;
#endif
}

bool LoadMockExports(HMODULE mod, MockExports& out) {
    auto load = [mod](const char* name) -> void* {
        return reinterpret_cast<void*>(GetProcAddress(mod, name));
    };
    out.resetAll = reinterpret_cast<decltype(out.resetAll)>(load("MockResetAll"));
    out.setFlags = reinterpret_cast<decltype(out.setFlags)>(load("MockSetFlags"));
    out.setReentrancyHook = reinterpret_cast<decltype(out.setReentrancyHook)>(load("MockSetReentrancyHook"));
    out.marshalNative = reinterpret_cast<UgevrIl2CppCIMarshalObjectFn>(load("MockMarshalNativeToManaged"));
    out.getOverlayHud = reinterpret_cast<decltype(out.getOverlayHud)>(load("MockGetOverlayHud"));
    out.getOverlayWithCam = reinterpret_cast<decltype(out.getOverlayWithCam)>(load("MockGetOverlayWithCam"));
    out.getUiCam = reinterpret_cast<decltype(out.getUiCam)>(load("MockGetUiCam"));
    out.getOrigCam = reinterpret_cast<decltype(out.getOrigCam)>(load("MockGetOrigCam"));
    out.stringAllocCalls = reinterpret_cast<decltype(out.stringAllocCalls)>(load("MockStringAllocCalls"));
    out.activeGcHandles = reinterpret_cast<decltype(out.activeGcHandles)>(load("MockActiveGcHandles"));
    out.gcHandleFreeCalls = reinterpret_cast<decltype(out.gcHandleFreeCalls)>(load("MockGcHandleFreeCalls"));
    out.resetAxesCalls = reinterpret_cast<decltype(out.resetAxesCalls)>(load("MockResetAxesCalls"));
    return out.resetAll && out.setFlags && out.setReentrancyHook && out.marshalNative &&
           out.getOverlayHud && out.getOverlayWithCam && out.getUiCam && out.getOrigCam &&
           out.stringAllocCalls && out.activeGcHandles && out.gcHandleFreeCalls && out.resetAxesCalls;
}

const AbiExports* g_reenterAbi = nullptr;
bool g_reenterRan = false;
bool g_reenterDiagBusy = false;
bool g_reenterShutdownBusy = false;
bool g_reenterKeyBusy = false;
bool g_reenterRestoreBusy = false;

void __cdecl ReentrancyCallback() {
    if (!g_reenterAbi) return;
    g_reenterRan = true;
    UgevrIl2CppCIDiagnosticsC diag{};
    diag.structSize = sizeof(diag);
    diag.abiVersion = UGEVR_IL2CPP_CANVAS_INPUT_ABI_VERSION;
    g_reenterDiagBusy = (g_reenterAbi->readDiagnostics(&diag) == UgevrIl2CppCI_Busy);
    g_reenterShutdownBusy = (g_reenterAbi->shutdown() == UgevrIl2CppCI_Busy);
    uint8_t pressed = 0u;
    g_reenterKeyBusy = (g_reenterAbi->getKeyInt(32, &pressed) == UgevrIl2CppCI_Busy);
    g_reenterRestoreBusy = (g_reenterAbi->restoreAllCanvases(nullptr) == UgevrIl2CppCI_Busy);
}

int RunAbiSuite(const AbiExports& abi, const wchar_t* mockDllName, bool isUnity6000) {
    HMODULE mockMod = LoadLibraryW(mockDllName);
    if (!mockMod) return 10;

    MockExports mock{};
    if (!LoadMockExports(mockMod, mock)) {
        FreeLibrary(mockMod);
        return 11;
    }

    int rc = 0;
    mock.resetAll(0u);

    // 1. Version & struct-size mismatch refusal
    if (abi.getAbiVersion() != UGEVR_IL2CPP_CANVAS_INPUT_ABI_VERSION) { rc = 12; goto cleanup; }
    {
        UgevrIl2CppCIInitParams badVer{sizeof(UgevrIl2CppCIInitParams), 99u, mockMod, nullptr, nullptr};
        if (abi.initialize(&badVer) != UgevrIl2CppCI_AbiVersionMismatch) { rc = 13; goto cleanup; }

        UgevrIl2CppCIInitParams badSz{16u, UGEVR_IL2CPP_CANVAS_INPUT_ABI_VERSION, mockMod, nullptr, nullptr};
        if (abi.initialize(&badSz) != UgevrIl2CppCI_StructSizeMismatch) { rc = 14; goto cleanup; }
    }

    // 2. Clean Initialize
    {
        UgevrIl2CppCIInitParams p{};
        p.structSize = sizeof(p);
        p.abiVersion = UGEVR_IL2CPP_CANVAS_INPUT_ABI_VERSION;
        p.gameAssemblyModule = mockMod;
        p.marshalObject = isUnity6000 ? mock.marshalNative : nullptr;
        if (abi.initialize(&p) != UgevrIl2CppCI_Ok) { rc = 15; goto cleanup; }
        if (abi.initialize(&p) != UgevrIl2CppCI_AlreadyInitialized) { rc = 16; goto cleanup; }
    }

    // 3. Canvas Inspect + ConvertOverlayToCamera + RestoreCanvas
    {
        UgevrIl2CppCICanvasInfoC info{};
        info.structSize = sizeof(info);
        info.abiVersion = UGEVR_IL2CPP_CANVAS_INPUT_ABI_VERSION;
        if (abi.inspectCanvas(mock.getOverlayHud(), &info) != UgevrIl2CppCI_Ok ||
            info.renderMode != 0 || info.isRootCanvas != 1u ||
            std::strcmp(info.name, "HUDCanvas") != 0) {
            rc = 20; goto cleanup;
        }
        if (abi.convertOverlayToCamera(mock.getOverlayHud(), mock.getUiCam(), 2.5f) != UgevrIl2CppCI_Ok) {
            rc = 21; goto cleanup;
        }
        if (abi.inspectCanvas(mock.getOverlayHud(), &info) != UgevrIl2CppCI_Ok ||
            info.renderMode != 1 || info.worldCameraManaged != mock.getUiCam() ||
            std::fabs(info.planeDistance - 2.5f) > 1e-3f || info.isCurrentlyAdapted != 1u) {
            rc = 22; goto cleanup;
        }
        uint8_t skippedCam = 1u;
        if (abi.restoreCanvas(mock.getOverlayHud(), &skippedCam) != UgevrIl2CppCI_Ok || skippedCam != 0u) {
            rc = 23; goto cleanup;
        }
        if (abi.inspectCanvas(mock.getOverlayHud(), &info) != UgevrIl2CppCI_Ok ||
            info.renderMode != 0 || info.worldCameraManaged != nullptr ||
            std::fabs(info.planeDistance - 100.0f) > 1e-3f || info.isCurrentlyAdapted != 0u) {
            rc = 24; goto cleanup;
        }
    }

    // 4. Input reads (Axis, Key, MouseButton, MousePosition, JoystickCount) + Unity 6000 0-string-alloc
    {
        float h = 0.0f, v = 0.0f;
        uint8_t key = 0u, btn = 0u;
        UgevrIl2CppCIVec3C mp{};
        uint32_t joys = 0u;
        if (abi.getAxisRaw("Horizontal", &h) != UgevrIl2CppCI_Ok || std::fabs(h - 0.6f) > 1e-4f) { rc = 30; goto cleanup; }
        if (abi.getAxisRaw("Vertical", &v) != UgevrIl2CppCI_Ok || std::fabs(v - (-0.4f)) > 1e-4f) { rc = 31; goto cleanup; }
        if (abi.getKeyInt(32, &key) != UgevrIl2CppCI_Ok || key != 1u) { rc = 32; goto cleanup; }
        if (abi.getMouseButton(0, &btn) != UgevrIl2CppCI_Ok || btn != 1u) { rc = 33; goto cleanup; }
        if (abi.getMousePosition(&mp) != UgevrIl2CppCI_Ok || std::fabs(mp.x - 640.0f) > 1e-3f) { rc = 34; goto cleanup; }
        if (abi.probeJoystickCount(&joys) != UgevrIl2CppCI_Ok || joys != 3u) { rc = 35; goto cleanup; }

        const uint32_t expectedStrAllocs = isUnity6000 ? 0u : 2u;
        if (mock.stringAllocCalls() != expectedStrAllocs) { rc = 36; goto cleanup; }
    }

    // 5. Same-thread reentrancy Busy guard (exclusive + shared ReadDiagnostics)
    {
        g_reenterAbi = &abi;
        g_reenterRan = false;
        g_reenterDiagBusy = false;
        g_reenterShutdownBusy = false;
        g_reenterKeyBusy = false;
        g_reenterRestoreBusy = false;
        mock.setReentrancyHook(&ReentrancyCallback);

        float h = 0.0f;
        const int32_t st = abi.getAxisRaw("Horizontal", &h);
        mock.setReentrancyHook(nullptr);
        g_reenterAbi = nullptr;

        if (st != UgevrIl2CppCI_Ok || !g_reenterRan ||
            !g_reenterDiagBusy || !g_reenterShutdownBusy ||
            !g_reenterKeyBusy || !g_reenterRestoreBusy) {
            rc = 40; goto cleanup;
        }
    }

    // 6. Wrong-thread refusal on Unity/lifecycle calls + safe concurrent ReadDiagnostics
    {
        std::atomic<int> wtRc{0};
        std::thread worker([&]() {
            UgevrIl2CppCICanvasInfoC info{sizeof(info), UGEVR_IL2CPP_CANVAS_INPUT_ABI_VERSION};
            UgevrIl2CppCIRestoreSummaryC sum{sizeof(sum), UGEVR_IL2CPP_CANVAS_INPUT_ABI_VERSION};
            UgevrIl2CppCIDiagnosticsC diag{sizeof(diag), UGEVR_IL2CPP_CANVAS_INPUT_ABI_VERSION};
            float f = 0.0f;
            uint8_t b = 0u;
            UgevrIl2CppCIVec3C mp{};
            uint32_t jc = 0u;
            if (abi.inspectCanvas(mock.getOverlayHud(), &info) != UgevrIl2CppCI_WrongThread) { wtRc = 1; return; }
            if (abi.convertOverlayToCamera(mock.getOverlayHud(), mock.getUiCam(), 1.0f) != UgevrIl2CppCI_WrongThread) { wtRc = 2; return; }
            if (abi.restoreCanvas(mock.getOverlayHud(), nullptr) != UgevrIl2CppCI_WrongThread) { wtRc = 3; return; }
            if (abi.restoreAllCanvases(&sum) != UgevrIl2CppCI_WrongThread) { wtRc = 4; return; }
            if (abi.getAxisRaw("Horizontal", &f) != UgevrIl2CppCI_WrongThread) { wtRc = 5; return; }
            if (abi.getKeyInt(32, &b) != UgevrIl2CppCI_WrongThread) { wtRc = 6; return; }
            if (abi.getMouseButton(0, &b) != UgevrIl2CppCI_WrongThread) { wtRc = 7; return; }
            if (abi.getMousePosition(&mp) != UgevrIl2CppCI_WrongThread) { wtRc = 8; return; }
            if (abi.resetInputAxes() != UgevrIl2CppCI_WrongThread) { wtRc = 9; return; }
            if (abi.probeJoystickCount(&jc) != UgevrIl2CppCI_WrongThread) { wtRc = 10; return; }
            if (abi.shutdown() != UgevrIl2CppCI_WrongThread) { wtRc = 11; return; }
            // ReadDiagnostics uses shared reader lock and MUST succeed from another thread!
            if (abi.readDiagnostics(&diag) != UgevrIl2CppCI_Ok || diag.initialized != 1u) { wtRc = 12; return; }
        });
        worker.join();
        if (wtRc.load() != 0) { rc = 45; goto cleanup; }
    }

    // 7. 1,000-iteration steady-state 0-alloc & 0-IL2CPP-string-alloc check
    {
        const uint32_t strBefore = mock.stringAllocCalls();
#ifdef UGEVR_STATIC_ZERO_ALLOC_PROBE
        g_allocationCount.store(0u, std::memory_order_relaxed);
        g_trackAllocations.store(true, std::memory_order_release);
        int* probe = new int(7);
        delete probe;
        g_trackAllocations.store(false, std::memory_order_release);
        if (g_allocationCount.load(std::memory_order_acquire) == 0u) { rc = 50; goto cleanup; }
        g_allocationCount.store(0u, std::memory_order_relaxed);
        g_trackAllocations.store(true, std::memory_order_release);
#endif
        for (int i = 0; i < 1000; ++i) {
            UgevrIl2CppCICanvasInfoC info{sizeof(info), UGEVR_IL2CPP_CANVAS_INPUT_ABI_VERSION};
            UgevrIl2CppCIDiagnosticsC diag{sizeof(diag), UGEVR_IL2CPP_CANVAS_INPUT_ABI_VERSION};
            float h = 0.0f;
            uint8_t k = 0u, mb = 0u;
            UgevrIl2CppCIVec3C mp{};
            if (abi.inspectCanvas(mock.getOverlayHud(), &info) != UgevrIl2CppCI_Ok ||
                abi.getAxisRaw("Horizontal", &h) != UgevrIl2CppCI_Ok ||
                abi.getKeyInt(32, &k) != UgevrIl2CppCI_Ok ||
                abi.getMouseButton(0, &mb) != UgevrIl2CppCI_Ok ||
                abi.getMousePosition(&mp) != UgevrIl2CppCI_Ok ||
                abi.readDiagnostics(&diag) != UgevrIl2CppCI_Ok) {
#ifdef UGEVR_STATIC_ZERO_ALLOC_PROBE
                g_trackAllocations.store(false, std::memory_order_release);
#endif
                rc = 51; goto cleanup;
            }
        }
#ifdef UGEVR_STATIC_ZERO_ALLOC_PROBE
        g_trackAllocations.store(false, std::memory_order_release);
        if (g_allocationCount.load(std::memory_order_acquire) != 0u) {
            std::fprintf(stderr, "1000-frame C-ABI steady-state allocated %llu times\n",
                         static_cast<unsigned long long>(g_allocationCount.load()));
            rc = 52; goto cleanup;
        }
#endif
        if (mock.stringAllocCalls() != strBefore) { rc = 53; goto cleanup; }
    }

    // 8. ResetInputAxes + Failed-restore Shutdown() fail-closed retry
    {
        if (abi.resetInputAxes() != UgevrIl2CppCI_Ok || mock.resetAxesCalls() != 1u) { rc = 60; goto cleanup; }
        if (abi.convertOverlayToCamera(mock.getOverlayWithCam(), mock.getUiCam(), 3.0f) != UgevrIl2CppCI_Ok) {
            rc = 61; goto cleanup;
        }
        mock.setFlags(kRejectRestoreRenderMode);
        if (abi.shutdown() != UgevrIl2CppCI_MutationVerificationFailed) { rc = 62; goto cleanup; }

        // While shuttingDown, new adaptations are rejected while diagnostics still show state intact
        UgevrIl2CppCIDiagnosticsC diag{sizeof(diag), UGEVR_IL2CPP_CANVAS_INPUT_ABI_VERSION};
        if (abi.readDiagnostics(&diag) != UgevrIl2CppCI_Ok ||
            diag.initialized != 1u || diag.shuttingDown != 1u || diag.adaptedCanvasCount != 1u) {
            rc = 63; goto cleanup;
        }
        if (abi.convertOverlayToCamera(mock.getOverlayHud(), mock.getUiCam(), 1.0f) != UgevrIl2CppCI_ShuttingDown) {
            rc = 64; goto cleanup;
        }
        float shutAxis = 0.0f;
        if (abi.getAxisRaw("NewAxisDuringShutdown", &shutAxis) != UgevrIl2CppCI_ShuttingDown) {
            rc = 640; goto cleanup;
        }

        // Clear fault and retry Shutdown() -> restores MenuCanvas (including origCam) and releases all GC handles
        mock.setFlags(0u);
        if (abi.shutdown() != UgevrIl2CppCI_Ok) { rc = 65; goto cleanup; }
        if (mock.activeGcHandles() != 0u) { rc = 66; goto cleanup; }
        if (abi.readDiagnostics(&diag) != UgevrIl2CppCI_Ok || diag.initialized != 0u) { rc = 67; goto cleanup; }
    }

    // 9. Stripped icalls fail-closed
    {
        mock.resetAll(kStripAll);
        UgevrIl2CppCIInitParams p{sizeof(p), UGEVR_IL2CPP_CANVAS_INPUT_ABI_VERSION, mockMod, nullptr, nullptr};
        if (abi.initialize(&p) != UgevrIl2CppCI_MissingCapabilities) { rc = 70; goto cleanup; }
    }

cleanup:
    (void)abi.shutdown();
    FreeLibrary(mockMod);
    return rc;
}

#ifndef UGEVR_STATIC_ZERO_ALLOC_PROBE
int TestOffThreadUnloadCustody() {
    HMODULE runtimeDll = LoadLibraryW(L"UgevrIl2CppCanvasInput.dll");
    HMODULE mockMod = LoadLibraryW(L"MockIl2CppCanvasInput2021.dll");
    if (!runtimeDll || !mockMod) return 80;

    AbiExports abi{};
    MockExports mock{};
    if (!LoadAbiExports(runtimeDll, abi) || !LoadMockExports(mockMod, mock)) {
        FreeLibrary(runtimeDll);
        FreeLibrary(mockMod);
        return 81;
    }

    mock.resetAll(0u);
    UgevrIl2CppCIInitParams p{sizeof(p), UGEVR_IL2CPP_CANVAS_INPUT_ABI_VERSION, mockMod, nullptr, nullptr};
    if (abi.initialize(&p) != UgevrIl2CppCI_Ok) return 82;

    float h = 0.0f;
    if (abi.getAxisRaw("Horizontal", &h) != UgevrIl2CppCI_Ok ||
        abi.convertOverlayToCamera(mock.getOverlayHud(), mock.getUiCam(), 1.0f) != UgevrIl2CppCI_Ok) {
        return 83;
    }

    const uint32_t activeBefore = mock.activeGcHandles();
    const uint32_t freesBefore = mock.gcHandleFreeCalls();
    if (activeBefore < 2u) return 84;

    // Unload the ABI DLL from a non-owner thread WITHOUT calling Shutdown():
    // zero static destructors means zero il2cpp_gchandle_free calls off-thread!
    std::thread unloadThread([runtimeDll]() {
        FreeLibrary(runtimeDll);
    });
    unloadThread.join();

    if (mock.gcHandleFreeCalls() != freesBefore || mock.activeGcHandles() != activeBefore) {
        std::fprintf(stderr, "Off-thread DLL unload freed GC handles (%u->%u)\n",
                     freesBefore, mock.gcHandleFreeCalls());
        FreeLibrary(mockMod);
        return 85;
    }

    FreeLibrary(mockMod);
    return 0;
}
#endif

} // namespace

int main() {
    HMODULE runtimeDll = nullptr;
#ifndef UGEVR_STATIC_ZERO_ALLOC_PROBE
    runtimeDll = LoadLibraryW(L"UgevrIl2CppCanvasInput.dll");
    if (!runtimeDll) {
        std::fprintf(stderr, "Failed to load UgevrIl2CppCanvasInput.dll (err=%lu)\n", GetLastError());
        return 1;
    }
#endif

    AbiExports abi{};
    if (!LoadAbiExports(runtimeDll, abi)) {
        if (runtimeDll) FreeLibrary(runtimeDll);
        return 2;
    }

    if (const int rc = RunAbiSuite(abi, L"MockIl2CppCanvasInput2021.dll", false)) {
        std::fprintf(stderr, "Direct2018To2023 suite failed: %d\n", rc);
        if (runtimeDll) FreeLibrary(runtimeDll);
        return rc;
    }
    if (const int rc = RunAbiSuite(abi, L"MockIl2CppCanvasInput6000.dll", true)) {
        std::fprintf(stderr, "Unity6000 suite failed: %d\n", rc);
        if (runtimeDll) FreeLibrary(runtimeDll);
        return rc;
    }

    if (runtimeDll) FreeLibrary(runtimeDll);

#ifndef UGEVR_STATIC_ZERO_ALLOC_PROBE
    if (const int rc = TestOffThreadUnloadCustody()) {
        std::fprintf(stderr, "TestOffThreadUnloadCustody failed: %d\n", rc);
        return rc;
    }
    std::printf("Il2CppCanvasInputAbi dynamic-DLL contract tests passed (Direct 2018-2023 + Unity 6000 _Injected)\n");
#else
    std::printf("Il2CppCanvasInputAbi 1000-frame 0-alloc probe passed (Direct 2018-2023 + Unity 6000 _Injected)\n");
#endif
    return 0;
}
