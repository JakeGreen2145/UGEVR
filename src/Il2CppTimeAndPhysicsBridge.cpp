#include "Il2CppTimeAndPhysicsBridge.h"
#include "Il2CppBridgeSupport.h"

#include <cmath>

namespace ugevr::il2cpp {
namespace {

constexpr float kFixedDeltaVerifyTolerance = 1e-4f;

bool FloatClose(float a, float b) noexcept {
    return std::isfinite(a) && std::isfinite(b) && std::fabs(a - b) <= kFixedDeltaVerifyTolerance;
}

} // namespace

bool Il2CppTimeAndPhysicsBridge::IsValidFixedDeltaTime(float seconds) noexcept {
    return std::isfinite(seconds) &&
           seconds >= kMinFixedDeltaTimeSeconds &&
           seconds <= kMaxFixedDeltaTimeSeconds;
}

bool Il2CppTimeAndPhysicsBridge::IsValidRefreshHz(float refreshHz) noexcept {
    return std::isfinite(refreshHz) &&
           refreshHz >= kMinRefreshHz &&
           refreshHz <= kMaxRefreshHz;
}

Il2CppTimeAndPhysicsBridge::~Il2CppTimeAndPhysicsBridge() noexcept {
    if (initialized_ && IsOwnerThread()) {
        (void)Reset();
    }
    // Off-thread destruction intentionally avoids invoking Unity icalls on a non-owner thread.
    initialized_ = false;
    api_ = nullptr;
}

bool Il2CppTimeAndPhysicsBridge::IsOwnerThread() const noexcept {
    return ownerThreadId_ != 0u && GetCurrentThreadId() == ownerThreadId_;
}

Il2CppTimeStatus Il2CppTimeAndPhysicsBridge::Initialize(
    Il2CppRuntimeApi& runtimeApi,
    Il2CppTimeAbiMode abiOverride) noexcept {
    if (!runtimeApi.IsInitialized() || !runtimeApi.Module()) {
        return Il2CppTimeStatus::InvalidArgument;
    }
    if (static_cast<uint8_t>(abiOverride) > static_cast<uint8_t>(Il2CppTimeAbiMode::Marshalled6000)) {
        return Il2CppTimeStatus::InvalidValue;
    }

    if (initialized_) {
        if (!IsOwnerThread()) {
            return Il2CppTimeStatus::WrongThread;
        }
        const Il2CppTimeStatus resetSt = Reset();
        if (resetSt != Il2CppTimeStatus::Ok) {
            return resetSt;
        }
    }

    diagnostics_ = {};
    api_ = &runtimeApi;
    hasSavedOriginalFixedDeltaTime_ = false;
    savedOriginalFixedDeltaTime_ = 0.0f;
    lastAppliedFixedDeltaTime_ = 0.0f;

    HMODULE mod = runtimeApi.Module();
    auto resolveIcall = reinterpret_cast<ResolveIcallFn>(GetProcAddress(mod, "il2cpp_resolve_icall"));
    diagnostics_.hasResolveIcallExport = (resolveIcall != nullptr);
    if (!resolveIcall) {
        api_ = nullptr;
        return Il2CppTimeStatus::MissingExport;
    }

    StaticIcalls calls(resolveIcall, abiOverride);
    diagnostics_.hasGetDeltaTime = calls.Bind(getDeltaTime_, "UnityEngine.Time::get_deltaTime");
    diagnostics_.hasGetUnscaledDeltaTime = calls.Bind(getUnscaledDeltaTime_, "UnityEngine.Time::get_unscaledDeltaTime");
    diagnostics_.hasGetFixedDeltaTime = calls.Bind(getFixedDeltaTime_, "UnityEngine.Time::get_fixedDeltaTime");
    diagnostics_.hasSetFixedDeltaTime = calls.Bind(setFixedDeltaTime_, "UnityEngine.Time::set_fixedDeltaTime");
    diagnostics_.hasGetTimeScale = calls.Bind(getTimeScale_, "UnityEngine.Time::get_timeScale");
    diagnostics_.hasGetFrameCount = calls.Bind(getFrameCount_, "UnityEngine.Time::get_frameCount");
    diagnostics_.abiMode = calls.selected;
    diagnostics_.resolvedIcallCount = calls.count;

    diagnostics_.supportsTelemetry =
        diagnostics_.hasGetDeltaTime ||
        diagnostics_.hasGetUnscaledDeltaTime ||
        diagnostics_.hasGetFixedDeltaTime ||
        diagnostics_.hasGetTimeScale ||
        diagnostics_.hasGetFrameCount;

    diagnostics_.supportsReversibleFixedDeltaTime =
        diagnostics_.hasGetFixedDeltaTime && diagnostics_.hasSetFixedDeltaTime;

    if (!diagnostics_.supportsTelemetry && !diagnostics_.supportsReversibleFixedDeltaTime) {
        api_ = nullptr;
        return Il2CppTimeStatus::MissingExport;
    }

    ownerThreadId_ = GetCurrentThreadId();
    initialized_ = true;
    diagnostics_.initialized = true;
    diagnostics_.ownerThreadId = ownerThreadId_;
    return Il2CppTimeStatus::Ok;
}

Il2CppTimeStatus Il2CppTimeAndPhysicsBridge::Reset() noexcept {
    if (!initialized_) {
        return Il2CppTimeStatus::Ok;
    }
    if (!IsOwnerThread()) {
        return Il2CppTimeStatus::WrongThread;
    }

    const Il2CppTimeStatus restoreSt = RestoreFixedDeltaTime();
    if (restoreSt != Il2CppTimeStatus::Ok) {
        // Fail closed: keep initialized_, icalls, and savedOriginalFixedDeltaTime_ for retry.
        return restoreSt;
    }

    api_ = nullptr;
    initialized_ = false;
    ownerThreadId_ = 0u;
    hasSavedOriginalFixedDeltaTime_ = false;
    savedOriginalFixedDeltaTime_ = 0.0f;
    lastAppliedFixedDeltaTime_ = 0.0f;
    getDeltaTime_ = nullptr;
    getUnscaledDeltaTime_ = nullptr;
    getFixedDeltaTime_ = nullptr;
    setFixedDeltaTime_ = nullptr;
    getTimeScale_ = nullptr;
    getFrameCount_ = nullptr;
    diagnostics_ = {};
    return Il2CppTimeStatus::Ok;
}

Il2CppTimeStatus Il2CppTimeAndPhysicsBridge::ReadTelemetry(Il2CppTimeTelemetry* outTelemetry) noexcept {
    if (!outTelemetry) return Il2CppTimeStatus::InvalidArgument;
    *outTelemetry = {};
    if (!initialized_) return Il2CppTimeStatus::NotInitialized;
    if (!IsOwnerThread()) return Il2CppTimeStatus::WrongThread;
    if (!diagnostics_.supportsTelemetry) return Il2CppTimeStatus::MissingExport;

    Il2CppTimeTelemetry snap{};
    if (!ReadOptional(getDeltaTime_, snap.deltaTime, snap.hasDeltaTime) ||
        !ReadOptional(getUnscaledDeltaTime_, snap.unscaledDeltaTime, snap.hasUnscaledDeltaTime) ||
        !ReadOptional(getFixedDeltaTime_, snap.fixedDeltaTime, snap.hasFixedDeltaTime) ||
        !ReadOptional(getTimeScale_, snap.timeScale, snap.hasTimeScale) ||
        !ReadOptional(getFrameCount_, snap.frameCount, snap.hasFrameCount)) {
        ++diagnostics_.readFaults;
        return Il2CppTimeStatus::ReadFault;
    }
    *outTelemetry = snap;
    diagnostics_.totalTelemetryReads++;
    return Il2CppTimeStatus::Ok;
}

Il2CppTimeStatus Il2CppTimeAndPhysicsBridge::ApplyFixedDeltaTime(float targetSeconds) noexcept {
    if (!IsValidFixedDeltaTime(targetSeconds)) {
        return Il2CppTimeStatus::InvalidValue;
    }
    if (!initialized_) return Il2CppTimeStatus::NotInitialized;
    if (!IsOwnerThread()) return Il2CppTimeStatus::WrongThread;
    if (!diagnostics_.supportsReversibleFixedDeltaTime) {
        return Il2CppTimeStatus::MissingExport;
    }

    bool newlyRecorded = false;
    float original = savedOriginalFixedDeltaTime_;
    if (!hasSavedOriginalFixedDeltaTime_) {
        if (!SehRead(&original, getFixedDeltaTime_)) {
            diagnostics_.readFaults++;
            return Il2CppTimeStatus::ReadFault;
        }
        if (!std::isfinite(original) || original <= 0.0f) {
            return Il2CppTimeStatus::InvalidValue;
        }
        // Record original game fixedDeltaTime BEFORE any mutation.
        savedOriginalFixedDeltaTime_ = original;
        hasSavedOriginalFixedDeltaTime_ = true;
        diagnostics_.overrideActive = true;
        diagnostics_.originalFixedDeltaTime = original;
        newlyRecorded = true;
    }

    if (!SehInvoke(setFixedDeltaTime_, targetSeconds)) {
        diagnostics_.readFaults++;
        return Il2CppTimeStatus::ReadFault;
    }

    float readBack = 0.0f;
    if (!SehRead(&readBack, getFixedDeltaTime_)) {
        diagnostics_.readFaults++;
        return Il2CppTimeStatus::ReadFault;
    }

    if (!FloatClose(readBack, targetSeconds)) {
        diagnostics_.verificationFailures++;
        if (newlyRecorded && readBack == original) {
            // Setter rejected cleanly leaving the exact unchanged baseline -> release newly recorded override state.
            hasSavedOriginalFixedDeltaTime_ = false;
            savedOriginalFixedDeltaTime_ = 0.0f;
            diagnostics_.overrideActive = false;
            diagnostics_.originalFixedDeltaTime = 0.0f;
        }
        return Il2CppTimeStatus::WriteVerificationFailed;
    }

    lastAppliedFixedDeltaTime_ = readBack;
    diagnostics_.overrideActive = true;
    diagnostics_.originalFixedDeltaTime = savedOriginalFixedDeltaTime_;
    diagnostics_.appliedFixedDeltaTime = readBack;
    diagnostics_.totalFixedDeltaWrites++;
    return Il2CppTimeStatus::Ok;
}

Il2CppTimeStatus Il2CppTimeAndPhysicsBridge::ApplyRefreshRateHz(float refreshHz) noexcept {
    if (!IsValidRefreshHz(refreshHz)) {
        return Il2CppTimeStatus::InvalidValue;
    }
    float targetSeconds = 1.0f / refreshHz;
    if (targetSeconds < kMinFixedDeltaTimeSeconds) {
        targetSeconds = kMinFixedDeltaTimeSeconds;
    } else if (targetSeconds > kMaxFixedDeltaTimeSeconds) {
        targetSeconds = kMaxFixedDeltaTimeSeconds;
    }
    return ApplyFixedDeltaTime(targetSeconds);
}

Il2CppTimeStatus Il2CppTimeAndPhysicsBridge::RestoreFixedDeltaTime() noexcept {
    if (!initialized_) return Il2CppTimeStatus::NotInitialized;
    if (!IsOwnerThread()) return Il2CppTimeStatus::WrongThread;
    if (!hasSavedOriginalFixedDeltaTime_) {
        return Il2CppTimeStatus::Ok;
    }
    if (!diagnostics_.supportsReversibleFixedDeltaTime) {
        return Il2CppTimeStatus::MissingExport;
    }

    if (!SehInvoke(setFixedDeltaTime_, savedOriginalFixedDeltaTime_)) {
        diagnostics_.readFaults++;
        return Il2CppTimeStatus::ReadFault;
    }

    float readBack = 0.0f;
    if (!SehRead(&readBack, getFixedDeltaTime_)) {
        diagnostics_.readFaults++;
        return Il2CppTimeStatus::ReadFault;
    }

    if (readBack != savedOriginalFixedDeltaTime_) {
        diagnostics_.verificationFailures++;
        // Retain savedOriginalFixedDeltaTime_ so caller can retry restoration cleanly.
        return Il2CppTimeStatus::WriteVerificationFailed;
    }

    hasSavedOriginalFixedDeltaTime_ = false;
    savedOriginalFixedDeltaTime_ = 0.0f;
    lastAppliedFixedDeltaTime_ = 0.0f;
    diagnostics_.overrideActive = false;
    diagnostics_.originalFixedDeltaTime = 0.0f;
    diagnostics_.appliedFixedDeltaTime = 0.0f;
    diagnostics_.totalRestorations++;
    return Il2CppTimeStatus::Ok;
}

const char* Il2CppTimeAndPhysicsBridge::StatusName(Il2CppTimeStatus status) noexcept {
    switch (status) {
    case Il2CppTimeStatus::Ok: return "Ok";
    case Il2CppTimeStatus::NotInitialized: return "NotInitialized";
    case Il2CppTimeStatus::WrongThread: return "WrongThread";
    case Il2CppTimeStatus::InvalidArgument: return "InvalidArgument";
    case Il2CppTimeStatus::InvalidValue: return "InvalidValue";
    case Il2CppTimeStatus::MissingExport: return "MissingExport";
    case Il2CppTimeStatus::ReadFault: return "ReadFault";
    case Il2CppTimeStatus::WriteVerificationFailed: return "WriteVerificationFailed";
    default: return "Unknown";
    }
}

} // namespace ugevr::il2cpp
