#pragma once

#include "Il2CppRuntimeApi.h"

#include <cstdint>

namespace ugevr::il2cpp {

enum class Il2CppSrpAbiMode : uint8_t {
    Unknown = 0,
    Direct2018To2023 = 1,
    Marshalled6000 = 2,
};

enum class Il2CppSrpKind : uint8_t {
    Unknown = 0,
    BuiltIn = 1,
    URP = 2,
    HDRP = 3,
    CustomSrp = 4,
};

enum class Il2CppSrpSource : uint8_t {
    None = 0,
    GraphicsSettingsCurrentPipeline = 1,
    QualitySettingsRenderPipeline = 2,
    GraphicsSettingsDefaultPipeline = 3,
    RenderPipelineManagerIcall = 4,
    RenderPipelineManagerStaticField = 5,
};

enum class Il2CppSrpDiscoveryStatus : int32_t {
    Ok = 0,
    NotInitialized = 1,
    InvalidArgument = 2,
    MissingExport = 3,
    DestroyedAsset = 4,
    InvalidObjectType = 5,
    ReadFault = 6,
    UnmarshalledNativeAsset = 7,
};

using Il2CppSrpMarshalObjectFn = Il2CppObject* (*)(void* nativeObject, void* user);

struct Il2CppSrpInfo {
    Il2CppSrpKind kind = Il2CppSrpKind::Unknown;
    Il2CppSrpSource source = Il2CppSrpSource::None;
    Il2CppObject* pipelineAssetObject = nullptr;
    void* pipelineAssetNativePtr = nullptr;
    Il2CppObject* pipelineInstanceObject = nullptr;
    uint32_t pipelineGeneration = 0u;
    bool changed = false;
    bool isLightweightLegacyUrp = false;
    bool isCustomSubclassOfStandardSrp = false;
    char classNamespace[128]{};
    char className[128]{};
};

struct Il2CppSrpDiscoveryDiagnostics {
    Il2CppSrpAbiMode abiMode = Il2CppSrpAbiMode::Unknown;
    bool initialized = false;
    bool hasResolveIcallExport = false;
    bool hasGraphicsSettingsCurrentIcall = false;
    bool hasQualitySettingsPipelineIcall = false;
    bool hasGraphicsSettingsDefaultIcall = false;
    bool hasRenderPipelineManagerIcall = false;
    bool hasRenderPipelineManagerStaticField = false;
    bool hasMarshalCallback = false;
    bool hasRenderPipelineAssetClass = false;
    bool hasRenderPipelineClass = false;
    uint32_t resolvedSourceCount = 0u;
    uint32_t currentGeneration = 0u;
    uint64_t totalPolls = 0ull;
    uint64_t steadyStatePolls = 0ull;
    uint64_t pipelineSwapCount = 0ull;
    uint64_t destroyedAssetFaults = 0ull;
    uint64_t readFaults = 0ull;
};

// Native IL2CPP Scriptable Render Pipeline (SRP) discovery for stripped Unity builds.
// Composes Il2CppRuntimeApi + il2cpp_resolve_icall across Unity 2018-2023 direct and
// Unity 6000 _Injected marshalled ABIs with SEH + m_CachedPtr liveness validation,
// steady-state pipeline-swap detection, fail-closed stripped diagnostics, and zero
// steady-state heap allocations.
class Il2CppSrpDiscovery final {
public:
    Il2CppSrpDiscovery() = default;
    ~Il2CppSrpDiscovery() = default;
    Il2CppSrpDiscovery(const Il2CppSrpDiscovery&) = delete;
    Il2CppSrpDiscovery& operator=(const Il2CppSrpDiscovery&) = delete;

    // Initializes against an already-initialized Il2CppRuntimeApi.
    // On Unity 6000 _Injected builds, pass `marshalNativeObject` to turn native
    // RenderPipelineAsset* pointers returned by GraphicsSettings/QualitySettings _Injected
    // icalls into managed Il2CppObject* wrappers for SEH-safe class inspection.
    // Fails closed with MissingExport if all pipeline discovery sources are stripped,
    // while retaining Diagnostics() for callers.
    Il2CppSrpDiscoveryStatus Initialize(
        Il2CppRuntimeApi& runtimeApi,
        Il2CppSrpMarshalObjectFn marshalNativeObject = nullptr,
        void* marshalUser = nullptr) noexcept;

    void Reset() noexcept;

    bool IsInitialized() const noexcept { return initialized_; }
    Il2CppSrpAbiMode AbiMode() const noexcept { return diagnostics_.abiMode; }
    const Il2CppSrpDiscoveryDiagnostics& Diagnostics() const noexcept { return diagnostics_; }

    // Polls the active render pipeline with zero heap allocations and detects
    // runtime pipeline/asset swaps via `outInfo->pipelineGeneration` and `outInfo->changed`.
    Il2CppSrpDiscoveryStatus Poll(Il2CppSrpInfo* outInfo) noexcept;

    static const char* KindName(Il2CppSrpKind kind) noexcept;
    static const char* StatusName(Il2CppSrpDiscoveryStatus status) noexcept;

private:
    using ResolveIcallFn = void* (*)(const char*);
    using GetPtrNoArgsFn = void* (*)();

    struct InspectedClassInfo {
        Il2CppClass* klass = nullptr;
        Il2CppSrpKind kind = Il2CppSrpKind::Unknown;
        bool isLightweightLegacyUrp = false;
        bool isCustomSubclassOfStandardSrp = false;
        char classNamespace[128]{};
        char className[128]{};
    };

    Il2CppSrpDiscoveryStatus InspectManagedAsset(
        Il2CppObject* assetObj,
        void* expectedNativePtr,
        Il2CppSrpSource source,
        Il2CppSrpInfo& outInfo,
        Il2CppClass*& outClass) noexcept;

    Il2CppSrpDiscoveryStatus InspectManagedPipelineInstance(
        Il2CppObject* instanceObj,
        Il2CppSrpSource source,
        Il2CppSrpInfo& outInfo,
        Il2CppClass*& outClass) noexcept;

    Il2CppSrpDiscoveryStatus QueryRawAssetSource(
        void* rawReturn,
        Il2CppSrpSource source,
        bool& outWasNull,
        Il2CppSrpInfo& outInfo,
        Il2CppClass*& outClass) noexcept;

    Il2CppSrpDiscoveryStatus QueryManagedPipelineSource(
        Il2CppObject* rawInstance,
        Il2CppSrpSource source,
        bool& outWasNull,
        Il2CppSrpInfo& outInfo,
        Il2CppClass*& outClass) noexcept;

    void UpdateSwapTracking(Il2CppSrpInfo& info, Il2CppClass* observedClass) noexcept;

    static bool StartsWith(const char* text, const char* prefix) noexcept;
    static Il2CppSrpKind ClassifySingleClass(
        const char* ns,
        const char* name,
        bool& outIsLightweight) noexcept;

    Il2CppRuntimeApi* api_ = nullptr;
    Il2CppSrpMarshalObjectFn marshalNativeObject_ = nullptr;
    void* marshalUser_ = nullptr;
    Il2CppClass* renderPipelineAssetClass_ = nullptr;
    Il2CppClass* renderPipelineClass_ = nullptr;
    FieldInfo* currentPipelineStaticField_ = nullptr;
    bool initialized_ = false;
    Il2CppSrpDiscoveryDiagnostics diagnostics_{};

    GetPtrNoArgsFn getGraphicsCurrentPipeline_ = nullptr;
    GetPtrNoArgsFn getQualityRenderPipeline_ = nullptr;
    GetPtrNoArgsFn getGraphicsDefaultPipeline_ = nullptr;
    GetPtrNoArgsFn getManagerCurrentPipeline_ = nullptr;

    // Cached validated class metadata for zero-walk steady-state polling.
    InspectedClassInfo cachedAssetClass_{};
    InspectedClassInfo cachedInstanceClass_{};

    // Last valid observation for zero-alloc pipeline swap detection.
    bool hasLastValid_ = false;
    Il2CppSrpKind lastKind_ = Il2CppSrpKind::Unknown;
    void* lastAssetNativePtr_ = nullptr;
    Il2CppObject* lastInstanceObject_ = nullptr;
    Il2CppClass* lastClass_ = nullptr;
    char lastNamespace_[128]{};
    char lastName_[128]{};
};

} // namespace ugevr::il2cpp
