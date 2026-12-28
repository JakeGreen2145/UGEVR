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
    getQualityLevel_ = nullptr;
    getVSyncCount_ = nullptr;
    setVSyncCount_ = nullptr;
    getAntiAliasing_ = nullptr;
    setAntiAliasing_ = nullptr;
    getShadowDistance_ = nullptr;
    getTargetFrameRate_ = nullptr;
    setTargetFrameRate_ = nullptr;

    HMODULE mod = runtimeApi.Module();
    auto resolveIcall = reinterpret_cast<ResolveIcallFn>(GetProcAddress(mod, "il2cpp_resolve_icall"));
    diagnostics_.hasResolveIcallExport = (resolveIcall != nullptr);
    if (!resolveIcall) {
        api_ = nullptr;
        return Il2CppQualityStatus::MissingExport;
    }

    // Probe Unity 6000 _Injected variants and standard Unity 2018-2023 direct icalls.
    auto getQualityLevel6000 = ResolveSingle<GetIntFn>(resolveIcall, "UnityEngine.QualitySettings::GetQualityLevel_Injected");
    auto getVSync6000 = ResolveSingle<GetIntFn>(resolveIcall, "UnityEngine.QualitySettings::get_vSyncCount_Injected");
    auto setVSync6000 = ResolveSingle<SetIntFn>(resolveIcall, "UnityEngine.QualitySettings::set_vSyncCount_Injected");
    auto getAa6000 = ResolveSingle<GetIntFn>(resolveIcall, "UnityEngine.QualitySettings::get_antiAliasing_Injected");
    auto setAa6000 = ResolveSingle<SetIntFn>(resolveIcall, "UnityEngine.QualitySettings::set_antiAliasing_Injected");
    auto getShadow6000 = ResolveSingle<GetFloatFn>(resolveIcall, "UnityEngine.QualitySettings::get_shadowDistance_Injected");
    auto getFps6000 = ResolveSingle<GetIntFn>(resolveIcall, "UnityEngine.Application::get_targetFrameRate_Injected");
    auto setFps6000 = ResolveSingle<SetIntFn>(resolveIcall, "UnityEngine.Application::set_targetFrameRate_Injected");

    auto getQualityLevelDirect = ResolveSingle<GetIntFn>(resolveIcall, "UnityEngine.QualitySettings::GetQualityLevel");
    auto getVSyncDirect = ResolveSingle<GetIntFn>(resolveIcall, "UnityEngine.QualitySettings::get_vSyncCount");
    auto setVSyncDirect = ResolveSingle<SetIntFn>(resolveIcall, "UnityEngine.QualitySettings::set_vSyncCount");
    auto getAaDirect = ResolveSingle<GetIntFn>(resolveIcall, "UnityEngine.QualitySettings::get_antiAliasing");
    auto setAaDirect = ResolveSingle<SetIntFn>(resolveIcall, "UnityEngine.QualitySettings::set_antiAliasing");
    auto getShadowDirect = ResolveSingle<GetFloatFn>(resolveIcall, "UnityEngine.QualitySettings::get_shadowDistance");
    auto getFpsDirect = ResolveSingle<GetIntFn>(resolveIcall, "UnityEngine.Application::get_targetFrameRate");
    auto setFpsDirect = ResolveSingle<SetIntFn>(resolveIcall, "UnityEngine.Application::set_targetFrameRate");

    const uint32_t injectedHits =
        (getQualityLevel6000 ? 1u : 0u) +
        (getVSync6000 ? 1u : 0u) +
        (setVSync6000 ? 1u : 0u) +
        (getAa6000 ? 1u : 0u) +
        (setAa6000 ? 1u : 0u) +
        (getShadow6000 ? 1u : 0u) +
        (getFps6000 ? 1u : 0u) +
        (setFps6000 ? 1u : 0u);

    const uint32_t directHits =
        (getQualityLevelDirect ? 1u : 0u) +
        (getVSyncDirect ? 1u : 0u) +
        (setVSyncDirect ? 1u : 0u) +
        (getAaDirect ? 1u : 0u) +
        (setAaDirect ? 1u : 0u) +
        (getShadowDirect ? 1u : 0u) +
        (getFpsDirect ? 1u : 0u) +
        (setFpsDirect ? 1u : 0u);

    Il2CppQualityAbiMode selectedMode = abiOverride;
    if (selectedMode == Il2CppQualityAbiMode::Unknown) {
        if (injectedHits > 0u) {
            selectedMode = Il2CppQualityAbiMode::Marshalled6000;
        } else if (directHits > 0u) {
            selectedMode = Il2CppQualityAbiMode::Direct2018To2023;
        } else {
            api_ = nullptr;
            return Il2CppQualityStatus::MissingExport;
        }
    }

    if (selectedMode == Il2CppQualityAbiMode::Marshalled6000) {
        getQualityLevel_ = getQualityLevel6000 ? getQualityLevel6000 : getQualityLevelDirect;
        getVSyncCount_ = getVSync6000 ? getVSync6000 : getVSyncDirect;
        setVSyncCount_ = setVSync6000 ? setVSync6000 : setVSyncDirect;
        getAntiAliasing_ = getAa6000 ? getAa6000 : getAaDirect;
        setAntiAliasing_ = setAa6000 ? setAa6000 : setAaDirect;
        getShadowDistance_ = getShadow6000 ? getShadow6000 : getShadowDirect;
        getTargetFrameRate_ = getFps6000 ? getFps6000 : getFpsDirect;
        setTargetFrameRate_ = setFps6000 ? setFps6000 : setFpsDirect;
    } else {
        getQualityLevel_ = getQualityLevelDirect;
        getVSyncCount_ = getVSyncDirect;
        setVSyncCount_ = setVSyncDirect;
        getAntiAliasing_ = getAaDirect;
        setAntiAliasing_ = setAaDirect;
        getShadowDistance_ = getShadowDirect;
        getTargetFrameRate_ = getFpsDirect;
        setTargetFrameRate_ = setFpsDirect;
    }

    diagnostics_.abiMode = selectedMode;
    diagnostics_.hasGetQualityLevel = (getQualityLevel_ != nullptr);
    diagnostics_.hasGetVSyncCount = (getVSyncCount_ != nullptr);
    diagnostics_.hasSetVSyncCount = (setVSyncCount_ != nullptr);
    diagnostics_.hasGetAntiAliasing = (getAntiAliasing_ != nullptr);
    diagnostics_.hasSetAntiAliasing = (setAntiAliasing_ != nullptr);
    diagnostics_.hasGetShadowDistance = (getShadowDistance_ != nullptr);
    diagnostics_.hasGetTargetFrameRate = (getTargetFrameRate_ != nullptr);
    diagnostics_.hasSetTargetFrameRate = (setTargetFrameRate_ != nullptr);

    diagnostics_.resolvedIcallCount =
        (diagnostics_.hasGetQualityLevel ? 1u : 0u) +
        (diagnostics_.hasGetVSyncCount ? 1u : 0u) +
        (diagnostics_.hasSetVSyncCount ? 1u : 0u) +
        (diagnostics_.hasGetAntiAliasing ? 1u : 0u) +
        (diagnostics_.hasSetAntiAliasing ? 1u : 0u) +
        (diagnostics_.hasGetShadowDistance ? 1u : 0u) +
        (diagnostics_.hasGetTargetFrameRate ? 1u : 0u) +
        (diagnostics_.hasSetTargetFrameRate ? 1u : 0u);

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
    if (getQualityLevel_) {
        if (!SehRead(&snap.qualityLevel, getQualityLevel_)) {
            diagnostics_.readFaults++;
            return Il2CppQualityStatus::ReadFault;
        }
        snap.hasQualityLevel = true;
    }
    if (getVSyncCount_) {
        if (!SehRead(&snap.vSyncCount, getVSyncCount_)) {
            diagnostics_.readFaults++;
            return Il2CppQualityStatus::ReadFault;
        }
        snap.hasVSyncCount = true;
    }
    if (getAntiAliasing_) {
        if (!SehRead(&snap.antiAliasing, getAntiAliasing_)) {
            diagnostics_.readFaults++;
            return Il2CppQualityStatus::ReadFault;
        }
        snap.hasAntiAliasing = true;
    }
    if (getTargetFrameRate_) {
        if (!SehRead(&snap.targetFrameRate, getTargetFrameRate_)) {
            diagnostics_.readFaults++;
            return Il2CppQualityStatus::ReadFault;
        }
        snap.hasTargetFrameRate = true;
    }
    if (getShadowDistance_) {
        if (!SehRead(&snap.shadowDistance, getShadowDistance_)) {
            diagnostics_.readFaults++;
            return Il2CppQualityStatus::ReadFault;
        }
        snap.hasShadowDistance = true;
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
