#include "Il2CppTimeAndPhysicsBridge.h"

#include <cmath>

namespace ugevr::il2cpp {
namespace {

constexpr float kFixedDeltaVerifyTolerance = 1e-4f;

template <typename FnPtr>
FnPtr ResolveSingle(void* (*resolver)(const char*), const char* name) noexcept {
    if (!resolver || !name) return nullptr;
    void* fn = resolver(name);
    return fn ? reinterpret_cast<FnPtr>(fn) : nullptr;
}

int SehFilter(unsigned long code) noexcept {
    return (code == EXCEPTION_ACCESS_VIOLATION ||
            code == EXCEPTION_IN_PAGE_ERROR ||
            code == EXCEPTION_DATATYPE_MISALIGNMENT)
        ? EXCEPTION_EXECUTE_HANDLER
        : EXCEPTION_CONTINUE_SEARCH;
}

bool SehGetFloat(float (*fn)(), float* outVal) noexcept {
    *outVal = 0.0f;
    __try {
        *outVal = fn();
        return true;
    } __except (SehFilter(GetExceptionCode())) {
        *outVal = 0.0f;
        return false;
    }
}

bool SehSetFloat(void (*fn)(float), float val) noexcept {
    __try {
        fn(val);
        return true;
    } __except (SehFilter(GetExceptionCode())) {
        return false;
    }
}

bool SehGetInt(int32_t (*fn)(), int32_t* outVal) noexcept {
    *outVal = 0;
    __try {
        *outVal = fn();
        return true;
    } __except (SehFilter(GetExceptionCode())) {
        *outVal = 0;
        return false;
    }
}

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
    getDeltaTime_ = nullptr;
    getUnscaledDeltaTime_ = nullptr;
    getFixedDeltaTime_ = nullptr;
    setFixedDeltaTime_ = nullptr;
    getTimeScale_ = nullptr;
    getFrameCount_ = nullptr;

    HMODULE mod = runtimeApi.Module();
    auto resolveIcall = reinterpret_cast<ResolveIcallFn>(GetProcAddress(mod, "il2cpp_resolve_icall"));
    diagnostics_.hasResolveIcallExport = (resolveIcall != nullptr);
    if (!resolveIcall) {
        api_ = nullptr;
        return Il2CppTimeStatus::MissingExport;
    }

    // Probe Unity 6000 _Injected variants and standard static UnityEngine.Time icalls.
    auto getDelta6000 = ResolveSingle<GetFloatFn>(resolveIcall, "UnityEngine.Time::get_deltaTime_Injected");
    auto getUnscaled6000 = ResolveSingle<GetFloatFn>(resolveIcall, "UnityEngine.Time::get_unscaledDeltaTime_Injected");
    auto getFixed6000 = ResolveSingle<GetFloatFn>(resolveIcall, "UnityEngine.Time::get_fixedDeltaTime_Injected");
    auto setFixed6000 = ResolveSingle<SetFloatFn>(resolveIcall, "UnityEngine.Time::set_fixedDeltaTime_Injected");
    auto getTimeScale6000 = ResolveSingle<GetFloatFn>(resolveIcall, "UnityEngine.Time::get_timeScale_Injected");
    auto getFrameCount6000 = ResolveSingle<GetIntFn>(resolveIcall, "UnityEngine.Time::get_frameCount_Injected");

    auto getDeltaDirect = ResolveSingle<GetFloatFn>(resolveIcall, "UnityEngine.Time::get_deltaTime");
    auto getUnscaledDirect = ResolveSingle<GetFloatFn>(resolveIcall, "UnityEngine.Time::get_unscaledDeltaTime");
    auto getFixedDirect = ResolveSingle<GetFloatFn>(resolveIcall, "UnityEngine.Time::get_fixedDeltaTime");
    auto setFixedDirect = ResolveSingle<SetFloatFn>(resolveIcall, "UnityEngine.Time::set_fixedDeltaTime");
    auto getTimeScaleDirect = ResolveSingle<GetFloatFn>(resolveIcall, "UnityEngine.Time::get_timeScale");
    auto getFrameCountDirect = ResolveSingle<GetIntFn>(resolveIcall, "UnityEngine.Time::get_frameCount");

    const uint32_t injectedHits =
        (getDelta6000 ? 1u : 0u) +
        (getUnscaled6000 ? 1u : 0u) +
        (getFixed6000 ? 1u : 0u) +
        (setFixed6000 ? 1u : 0u) +
        (getTimeScale6000 ? 1u : 0u) +
        (getFrameCount6000 ? 1u : 0u);

    const uint32_t directHits =
        (getDeltaDirect ? 1u : 0u) +
        (getUnscaledDirect ? 1u : 0u) +
        (getFixedDirect ? 1u : 0u) +
        (setFixedDirect ? 1u : 0u) +
        (getTimeScaleDirect ? 1u : 0u) +
        (getFrameCountDirect ? 1u : 0u);

    Il2CppTimeAbiMode selectedMode = abiOverride;
    if (selectedMode == Il2CppTimeAbiMode::Unknown) {
        if (injectedHits > 0u) {
            selectedMode = Il2CppTimeAbiMode::Marshalled6000;
        } else if (directHits > 0u) {
            selectedMode = Il2CppTimeAbiMode::Direct2018To2023;
        }
    }

    if (selectedMode == Il2CppTimeAbiMode::Unknown) {
        api_ = nullptr;
        return Il2CppTimeStatus::MissingExport;
    }

    diagnostics_.abiMode = selectedMode;
    if (selectedMode == Il2CppTimeAbiMode::Marshalled6000) {
        // On Unity 6000, prefer _Injected variants when exported and fall back to standard
        // static primitive Time icalls where Unity 6000 retains the unsuffixed static symbol.
        getDeltaTime_ = getDelta6000 ? getDelta6000 : getDeltaDirect;
        getUnscaledDeltaTime_ = getUnscaled6000 ? getUnscaled6000 : getUnscaledDirect;
        getFixedDeltaTime_ = getFixed6000 ? getFixed6000 : getFixedDirect;
        setFixedDeltaTime_ = setFixed6000 ? setFixed6000 : setFixedDirect;
        getTimeScale_ = getTimeScale6000 ? getTimeScale6000 : getTimeScaleDirect;
        getFrameCount_ = getFrameCount6000 ? getFrameCount6000 : getFrameCountDirect;
    } else {
        getDeltaTime_ = getDeltaDirect;
        getUnscaledDeltaTime_ = getUnscaledDirect;
        getFixedDeltaTime_ = getFixedDirect;
        setFixedDeltaTime_ = setFixedDirect;
        getTimeScale_ = getTimeScaleDirect;
        getFrameCount_ = getFrameCountDirect;
    }

    diagnostics_.hasGetDeltaTime = (getDeltaTime_ != nullptr);
    diagnostics_.hasGetUnscaledDeltaTime = (getUnscaledDeltaTime_ != nullptr);
    diagnostics_.hasGetFixedDeltaTime = (getFixedDeltaTime_ != nullptr);
    diagnostics_.hasSetFixedDeltaTime = (setFixedDeltaTime_ != nullptr);
    diagnostics_.hasGetTimeScale = (getTimeScale_ != nullptr);
    diagnostics_.hasGetFrameCount = (getFrameCount_ != nullptr);

    uint32_t count = 0u;
    if (diagnostics_.hasGetDeltaTime) ++count;
    if (diagnostics_.hasGetUnscaledDeltaTime) ++count;
    if (diagnostics_.hasGetFixedDeltaTime) ++count;
    if (diagnostics_.hasSetFixedDeltaTime) ++count;
    if (diagnostics_.hasGetTimeScale) ++count;
    if (diagnostics_.hasGetFrameCount) ++count;
    diagnostics_.resolvedIcallCount = count;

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
    if (!initialized_) {
        *outTelemetry = {};
        return Il2CppTimeStatus::NotInitialized;
    }
    if (!IsOwnerThread()) {
        *outTelemetry = {};
        return Il2CppTimeStatus::WrongThread;
    }
    if (!diagnostics_.supportsTelemetry) {
        *outTelemetry = {};
        return Il2CppTimeStatus::MissingExport;
    }

    Il2CppTimeTelemetry snap{};
    if (getDeltaTime_) {
        if (!SehGetFloat(getDeltaTime_, &snap.deltaTime)) {
            *outTelemetry = {};
            diagnostics_.readFaults++;
            return Il2CppTimeStatus::ReadFault;
        }
        snap.hasDeltaTime = true;
    }
    if (getUnscaledDeltaTime_) {
        if (!SehGetFloat(getUnscaledDeltaTime_, &snap.unscaledDeltaTime)) {
            *outTelemetry = {};
            diagnostics_.readFaults++;
            return Il2CppTimeStatus::ReadFault;
        }
        snap.hasUnscaledDeltaTime = true;
    }
    if (getFixedDeltaTime_) {
        if (!SehGetFloat(getFixedDeltaTime_, &snap.fixedDeltaTime)) {
            *outTelemetry = {};
            diagnostics_.readFaults++;
            return Il2CppTimeStatus::ReadFault;
        }
        snap.hasFixedDeltaTime = true;
    }
    if (getTimeScale_) {
        if (!SehGetFloat(getTimeScale_, &snap.timeScale)) {
            *outTelemetry = {};
            diagnostics_.readFaults++;
            return Il2CppTimeStatus::ReadFault;
        }
        snap.hasTimeScale = true;
    }
    if (getFrameCount_) {
        if (!SehGetInt(getFrameCount_, &snap.frameCount)) {
            *outTelemetry = {};
            diagnostics_.readFaults++;
            return Il2CppTimeStatus::ReadFault;
        }
        snap.hasFrameCount = true;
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
        if (!SehGetFloat(getFixedDeltaTime_, &original)) {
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

    if (!SehSetFloat(setFixedDeltaTime_, targetSeconds)) {
        diagnostics_.readFaults++;
        return Il2CppTimeStatus::ReadFault;
    }

    float readBack = 0.0f;
    if (!SehGetFloat(getFixedDeltaTime_, &readBack)) {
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

    if (!SehSetFloat(setFixedDeltaTime_, savedOriginalFixedDeltaTime_)) {
        diagnostics_.readFaults++;
        return Il2CppTimeStatus::ReadFault;
    }

    float readBack = 0.0f;
    if (!SehGetFloat(getFixedDeltaTime_, &readBack)) {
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
