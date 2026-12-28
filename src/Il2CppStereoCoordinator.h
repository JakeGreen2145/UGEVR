#pragma once

#include "Il2CppCameraDiscovery.h"
#include "Il2CppIcallBridge.h"
#include "Il2CppRuntimeApi.h"
#include "Il2CppTransformHierarchy.h"

#include <cstddef>
#include <cstdint>

namespace ugevr::il2cpp {

enum class Il2CppMatrixRestoreMode : uint8_t {
    Unspecified = 0,
    ResetToAutomatic = 1,
    RestoreCapturedMatrix = 2,
};

enum class Il2CppStereoCoordinatorStatus : int32_t {
    Ok = 0,
    NotInitialized = 1,
    InvalidArgument = 2,
    InvalidValue = 3,
    MissingCapabilities = 4,
    NoPrimaryCamera = 5,
    InvalidTargetObject = 6,
    DestroyedObject = 7,
    ReadFault = 8,
    RenderTextureCreateFailed = 9,
    EyeRenderFailed = 10,
    RollbackFailed = 11,
};

struct Il2CppStereoEyeTarget {
    Il2CppObject* renderTexture = nullptr;
    Il2CppMat4 worldToCameraMatrix{};
    Il2CppMat4 projectionMatrix{};
    bool ensureRenderTextureCreated = true;
};

// Borrowed for ExecuteFrame. Owners can invalidate both eyes even while
// the managed RenderTexture wrappers are still alive.
struct Il2CppStereoTargets {
    virtual bool Current() const noexcept = 0;
};

struct Il2CppStereoFrameRequest {
    using EyeHook = void (*)(void* user, Il2CppObject* camera, uint32_t eye, bool afterRender) noexcept;
    Il2CppStereoEyeTarget leftEye{};
    Il2CppStereoEyeTarget rightEye{};
    Il2CppMatrixRestoreMode viewMatrixRestoreMode = Il2CppMatrixRestoreMode::Unspecified;
    Il2CppMatrixRestoreMode projectionMatrixRestoreMode = Il2CppMatrixRestoreMode::Unspecified;
    Il2CppObject* overrideCamera = nullptr;
    bool lookupRigRoot = false;
    const char* rigRootName = nullptr;
    bool rigRootCaseInsensitive = true;
    uint32_t maxRigRootAscent = 16u;
    bool forceRediscover = false;
    EyeHook eyeHook = nullptr;
    void* eyeHookUser = nullptr;
    const Il2CppStereoTargets* targets = nullptr;

    bool HasValidRestoreModes() const noexcept {
        auto valid = [](Il2CppMatrixRestoreMode mode) noexcept {
            return mode == Il2CppMatrixRestoreMode::ResetToAutomatic ||
                   mode == Il2CppMatrixRestoreMode::RestoreCapturedMatrix;
        };
        return valid(viewMatrixRestoreMode) && valid(projectionMatrixRestoreMode);
    }

    bool HasFiniteMatrices() const noexcept {
        return leftEye.worldToCameraMatrix.IsFinite() && leftEye.projectionMatrix.IsFinite() &&
               rightEye.worldToCameraMatrix.IsFinite() && rightEye.projectionMatrix.IsFinite();
    }
};

struct Il2CppStereoEyeReport {
    Il2CppStatus bridgeStatus = Il2CppNotBound;
    void* nativeTexturePtr = nullptr;
    int32_t width = 0;
    int32_t height = 0;
    bool renderAttempted = false;
    bool rendered = false;
    bool createdRenderTexture = false;
};

struct Il2CppStereoFrameReport {
    Il2CppStereoCoordinatorStatus status = Il2CppStereoCoordinatorStatus::NotInitialized;
    Il2CppStatus bridgeStatus = Il2CppNotBound;
    Il2CppStatus restoreStatus = Il2CppOk;
    Il2CppRuntimeStatus runtimeStatus = Il2CppRuntimeStatus::Ok;
    Il2CppObject* cameraObject = nullptr;
    void* cameraNativePtr = nullptr;
    Il2CppTransformHandle cameraTransform{};
    Il2CppTransformHandle rigRootTransform{};
    Il2CppTransformPose cameraPose{};
    Il2CppTransformPose rigRootPose{};
    bool hasCameraPose = false;
    bool hasRigRoot = false;
    bool hasRigRootPose = false;
    bool reusedCachedRigHandles = false;
    bool cameraDestroyedMidFrame = false;
    bool rollbackAttempted = false;
    bool restoredCleanly = true;
    uint32_t discoveredCameraCount = 0u;
    float nearClip = 0.0f;
    float farClip = 0.0f;
    Il2CppStereoEyeReport leftEye{};
    Il2CppStereoEyeReport rightEye{};
    char cameraName[64]{};

    bool BothEyesRendered() const noexcept { return leftEye.rendered && rightEye.rendered; }
};

struct Il2CppStereoCoordinatorDiagnostics {
    bool initialized = false;
    bool hasCameraClass = false;
    bool hasRenderTextureClass = false;
    bool hasTransformClass = false;
    bool hasDiscovery = false;
    bool hasHierarchy = false;
    bool hasRequiredStereoIcalls = false;
    bool hasResetViewIcall = false;
    bool hasResetProjectionIcall = false;
    bool hasRenderTextureLifecycleIcalls = false;
    uint64_t bridgeCapabilities = 0ull;
    uint32_t abiTier = Il2CppAbiUnknown;
    uint64_t totalFramesAttempted = 0ull;
    uint64_t totalFramesSucceeded = 0ull;
    uint64_t totalMidFrameDestructions = 0ull;
    uint64_t totalRollbacks = 0ull;
    uint64_t rigCacheHits = 0ull;
    uint64_t rigCacheMisses = 0ull;
};

// Native per-frame stereo eye coordinator for stripped IL2CPP Unity builds.
// Composes Il2CppRuntimeApi, Il2CppCameraDiscovery, Il2CppTransformHierarchy,
// and Il2CppIcallBridge with explicit matrix restore modes, mid-frame destruction
// rollback protection, SEH-safe liveness revalidation, and zero steady-state allocations.
class Il2CppStereoCoordinator final {
public:
    static constexpr size_t kInitialDiscoveryReserve = 32u;

    Il2CppStereoCoordinator() = default;
    ~Il2CppStereoCoordinator() noexcept { Reset(); }
    Il2CppStereoCoordinator(const Il2CppStereoCoordinator&) = delete;
    Il2CppStereoCoordinator& operator=(const Il2CppStereoCoordinator&) = delete;

    // Initializes against an already-initialized Il2CppRuntimeApi and bound Il2CppIcallBridge.
    // Fails closed with MissingCapabilities if required stereo rendering icalls are stripped,
    // while retaining Diagnostics() for callers.
    Il2CppStereoCoordinatorStatus Initialize(
        Il2CppRuntimeApi& runtimeApi,
        ugevr::Il2CppIcallBridge& icallBridge,
        size_t cameraArrayDataOffset = Il2CppCameraDiscovery::kDefaultArrayDataOffset) noexcept;

    void Reset() noexcept;
    void InvalidateRigCache() noexcept;

    bool IsInitialized() const noexcept { return initialized_; }
    const Il2CppStereoCoordinatorDiagnostics& Diagnostics() const noexcept { return diagnostics_; }
    const Il2CppCameraDiscoverySnapshot& LastDiscoverySnapshot() const noexcept { return discoverySnapshot_; }

    // Executes one full transactional Left/Right stereo eye pair with guaranteed
    // camera state restoration and zero steady-state heap allocations.
    Il2CppStereoCoordinatorStatus ExecuteFrame(
        const Il2CppStereoFrameRequest& request,
        Il2CppStereoFrameReport* outReport) noexcept;

    static const char* StatusName(Il2CppStereoCoordinatorStatus status) noexcept;

private:
    Il2CppStereoCoordinatorStatus ValidateManagedObject(
        Il2CppObject* obj,
        Il2CppClass* requiredClass,
        void*& native,
        Il2CppRuntimeStatus& runtime) const noexcept;

    Il2CppStereoCoordinatorStatus ValidateLiveNativePtr(
        Il2CppObject* obj,
        void* expectedNativePtr,
        Il2CppRuntimeStatus& runtime) const noexcept;

    Il2CppStereoCoordinatorStatus ResolveCameraForFrame(
        const Il2CppStereoFrameRequest& request,
        Il2CppStereoFrameReport& report) noexcept;

    void ResolveAndReadRigHandles(
        const Il2CppStereoFrameRequest& request,
        Il2CppObject* cameraObj,
        void* cameraNativePtr,
        Il2CppStereoFrameReport& report) noexcept;

    bool ValidateCachedRigHandle(const Il2CppTransformHandle& handle) const noexcept;

    struct CameraPass;

    static bool NameEquals(const char* a, const char* b, bool caseInsensitive) noexcept;
    static void CopyFixedString(char* dst, size_t dstCap, const char* src) noexcept;

    Il2CppRuntimeApi* api_ = nullptr;
    ugevr::Il2CppIcallBridge* bridge_ = nullptr;
    Il2CppClass* cameraClass_ = nullptr;
    Il2CppClass* renderTextureClass_ = nullptr;
    Il2CppClass* transformClass_ = nullptr;
    size_t cachedPtrOffset_ = 0u;
    bool cachedPtrOffsetResolved_ = false;
    Il2CppCameraDiscovery discovery_{};
    Il2CppTransformHierarchy hierarchy_{};
    Il2CppCameraDiscoverySnapshot discoverySnapshot_{};
    bool initialized_ = false;
    Il2CppStereoCoordinatorDiagnostics diagnostics_{};

    // Cached camera/rig transform handles for zero-allocation steady-state frames.
    Il2CppObject* cachedCameraObject_ = nullptr;
    void* cachedCameraNativePtr_ = nullptr;
    Il2CppTransformHandle cachedCameraTransform_{};
    Il2CppTransformHandle cachedRigRootTransform_{};
    bool cachedHasRigRoot_ = false;
    bool cachedRigLookupActive_ = false;
    bool cachedRigCaseInsensitive_ = true;
    uint32_t cachedMaxRigRootAscent_ = 0u;
    char cachedRigRootName_[64]{};
};

} // namespace ugevr::il2cpp
