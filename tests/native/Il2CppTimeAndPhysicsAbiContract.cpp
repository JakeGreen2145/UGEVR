#include "../../src/Il2CppTimeAndPhysicsAbi.h"

#include <atomic>
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <limits>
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
constexpr uint32_t kFaultOnGetDeltaTime = 1u << 4;
constexpr uint32_t kRoundRestoreNearby = 1u << 7;

void Require(bool cond, const char* msg) {
    if (!cond) {
        std::fprintf(stderr, "ASSERT FAILED: %s\n", msg);
        std::exit(1);
    }
}

bool Near(float a, float b, float eps = 1e-4f) {
    return std::fabs(a - b) <= eps;
}

struct AbiFunctions {
    uint32_t (__cdecl* GetAbiVersion)() = nullptr;
    int32_t (__cdecl* Initialize)(const UgevrIl2CppTimeInitParams*) = nullptr;
    int32_t (__cdecl* Shutdown)() = nullptr;
    int32_t (__cdecl* ReadDiagnostics)(UgevrIl2CppTimeDiagnosticsC*) = nullptr;
    int32_t (__cdecl* ReadTelemetry)(UgevrIl2CppTimeTelemetryC*) = nullptr;
    int32_t (__cdecl* ApplyFixedDeltaTime)(float) = nullptr;
    int32_t (__cdecl* ApplyRefreshRateHz)(float) = nullptr;
    int32_t (__cdecl* RestoreFixedDeltaTime)() = nullptr;
};

#ifndef UGEVR_STATIC_ZERO_ALLOC_PROBE
void LoadAbi(HMODULE dll, AbiFunctions& fn) {
    fn.GetAbiVersion = reinterpret_cast<decltype(fn.GetAbiVersion)>(GetProcAddress(dll, "UgevrIl2CppTime_GetAbiVersion"));
    fn.Initialize = reinterpret_cast<decltype(fn.Initialize)>(GetProcAddress(dll, "UgevrIl2CppTime_Initialize"));
    fn.Shutdown = reinterpret_cast<decltype(fn.Shutdown)>(GetProcAddress(dll, "UgevrIl2CppTime_Shutdown"));
    fn.ReadDiagnostics = reinterpret_cast<decltype(fn.ReadDiagnostics)>(GetProcAddress(dll, "UgevrIl2CppTime_ReadDiagnostics"));
    fn.ReadTelemetry = reinterpret_cast<decltype(fn.ReadTelemetry)>(GetProcAddress(dll, "UgevrIl2CppTime_ReadTelemetry"));
    fn.ApplyFixedDeltaTime = reinterpret_cast<decltype(fn.ApplyFixedDeltaTime)>(GetProcAddress(dll, "UgevrIl2CppTime_ApplyFixedDeltaTime"));
    fn.ApplyRefreshRateHz = reinterpret_cast<decltype(fn.ApplyRefreshRateHz)>(GetProcAddress(dll, "UgevrIl2CppTime_ApplyRefreshRateHz"));
    fn.RestoreFixedDeltaTime = reinterpret_cast<decltype(fn.RestoreFixedDeltaTime)>(GetProcAddress(dll, "UgevrIl2CppTime_RestoreFixedDeltaTime"));
    Require(fn.GetAbiVersion && fn.Initialize && fn.Shutdown && fn.ReadDiagnostics &&
            fn.ReadTelemetry && fn.ApplyFixedDeltaTime && fn.ApplyRefreshRateHz &&
            fn.RestoreFixedDeltaTime,
        "Missing expected UgevrIl2CppTime_* export");
}
#else
void BindStaticAbi(AbiFunctions& fn) {
    fn.GetAbiVersion = &UgevrIl2CppTime_GetAbiVersion;
    fn.Initialize = &UgevrIl2CppTime_Initialize;
    fn.Shutdown = &UgevrIl2CppTime_Shutdown;
    fn.ReadDiagnostics = &UgevrIl2CppTime_ReadDiagnostics;
    fn.ReadTelemetry = &UgevrIl2CppTime_ReadTelemetry;
    fn.ApplyFixedDeltaTime = &UgevrIl2CppTime_ApplyFixedDeltaTime;
    fn.ApplyRefreshRateHz = &UgevrIl2CppTime_ApplyRefreshRateHz;
    fn.RestoreFixedDeltaTime = &UgevrIl2CppTime_RestoreFixedDeltaTime;
}
#endif

struct MockControls {
    HMODULE mod = nullptr;
    void (*ResetState)(uint32_t) = nullptr;
    void (*SetFlags)(uint32_t) = nullptr;
    void (*SetReentrancyHook)(void(__cdecl*)()) = nullptr;
    float (*GetFixedDeltaTimeDirect)() = nullptr;
    uint32_t (*GetSetterCalls)() = nullptr;

    void Load(const wchar_t* path) {
        mod = LoadLibraryW(path);
        Require(mod != nullptr, "LoadLibraryW mock time DLL failed");
        ResetState = reinterpret_cast<decltype(ResetState)>(GetProcAddress(mod, "MockResetState"));
        SetFlags = reinterpret_cast<decltype(SetFlags)>(GetProcAddress(mod, "MockSetFlags"));
        SetReentrancyHook = reinterpret_cast<decltype(SetReentrancyHook)>(GetProcAddress(mod, "MockSetReentrancyHook"));
        GetFixedDeltaTimeDirect = reinterpret_cast<decltype(GetFixedDeltaTimeDirect)>(GetProcAddress(mod, "MockGetFixedDeltaTimeDirect"));
        GetSetterCalls = reinterpret_cast<decltype(GetSetterCalls)>(GetProcAddress(mod, "MockGetSetterCalls"));
        Require(ResetState && SetFlags && SetReentrancyHook && GetFixedDeltaTimeDirect && GetSetterCalls,
            "Missing mock time control export");
    }

    ~MockControls() {
        if (mod) FreeLibrary(mod);
    }
};

AbiFunctions g_reenterAbi{};
bool g_reenterFired = false;
bool g_reenterSawBusyDiag = false;
bool g_reenterSawBusyShutdown = false;
bool g_reenterSawBusyTelemetry = false;
bool g_reenterSawBusyApply = false;
bool g_reenterSawBusyRestore = false;

void __cdecl ReentrancyHook() {
    g_reenterFired = true;
    UgevrIl2CppTimeDiagnosticsC diag{};
    std::memset(&diag, 0xCC, sizeof(diag));
    diag.structSize = sizeof(diag);
    diag.abiVersion = UGEVR_IL2CPP_TIME_PHYSICS_ABI_VERSION;
    g_reenterSawBusyDiag = (g_reenterAbi.ReadDiagnostics(&diag) == UgevrIl2CppTime_Busy && diag.initialized == 0u);
    g_reenterSawBusyShutdown = (g_reenterAbi.Shutdown() == UgevrIl2CppTime_Busy);

    UgevrIl2CppTimeTelemetryC tel{};
    std::memset(&tel, 0xCC, sizeof(tel));
    tel.structSize = sizeof(tel);
    tel.abiVersion = UGEVR_IL2CPP_TIME_PHYSICS_ABI_VERSION;
    g_reenterSawBusyTelemetry = (g_reenterAbi.ReadTelemetry(&tel) == UgevrIl2CppTime_Busy && tel.hasDeltaTime == 0u);

    g_reenterSawBusyApply = (g_reenterAbi.ApplyRefreshRateHz(90.0f) == UgevrIl2CppTime_Busy);
    g_reenterSawBusyRestore = (g_reenterAbi.RestoreFixedDeltaTime() == UgevrIl2CppTime_Busy);
}

void RunSuite(const AbiFunctions& abi, const wchar_t* mockDllPath, bool isUnity6000) {
    MockControls mock;
    mock.Load(mockDllPath);

    Require(abi.GetAbiVersion() == UGEVR_IL2CPP_TIME_PHYSICS_ABI_VERSION, "ABI version mismatch");

    // 1. ABI/size mismatch + dirty-buffer zero-on-error before Initialize.
    mock.ResetState(0u);
    {
        UgevrIl2CppTimeInitParams p{};
        p.structSize = sizeof(p);
        p.abiVersion = 99u;
        p.gameAssemblyModule = mock.mod;
        Require(abi.Initialize(&p) == UgevrIl2CppTime_AbiVersionMismatch, "Expected AbiVersionMismatch");

        p.abiVersion = UGEVR_IL2CPP_TIME_PHYSICS_ABI_VERSION;
        p.structSize = 12u;
        Require(abi.Initialize(&p) == UgevrIl2CppTime_StructSizeMismatch, "Expected StructSizeMismatch");

        p.structSize = sizeof(p);
        p.abiOverride = 9u;
        Require(abi.Initialize(&p) == UgevrIl2CppTime_InvalidValue, "Expected InvalidValue on bad abiOverride");

        // Dirty-buffer zero-on-error when uninitialized.
        UgevrIl2CppTimeTelemetryC dirtyTel{};
        std::memset(&dirtyTel, 0xAA, sizeof(dirtyTel));
        dirtyTel.structSize = sizeof(dirtyTel);
        dirtyTel.abiVersion = UGEVR_IL2CPP_TIME_PHYSICS_ABI_VERSION;
        Require(abi.ReadTelemetry(&dirtyTel) == UgevrIl2CppTime_NotInitialized, "Expected NotInitialized");
        Require(dirtyTel.deltaTime == 0.0f && dirtyTel.fixedDeltaTime == 0.0f &&
                dirtyTel.frameCount == 0 && dirtyTel.hasDeltaTime == 0u &&
                dirtyTel.reserved[0] == 0u && dirtyTel.reserved[2] == 0u,
            "Dirty telemetry buffer must be zeroed on error");

        UgevrIl2CppTimeDiagnosticsC dirtyDiag{};
        std::memset(&dirtyDiag, 0xBB, sizeof(dirtyDiag));
        dirtyDiag.structSize = sizeof(dirtyDiag);
        dirtyDiag.abiVersion = UGEVR_IL2CPP_TIME_PHYSICS_ABI_VERSION;
        Require(abi.ReadDiagnostics(&dirtyDiag) == UgevrIl2CppTime_Ok &&
                dirtyDiag.initialized == 0u && dirtyDiag.ownerThreadId == 0u && dirtyDiag.reserved == 0u,
            "Uninitialized ReadDiagnostics must zero dirty buffer");
    }

    // 2. Full lifecycle: Initialize, dirty-buffer success overwrite (no stale reserved bytes),
    //    telemetry, reversible 90/120 Hz apply, invalid value refusal, dirty-buffer zero-on-fault,
    //    WrongThread + concurrent ReadDiagnostics, Reentrancy Busy, 1000-frame 0-alloc,
    //    nearby-rounded restore exact-equality retryable Shutdown!
    mock.ResetState(0u);
    {
        UgevrIl2CppTimeInitParams p{};
        p.structSize = sizeof(p);
        p.abiVersion = UGEVR_IL2CPP_TIME_PHYSICS_ABI_VERSION;
        p.gameAssemblyModule = mock.mod;
        p.abiOverride = 0u;
        Require(abi.Initialize(&p) == UgevrIl2CppTime_Ok, "Initialize failed");
        Require(abi.Initialize(&p) == UgevrIl2CppTime_AlreadyInitialized, "Expected AlreadyInitialized");

        // Dirty buffer on success must write EVERY field including reserved bytes deterministically.
        UgevrIl2CppTimeTelemetryC tel{};
        std::memset(&tel, 0xEE, sizeof(tel));
        tel.structSize = sizeof(tel);
        tel.abiVersion = UGEVR_IL2CPP_TIME_PHYSICS_ABI_VERSION;
        Require(abi.ReadTelemetry(&tel) == UgevrIl2CppTime_Ok &&
                tel.hasDeltaTime == 1u && tel.hasUnscaledDeltaTime == 1u &&
                tel.hasFixedDeltaTime == 1u && tel.hasTimeScale == 1u && tel.hasFrameCount == 1u &&
                Near(tel.fixedDeltaTime, 0.02f) && tel.reserved[0] == 0u && tel.reserved[1] == 0u && tel.reserved[2] == 0u,
            "Success ReadTelemetry must deterministically write all fields & reserved bytes");

        UgevrIl2CppTimeDiagnosticsC diag{};
        std::memset(&diag, 0xEE, sizeof(diag));
        diag.structSize = sizeof(diag);
        diag.abiVersion = UGEVR_IL2CPP_TIME_PHYSICS_ABI_VERSION;
        Require(abi.ReadDiagnostics(&diag) == UgevrIl2CppTime_Ok &&
                diag.initialized == 1u && diag.reserved == 0u &&
                diag.abiMode == (isUnity6000 ? 2u : 1u) &&
                diag.supportsTelemetry == 1u && diag.supportsReversibleFixedDeltaTime == 1u,
            "Success ReadDiagnostics must deterministically write all fields & reserved byte");

        // Invalid NaN/out-of-bounds rejected before lock with 0 writes.
        const float nanVal = std::numeric_limits<float>::quiet_NaN();
        Require(abi.ApplyFixedDeltaTime(nanVal) == UgevrIl2CppTime_InvalidValue, "NaN seconds must fail");
        Require(abi.ApplyFixedDeltaTime(0.0f) == UgevrIl2CppTime_InvalidValue, "0s must fail");
        Require(abi.ApplyFixedDeltaTime(1.0f / 250.0f) == UgevrIl2CppTime_InvalidValue, "< 1/240s must fail");
        Require(abi.ApplyFixedDeltaTime(1.0f / 20.0f) == UgevrIl2CppTime_InvalidValue, "> 1/30s must fail");
        Require(abi.ApplyRefreshRateHz(29.0f) == UgevrIl2CppTime_InvalidValue, "< 30 Hz must fail");
        Require(abi.ApplyRefreshRateHz(241.0f) == UgevrIl2CppTime_InvalidValue, "> 240 Hz must fail");
        Require(mock.GetSetterCalls() == 0u, "Invalid values must perform 0 setter calls");

        // Apply 90 Hz -> 120 Hz.
        Require(abi.ApplyRefreshRateHz(90.0f) == UgevrIl2CppTime_Ok &&
                Near(mock.GetFixedDeltaTimeDirect(), 1.0f / 90.0f),
            "Apply 90 Hz failed");
        Require(abi.ApplyRefreshRateHz(120.0f) == UgevrIl2CppTime_Ok &&
                Near(mock.GetFixedDeltaTimeDirect(), 1.0f / 120.0f),
            "Apply 120 Hz failed");

        // Dirty-buffer zero-on-fault during ReadTelemetry.
        mock.SetFlags(kFaultOnGetDeltaTime);
        std::memset(&tel, 0xCC, sizeof(tel));
        tel.structSize = sizeof(tel);
        tel.abiVersion = UGEVR_IL2CPP_TIME_PHYSICS_ABI_VERSION;
        Require(abi.ReadTelemetry(&tel) == UgevrIl2CppTime_ReadFault &&
                tel.deltaTime == 0.0f && tel.fixedDeltaTime == 0.0f &&
                tel.hasDeltaTime == 0u && tel.frameCount == 0 && tel.reserved[0] == 0u,
            "SEH fault must zero dirty telemetry buffer");
        mock.SetFlags(0u);

        // Wrong-thread refusal + concurrent ReadDiagnostics.
        int32_t wtTel = UgevrIl2CppTime_Ok;
        int32_t wtApply = UgevrIl2CppTime_Ok;
        int32_t wtRestore = UgevrIl2CppTime_Ok;
        int32_t wtShut = UgevrIl2CppTime_Ok;
        int32_t bgDiagSt = UgevrIl2CppTime_Busy;
        UgevrIl2CppTimeDiagnosticsC bgDiag{};
        bgDiag.structSize = sizeof(bgDiag);
        bgDiag.abiVersion = UGEVR_IL2CPP_TIME_PHYSICS_ABI_VERSION;
        std::thread bg([&]() {
            UgevrIl2CppTimeTelemetryC t{};
            t.structSize = sizeof(t);
            t.abiVersion = UGEVR_IL2CPP_TIME_PHYSICS_ABI_VERSION;
            wtTel = abi.ReadTelemetry(&t);
            wtApply = abi.ApplyRefreshRateHz(90.0f);
            wtRestore = abi.RestoreFixedDeltaTime();
            wtShut = abi.Shutdown();
            bgDiagSt = abi.ReadDiagnostics(&bgDiag);
        });
        bg.join();
        Require(wtTel == UgevrIl2CppTime_WrongThread &&
                wtApply == UgevrIl2CppTime_WrongThread &&
                wtRestore == UgevrIl2CppTime_WrongThread &&
                wtShut == UgevrIl2CppTime_WrongThread,
            "Wrong-thread refusal failed");
        Require(bgDiagSt == UgevrIl2CppTime_Ok && bgDiag.initialized == 1u &&
                bgDiag.overrideActive == 1u && bgDiag.originalFixedDeltaTime == 0.02f &&
                bgDiag.abiMode == (isUnity6000 ? 2u : 1u),
            "Concurrent ReadDiagnostics mismatch");

        // Same-thread reentrancy Busy guard on both exclusive & shared exports.
        g_reenterAbi = abi;
        g_reenterFired = false;
        g_reenterSawBusyDiag = false;
        g_reenterSawBusyShutdown = false;
        g_reenterSawBusyTelemetry = false;
        g_reenterSawBusyApply = false;
        g_reenterSawBusyRestore = false;
        mock.SetReentrancyHook(&ReentrancyHook);
        Require(abi.ReadTelemetry(&tel) == UgevrIl2CppTime_Ok, "ReadTelemetry with reentrancy hook failed");
        mock.SetReentrancyHook(nullptr);
        Require(g_reenterFired && g_reenterSawBusyDiag && g_reenterSawBusyShutdown &&
                g_reenterSawBusyTelemetry && g_reenterSawBusyApply && g_reenterSawBusyRestore,
            "Same-thread reentrancy Busy checks failed");

#ifdef UGEVR_STATIC_ZERO_ALLOC_PROBE
        // 1,000-frame live operator new 0-alloc probe across ReadTelemetry + ApplyRefreshRateHz + ReadDiagnostics.
        g_allocCount.store(0u, std::memory_order_relaxed);
        g_countAllocs.store(true, std::memory_order_seq_cst);
        for (int i = 0; i < 1000; ++i) {
            UgevrIl2CppTimeTelemetryC t{};
            t.structSize = sizeof(t);
            t.abiVersion = UGEVR_IL2CPP_TIME_PHYSICS_ABI_VERSION;
            UgevrIl2CppTimeDiagnosticsC d{};
            d.structSize = sizeof(d);
            d.abiVersion = UGEVR_IL2CPP_TIME_PHYSICS_ABI_VERSION;
            Require(abi.ReadTelemetry(&t) == UgevrIl2CppTime_Ok && t.hasFixedDeltaTime == 1u,
                "1000-frame ReadTelemetry failed");
            Require(abi.ApplyRefreshRateHz((i & 1) ? 120.0f : 90.0f) == UgevrIl2CppTime_Ok,
                "1000-frame ApplyRefreshRateHz failed");
            Require(abi.ReadDiagnostics(&d) == UgevrIl2CppTime_Ok && d.initialized == 1u,
                "1000-frame ReadDiagnostics failed");
        }
        g_countAllocs.store(false, std::memory_order_seq_cst);
        Require(g_allocCount.load(std::memory_order_relaxed) == 0u,
            "Steady-state C-ABI calls performed heap allocations!");
#endif

        // Nearby-value rounded restore (0.02005f vs exact 0.02f): Shutdown must fail closed & stay retryable!
        mock.SetFlags(kRoundRestoreNearby);
        Require(abi.Shutdown() == UgevrIl2CppTime_WriteVerificationFailed,
            "Shutdown must fail closed on nearby-rounded restore");

        // While shuttingDown, Apply* must reject with ShuttingDown while ReadTelemetry/Restore/Shutdown stay callable.
        Require(abi.ApplyFixedDeltaTime(1.0f / 90.0f) == UgevrIl2CppTime_ShuttingDown,
            "ApplyFixedDeltaTime must reject with ShuttingDown during quiesce");
        Require(abi.ApplyRefreshRateHz(90.0f) == UgevrIl2CppTime_ShuttingDown,
            "ApplyRefreshRateHz must reject with ShuttingDown during quiesce");
        Require(abi.ReadTelemetry(&tel) == UgevrIl2CppTime_Ok && tel.fixedDeltaTime == 0.02005f,
            "ReadTelemetry must remain callable during quiesce");
        UgevrIl2CppTimeDiagnosticsC qDiag{};
        qDiag.structSize = sizeof(qDiag);
        qDiag.abiVersion = UGEVR_IL2CPP_TIME_PHYSICS_ABI_VERSION;
        Require(abi.ReadDiagnostics(&qDiag) == UgevrIl2CppTime_Ok &&
                qDiag.shuttingDown == 1u && qDiag.overrideActive == 1u && qDiag.originalFixedDeltaTime == 0.02f,
            "Quiesce diagnostics mismatch");

        // Unblock restore and retry Shutdown() -> restores exact 0.02f & tears down cleanly!
        mock.SetFlags(0u);
        Require(abi.Shutdown() == UgevrIl2CppTime_Ok && mock.GetFixedDeltaTimeDirect() == 0.02f,
            "Retry Shutdown failed to restore exact 0.02f");
        Require(abi.Shutdown() == UgevrIl2CppTime_Ok, "Idempotent Shutdown failed");
    }

    // 3. Stripped icalls fail closed.
    mock.ResetState(kStripAll);
    {
        UgevrIl2CppTimeInitParams p{};
        p.structSize = sizeof(p);
        p.abiVersion = UGEVR_IL2CPP_TIME_PHYSICS_ABI_VERSION;
        p.gameAssemblyModule = mock.mod;
        Require(abi.Initialize(&p) == UgevrIl2CppTime_MissingCapabilities, "Stripped icalls must fail closed");
    }
}

#ifndef UGEVR_STATIC_ZERO_ALLOC_PROBE
void TestOffThreadDllUnloadCustody(const wchar_t* abiDllPath, const wchar_t* mockDllPath) {
    MockControls mock;
    mock.Load(mockDllPath);
    mock.ResetState(0u);

    HMODULE dll = LoadLibraryW(abiDllPath);
    Require(dll != nullptr, "LoadLibraryW UgevrIl2CppTimePhysics.dll failed");
    AbiFunctions abi{};
    LoadAbi(dll, abi);

    UgevrIl2CppTimeInitParams p{};
    p.structSize = sizeof(p);
    p.abiVersion = UGEVR_IL2CPP_TIME_PHYSICS_ABI_VERSION;
    p.gameAssemblyModule = mock.mod;
    Require(abi.Initialize(&p) == UgevrIl2CppTime_Ok, "Off-thread unload test init failed");
    Require(abi.ApplyRefreshRateHz(90.0f) == UgevrIl2CppTime_Ok, "Off-thread unload test apply failed");

    const uint32_t settersBefore = mock.GetSetterCalls();
    std::thread bg([dll]() {
        FreeLibrary(dll);
    });
    bg.join();
    Require(mock.GetSetterCalls() == settersBefore,
        "Off-thread FreeLibrary MUST NOT invoke Unity set_fixedDeltaTime off-thread!");
}
#endif

} // namespace

int wmain(int argc, wchar_t** argv) {
#ifdef UGEVR_STATIC_ZERO_ALLOC_PROBE
    if (argc < 3) {
        std::fprintf(stderr, "Usage: Il2CppTimeAndPhysicsAbiZeroAlloc.exe <mock2021.dll> <mock6000.dll>\n");
        return 2;
    }
    AbiFunctions abi{};
    BindStaticAbi(abi);
    RunSuite(abi, argv[1], false);
    RunSuite(abi, argv[2], true);
    std::printf("Il2CppTimeAndPhysicsAbi 1000-frame 0-alloc probe passed (Direct 2018-2023 + Unity 6000 _Injected)\n");
#else
    if (argc < 4) {
        std::fprintf(stderr, "Usage: Il2CppTimeAndPhysicsAbiContract.exe <UgevrIl2CppTimePhysics.dll> <mock2021.dll> <mock6000.dll>\n");
        return 2;
    }
    {
        HMODULE dll = LoadLibraryW(argv[1]);
        Require(dll != nullptr, "LoadLibraryW UgevrIl2CppTimePhysics.dll failed");
        AbiFunctions abi{};
        LoadAbi(dll, abi);
        RunSuite(abi, argv[2], false);
        RunSuite(abi, argv[3], true);
        FreeLibrary(dll);
    }
    TestOffThreadDllUnloadCustody(argv[1], argv[2]);
    std::printf("Il2CppTimeAndPhysicsAbi dynamic-DLL contract tests passed (Direct 2018-2023 + Unity 6000 _Injected)\n");
#endif
    return 0;
}
