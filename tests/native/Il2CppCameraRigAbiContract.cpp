// Dynamic-DLL contract tests for UgevrIl2CppCameraRig.dll (Il2CppCameraRigAbi).
// Loads the compiled C-ABI DLL dynamically via LoadLibraryW + GetProcAddress and exercises
// Direct 2018-2023 and Unity 6000 _Injected mocks end-to-end.
// When compiled with -DUGEVR_STATIC_ZERO_ALLOC_PROBE, also verifies 0 heap allocations
// across 1,000 steady-state C-ABI calls via global operator new override.
#include "../../src/Il2CppCameraRigAbi.h"

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <Windows.h>
#include "Il2CppAbiContract.h"

#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <thread>

namespace {

constexpr uint32_t kStripAll = 1u << 0;
constexpr uint32_t kRejectRestoreWrite = 1u << 2;

using ReentrancyHookFn = void(__cdecl*)();

struct MockExports {
    void (*resetState)(uint32_t) = nullptr;
    void (*setFlags)(uint32_t) = nullptr;
    void (*setReentrancyHook)(ReentrancyHookFn) = nullptr;
    void* (*getRigRoot)() = nullptr;
    void* (*getLeftHand)() = nullptr;
    uint32_t (*activeGcHandles)() = nullptr;
    uint32_t (*gcHandleFreeCalls)() = nullptr;
    uint32_t (*totalIcallCalls)() = nullptr;
};

bool LoadMockExports(HMODULE mod, MockExports& out) {
    auto load = [mod](const char* name) -> void* {
        return reinterpret_cast<void*>(GetProcAddress(mod, name));
    };
    out.resetState = reinterpret_cast<decltype(out.resetState)>(load("MockResetState"));
    out.setFlags = reinterpret_cast<decltype(out.setFlags)>(load("MockSetFlags"));
    out.setReentrancyHook = reinterpret_cast<decltype(out.setReentrancyHook)>(load("MockSetReentrancyHook"));
    out.getRigRoot = reinterpret_cast<decltype(out.getRigRoot)>(load("MockGetRigRoot"));
    out.getLeftHand = reinterpret_cast<decltype(out.getLeftHand)>(load("MockGetLeftHand"));
    out.activeGcHandles = reinterpret_cast<decltype(out.activeGcHandles)>(load("MockActiveGcHandles"));
    out.gcHandleFreeCalls = reinterpret_cast<decltype(out.gcHandleFreeCalls)>(load("MockGcHandleFreeCalls"));
    out.totalIcallCalls = reinterpret_cast<decltype(out.totalIcallCalls)>(load("MockTotalIcallCalls"));
    return out.resetState && out.setFlags && out.setReentrancyHook &&
           out.getRigRoot && out.getLeftHand && out.activeGcHandles &&
           out.gcHandleFreeCalls && out.totalIcallCalls;
}

const AbiExports* g_reenterAbi = nullptr;
void* g_reenterMount = nullptr;
bool g_reenterRan = false;
bool g_reenterDiagBusy = false;
bool g_reenterShutdownBusy = false;
bool g_reenterReadLocalBusy = false;
bool g_reenterRestoreAllBusy = false;

void __cdecl ReentrancyCallback() {
    if (!g_reenterAbi) return;
    g_reenterRan = true;
    UgevrIl2CppRigDiagnosticsC diag{sizeof(diag), UGEVR_IL2CPP_CAMERA_RIG_ABI_VERSION};
    UgevrIl2CppRigPoseC p{};
    g_reenterDiagBusy = (g_reenterAbi->ReadDiagnostics(&diag) == UgevrIl2CppRig_Busy);
    g_reenterShutdownBusy = (g_reenterAbi->Shutdown() == UgevrIl2CppRig_Busy);
    g_reenterReadLocalBusy = (g_reenterAbi->ReadLocalPose(g_reenterMount, &p) == UgevrIl2CppRig_Busy);
    g_reenterRestoreAllBusy = (g_reenterAbi->RestoreAll(nullptr) == UgevrIl2CppRig_Busy);
}

bool Near(float a, float b) noexcept { return std::fabs(a - b) <= 1e-3f; }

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
    const float invSqrt2 = 0.70710678f;
    UgevrIl2CppRigPoseC vrRoot{2.0f, 1.85f, 3.0f, 0.0f, invSqrt2, 0.0f, invSqrt2};
    UgevrIl2CppRigPoseC vrLeft{-0.25f, -0.2f, 0.45f, 0.0f, 0.0f, invSqrt2, invSqrt2};

    // 1. ABI version, struct-size, and invalid override checks
    if (abi.GetAbiVersion() != UGEVR_IL2CPP_CAMERA_RIG_ABI_VERSION) { rc = 12; goto cleanup; }
    {
        UgevrIl2CppRigInitParams badVer{sizeof(UgevrIl2CppRigInitParams), 99u, mockMod, 0u, 0u};
        if (abi.Initialize(&badVer) != UgevrIl2CppRig_AbiVersionMismatch) { rc = 13; goto cleanup; }

        UgevrIl2CppRigInitParams badSz{12u, UGEVR_IL2CPP_CAMERA_RIG_ABI_VERSION, mockMod, 0u, 0u};
        if (abi.Initialize(&badSz) != UgevrIl2CppRig_StructSizeMismatch) { rc = 14; goto cleanup; }

        UgevrIl2CppRigInitParams badMode{sizeof(UgevrIl2CppRigInitParams), UGEVR_IL2CPP_CAMERA_RIG_ABI_VERSION, mockMod, 9u, 0u};
        if (abi.Initialize(&badMode) != UgevrIl2CppRig_InvalidValue) { rc = 15; goto cleanup; }
    }

    // 2. Clean Initialize + Diagnostics
    {
        UgevrIl2CppRigInitParams p{sizeof(p), UGEVR_IL2CPP_CAMERA_RIG_ABI_VERSION, mockMod, 0u, 0u};
        if (abi.Initialize(&p) != UgevrIl2CppRig_Ok) { rc = 16; goto cleanup; }
        if (abi.Initialize(&p) != UgevrIl2CppRig_AlreadyInitialized) { rc = 17; goto cleanup; }

        UgevrIl2CppRigDiagnosticsC diag{sizeof(diag), UGEVR_IL2CPP_CAMERA_RIG_ABI_VERSION};
        if (abi.ReadDiagnostics(&diag) != UgevrIl2CppRig_Ok ||
            diag.initialized != 1u || diag.abiMode != expectedAbiMode ||
            diag.supportsReversibleWorldWrite != 1u || diag.supportsReversibleLocalWrite != 1u) {
            rc = 18; goto cleanup;
        }
    }

    // 3. World + Local pose read/write + single-mount RestoreMount
    {
        UgevrIl2CppRigPoseC cur{};
        if (abi.ReadWorldPose(mock.getRigRoot(), &cur) != UgevrIl2CppRig_Ok || !Near(cur.posX, 1.0f)) { rc = 20; goto cleanup; }
        if (abi.WriteWorldPose(mock.getRigRoot(), &vrRoot) != UgevrIl2CppRig_Ok ||
            abi.WriteLocalPose(mock.getLeftHand(), &vrLeft) != UgevrIl2CppRig_Ok) {
            rc = 21; goto cleanup;
        }
        if (abi.ReadWorldPose(mock.getRigRoot(), &cur) != UgevrIl2CppRig_Ok || !Near(cur.posX, 2.0f)) { rc = 22; goto cleanup; }
        if (abi.RestoreMount(mock.getLeftHand()) != UgevrIl2CppRig_Ok) { rc = 23; goto cleanup; }
        if (abi.ReadLocalPose(mock.getLeftHand(), &cur) != UgevrIl2CppRig_Ok || !Near(cur.posX, -0.3f)) { rc = 24; goto cleanup; }
    }

    // 4. Same-thread reentrancy Busy guard (exclusive + shared ReadDiagnostics)
    {
        g_reenterAbi = &abi;
        g_reenterMount = mock.getLeftHand();
        g_reenterRan = false;
        g_reenterDiagBusy = false;
        g_reenterShutdownBusy = false;
        g_reenterReadLocalBusy = false;
        g_reenterRestoreAllBusy = false;
        mock.setReentrancyHook(&ReentrancyCallback);

        UgevrIl2CppRigPoseC p{};
        const int32_t st = abi.ReadWorldPose(mock.getRigRoot(), &p);
        mock.setReentrancyHook(nullptr);
        g_reenterAbi = nullptr;

        if (st != UgevrIl2CppRig_Ok || !g_reenterRan ||
            !g_reenterDiagBusy || !g_reenterShutdownBusy ||
            !g_reenterReadLocalBusy || !g_reenterRestoreAllBusy) {
            rc = 30; goto cleanup;
        }
    }

    // 5. Wrong-thread refusal on Unity/lifecycle exports + concurrent shared-lock ReadDiagnostics
    {
        std::atomic<int> wtRc{0};
        std::thread worker([&]() {
            UgevrIl2CppRigPoseC p{};
            UgevrIl2CppRigRestoreSummaryC sum{sizeof(sum), UGEVR_IL2CPP_CAMERA_RIG_ABI_VERSION};
            UgevrIl2CppRigDiagnosticsC diag{sizeof(diag), UGEVR_IL2CPP_CAMERA_RIG_ABI_VERSION};
            if (abi.ReadWorldPose(mock.getRigRoot(), &p) != UgevrIl2CppRig_WrongThread) { wtRc = 1; return; }
            if (abi.ReadLocalPose(mock.getLeftHand(), &p) != UgevrIl2CppRig_WrongThread) { wtRc = 2; return; }
            if (abi.WriteWorldPose(mock.getRigRoot(), &vrRoot) != UgevrIl2CppRig_WrongThread) { wtRc = 3; return; }
            if (abi.WriteLocalPose(mock.getLeftHand(), &vrLeft) != UgevrIl2CppRig_WrongThread) { wtRc = 4; return; }
            if (abi.RestoreMount(mock.getRigRoot()) != UgevrIl2CppRig_WrongThread) { wtRc = 5; return; }
            if (abi.RestoreAll(&sum) != UgevrIl2CppRig_WrongThread) { wtRc = 6; return; }
            if (abi.Shutdown() != UgevrIl2CppRig_WrongThread) { wtRc = 7; return; }
            if (abi.ReadDiagnostics(&diag) != UgevrIl2CppRig_Ok || diag.initialized != 1u) { wtRc = 8; return; }
        });
        worker.join();
        if (wtRc.load() != 0) { rc = 35; goto cleanup; }
    }

    // 6. 1,000-frame steady-state 0-alloc probe through C-ABI surface
    {
#ifdef UGEVR_STATIC_ZERO_ALLOC_PROBE
        g_allocCount.store(0u, std::memory_order_relaxed);
        g_countAllocs.store(true, std::memory_order_release);
        int* probe = new int(23);
        delete probe;
        g_countAllocs.store(false, std::memory_order_release);
        if (g_allocCount.load(std::memory_order_acquire) == 0u) { rc = 40; goto cleanup; }
        g_allocCount.store(0u, std::memory_order_relaxed);
        g_countAllocs.store(true, std::memory_order_release);
#endif
        for (int f = 0; f < 1000; ++f) {
            UgevrIl2CppRigPoseC cur{};
            UgevrIl2CppRigDiagnosticsC diag{sizeof(diag), UGEVR_IL2CPP_CAMERA_RIG_ABI_VERSION};
            UgevrIl2CppRigPoseC nextRoot{2.0f + static_cast<float>(f % 5) * 0.01f, 1.85f, 3.0f, 0.0f, invSqrt2, 0.0f, invSqrt2};
            if (abi.ReadWorldPose(mock.getRigRoot(), &cur) != UgevrIl2CppRig_Ok ||
                abi.WriteWorldPose(mock.getRigRoot(), &nextRoot) != UgevrIl2CppRig_Ok ||
                abi.ReadDiagnostics(&diag) != UgevrIl2CppRig_Ok) {
#ifdef UGEVR_STATIC_ZERO_ALLOC_PROBE
                g_countAllocs.store(false, std::memory_order_release);
#endif
                rc = 41; goto cleanup;
            }
        }
#ifdef UGEVR_STATIC_ZERO_ALLOC_PROBE
        g_countAllocs.store(false, std::memory_order_release);
        if (g_allocCount.load(std::memory_order_acquire) != 0u) {
            std::fprintf(stderr, "1000-frame C-ABI steady-state allocated %llu times\n",
                         static_cast<unsigned long long>(g_allocCount.load()));
            rc = 42; goto cleanup;
        }
#endif
    }

    // 7. Failed-restore quiescing Shutdown() retry
    {
        mock.setFlags(kRejectRestoreWrite);
        if (abi.Shutdown() != UgevrIl2CppRig_WriteVerificationFailed) { rc = 50; goto cleanup; }

        UgevrIl2CppRigDiagnosticsC diag{sizeof(diag), UGEVR_IL2CPP_CAMERA_RIG_ABI_VERSION};
        if (abi.ReadDiagnostics(&diag) != UgevrIl2CppRig_Ok ||
            diag.initialized != 1u || diag.shuttingDown != 1u || diag.trackedMountCount != 1u) {
            rc = 51; goto cleanup;
        }
        if (abi.WriteWorldPose(mock.getRigRoot(), &vrRoot) != UgevrIl2CppRig_ShuttingDown ||
            abi.WriteLocalPose(mock.getLeftHand(), &vrLeft) != UgevrIl2CppRig_ShuttingDown) {
            rc = 52; goto cleanup;
        }

        mock.setFlags(0u);
        if (abi.Shutdown() != UgevrIl2CppRig_Ok) { rc = 53; goto cleanup; }
        if (mock.activeGcHandles() != 0u) { rc = 54; goto cleanup; }
        if (abi.ReadDiagnostics(&diag) != UgevrIl2CppRig_Ok || diag.initialized != 0u) { rc = 55; goto cleanup; }
    }

    // 8. Stripped icalls fail-closed
    {
        mock.resetState(kStripAll);
        UgevrIl2CppRigInitParams p{sizeof(p), UGEVR_IL2CPP_CAMERA_RIG_ABI_VERSION, mockMod, 0u, 0u};
        if (abi.Initialize(&p) != UgevrIl2CppRig_MissingCapabilities) { rc = 60; goto cleanup; }
    }

cleanup:
    (void)abi.Shutdown();
    FreeLibrary(mockMod);
    return rc;
}

#ifndef UGEVR_STATIC_ZERO_ALLOC_PROBE
int TestOffThreadUnloadCustody() {
    HMODULE runtimeDll = LoadLibraryW(L"UgevrIl2CppCameraRig.dll");
    HMODULE mockMod = LoadLibraryW(L"MockIl2CppRig2021.dll");
    if (!runtimeDll || !mockMod) return 70;

    AbiExports abi{};
    MockExports mock{};
    if (!LoadAbiExports(runtimeDll, abi) || !LoadMockExports(mockMod, mock)) {
        FreeLibrary(runtimeDll);
        FreeLibrary(mockMod);
        return 71;
    }

    mock.resetState(0u);
    UgevrIl2CppRigInitParams p{sizeof(p), UGEVR_IL2CPP_CAMERA_RIG_ABI_VERSION, mockMod, 0u, 0u};
    if (abi.Initialize(&p) != UgevrIl2CppRig_Ok) return 72;

    UgevrIl2CppRigPoseC vrRoot{2.0f, 1.85f, 3.0f, 0.0f, 0.0f, 0.0f, 1.0f};
    if (abi.WriteWorldPose(mock.getRigRoot(), &vrRoot) != UgevrIl2CppRig_Ok) return 73;

    const uint32_t activeBefore = mock.activeGcHandles();
    const uint32_t freesBefore = mock.gcHandleFreeCalls();
    if (activeBefore != 1u) return 74;

    std::thread unloadThread([runtimeDll]() {
        FreeLibrary(runtimeDll);
    });
    unloadThread.join();

    if (mock.gcHandleFreeCalls() != freesBefore || mock.activeGcHandles() != activeBefore) {
        std::fprintf(stderr, "Off-thread DLL unload freed GC handles (%u->%u)\n",
                     freesBefore, mock.gcHandleFreeCalls());
        FreeLibrary(mockMod);
        return 75;
    }

    FreeLibrary(mockMod);
    return 0;
}
#endif

} // namespace

int main() {
    HMODULE runtimeDll = nullptr;
#ifndef UGEVR_STATIC_ZERO_ALLOC_PROBE
    runtimeDll = LoadLibraryW(L"UgevrIl2CppCameraRig.dll");
    if (!runtimeDll) {
        std::fprintf(stderr, "Failed to load UgevrIl2CppCameraRig.dll (err=%lu)\n", GetLastError());
        return 1;
    }
#endif

    AbiExports abi{};
    if (!LoadAbiExports(runtimeDll, abi)) {
        if (runtimeDll) FreeLibrary(runtimeDll);
        return 2;
    }

    if (const int rc = RunAbiSuite(abi, L"MockIl2CppRig2021.dll", 1u)) {
        std::fprintf(stderr, "Direct2018To2023 suite failed: %d\n", rc);
        if (runtimeDll) FreeLibrary(runtimeDll);
        return rc;
    }
    if (const int rc = RunAbiSuite(abi, L"MockIl2CppRig6000.dll", 2u)) {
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
    std::printf("Il2CppCameraRigAbi dynamic-DLL contract tests passed (Direct 2018-2023 + Unity 6000 _Injected)\n");
#else
    std::printf("Il2CppCameraRigAbi 1000-frame 0-alloc probe passed (Direct 2018-2023 + Unity 6000 _Injected)\n");
#endif
    return 0;
}
