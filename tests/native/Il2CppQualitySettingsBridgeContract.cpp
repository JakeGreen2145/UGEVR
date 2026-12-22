#include "../../src/Il2CppQualitySettingsBridge.h"
#include "../../src/Il2CppRuntimeApi.h"

#define WIN32_LEAN_AND_MEAN
#include <windows.h>

#include <atomic>
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <new>
#include <thread>

namespace {

std::atomic<uint64_t> g_heapAllocCount{ 0ull };

} // namespace

void* operator new(std::size_t size) {
    g_heapAllocCount.fetch_add(1ull, std::memory_order_relaxed);
    void* p = std::malloc(size ? size : 1u);
    if (!p) throw std::bad_alloc();
    return p;
}

void operator delete(void* p) noexcept {
    std::free(p);
}

void operator delete(void* p, std::size_t) noexcept {
    std::free(p);
}

namespace {

using namespace ugevr::il2cpp;

constexpr uint32_t kFlagStripAll = 1u << 0;
constexpr uint32_t kFlagStripVSyncSetter = 1u << 1;
constexpr uint32_t kFlagStripTargetFpsSetter = 1u << 2;
constexpr uint32_t kFlagStripMsaaSetter = 1u << 3;
constexpr uint32_t kFlagFaultOnRead = 1u << 4;
constexpr uint32_t kFlagFaultOnWrite = 1u << 5;
constexpr uint32_t kFlagRejectVSyncRestore = 1u << 6;
constexpr uint32_t kFlagRejectTargetFpsRestore = 1u << 7;
constexpr uint32_t kFlagClampMsaaRestoreTo4 = 1u << 8;
constexpr uint32_t kFlagRejectFirstMsaaWriteNoChange = 1u << 9;
constexpr uint32_t kFlagMutateWrongOnFirstMsaaWrite = 1u << 10;
constexpr uint32_t kFlagStripGetQualityLevel = 1u << 11;

bool g_failed = false;

void Check(bool cond, const char* msg) {
    if (!cond) {
        std::fprintf(stderr, "FAIL: %s\n", msg);
        g_failed = true;
    }
}

struct MockApi {
    HMODULE mod = nullptr;
    void (*ResetState)(uint32_t) = nullptr;
    void (*SetFlags)(uint32_t) = nullptr;
    void (*SetQualityLevel)(int32_t) = nullptr;
    void (*SetValues)(int32_t, int32_t, int32_t, float) = nullptr;
    int32_t (*GetVSyncDirect)() = nullptr;
    int32_t (*GetVSyncForLevel)(int32_t) = nullptr;
    int32_t (*GetAntiAliasingDirect)() = nullptr;
    int32_t (*GetAntiAliasingForLevel)(int32_t) = nullptr;
    int32_t (*GetTargetFrameRateDirect)() = nullptr;
    float (*GetShadowDistanceDirect)() = nullptr;
    uint32_t (*GetVSyncSetterCalls)() = nullptr;
    uint32_t (*GetMsaaSetterCalls)() = nullptr;
    uint32_t (*GetTotalSetterCalls)() = nullptr;
    uint32_t (*GetGetterCalls)() = nullptr;

    bool Load(const char* path) {
        mod = LoadLibraryA(path);
        if (!mod) return false;
        ResetState = reinterpret_cast<void (*)(uint32_t)>(GetProcAddress(mod, "MockResetState"));
        SetFlags = reinterpret_cast<void (*)(uint32_t)>(GetProcAddress(mod, "MockSetFlags"));
        SetQualityLevel = reinterpret_cast<void (*)(int32_t)>(GetProcAddress(mod, "MockSetQualityLevel"));
        SetValues = reinterpret_cast<void (*)(int32_t, int32_t, int32_t, float)>(GetProcAddress(mod, "MockSetValues"));
        GetVSyncDirect = reinterpret_cast<int32_t (*)()>(GetProcAddress(mod, "MockGetVSyncDirect"));
        GetVSyncForLevel = reinterpret_cast<int32_t (*)(int32_t)>(GetProcAddress(mod, "MockGetVSyncForLevel"));
        GetAntiAliasingDirect = reinterpret_cast<int32_t (*)()>(GetProcAddress(mod, "MockGetAntiAliasingDirect"));
        GetAntiAliasingForLevel = reinterpret_cast<int32_t (*)(int32_t)>(GetProcAddress(mod, "MockGetAntiAliasingForLevel"));
        GetTargetFrameRateDirect = reinterpret_cast<int32_t (*)()>(GetProcAddress(mod, "MockGetTargetFrameRateDirect"));
        GetShadowDistanceDirect = reinterpret_cast<float (*)()>(GetProcAddress(mod, "MockGetShadowDistanceDirect"));
        GetVSyncSetterCalls = reinterpret_cast<uint32_t (*)()>(GetProcAddress(mod, "MockGetVSyncSetterCalls"));
        GetMsaaSetterCalls = reinterpret_cast<uint32_t (*)()>(GetProcAddress(mod, "MockGetMsaaSetterCalls"));
        GetTotalSetterCalls = reinterpret_cast<uint32_t (*)()>(GetProcAddress(mod, "MockGetTotalSetterCalls"));
        GetGetterCalls = reinterpret_cast<uint32_t (*)()>(GetProcAddress(mod, "MockGetGetterCalls"));
        return ResetState && SetFlags && SetQualityLevel && SetValues && GetVSyncDirect &&
               GetVSyncForLevel && GetAntiAliasingDirect && GetAntiAliasingForLevel &&
               GetTargetFrameRateDirect && GetShadowDistanceDirect &&
               GetVSyncSetterCalls && GetMsaaSetterCalls && GetTotalSetterCalls && GetGetterCalls;
    }

    ~MockApi() {
        if (mod) FreeLibrary(mod);
    }
};

void RunSuite(const char* mockPath, bool isUnity6000) {
    const char* label = isUnity6000 ? "Unity6000_Injected" : "Direct2018To2023";
    MockApi mock;
    Check(mock.Load(mockPath), "Mock DLL failed to load");
    if (!mock.mod) return;

    Il2CppRuntimeApi api;
    Check(api.Initialize(mock.mod) == Il2CppRuntimeStatus::Ok, "Il2CppRuntimeApi::Initialize failed");

    // 1. Telemetry + reversible DisableFlatVSync, UncapTargetFrameRate, ApplyMsaaCap + RestoreAll + Reset.
    mock.ResetState(0u);
    {
        Il2CppQualitySettingsBridge bridge;
        Check(bridge.Initialize(api) == Il2CppQualityStatus::Ok, "Bridge Initialize failed");
        Check(bridge.AbiMode() == (isUnity6000 ? Il2CppQualityAbiMode::Marshalled6000 : Il2CppQualityAbiMode::Direct2018To2023),
            "ABI mode mismatch");
        Check(bridge.Diagnostics().resolvedIcallCount == 8u &&
              bridge.Diagnostics().hasGetQualityLevel &&
              bridge.Diagnostics().supportsTelemetry &&
              bridge.Diagnostics().supportsVSyncOverride &&
              bridge.Diagnostics().supportsTargetFrameRateOverride &&
              bridge.Diagnostics().supportsMsaaOverride,
            "Diagnostics capability flags mismatch");

        Il2CppQualityTelemetry tel{};
        Check(bridge.ReadTelemetry(&tel) == Il2CppQualityStatus::Ok, "ReadTelemetry failed");
        Check(tel.hasQualityLevel && tel.qualityLevel == 0 &&
              tel.hasVSyncCount && tel.vSyncCount == 1 &&
              tel.hasAntiAliasing && tel.antiAliasing == 8 &&
              tel.hasTargetFrameRate && tel.targetFrameRate == 60 &&
              tel.hasShadowDistance && std::fabs(tel.shadowDistance - 150.0f) < 1e-4f,
            "Initial telemetry values mismatch");

        // Invalid MSAA allowlist values fail closed with 0 setter calls.
        const uint32_t settersBeforeInvalid = mock.GetTotalSetterCalls();
        Check(bridge.ApplyMsaaCap(-1) == Il2CppQualityStatus::InvalidValue, "MSAA -1 rejected");
        Check(bridge.ApplyMsaaCap(1) == Il2CppQualityStatus::InvalidValue, "MSAA 1 rejected");
        Check(bridge.ApplyMsaaCap(3) == Il2CppQualityStatus::InvalidValue, "MSAA 3 rejected");
        Check(bridge.ApplyMsaaCap(6) == Il2CppQualityStatus::InvalidValue, "MSAA 6 rejected");
        Check(bridge.ApplyMsaaCap(16) == Il2CppQualityStatus::InvalidValue, "MSAA 16 rejected");
        Check(mock.GetTotalSetterCalls() == settersBeforeInvalid, "Invalid MSAA must issue 0 setter calls");

        // Apply all 3 VR-safe overrides.
        Check(bridge.DisableFlatVSync() == Il2CppQualityStatus::Ok && mock.GetVSyncDirect() == 0,
            "DisableFlatVSync failed");
        Check(bridge.UncapTargetFrameRate() == Il2CppQualityStatus::Ok && mock.GetTargetFrameRateDirect() == -1,
            "UncapTargetFrameRate failed");
        Check(bridge.ApplyMsaaCap(4) == Il2CppQualityStatus::Ok && mock.GetAntiAliasingDirect() == 4,
            "ApplyMsaaCap(4) failed");
        Check(bridge.ApplyMsaaCap(2) == Il2CppQualityStatus::Ok && mock.GetAntiAliasingDirect() == 2,
            "ApplyMsaaCap(2) lowering failed");

        // Original baseline remains 8 (not overwritten by 4!), and cap=4 when current=2 is a clean no-op!
        const uint32_t settersBeforeNoopCap = mock.GetTotalSetterCalls();
        Check(bridge.ApplyMsaaCap(4) == Il2CppQualityStatus::Ok && mock.GetAntiAliasingDirect() == 2,
            "ApplyMsaaCap(4) when current==2 must not raise MSAA");
        Check(mock.GetTotalSetterCalls() == settersBeforeNoopCap, "Cap-satisfied ApplyMsaaCap must issue 0 setter calls");
        Check(bridge.ActiveOverrideCount() == 3u &&
              bridge.Diagnostics().originalVSyncCount == 1 &&
              bridge.Diagnostics().originalTargetFrameRate == 60 &&
              bridge.Diagnostics().originalAntiAliasing == 8,
            "Saved baselines mismatch");

        // RestoreAll restores all 3 settings back to exact originals.
        Il2CppQualityRestoreSummary sum{};
        Check(bridge.RestoreAll(&sum) == Il2CppQualityStatus::Ok, "RestoreAll failed");
        Check(sum.attemptedCount == 3u && sum.restoredCount == 3u &&
              sum.failedCount == 0u && sum.remainingOverrideCount == 0u,
            "RestoreAll summary mismatch");
        Check(mock.GetVSyncDirect() == 1 && mock.GetTargetFrameRateDirect() == 60 && mock.GetAntiAliasingDirect() == 8,
            "Exact originals not restored");
        Check(!bridge.HasActiveOverrides(), "Overrides must be cleared after RestoreAll");

        // Cap-only check when game starts already below cap & already uncapped/vsync-off: 0 setter calls, 0 overrides!
        mock.SetValues(0, 2, -1, 100.0f);
        const uint32_t settersBeforeClean = mock.GetTotalSetterCalls();
        Check(bridge.DisableFlatVSync() == Il2CppQualityStatus::Ok &&
              bridge.UncapTargetFrameRate() == Il2CppQualityStatus::Ok &&
              bridge.ApplyMsaaCap(4) == Il2CppQualityStatus::Ok,
            "Already-safe settings must succeed as no-op");
        Check(mock.GetTotalSetterCalls() == settersBeforeClean && !bridge.HasActiveOverrides(),
            "Already-safe settings must perform 0 setter calls and record 0 overrides");

        Check(bridge.Reset() == Il2CppQualityStatus::Ok && !bridge.IsInitialized(), "Clean Reset failed");
    }

    // 2. Partial-restore failure, clamped/rounded restore exact-equality refusal, and fail-closed Reset() retry!
    mock.ResetState(0u);
    {
        Il2CppQualitySettingsBridge bridge;
        Check(bridge.Initialize(api) == Il2CppQualityStatus::Ok, "Retry test init failed");
        Check(bridge.DisableFlatVSync() == Il2CppQualityStatus::Ok &&
              bridge.UncapTargetFrameRate() == Il2CppQualityStatus::Ok &&
              bridge.ApplyMsaaCap(2) == Il2CppQualityStatus::Ok,
            "Retry test apply all 3 failed");

        // Reject VSync restore, round TargetFrameRate restore (60 -> 59), and clamp MSAA restore (8 -> 4).
        mock.SetFlags(kFlagRejectVSyncRestore | kFlagRejectTargetFpsRestore | kFlagClampMsaaRestoreTo4);
        Il2CppQualityRestoreSummary failSum{};
        Check(bridge.RestoreAll(&failSum) == Il2CppQualityStatus::WriteVerificationFailed,
            "Rejected/rounded restores must fail with WriteVerificationFailed");
        Check(failSum.attemptedCount == 3u && failSum.restoredCount == 0u &&
              failSum.failedCount == 3u && failSum.remainingOverrideCount == 3u,
            "All 3 blocked restores must retain custody");
        Check(bridge.Reset() == Il2CppQualityStatus::WriteVerificationFailed && bridge.IsInitialized(),
            "Reset must fail closed while restores are rejected");

        // Unblock ONLY VSync and TargetFrameRate -> non-short-circuiting RestoreAll restores 2 and keeps MSAA custody!
        mock.SetFlags(kFlagClampMsaaRestoreTo4);
        Il2CppQualityRestoreSummary partialSum{};
        Check(bridge.RestoreAll(&partialSum) == Il2CppQualityStatus::WriteVerificationFailed,
            "Clamped MSAA restore (8 -> 4) must still fail closed");
        Check(partialSum.attemptedCount == 3u && partialSum.restoredCount == 2u &&
              partialSum.failedCount == 1u && partialSum.remainingOverrideCount == 1u &&
              mock.GetVSyncDirect() == 1 && mock.GetTargetFrameRateDirect() == 60 &&
              mock.GetAntiAliasingDirect() == 4 &&
              !bridge.Diagnostics().vSyncOverrideActive &&
              !bridge.Diagnostics().targetFrameRateOverrideActive &&
              bridge.Diagnostics().msaaOverrideActive &&
              bridge.Diagnostics().originalAntiAliasing == 8,
            "Partial RestoreAll must restore VSync+TargetFPS while preserving MSAA original=8");

        // Unblock MSAA -> Reset() now succeeds and restores exact 8x MSAA!
        mock.SetFlags(0u);
        Check(bridge.Reset() == Il2CppQualityStatus::Ok && !bridge.IsInitialized() &&
              mock.GetAntiAliasingDirect() == 8,
            "Final Reset retry must restore exact 8x MSAA and shut down cleanly");
    }

    // 3. First-write rejection custody: no-change discards baseline; wrong-mutation retains baseline for restore!
    mock.ResetState(kFlagRejectFirstMsaaWriteNoChange);
    {
        Il2CppQualitySettingsBridge bridge;
        Check(bridge.Initialize(api) == Il2CppQualityStatus::Ok, "First-write reject init failed");
        Check(bridge.ApplyMsaaCap(4) == Il2CppQualityStatus::WriteVerificationFailed,
            "Rejected first MSAA write must return WriteVerificationFailed");
        Check(!bridge.HasActiveOverrides() && mock.GetAntiAliasingDirect() == 8,
            "Unchanged rejected first write must not keep override custody");

        // Now mutate to a wrong value (2 instead of requested 4, when original was 8) -> MUST retain custody of 8!
        mock.SetFlags(kFlagMutateWrongOnFirstMsaaWrite);
        Check(bridge.ApplyMsaaCap(4) == Il2CppQualityStatus::WriteVerificationFailed,
            "Wrong-mutated first MSAA write must return WriteVerificationFailed");
        Check(bridge.HasActiveOverrides() && bridge.Diagnostics().originalAntiAliasing == 8 &&
              mock.GetAntiAliasingDirect() == 2,
            "Wrong-mutated first write must retain original=8 custody");

        mock.SetFlags(0u);
        Check(bridge.Reset() == Il2CppQualityStatus::Ok && mock.GetAntiAliasingDirect() == 8,
            "Reset after wrong-mutated first write must restore original=8");
    }

    // 4. Stripped icalls fail closed cleanly (all stripped + individual setter stripped).
    mock.ResetState(kFlagStripAll);
    {
        Il2CppQualitySettingsBridge bridge;
        Check(bridge.Initialize(api) == Il2CppQualityStatus::MissingExport && !bridge.IsInitialized(),
            "All stripped icalls must fail Initialize with MissingExport");
    }
    mock.ResetState(kFlagStripVSyncSetter | kFlagStripTargetFpsSetter | kFlagStripMsaaSetter);
    {
        Il2CppQualitySettingsBridge bridge;
        Check(bridge.Initialize(api) == Il2CppQualityStatus::Ok, "Getters-only Initialize should succeed");
        Check(bridge.Diagnostics().supportsTelemetry &&
              !bridge.Diagnostics().supportsVSyncOverride &&
              !bridge.Diagnostics().supportsTargetFrameRateOverride &&
              !bridge.Diagnostics().supportsMsaaOverride,
            "Stripped-setter capability flags mismatch");
        Il2CppQualityTelemetry tel{};
        Check(bridge.ReadTelemetry(&tel) == Il2CppQualityStatus::Ok && tel.hasVSyncCount && tel.hasShadowDistance,
            "Telemetry must still work when setters are stripped");
        Check(bridge.DisableFlatVSync() == Il2CppQualityStatus::MissingExport &&
              bridge.UncapTargetFrameRate() == Il2CppQualityStatus::MissingExport &&
              bridge.ApplyMsaaCap(4) == Il2CppQualityStatus::MissingExport,
            "Stripped setters must fail closed with MissingExport");
        Check(bridge.Reset() == Il2CppQualityStatus::Ok, "Reset getters-only failed");
    }

    // 4b. Stripped GetQualityLevel fails closed for quality-level mutations (vSyncCount & antiAliasing)
    //     while still permitting telemetry and process-global Application.targetFrameRate!
    mock.ResetState(kFlagStripGetQualityLevel);
    {
        Il2CppQualitySettingsBridge bridge;
        Check(bridge.Initialize(api) == Il2CppQualityStatus::Ok, "Stripped GetQualityLevel init failed");
        Check(!bridge.Diagnostics().hasGetQualityLevel &&
              !bridge.Diagnostics().supportsVSyncOverride &&
              !bridge.Diagnostics().supportsMsaaOverride &&
              bridge.Diagnostics().supportsTargetFrameRateOverride &&
              bridge.Diagnostics().supportsTelemetry,
            "Stripped GetQualityLevel capability flags mismatch");
        const uint32_t vsyncSettersBefore = mock.GetVSyncSetterCalls();
        const uint32_t msaaSettersBefore = mock.GetMsaaSetterCalls();
        Check(bridge.DisableFlatVSync() == Il2CppQualityStatus::MissingExport &&
              bridge.ApplyMsaaCap(2) == Il2CppQualityStatus::MissingExport &&
              mock.GetVSyncSetterCalls() == vsyncSettersBefore &&
              mock.GetMsaaSetterCalls() == msaaSettersBefore,
            "Stripped GetQualityLevel must fail closed with 0 vSync/MSAA setter calls");
        Check(bridge.UncapTargetFrameRate() == Il2CppQualityStatus::Ok &&
              mock.GetTargetFrameRateDirect() == -1,
            "Global Application.targetFrameRate must still work when GetQualityLevel is stripped");
        Check(bridge.Reset() == Il2CppQualityStatus::Ok && mock.GetTargetFrameRateDirect() == 60,
            "Reset after global targetFrameRate override failed");
    }

    // 4c. Two-quality-level regression: capture overrides on level 0, switch to level 1 before RestoreAll() ->
    //     level 1 stays completely untouched (0 vSync/MSAA writes), global targetFrameRate still restores,
    //     level 0 baselines retain custody, and switching back to level 0 restores level 0 cleanly!
    mock.ResetState(0u);
    {
        Il2CppQualitySettingsBridge bridge;
        Check(bridge.Initialize(api) == Il2CppQualityStatus::Ok, "Two-level test init failed");
        Check(mock.GetVSyncForLevel(0) == 1 && mock.GetAntiAliasingForLevel(0) == 8 &&
              mock.GetVSyncForLevel(1) == 2 && mock.GetAntiAliasingForLevel(1) == 4,
            "Two-level initial defaults mismatch");

        Check(bridge.DisableFlatVSync() == Il2CppQualityStatus::Ok &&
              bridge.UncapTargetFrameRate() == Il2CppQualityStatus::Ok &&
              bridge.ApplyMsaaCap(2) == Il2CppQualityStatus::Ok,
            "Two-level level-0 overrides failed");
        Check(mock.GetVSyncForLevel(0) == 0 && mock.GetAntiAliasingForLevel(0) == 2 &&
              mock.GetVSyncForLevel(1) == 2 && mock.GetAntiAliasingForLevel(1) == 4 &&
              bridge.Diagnostics().originalVSyncQualityLevel == 0 &&
              bridge.Diagnostics().originalMsaaQualityLevel == 0,
            "Two-level level-0 state or saved quality level mismatch");

        // Switch active quality level from 0 -> 1 BEFORE RestoreAll()!
        mock.SetQualityLevel(1);
        const uint32_t vsyncSettersOnLvl1Before = mock.GetVSyncSetterCalls();
        const uint32_t msaaSettersOnLvl1Before = mock.GetMsaaSetterCalls();

        // Attempting new per-level mutations while level 0 baselines are pending must fail closed with 0 writes.
        Check(bridge.DisableFlatVSync() == Il2CppQualityStatus::QualityLevelChanged &&
              bridge.ApplyMsaaCap(0) == Il2CppQualityStatus::QualityLevelChanged &&
              mock.GetVSyncSetterCalls() == vsyncSettersOnLvl1Before &&
              mock.GetMsaaSetterCalls() == msaaSettersOnLvl1Before &&
              mock.GetVSyncForLevel(1) == 2 && mock.GetAntiAliasingForLevel(1) == 4,
            "Mutations on level 1 while level 0 override pending must fail closed without touching level 1");

        // RestoreAll() on level 1 must restore global targetFrameRate (60), refuse to touch level 1's vSync/MSAA,
        // and retain level 0's baselines for retry!
        Il2CppQualityRestoreSummary lvl1Sum{};
        Check(bridge.RestoreAll(&lvl1Sum) == Il2CppQualityStatus::QualityLevelChanged,
            "RestoreAll on level 1 must fail closed with QualityLevelChanged");
        Check(lvl1Sum.attemptedCount == 3u && lvl1Sum.restoredCount == 1u &&
              lvl1Sum.failedCount == 2u && lvl1Sum.remainingOverrideCount == 2u &&
              mock.GetTargetFrameRateDirect() == 60 &&
              mock.GetVSyncSetterCalls() == vsyncSettersOnLvl1Before &&
              mock.GetMsaaSetterCalls() == msaaSettersOnLvl1Before &&
              mock.GetVSyncForLevel(1) == 2 && mock.GetAntiAliasingForLevel(1) == 4 &&
              mock.GetVSyncForLevel(0) == 0 && mock.GetAntiAliasingForLevel(0) == 2 &&
              bridge.Diagnostics().vSyncOverrideActive &&
              bridge.Diagnostics().msaaOverrideActive &&
              !bridge.Diagnostics().targetFrameRateOverrideActive &&
              bridge.Diagnostics().originalVSyncQualityLevel == 0 &&
              bridge.Diagnostics().originalMsaaQualityLevel == 0,
            "RestoreAll on level 1 must leave level 1 untouched while retaining level 0 custody");

        // Reset() on level 1 must also fail closed without touching level 1!
        Check(bridge.Reset() == Il2CppQualityStatus::QualityLevelChanged &&
              bridge.IsInitialized() &&
              mock.GetVSyncSetterCalls() == vsyncSettersOnLvl1Before &&
              mock.GetMsaaSetterCalls() == msaaSettersOnLvl1Before &&
              mock.GetVSyncForLevel(1) == 2 && mock.GetAntiAliasingForLevel(1) == 4,
            "Reset on level 1 must fail closed and leave level 1 untouched");

        // Switch back to level 0 -> RestoreAll() & Reset() now restore level 0 cleanly while level 1 stays untouched!
        mock.SetQualityLevel(0);
        Il2CppQualityRestoreSummary lvl0Sum{};
        Check(bridge.RestoreAll(&lvl0Sum) == Il2CppQualityStatus::Ok &&
              lvl0Sum.attemptedCount == 2u && lvl0Sum.restoredCount == 2u &&
              lvl0Sum.failedCount == 0u && lvl0Sum.remainingOverrideCount == 0u &&
              mock.GetVSyncForLevel(0) == 1 && mock.GetAntiAliasingForLevel(0) == 8 &&
              mock.GetVSyncForLevel(1) == 2 && mock.GetAntiAliasingForLevel(1) == 4 &&
              !bridge.HasActiveOverrides(),
            "RestoreAll after returning to level 0 must restore exact level-0 originals while keeping level 1 intact");
        Check(bridge.Reset() == Il2CppQualityStatus::Ok && !bridge.IsInitialized(),
            "Final Reset on level 0 failed");
    }

    // 5. SEH fault protection on read and write.
    mock.ResetState(0u);
    {
        Il2CppQualitySettingsBridge bridge;
        Check(bridge.Initialize(api) == Il2CppQualityStatus::Ok, "SEH test init failed");

        mock.SetFlags(kFlagFaultOnRead);
        Il2CppQualityTelemetry tel{};
        tel.vSyncCount = 99;
        Check(bridge.ReadTelemetry(&tel) == Il2CppQualityStatus::ReadFault && tel.vSyncCount == 0 && !tel.hasVSyncCount,
            "SEH read fault must return ReadFault and zero output");
        Check(bridge.Diagnostics().readFaults >= 1ull, "SEH readFaults counter must increment");

        mock.SetFlags(kFlagFaultOnWrite);
        Check(bridge.DisableFlatVSync() == Il2CppQualityStatus::ReadFault &&
              bridge.Diagnostics().vSyncOverrideActive &&
              bridge.Diagnostics().originalVSyncCount == 1,
            "SEH write fault must return ReadFault while retaining record-before-mutate custody");

        mock.SetFlags(0u);
        Check(bridge.Reset() == Il2CppQualityStatus::Ok && mock.GetVSyncDirect() == 1,
            "Reset after SEH write fault must restore cleanly");
    }

    // 6. Owner-thread enforcement + off-thread destructor custody (0 Unity icalls off-thread!).
    mock.ResetState(0u);
    {
        auto* heapBridge = new Il2CppQualitySettingsBridge();
        Check(heapBridge->Initialize(api) == Il2CppQualityStatus::Ok, "Owner-thread test init failed");
        Check(heapBridge->DisableFlatVSync() == Il2CppQualityStatus::Ok, "Owner-thread test disable vsync failed");

        Il2CppQualityStatus wtTel = Il2CppQualityStatus::Ok;
        Il2CppQualityStatus wtVSync = Il2CppQualityStatus::Ok;
        Il2CppQualityStatus wtFps = Il2CppQualityStatus::Ok;
        Il2CppQualityStatus wtMsaa = Il2CppQualityStatus::Ok;
        Il2CppQualityStatus wtRestore = Il2CppQualityStatus::Ok;
        Il2CppQualityStatus wtReset = Il2CppQualityStatus::Ok;
        const uint32_t settersBeforeOffThread = mock.GetTotalSetterCalls();
        const uint32_t gettersBeforeOffThread = mock.GetGetterCalls();

        std::thread offThread([&]() {
            Il2CppQualityTelemetry t{};
            wtTel = heapBridge->ReadTelemetry(&t);
            wtVSync = heapBridge->DisableFlatVSync();
            wtFps = heapBridge->UncapTargetFrameRate();
            wtMsaa = heapBridge->ApplyMsaaCap(2);
            wtRestore = heapBridge->RestoreAll();
            wtReset = heapBridge->Reset();
            // Off-thread destruction must NOT invoke any Unity icalls!
            delete heapBridge;
        });
        offThread.join();

        Check(wtTel == Il2CppQualityStatus::WrongThread &&
              wtVSync == Il2CppQualityStatus::WrongThread &&
              wtFps == Il2CppQualityStatus::WrongThread &&
              wtMsaa == Il2CppQualityStatus::WrongThread &&
              wtRestore == Il2CppQualityStatus::WrongThread &&
              wtReset == Il2CppQualityStatus::WrongThread,
            "Wrong-thread calls must fail closed with WrongThread");
        Check(mock.GetTotalSetterCalls() == settersBeforeOffThread &&
              mock.GetGetterCalls() == gettersBeforeOffThread,
            "Off-thread calls and off-thread destructor must issue ZERO Unity icalls");
    }

    // 7. Zero heap allocations across 1,000 steady-state frames.
    mock.ResetState(0u);
    {
        Il2CppQualitySettingsBridge bridge;
        Check(bridge.Initialize(api) == Il2CppQualityStatus::Ok, "0-alloc init failed");
        Check(bridge.DisableFlatVSync() == Il2CppQualityStatus::Ok &&
              bridge.UncapTargetFrameRate() == Il2CppQualityStatus::Ok &&
              bridge.ApplyMsaaCap(4) == Il2CppQualityStatus::Ok,
            "0-alloc pre-loop overrides failed");

        const uint64_t allocsBefore = g_heapAllocCount.load(std::memory_order_relaxed);
        for (int i = 0; i < 1000; ++i) {
            Il2CppQualityTelemetry t{};
            if (bridge.ReadTelemetry(&t) != Il2CppQualityStatus::Ok ||
                !t.hasVSyncCount || t.vSyncCount != 0 ||
                bridge.DisableFlatVSync() != Il2CppQualityStatus::Ok ||
                bridge.UncapTargetFrameRate() != Il2CppQualityStatus::Ok ||
                bridge.ApplyMsaaCap(4) != Il2CppQualityStatus::Ok) {
                Check(false, "1,000-frame steady-state loop failed");
                break;
            }
        }
        const uint64_t allocsAfter = g_heapAllocCount.load(std::memory_order_relaxed);
        Check(allocsAfter == allocsBefore, "Expected 0 heap allocations across 1,000 steady-state frames");

        Check(bridge.Reset() == Il2CppQualityStatus::Ok &&
              mock.GetVSyncDirect() == 1 &&
              mock.GetTargetFrameRateDirect() == 60 &&
              mock.GetAntiAliasingDirect() == 8,
            "0-alloc Reset failed");
    }

    std::printf("Il2CppQualitySettingsBridge contract suite passed (%s, 1000-frame 0 allocs)\n", label);
}

} // namespace

int main(int argc, char** argv) {
    if (argc < 3) {
        std::fprintf(stderr, "Usage: Il2CppQualitySettingsBridgeContract.exe <mock2021Dll> <mock6000Dll>\n");
        return 2;
    }

    RunSuite(argv[1], false);
    RunSuite(argv[2], true);

    if (g_failed) {
        return 1;
    }
    std::printf("All Il2CppQualitySettingsBridge contract tests passed (Direct 2018-2023 + Unity 6000 _Injected)\n");
    return 0;
}
