#pragma once

#include "Il2CppRuntimeApi.h"

#include <cstdint>

namespace ugevr::il2cpp {

enum class Il2CppTimeAbiMode : uint8_t {
    Unknown = 0,
    Direct2018To2023 = 1,
    Marshalled6000 = 2,
};

enum class Il2CppTimeStatus : int32_t {
    Ok = 0,
    NotInitialized = 1,
    WrongThread = 2,
    InvalidArgument = 3,
    InvalidValue = 4,
    MissingExport = 5,
    ReadFault = 6,
    WriteVerificationFailed = 7,
};

struct Il2CppTimeTelemetry {
    float deltaTime = 0.0f;
    float unscaledDeltaTime = 0.0f;
    float fixedDeltaTime = 0.0f;
    float timeScale = 0.0f;
    int32_t frameCount = 0;
    bool hasDeltaTime = false;
    bool hasUnscaledDeltaTime = false;
    bool hasFixedDeltaTime = false;
    bool hasTimeScale = false;
    bool hasFrameCount = false;
};

struct Il2CppTimeDiagnostics {
    Il2CppTimeAbiMode abiMode = Il2CppTimeAbiMode::Unknown;
    bool initialized = false;
    uint32_t ownerThreadId = 0u;
    bool hasResolveIcallExport = false;
    bool hasGetDeltaTime = false;
    bool hasGetUnscaledDeltaTime = false;
    bool hasGetFixedDeltaTime = false;
    bool hasSetFixedDeltaTime = false;
    bool hasGetTimeScale = false;
    bool hasGetFrameCount = false;
    bool supportsTelemetry = false;
    bool supportsReversibleFixedDeltaTime = false;
    bool overrideActive = false;
    uint32_t resolvedIcallCount = 0u;
    float originalFixedDeltaTime = 0.0f;
    float appliedFixedDeltaTime = 0.0f;
    uint64_t totalTelemetryReads = 0ull;
    uint64_t totalFixedDeltaWrites = 0ull;
    uint64_t totalRestorations = 0ull;
    uint64_t readFaults = 0ull;
    uint64_t verificationFailures = 0ull;
};

// Native IL2CPP UnityEngine.Time telemetry & reversible VR-refresh-aligned fixedDeltaTime bridge.
// Eliminates 50 Hz -> 90/120 Hz physics judder in stripped IL2CPP Unity games with:
//   - SEH-guarded UnityEngine.Time icall reads/writes across Unity 2018-2023 & Unity 6000 _Injected,
//   - Strict finite positive bounds [1/240s, 1/30s] (30 Hz..240 Hz),
//   - Record-before-mutate transactional restore back to exact original game fixedDeltaTime
//     with read-back verification and fail-closed Reset() retry custody,
//   - Owner-thread enforcement (WrongThread), fail-closed stripped-icall diagnostics,
//     and 0 heap allocations on all steady-state calls.
class Il2CppTimeAndPhysicsBridge final {
public:
    static constexpr float kMinFixedDeltaTimeSeconds = 1.0f / 240.0f;
    static constexpr float kMaxFixedDeltaTimeSeconds = 1.0f / 30.0f;
    static constexpr float kMinRefreshHz = 30.0f;
    static constexpr float kMaxRefreshHz = 240.0f;

    Il2CppTimeAndPhysicsBridge() = default;
    ~Il2CppTimeAndPhysicsBridge() noexcept;
    Il2CppTimeAndPhysicsBridge(const Il2CppTimeAndPhysicsBridge&) = delete;
    Il2CppTimeAndPhysicsBridge& operator=(const Il2CppTimeAndPhysicsBridge&) = delete;

    Il2CppTimeStatus Initialize(
        Il2CppRuntimeApi& runtimeApi,
        Il2CppTimeAbiMode abiOverride = Il2CppTimeAbiMode::Unknown) noexcept;

    // Restores any active fixedDeltaTime override and releases bridge state.
    // Fails closed on WrongThread or when RestoreFixedDeltaTime() fails (preserving
    // original fixedDeltaTime and resolved icalls so the caller can retry safely).
    Il2CppTimeStatus Reset() noexcept;

    bool IsInitialized() const noexcept { return initialized_; }
    uint32_t OwnerThreadId() const noexcept { return ownerThreadId_; }
    Il2CppTimeAbiMode AbiMode() const noexcept { return diagnostics_.abiMode; }
    bool IsOverrideActive() const noexcept { return hasSavedOriginalFixedDeltaTime_; }
    const Il2CppTimeDiagnostics& Diagnostics() const noexcept { return diagnostics_; }

    // Reads live UnityEngine.Time telemetry (deltaTime, unscaledDeltaTime, fixedDeltaTime,
    // timeScale, frameCount) via SEH-guarded icalls with 0 heap allocations.
    Il2CppTimeStatus ReadTelemetry(Il2CppTimeTelemetry* outTelemetry) noexcept;

    // Reversibly applies a VR-refresh-aligned Time.fixedDeltaTime bounded strictly within
    // [1/240s, 1/30s]. Records original game fixedDeltaTime BEFORE mutation and verifies read-back.
    Il2CppTimeStatus ApplyFixedDeltaTime(float targetSeconds) noexcept;

    // Convenience helper converting an HMD refresh rate in [30 Hz, 240 Hz] to 1.0f / refreshHz
    // and applying it reversibly via ApplyFixedDeltaTime().
    Il2CppTimeStatus ApplyRefreshRateHz(float refreshHz) noexcept;

    // Restores Time.fixedDeltaTime back to the exact original game value recorded prior to the
    // first override, verifying read-back before clearing override custody. Idempotent when inactive.
    Il2CppTimeStatus RestoreFixedDeltaTime() noexcept;

    static bool IsValidFixedDeltaTime(float seconds) noexcept;
    static bool IsValidRefreshHz(float refreshHz) noexcept;
    static const char* StatusName(Il2CppTimeStatus status) noexcept;

private:
    using ResolveIcallFn = void* (*)(const char*);
    using GetFloatFn = float (*)();
    using SetFloatFn = void (*)(float);
    using GetIntFn = int32_t (*)();

    bool IsOwnerThread() const noexcept;

    Il2CppRuntimeApi* api_ = nullptr;
    bool initialized_ = false;
    uint32_t ownerThreadId_ = 0u;

    bool hasSavedOriginalFixedDeltaTime_ = false;
    float savedOriginalFixedDeltaTime_ = 0.0f;
    float lastAppliedFixedDeltaTime_ = 0.0f;

    GetFloatFn getDeltaTime_ = nullptr;
    GetFloatFn getUnscaledDeltaTime_ = nullptr;
    GetFloatFn getFixedDeltaTime_ = nullptr;
    SetFloatFn setFixedDeltaTime_ = nullptr;
    GetFloatFn getTimeScale_ = nullptr;
    GetIntFn getFrameCount_ = nullptr;

    Il2CppTimeDiagnostics diagnostics_{};
};

} // namespace ugevr::il2cpp
