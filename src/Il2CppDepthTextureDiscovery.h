#pragma once

#include "Il2CppRuntimeApi.h"

#include <cstddef>
#include <cstdint>

namespace ugevr::il2cpp {

enum class Il2CppDepthAbiMode : uint8_t {
    Unknown = 0,
    Direct2018To2023 = 1,
    Marshalled6000 = 2,
};

// Matches UnityEngine.DepthTextureMode flags enum.
enum Il2CppDepthTextureModeFlags : uint32_t {
    Il2CppDepthMode_None = 0u,
    Il2CppDepthMode_Depth = 1u << 0,
    Il2CppDepthMode_DepthNormals = 1u << 1,
    Il2CppDepthMode_MotionVectors = 1u << 2,
    Il2CppDepthMode_ValidMask = Il2CppDepthMode_Depth | Il2CppDepthMode_DepthNormals | Il2CppDepthMode_MotionVectors,
};

enum class Il2CppDepthStatus : int32_t {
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

using Il2CppDepthMarshalObjectFn = Il2CppObject* (*)(void* nativeObject, void* user);

struct Il2CppGlobalTextureInfo {
    bool available = false;
    Il2CppObject* managedObject = nullptr;
    void* unityNativePtr = nullptr;
    void* nativeGpuTexturePtr = nullptr;
    int32_t width = 0;
    int32_t height = 0;
};

struct Il2CppGlobalDepthMotionSnapshot {
    Il2CppGlobalTextureInfo depthTexture{};
    Il2CppGlobalTextureInfo motionVectorsTexture{};
    int32_t depthPropertyId = 0;
    int32_t motionVectorsPropertyId = 0;
};

struct Il2CppDepthRestoreSummary {
    uint32_t attemptedCount = 0u;
    uint32_t restoredCount = 0u;
    uint32_t skippedDestroyedOrReplacedCount = 0u;
    uint32_t faultCount = 0u;
};

struct Il2CppDepthDiagnostics {
    Il2CppDepthAbiMode abiMode = Il2CppDepthAbiMode::Unknown;
    bool initialized = false;
    uint32_t ownerThreadId = 0u;
    bool hasResolveIcallExport = false;
    bool hasCameraClass = false;
    bool hasTextureClass = false;
    bool hasGcHandles = false;
    bool hasGetDepthTextureMode = false;
    bool hasSetDepthTextureMode = false;
    bool hasPropertyToId = false;
    bool hasGetGlobalTexture = false;
    bool hasGetNativeTexturePtr = false;
    bool hasTextureDimensions = false;
    bool supportsDepthModeControl = false;
    bool supportsGlobalTextureQuery = false;
    int32_t depthPropertyId = 0;
    int32_t motionVectorsPropertyId = 0;
    uint32_t resolvedIcallCount = 0u;
    uint32_t trackedCameraCount = 0u;
    uint64_t totalModeReads = 0ull;
    uint64_t totalModeWrites = 0ull;
    uint64_t totalRestorations = 0ull;
    uint64_t totalTextureQueries = 0ull;
    uint64_t destroyedOrReplacedSkips = 0ull;
    uint64_t readFaults = 0ull;
    uint64_t verificationFailures = 0ull;
};

// Native IL2CPP depth & motion-vector discovery and reversible Camera.depthTextureMode
// bridge for stripped IL2CPP Unity builds (bridging Pillar #1 -> Pillar #3 OpenXR Depth/SpaceWarp).
// Composes Il2CppRuntimeApi + il2cpp_resolve_icall across Unity 2018-2023 direct and
// Unity 6000 _Injected ABIs with:
//   - SEH + m_CachedPtr + Camera/Texture subclass + nativePtr identity checks,
//   - Record-before-mutate transactional depthTextureMode configuration & read-back verified restore,
//   - Once-at-init Shader.PropertyToID caching ("_CameraDepthTexture" / "_CameraMotionVectorsTexture"),
//   - Owner-thread enforcement, off-thread destructor GC-handle custody, and 0 steady-state heap allocs.
class Il2CppDepthTextureDiscovery final {
public:
    static constexpr size_t kMaxTrackedCameras = 32u;

    Il2CppDepthTextureDiscovery() = default;
    ~Il2CppDepthTextureDiscovery() noexcept;
    Il2CppDepthTextureDiscovery(const Il2CppDepthTextureDiscovery&) = delete;
    Il2CppDepthTextureDiscovery& operator=(const Il2CppDepthTextureDiscovery&) = delete;

    // Initializes against an already-initialized Il2CppRuntimeApi.
    // Fails closed with WrongThread if already initialized on another thread,
    // with restore error if existing tracked cameras fail RestoreAll() during Reset(),
    // or with MissingExport if neither depthTextureMode nor global texture icalls resolve.
    Il2CppDepthStatus Initialize(
        Il2CppRuntimeApi& runtimeApi,
        Il2CppDepthAbiMode abiOverride = Il2CppDepthAbiMode::Unknown,
        Il2CppDepthMarshalObjectFn marshalNativeObject = nullptr,
        void* marshalUser = nullptr) noexcept;

    // Restores all tracked cameras and clears resolved state.
    // Fails closed on WrongThread or when RestoreAll() fails (preserving tracked entries
    // and GC handles so callers can retry restoration safely).
    Il2CppDepthStatus Reset() noexcept;

    bool IsInitialized() const noexcept { return initialized_; }
    uint32_t OwnerThreadId() const noexcept { return ownerThreadId_; }
    Il2CppDepthAbiMode AbiMode() const noexcept { return diagnostics_.abiMode; }
    uint32_t TrackedCameraCount() const noexcept { return diagnostics_.trackedCameraCount; }
    const Il2CppDepthDiagnostics& Diagnostics() const noexcept { return diagnostics_; }

    // SEH-safe, zero-allocation Camera.depthTextureMode read.
    Il2CppDepthStatus ReadDepthTextureMode(
        Il2CppObject* cameraObject,
        uint32_t* outModeFlags) noexcept;

    // Reversibly configures Camera.depthTextureMode (OR-ing `modeFlags` by default, or
    // replacing when `replaceExisting` is true). Validates `modeFlags`, saves the original
    // mode + strong GC handle + nativePtr BEFORE mutating, verifies write via read-back,
    // and reuses existing slots with 0 allocations on steady-state frames.
    Il2CppDepthStatus ConfigureDepthTextureMode(
        Il2CppObject* cameraObject,
        uint32_t modeFlags,
        bool replaceExisting = false) noexcept;

    // Restores a single tracked camera's depthTextureMode back to its saved pre-VR value.
    // Verifies nativePtr == entry.nativePtr before writing so replacement cameras stay untouched.
    Il2CppDepthStatus RestoreCamera(Il2CppObject* cameraObject) noexcept;

    // Restores all tracked cameras back to their saved pre-VR depthTextureMode values.
    Il2CppDepthStatus RestoreAll(Il2CppDepthRestoreSummary* outSummary = nullptr) noexcept;

    // Queries global "_CameraDepthTexture" and "_CameraMotionVectorsTexture" using cached
    // Shader.PropertyToID handles (0 steady-state string/heap allocations) and extracts
    // native GPU texture pointers + dimensions via SEH-guarded icalls.
    Il2CppDepthStatus QueryGlobalTextures(Il2CppGlobalDepthMotionSnapshot* outSnapshot) noexcept;

    static bool IsValidDepthModeFlags(uint32_t modeFlags) noexcept {
        return (modeFlags & ~static_cast<uint32_t>(Il2CppDepthMode_ValidMask)) == 0u;
    }

    static const char* StatusName(Il2CppDepthStatus status) noexcept;

private:
    struct TrackedCameraEntry {
        bool occupied = false;
        Il2CppObject* managedObject = nullptr;
        void* nativePtr = nullptr;
        Il2CppGcHandle gcHandle = 0u;
        uint32_t originalMode = 0u;
    };

    struct ManagedSpanWrapper {
        const void* begin;
        int32_t length;
    };
    static_assert(sizeof(ManagedSpanWrapper) == 16u, "ManagedSpanWrapper layout mismatch");

    using ResolveIcallFn = void* (*)(const char*);
    using StringNewFn = Il2CppString* (*)(const char*);
    using GetInt32Fn = int32_t (*)(void*);
    using SetInt32Fn = void (*)(void*, int32_t);
    using PropertyToIdDirectFn = int32_t (*)(Il2CppString*);
    using PropertyToIdInjectedFn = int32_t (*)(const ManagedSpanWrapper*);
    using GetGlobalTextureFn = void* (*)(int32_t);
    using GetPtrFn = void* (*)(void*);

    bool IsOwnerThread() const noexcept;
    Il2CppDepthStatus ValidateManagedObject(
        Il2CppObject* object,
        Il2CppClass* requiredClass,
        void* expectedNativePtr,
        void** outNativePtr) noexcept;
    Il2CppDepthStatus ValidateLiveNativePtr(
        Il2CppObject* object,
        void* expectedNativePtr,
        void** outNativePtr) noexcept;
    void* CallTarget(Il2CppObject* managedObj, void* nativePtr) const noexcept;
    int32_t FindTrackedByNativePtr(void* nativePtr, int32_t* outFreeIdx = nullptr) const noexcept;
    void FreeEntryGcHandle(TrackedCameraEntry& entry) noexcept;
    Il2CppDepthStatus RestoreEntry(TrackedCameraEntry& entry, bool& outSkippedDestroyedOrReplaced) noexcept;
    Il2CppDepthStatus QuerySingleGlobalTexture(int32_t propertyId, Il2CppGlobalTextureInfo* outInfo) noexcept;

    Il2CppRuntimeApi* api_ = nullptr;
    Il2CppDepthMarshalObjectFn marshalNativeObject_ = nullptr;
    void* marshalUser_ = nullptr;
    Il2CppClass* cameraClass_ = nullptr;
    Il2CppClass* textureClass_ = nullptr;
    bool initialized_ = false;
    uint32_t ownerThreadId_ = 0u;
    size_t trackedHighWater_ = 0u;
    Il2CppDepthDiagnostics diagnostics_{};

    GetInt32Fn getDepthTextureMode_ = nullptr;
    SetInt32Fn setDepthTextureMode_ = nullptr;
    PropertyToIdDirectFn propertyToIdDirect_ = nullptr;
    PropertyToIdInjectedFn propertyToIdInjected_ = nullptr;
    GetGlobalTextureFn getGlobalTexture_ = nullptr;
    GetPtrFn getNativeTexturePtr_ = nullptr;
    GetInt32Fn getTextureWidth_ = nullptr;
    GetInt32Fn getTextureHeight_ = nullptr;
    StringNewFn stringNew_ = nullptr;

    TrackedCameraEntry tracked_[kMaxTrackedCameras]{};
};

} // namespace ugevr::il2cpp
