#pragma once

#include "Il2CppTransformPose.h"
#include "Il2CppTrackedChanges.h"

#include <cstddef>
#include <cstdint>

namespace ugevr::il2cpp {

enum class Il2CppAudioAbiMode : uint8_t {
    Unknown = 0,
    Direct2018To2023 = 1,
    Marshalled6000 = 2,
};

enum class Il2CppAudioStatus : int32_t {
    Ok = 0,
    NotInitialized = 1,
    WrongThread = 2,
    InvalidArgument = 3,
    InvalidValue = 4,
    MissingExport = 5,
    InvalidObjectType = 6,
    DestroyedObject = 7,
    NoActiveListener = 8,
    ReadFault = 9,
    CapacityReached = 10,
    NotTracked = 11,
    WriteVerificationFailed = 12,
    AllocationFailed = 13,
};

using Il2CppAudioMarshalObjectFn = Il2CppObject* (*)(void* nativeObject, void* user);

using Il2CppAudioVec3 = Il2CppVec3f;
using Il2CppAudioQuat = Il2CppQuatf;
using Il2CppAudioPose = UnityPose;

struct Il2CppAudioListenerInfo {
    bool found = false;
    bool isActiveAndEnabled = false;
    Il2CppObject* listenerObject = nullptr;
    void* listenerNativePtr = nullptr;
    Il2CppObject* transformObject = nullptr;
    void* transformNativePtr = nullptr;
    Il2CppAudioPose worldPose{};
};

struct Il2CppAudioRestoreSummary {
    uint32_t attemptedCount = 0u;
    uint32_t restoredCount = 0u;
    uint32_t skippedDestroyedOrReplacedCount = 0u;
    uint32_t faultCount = 0u;
};

struct Il2CppAudioDiagnostics {
    Il2CppAudioAbiMode abiMode = Il2CppAudioAbiMode::Unknown;
    bool initialized = false;
    uint32_t ownerThreadId = 0u;
    bool hasResolveIcallExport = false;
    bool hasAudioListenerClass = false;
    bool hasTransformClass = false;
    bool hasGcHandles = false;
    bool hasFindObjectsOfType = false;
    bool hasIsActiveAndEnabled = false;
    bool hasGetTransform = false;
    bool hasWorldPoseRead = false;
    bool hasWorldPoseWrite = false;
    bool supportsDiscovery = false;
    bool supportsReversibleSync = false;
    uint32_t resolvedIcallCount = 0u;
    uint32_t trackedListenerCount = 0u;
    uint64_t discoveryScans = 0ull;
    uint64_t totalPoseReads = 0ull;
    uint64_t totalPoseSyncs = 0ull;
    uint64_t totalRestorations = 0ull;
    uint64_t destroyedOrReplacedSkips = 0ull;
    uint64_t readFaults = 0ull;
    uint64_t verificationFailures = 0ull;
};

// Native IL2CPP spatial-audio bridge for UnityEngine.AudioListener in stripped IL2CPP builds.
// Discovers the active AudioListener via bounded FindObjectsOfType scan, caches and revalidates
// its managed + native identity on steady-state frames (0 allocations, 0 redundant scans), and
// reversibly synchronizes HMD world position + rotation onto the listener's Transform with:
//   - SEH + m_CachedPtr + AudioListener/Transform subclass + nativePtr == entry.nativePtr guards,
//   - Finite-position / unit-quaternion validation & record-before-mutate transactional restore,
//   - Owner-thread enforcement, off-thread destructor GC-handle custody (0 frees off-thread),
//   - Fail-closed stripped-icall diagnostics across Unity 2018-2023 direct and Unity 6000 _Injected.
class Il2CppAudioListenerBridge final {
public:
    static constexpr size_t kMaxTrackedListeners = 16u;
    static constexpr uint32_t kMaxScannedListeners = 32u;

    Il2CppAudioListenerBridge() = default;
    ~Il2CppAudioListenerBridge() noexcept;
    Il2CppAudioListenerBridge(const Il2CppAudioListenerBridge&) = delete;
    Il2CppAudioListenerBridge& operator=(const Il2CppAudioListenerBridge&) = delete;

    Il2CppAudioStatus Initialize(
        Il2CppRuntimeApi& runtimeApi,
        Il2CppAudioAbiMode abiOverride = Il2CppAudioAbiMode::Unknown,
        Il2CppAudioMarshalObjectFn marshalNativeObject = nullptr,
        void* marshalUser = nullptr,
        size_t arrayDataOffset = 32u) noexcept;

    // Restores all tracked AudioListener transforms and releases runtime state.
    // Fails closed on WrongThread or when RestoreAll() fails (retaining tracked entries
    // and GC handles so callers can retry safely).
    Il2CppAudioStatus Reset() noexcept;

    bool IsInitialized() const noexcept { return initialized_; }
    uint32_t OwnerThreadId() const noexcept { return ownerThreadId_; }
    Il2CppAudioAbiMode AbiMode() const noexcept { return diagnostics_.abiMode; }
    uint32_t TrackedListenerCount() const noexcept { return diagnostics_.trackedListenerCount; }
    const Il2CppAudioDiagnostics& Diagnostics() const noexcept { return diagnostics_; }

    // Discovers the active & enabled UnityEngine.AudioListener (bounded scan, 0 heap allocs)
    // and resolves its Transform and current world pose. Reuses the cached active listener
    // on steady-state calls when `forceRediscover == false` and the cached listener is still
    // live, enabled, and retains its original nativePtr identity.
    Il2CppAudioStatus DiscoverActiveListener(
        Il2CppAudioListenerInfo* outInfo,
        bool forceRediscover = false) noexcept;

    // Reads the current world pose of a specific validated AudioListener's Transform.
    Il2CppAudioStatus ReadListenerPose(
        Il2CppObject* listenerObject,
        Il2CppAudioPose* outPose) noexcept;

    // Reversibly applies HMD world position & rotation to the active AudioListener's Transform.
    // Validates finite position + unit quaternion BEFORE any mutation, captures original pose
    // and strong GC handle(s) BEFORE writing, verifies read-back, and rolls back on partial fault.
    Il2CppAudioStatus SyncActiveListenerPose(
        const Il2CppAudioPose& hmdWorldPose,
        Il2CppAudioListenerInfo* outSyncedInfo = nullptr,
        bool forceRediscover = false) noexcept;

    // Reversibly applies HMD world position & rotation to a specific validated AudioListener.
    Il2CppAudioStatus SyncListenerPose(
        Il2CppObject* listenerObject,
        const Il2CppAudioPose& hmdWorldPose) noexcept;

    // Restores a single tracked AudioListener's Transform back to its saved pre-VR world pose.
    Il2CppAudioStatus RestoreListener(Il2CppObject* listenerObject) noexcept;

    // Restores all tracked AudioListener transforms back to their saved pre-VR world poses,
    // skipping destroyed/replaced listeners or transforms with ZERO setter icalls.
    Il2CppAudioStatus RestoreAll(Il2CppAudioRestoreSummary* outSummary = nullptr) noexcept;

    static bool IsFiniteVec3(const Il2CppVec3f& v) noexcept { return UnityPose::Finite(v); }
    static bool IsValidUnitQuat(const Il2CppQuatf& q) noexcept { return UnityPose::Unit(q); }
    static const char* StatusName(Il2CppAudioStatus status) noexcept;

private:
    using Changes = TrackedChanges<Il2CppAudioStatus, Il2CppAudioPose, kMaxTrackedListeners>;

    using FindObjects2Fn = Il2CppArray* (*)(Il2CppObject*, uint8_t);
    using FindObjects1Fn = Il2CppArray* (*)(Il2CppObject*);
    using GetBoolByteFn = uint8_t (*)(void*);
    using GetPtrFn = void* (*)(void*);

    bool IsOwnerThread() const noexcept;
    void* CallTarget(Il2CppObject* managedObj, void* nativePtr) const noexcept;
    Il2CppAudioStatus ValidateManagedObject(
        Il2CppObject* object,
        Il2CppClass* requiredClass,
        void* expectedNativePtr,
        void** outNativePtr) noexcept;
    Il2CppAudioStatus ValidateLiveNativePtr(
        Il2CppObject* object,
        void* expectedNativePtr,
        void** outNativePtr) noexcept;
    Il2CppAudioStatus DiscoverActiveListenerCore(
        Il2CppAudioListenerInfo* outInfo,
        bool forceRediscover,
        bool readWorldPose) noexcept;
    Il2CppAudioStatus SyncPose(Il2CppAudioListenerInfo& info, const UnityPose& pose) noexcept;
    Il2CppAudioStatus ResolvePoseTarget(Il2CppAudioListenerInfo& info, void*& target) noexcept;
    Il2CppAudioStatus CheckListenerActive(
        Il2CppObject* listenerObject,
        void* listenerNativePtr,
        bool* outActive) noexcept;
    void ClearCachedActiveListener() noexcept;
    Il2CppAudioStatus RestoreEntry(Il2CppObject* object, const Changes::Entry& entry) noexcept;

    Il2CppRuntimeApi* api_ = nullptr;
    Il2CppAudioMarshalObjectFn marshalNativeObject_ = nullptr;
    void* marshalUser_ = nullptr;
    size_t arrayDataOffset_ = 32u;
    Il2CppClass* audioListenerClass_ = nullptr;
    Il2CppClass* transformClass_ = nullptr;
    Il2CppObject* listenerReflectionType_ = nullptr;
    Il2CppGcHandle reflectionTypeGcHandle_ = 0u;

    Il2CppObject* cachedListenerObj_ = nullptr;
    void* cachedListenerNativePtr_ = nullptr;
    Il2CppGcHandle cachedListenerGcHandle_ = 0u;

    bool initialized_ = false;
    uint32_t ownerThreadId_ = 0u;
    Il2CppAudioDiagnostics diagnostics_{};

    decltype(Il2CppRuntimeExports::array_length) arrayLength_ = nullptr;
    FindObjects2Fn findObjects2_ = nullptr;
    FindObjects1Fn findObjects1_ = nullptr;
    GetBoolByteFn getIsActiveAndEnabled_ = nullptr;
    GetPtrFn getTransform_ = nullptr;
    TransformPoseCalls world_{};

    Changes tracked_{api_, diagnostics_.trackedListenerCount, diagnostics_.destroyedOrReplacedSkips, diagnostics_.totalRestorations};
};

} // namespace ugevr::il2cpp
