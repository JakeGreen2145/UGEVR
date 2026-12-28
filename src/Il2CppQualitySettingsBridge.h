#pragma once

#include "Il2CppRuntimeApi.h"

#include <cstdint>

namespace ugevr::il2cpp {

enum class Il2CppQualityAbiMode : uint8_t {
    Unknown = 0,
    Direct2018To2023 = 1,
    Marshalled6000 = 2,
};

enum class Il2CppQualityStatus : int32_t {
    Ok = 0,
    NotInitialized = 1,
    WrongThread = 2,
    InvalidArgument = 3,
    InvalidValue = 4,
    MissingExport = 5,
    ReadFault = 6,
    WriteVerificationFailed = 7,
    QualityLevelChanged = 8,
};

struct Il2CppQualityTelemetry {
    int32_t qualityLevel = 0;
    int32_t vSyncCount = 0;
    int32_t antiAliasing = 0;
    int32_t targetFrameRate = 0;
    float shadowDistance = 0.0f;
    bool hasQualityLevel = false;
    bool hasVSyncCount = false;
    bool hasAntiAliasing = false;
    bool hasTargetFrameRate = false;
    bool hasShadowDistance = false;
};

struct Il2CppQualityRestoreSummary {
    uint32_t attemptedCount = 0u;
    uint32_t restoredCount = 0u;
    uint32_t failedCount = 0u;
    uint32_t remainingOverrideCount = 0u;
};

struct Il2CppQualityDiagnostics {
    Il2CppQualityAbiMode abiMode = Il2CppQualityAbiMode::Unknown;
    bool initialized = false;
    uint32_t ownerThreadId = 0u;
    bool hasResolveIcallExport = false;
    bool hasGetQualityLevel = false;
    bool hasGetVSyncCount = false;
    bool hasSetVSyncCount = false;
    bool hasGetAntiAliasing = false;
    bool hasSetAntiAliasing = false;
    bool hasGetShadowDistance = false;
    bool hasGetTargetFrameRate = false;
    bool hasSetTargetFrameRate = false;
    bool supportsTelemetry = false;
    bool supportsVSyncOverride = false;
    bool supportsTargetFrameRateOverride = false;
    bool supportsMsaaOverride = false;
    bool vSyncOverrideActive = false;
    bool targetFrameRateOverrideActive = false;
    bool msaaOverrideActive = false;
    uint32_t resolvedIcallCount = 0u;
    int32_t originalVSyncQualityLevel = -1;
    int32_t originalVSyncCount = 0;
    int32_t appliedVSyncCount = 0;
    int32_t originalTargetFrameRate = 0;
    int32_t appliedTargetFrameRate = 0;
    int32_t originalMsaaQualityLevel = -1;
    int32_t originalAntiAliasing = 0;
    int32_t appliedAntiAliasing = 0;
    uint64_t totalTelemetryReads = 0ull;
    uint64_t totalSettingWrites = 0ull;
    uint64_t totalRestorations = 0ull;
    uint64_t readFaults = 0ull;
    uint64_t verificationFailures = 0ull;
};

// Native IL2CPP UnityEngine.QualitySettings & UnityEngine.Application frame-pacing / MSAA bridge.
// Eliminates flat-screen VSync/FPS-cap throttling and excessive MSAA overhead in stripped IL2CPP
// Unity VR titles with:
//   - SEH-guarded icall reads/writes across Unity 2018-2023 direct & Unity 6000 _Injected ABIs
//     (QualitySettings.vSyncCount, antiAliasing, shadowDistance + Application.targetFrameRate),
//   - Strictly validated MSAA cap allowlist {0, 2, 4, 8} (only lowering when current > maxSamples),
//   - Record-before-mutate transactional RestoreAll() verifying exact read-back equality before
//     discarding each saved baseline (retaining custody on rejected/clamped writes for retry),
//   - Fail-closed Reset(), stripped-icall capability tracking, owner-thread enforcement,
//     off-thread destructor safety, and 0 heap allocations on all steady-state calls.
class Il2CppQualitySettingsBridge final {
public:
    Il2CppQualitySettingsBridge() = default;
    ~Il2CppQualitySettingsBridge() noexcept;
    Il2CppQualitySettingsBridge(const Il2CppQualitySettingsBridge&) = delete;
    Il2CppQualitySettingsBridge& operator=(const Il2CppQualitySettingsBridge&) = delete;

    Il2CppQualityStatus Initialize(
        Il2CppRuntimeApi& runtimeApi,
        Il2CppQualityAbiMode abiOverride = Il2CppQualityAbiMode::Unknown) noexcept;

    // Restores all active overrides via RestoreAll() and releases bridge state.
    // Fails closed on WrongThread or when any override cannot be restored back to its exact
    // original baseline (preserving remaining baselines and resolved icalls for retry).
    Il2CppQualityStatus Reset() noexcept;

    bool IsInitialized() const noexcept { return initialized_; }
    uint32_t OwnerThreadId() const noexcept { return ownerThreadId_; }
    Il2CppQualityAbiMode AbiMode() const noexcept { return diagnostics_.abiMode; }
    bool HasActiveOverrides() const noexcept { return ActiveOverrideCount() != 0; }
    uint32_t ActiveOverrideCount() const noexcept {
        return diagnostics_.vSyncOverrideActive + diagnostics_.targetFrameRateOverrideActive +
               diagnostics_.msaaOverrideActive;
    }
    const Il2CppQualityDiagnostics& Diagnostics() const noexcept { return diagnostics_; }

    // Reads live QualitySettings (vSyncCount, antiAliasing, shadowDistance) &
    // Application (targetFrameRate) telemetry via SEH-guarded icalls with 0 heap allocations.
    Il2CppQualityStatus ReadTelemetry(Il2CppQualityTelemetry* outTelemetry) noexcept;

    // Reversibly disables flat-screen VSync (QualitySettings.vSyncCount = 0).
    // No-op when already 0; records original value before mutating and verifies exact read-back.
    Il2CppQualityStatus DisableFlatVSync() noexcept;

    // Reversibly uncaps flat-screen FPS limit (Application.targetFrameRate = -1).
    // No-op when already -1; records original value before mutating and verifies exact read-back.
    Il2CppQualityStatus UncapTargetFrameRate() noexcept;

    // Reversibly caps MSAA to maxSamples (strictly in allowlist {0, 2, 4, 8}).
    // Only lowers antiAliasing when current > maxSamples; never increases MSAA above game default.
    Il2CppQualityStatus ApplyMsaaCap(int32_t maxSamples) noexcept;

    // Non-short-circuiting transactional restore of all active overrides back to their exact
    // saved original baselines. Retains custody of any setting whose restore faults or fails
    // exact read-back equality so the caller can retry safely.
    Il2CppQualityStatus RestoreAll(Il2CppQualityRestoreSummary* outSummary = nullptr) noexcept;

    static bool IsValidMsaaSamples(int32_t samples) noexcept;
    static const char* StatusName(Il2CppQualityStatus status) noexcept;

private:
    using ResolveIcallFn = void* (*)(const char*);
    using GetIntFn = int32_t (*)();
    using SetIntFn = void (*)(int32_t);
    using GetFloatFn = float (*)();

    bool IsOwnerThread() const noexcept;

    Il2CppRuntimeApi* api_ = nullptr;
    bool initialized_ = false;
    uint32_t ownerThreadId_ = 0u;

    // Bind to the diagnostic fields so there is exactly one saved baseline.
    struct Setting {
        GetIntFn read;
        SetIntFn write;
        bool& active;
        int32_t& original;
        int32_t& applied;
        int32_t* level;
    };
    enum class Key { VSync, TargetRate, Msaa };
    Setting Describe(Key key) noexcept;
    Il2CppQualityStatus Apply(Key key, int32_t value) noexcept;
    Il2CppQualityStatus Change(Setting setting, int32_t value, bool restoring, bool capOnly = false) noexcept;

    GetIntFn getQualityLevel_ = nullptr;
    GetIntFn getVSyncCount_ = nullptr;
    SetIntFn setVSyncCount_ = nullptr;
    GetIntFn getAntiAliasing_ = nullptr;
    SetIntFn setAntiAliasing_ = nullptr;
    GetFloatFn getShadowDistance_ = nullptr;
    GetIntFn getTargetFrameRate_ = nullptr;
    SetIntFn setTargetFrameRate_ = nullptr;

    Il2CppQualityDiagnostics diagnostics_{};
};

} // namespace ugevr::il2cpp
