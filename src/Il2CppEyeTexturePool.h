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
    DeferredInFlight = 7,
    InFlightLeaseActive = 8,
    QuarantineFull = 9,
    LeaseCapacityReached = 10,
    ScaledBudgetExceeded = 11,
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
    uint32_t activeLeaseCount = 0u;
    uint32_t quarantinedPairCount = 0u;
    uint64_t allocations = 0ull;
    uint64_t reallocations = 0ull;
    uint64_t destructionRecoveries = 0ull;
    uint64_t steadyStateReuses = 0ull;
    uint64_t failedAllocations = 0ull;
    uint64_t rollbacks = 0ull;
    uint64_t releasedTargets = 0ull;
    uint64_t clearedActiveTargets = 0ull;
    uint64_t quarantinedTransitions = 0ull;
    uint64_t quarantineRetirements = 0ull;
};

// Native Left/Right stereo RenderTexture pool for stripped IL2CPP Unity builds.
// Composes Il2CppRuntimeApi + Il2CppRenderTextureBridge across Unity 2018-2023 direct
// and Unity 6000 _Injected marshalled ABIs with GC-handle retention, atomic pair
// allocation/rollback, resize/destruction recovery, and zero steady-state allocations.
//
// GPU-Work Retirement & Lease Ownership Contract:
//   - Callers handing raw `nativeTexturePtr` / `nativeDepthBufferPtr` handles to GPU
//     command lists or VR runtimes MUST bracket each borrow with
//     `AcquireLease(pair.generation, &leaseToken)` before submission and
//     `ReleaseLease(leaseToken)` only after that consumer's GPU fence / retirement
//     proof completes.
//   - Each `AcquireLease()` issues a unique monotonic `leaseToken` tracked in a fixed
//     inline table (`kMaxLeasesPerPair`, zero heap allocations). Duplicate or unknown
//     tokens passed to `ReleaseLease()` fail closed with `InvalidArgument` and NEVER
//     decrement another consumer's active lease.
//   - While any lease is outstanding for the active pair, resize (`AcquirePair`) and
//     `ReleasePair()` NEVER prematurely call `RenderTexture::Release()` or
//     `DestroyImmediate()` on that pair; instead they move the leased pair into a
//     fixed-capacity quarantine queue (`kMaxQuarantinedPairs`) until every outstanding
//     lease token for that pair is retired via `ReleaseLease()`.
//   - If quarantine is full while the active pair is still leased, resize fails closed
//     with `QuarantineFull` without mutating or releasing the in-flight active pair.
//   - `Reset()` fails closed with `InFlightLeaseActive` (refusing to tear down or
//     release any leased active or quarantined pair) until all leases are retired.
//   - If the pool is destroyed (`~Il2CppEyeTexturePool()`) while any pair still has
//     unretired leases, the pool intentionally detaches/retains those pairs' strong
//     GC handles (skipping `Release()`, `DestroyImmediate()`, and `FreeGcHandle()`)
//     so Unity GC cannot reclaim the wrappers while unproven GPU work is still active.
class Il2CppEyeTexturePool final {
public:
    static constexpr size_t kMaxQuarantinedPairs = 4u;
    static constexpr size_t kMaxLeasesPerPair = 8u;

    Il2CppEyeTexturePool() = default;
    ~Il2CppEyeTexturePool() noexcept;
    Il2CppEyeTexturePool(const Il2CppEyeTexturePool&) = delete;
    Il2CppEyeTexturePool& operator=(const Il2CppEyeTexturePool&) = delete;

    // Initializes against an already-initialized Il2CppRuntimeApi and Il2CppRenderTextureBridge.
    // Fails closed with InFlightLeaseActive if called while existing leases are still outstanding,
    // or MissingExport if required allocation/configuration/lifecycle exports are stripped.
    Il2CppEyeTexturePoolStatus Initialize(
        Il2CppRuntimeApi& runtimeApi,
        Il2CppRenderTextureBridge& renderTextureBridge) noexcept;

    // Borrows a unique monotonic GPU-consumer lease token on `generation` (must match the
    // active pair's generation). Must be paired 1:1 with ReleaseLease(leaseToken) once that
    // consumer's GPU work retires.
    Il2CppEyeTexturePoolStatus AcquireLease(uint32_t generation, uint64_t* outLeaseToken) noexcept;

    // Retires the exact borrow identified by `leaseToken` (active or quarantined).
    // Rejects duplicate or unknown tokens with InvalidArgument without affecting other borrows.
    // When the final lease on a quarantined pair reaches 0, its RenderTextures are
    // deterministically released, destroyed, and GC-unpinned immediately.
    Il2CppEyeTexturePoolStatus ReleaseLease(uint64_t leaseToken) noexcept;

    // Deterministic release of the active eye pair without tearing down resolved exports.
    // If the active pair still has in-flight leases, moves it into quarantine and returns
    // DeferredInFlight (or QuarantineFull if quarantine is saturated) with zero premature releases.
    Il2CppEyeTexturePoolStatus ReleasePair() noexcept;

    // Releases unleased targets and clears all resolved runtime/bridge state.
    // Fails closed with InFlightLeaseActive if any active or quarantined pair still holds
    // an outstanding GPU lease (never prematurely releases in-flight GPU textures).
    Il2CppEyeTexturePoolStatus Reset() noexcept;

    bool IsInitialized() const noexcept { return initialized_; }
    bool HasActivePair() const noexcept { return hasActivePair_; }
    bool HasOutstandingLeases() const noexcept;
    uint32_t ActiveLeaseCount() const noexcept { return activeLeaseCount_; }
    uint32_t QuarantinedPairCount() const noexcept { return diagnostics_.quarantinedPairCount; }
    const Il2CppEyeTextureDesc& ActiveDesc() const noexcept { return activeDesc_; }
    const Il2CppEyeTexturePoolDiagnostics& Diagnostics() const noexcept { return diagnostics_; }

    // Ensures a live, created Left/Right RenderTexture pair matching `desc` with valid
    // native GPU texture pointers. Reuses existing targets with zero heap allocations on
    // steady-state frames; cleanly reallocates on descriptor changes or mid-session target
    // destruction; rolls back atomically with zero leaked targets/GC handles on failure.
    Il2CppEyeTexturePoolStatus AcquirePair(
        const Il2CppEyeTextureDesc& desc,
        Il2CppEyeTexturePair* outPair,
        bool scaled = false) noexcept;

    static const char* StatusName(Il2CppEyeTexturePoolStatus status) noexcept;
    static bool IsValidDesc(const Il2CppEyeTextureDesc& desc) noexcept;
    static bool ApplyScale(Il2CppEyeTextureDesc& desc, float scale) noexcept;

private:
    struct EyeSlot {
        Il2CppGcHandle gcHandle = 0u;
        void* nativeObjectPtr = nullptr;
        void* nativeTexturePtr = nullptr;
        void* nativeDepthBufferPtr = nullptr;
        Il2CppRenderTextureInfo lastInfo{};
        bool active = false;
    };

    struct QuarantinedPair {
        EyeSlot left{};
        EyeSlot right{};
        uint32_t generation = 0u;
        uint32_t leaseCount = 0u;
        uint64_t leaseTokens[kMaxLeasesPerPair]{};
        uint64_t estimatedBytes = 0;
        bool occupied = false;
    };

    using ObjectNewFn = Il2CppObject* (*)(Il2CppClass*);
    using ResolveIcallFn = void* (*)(const char*);
    using InternalCreateFn = void (*)(Il2CppObject*);
    using SetInt32Fn = void (*)(void*, int32_t);
    using SetBoolByteFn = void (*)(void*, uint8_t);
    using GetActiveRtFn = void* (*)();
    using SetActiveRtFn = void (*)(void*);
    using DestroyImmediateFn = void (*)(void*, uint8_t);

    Il2CppObject* GetSlotManagedTarget(const EyeSlot& slot) const noexcept;
    Il2CppEyeTexturePoolStatus ValidateCapabilitiesForDesc(const Il2CppEyeTextureDesc& desc) const noexcept;
    Il2CppEyeTexturePoolStatus CreateSlot(const Il2CppEyeTextureDesc& desc, EyeSlot& outSlot) noexcept;
    void DestroySlot(EyeSlot& slot) noexcept;
    bool MoveActivePairToQuarantine() noexcept;
    bool RevalidateSteadyStateSlot(
        const Il2CppEyeTextureDesc& desc,
        EyeSlot& slot,
        bool& outDestroyed,
        Il2CppObject*& outManagedObj) noexcept;
    static void PopulateTarget(const EyeSlot& slot, Il2CppObject* managedObj, Il2CppEyeTextureTarget& outTarget) noexcept;

    Il2CppRuntimeApi* api_ = nullptr;
    Il2CppRenderTextureBridge* rtBridge_ = nullptr;
    Il2CppClass* renderTextureClass_ = nullptr;
    bool initialized_ = false;
    bool hasActivePair_ = false;
    uint32_t activeGeneration_ = 0u;
    uint32_t activeLeaseCount_ = 0u;
    uint64_t activeLeaseTokens_[kMaxLeasesPerPair]{};
    uint64_t nextLeaseToken_ = 1ull;
    Il2CppEyeTextureDesc activeDesc_{};
    uint64_t activeScaledBytes_ = 0;
    EyeSlot left_{};
    EyeSlot right_{};
    QuarantinedPair quarantine_[kMaxQuarantinedPairs]{};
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
    GetActiveRtFn getActive_ = nullptr;
    SetActiveRtFn setActive_ = nullptr;
    DestroyImmediateFn destroyImmediate_ = nullptr;
};

} // namespace ugevr::il2cpp
