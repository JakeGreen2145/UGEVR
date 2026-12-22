#pragma once

#include "Il2CppRuntimeApi.h"

#include <cstddef>
#include <cstdint>

namespace ugevr::il2cpp {

enum class Il2CppRigAbiMode : uint8_t {
    Unknown = 0,
    Direct2018To2023 = 1,
    Marshalled6000 = 2,
};

enum class Il2CppRigPoseSpace : uint8_t {
    World = 0,
    Local = 1,
};

enum class Il2CppRigStatus : int32_t {
    Ok = 0,
    NotInitialized = 1,
    WrongThread = 2,
    InvalidArgument = 3,
    InvalidValue = 4,
    MissingExport = 5,
    InvalidObjectType = 6,
    DestroyedObject = 7,
    ReadFault = 8,
    CapacityReached = 9,
    NotTracked = 10,
    WriteVerificationFailed = 11,
    AllocationFailed = 12,
};

struct Il2CppRigVec3 {
    float x = 0.0f;
    float y = 0.0f;
    float z = 0.0f;
};
static_assert(sizeof(Il2CppRigVec3) == 12u, "Il2CppRigVec3 must match UnityEngine.Vector3");

struct Il2CppRigQuat {
    float x = 0.0f;
    float y = 0.0f;
    float z = 0.0f;
    float w = 1.0f;
};
static_assert(sizeof(Il2CppRigQuat) == 16u, "Il2CppRigQuat must match UnityEngine.Quaternion");

struct Il2CppRigPose {
    Il2CppRigVec3 position{};
    Il2CppRigQuat rotation{};
};

struct Il2CppRigRestoreSummary {
    uint32_t attemptedCount = 0u;
    uint32_t restoredCount = 0u;
    uint32_t skippedDestroyedCount = 0u;
    uint32_t faultCount = 0u;
};

struct Il2CppRigDiagnostics {
    Il2CppRigAbiMode abiMode = Il2CppRigAbiMode::Unknown;
    bool initialized = false;
    uint32_t ownerThreadId = 0u;
    bool hasResolveIcallExport = false;
    bool hasTransformClass = false;
    bool hasGcHandles = false;
    bool hasWorldRead = false;
    bool hasWorldWrite = false;
    bool hasLocalRead = false;
    bool hasLocalWrite = false;
    bool supportsReversibleWorldWrite = false;
    bool supportsReversibleLocalWrite = false;
    uint32_t resolvedIcallCount = 0u;
    uint32_t trackedMountCount = 0u;
    uint64_t totalPoseReads = 0ull;
    uint64_t totalPoseWrites = 0ull;
    uint64_t totalRestorations = 0ull;
    uint64_t destroyedSkips = 0ull;
    uint64_t readFaults = 0ull;
    uint64_t verificationFailures = 0ull;
};

// Native IL2CPP 6DOF UnityEngine.Transform pose bridge for HMD rig roots and
// Left/Right hand/weapon mounts in stripped IL2CPP Unity builds.
// Composes Il2CppRuntimeApi + il2cpp_resolve_icall across Unity 2018-2023 direct
// and Unity 6000 _Injected ABIs with SEH + m_CachedPtr + Transform subclass checks,
// finite-pose / unit-quaternion validation, bounded GC-pinned reversible mount
// tracking, owner-thread enforcement, off-thread destructor custody, and zero
// steady-state heap allocations.
class Il2CppCameraRigBridge final {
public:
    static constexpr size_t kMaxTrackedMounts = 32u;

    Il2CppCameraRigBridge() = default;
    ~Il2CppCameraRigBridge() noexcept;
    Il2CppCameraRigBridge(const Il2CppCameraRigBridge&) = delete;
    Il2CppCameraRigBridge& operator=(const Il2CppCameraRigBridge&) = delete;

    // Initializes against an already-initialized Il2CppRuntimeApi.
    // Fails closed with WrongThread if already initialized on another thread,
    // or with restore error if existing tracked mounts cannot be restored during Reset(),
    // or with MissingExport if ABI cannot be determined or all pose icalls are stripped.
    Il2CppRigStatus Initialize(
        Il2CppRuntimeApi& runtimeApi,
        Il2CppRigAbiMode abiOverride = Il2CppRigAbiMode::Unknown) noexcept;

    // Restores all tracked mounts and clears resolved state.
    // Fails closed on WrongThread or when RestoreAll() fails (preserving tracked mounts
    // and GC handles so callers can retry restoration safely).
    Il2CppRigStatus Reset() noexcept;

    bool IsInitialized() const noexcept { return initialized_; }
    uint32_t OwnerThreadId() const noexcept { return ownerThreadId_; }
    Il2CppRigAbiMode AbiMode() const noexcept { return diagnostics_.abiMode; }
    uint32_t TrackedMountCount() const noexcept { return diagnostics_.trackedMountCount; }
    const Il2CppRigDiagnostics& Diagnostics() const noexcept { return diagnostics_; }

    // SEH-safe, zero-allocation world/local Transform pose reads.
    Il2CppRigStatus ReadWorldPose(Il2CppObject* transformObject, Il2CppRigPose* outPose) noexcept;
    Il2CppRigStatus ReadLocalPose(Il2CppObject* transformObject, Il2CppRigPose* outPose) noexcept;

    // Reversible world/local Transform pose writes. Validates finite position and unit
    // quaternion BEFORE any mutation, captures the original pose + strong GC handle on
    // first write to a mount (reusing the slot with 0 allocations on subsequent frames),
    // and rolls back partial writes on fault.
    Il2CppRigStatus WriteWorldPose(Il2CppObject* transformObject, const Il2CppRigPose& pose) noexcept;
    Il2CppRigStatus WriteLocalPose(Il2CppObject* transformObject, const Il2CppRigPose& pose) noexcept;

    // Restores a single tracked mount back to its saved pre-VR pose and verifies read-back.
    Il2CppRigStatus RestoreMount(Il2CppObject* transformObject) noexcept;

    // Restores all tracked mounts back to their saved pre-VR poses, safely skipping
    // mounts destroyed mid-session and retaining un-restored entries on verification failure.
    Il2CppRigStatus RestoreAll(Il2CppRigRestoreSummary* outSummary = nullptr) noexcept;

    static bool IsFiniteVec3(const Il2CppRigVec3& v) noexcept;
    static bool IsValidUnitQuat(const Il2CppRigQuat& q) noexcept;
    static const char* StatusName(Il2CppRigStatus status) noexcept;

private:
    struct TrackedMountEntry {
        bool occupied = false;
        Il2CppObject* managedObject = nullptr;
        void* nativePtr = nullptr;
        Il2CppGcHandle gcHandle = 0u;
        Il2CppRigPoseSpace savedSpace = Il2CppRigPoseSpace::World;
        Il2CppRigPose savedPose{};
    };

    using ResolveIcallFn = void* (*)(const char*);
    using GetVec3Fn = void (*)(void*, Il2CppRigVec3*);
    using SetVec3Fn = void (*)(void*, const Il2CppRigVec3*);
    using GetQuatFn = void (*)(void*, Il2CppRigQuat*);
    using SetQuatFn = void (*)(void*, const Il2CppRigQuat*);
    using GetStringNoArgsFn = Il2CppString* (*)();

    bool IsOwnerThread() const noexcept;
    Il2CppRigStatus ValidateLiveNativePtr(
        Il2CppObject* transformObject,
        void* expectedNativePtr,
        void** outNativePtr) noexcept;
    Il2CppRigStatus ValidateTransform(Il2CppObject* transformObject, void** outNativePtr) noexcept;
    void* CallTarget(Il2CppObject* managedObj, void* nativePtr) const noexcept;
    int32_t FindTrackedIndex(Il2CppObject* managedObj, void* nativePtr, int32_t* outFreeIdx = nullptr) const noexcept;
    void FreeEntryGcHandle(TrackedMountEntry& entry) noexcept;

    Il2CppRigStatus ReadPoseInSpace(
        Il2CppObject* transformObject,
        Il2CppRigPoseSpace space,
        Il2CppRigPose* outPose) noexcept;

    Il2CppRigStatus WritePoseInSpace(
        Il2CppObject* transformObject,
        Il2CppRigPoseSpace space,
        const Il2CppRigPose& pose) noexcept;

    Il2CppRigStatus RestoreEntry(
        TrackedMountEntry& entry,
        bool& outSkippedDestroyed) noexcept;

    Il2CppRuntimeApi* api_ = nullptr;
    Il2CppClass* transformClass_ = nullptr;
    bool initialized_ = false;
    uint32_t ownerThreadId_ = 0u;
    size_t trackedHighWater_ = 0u;
    Il2CppRigDiagnostics diagnostics_{};

    GetVec3Fn getPosition_ = nullptr;
    SetVec3Fn setPosition_ = nullptr;
    GetQuatFn getRotation_ = nullptr;
    SetQuatFn setRotation_ = nullptr;
    GetVec3Fn getLocalPosition_ = nullptr;
    SetVec3Fn setLocalPosition_ = nullptr;
    GetQuatFn getLocalRotation_ = nullptr;
    SetQuatFn setLocalRotation_ = nullptr;

    TrackedMountEntry tracked_[kMaxTrackedMounts]{};
};

} // namespace ugevr::il2cpp
