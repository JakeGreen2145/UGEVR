#include "Il2CppSrpDiscovery.h"

#include <cstring>

namespace ugevr::il2cpp {
namespace {

enum class SehReadResult : uint8_t {
    Ok = 0,
    NullOrMissing = 1,
    ReadFault = 2,
};

template <typename FnPtr>
FnPtr ResolveAny(
    void* (*resolver)(const char*),
    const char* const* names,
    size_t count) noexcept {
    if (!resolver || !names) return nullptr;
    for (size_t i = 0u; i < count; ++i) {
        if (names[i]) {
            if (void* fn = resolver(names[i])) {
                return reinterpret_cast<FnPtr>(fn);
            }
        }
    }
    return nullptr;
}

void SafeCopyCString(char* dst, size_t dstCap, const char* src) noexcept {
    if (!dst || dstCap == 0u) return;
    if (!src) {
        dst[0] = '\0';
        return;
    }
    size_t i = 0u;
    while (i + 1u < dstCap && src[i] != '\0') {
        dst[i] = src[i];
        ++i;
    }
    dst[i] = '\0';
}

bool StartsWithDotOrEnd(const char* text, const char* prefix) noexcept {
    if (!text || !prefix) return false;
    while (*prefix != '\0') {
        if (*text != *prefix) return false;
        ++text;
        ++prefix;
    }
    return *text == '\0' || *text == '.';
}

Il2CppSrpKind ClassifyClassStrings(
    const char* ns,
    const char* name,
    bool& outIsLightweight) noexcept {
    outIsLightweight = false;
    if (!name || name[0] == '\0') return Il2CppSrpKind::Unknown;

    // HDRP
    if (StartsWithDotOrEnd(ns, "UnityEngine.Rendering.HighDefinition") ||
        StartsWithDotOrEnd(ns, "UnityEngine.Experimental.Rendering.HDPipeline") ||
        std::strcmp(name, "HDRenderPipelineAsset") == 0 ||
        std::strcmp(name, "HDRenderPipeline") == 0) {
        return Il2CppSrpKind::HDRP;
    }

    // Legacy LWRP (Unity 2018-2019.2 precursor to URP)
    if (StartsWithDotOrEnd(ns, "UnityEngine.Rendering.LWRP") ||
        StartsWithDotOrEnd(ns, "UnityEngine.Experimental.Rendering.LightweightPipeline") ||
        std::strcmp(name, "LightweightRenderPipelineAsset") == 0 ||
        std::strcmp(name, "LightweightRenderPipeline") == 0) {
        outIsLightweight = true;
        return Il2CppSrpKind::URP;
    }

    // URP
    if (StartsWithDotOrEnd(ns, "UnityEngine.Rendering.Universal") ||
        StartsWithDotOrEnd(ns, "UnityEngine.Experimental.Rendering.Universal") ||
        std::strcmp(name, "UniversalRenderPipelineAsset") == 0 ||
        std::strcmp(name, "UniversalRenderPipeline") == 0) {
        return Il2CppSrpKind::URP;
    }

    return Il2CppSrpKind::Unknown;
}

SehReadResult SafeReadObjectClass(
    const Il2CppRuntimeExports& exports,
    Il2CppObject* obj,
    Il2CppClass** outClass) noexcept {
    if (!outClass) return SehReadResult::NullOrMissing;
    *outClass = nullptr;
    if (!obj || !exports.object_get_class) {
        return SehReadResult::NullOrMissing;
    }

    __try {
        Il2CppClass* cls = exports.object_get_class(obj);
        if (!cls) return SehReadResult::NullOrMissing;
        *outClass = cls;
        return SehReadResult::Ok;
    } __except (GetExceptionCode() == EXCEPTION_ACCESS_VIOLATION ||
                GetExceptionCode() == EXCEPTION_IN_PAGE_ERROR ||
                GetExceptionCode() == EXCEPTION_DATATYPE_MISALIGNMENT
                    ? EXCEPTION_EXECUTE_HANDLER
                    : EXCEPTION_CONTINUE_SEARCH) {
        *outClass = nullptr;
        return SehReadResult::ReadFault;
    }
}

struct ClassifiedClassResult {
    Il2CppSrpKind kind = Il2CppSrpKind::CustomSrp;
    bool matchesRequiredBase = false;
    bool isLightweightLegacyUrp = false;
    bool isCustomSubclassOfStandardSrp = false;
    char classNamespace[128]{};
    char className[128]{};
};

// SEH-guarded in-place class-chain validation and classification with zero 8 KB stack buffer.
SehReadResult SafeClassifyClass(
    const Il2CppRuntimeExports& exports,
    Il2CppClass* cls,
    Il2CppClass* requiredBase,
    ClassifiedClassResult& outResult) noexcept {
    outResult = {};
    outResult.matchesRequiredBase = (requiredBase == nullptr);
    if (!cls || !exports.class_get_name) {
        return SehReadResult::NullOrMissing;
    }

    __try {
        if (requiredBase != nullptr) {
            if (cls == requiredBase) {
                outResult.matchesRequiredBase = true;
            } else if (exports.class_is_subclass_of) {
                outResult.matchesRequiredBase = exports.class_is_subclass_of(cls, requiredBase, false);
            }
        }

        bool matchedStandard = false;
        Il2CppClass* current = cls;
        for (int depth = 0; current && depth < Il2CppRuntimeApi::kMaxInheritanceDepth; ++depth) {
            if (requiredBase != nullptr && current == requiredBase) {
                outResult.matchesRequiredBase = true;
            }
            const char* ns = exports.class_get_namespace ? exports.class_get_namespace(current) : "";
            const char* name = exports.class_get_name(current);
            if (depth == 0) {
                if (!name || name[0] == '\0') {
                    outResult = {};
                    return SehReadResult::NullOrMissing;
                }
                SafeCopyCString(outResult.classNamespace, sizeof(outResult.classNamespace), ns);
                SafeCopyCString(outResult.className, sizeof(outResult.className), name);
            }
            if (!matchedStandard) {
                bool lw = false;
                const Il2CppSrpKind k = ClassifyClassStrings(ns, name, lw);
                if (k != Il2CppSrpKind::Unknown) {
                    outResult.kind = k;
                    outResult.isLightweightLegacyUrp = lw;
                    outResult.isCustomSubclassOfStandardSrp = (depth > 0);
                    matchedStandard = true;
                }
            }
            if (outResult.matchesRequiredBase && matchedStandard) {
                break;
            }
            if (!exports.class_get_parent) break;
            Il2CppClass* parent = exports.class_get_parent(current);
            if (!parent || parent == current) break;
            current = parent;
        }
        return SehReadResult::Ok;
    } __except (GetExceptionCode() == EXCEPTION_ACCESS_VIOLATION ||
                GetExceptionCode() == EXCEPTION_IN_PAGE_ERROR ||
                GetExceptionCode() == EXCEPTION_DATATYPE_MISALIGNMENT
                    ? EXCEPTION_EXECUTE_HANDLER
                    : EXCEPTION_CONTINUE_SEARCH) {
        outResult = {};
        return SehReadResult::ReadFault;
    }
}

} // namespace

const char* Il2CppSrpDiscovery::KindName(Il2CppSrpKind kind) noexcept {
    switch (kind) {
    case Il2CppSrpKind::Unknown: return "Unknown";
    case Il2CppSrpKind::BuiltIn: return "BuiltIn";
    case Il2CppSrpKind::URP: return "URP";
    case Il2CppSrpKind::HDRP: return "HDRP";
    case Il2CppSrpKind::CustomSrp: return "CustomSrp";
    default: return "Unknown";
    }
}

const char* Il2CppSrpDiscovery::StatusName(Il2CppSrpDiscoveryStatus status) noexcept {
    switch (status) {
    case Il2CppSrpDiscoveryStatus::Ok: return "Ok";
    case Il2CppSrpDiscoveryStatus::NotInitialized: return "NotInitialized";
    case Il2CppSrpDiscoveryStatus::InvalidArgument: return "InvalidArgument";
    case Il2CppSrpDiscoveryStatus::MissingExport: return "MissingExport";
    case Il2CppSrpDiscoveryStatus::DestroyedAsset: return "DestroyedAsset";
    case Il2CppSrpDiscoveryStatus::InvalidObjectType: return "InvalidObjectType";
    case Il2CppSrpDiscoveryStatus::ReadFault: return "ReadFault";
    case Il2CppSrpDiscoveryStatus::UnmarshalledNativeAsset: return "UnmarshalledNativeAsset";
    default: return "Unknown";
    }
}

bool Il2CppSrpDiscovery::StartsWith(const char* text, const char* prefix) noexcept {
    return StartsWithDotOrEnd(text, prefix);
}

Il2CppSrpKind Il2CppSrpDiscovery::ClassifySingleClass(
    const char* ns,
    const char* name,
    bool& outIsLightweight) noexcept {
    return ClassifyClassStrings(ns, name, outIsLightweight);
}

void Il2CppSrpDiscovery::Reset() noexcept {
    api_ = nullptr;
    marshalNativeObject_ = nullptr;
    marshalUser_ = nullptr;
    renderPipelineAssetClass_ = nullptr;
    renderPipelineClass_ = nullptr;
    currentPipelineStaticField_ = nullptr;
    initialized_ = false;
    diagnostics_ = {};
    getGraphicsCurrentPipeline_ = nullptr;
    getQualityRenderPipeline_ = nullptr;
    getGraphicsDefaultPipeline_ = nullptr;
    getManagerCurrentPipeline_ = nullptr;
    cachedAssetClass_ = {};
    cachedInstanceClass_ = {};
    hasLastValid_ = false;
    lastKind_ = Il2CppSrpKind::Unknown;
    lastAssetNativePtr_ = nullptr;
    lastInstanceObject_ = nullptr;
    lastClass_ = nullptr;
    lastNamespace_[0] = '\0';
    lastName_[0] = '\0';
}

Il2CppSrpDiscoveryStatus Il2CppSrpDiscovery::Initialize(
    Il2CppRuntimeApi& runtimeApi,
    Il2CppSrpMarshalObjectFn marshalNativeObject,
    void* marshalUser) noexcept {
    Reset();

    if (!runtimeApi.IsInitialized() || !runtimeApi.Module()) {
        return Il2CppSrpDiscoveryStatus::NotInitialized;
    }

    api_ = &runtimeApi;
    marshalNativeObject_ = marshalNativeObject;
    marshalUser_ = marshalUser;
    diagnostics_.hasMarshalCallback = (marshalNativeObject_ != nullptr);

    (void)api_->FindClass("UnityEngine.Rendering", "RenderPipelineAsset", &renderPipelineAssetClass_, "UnityEngine.CoreModule", false);
    (void)api_->FindClass("UnityEngine.Rendering", "RenderPipeline", &renderPipelineClass_, "UnityEngine.CoreModule", false);
    diagnostics_.hasRenderPipelineAssetClass = (renderPipelineAssetClass_ != nullptr);
    diagnostics_.hasRenderPipelineClass = (renderPipelineClass_ != nullptr);

    // Optional managed static field fallback: RenderPipelineManager.s_CurrentPipeline
    if (HasCapability(api_->Capabilities(), Il2CppRuntimeCapabilities::StaticFields)) {
        Il2CppClass* rpmClass = nullptr;
        if (api_->FindClass("UnityEngine.Rendering", "RenderPipelineManager", &rpmClass, "UnityEngine.CoreModule", false) == Il2CppRuntimeStatus::Ok &&
            rpmClass != nullptr) {
            if (api_->FindField(rpmClass, "s_CurrentPipeline", &currentPipelineStaticField_, false) != Il2CppRuntimeStatus::Ok) {
                (void)api_->FindField(rpmClass, "<currentPipeline>k__BackingField", &currentPipelineStaticField_, false);
            }
        }
    }
    diagnostics_.hasRenderPipelineManagerStaticField = (currentPipelineStaticField_ != nullptr);

    auto resolver = reinterpret_cast<ResolveIcallFn>(GetProcAddress(runtimeApi.Module(), "il2cpp_resolve_icall"));
    diagnostics_.hasResolveIcallExport = (resolver != nullptr);

    static constexpr const char* kDirectGraphicsCurrent[] = {
        "UnityEngine.Rendering.GraphicsSettings::get_INTERNAL_currentRenderPipeline",
        "UnityEngine.Rendering.GraphicsSettings::get_currentRenderPipeline",
    };
    static constexpr const char* kMarshalledGraphicsCurrent[] = {
        "UnityEngine.Rendering.GraphicsSettings::get_INTERNAL_currentRenderPipeline_Injected",
        "UnityEngine.Rendering.GraphicsSettings::get_currentRenderPipeline_Injected",
    };
    static constexpr const char* kDirectQualityPipeline[] = {
        "UnityEngine.QualitySettings::get_INTERNAL_renderPipeline",
        "UnityEngine.QualitySettings::get_renderPipeline",
    };
    static constexpr const char* kMarshalledQualityPipeline[] = {
        "UnityEngine.QualitySettings::get_INTERNAL_renderPipeline_Injected",
        "UnityEngine.QualitySettings::get_renderPipeline_Injected",
    };
    static constexpr const char* kDirectGraphicsDefault[] = {
        "UnityEngine.Rendering.GraphicsSettings::get_INTERNAL_defaultRenderPipeline",
        "UnityEngine.Rendering.GraphicsSettings::get_defaultRenderPipeline",
        "UnityEngine.Rendering.GraphicsSettings::get_renderPipelineAsset",
    };
    static constexpr const char* kMarshalledGraphicsDefault[] = {
        "UnityEngine.Rendering.GraphicsSettings::get_INTERNAL_defaultRenderPipeline_Injected",
        "UnityEngine.Rendering.GraphicsSettings::get_defaultRenderPipeline_Injected",
        "UnityEngine.Rendering.GraphicsSettings::get_renderPipelineAsset_Injected",
    };
    static constexpr const char* kManagerCurrentIcalls[] = {
        "UnityEngine.Rendering.RenderPipelineManager::get_currentPipeline",
    };

    if (resolver) {
        GetPtrNoArgsFn directCurrent = ResolveAny<GetPtrNoArgsFn>(resolver, kDirectGraphicsCurrent, 2u);
        GetPtrNoArgsFn directQuality = ResolveAny<GetPtrNoArgsFn>(resolver, kDirectQualityPipeline, 2u);
        GetPtrNoArgsFn directDefault = ResolveAny<GetPtrNoArgsFn>(resolver, kDirectGraphicsDefault, 3u);
        const uint32_t directHits =
            (directCurrent ? 1u : 0u) + (directQuality ? 1u : 0u) + (directDefault ? 1u : 0u);

        GetPtrNoArgsFn marshalledCurrent = ResolveAny<GetPtrNoArgsFn>(resolver, kMarshalledGraphicsCurrent, 2u);
        GetPtrNoArgsFn marshalledQuality = ResolveAny<GetPtrNoArgsFn>(resolver, kMarshalledQualityPipeline, 2u);
        GetPtrNoArgsFn marshalledDefault = ResolveAny<GetPtrNoArgsFn>(resolver, kMarshalledGraphicsDefault, 3u);
        const uint32_t marshalledHits =
            (marshalledCurrent ? 1u : 0u) + (marshalledQuality ? 1u : 0u) + (marshalledDefault ? 1u : 0u);

        if (marshalledHits > 0u || directHits > 0u) {
            const bool marshalled = marshalledHits > directHits;
            diagnostics_.abiMode = marshalled
                ? Il2CppSrpAbiMode::Marshalled6000
                : Il2CppSrpAbiMode::Direct2018To2023;

            getGraphicsCurrentPipeline_ = marshalled ? marshalledCurrent : directCurrent;
            getQualityRenderPipeline_ = marshalled ? marshalledQuality : directQuality;
            getGraphicsDefaultPipeline_ = marshalled ? marshalledDefault : directDefault;
        }

        // RenderPipelineManager.get_currentPipeline always returns managed RenderPipeline (System.Object).
        getManagerCurrentPipeline_ = ResolveAny<GetPtrNoArgsFn>(resolver, kManagerCurrentIcalls, 1u);
    }

    diagnostics_.hasGraphicsSettingsCurrentIcall = (getGraphicsCurrentPipeline_ != nullptr);
    diagnostics_.hasQualitySettingsPipelineIcall = (getQualityRenderPipeline_ != nullptr);
    diagnostics_.hasGraphicsSettingsDefaultIcall = (getGraphicsDefaultPipeline_ != nullptr);
    diagnostics_.hasRenderPipelineManagerIcall = (getManagerCurrentPipeline_ != nullptr);

    uint32_t sources = 0u;
    if (diagnostics_.hasGraphicsSettingsCurrentIcall) ++sources;
    if (diagnostics_.hasQualitySettingsPipelineIcall) ++sources;
    if (diagnostics_.hasGraphicsSettingsDefaultIcall) ++sources;
    if (diagnostics_.hasRenderPipelineManagerIcall) ++sources;
    if (diagnostics_.hasRenderPipelineManagerStaticField) ++sources;
    diagnostics_.resolvedSourceCount = sources;

    if (sources == 0u) {
        api_ = nullptr;
        renderPipelineAssetClass_ = nullptr;
        renderPipelineClass_ = nullptr;
        currentPipelineStaticField_ = nullptr;
        return Il2CppSrpDiscoveryStatus::MissingExport;
    }

    if (diagnostics_.abiMode == Il2CppSrpAbiMode::Unknown) {
        // Pure RenderPipelineManager managed path without GraphicsSettings/QualitySettings icalls.
        diagnostics_.abiMode = Il2CppSrpAbiMode::Direct2018To2023;
    }

    initialized_ = true;
    diagnostics_.initialized = true;
    return Il2CppSrpDiscoveryStatus::Ok;
}

Il2CppSrpDiscoveryStatus Il2CppSrpDiscovery::InspectManagedAsset(
    Il2CppObject* assetObj,
    void* expectedNativePtr,
    Il2CppSrpSource source,
    Il2CppSrpInfo& outInfo,
    Il2CppClass*& outClass) noexcept {
    outClass = nullptr;
    void* nativePtr = nullptr;
    const Il2CppRuntimeStatus ptrStatus = api_->TryReadCachedNativePtr(assetObj, &nativePtr);
    if (ptrStatus == Il2CppRuntimeStatus::ReadFault) {
        ++diagnostics_.readFaults;
        return Il2CppSrpDiscoveryStatus::ReadFault;
    }
    if (ptrStatus == Il2CppRuntimeStatus::DestroyedObject) {
        ++diagnostics_.destroyedAssetFaults;
        return Il2CppSrpDiscoveryStatus::DestroyedAsset;
    }
    if (ptrStatus != Il2CppRuntimeStatus::Ok || !nativePtr) {
        return Il2CppSrpDiscoveryStatus::InvalidObjectType;
    }
    if (expectedNativePtr != nullptr && nativePtr != expectedNativePtr) {
        return Il2CppSrpDiscoveryStatus::InvalidObjectType;
    }

    if (!renderPipelineAssetClass_) {
        return Il2CppSrpDiscoveryStatus::InvalidObjectType;
    }

    Il2CppClass* cls = nullptr;
    const SehReadResult clsRead = SafeReadObjectClass(api_->Exports(), assetObj, &cls);
    if (clsRead == SehReadResult::ReadFault) {
        ++diagnostics_.readFaults;
        return Il2CppSrpDiscoveryStatus::ReadFault;
    }
    if (clsRead != SehReadResult::Ok || !cls) {
        return Il2CppSrpDiscoveryStatus::InvalidObjectType;
    }

    if (cls != cachedAssetClass_.klass) {
        ClassifiedClassResult classified{};
        const SehReadResult clsRes = SafeClassifyClass(
            api_->Exports(), cls, renderPipelineAssetClass_, classified);
        if (clsRes == SehReadResult::ReadFault) {
            ++diagnostics_.readFaults;
            return Il2CppSrpDiscoveryStatus::ReadFault;
        }
        if (clsRes != SehReadResult::Ok || !classified.matchesRequiredBase) {
            return Il2CppSrpDiscoveryStatus::InvalidObjectType;
        }
        cachedAssetClass_.klass = cls;
        cachedAssetClass_.kind = classified.kind;
        cachedAssetClass_.isLightweightLegacyUrp = classified.isLightweightLegacyUrp;
        cachedAssetClass_.isCustomSubclassOfStandardSrp = classified.isCustomSubclassOfStandardSrp;
        SafeCopyCString(cachedAssetClass_.classNamespace, sizeof(cachedAssetClass_.classNamespace), classified.classNamespace);
        SafeCopyCString(cachedAssetClass_.className, sizeof(cachedAssetClass_.className), classified.className);
    }

    outClass = cls;
    outInfo.kind = cachedAssetClass_.kind;
    outInfo.source = source;
    outInfo.pipelineAssetObject = assetObj;
    outInfo.pipelineAssetNativePtr = nativePtr;
    outInfo.isLightweightLegacyUrp = cachedAssetClass_.isLightweightLegacyUrp;
    outInfo.isCustomSubclassOfStandardSrp = cachedAssetClass_.isCustomSubclassOfStandardSrp;
    SafeCopyCString(outInfo.classNamespace, sizeof(outInfo.classNamespace), cachedAssetClass_.classNamespace);
    SafeCopyCString(outInfo.className, sizeof(outInfo.className), cachedAssetClass_.className);
    return Il2CppSrpDiscoveryStatus::Ok;
}

Il2CppSrpDiscoveryStatus Il2CppSrpDiscovery::InspectManagedPipelineInstance(
    Il2CppObject* instanceObj,
    Il2CppSrpSource source,
    Il2CppSrpInfo& outInfo,
    Il2CppClass*& outClass) noexcept {
    outClass = nullptr;
    // RenderPipeline is a pure C# System.Object subclass (NOT a UnityEngine.Object),
    // so validate via SEH-guarded class/parent inspection rather than m_CachedPtr.
    if (!renderPipelineClass_) {
        return Il2CppSrpDiscoveryStatus::InvalidObjectType;
    }

    Il2CppClass* cls = nullptr;
    const SehReadResult clsRead = SafeReadObjectClass(api_->Exports(), instanceObj, &cls);
    if (clsRead == SehReadResult::ReadFault) {
        ++diagnostics_.readFaults;
        return Il2CppSrpDiscoveryStatus::ReadFault;
    }
    if (clsRead != SehReadResult::Ok || !cls) {
        return Il2CppSrpDiscoveryStatus::InvalidObjectType;
    }

    if (cls != cachedInstanceClass_.klass) {
        ClassifiedClassResult classified{};
        const SehReadResult clsRes = SafeClassifyClass(
            api_->Exports(), cls, renderPipelineClass_, classified);
        if (clsRes == SehReadResult::ReadFault) {
            ++diagnostics_.readFaults;
            return Il2CppSrpDiscoveryStatus::ReadFault;
        }
        if (clsRes != SehReadResult::Ok || !classified.matchesRequiredBase) {
            return Il2CppSrpDiscoveryStatus::InvalidObjectType;
        }
        cachedInstanceClass_.klass = cls;
        cachedInstanceClass_.kind = classified.kind;
        cachedInstanceClass_.isLightweightLegacyUrp = classified.isLightweightLegacyUrp;
        cachedInstanceClass_.isCustomSubclassOfStandardSrp = classified.isCustomSubclassOfStandardSrp;
        SafeCopyCString(cachedInstanceClass_.classNamespace, sizeof(cachedInstanceClass_.classNamespace), classified.classNamespace);
        SafeCopyCString(cachedInstanceClass_.className, sizeof(cachedInstanceClass_.className), classified.className);
    }

    outClass = cls;
    outInfo.kind = cachedInstanceClass_.kind;
    outInfo.source = source;
    outInfo.pipelineInstanceObject = instanceObj;
    outInfo.isLightweightLegacyUrp = cachedInstanceClass_.isLightweightLegacyUrp;
    outInfo.isCustomSubclassOfStandardSrp = cachedInstanceClass_.isCustomSubclassOfStandardSrp;
    SafeCopyCString(outInfo.classNamespace, sizeof(outInfo.classNamespace), cachedInstanceClass_.classNamespace);
    SafeCopyCString(outInfo.className, sizeof(outInfo.className), cachedInstanceClass_.className);
    return Il2CppSrpDiscoveryStatus::Ok;
}

Il2CppSrpDiscoveryStatus Il2CppSrpDiscovery::QueryRawAssetSource(
    void* rawReturn,
    Il2CppSrpSource source,
    bool& outWasNull,
    Il2CppSrpInfo& outInfo,
    Il2CppClass*& outClass) noexcept {
    outWasNull = false;
    outClass = nullptr;
    if (!rawReturn) {
        outWasNull = true;
        return Il2CppSrpDiscoveryStatus::Ok;
    }

    if (diagnostics_.abiMode == Il2CppSrpAbiMode::Marshalled6000) {
        if (!marshalNativeObject_) {
            outInfo.source = source;
            outInfo.pipelineAssetNativePtr = rawReturn;
            return Il2CppSrpDiscoveryStatus::UnmarshalledNativeAsset;
        }
        Il2CppObject* managed = marshalNativeObject_(rawReturn, marshalUser_);
        if (!managed) {
            outInfo.source = source;
            outInfo.pipelineAssetNativePtr = rawReturn;
            return Il2CppSrpDiscoveryStatus::UnmarshalledNativeAsset;
        }
        return InspectManagedAsset(managed, rawReturn, source, outInfo, outClass);
    }

    return InspectManagedAsset(static_cast<Il2CppObject*>(rawReturn), nullptr, source, outInfo, outClass);
}

Il2CppSrpDiscoveryStatus Il2CppSrpDiscovery::QueryManagedPipelineSource(
    Il2CppObject* rawInstance,
    Il2CppSrpSource source,
    bool& outWasNull,
    Il2CppSrpInfo& outInfo,
    Il2CppClass*& outClass) noexcept {
    outWasNull = false;
    outClass = nullptr;
    if (!rawInstance) {
        outWasNull = true;
        return Il2CppSrpDiscoveryStatus::Ok;
    }
    return InspectManagedPipelineInstance(rawInstance, source, outInfo, outClass);
}

void Il2CppSrpDiscovery::UpdateSwapTracking(Il2CppSrpInfo& info, Il2CppClass* observedClass) noexcept {
    const bool same =
        hasLastValid_ &&
        info.kind == lastKind_ &&
        info.pipelineAssetNativePtr == lastAssetNativePtr_ &&
        info.pipelineInstanceObject == lastInstanceObject_ &&
        ((observedClass != nullptr && observedClass == lastClass_) ||
         (std::strcmp(info.classNamespace, lastNamespace_) == 0 &&
          std::strcmp(info.className, lastName_) == 0));

    if (same) {
        info.changed = false;
        info.pipelineGeneration = diagnostics_.currentGeneration;
        ++diagnostics_.steadyStatePolls;
        return;
    }

    if (hasLastValid_) {
        ++diagnostics_.pipelineSwapCount;
    }
    ++diagnostics_.currentGeneration;
    hasLastValid_ = true;
    lastKind_ = info.kind;
    lastAssetNativePtr_ = info.pipelineAssetNativePtr;
    lastInstanceObject_ = info.pipelineInstanceObject;
    lastClass_ = observedClass;
    SafeCopyCString(lastNamespace_, sizeof(lastNamespace_), info.classNamespace);
    SafeCopyCString(lastName_, sizeof(lastName_), info.className);

    info.changed = true;
    info.pipelineGeneration = diagnostics_.currentGeneration;
}

Il2CppSrpDiscoveryStatus Il2CppSrpDiscovery::Poll(Il2CppSrpInfo* outInfo) noexcept {
    if (!outInfo) return Il2CppSrpDiscoveryStatus::InvalidArgument;
    *outInfo = {};

    if (!initialized_ || !api_) {
        return Il2CppSrpDiscoveryStatus::NotInitialized;
    }

    ++diagnostics_.totalPolls;

    bool graphicsCurrentWasNull = false;
    bool qualityOverrideWasNull = false;
    bool graphicsDefaultWasNull = false;
    Il2CppSrpSource nullSource = Il2CppSrpSource::None;
    bool hadUnmarshalledNative = false;
    void* unmarshalledNativePtr = nullptr;
    Il2CppSrpSource unmarshalledSource = Il2CppSrpSource::None;

    // 1. GraphicsSettings.currentRenderPipeline (authoritative in Unity 2019.3-6000)
    if (getGraphicsCurrentPipeline_) {
        bool wasNull = false;
        Il2CppClass* observedClass = nullptr;
        const Il2CppSrpDiscoveryStatus st = QueryRawAssetSource(
            getGraphicsCurrentPipeline_(),
            Il2CppSrpSource::GraphicsSettingsCurrentPipeline,
            wasNull,
            *outInfo,
            observedClass);
        if (st == Il2CppSrpDiscoveryStatus::Ok && !wasNull) {
            UpdateSwapTracking(*outInfo, observedClass);
            return Il2CppSrpDiscoveryStatus::Ok;
        }
        if (st == Il2CppSrpDiscoveryStatus::UnmarshalledNativeAsset) {
            hadUnmarshalledNative = true;
            unmarshalledNativePtr = outInfo->pipelineAssetNativePtr;
            unmarshalledSource = outInfo->source;
            *outInfo = {};
        } else if (st != Il2CppSrpDiscoveryStatus::Ok) {
            return st;
        } else {
            graphicsCurrentWasNull = true;
            nullSource = Il2CppSrpSource::GraphicsSettingsCurrentPipeline;
        }
    }

    // 2. QualitySettings.renderPipeline (per-quality override)
    if (getQualityRenderPipeline_) {
        bool wasNull = false;
        Il2CppClass* observedClass = nullptr;
        const Il2CppSrpDiscoveryStatus st = QueryRawAssetSource(
            getQualityRenderPipeline_(),
            Il2CppSrpSource::QualitySettingsRenderPipeline,
            wasNull,
            *outInfo,
            observedClass);
        if (st == Il2CppSrpDiscoveryStatus::Ok && !wasNull) {
            UpdateSwapTracking(*outInfo, observedClass);
            return Il2CppSrpDiscoveryStatus::Ok;
        }
        if (st == Il2CppSrpDiscoveryStatus::UnmarshalledNativeAsset) {
            if (!hadUnmarshalledNative) {
                hadUnmarshalledNative = true;
                unmarshalledNativePtr = outInfo->pipelineAssetNativePtr;
                unmarshalledSource = outInfo->source;
            }
            *outInfo = {};
        } else if (st != Il2CppSrpDiscoveryStatus::Ok) {
            return st;
        } else {
            qualityOverrideWasNull = true;
            if (nullSource == Il2CppSrpSource::None) {
                nullSource = Il2CppSrpSource::QualitySettingsRenderPipeline;
            }
        }
    }

    // 3. GraphicsSettings.defaultRenderPipeline / renderPipelineAsset
    if (getGraphicsDefaultPipeline_) {
        bool wasNull = false;
        Il2CppClass* observedClass = nullptr;
        const Il2CppSrpDiscoveryStatus st = QueryRawAssetSource(
            getGraphicsDefaultPipeline_(),
            Il2CppSrpSource::GraphicsSettingsDefaultPipeline,
            wasNull,
            *outInfo,
            observedClass);
        if (st == Il2CppSrpDiscoveryStatus::Ok && !wasNull) {
            UpdateSwapTracking(*outInfo, observedClass);
            return Il2CppSrpDiscoveryStatus::Ok;
        }
        if (st == Il2CppSrpDiscoveryStatus::UnmarshalledNativeAsset) {
            if (!hadUnmarshalledNative) {
                hadUnmarshalledNative = true;
                unmarshalledNativePtr = outInfo->pipelineAssetNativePtr;
                unmarshalledSource = outInfo->source;
            }
            *outInfo = {};
        } else if (st != Il2CppSrpDiscoveryStatus::Ok) {
            return st;
        } else {
            graphicsDefaultWasNull = true;
            if (nullSource == Il2CppSrpSource::None) {
                nullSource = Il2CppSrpSource::GraphicsSettingsDefaultPipeline;
            }
        }
    }

    // 4. RenderPipelineManager.get_currentPipeline icall (managed RenderPipeline instance)
    if (getManagerCurrentPipeline_) {
        bool wasNull = false;
        Il2CppClass* observedClass = nullptr;
        auto* rawInstance = static_cast<Il2CppObject*>(getManagerCurrentPipeline_());
        const Il2CppSrpDiscoveryStatus st = QueryManagedPipelineSource(
            rawInstance,
            Il2CppSrpSource::RenderPipelineManagerIcall,
            wasNull,
            *outInfo,
            observedClass);
        if (st == Il2CppSrpDiscoveryStatus::Ok && !wasNull) {
            if (hadUnmarshalledNative) {
                outInfo->pipelineAssetNativePtr = unmarshalledNativePtr;
            }
            UpdateSwapTracking(*outInfo, observedClass);
            return Il2CppSrpDiscoveryStatus::Ok;
        }
        if (st != Il2CppSrpDiscoveryStatus::Ok) {
            return st;
        }
        if (nullSource == Il2CppSrpSource::None) {
            nullSource = Il2CppSrpSource::RenderPipelineManagerIcall;
        }
    }

    // 5. RenderPipelineManager.s_CurrentPipeline static field (managed RenderPipeline instance)
    if (currentPipelineStaticField_) {
        Il2CppObject* rawInstance = nullptr;
        if (api_->ReadStaticFieldValue(currentPipelineStaticField_, &rawInstance) == Il2CppRuntimeStatus::Ok) {
            bool wasNull = false;
            Il2CppClass* observedClass = nullptr;
            const Il2CppSrpDiscoveryStatus st = QueryManagedPipelineSource(
                rawInstance,
                Il2CppSrpSource::RenderPipelineManagerStaticField,
                wasNull,
                *outInfo,
                observedClass);
            if (st == Il2CppSrpDiscoveryStatus::Ok && !wasNull) {
                if (hadUnmarshalledNative) {
                    outInfo->pipelineAssetNativePtr = unmarshalledNativePtr;
                }
                UpdateSwapTracking(*outInfo, observedClass);
                return Il2CppSrpDiscoveryStatus::Ok;
            }
            if (st != Il2CppSrpDiscoveryStatus::Ok) {
                return st;
            }
            if (nullSource == Il2CppSrpSource::None) {
                nullSource = Il2CppSrpSource::RenderPipelineManagerStaticField;
            }
        }
    }

    // If an _Injected asset getter returned a non-null native pointer that could not be marshalled
    // AND no managed RenderPipelineManager instance was available, fail closed honestly.
    if (hadUnmarshalledNative) {
        outInfo->kind = Il2CppSrpKind::Unknown;
        outInfo->source = unmarshalledSource;
        outInfo->pipelineAssetNativePtr = unmarshalledNativePtr;
        return Il2CppSrpDiscoveryStatus::UnmarshalledNativeAsset;
    }

    // Only declare BuiltIn when available sources authoritatively rule out an active SRP:
    // either GraphicsSettings.currentRenderPipeline returned null, OR both QualitySettings
    // override AND GraphicsSettings.defaultRenderPipeline returned null. A null quality
    // override alone (or null RenderPipelineManager alone) cannot rule out an active default SRP.
    const bool provedBuiltIn =
        graphicsCurrentWasNull || (qualityOverrideWasNull && graphicsDefaultWasNull);
    if (provedBuiltIn) {
        outInfo->kind = Il2CppSrpKind::BuiltIn;
        outInfo->source = nullSource;
        UpdateSwapTracking(*outInfo, nullptr);
        return Il2CppSrpDiscoveryStatus::Ok;
    }

    outInfo->kind = Il2CppSrpKind::Unknown;
    outInfo->source = nullSource;
    return Il2CppSrpDiscoveryStatus::MissingExport;
}

} // namespace ugevr::il2cpp
