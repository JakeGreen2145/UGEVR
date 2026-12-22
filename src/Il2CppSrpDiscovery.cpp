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

struct SafeClassChain {
    Il2CppClass* classes[Il2CppRuntimeApi::kMaxInheritanceDepth]{};
    char namespaces[Il2CppRuntimeApi::kMaxInheritanceDepth][128]{};
    char names[Il2CppRuntimeApi::kMaxInheritanceDepth][128]{};
    uint32_t depth = 0u;
    bool matchesRequiredBase = false;
};

SehReadResult SafeInspectObjectClassChain(
    const Il2CppRuntimeExports& exports,
    Il2CppObject* obj,
    Il2CppClass* requiredBase,
    SafeClassChain& outChain) noexcept {
    outChain.depth = 0u;
    outChain.matchesRequiredBase = (requiredBase == nullptr);
    if (!obj || !exports.object_get_class || !exports.class_get_name) {
        return SehReadResult::NullOrMissing;
    }

    __try {
        Il2CppClass* cls = exports.object_get_class(obj);
        if (!cls) return SehReadResult::NullOrMissing;

        if (requiredBase != nullptr) {
            if (cls == requiredBase) {
                outChain.matchesRequiredBase = true;
            } else if (exports.class_is_subclass_of) {
                outChain.matchesRequiredBase = exports.class_is_subclass_of(cls, requiredBase, false);
            }
        }

        Il2CppClass* current = cls;
        for (int i = 0; current && i < Il2CppRuntimeApi::kMaxInheritanceDepth; ++i) {
            if (requiredBase != nullptr && current == requiredBase) {
                outChain.matchesRequiredBase = true;
            }
            const char* ns = exports.class_get_namespace ? exports.class_get_namespace(current) : "";
            const char* name = exports.class_get_name(current);
            if (outChain.depth == 0u && (!name || name[0] == '\0')) {
                outChain.depth = 0u;
                outChain.matchesRequiredBase = false;
                return SehReadResult::NullOrMissing;
            }
            outChain.classes[outChain.depth] = current;
            SafeCopyCString(outChain.namespaces[outChain.depth], sizeof(outChain.namespaces[0]), ns);
            SafeCopyCString(outChain.names[outChain.depth], sizeof(outChain.names[0]), name);
            ++outChain.depth;

            if (!exports.class_get_parent) break;
            Il2CppClass* parent = exports.class_get_parent(current);
            if (!parent || parent == current) break;
            current = parent;
        }
        return (outChain.depth > 0u) ? SehReadResult::Ok : SehReadResult::NullOrMissing;
    } __except (GetExceptionCode() == EXCEPTION_ACCESS_VIOLATION ||
                GetExceptionCode() == EXCEPTION_IN_PAGE_ERROR ||
                GetExceptionCode() == EXCEPTION_DATATYPE_MISALIGNMENT
                    ? EXCEPTION_EXECUTE_HANDLER
                    : EXCEPTION_CONTINUE_SEARCH) {
        outChain.depth = 0u;
        outChain.matchesRequiredBase = false;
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
    if (!text || !prefix) return false;
    while (*prefix != '\0') {
        if (*text != *prefix) return false;
        ++text;
        ++prefix;
    }
    return *text == '\0' || *text == '.';
}

Il2CppSrpKind Il2CppSrpDiscovery::ClassifySingleClass(
    const char* ns,
    const char* name,
    bool& outIsLightweight) noexcept {
    outIsLightweight = false;
    if (!name || name[0] == '\0') return Il2CppSrpKind::Unknown;

    // HDRP
    if (StartsWith(ns, "UnityEngine.Rendering.HighDefinition") ||
        StartsWith(ns, "UnityEngine.Experimental.Rendering.HDPipeline") ||
        std::strcmp(name, "HDRenderPipelineAsset") == 0 ||
        std::strcmp(name, "HDRenderPipeline") == 0) {
        return Il2CppSrpKind::HDRP;
    }

    // Legacy LWRP (Unity 2018-2019.2 precursor to URP)
    if (StartsWith(ns, "UnityEngine.Rendering.LWRP") ||
        StartsWith(ns, "UnityEngine.Experimental.Rendering.LightweightPipeline") ||
        std::strcmp(name, "LightweightRenderPipelineAsset") == 0 ||
        std::strcmp(name, "LightweightRenderPipeline") == 0) {
        outIsLightweight = true;
        return Il2CppSrpKind::URP;
    }

    // URP
    if (StartsWith(ns, "UnityEngine.Rendering.Universal") ||
        StartsWith(ns, "UnityEngine.Experimental.Rendering.Universal") ||
        std::strcmp(name, "UniversalRenderPipelineAsset") == 0 ||
        std::strcmp(name, "UniversalRenderPipeline") == 0) {
        return Il2CppSrpKind::URP;
    }

    return Il2CppSrpKind::Unknown;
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
    hasLastValid_ = false;
    lastKind_ = Il2CppSrpKind::Unknown;
    lastAssetNativePtr_ = nullptr;
    lastInstanceObject_ = nullptr;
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
        uint32_t directHits = 0u;
        if (ResolveAny<GetPtrNoArgsFn>(resolver, kDirectGraphicsCurrent, 2u)) ++directHits;
        if (ResolveAny<GetPtrNoArgsFn>(resolver, kDirectQualityPipeline, 2u)) ++directHits;
        if (ResolveAny<GetPtrNoArgsFn>(resolver, kDirectGraphicsDefault, 3u)) ++directHits;

        uint32_t marshalledHits = 0u;
        if (ResolveAny<GetPtrNoArgsFn>(resolver, kMarshalledGraphicsCurrent, 2u)) ++marshalledHits;
        if (ResolveAny<GetPtrNoArgsFn>(resolver, kMarshalledQualityPipeline, 2u)) ++marshalledHits;
        if (ResolveAny<GetPtrNoArgsFn>(resolver, kMarshalledGraphicsDefault, 3u)) ++marshalledHits;

        if (marshalledHits > 0u || directHits > 0u) {
            const bool marshalled = marshalledHits > directHits;
            diagnostics_.abiMode = marshalled
                ? Il2CppSrpAbiMode::Marshalled6000
                : Il2CppSrpAbiMode::Direct2018To2023;

            getGraphicsCurrentPipeline_ = ResolveAny<GetPtrNoArgsFn>(
                resolver,
                marshalled ? kMarshalledGraphicsCurrent : kDirectGraphicsCurrent,
                2u);
            getQualityRenderPipeline_ = ResolveAny<GetPtrNoArgsFn>(
                resolver,
                marshalled ? kMarshalledQualityPipeline : kDirectQualityPipeline,
                2u);
            getGraphicsDefaultPipeline_ = ResolveAny<GetPtrNoArgsFn>(
                resolver,
                marshalled ? kMarshalledGraphicsDefault : kDirectGraphicsDefault,
                3u);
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
    Il2CppSrpInfo& outInfo) noexcept {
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
    SafeClassChain chain{};
    const SehReadResult clsRes = SafeInspectObjectClassChain(
        api_->Exports(), assetObj, renderPipelineAssetClass_, chain);
    if (clsRes == SehReadResult::ReadFault) {
        ++diagnostics_.readFaults;
        return Il2CppSrpDiscoveryStatus::ReadFault;
    }
    if (clsRes != SehReadResult::Ok || !chain.matchesRequiredBase) {
        return Il2CppSrpDiscoveryStatus::InvalidObjectType;
    }

    Il2CppSrpKind kind = Il2CppSrpKind::CustomSrp;
    bool isLightweight = false;
    bool isSubclassOfStandard = false;
    for (uint32_t i = 0u; i < chain.depth; ++i) {
        bool lw = false;
        const Il2CppSrpKind k = ClassifySingleClass(chain.namespaces[i], chain.names[i], lw);
        if (k != Il2CppSrpKind::Unknown) {
            kind = k;
            isLightweight = lw;
            isSubclassOfStandard = (i > 0u);
            break;
        }
    }

    outInfo.kind = kind;
    outInfo.source = source;
    outInfo.pipelineAssetObject = assetObj;
    outInfo.pipelineAssetNativePtr = nativePtr;
    outInfo.isLightweightLegacyUrp = isLightweight;
    outInfo.isCustomSubclassOfStandardSrp = isSubclassOfStandard;
    SafeCopyCString(outInfo.classNamespace, sizeof(outInfo.classNamespace), chain.namespaces[0]);
    SafeCopyCString(outInfo.className, sizeof(outInfo.className), chain.names[0]);
    return Il2CppSrpDiscoveryStatus::Ok;
}

Il2CppSrpDiscoveryStatus Il2CppSrpDiscovery::InspectManagedPipelineInstance(
    Il2CppObject* instanceObj,
    Il2CppSrpSource source,
    Il2CppSrpInfo& outInfo) noexcept {
    // RenderPipeline is a pure C# System.Object subclass (NOT a UnityEngine.Object),
    // so validate via SEH-guarded class/parent inspection rather than m_CachedPtr.
    if (!renderPipelineClass_) {
        return Il2CppSrpDiscoveryStatus::InvalidObjectType;
    }
    SafeClassChain chain{};
    const SehReadResult clsRes = SafeInspectObjectClassChain(
        api_->Exports(), instanceObj, renderPipelineClass_, chain);
    if (clsRes == SehReadResult::ReadFault) {
        ++diagnostics_.readFaults;
        return Il2CppSrpDiscoveryStatus::ReadFault;
    }
    if (clsRes != SehReadResult::Ok || !chain.matchesRequiredBase) {
        return Il2CppSrpDiscoveryStatus::InvalidObjectType;
    }

    Il2CppSrpKind kind = Il2CppSrpKind::CustomSrp;
    bool isLightweight = false;
    bool isSubclassOfStandard = false;
    for (uint32_t i = 0u; i < chain.depth; ++i) {
        bool lw = false;
        const Il2CppSrpKind k = ClassifySingleClass(chain.namespaces[i], chain.names[i], lw);
        if (k != Il2CppSrpKind::Unknown) {
            kind = k;
            isLightweight = lw;
            isSubclassOfStandard = (i > 0u);
            break;
        }
    }

    outInfo.kind = kind;
    outInfo.source = source;
    outInfo.pipelineInstanceObject = instanceObj;
    outInfo.isLightweightLegacyUrp = isLightweight;
    outInfo.isCustomSubclassOfStandardSrp = isSubclassOfStandard;
    SafeCopyCString(outInfo.classNamespace, sizeof(outInfo.classNamespace), chain.namespaces[0]);
    SafeCopyCString(outInfo.className, sizeof(outInfo.className), chain.names[0]);
    return Il2CppSrpDiscoveryStatus::Ok;
}

Il2CppSrpDiscoveryStatus Il2CppSrpDiscovery::QueryRawAssetSource(
    void* rawReturn,
    Il2CppSrpSource source,
    bool& outWasNull,
    Il2CppSrpInfo& outInfo) noexcept {
    outWasNull = false;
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
        return InspectManagedAsset(managed, rawReturn, source, outInfo);
    }

    return InspectManagedAsset(static_cast<Il2CppObject*>(rawReturn), nullptr, source, outInfo);
}

Il2CppSrpDiscoveryStatus Il2CppSrpDiscovery::QueryManagedPipelineSource(
    Il2CppObject* rawInstance,
    Il2CppSrpSource source,
    bool& outWasNull,
    Il2CppSrpInfo& outInfo) noexcept {
    outWasNull = false;
    if (!rawInstance) {
        outWasNull = true;
        return Il2CppSrpDiscoveryStatus::Ok;
    }
    return InspectManagedPipelineInstance(rawInstance, source, outInfo);
}

void Il2CppSrpDiscovery::UpdateSwapTracking(Il2CppSrpInfo& info) noexcept {
    const bool same =
        hasLastValid_ &&
        info.kind == lastKind_ &&
        info.pipelineAssetNativePtr == lastAssetNativePtr_ &&
        info.pipelineInstanceObject == lastInstanceObject_ &&
        std::strcmp(info.classNamespace, lastNamespace_) == 0 &&
        std::strcmp(info.className, lastName_) == 0;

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
        const Il2CppSrpDiscoveryStatus st = QueryRawAssetSource(
            getGraphicsCurrentPipeline_(),
            Il2CppSrpSource::GraphicsSettingsCurrentPipeline,
            wasNull,
            *outInfo);
        if (st == Il2CppSrpDiscoveryStatus::Ok && !wasNull) {
            UpdateSwapTracking(*outInfo);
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
        const Il2CppSrpDiscoveryStatus st = QueryRawAssetSource(
            getQualityRenderPipeline_(),
            Il2CppSrpSource::QualitySettingsRenderPipeline,
            wasNull,
            *outInfo);
        if (st == Il2CppSrpDiscoveryStatus::Ok && !wasNull) {
            UpdateSwapTracking(*outInfo);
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
        const Il2CppSrpDiscoveryStatus st = QueryRawAssetSource(
            getGraphicsDefaultPipeline_(),
            Il2CppSrpSource::GraphicsSettingsDefaultPipeline,
            wasNull,
            *outInfo);
        if (st == Il2CppSrpDiscoveryStatus::Ok && !wasNull) {
            UpdateSwapTracking(*outInfo);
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
        auto* rawInstance = static_cast<Il2CppObject*>(getManagerCurrentPipeline_());
        const Il2CppSrpDiscoveryStatus st = QueryManagedPipelineSource(
            rawInstance,
            Il2CppSrpSource::RenderPipelineManagerIcall,
            wasNull,
            *outInfo);
        if (st == Il2CppSrpDiscoveryStatus::Ok && !wasNull) {
            if (hadUnmarshalledNative) {
                outInfo->pipelineAssetNativePtr = unmarshalledNativePtr;
            }
            UpdateSwapTracking(*outInfo);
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
            const Il2CppSrpDiscoveryStatus st = QueryManagedPipelineSource(
                rawInstance,
                Il2CppSrpSource::RenderPipelineManagerStaticField,
                wasNull,
                *outInfo);
            if (st == Il2CppSrpDiscoveryStatus::Ok && !wasNull) {
                if (hadUnmarshalledNative) {
                    outInfo->pipelineAssetNativePtr = unmarshalledNativePtr;
                }
                UpdateSwapTracking(*outInfo);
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
        UpdateSwapTracking(*outInfo);
        return Il2CppSrpDiscoveryStatus::Ok;
    }

    outInfo->kind = Il2CppSrpKind::Unknown;
    outInfo->source = nullSource;
    return Il2CppSrpDiscoveryStatus::MissingExport;
}

} // namespace ugevr::il2cpp
