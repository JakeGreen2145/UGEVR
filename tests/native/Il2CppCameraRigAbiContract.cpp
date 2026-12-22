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

#include <atomic>
#include <cmath>
#include <cstdio>
#include <cstdlib>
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
constexpr uint32_t kRejectRestoreWrite = 1u << 2;

struct AbiExports {
    uint32_t (__cdecl* getAbiVersion)() = nullptr;
    int32_t (__cdecl* initialize)(const UgevrIl2CppRigInitParams*) = nullptr;
    int32_t (__cdecl* shutdown)() = nullptr;
    int32_t (__cdecl* readDiagnostics)(UgevrIl2CppRigDiagnosticsC*) = nullptr;
    int32_t (__cdecl* readWorldPose)(void*, UgevrIl2CppRigPoseC*) = nullptr;
    int32_t (__cdecl* readLocalPose)(void*, UgevrIl2CppRigPoseC*) = nullptr;
    int32_t (__cdecl* writeWorldPose)(void*, const UgevrIl2CppRigPoseC*) = nullptr;
    int32_t (__cdecl* writeLocalPose)(void*, const UgevrIl2CppRigPoseC*) = nullptr;
    int32_t (__cdecl* restoreMount)(void*) = nullptr;
    int32_t (__cdecl* restoreAll)(UgevrIl2CppRigRestoreSummaryC*) = nullptr;
};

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

bool LoadAbiExports(HMODULE dll, AbiExports& out) {
#ifdef UGEVR_STATIC_ZERO_ALLOC_PROBE
    (void)dll;
    out.getAbiVersion = &UgevrIl2CppRig_GetAbiVersion;
    out.initialize = &UgevrIl2CppRig_Initialize;
    out.shutdown = &UgevrIl2CppRig_Shutdown;
    out.readDiagnostics = &UgevrIl2CppRig_ReadDiagnostics;
    out.readWorldPose = &UgevrIl2CppRig_ReadWorldPose;
    out.readLocalPose = &UgevrIl2CppRig_ReadLocalPose;
    out.writeWorldPose = &UgevrIl2CppRig_WriteWorldPose;
    out.writeLocalPose = &UgevrIl2CppRig_WriteLocalPose;
    out.restoreMount = &UgevrIl2CppRig_RestoreMount;
    out.restoreAll = &UgevrIl2CppRig_RestoreAll;
    return true;
#else
    auto load = [dll](const char* name) -> void* {
        return reinterpret_cast<void*>(GetProcAddress(dll, name));
    };
    out.getAbiVersion = reinterpret_cast<decltype(out.getAbiVersion)>(load("UgevrIl2CppRig_GetAbiVersion"));
    out.initialize = reinterpret_cast<decltype(out.initialize)>(load("UgevrIl2CppRig_Initialize"));
    out.shutdown = reinterpret_cast<decltype(out.shutdown)>(load("UgevrIl2CppRig_Shutdown"));
    out.readDiagnostics = reinterpret_cast<decltype(out.readDiagnostics)>(load("UgevrIl2CppRig_ReadDiagnostics"));
    out.readWorldPose = reinterpret_cast<decltype(out.readWorldPose)>(load("UgevrIl2CppRig_ReadWorldPose"));
    out.readLocalPose = reinterpret_cast<decltype(out.readLocalPose)>(load("UgevrIl2CppRig_ReadLocalPose"));
    out.writeWorldPose = reinterpret_cast<decltype(out.writeWorldPose)>(load("UgevrIl2CppRig_WriteWorldPose"));
    out.writeLocalPose = reinterpret_cast<decltype(out.writeLocalPose)>(load("UgevrIl2CppRig_WriteLocalPose"));
    out.restoreMount = reinterpret_cast<decltype(out.restoreMount)>(load("UgevrIl2CppRig_RestoreMount"));
    out.restoreAll = reinterpret_cast<decltype(out.restoreAll)>(load("UgevrIl2CppRig_RestoreAll"));
    return out.getAbiVersion && out.initialize && out.shutdown && out.readDiagnostics &&
           out.readWorldPose && out.readLocalPose && out.writeWorldPose && out.writeLocalPose &&
           out.restoreMount && out.restoreAll;
#endif
}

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
    g_reenterDiagBusy = (g_reenterAbi->readDiagnostics(&diag) == UgevrIl2CppRig_Busy);
    g_reenterShutdownBusy = (g_reenterAbi->shutdown() == UgevrIl2CppRig_Busy);
    g_reenterReadLocalBusy = (g_reenterAbi->readLocalPose(g_reenterMount, &p) == UgevrIl2CppRig_Busy);
    g_reenterRestoreAllBusy = (g_reenterAbi->restoreAll(nullptr) == UgevrIl2CppRig_Busy);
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
    if (abi.getAbiVersion() != UGEVR_IL2CPP_CAMERA_RIG_ABI_VERSION) { rc = 12; goto cleanup; }
    {
        UgevrIl2CppRigInitParams badVer{sizeof(UgevrIl2CppRigInitParams), 99u, mockMod, 0u, 0u};
        if (abi.initialize(&badVer) != UgevrIl2CppRig_AbiVersionMismatch) { rc = 13; goto cleanup; }

        UgevrIl2CppRigInitParams badSz{12u, UGEVR_IL2CPP_CAMERA_RIG_ABI_VERSION, mockMod, 0u, 0u};
        if (abi.initialize(&badSz) != UgevrIl2CppRig_StructSizeMismatch) { rc = 14; goto cleanup; }

        UgevrIl2CppRigInitParams badMode{sizeof(UgevrIl2CppRigInitParams), UGEVR_IL2CPP_CAMERA_RIG_ABI_VERSION, mockMod, 9u, 0u};
        if (abi.initialize(&badMode) != UgevrIl2CppRig_InvalidValue) { rc = 15; goto cleanup; }
    }

    // 2. Clean Initialize + Diagnostics
    {
        UgevrIl2CppRigInitParams p{sizeof(p), UGEVR_IL2CPP_CAMERA_RIG_ABI_VERSION, mockMod, 0u, 0u};
        if (abi.initialize(&p) != UgevrIl2CppRig_Ok) { rc = 16; goto cleanup; }
        if (abi.initialize(&p) != UgevrIl2CppRig_AlreadyInitialized) { rc = 17; goto cleanup; }

        UgevrIl2CppRigDiagnosticsC diag{sizeof(diag), UGEVR_IL2CPP_CAMERA_RIG_ABI_VERSION};
        if (abi.readDiagnostics(&diag) != UgevrIl2CppRig_Ok ||
            diag.initialized != 1u || diag.abiMode != expectedAbiMode ||
            diag.supportsReversibleWorldWrite != 1u || diag.supportsReversibleLocalWrite != 1u) {
            rc = 18; goto cleanup;
        }
    }

    // 3. World + Local pose read/write + single-mount RestoreMount
    {
        UgevrIl2CppRigPoseC cur{};
        if (abi.readWorldPose(mock.getRigRoot(), &cur) != UgevrIl2CppRig_Ok || !Near(cur.posX, 1.0f)) { rc = 20; goto cleanup; }
        if (abi.writeWorldPose(mock.getRigRoot(), &vrRoot) != UgevrIl2CppRig_Ok ||
            abi.writeLocalPose(mock.getLeftHand(), &vrLeft) != UgevrIl2CppRig_Ok) {
            rc = 21; goto cleanup;
        }
        if (abi.readWorldPose(mock.getRigRoot(), &cur) != UgevrIl2CppRig_Ok || !Near(cur.posX, 2.0f)) { rc = 22; goto cleanup; }
        if (abi.restoreMount(mock.getLeftHand()) != UgevrIl2CppRig_Ok) { rc = 23; goto cleanup; }
        if (abi.readLocalPose(mock.getLeftHand(), &cur) != UgevrIl2CppRig_Ok || !Near(cur.posX, -0.3f)) { rc = 24; goto cleanup; }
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
        const int32_t st = abi.readWorldPose(mock.getRigRoot(), &p);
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
            if (abi.readWorldPose(mock.getRigRoot(), &p) != UgevrIl2CppRig_WrongThread) { wtRc = 1; return; }
            if (abi.readLocalPose(mock.getLeftHand(), &p) != UgevrIl2CppRig_WrongThread) { wtRc = 2; return; }
            if (abi.writeWorldPose(mock.getRigRoot(), &vrRoot) != UgevrIl2CppRig_WrongThread) { wtRc = 3; return; }
            if (abi.writeLocalPose(mock.getLeftHand(), &vrLeft) != UgevrIl2CppRig_WrongThread) { wtRc = 4; return; }
            if (abi.restoreMount(mock.getRigRoot()) != UgevrIl2CppRig_WrongThread) { wtRc = 5; return; }
            if (abi.restoreAll(&sum) != UgevrIl2CppRig_WrongThread) { wtRc = 6; return; }
            if (abi.shutdown() != UgevrIl2CppRig_WrongThread) { wtRc = 7; return; }
            if (abi.readDiagnostics(&diag) != UgevrIl2CppRig_Ok || diag.initialized != 1u) { wtRc = 8; return; }
        });
        worker.join();
        if (wtRc.load() != 0) { rc = 35; goto cleanup; }
    }

    // 6. 1,000-frame steady-state 0-alloc probe through C-ABI surface
    {
#ifdef UGEVR_STATIC_ZERO_ALLOC_PROBE
        g_allocationCount.store(0u, std::memory_order_relaxed);
        g_trackAllocations.store(true, std::memory_order_release);
        int* probe = new int(23);
        delete probe;
        g_trackAllocations.store(false, std::memory_order_release);
        if (g_allocationCount.load(std::memory_order_acquire) == 0u) { rc = 40; goto cleanup; }
        g_allocationCount.store(0u, std::memory_order_relaxed);
        g_trackAllocations.store(true, std::memory_order_release);
#endif
        for (int f = 0; f < 1000; ++f) {
            UgevrIl2CppRigPoseC cur{};
            UgevrIl2CppRigDiagnosticsC diag{sizeof(diag), UGEVR_IL2CPP_CAMERA_RIG_ABI_VERSION};
            UgevrIl2CppRigPoseC nextRoot{2.0f + static_cast<float>(f % 5) * 0.01f, 1.85f, 3.0f, 0.0f, invSqrt2, 0.0f, invSqrt2};
            if (abi.readWorldPose(mock.getRigRoot(), &cur) != UgevrIl2CppRig_Ok ||
                abi.writeWorldPose(mock.getRigRoot(), &nextRoot) != UgevrIl2CppRig_Ok ||
                abi.readDiagnostics(&diag) != UgevrIl2CppRig_Ok) {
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
    }

    // 7. Failed-restore quiescing Shutdown() retry
    {
        mock.setFlags(kRejectRestoreWrite);
        if (abi.shutdown() != UgevrIl2CppRig_WriteVerificationFailed) { rc = 50; goto cleanup; }

        UgevrIl2CppRigDiagnosticsC diag{sizeof(diag), UGEVR_IL2CPP_CAMERA_RIG_ABI_VERSION};
        if (abi.readDiagnostics(&diag) != UgevrIl2CppRig_Ok ||
            diag.initialized != 1u || diag.shuttingDown != 1u || diag.trackedMountCount != 1u) {
            rc = 51; goto cleanup;
        }
        if (abi.writeWorldPose(mock.getRigRoot(), &vrRoot) != UgevrIl2CppRig_ShuttingDown ||
            abi.writeLocalPose(mock.getLeftHand(), &vrLeft) != UgevrIl2CppRig_ShuttingDown) {
            rc = 52; goto cleanup;
        }

        mock.setFlags(0u);
        if (abi.shutdown() != UgevrIl2CppRig_Ok) { rc = 53; goto cleanup; }
        if (mock.activeGcHandles() != 0u) { rc = 54; goto cleanup; }
        if (abi.readDiagnostics(&diag) != UgevrIl2CppRig_Ok || diag.initialized != 0u) { rc = 55; goto cleanup; }
    }

    // 8. Stripped icalls fail-closed
    {
        mock.resetState(kStripAll);
        UgevrIl2CppRigInitParams p{sizeof(p), UGEVR_IL2CPP_CAMERA_RIG_ABI_VERSION, mockMod, 0u, 0u};
        if (abi.initialize(&p) != UgevrIl2CppRig_MissingCapabilities) { rc = 60; goto cleanup; }
    }

cleanup:
    (void)abi.shutdown();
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
    if (abi.initialize(&p) != UgevrIl2CppRig_Ok) return 72;

    UgevrIl2CppRigPoseC vrRoot{2.0f, 1.85f, 3.0f, 0.0f, 0.0f, 0.0f, 1.0f};
    if (abi.writeWorldPose(mock.getRigRoot(), &vrRoot) != UgevrIl2CppRig_Ok) return 73;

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
