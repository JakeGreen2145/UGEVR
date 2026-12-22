#pragma once

#include "Il2CppRenderTextureBridge.h"
#include "Il2CppRuntimeApi.h"

#include <cstdint>

namespace ugevr::il2cpp {

enum class Il2CppEyeTexturePoolStatus : int32_t {
    Ok = 0,
    NotInitialized = 1,
    InvalidArgument = 2,
    MissingExport = 3,
    CreationFailed = 4,
    NativePointerUnavailable = 5,
    ValidationFailed = 6,
};

struct Il2CppEyeTextureDesc {
    static constexpr int32_t kUnspecifiedFormat = -1;
    static constexpr int32_t kMaxDimension = 16384;

    int32_t width = 0;
    int32_t height = 0;
    int32_t graphicsFormat = kUnspecifiedFormat;
    int32_t legacyFormat = kUnspecifiedFormat;
    int32_t depthStencilFormat = kUnspecifiedFormat;
    int32_t depthBits = 0;
    int32_t antiAliasing = 1;
    bool configureSrgb = false;
    bool srgb = true;

    bool operator==(const Il2CppEyeTextureDesc& other) const noexcept {
        return width == other.width &&
               height == other.height &&
               graphicsFormat == other.graphicsFormat &&
               legacyFormat == other.legacyFormat &&
               depthStencilFormat == other.depthStencilFormat &&
               depthBits == other.depthBits &&
               antiAliasing == other.antiAliasing &&
               configureSrgb == other.configureSrgb &&
               (!configureSrgb || srgb == other.srgb);
    }

    bool operator!=(const Il2CppEyeTextureDesc& other) const noexcept {
        return !(*this == other);
    }
};

struct Il2CppEyeTextureTarget {
    Il2CppObject* managedObject = nullptr;
    void* nativeObjectPtr = nullptr;
    void* nativeTexturePtr = nullptr;
    void* nativeDepthBufferPtr = nullptr;
    int32_t width = 0;
    int32_t height = 0;
    int32_t graphicsFormat = 0;
    int32_t legacyFormat = 0;
    int32_t depthStencilFormat = 0;
    int32_t antiAliasing = 1;
    bool srgb = false;
    bool isCreated = false;
};

struct Il2CppEyeTexturePair {
    Il2CppEyeTextureTarget left{};
    Il2CppEyeTextureTarget right{};
    bool reallocatedThisCall = false;
    bool recoveredFromDestruction = false;
    bool recoveredFromConfigChange = false;
    uint32_t generation = 0u;
};

struct Il2CppEyeTexturePoolDiagnostics {
    Il2CppRenderTextureAbiMode abiMode = Il2CppRenderTextureAbiMode::Unknown;
    bool initialized = false;
    bool hasObjectNewExport = false;
    bool hasGcHandles = false;
    bool hasRenderTextureClass = false;
    bool hasInternalCreate = false;
    bool hasSetWidth = false;
    bool hasSetHeight = false;
    bool hasSetGraphicsFormat = false;
    bool hasSetLegacyFormat = false;
    bool hasSetDepthStencilFormat = false;
    bool hasSetDepthBits = false;
    bool hasSetAntiAliasing = false;
    bool hasSetSrgb = false;
    bool hasDestroyImmediate = false;
    bool hasActivePair = false;
    uint32_t generation = 0u;
    uint64_t allocations = 0ull;
    uint64_t reallocations = 0ull;
    uint64_t destructionRecoveries = 0ull;
    uint64_t steadyStateReuses = 0ull;
    uint64_t failedAllocations = 0ull;
    uint64_t rollbacks = 0ull;
    uint64_t releasedTargets = 0ull;
};

// Native Left/Right stereo RenderTexture pool for stripped IL2CPP Unity builds.
// Composes Il2CppRuntimeApi + Il2CppRenderTextureBridge across Unity 2018-2023 direct
// and Unity 6000 _Injected marshalled ABIs with GC-handle retention, atomic pair
// allocation/rollback, resize/destruction recovery, and zero steady-state allocations.
class Il2CppEyeTexturePool final {
public:
    Il2CppEyeTexturePool() = default;
    ~Il2CppEyeTexturePool() noexcept { Reset(); }
    Il2CppEyeTexturePool(const Il2CppEyeTexturePool&) = delete;
    Il2CppEyeTexturePool& operator=(const Il2CppEyeTexturePool&) = delete;

    // Initializes against an already-initialized Il2CppRuntimeApi and Il2CppRenderTextureBridge.
    // Fails closed with MissingExport if required allocation/configuration/lifecycle exports
    // are stripped, while retaining Diagnostics() for callers.
    Il2CppEyeTexturePoolStatus Initialize(
        Il2CppRuntimeApi& runtimeApi,
        Il2CppRenderTextureBridge& renderTextureBridge) noexcept;

    // Deterministic release of active eye targets and GC handles without tearing down resolved exports.
    void ReleasePair() noexcept;

    // Releases active eye targets and clears all resolved runtime/bridge state.
    void Reset() noexcept;

    bool IsInitialized() const noexcept { return initialized_; }
    bool HasActivePair() const noexcept { return hasActivePair_; }
    const Il2CppEyeTextureDesc& ActiveDesc() const noexcept { return activeDesc_; }
    const Il2CppEyeTexturePoolDiagnostics& Diagnostics() const noexcept { return diagnostics_; }

    // Ensures a live, created Left/Right RenderTexture pair matching `desc` with valid
    // native GPU texture pointers. Reuses existing targets with zero heap allocations on
    // steady-state frames; cleanly reallocates on descriptor changes or mid-session target
    // destruction; rolls back atomically with zero leaked targets/GC handles on failure.
    Il2CppEyeTexturePoolStatus AcquirePair(
        const Il2CppEyeTextureDesc& desc,
        Il2CppEyeTexturePair* outPair) noexcept;

    static const char* StatusName(Il2CppEyeTexturePoolStatus status) noexcept;
    static bool IsValidDesc(const Il2CppEyeTextureDesc& desc) noexcept;

private:
    struct EyeSlot {
        ScopedIl2CppGcHandle gcHandle{};
        void* nativeObjectPtr = nullptr;
        void* nativeTexturePtr = nullptr;
        void* nativeDepthBufferPtr = nullptr;
        Il2CppRenderTextureInfo lastInfo{};
        bool active = false;
    };

    using ObjectNewFn = Il2CppObject* (*)(Il2CppClass*);
    using ResolveIcallFn = void* (*)(const char*);
    using InternalCreateFn = void (*)(Il2CppObject*);
    using SetInt32Fn = void (*)(void*, int32_t);
    using SetBoolByteFn = void (*)(void*, uint8_t);
    using DestroyImmediateFn = void (*)(void*, uint8_t);

    Il2CppEyeTexturePoolStatus ValidateCapabilitiesForDesc(const Il2CppEyeTextureDesc& desc) const noexcept;
    Il2CppEyeTexturePoolStatus CreateSlot(const Il2CppEyeTextureDesc& desc, EyeSlot& outSlot) noexcept;
    void DestroySlot(EyeSlot& slot) noexcept;
    bool RevalidateSteadyStateSlot(
        const Il2CppEyeTextureDesc& desc,
        EyeSlot& slot,
        bool& outDestroyed) noexcept;
    static void PopulateTarget(const EyeSlot& slot, Il2CppObject* managedObj, Il2CppEyeTextureTarget& outTarget) noexcept;

    Il2CppRuntimeApi* api_ = nullptr;
    Il2CppRenderTextureBridge* rtBridge_ = nullptr;
    Il2CppClass* renderTextureClass_ = nullptr;
    bool initialized_ = false;
    bool hasActivePair_ = false;
    Il2CppEyeTextureDesc activeDesc_{};
    EyeSlot left_{};
    EyeSlot right_{};
    Il2CppEyeTexturePoolDiagnostics diagnostics_{};

    ObjectNewFn objectNew_ = nullptr;
    InternalCreateFn internalCreate_ = nullptr;
    SetInt32Fn setWidth_ = nullptr;
    SetInt32Fn setHeight_ = nullptr;
    SetInt32Fn setColorFormat_ = nullptr;
    SetInt32Fn setGraphicsFormat_ = nullptr;
    SetInt32Fn setLegacyFormat_ = nullptr;
    SetInt32Fn setDepthStencilFormat_ = nullptr;
    SetInt32Fn setDepthBits_ = nullptr;
    SetInt32Fn setAntiAliasing_ = nullptr;
    SetBoolByteFn setSrgbReadWrite_ = nullptr;
    DestroyImmediateFn destroyImmediate_ = nullptr;
};

} // namespace ugevr::il2cpp
