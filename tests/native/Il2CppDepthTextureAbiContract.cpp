#include "../../src/Il2CppDepthTextureAbi.h"

#include <atomic>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <new>
#include <thread>

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <Windows.h>

#ifdef UGEVR_STATIC_ZERO_ALLOC_PROBE
namespace {
std::atomic<bool> g_countAllocs{false};
std::atomic<size_t> g_allocCount{0u};
} // namespace

void* operator new(std::size_t size) {
    if (g_countAllocs.load(std::memory_order_relaxed)) {
        g_allocCount.fetch_add(1u, std::memory_order_relaxed);
    }
    void* p = std::malloc(size == 0 ? 1u : size);
    if (!p) throw std::bad_alloc();
    return p;
}
void* operator new(std::size_t size, const std::nothrow_t&) noexcept {
    if (g_countAllocs.load(std::memory_order_relaxed)) {
        g_allocCount.fetch_add(1u, std::memory_order_relaxed);
    }
    return std::malloc(size == 0 ? 1u : size);
}
void operator delete(void* p) noexcept { std::free(p); }
void operator delete(void* p, std::size_t) noexcept { std::free(p); }
void operator delete(void* p, const std::nothrow_t&) noexcept { std::free(p); }
#endif

namespace {

constexpr uint32_t kStripAll = 1u << 0;
constexpr uint32_t kRejectRestoreWriteOnly = 1u << 3;
constexpr uint32_t kFaultOnGetGlobalTexture = 1u << 5;

void Require(bool cond, const char* msg) {
    if (!cond) {
        std::fprintf(stderr, "ASSERT FAILED: %s\n", msg);
        std::exit(1);
    }
}

struct AbiFunctions {
    uint32_t (__cdecl* GetAbiVersion)() = nullptr;
    int32_t (__cdecl* Initialize)(const UgevrIl2CppDepthInitParams*) = nullptr;
    int32_t (__cdecl* Shutdown)() = nullptr;
    int32_t (__cdecl* ReadDiagnostics)(UgevrIl2CppDepthDiagnosticsC*) = nullptr;
    int32_t (__cdecl* ReadDepthTextureMode)(void*, uint32_t*) = nullptr;
    int32_t (__cdecl* ConfigureDepthTextureMode)(void*, uint32_t, uint8_t) = nullptr;
    int32_t (__cdecl* RestoreCamera)(void*) = nullptr;
    int32_t (__cdecl* RestoreAll)(UgevrIl2CppDepthRestoreSummaryC*) = nullptr;
    int32_t (__cdecl* QueryGlobalTextures)(UgevrIl2CppDepthGlobalSnapshotC*) = nullptr;
};

#ifndef UGEVR_STATIC_ZERO_ALLOC_PROBE
void LoadAbi(HMODULE dll, AbiFunctions& fn) {
    fn.GetAbiVersion = reinterpret_cast<decltype(fn.GetAbiVersion)>(GetProcAddress(dll, "UgevrIl2CppDepth_GetAbiVersion"));
    fn.Initialize = reinterpret_cast<decltype(fn.Initialize)>(GetProcAddress(dll, "UgevrIl2CppDepth_Initialize"));
    fn.Shutdown = reinterpret_cast<decltype(fn.Shutdown)>(GetProcAddress(dll, "UgevrIl2CppDepth_Shutdown"));
    fn.ReadDiagnostics = reinterpret_cast<decltype(fn.ReadDiagnostics)>(GetProcAddress(dll, "UgevrIl2CppDepth_ReadDiagnostics"));
    fn.ReadDepthTextureMode = reinterpret_cast<decltype(fn.ReadDepthTextureMode)>(GetProcAddress(dll, "UgevrIl2CppDepth_ReadDepthTextureMode"));
    fn.ConfigureDepthTextureMode = reinterpret_cast<decltype(fn.ConfigureDepthTextureMode)>(GetProcAddress(dll, "UgevrIl2CppDepth_ConfigureDepthTextureMode"));
    fn.RestoreCamera = reinterpret_cast<decltype(fn.RestoreCamera)>(GetProcAddress(dll, "UgevrIl2CppDepth_RestoreCamera"));
    fn.RestoreAll = reinterpret_cast<decltype(fn.RestoreAll)>(GetProcAddress(dll, "UgevrIl2CppDepth_RestoreAll"));
    fn.QueryGlobalTextures = reinterpret_cast<decltype(fn.QueryGlobalTextures)>(GetProcAddress(dll, "UgevrIl2CppDepth_QueryGlobalTextures"));
    Require(fn.GetAbiVersion && fn.Initialize && fn.Shutdown && fn.ReadDiagnostics &&
            fn.ReadDepthTextureMode && fn.ConfigureDepthTextureMode && fn.RestoreCamera &&
            fn.RestoreAll && fn.QueryGlobalTextures,
        "Missing expected UgevrIl2CppDepth_* export");
}
#else
void BindStaticAbi(AbiFunctions& fn) {
    fn.GetAbiVersion = &UgevrIl2CppDepth_GetAbiVersion;
    fn.Initialize = &UgevrIl2CppDepth_Initialize;
    fn.Shutdown = &UgevrIl2CppDepth_Shutdown;
    fn.ReadDiagnostics = &UgevrIl2CppDepth_ReadDiagnostics;
    fn.ReadDepthTextureMode = &UgevrIl2CppDepth_ReadDepthTextureMode;
    fn.ConfigureDepthTextureMode = &UgevrIl2CppDepth_ConfigureDepthTextureMode;
    fn.RestoreCamera = &UgevrIl2CppDepth_RestoreCamera;
    fn.RestoreAll = &UgevrIl2CppDepth_RestoreAll;
    fn.QueryGlobalTextures = &UgevrIl2CppDepth_QueryGlobalTextures;
}
#endif

struct MockControls {
    HMODULE mod = nullptr;
    void (*ResetState)(uint32_t) = nullptr;
    void (*SetFlags)(uint32_t) = nullptr;
    void (*SetReentrancyHook)(void(__cdecl*)()) = nullptr;
    void* (*GetMainCamera)() = nullptr;
    void* (*GetOverlayCamera)() = nullptr;
    void (*ReplaceMainCameraNativePtr)() = nullptr;
    uint32_t (*GetReplacementSetterCalls)() = nullptr;
    uint32_t (*ActiveGcHandles)() = nullptr;
    uint32_t (*FreeGcHandleCalls)() = nullptr;
    void* (*MarshalNativeToManaged)(void*, void*) = nullptr;

    void Load(const wchar_t* path) {
        mod = LoadLibraryW(path);
        Require(mod != nullptr, "LoadLibraryW mock depth DLL failed");
        ResetState = reinterpret_cast<decltype(ResetState)>(GetProcAddress(mod, "MockResetState"));
        SetFlags = reinterpret_cast<decltype(SetFlags)>(GetProcAddress(mod, "MockSetFlags"));
        SetReentrancyHook = reinterpret_cast<decltype(SetReentrancyHook)>(GetProcAddress(mod, "MockSetReentrancyHook"));
        GetMainCamera = reinterpret_cast<decltype(GetMainCamera)>(GetProcAddress(mod, "MockGetMainCamera"));
        GetOverlayCamera = reinterpret_cast<decltype(GetOverlayCamera)>(GetProcAddress(mod, "MockGetOverlayCamera"));
        ReplaceMainCameraNativePtr = reinterpret_cast<decltype(ReplaceMainCameraNativePtr)>(GetProcAddress(mod, "MockReplaceMainCameraNativePtr"));
        GetReplacementSetterCalls = reinterpret_cast<decltype(GetReplacementSetterCalls)>(GetProcAddress(mod, "MockGetReplacementSetterCalls"));
        ActiveGcHandles = reinterpret_cast<decltype(ActiveGcHandles)>(GetProcAddress(mod, "MockActiveGcHandles"));
        FreeGcHandleCalls = reinterpret_cast<decltype(FreeGcHandleCalls)>(GetProcAddress(mod, "MockFreeGcHandleCalls"));
        MarshalNativeToManaged = reinterpret_cast<decltype(MarshalNativeToManaged)>(GetProcAddress(mod, "MockMarshalNativeToManaged"));
        Require(ResetState && SetFlags && SetReentrancyHook && GetMainCamera && GetOverlayCamera &&
                ReplaceMainCameraNativePtr && GetReplacementSetterCalls && ActiveGcHandles &&
                FreeGcHandleCalls && MarshalNativeToManaged,
            "Missing mock control export");
    }

    ~MockControls() {
        if (mod) FreeLibrary(mod);
    }
};

AbiFunctions g_reenterAbi{};
bool g_reenterFired = false;
bool g_reenterSawBusyDiag = false;
bool g_reenterSawBusyShutdown = false;
bool g_reenterSawBusyQuery = false;
bool g_reenterSawBusyRestore = false;

void __cdecl ReentrancyHook() {
    g_reenterFired = true;
    UgevrIl2CppDepthDiagnosticsC diag{};
    diag.structSize = sizeof(diag);
    diag.abiVersion = UGEVR_IL2CPP_DEPTH_TEXTURE_ABI_VERSION;
    g_reenterSawBusyDiag = (g_reenterAbi.ReadDiagnostics(&diag) == UgevrIl2CppDepth_Busy);
    g_reenterSawBusyShutdown = (g_reenterAbi.Shutdown() == UgevrIl2CppDepth_Busy);

    UgevrIl2CppDepthGlobalSnapshotC snap{};
    snap.structSize = sizeof(snap);
    snap.abiVersion = UGEVR_IL2CPP_DEPTH_TEXTURE_ABI_VERSION;
    g_reenterSawBusyQuery = (g_reenterAbi.QueryGlobalTextures(&snap) == UgevrIl2CppDepth_Busy);

    UgevrIl2CppDepthRestoreSummaryC sum{};
    sum.structSize = sizeof(sum);
    sum.abiVersion = UGEVR_IL2CPP_DEPTH_TEXTURE_ABI_VERSION;
    g_reenterSawBusyRestore = (g_reenterAbi.RestoreAll(&sum) == UgevrIl2CppDepth_Busy);
}

void RunSuite(const AbiFunctions& abi, const wchar_t* mockDllPath, bool isUnity6000) {
    MockControls mock;
    mock.Load(mockDllPath);

    Require(abi.GetAbiVersion() == UGEVR_IL2CPP_DEPTH_TEXTURE_ABI_VERSION, "ABI version mismatch");

    // 1. ABI/size mismatch + dirty-buffer zero-on-error before Initialize.
    mock.ResetState(0u);
    {
        UgevrIl2CppDepthInitParams p{};
        p.structSize = sizeof(p);
        p.abiVersion = 99u;
        p.gameAssemblyModule = mock.mod;
        Require(abi.Initialize(&p) == UgevrIl2CppDepth_AbiVersionMismatch, "Expected AbiVersionMismatch");

        p.abiVersion = UGEVR_IL2CPP_DEPTH_TEXTURE_ABI_VERSION;
        p.structSize = 16u;
        Require(abi.Initialize(&p) == UgevrIl2CppDepth_StructSizeMismatch, "Expected StructSizeMismatch");

        p.structSize = sizeof(p);
        p.abiOverride = 9u;
        Require(abi.Initialize(&p) == UgevrIl2CppDepth_InvalidValue, "Expected InvalidValue on bad abiOverride");

        // Dirty buffer zero-on-error when not initialized.
        UgevrIl2CppDepthGlobalSnapshotC dirtySnap{};
        std::memset(&dirtySnap, 0xAA, sizeof(dirtySnap));
        dirtySnap.structSize = sizeof(dirtySnap);
        dirtySnap.abiVersion = UGEVR_IL2CPP_DEPTH_TEXTURE_ABI_VERSION;
        Require(abi.QueryGlobalTextures(&dirtySnap) == UgevrIl2CppDepth_NotInitialized, "Expected NotInitialized");
        Require(dirtySnap.depthPropertyId == 0 && dirtySnap.depthTexture.available == 0u &&
                dirtySnap.depthTexture.nativeGpuTexturePtr == nullptr,
            "Dirty snapshot buffer must be zeroed on error");

        uint32_t dirtyMode = 0xDEADBEEFu;
        Require(abi.ReadDepthTextureMode(mock.GetMainCamera(), &dirtyMode) == UgevrIl2CppDepth_NotInitialized &&
                dirtyMode == 0u,
            "Dirty mode output must be zeroed on error");
    }

    // 2. Full lifecycle: Initialize, Configure/Read, QueryGlobalTextures, WrongThread + concurrent ReadDiagnostics,
    //    Reentrancy Busy, Rejected-restore retryable Shutdown, Dirty-buffer zero-on-fault.
    mock.ResetState(0u);
    {
        UgevrIl2CppDepthInitParams p{};
        p.structSize = sizeof(p);
        p.abiVersion = UGEVR_IL2CPP_DEPTH_TEXTURE_ABI_VERSION;
        p.gameAssemblyModule = mock.mod;
        p.abiOverride = 0u;
        p.marshalObject = isUnity6000 ? reinterpret_cast<void*>(mock.MarshalNativeToManaged) : nullptr;
        Require(abi.Initialize(&p) == UgevrIl2CppDepth_Ok, "Initialize failed");
        Require(abi.Initialize(&p) == UgevrIl2CppDepth_AlreadyInitialized, "Expected AlreadyInitialized");

        void* mainCam = mock.GetMainCamera();
        void* overlayCam = mock.GetOverlayCamera();

        Require(abi.ConfigureDepthTextureMode(mainCam, 5u, 0u) == UgevrIl2CppDepth_Ok, "Configure mainCam failed");
        Require(abi.ConfigureDepthTextureMode(overlayCam, 4u, 0u) == UgevrIl2CppDepth_Ok, "Configure overlayCam failed");

        uint32_t mode = 0u;
        Require(abi.ReadDepthTextureMode(mainCam, &mode) == UgevrIl2CppDepth_Ok && mode == 5u, "Read mainCam mode mismatch");
        Require(abi.ReadDepthTextureMode(overlayCam, &mode) == UgevrIl2CppDepth_Ok && mode == 5u, "Read overlayCam mode mismatch");

        UgevrIl2CppDepthGlobalSnapshotC snap{};
        snap.structSize = sizeof(snap);
        snap.abiVersion = UGEVR_IL2CPP_DEPTH_TEXTURE_ABI_VERSION;
        Require(abi.QueryGlobalTextures(&snap) == UgevrIl2CppDepth_Ok, "QueryGlobalTextures failed");
        Require(snap.depthPropertyId == 401 && snap.motionVectorsPropertyId == 402 &&
                snap.depthTexture.available == 1u &&
                snap.depthTexture.nativeGpuTexturePtr == reinterpret_cast<void*>(0xDEADBEEF0001ull) &&
                snap.motionVectorsTexture.available == 1u &&
                snap.motionVectorsTexture.nativeGpuTexturePtr == reinterpret_cast<void*>(0xDEADBEEF0002ull),
            "Global depth/motion snapshot mismatch");

        // Dirty-buffer zero-on-fault during QueryGlobalTextures.
        mock.SetFlags(kFaultOnGetGlobalTexture);
        std::memset(&snap, 0xCC, sizeof(snap));
        snap.structSize = sizeof(snap);
        snap.abiVersion = UGEVR_IL2CPP_DEPTH_TEXTURE_ABI_VERSION;
        Require(abi.QueryGlobalTextures(&snap) == UgevrIl2CppDepth_ReadFault &&
                snap.depthPropertyId == 0 && snap.depthTexture.available == 0u &&
                snap.depthTexture.nativeGpuTexturePtr == nullptr,
            "Fault must zero dirty snapshot buffer");
        mock.SetFlags(0u);

        // Wrong-thread refusal + concurrent ReadDiagnostics.
        int32_t wtRead = UgevrIl2CppDepth_Ok;
        int32_t wtCfg = UgevrIl2CppDepth_Ok;
        int32_t wtQuery = UgevrIl2CppDepth_Ok;
        int32_t wtShut = UgevrIl2CppDepth_Ok;
        int32_t bgDiagSt = UgevrIl2CppDepth_Busy;
        UgevrIl2CppDepthDiagnosticsC bgDiag{};
        bgDiag.structSize = sizeof(bgDiag);
        bgDiag.abiVersion = UGEVR_IL2CPP_DEPTH_TEXTURE_ABI_VERSION;
        std::thread bg([&]() {
            uint32_t m = 0u;
            UgevrIl2CppDepthGlobalSnapshotC s{};
            s.structSize = sizeof(s);
            s.abiVersion = UGEVR_IL2CPP_DEPTH_TEXTURE_ABI_VERSION;
            wtRead = abi.ReadDepthTextureMode(mainCam, &m);
            wtCfg = abi.ConfigureDepthTextureMode(mainCam, 1u, 0u);
            wtQuery = abi.QueryGlobalTextures(&s);
            wtShut = abi.Shutdown();
            bgDiagSt = abi.ReadDiagnostics(&bgDiag);
        });
        bg.join();
        Require(wtRead == UgevrIl2CppDepth_WrongThread &&
                wtCfg == UgevrIl2CppDepth_WrongThread &&
                wtQuery == UgevrIl2CppDepth_WrongThread &&
                wtShut == UgevrIl2CppDepth_WrongThread,
            "Wrong-thread refusal failed");
        Require(bgDiagSt == UgevrIl2CppDepth_Ok && bgDiag.initialized == 1u &&
                bgDiag.trackedCameraCount == 2u && bgDiag.abiMode == (isUnity6000 ? 2u : 1u),
            "Concurrent ReadDiagnostics mismatch");

        // Same-thread reentrancy Busy guard on both exclusive & shared exports.
        g_reenterAbi = abi;
        g_reenterFired = false;
        g_reenterSawBusyDiag = false;
        g_reenterSawBusyShutdown = false;
        g_reenterSawBusyQuery = false;
        g_reenterSawBusyRestore = false;
        mock.SetReentrancyHook(&ReentrancyHook);
        Require(abi.ReadDepthTextureMode(mainCam, &mode) == UgevrIl2CppDepth_Ok, "Read with reentrancy hook failed");
        mock.SetReentrancyHook(nullptr);
        Require(g_reenterFired && g_reenterSawBusyDiag && g_reenterSawBusyShutdown &&
                g_reenterSawBusyQuery && g_reenterSawBusyRestore,
            "Same-thread reentrancy Busy checks failed");

#ifdef UGEVR_STATIC_ZERO_ALLOC_PROBE
        // 1,000-frame live operator new 0-alloc probe across Read + Configure + QueryGlobalTextures + ReadDiagnostics.
        g_allocCount.store(0u, std::memory_order_relaxed);
        g_countAllocs.store(true, std::memory_order_seq_cst);
        for (int i = 0; i < 1000; ++i) {
            uint32_t m = 0u;
            UgevrIl2CppDepthGlobalSnapshotC s{};
            s.structSize = sizeof(s);
            s.abiVersion = UGEVR_IL2CPP_DEPTH_TEXTURE_ABI_VERSION;
            UgevrIl2CppDepthDiagnosticsC d{};
            d.structSize = sizeof(d);
            d.abiVersion = UGEVR_IL2CPP_DEPTH_TEXTURE_ABI_VERSION;
            Require(abi.ReadDepthTextureMode(mainCam, &m) == UgevrIl2CppDepth_Ok, "1000-frame Read failed");
            Require(abi.ConfigureDepthTextureMode(mainCam, 5u, 0u) == UgevrIl2CppDepth_Ok, "1000-frame Configure failed");
            Require(abi.QueryGlobalTextures(&s) == UgevrIl2CppDepth_Ok &&
                    s.depthTexture.available == 1u && s.motionVectorsTexture.available == 1u,
                "1000-frame QueryGlobalTextures failed");
            Require(abi.ReadDiagnostics(&d) == UgevrIl2CppDepth_Ok && d.initialized == 1u,
                "1000-frame ReadDiagnostics failed");
        }
        g_countAllocs.store(false, std::memory_order_seq_cst);
        Require(g_allocCount.load(std::memory_order_relaxed) == 0u,
            "Steady-state C-ABI calls performed heap allocations!");
#endif

        // Rejected-restore retryable quiescing Shutdown!
        mock.SetFlags(kRejectRestoreWriteOnly);
        Require(abi.Shutdown() == UgevrIl2CppDepth_WriteVerificationFailed,
            "Shutdown must fail closed on rejected restore");

        // While shuttingDown, Configure & Query must return ShuttingDown while Read/Restore/Shutdown stay callable.
        Require(abi.ConfigureDepthTextureMode(mainCam, 1u, 0u) == UgevrIl2CppDepth_ShuttingDown,
            "Configure must reject with ShuttingDown during quiesce");
        Require(abi.QueryGlobalTextures(&snap) == UgevrIl2CppDepth_ShuttingDown,
            "QueryGlobalTextures must reject with ShuttingDown during quiesce");
        UgevrIl2CppDepthDiagnosticsC quiesceDiag{};
        quiesceDiag.structSize = sizeof(quiesceDiag);
        quiesceDiag.abiVersion = UGEVR_IL2CPP_DEPTH_TEXTURE_ABI_VERSION;
        Require(abi.ReadDiagnostics(&quiesceDiag) == UgevrIl2CppDepth_Ok &&
                quiesceDiag.shuttingDown == 1u && quiesceDiag.trackedCameraCount == 1u,
            "Quiesce diagnostics mismatch (overlayCam restored, mainCam retained)");
        Require(mock.ActiveGcHandles() == 1u, "Retained camera GC handle must remain alive for retry");

        // Unblock restore and retry Shutdown() -> completes cleanly!
        mock.SetFlags(0u);
        Require(abi.Shutdown() == UgevrIl2CppDepth_Ok && mock.ActiveGcHandles() == 0u,
            "Retry Shutdown failed");
        Require(abi.Shutdown() == UgevrIl2CppDepth_Ok, "Idempotent Shutdown failed");
    }

    // 3. Stripped icalls fail-closed.
    mock.ResetState(kStripAll);
    {
        UgevrIl2CppDepthInitParams p{};
        p.structSize = sizeof(p);
        p.abiVersion = UGEVR_IL2CPP_DEPTH_TEXTURE_ABI_VERSION;
        p.gameAssemblyModule = mock.mod;
        Require(abi.Initialize(&p) == UgevrIl2CppDepth_MissingCapabilities, "Stripped icalls must fail closed");
    }
}

#ifndef UGEVR_STATIC_ZERO_ALLOC_PROBE
void TestOffThreadDllUnloadCustody(const wchar_t* abiDllPath, const wchar_t* mockDllPath) {
    MockControls mock;
    mock.Load(mockDllPath);
    mock.ResetState(0u);

    HMODULE dll = LoadLibraryW(abiDllPath);
    Require(dll != nullptr, "LoadLibraryW UgevrIl2CppDepthTexture.dll failed");
    AbiFunctions abi{};
    LoadAbi(dll, abi);

    UgevrIl2CppDepthInitParams p{};
    p.structSize = sizeof(p);
    p.abiVersion = UGEVR_IL2CPP_DEPTH_TEXTURE_ABI_VERSION;
    p.gameAssemblyModule = mock.mod;
    Require(abi.Initialize(&p) == UgevrIl2CppDepth_Ok, "Off-thread unload test init failed");
    Require(abi.ConfigureDepthTextureMode(mock.GetMainCamera(), 1u, 0u) == UgevrIl2CppDepth_Ok,
        "Off-thread unload test configure failed");
    Require(mock.ActiveGcHandles() == 1u, "Expected 1 GC handle before off-thread FreeLibrary");

    const uint32_t freesBefore = mock.FreeGcHandleCalls();
    std::thread bg([dll]() {
        FreeLibrary(dll);
    });
    bg.join();
    Require(mock.FreeGcHandleCalls() == freesBefore,
        "Off-thread FreeLibrary MUST NOT call il2cpp_gchandle_free!");
}
#endif

} // namespace

int wmain(int argc, wchar_t** argv) {
#ifdef UGEVR_STATIC_ZERO_ALLOC_PROBE
    if (argc < 3) {
        std::fprintf(stderr, "Usage: Il2CppDepthTextureAbiZeroAlloc.exe <mock2021.dll> <mock6000.dll>\n");
        return 2;
    }
    AbiFunctions abi{};
    BindStaticAbi(abi);
    RunSuite(abi, argv[1], false);
    RunSuite(abi, argv[2], true);
    std::printf("Il2CppDepthTextureAbi 1000-frame 0-alloc probe passed (Direct 2018-2023 + Unity 6000 _Injected)\n");
#else
    if (argc < 4) {
        std::fprintf(stderr, "Usage: Il2CppDepthTextureAbiContract.exe <UgevrIl2CppDepthTexture.dll> <mock2021.dll> <mock6000.dll>\n");
        return 2;
    }
    {
        HMODULE dll = LoadLibraryW(argv[1]);
        Require(dll != nullptr, "LoadLibraryW UgevrIl2CppDepthTexture.dll failed");
        AbiFunctions abi{};
        LoadAbi(dll, abi);
        RunSuite(abi, argv[2], false);
        RunSuite(abi, argv[3], true);
        FreeLibrary(dll);
    }
    TestOffThreadDllUnloadCustody(argv[1], argv[2]);
    std::printf("Il2CppDepthTextureAbi dynamic-DLL contract tests passed (Direct 2018-2023 + Unity 6000 _Injected)\n");
#endif
    return 0;
}
