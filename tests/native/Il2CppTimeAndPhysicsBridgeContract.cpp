#include "../../src/Il2CppTimeAndPhysicsBridge.h"

#include <atomic>
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <limits>
#include <new>
#include <thread>

namespace {

using namespace ugevr::il2cpp;

std::atomic<bool> g_countAllocs{false};
std::atomic<size_t> g_allocCount{0u};

constexpr uint32_t kStripAll = 1u << 0;
constexpr uint32_t kStripSetFixedDeltaOnly = 1u << 1;
constexpr uint32_t kRejectAllWrites = 1u << 2;
constexpr uint32_t kRejectRestoreWriteOnly = 1u << 3;
constexpr uint32_t kFaultOnGetDeltaTime = 1u << 4;
constexpr uint32_t kFaultOnSetFixedDeltaTime = 1u << 5;
constexpr uint32_t kRoundRestoreNearby = 1u << 7;
constexpr uint32_t kNudgeFirstWriteNearby = 1u << 8;

void Require(bool cond, const char* msg) {
    if (!cond) {
        std::fprintf(stderr, "ASSERT FAILED: %s\n", msg);
        std::exit(1);
    }
}

bool Near(float a, float b, float eps = 1e-4f) {
    return std::fabs(a - b) <= eps;
}

struct MockControls {
    HMODULE mod = nullptr;
    void (*ResetState)(uint32_t) = nullptr;
    void (*SetFlags)(uint32_t) = nullptr;
    void (*SetFixedDeltaTimeDirect)(float) = nullptr;
    float (*GetFixedDeltaTimeDirect)() = nullptr;
    uint32_t (*GetSetterCalls)() = nullptr;

    void Load(const wchar_t* path) {
        mod = LoadLibraryW(path);
        Require(mod != nullptr, "LoadLibraryW mock time DLL failed");
        ResetState = reinterpret_cast<decltype(ResetState)>(GetProcAddress(mod, "MockResetState"));
        SetFlags = reinterpret_cast<decltype(SetFlags)>(GetProcAddress(mod, "MockSetFlags"));
        SetFixedDeltaTimeDirect = reinterpret_cast<decltype(SetFixedDeltaTimeDirect)>(GetProcAddress(mod, "MockSetFixedDeltaTimeDirect"));
        GetFixedDeltaTimeDirect = reinterpret_cast<decltype(GetFixedDeltaTimeDirect)>(GetProcAddress(mod, "MockGetFixedDeltaTimeDirect"));
        GetSetterCalls = reinterpret_cast<decltype(GetSetterCalls)>(GetProcAddress(mod, "MockGetSetterCalls"));
        Require(ResetState && SetFlags && SetFixedDeltaTimeDirect && GetFixedDeltaTimeDirect && GetSetterCalls,
            "Missing mock time control export");
    }

    ~MockControls() {
        if (mod) FreeLibrary(mod);
    }
};

void RunSuite(const wchar_t* mockDllPath, bool isUnity6000) {
    MockControls mock;
    mock.Load(mockDllPath);

    // 1. Telemetry read, reversible 50 Hz -> 90 Hz -> 120 Hz apply, invalid/out-of-bounds/NaN refusal,
    //    verified restore back to exact 50 Hz (0.02s), SEH fault safety, owner-thread enforcement,
    //    and 1,000-frame live operator new 0-alloc probe.
    mock.ResetState(0u);
    {
        Il2CppRuntimeApi api;
        Require(api.Initialize(mock.mod) == Il2CppRuntimeStatus::Ok, "RuntimeApi init failed");

        Il2CppTimeAndPhysicsBridge bridge;
        Require(bridge.Initialize(api) == Il2CppTimeStatus::Ok, "Bridge init failed");
        Require(bridge.AbiMode() == (isUnity6000 ? Il2CppTimeAbiMode::Marshalled6000 : Il2CppTimeAbiMode::Direct2018To2023),
            "Detected ABI mode mismatch");
        Require(bridge.Diagnostics().supportsTelemetry && bridge.Diagnostics().supportsReversibleFixedDeltaTime &&
                bridge.Diagnostics().resolvedIcallCount == 6u,
            "Expected full 6-icall telemetry + reversible fixedDeltaTime support");

        Il2CppTimeTelemetry tel{};
        Require(bridge.ReadTelemetry(&tel) == Il2CppTimeStatus::Ok, "ReadTelemetry failed");
        Require(tel.hasDeltaTime && tel.hasUnscaledDeltaTime && tel.hasFixedDeltaTime &&
                tel.hasTimeScale && tel.hasFrameCount &&
                Near(tel.fixedDeltaTime, 0.02f) && Near(tel.timeScale, 1.0f) && tel.frameCount == 101,
            "Initial telemetry mismatch");

        // Invalid / out-of-bounds / NaN / Inf / <= 0 refusal with ZERO setter writes.
        const float nanVal = std::numeric_limits<float>::quiet_NaN();
        const float infVal = std::numeric_limits<float>::infinity();
        Require(bridge.ApplyFixedDeltaTime(nanVal) == Il2CppTimeStatus::InvalidValue, "NaN must be rejected");
        Require(bridge.ApplyFixedDeltaTime(infVal) == Il2CppTimeStatus::InvalidValue, "+Inf must be rejected");
        Require(bridge.ApplyFixedDeltaTime(-infVal) == Il2CppTimeStatus::InvalidValue, "-Inf must be rejected");
        Require(bridge.ApplyFixedDeltaTime(0.0f) == Il2CppTimeStatus::InvalidValue, "0s must be rejected");
        Require(bridge.ApplyFixedDeltaTime(-0.01f) == Il2CppTimeStatus::InvalidValue, "Negative must be rejected");
        Require(bridge.ApplyFixedDeltaTime(1.0f / 250.0f) == Il2CppTimeStatus::InvalidValue, "< 1/240s must be rejected");
        Require(bridge.ApplyFixedDeltaTime(1.0f / 20.0f) == Il2CppTimeStatus::InvalidValue, "> 1/30s must be rejected");
        Require(bridge.ApplyRefreshRateHz(29.9f) == Il2CppTimeStatus::InvalidValue, "< 30 Hz must be rejected");
        Require(bridge.ApplyRefreshRateHz(240.1f) == Il2CppTimeStatus::InvalidValue, "> 240 Hz must be rejected");
        Require(bridge.ApplyRefreshRateHz(nanVal) == Il2CppTimeStatus::InvalidValue, "NaN Hz must be rejected");
        Require(mock.GetSetterCalls() == 0u && !bridge.IsOverrideActive(),
            "Invalid inputs must perform ZERO setter calls and leave override inactive");

        // Reversible 50 Hz -> 90 Hz -> 120 Hz -> boundary 240 Hz & 30 Hz, then restore back to EXACT 50 Hz (0.02s)!
        Require(bridge.ApplyRefreshRateHz(90.0f) == Il2CppTimeStatus::Ok && bridge.IsOverrideActive(),
            "Apply 90 Hz failed");
        Require(Near(mock.GetFixedDeltaTimeDirect(), 1.0f / 90.0f), "90 Hz fixedDeltaTime not applied");
        Require(Near(bridge.Diagnostics().originalFixedDeltaTime, 0.02f), "Original 0.02s not recorded");

        Require(bridge.ApplyRefreshRateHz(120.0f) == Il2CppTimeStatus::Ok, "Apply 120 Hz failed");
        Require(Near(mock.GetFixedDeltaTimeDirect(), 1.0f / 120.0f), "120 Hz fixedDeltaTime not applied");
        Require(Near(bridge.Diagnostics().originalFixedDeltaTime, 0.02f),
            "Second apply must preserve original pre-VR 0.02s, not overwrite with 1/90s");

        Require(bridge.ApplyRefreshRateHz(240.0f) == Il2CppTimeStatus::Ok &&
                Near(mock.GetFixedDeltaTimeDirect(), 1.0f / 240.0f),
            "Exact upper 240 Hz boundary failed");
        Require(bridge.ApplyRefreshRateHz(30.0f) == Il2CppTimeStatus::Ok &&
                Near(mock.GetFixedDeltaTimeDirect(), 1.0f / 30.0f),
            "Exact lower 30 Hz boundary failed");
        Require(bridge.ApplyRefreshRateHz(90.0f) == Il2CppTimeStatus::Ok, "Re-apply 90 Hz failed");

        // SEH fault during telemetry read zeros output and increments readFaults.
        mock.SetFlags(kFaultOnGetDeltaTime);
        Il2CppTimeTelemetry faultTel{};
        faultTel.deltaTime = 99.0f;
        faultTel.frameCount = 777;
        Require(bridge.ReadTelemetry(&faultTel) == Il2CppTimeStatus::ReadFault &&
                faultTel.deltaTime == 0.0f && faultTel.frameCount == 0 && !faultTel.hasDeltaTime,
            "SEH fault on ReadTelemetry must zero output and return ReadFault");
        mock.SetFlags(0u);

        // Wrong-thread enforcement on ReadTelemetry, ApplyFixedDeltaTime, RestoreFixedDeltaTime, and Reset.
        Il2CppTimeStatus wtRead = Il2CppTimeStatus::Ok;
        Il2CppTimeStatus wtApply = Il2CppTimeStatus::Ok;
        Il2CppTimeStatus wtRestore = Il2CppTimeStatus::Ok;
        Il2CppTimeStatus wtReset = Il2CppTimeStatus::Ok;
        const uint32_t settersBeforeWt = mock.GetSetterCalls();
        std::thread bg([&]() {
            Il2CppTimeTelemetry t{};
            wtRead = bridge.ReadTelemetry(&t);
            wtApply = bridge.ApplyRefreshRateHz(120.0f);
            wtRestore = bridge.RestoreFixedDeltaTime();
            wtReset = bridge.Reset();
        });
        bg.join();
        Require(wtRead == Il2CppTimeStatus::WrongThread &&
                wtApply == Il2CppTimeStatus::WrongThread &&
                wtRestore == Il2CppTimeStatus::WrongThread &&
                wtReset == Il2CppTimeStatus::WrongThread &&
                mock.GetSetterCalls() == settersBeforeWt,
            "Wrong-thread calls must fail closed with WrongThread and 0 setter writes");

        // 1,000-frame live operator new 0-alloc probe across ReadTelemetry + ApplyRefreshRateHz!
        g_allocCount.store(0u, std::memory_order_relaxed);
        g_countAllocs.store(true, std::memory_order_seq_cst);
        for (int i = 0; i < 1000; ++i) {
            Il2CppTimeTelemetry t{};
            Require(bridge.ReadTelemetry(&t) == Il2CppTimeStatus::Ok && t.hasFixedDeltaTime,
                "1000-frame ReadTelemetry failed");
            Require(bridge.ApplyRefreshRateHz((i & 1) ? 120.0f : 90.0f) == Il2CppTimeStatus::Ok,
                "1000-frame ApplyRefreshRateHz failed");
        }
        g_countAllocs.store(false, std::memory_order_seq_cst);
        Require(g_allocCount.load(std::memory_order_relaxed) == 0u,
            "Steady-state TimeAndPhysicsBridge calls performed heap allocations!");

        // Rejected restore write: RestoreFixedDeltaTime AND Reset must fail closed and retain 0.02s for retry!
        mock.SetFlags(kRejectRestoreWriteOnly);
        Require(bridge.RestoreFixedDeltaTime() == Il2CppTimeStatus::WriteVerificationFailed &&
                bridge.IsOverrideActive() && Near(bridge.Diagnostics().originalFixedDeltaTime, 0.02f),
            "Rejected restore must fail closed and retain original 0.02s");
        Require(bridge.Reset() == Il2CppTimeStatus::WriteVerificationFailed &&
                bridge.IsInitialized() && bridge.IsOverrideActive(),
            "Reset must fail closed when restore fails, keeping icalls & original value for retry");

        // Unblock restore -> retry Reset() succeeds cleanly and restores exact 0.02s!
        mock.SetFlags(0u);
        Require(bridge.Reset() == Il2CppTimeStatus::Ok && !bridge.IsInitialized() &&
                mock.GetFixedDeltaTimeDirect() == 0.02f,
            "Retry Reset failed to restore exact original 0.02s");
    }

    // 1b. Exact baseline equality regression: a restore rounded within FloatClose tolerance (0.02005f vs 0.02f)
    //     MUST fail closed and stay retryable; likewise a first-write nudged within tolerance of baseline MUST keep custody!
    mock.ResetState(0u);
    {
        Il2CppRuntimeApi api;
        Require(api.Initialize(mock.mod) == Il2CppRuntimeStatus::Ok, "Exact-baseline RuntimeApi init failed");
        Il2CppTimeAndPhysicsBridge bridge;
        Require(bridge.Initialize(api) == Il2CppTimeStatus::Ok, "Exact-baseline bridge init failed");

        Require(bridge.ApplyRefreshRateHz(90.0f) == Il2CppTimeStatus::Ok && bridge.IsOverrideActive(),
            "Exact-baseline apply 90 Hz failed");

        mock.SetFlags(kRoundRestoreNearby);
        Require(bridge.RestoreFixedDeltaTime() == Il2CppTimeStatus::WriteVerificationFailed &&
                bridge.IsOverrideActive() && bridge.Diagnostics().originalFixedDeltaTime == 0.02f &&
                mock.GetFixedDeltaTimeDirect() == 0.02005f,
            "Nearby-rounded restore (0.02005f vs 0.02f) must fail closed and retain saved baseline");
        Require(bridge.Reset() == Il2CppTimeStatus::WriteVerificationFailed &&
                bridge.IsInitialized() && bridge.IsOverrideActive(),
            "Reset must fail closed on nearby-rounded restore");

        mock.SetFlags(0u);
        Require(bridge.RestoreFixedDeltaTime() == Il2CppTimeStatus::Ok &&
                !bridge.IsOverrideActive() && mock.GetFixedDeltaTimeDirect() == 0.02f,
            "Retry restore after unblocking must succeed with exact 0.02f baseline");

        // First-write partial mutation within FloatClose tolerance of original 0.02f -> MUST retain baseline for restore!
        mock.SetFlags(kNudgeFirstWriteNearby);
        Require(bridge.ApplyRefreshRateHz(90.0f) == Il2CppTimeStatus::WriteVerificationFailed &&
                bridge.IsOverrideActive() && bridge.Diagnostics().originalFixedDeltaTime == 0.02f &&
                mock.GetFixedDeltaTimeDirect() == 0.02005f,
            "First-write nudged within FloatClose of baseline must retain saved baseline custody");

        mock.SetFlags(0u);
        Require(bridge.Reset() == Il2CppTimeStatus::Ok && !bridge.IsInitialized() &&
                mock.GetFixedDeltaTimeDirect() == 0.02f,
            "Reset after nudged first-write must restore exact original 0.02f");
    }

    // 2. Rejected first-write cleans up override flag (never claims overrideActive on rejected write).
    mock.ResetState(kRejectAllWrites);
    {
        Il2CppRuntimeApi api;
        Require(api.Initialize(mock.mod) == Il2CppRuntimeStatus::Ok, "Reject-write RuntimeApi init failed");
        Il2CppTimeAndPhysicsBridge bridge;
        Require(bridge.Initialize(api) == Il2CppTimeStatus::Ok, "Reject-write bridge init failed");
        Require(bridge.ApplyRefreshRateHz(90.0f) == Il2CppTimeStatus::WriteVerificationFailed &&
                !bridge.IsOverrideActive(),
            "Cleanly rejected first write must clear overrideActive");
        Require(bridge.Reset() == Il2CppTimeStatus::Ok, "Reset after cleanly rejected first write failed");
    }

    // 3. SEH fault on set_fixedDeltaTime keeps recorded original value so caller can restore once unblocked.
    mock.ResetState(0u);
    {
        Il2CppRuntimeApi api;
        Require(api.Initialize(mock.mod) == Il2CppRuntimeStatus::Ok, "Fault-write RuntimeApi init failed");
        Il2CppTimeAndPhysicsBridge bridge;
        Require(bridge.Initialize(api) == Il2CppTimeStatus::Ok, "Fault-write bridge init failed");
        mock.SetFlags(kFaultOnSetFixedDeltaTime);
        Require(bridge.ApplyRefreshRateHz(90.0f) == Il2CppTimeStatus::ReadFault && bridge.IsOverrideActive(),
            "Faulting setter must return ReadFault while preserving recorded original custody");
        mock.SetFlags(0u);
        Require(bridge.Reset() == Il2CppTimeStatus::Ok && Near(mock.GetFixedDeltaTimeDirect(), 0.02f),
            "Recovery Reset after setter fault failed");
    }

    // 4. Stripped set_fixedDeltaTime -> telemetry works, ApplyFixedDeltaTime fails closed with MissingExport!
    mock.ResetState(kStripSetFixedDeltaOnly);
    {
        Il2CppRuntimeApi api;
        Require(api.Initialize(mock.mod) == Il2CppRuntimeStatus::Ok, "Partial-strip RuntimeApi init failed");
        Il2CppTimeAndPhysicsBridge bridge;
        Require(bridge.Initialize(api) == Il2CppTimeStatus::Ok, "Partial-strip bridge init failed");
        Require(bridge.Diagnostics().supportsTelemetry && !bridge.Diagnostics().supportsReversibleFixedDeltaTime &&
                !bridge.Diagnostics().hasSetFixedDeltaTime,
            "Stripped set_fixedDeltaTime diagnostics mismatch");
        Il2CppTimeTelemetry t{};
        Require(bridge.ReadTelemetry(&t) == Il2CppTimeStatus::Ok && t.hasFixedDeltaTime,
            "Telemetry should still succeed when only setter is stripped");
        Require(bridge.ApplyRefreshRateHz(90.0f) == Il2CppTimeStatus::MissingExport &&
                mock.GetSetterCalls() == 0u,
            "ApplyRefreshRateHz must fail closed with MissingExport when setter is stripped");
        Require(bridge.Reset() == Il2CppTimeStatus::Ok, "Partial-strip reset failed");
    }

    // 5. All icalls stripped -> Initialize fails closed with MissingExport.
    mock.ResetState(kStripAll);
    {
        Il2CppRuntimeApi api;
        Require(api.Initialize(mock.mod) == Il2CppRuntimeStatus::Ok, "Strip-all RuntimeApi init failed");
        Il2CppTimeAndPhysicsBridge bridge;
        Require(bridge.Initialize(api) == Il2CppTimeStatus::MissingExport && !bridge.IsInitialized(),
            "All-stripped icalls must fail closed on Initialize");
    }

    // 6. Off-thread destructor must NOT invoke any Unity icalls off-thread!
    mock.ResetState(0u);
    {
        Il2CppRuntimeApi api;
        Require(api.Initialize(mock.mod) == Il2CppRuntimeStatus::Ok, "Off-thread dtor RuntimeApi init failed");
        auto* bridge = new Il2CppTimeAndPhysicsBridge();
        Require(bridge->Initialize(api) == Il2CppTimeStatus::Ok, "Off-thread dtor bridge init failed");
        Require(bridge->ApplyRefreshRateHz(90.0f) == Il2CppTimeStatus::Ok, "Off-thread dtor apply failed");
        const uint32_t settersBefore = mock.GetSetterCalls();
        std::thread bg([bridge]() {
            delete bridge;
        });
        bg.join();
        Require(mock.GetSetterCalls() == settersBefore,
            "Off-thread destructor MUST NOT invoke Unity set_fixedDeltaTime off-thread");
    }

    std::printf("Il2CppTimeAndPhysicsBridge contract suite passed (%s, 1000-frame 0-alloc)\n",
        isUnity6000 ? "Unity 6000 _Injected" : "Direct 2018-2023");
}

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

int wmain(int argc, wchar_t** argv) {
    if (argc < 3) {
        std::fprintf(stderr, "Usage: Il2CppTimeAndPhysicsBridgeContract.exe <mock2021.dll> <mock6000.dll>\n");
        return 2;
    }
    RunSuite(argv[1], false);
    RunSuite(argv[2], true);
    std::printf("All Il2CppTimeAndPhysicsBridge contract tests passed (Direct 2018-2023 + Marshalled 6000)\n");
    return 0;
}
