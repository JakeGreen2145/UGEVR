#include "Il2CppQualitySettingsBridge.h"
#include "Il2CppBridgeSupport.h"
#include <initializer_list>

namespace ugevr::il2cpp {

bool Il2CppQualitySettingsBridge::IsValidMsaaSamples(int32_t samples) noexcept {
    return samples == 0 || samples == 2 || samples == 4 || samples == 8;
}

Il2CppQualitySettingsBridge::~Il2CppQualitySettingsBridge() noexcept {
    if (initialized_ && IsOwnerThread()) {
        (void)Reset();
    }
    // Off-thread destruction intentionally avoids invoking Unity icalls on a non-owner thread.
    initialized_ = false;
    api_ = nullptr;
}

bool Il2CppQualitySettingsBridge::IsOwnerThread() const noexcept {
    return ownerThreadId_ != 0u && GetCurrentThreadId() == ownerThreadId_;
}

Il2CppQualityStatus Il2CppQualitySettingsBridge::Initialize(
    Il2CppRuntimeApi& runtimeApi,
    Il2CppQualityAbiMode abiOverride) noexcept {
    if (!runtimeApi.IsInitialized() || !runtimeApi.Module()) {
        return Il2CppQualityStatus::InvalidArgument;
    }
    if (static_cast<uint8_t>(abiOverride) > static_cast<uint8_t>(Il2CppQualityAbiMode::Marshalled6000)) {
        return Il2CppQualityStatus::InvalidValue;
    }

    if (initialized_) {
        if (!IsOwnerThread()) {
            return Il2CppQualityStatus::WrongThread;
        }
        const Il2CppQualityStatus resetSt = Reset();
        if (resetSt != Il2CppQualityStatus::Ok) {
            return resetSt;
        }
    }

    diagnostics_ = {};
    api_ = &runtimeApi;

    HMODULE mod = runtimeApi.Module();
    auto resolveIcall = reinterpret_cast<ResolveIcallFn>(GetProcAddress(mod, "il2cpp_resolve_icall"));
    diagnostics_.hasResolveIcallExport = (resolveIcall != nullptr);
    if (!resolveIcall) {
        api_ = nullptr;
        return Il2CppQualityStatus::MissingExport;
    }

    StaticIcalls calls(resolveIcall, abiOverride);
    diagnostics_.hasGetQualityLevel = calls.Bind(getQualityLevel_, "UnityEngine.QualitySettings::GetQualityLevel");
    diagnostics_.hasGetVSyncCount = calls.Bind(getVSyncCount_, "UnityEngine.QualitySettings::get_vSyncCount");
    diagnostics_.hasSetVSyncCount = calls.Bind(setVSyncCount_, "UnityEngine.QualitySettings::set_vSyncCount");
    diagnostics_.hasGetAntiAliasing = calls.Bind(getAntiAliasing_, "UnityEngine.QualitySettings::get_antiAliasing");
    diagnostics_.hasSetAntiAliasing = calls.Bind(setAntiAliasing_, "UnityEngine.QualitySettings::set_antiAliasing");
    diagnostics_.hasGetShadowDistance = calls.Bind(getShadowDistance_, "UnityEngine.QualitySettings::get_shadowDistance");
    diagnostics_.hasGetTargetFrameRate = calls.Bind(getTargetFrameRate_, "UnityEngine.Application::get_targetFrameRate");
    diagnostics_.hasSetTargetFrameRate = calls.Bind(setTargetFrameRate_, "UnityEngine.Application::set_targetFrameRate");
    diagnostics_.abiMode = calls.selected;
    diagnostics_.resolvedIcallCount = calls.count;

    diagnostics_.supportsTelemetry =
        diagnostics_.hasGetQualityLevel ||
        diagnostics_.hasGetVSyncCount ||
        diagnostics_.hasGetAntiAliasing ||
        diagnostics_.hasGetShadowDistance ||
        diagnostics_.hasGetTargetFrameRate;
    // QualitySettings.vSyncCount and QualitySettings.antiAliasing are per-quality-level in Unity,
    // so mutating them requires QualitySettings.GetQualityLevel to bind saved baselines safely.
    diagnostics_.supportsVSyncOverride =
        diagnostics_.hasGetQualityLevel && diagnostics_.hasGetVSyncCount && diagnostics_.hasSetVSyncCount;
    diagnostics_.supportsTargetFrameRateOverride =
        diagnostics_.hasGetTargetFrameRate && diagnostics_.hasSetTargetFrameRate;
    diagnostics_.supportsMsaaOverride =
        diagnostics_.hasGetQualityLevel && diagnostics_.hasGetAntiAliasing && diagnostics_.hasSetAntiAliasing;

    if (diagnostics_.resolvedIcallCount == 0u) {
        api_ = nullptr;
        return Il2CppQualityStatus::MissingExport;
    }

    ownerThreadId_ = GetCurrentThreadId();
    initialized_ = true;
    diagnostics_.initialized = true;
    diagnostics_.ownerThreadId = ownerThreadId_;
    return Il2CppQualityStatus::Ok;
}

Il2CppQualityStatus Il2CppQualitySettingsBridge::Reset() noexcept {
    if (!initialized_) {
        return Il2CppQualityStatus::Ok;
    }
    if (!IsOwnerThread()) {
        return Il2CppQualityStatus::WrongThread;
    }

    const Il2CppQualityStatus restoreSt = RestoreAll(nullptr);
    if (restoreSt != Il2CppQualityStatus::Ok) {
        // Fail closed: preserve remaining saved baselines and resolved icalls so caller can retry.
        return restoreSt;
    }

    getQualityLevel_ = nullptr;
    getVSyncCount_ = nullptr;
    setVSyncCount_ = nullptr;
    getAntiAliasing_ = nullptr;
    setAntiAliasing_ = nullptr;
    getShadowDistance_ = nullptr;
    getTargetFrameRate_ = nullptr;
    setTargetFrameRate_ = nullptr;

    api_ = nullptr;
    ownerThreadId_ = 0u;
    initialized_ = false;
    diagnostics_ = {};
    return Il2CppQualityStatus::Ok;
}

Il2CppQualityStatus Il2CppQualitySettingsBridge::ReadTelemetry(
    Il2CppQualityTelemetry* outTelemetry) noexcept {
    if (!outTelemetry) return Il2CppQualityStatus::InvalidArgument;
    *outTelemetry = {};
    if (!initialized_) return Il2CppQualityStatus::NotInitialized;
    if (!IsOwnerThread()) return Il2CppQualityStatus::WrongThread;
    if (!diagnostics_.supportsTelemetry) return Il2CppQualityStatus::MissingExport;

    Il2CppQualityTelemetry snap{};
    if (!ReadOptional(getQualityLevel_, snap.qualityLevel, snap.hasQualityLevel) ||
        !ReadOptional(getVSyncCount_, snap.vSyncCount, snap.hasVSyncCount) ||
        !ReadOptional(getAntiAliasing_, snap.antiAliasing, snap.hasAntiAliasing) ||
        !ReadOptional(getTargetFrameRate_, snap.targetFrameRate, snap.hasTargetFrameRate) ||
        !ReadOptional(getShadowDistance_, snap.shadowDistance, snap.hasShadowDistance)) {
        ++diagnostics_.readFaults;
        return Il2CppQualityStatus::ReadFault;
    }
    *outTelemetry = snap;
    diagnostics_.totalTelemetryReads++;
    return Il2CppQualityStatus::Ok;
}

Il2CppQualitySettingsBridge::Setting Il2CppQualitySettingsBridge::Describe(Key key) noexcept {
    auto& d = diagnostics_;
    if (key == Key::VSync)
        return {getVSyncCount_, setVSyncCount_, d.vSyncOverrideActive, d.originalVSyncCount,
                d.appliedVSyncCount, &d.originalVSyncQualityLevel};
    if (key == Key::Msaa)
        return {getAntiAliasing_, setAntiAliasing_, d.msaaOverrideActive, d.originalAntiAliasing,
                d.appliedAntiAliasing, &d.originalMsaaQualityLevel};
    // Application.targetFrameRate is independent of the active quality level.
    return {getTargetFrameRate_, setTargetFrameRate_, d.targetFrameRateOverrideActive,
            d.originalTargetFrameRate, d.appliedTargetFrameRate, nullptr};
}

Il2CppQualityStatus Il2CppQualitySettingsBridge::DisableFlatVSync() noexcept {
    return Apply(Key::VSync, 0);
}

Il2CppQualityStatus Il2CppQualitySettingsBridge::UncapTargetFrameRate() noexcept {
    return Apply(Key::TargetRate, -1);
}

Il2CppQualityStatus Il2CppQualitySettingsBridge::ApplyMsaaCap(int32_t maxSamples) noexcept {
    if (!IsValidMsaaSamples(maxSamples)) return Il2CppQualityStatus::InvalidValue;
    return Apply(Key::Msaa, maxSamples);
}

Il2CppQualityStatus Il2CppQualitySettingsBridge::Apply(Key key, int32_t value) noexcept {
    if (!initialized_) return Il2CppQualityStatus::NotInitialized;
    if (!IsOwnerThread()) return Il2CppQualityStatus::WrongThread;
    return Change(Describe(key), value, false, key == Key::Msaa);
}

Il2CppQualityStatus Il2CppQualitySettingsBridge::Change(
    Setting setting, int32_t value, bool restoring, bool capOnly) noexcept {
    using Status = Il2CppQualityStatus;
    if (!setting.read || !setting.write || (setting.level && !getQualityLevel_))
        return Status::MissingExport;
    auto fault = [this]() { ++diagnostics_.readFaults; return Status::ReadFault; };
    int32_t level = -1;
    if (setting.level) {
        if (!SehRead(&level, getQualityLevel_)) return fault();
        if (!restoring && level < 0) return Status::InvalidValue;
        if (setting.active && level != *setting.level) return Status::QualityLevelChanged;
    }

    const bool newlySaved = !setting.active;
    if (!restoring) {
        int32_t current;
        if (!SehRead(&current, setting.read)) return fault();
        if (current == value || (capOnly && current < value)) return Status::Ok;
        // Store the baseline before the setter can mutate and then fault.
        if (newlySaved) {
            setting.active = true;
            setting.original = current;
            if (setting.level) *setting.level = level;
        }
    }

    if (!SehInvoke(setting.write, value)) return fault();
    if (setting.level) {
        if (!SehRead(&level, getQualityLevel_)) return fault();
        if (level != *setting.level) return Status::QualityLevelChanged;
    }
    int32_t actual;
    if (!SehRead(&actual, setting.read)) return fault();
    if (actual != value) ++diagnostics_.verificationFailures;
    // Keep a failed restore retryable. A rejected first write needs no
    // restore only when read-back confirms the original is still in place.
    if (actual == setting.original && (restoring || newlySaved)) {
        setting.active = false;
        setting.original = setting.applied = 0;
        if (setting.level) *setting.level = -1;
    } else if (!restoring) {
        setting.applied = actual;
    }
    if (actual != value) return Status::WriteVerificationFailed;
    if (restoring) ++diagnostics_.totalRestorations;
    else ++diagnostics_.totalSettingWrites;
    return Status::Ok;
}

Il2CppQualityStatus Il2CppQualitySettingsBridge::RestoreAll(Il2CppQualityRestoreSummary* outSummary) noexcept {
    if (outSummary) *outSummary = {};
    if (!initialized_) return Il2CppQualityStatus::NotInitialized;
    if (!IsOwnerThread()) return Il2CppQualityStatus::WrongThread;
    Il2CppQualityRestoreSummary summary{};
    auto firstError = Il2CppQualityStatus::Ok;
    for (Key key : {Key::VSync, Key::TargetRate, Key::Msaa}) {
        auto setting = Describe(key);
        if (!setting.active) continue;
        ++summary.attemptedCount;
        const auto status = Change(setting, setting.original, true);
        if (status == Il2CppQualityStatus::Ok) ++summary.restoredCount;
        else {
            ++summary.failedCount;
            if (firstError == Il2CppQualityStatus::Ok) firstError = status;
        }
    }
    summary.remainingOverrideCount = ActiveOverrideCount();
    if (outSummary) *outSummary = summary;
    return firstError;
}

const char* Il2CppQualitySettingsBridge::StatusName(Il2CppQualityStatus status) noexcept {
    switch (status) {
    case Il2CppQualityStatus::Ok: return "Ok";
    case Il2CppQualityStatus::NotInitialized: return "NotInitialized";
    case Il2CppQualityStatus::WrongThread: return "WrongThread";
    case Il2CppQualityStatus::InvalidArgument: return "InvalidArgument";
    case Il2CppQualityStatus::InvalidValue: return "InvalidValue";
    case Il2CppQualityStatus::MissingExport: return "MissingExport";
    case Il2CppQualityStatus::ReadFault: return "ReadFault";
    case Il2CppQualityStatus::WriteVerificationFailed: return "WriteVerificationFailed";
    case Il2CppQualityStatus::QualityLevelChanged: return "QualityLevelChanged";
    default: return "Unknown";
    }
}

} // namespace ugevr::il2cpp
