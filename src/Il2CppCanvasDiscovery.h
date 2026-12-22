#pragma once

#include "Il2CppRuntimeApi.h"

#include <cstddef>
#include <cstdint>

namespace ugevr::il2cpp {

enum class Il2CppCanvasAbiMode : uint8_t {
    Unknown = 0,
    Direct2018To2023 = 1,
    Marshalled6000 = 2,
};

// Matches UnityEngine.RenderMode enum values.
enum class Il2CppCanvasRenderMode : int32_t {
    ScreenSpaceOverlay = 0,
    ScreenSpaceCamera = 1,
    WorldSpace = 2,
    Unknown = -1,
};

enum class Il2CppCanvasStatus : int32_t {
    Ok = 0,
    NotInitialized = 1,
    InvalidArgument = 2,
    MissingExport = 3,
    InvalidObjectType = 4,
    DestroyedObject = 5,
    ReadFault = 6,
    NotOverlayCanvas = 7,
    NotRootCanvas = 8,
    UnmarshalledCamera = 9,
    CapacityReached = 10,
    MutationVerificationFailed = 11,
    NotAdapted = 12,
};

using Il2CppCanvasMarshalObjectFn = Il2CppObject* (*)(void* nativeObject, void* user);

struct Il2CppCanvasInfo {
    Il2CppObject* managedObject = nullptr;
    void* nativePtr = nullptr;
    Il2CppCanvasRenderMode renderMode = Il2CppCanvasRenderMode::Unknown;
    Il2CppObject* worldCameraManaged = nullptr;
    void* worldCameraNativePtr = nullptr;
    float planeDistance = 0.0f;
    bool isRootCanvas = false;
    bool isActiveAndEnabled = true;
    bool hasRenderMode = false;
    bool hasWorldCamera = false;
    bool hasPlaneDistance = false;
    bool hasIsRootCanvas = false;
    bool hasIsActiveAndEnabled = false;
    bool isCurrentlyAdapted = false;
    char name[64]{};
};

struct Il2CppCanvasRestoreSummary {
    uint32_t attemptedCount = 0u;
    uint32_t restoredCount = 0u;
    uint32_t skippedDestroyedCanvases = 0u;
    uint32_t skippedDestroyedCameras = 0u;
    uint32_t faultCount = 0u;
};

struct Il2CppCanvasDiagnostics {
    Il2CppCanvasAbiMode abiMode = Il2CppCanvasAbiMode::Unknown;
    bool initialized = false;
    bool hasResolveIcallExport = false;
    bool hasCanvasClass = false;
    bool hasCameraClass = false;
    bool hasGcHandles = false;
    bool hasMarshalCallback = false;
    bool hasGetRenderMode = false;
    bool hasSetRenderMode = false;
    bool hasGetWorldCamera = false;
    bool hasSetWorldCamera = false;
    bool hasGetPlaneDistance = false;
    bool hasSetPlaneDistance = false;
    bool hasGetIsRootCanvas = false;
    bool hasGetIsActiveAndEnabled = false;
    bool hasGetObjectName = false;
    bool supportsOverlayAdaptation = false;
    uint32_t resolvedIcallCount = 0u;
    uint32_t adaptedCanvasCount = 0u;
    uint64_t totalInspections = 0ull;
    uint64_t totalAdaptations = 0ull;
    uint64_t totalRestorations = 0ull;
    uint64_t totalRollbackFailures = 0ull;
    uint64_t destroyedCanvasSkips = 0ull;
    uint64_t destroyedCameraSkips = 0ull;
    uint64_t readFaults = 0ull;
};

// Native IL2CPP UnityEngine.Canvas inspector and reversible ScreenSpaceOverlay ->
// ScreenSpaceCamera adapter for stripped IL2CPP Unity builds.
// Composes Il2CppRuntimeApi + il2cpp_resolve_icall across Unity 2018-2023 direct
// and Unity 6000 _Injected marshalled ABIs with SEH + m_CachedPtr + Canvas/Camera
// subclass validation, guaranteed rollback/restore, and zero steady-state heap allocations.
class Il2CppCanvasDiscovery final {
public:
    static constexpr size_t kMaxAdaptedCanvases = 64u;

    Il2CppCanvasDiscovery() = default;
    ~Il2CppCanvasDiscovery() noexcept;
    Il2CppCanvasDiscovery(const Il2CppCanvasDiscovery&) = delete;
    Il2CppCanvasDiscovery& operator=(const Il2CppCanvasDiscovery&) = delete;

    // Initializes against an already-initialized Il2CppRuntimeApi.
    // On Unity 6000 _Injected builds, pass `marshalNativeObject` when canvases may have
    // a pre-existing non-null worldCamera that needs SEH liveness revalidation on restore.
    // Fails closed if existing adapted canvases cannot be restored during Reset(), or with
    // MissingExport if all Canvas icalls are stripped (retaining Diagnostics()).
    Il2CppCanvasStatus Initialize(
        Il2CppRuntimeApi& runtimeApi,
        Il2CppCanvasMarshalObjectFn marshalNativeObject = nullptr,
        void* marshalUser = nullptr) noexcept;

    // Restores all currently adapted canvases and clears resolved runtime state.
    // Fails closed without clearing initialized state, icalls, or un-restored entries if
    // RestoreAll() fails, so callers can retry restoration safely.
    Il2CppCanvasStatus Reset() noexcept;

    bool IsInitialized() const noexcept { return initialized_; }
    Il2CppCanvasAbiMode AbiMode() const noexcept { return diagnostics_.abiMode; }
    bool SupportsOverlayAdaptation() const noexcept { return diagnostics_.supportsOverlayAdaptation; }
    uint32_t AdaptedCanvasCount() const noexcept { return diagnostics_.adaptedCanvasCount; }
    const Il2CppCanvasDiagnostics& Diagnostics() const noexcept { return diagnostics_; }

    // Zero-allocation SEH-safe inspection of a managed UnityEngine.Canvas object.
    Il2CppCanvasStatus Inspect(
        Il2CppObject* canvasObject,
        Il2CppCanvasInfo* outInfo) noexcept;

    // Reversibly adapts a root ScreenSpaceOverlay Canvas to ScreenSpaceCamera bound to
    // `uiCameraObject` (and optional `planeDistance > 0`). Saves prior renderMode,
    // worldCamera, and planeDistance BEFORE any mutation; rolls back automatically on
    // partial failure. Idempotent on already-adapted canvases without clobbering saved originals.
    Il2CppCanvasStatus ConvertOverlayToCamera(
        Il2CppObject* canvasObject,
        Il2CppObject* uiCameraObject,
        float optionalPlaneDistance = 0.0f) noexcept;

    // Restores a single adapted Canvas back to its saved pre-adaptation state.
    Il2CppCanvasStatus RestoreCanvas(
        Il2CppObject* canvasObject,
        bool* outSkippedDestroyedCamera = nullptr) noexcept;

    // Restores all adapted Canvases back to their saved pre-adaptation state, safely
    // skipping any Canvas or original worldCamera destroyed mid-session.
    Il2CppCanvasStatus RestoreAll(Il2CppCanvasRestoreSummary* outSummary = nullptr) noexcept;

    static const char* StatusName(Il2CppCanvasStatus status) noexcept;
    static const char* RenderModeName(Il2CppCanvasRenderMode mode) noexcept;

private:
    struct AdaptedCanvasEntry {
        bool occupied = false;
        Il2CppObject* canvasObject = nullptr;
        void* canvasNativePtr = nullptr;
        Il2CppGcHandle canvasGcHandle = 0u;
        Il2CppCanvasRenderMode originalRenderMode = Il2CppCanvasRenderMode::ScreenSpaceOverlay;
        Il2CppObject* originalWorldCameraObject = nullptr;
        void* originalWorldCameraNativePtr = nullptr;
        Il2CppGcHandle originalWorldCameraGcHandle = 0u;
        bool hadOriginalWorldCamera = false;
        bool modifiedPlaneDistance = false;
        float originalPlaneDistance = 0.0f;
    };

    using ResolveIcallFn = void* (*)(const char*);
    using GetInt32Fn = int32_t (*)(void*);
    using SetInt32Fn = void (*)(void*, int32_t);
    using GetPtrFn = void* (*)(void*);
    using SetPtrFn = void (*)(void*, void*);
    using GetFloatFn = float (*)(void*);
    using SetFloatFn = void (*)(void*, float);
    using GetBoolByteFn = uint8_t (*)(void*);
    using GetStringFn = Il2CppString* (*)(void*);

    Il2CppCanvasStatus ValidateManagedObject(
        Il2CppObject* obj,
        Il2CppClass* requiredClass,
        void** outNativePtr) noexcept;
    Il2CppCanvasStatus ValidateLiveNativePtr(
        Il2CppObject* obj,
        void* expectedNativePtr) noexcept;

    void* CallTargetForValidated(Il2CppObject* managedObj, void* nativePtr) const noexcept;
    int32_t FindAdaptedIndex(Il2CppObject* canvasObj, void* canvasNativePtr) const noexcept;
    int32_t FindAdaptedOrFreeSlot(Il2CppObject* canvasObj, void* canvasNativePtr, int32_t* outFreeIdx) const noexcept;
    void FreeEntryGcHandles(AdaptedCanvasEntry& entry) noexcept;
    Il2CppCanvasStatus RestoreEntry(
        AdaptedCanvasEntry& entry,
        bool& outSkippedDestroyedCanvas,
        bool& outSkippedDestroyedCamera) noexcept;

    Il2CppRuntimeApi* api_ = nullptr;
    Il2CppCanvasMarshalObjectFn marshalNativeObject_ = nullptr;
    void* marshalUser_ = nullptr;
    Il2CppClass* canvasClass_ = nullptr;
    Il2CppClass* cameraClass_ = nullptr;
    bool initialized_ = false;
    bool hasAnyGetter_ = false;
    bool hasStringsCapability_ = false;
    size_t adaptedHighWater_ = 0u;
    Il2CppCanvasDiagnostics diagnostics_{};

    GetInt32Fn getRenderMode_ = nullptr;
    SetInt32Fn setRenderMode_ = nullptr;
    GetPtrFn getWorldCamera_ = nullptr;
    SetPtrFn setWorldCamera_ = nullptr;
    GetFloatFn getPlaneDistance_ = nullptr;
    SetFloatFn setPlaneDistance_ = nullptr;
    GetBoolByteFn getIsRootCanvas_ = nullptr;
    GetBoolByteFn getIsActiveAndEnabled_ = nullptr;
    GetStringFn getObjectName_ = nullptr;

    AdaptedCanvasEntry adapted_[kMaxAdaptedCanvases]{};
};

} // namespace ugevr::il2cpp
