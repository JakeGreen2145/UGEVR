#include "Il2CppQualitySettingsBridge.h"

namespace ugevr::il2cpp {
namespace {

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

bool SehSetInt(void (*fn)(int32_t), int32_t val) noexcept {
    __try {
        fn(val);
        return true;
    } __except (SehFilter(GetExceptionCode())) {
        return false;
    }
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

} // namespace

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
    hasSavedOriginalVSync_ = false;
    savedOriginalVSync_ = 0;
    savedOriginalVSyncQualityLevel_ = -1;
    hasSavedOriginalTargetFrameRate_ = false;
    savedOriginalTargetFrameRate_ = 0;
    hasSavedOriginalMsaa_ = false;
    savedOriginalMsaa_ = 0;
    savedOriginalMsaaQualityLevel_ = -1;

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

    hasSavedOriginalVSync_ = false;
    savedOriginalVSync_ = 0;
    savedOriginalVSyncQualityLevel_ = -1;
    hasSavedOriginalTargetFrameRate_ = false;
    savedOriginalTargetFrameRate_ = 0;
    hasSavedOriginalMsaa_ = false;
    savedOriginalMsaa_ = 0;
    savedOriginalMsaaQualityLevel_ = -1;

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
        if (!SehGetInt(getQualityLevel_, &snap.qualityLevel)) {
            diagnostics_.readFaults++;
            return Il2CppQualityStatus::ReadFault;
        }
        snap.hasQualityLevel = true;
    }
    if (getVSyncCount_) {
        if (!SehGetInt(getVSyncCount_, &snap.vSyncCount)) {
            diagnostics_.readFaults++;
            return Il2CppQualityStatus::ReadFault;
        }
        snap.hasVSyncCount = true;
    }
    if (getAntiAliasing_) {
        if (!SehGetInt(getAntiAliasing_, &snap.antiAliasing)) {
            diagnostics_.readFaults++;
            return Il2CppQualityStatus::ReadFault;
        }
        snap.hasAntiAliasing = true;
    }
    if (getTargetFrameRate_) {
        if (!SehGetInt(getTargetFrameRate_, &snap.targetFrameRate)) {
            diagnostics_.readFaults++;
            return Il2CppQualityStatus::ReadFault;
        }
        snap.hasTargetFrameRate = true;
    }
    if (getShadowDistance_) {
        if (!SehGetFloat(getShadowDistance_, &snap.shadowDistance)) {
            diagnostics_.readFaults++;
            return Il2CppQualityStatus::ReadFault;
        }
        snap.hasShadowDistance = true;
    }

    *outTelemetry = snap;
    diagnostics_.totalTelemetryReads++;
    return Il2CppQualityStatus::Ok;
}

Il2CppQualityStatus Il2CppQualitySettingsBridge::DisableFlatVSync() noexcept {
    if (!initialized_) return Il2CppQualityStatus::NotInitialized;
    if (!IsOwnerThread()) return Il2CppQualityStatus::WrongThread;
    if (!diagnostics_.supportsVSyncOverride) return Il2CppQualityStatus::MissingExport;

    int32_t currentLevel = -1;
    if (!SehGetInt(getQualityLevel_, &currentLevel)) {
        diagnostics_.readFaults++;
        return Il2CppQualityStatus::ReadFault;
    }
    if (currentLevel < 0) {
        return Il2CppQualityStatus::InvalidValue;
    }
    if (hasSavedOriginalVSync_ && currentLevel != savedOriginalVSyncQualityLevel_) {
        // Never overwrite a different quality level while an override on the original level is still pending restore.
        return Il2CppQualityStatus::QualityLevelChanged;
    }

    int32_t current = 0;
    if (!SehGetInt(getVSyncCount_, &current)) {
        diagnostics_.readFaults++;
        return Il2CppQualityStatus::ReadFault;
    }

    if (current == 0) {
        return Il2CppQualityStatus::Ok;
    }

    const bool newlySaved = !hasSavedOriginalVSync_;
    if (newlySaved) {
        // Record original baseline and owning quality level BEFORE mutating so partial failure/fault never drops custody.
        savedOriginalVSync_ = current;
        savedOriginalVSyncQualityLevel_ = currentLevel;
        hasSavedOriginalVSync_ = true;
        diagnostics_.vSyncOverrideActive = true;
        diagnostics_.originalVSyncCount = current;
        diagnostics_.originalVSyncQualityLevel = currentLevel;
    }

    if (!SehSetInt(setVSyncCount_, 0)) {
        diagnostics_.readFaults++;
        return Il2CppQualityStatus::ReadFault;
    }

    int32_t postLevel = -1;
    if (!SehGetInt(getQualityLevel_, &postLevel)) {
        diagnostics_.readFaults++;
        return Il2CppQualityStatus::ReadFault;
    }
    if (postLevel != savedOriginalVSyncQualityLevel_) {
        return Il2CppQualityStatus::QualityLevelChanged;
    }

    int32_t readBack = 0;
    if (!SehGetInt(getVSyncCount_, &readBack)) {
        diagnostics_.readFaults++;
        return Il2CppQualityStatus::ReadFault;
    }

    if (readBack != 0) {
        diagnostics_.verificationFailures++;
        if (newlySaved && readBack == savedOriginalVSync_) {
            hasSavedOriginalVSync_ = false;
            savedOriginalVSync_ = 0;
            savedOriginalVSyncQualityLevel_ = -1;
            diagnostics_.vSyncOverrideActive = false;
            diagnostics_.originalVSyncCount = 0;
            diagnostics_.originalVSyncQualityLevel = -1;
            diagnostics_.appliedVSyncCount = 0;
        } else {
            diagnostics_.appliedVSyncCount = readBack;
        }
        return Il2CppQualityStatus::WriteVerificationFailed;
    }

    diagnostics_.appliedVSyncCount = 0;
    diagnostics_.totalSettingWrites++;
    return Il2CppQualityStatus::Ok;
}

Il2CppQualityStatus Il2CppQualitySettingsBridge::UncapTargetFrameRate() noexcept {
    if (!initialized_) return Il2CppQualityStatus::NotInitialized;
    if (!IsOwnerThread()) return Il2CppQualityStatus::WrongThread;
    if (!diagnostics_.supportsTargetFrameRateOverride) return Il2CppQualityStatus::MissingExport;

    int32_t current = 0;
    if (!SehGetInt(getTargetFrameRate_, &current)) {
        diagnostics_.readFaults++;
        return Il2CppQualityStatus::ReadFault;
    }

    if (current == -1) {
        return Il2CppQualityStatus::Ok;
    }

    const bool newlySaved = !hasSavedOriginalTargetFrameRate_;
    if (newlySaved) {
        // Record original baseline BEFORE mutating so partial failure/fault never drops custody.
        savedOriginalTargetFrameRate_ = current;
        hasSavedOriginalTargetFrameRate_ = true;
        diagnostics_.targetFrameRateOverrideActive = true;
        diagnostics_.originalTargetFrameRate = current;
    }

    if (!SehSetInt(setTargetFrameRate_, -1)) {
        diagnostics_.readFaults++;
        return Il2CppQualityStatus::ReadFault;
    }

    int32_t readBack = 0;
    if (!SehGetInt(getTargetFrameRate_, &readBack)) {
        diagnostics_.readFaults++;
        return Il2CppQualityStatus::ReadFault;
    }

    if (readBack != -1) {
        diagnostics_.verificationFailures++;
        if (newlySaved && readBack == savedOriginalTargetFrameRate_) {
            hasSavedOriginalTargetFrameRate_ = false;
            savedOriginalTargetFrameRate_ = 0;
            diagnostics_.targetFrameRateOverrideActive = false;
            diagnostics_.originalTargetFrameRate = 0;
            diagnostics_.appliedTargetFrameRate = 0;
        } else {
            diagnostics_.appliedTargetFrameRate = readBack;
        }
        return Il2CppQualityStatus::WriteVerificationFailed;
    }

    diagnostics_.appliedTargetFrameRate = -1;
    diagnostics_.totalSettingWrites++;
    return Il2CppQualityStatus::Ok;
}

Il2CppQualityStatus Il2CppQualitySettingsBridge::ApplyMsaaCap(int32_t maxSamples) noexcept {
    if (!IsValidMsaaSamples(maxSamples)) {
        return Il2CppQualityStatus::InvalidValue;
    }
    if (!initialized_) return Il2CppQualityStatus::NotInitialized;
    if (!IsOwnerThread()) return Il2CppQualityStatus::WrongThread;
    if (!diagnostics_.supportsMsaaOverride) return Il2CppQualityStatus::MissingExport;

    int32_t currentLevel = -1;
    if (!SehGetInt(getQualityLevel_, &currentLevel)) {
        diagnostics_.readFaults++;
        return Il2CppQualityStatus::ReadFault;
    }
    if (currentLevel < 0) {
        return Il2CppQualityStatus::InvalidValue;
    }
    if (hasSavedOriginalMsaa_ && currentLevel != savedOriginalMsaaQualityLevel_) {
        // Never overwrite a different quality level while an override on the original level is still pending restore.
        return Il2CppQualityStatus::QualityLevelChanged;
    }

    int32_t current = 0;
    if (!SehGetInt(getAntiAliasing_, &current)) {
        diagnostics_.readFaults++;
        return Il2CppQualityStatus::ReadFault;
    }

    // Cap-only semantics: never raise MSAA above what the game currently uses.
    if (current <= maxSamples) {
        return Il2CppQualityStatus::Ok;
    }

    const bool newlySaved = !hasSavedOriginalMsaa_;
    if (newlySaved) {
        // Record original baseline and owning quality level BEFORE mutating so partial failure/fault never drops custody.
        savedOriginalMsaa_ = current;
        savedOriginalMsaaQualityLevel_ = currentLevel;
        hasSavedOriginalMsaa_ = true;
        diagnostics_.msaaOverrideActive = true;
        diagnostics_.originalAntiAliasing = current;
        diagnostics_.originalMsaaQualityLevel = currentLevel;
    }

    if (!SehSetInt(setAntiAliasing_, maxSamples)) {
        diagnostics_.readFaults++;
        return Il2CppQualityStatus::ReadFault;
    }

    int32_t postLevel = -1;
    if (!SehGetInt(getQualityLevel_, &postLevel)) {
        diagnostics_.readFaults++;
        return Il2CppQualityStatus::ReadFault;
    }
    if (postLevel != savedOriginalMsaaQualityLevel_) {
        return Il2CppQualityStatus::QualityLevelChanged;
    }

    int32_t readBack = 0;
    if (!SehGetInt(getAntiAliasing_, &readBack)) {
        diagnostics_.readFaults++;
        return Il2CppQualityStatus::ReadFault;
    }

    if (readBack != maxSamples) {
        diagnostics_.verificationFailures++;
        if (newlySaved && readBack == savedOriginalMsaa_) {
            hasSavedOriginalMsaa_ = false;
            savedOriginalMsaa_ = 0;
            savedOriginalMsaaQualityLevel_ = -1;
            diagnostics_.msaaOverrideActive = false;
            diagnostics_.originalAntiAliasing = 0;
            diagnostics_.originalMsaaQualityLevel = -1;
            diagnostics_.appliedAntiAliasing = 0;
        } else {
            diagnostics_.appliedAntiAliasing = readBack;
        }
        return Il2CppQualityStatus::WriteVerificationFailed;
    }

    diagnostics_.appliedAntiAliasing = maxSamples;
    diagnostics_.totalSettingWrites++;
    return Il2CppQualityStatus::Ok;
}

Il2CppQualityStatus Il2CppQualitySettingsBridge::RestoreAll(
    Il2CppQualityRestoreSummary* outSummary) noexcept {
    if (outSummary) {
        *outSummary = {};
    }
    if (!initialized_) return Il2CppQualityStatus::NotInitialized;
    if (!IsOwnerThread()) return Il2CppQualityStatus::WrongThread;

    Il2CppQualityRestoreSummary summary{};
    Il2CppQualityStatus firstError = Il2CppQualityStatus::Ok;

    auto recordError = [&](Il2CppQualityStatus err) {
        summary.failedCount++;
        if (firstError == Il2CppQualityStatus::Ok) {
            firstError = err;
        }
    };

    if (hasSavedOriginalVSync_) {
        summary.attemptedCount++;
        int32_t currentLevel = -1;
        if (!diagnostics_.supportsVSyncOverride) {
            recordError(Il2CppQualityStatus::MissingExport);
        } else if (!SehGetInt(getQualityLevel_, &currentLevel)) {
            diagnostics_.readFaults++;
            recordError(Il2CppQualityStatus::ReadFault);
        } else if (currentLevel != savedOriginalVSyncQualityLevel_) {
            // Refuse to write the old quality level's VSync into a different active quality level.
            recordError(Il2CppQualityStatus::QualityLevelChanged);
        } else if (!SehSetInt(setVSyncCount_, savedOriginalVSync_)) {
            diagnostics_.readFaults++;
            recordError(Il2CppQualityStatus::ReadFault);
        } else {
            int32_t postLevel = -1;
            int32_t readBack = 0;
            if (!SehGetInt(getQualityLevel_, &postLevel)) {
                diagnostics_.readFaults++;
                recordError(Il2CppQualityStatus::ReadFault);
            } else if (postLevel != savedOriginalVSyncQualityLevel_) {
                recordError(Il2CppQualityStatus::QualityLevelChanged);
            } else if (!SehGetInt(getVSyncCount_, &readBack)) {
                diagnostics_.readFaults++;
                recordError(Il2CppQualityStatus::ReadFault);
            } else if (readBack != savedOriginalVSync_) {
                diagnostics_.verificationFailures++;
                recordError(Il2CppQualityStatus::WriteVerificationFailed);
            } else {
                hasSavedOriginalVSync_ = false;
                savedOriginalVSync_ = 0;
                savedOriginalVSyncQualityLevel_ = -1;
                diagnostics_.vSyncOverrideActive = false;
                diagnostics_.originalVSyncCount = 0;
                diagnostics_.originalVSyncQualityLevel = -1;
                diagnostics_.appliedVSyncCount = 0;
                diagnostics_.totalRestorations++;
                summary.restoredCount++;
            }
        }
    }

    if (hasSavedOriginalTargetFrameRate_) {
        summary.attemptedCount++;
        if (!diagnostics_.supportsTargetFrameRateOverride) {
            recordError(Il2CppQualityStatus::MissingExport);
        } else if (!SehSetInt(setTargetFrameRate_, savedOriginalTargetFrameRate_)) {
            diagnostics_.readFaults++;
            recordError(Il2CppQualityStatus::ReadFault);
        } else {
            int32_t readBack = 0;
            if (!SehGetInt(getTargetFrameRate_, &readBack)) {
                diagnostics_.readFaults++;
                recordError(Il2CppQualityStatus::ReadFault);
            } else if (readBack != savedOriginalTargetFrameRate_) {
                diagnostics_.verificationFailures++;
                recordError(Il2CppQualityStatus::WriteVerificationFailed);
            } else {
                hasSavedOriginalTargetFrameRate_ = false;
                savedOriginalTargetFrameRate_ = 0;
                diagnostics_.targetFrameRateOverrideActive = false;
                diagnostics_.originalTargetFrameRate = 0;
                diagnostics_.appliedTargetFrameRate = 0;
                diagnostics_.totalRestorations++;
                summary.restoredCount++;
            }
        }
    }

    if (hasSavedOriginalMsaa_) {
        summary.attemptedCount++;
        int32_t currentLevel = -1;
        if (!diagnostics_.supportsMsaaOverride) {
            recordError(Il2CppQualityStatus::MissingExport);
        } else if (!SehGetInt(getQualityLevel_, &currentLevel)) {
            diagnostics_.readFaults++;
            recordError(Il2CppQualityStatus::ReadFault);
        } else if (currentLevel != savedOriginalMsaaQualityLevel_) {
            // Refuse to write the old quality level's MSAA into a different active quality level.
            recordError(Il2CppQualityStatus::QualityLevelChanged);
        } else if (!SehSetInt(setAntiAliasing_, savedOriginalMsaa_)) {
            diagnostics_.readFaults++;
            recordError(Il2CppQualityStatus::ReadFault);
        } else {
            int32_t postLevel = -1;
            int32_t readBack = 0;
            if (!SehGetInt(getQualityLevel_, &postLevel)) {
                diagnostics_.readFaults++;
                recordError(Il2CppQualityStatus::ReadFault);
            } else if (postLevel != savedOriginalMsaaQualityLevel_) {
                recordError(Il2CppQualityStatus::QualityLevelChanged);
            } else if (!SehGetInt(getAntiAliasing_, &readBack)) {
                diagnostics_.readFaults++;
                recordError(Il2CppQualityStatus::ReadFault);
            } else if (readBack != savedOriginalMsaa_) {
                diagnostics_.verificationFailures++;
                recordError(Il2CppQualityStatus::WriteVerificationFailed);
            } else {
                hasSavedOriginalMsaa_ = false;
                savedOriginalMsaa_ = 0;
                savedOriginalMsaaQualityLevel_ = -1;
                diagnostics_.msaaOverrideActive = false;
                diagnostics_.originalAntiAliasing = 0;
                diagnostics_.originalMsaaQualityLevel = -1;
                diagnostics_.appliedAntiAliasing = 0;
                diagnostics_.totalRestorations++;
                summary.restoredCount++;
            }
        }
    }

    summary.remainingOverrideCount = ActiveOverrideCount();
    if (outSummary) {
        *outSummary = summary;
    }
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
