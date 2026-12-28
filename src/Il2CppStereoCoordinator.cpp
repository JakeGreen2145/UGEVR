#include "Il2CppStereoCoordinator.h"
#include "Il2CppBridgeSupport.h"

#include <cmath>
#include <cstring>

namespace ugevr::il2cpp {
namespace {

Il2CppRuntimeStatus SafeValidateAndReadCachedPtr(
    const ugevr::il2cpp::Il2CppRuntimeExports& exports,
    Il2CppObject* obj,
    Il2CppClass* requiredClass,
    size_t cachedPtrOffset,
    void** outNativePtr) noexcept {
    *outNativePtr = nullptr;
    if (!obj || !requiredClass || !exports.object_get_class) {
        return Il2CppRuntimeStatus::NotUnityObject;
    }
    __try {
        Il2CppClass* cls = exports.object_get_class(obj);
        if (!IsSubclass(exports, cls, requiredClass)) {
            return Il2CppRuntimeStatus::NotUnityObject;
        }
        void* nativePtr = nullptr;
        const auto* addr = reinterpret_cast<const uint8_t*>(obj) + cachedPtrOffset;
        std::memcpy(&nativePtr, addr, sizeof(void*));
        if (!nativePtr) {
            return Il2CppRuntimeStatus::DestroyedObject;
        }
        *outNativePtr = nativePtr;
        return Il2CppRuntimeStatus::Ok;
    } __except (SehFilter(GetExceptionCode())) {
        *outNativePtr = nullptr;
        return Il2CppRuntimeStatus::ReadFault;
    }
}

bool HasSymbol(const Il2CppBridgeDiagnostics& diag, Il2CppSymbolId id) noexcept {
    return diag.sources[static_cast<size_t>(id)] != Il2CppSourceMissing;
}

char AsciiLower(char c) noexcept {
    return (c >= 'A' && c <= 'Z') ? static_cast<char>(c - 'A' + 'a') : c;
}

} // namespace

const char* Il2CppStereoCoordinator::StatusName(Il2CppStereoCoordinatorStatus status) noexcept {
    switch (status) {
    case Il2CppStereoCoordinatorStatus::Ok: return "Ok";
    case Il2CppStereoCoordinatorStatus::NotInitialized: return "NotInitialized";
    case Il2CppStereoCoordinatorStatus::InvalidArgument: return "InvalidArgument";
    case Il2CppStereoCoordinatorStatus::InvalidValue: return "InvalidValue";
    case Il2CppStereoCoordinatorStatus::MissingCapabilities: return "MissingCapabilities";
    case Il2CppStereoCoordinatorStatus::NoPrimaryCamera: return "NoPrimaryCamera";
    case Il2CppStereoCoordinatorStatus::InvalidTargetObject: return "InvalidTargetObject";
    case Il2CppStereoCoordinatorStatus::DestroyedObject: return "DestroyedObject";
    case Il2CppStereoCoordinatorStatus::ReadFault: return "ReadFault";
    case Il2CppStereoCoordinatorStatus::RenderTextureCreateFailed: return "RenderTextureCreateFailed";
    case Il2CppStereoCoordinatorStatus::EyeRenderFailed: return "EyeRenderFailed";
    case Il2CppStereoCoordinatorStatus::RollbackFailed: return "RollbackFailed";
    default: return "Unknown";
    }
}

bool Il2CppStereoCoordinator::NameEquals(const char* a, const char* b, bool caseInsensitive) noexcept {
    if (!a || !b) return false;
    if (!caseInsensitive) {
        return std::strcmp(a, b) == 0;
    }
    while (*a != '\0' && *b != '\0') {
        if (AsciiLower(*a) != AsciiLower(*b)) return false;
        ++a;
        ++b;
    }
    return *a == '\0' && *b == '\0';
}

void Il2CppStereoCoordinator::CopyFixedString(char* dst, size_t dstCap, const char* src) noexcept {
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

void Il2CppStereoCoordinator::InvalidateRigCache() noexcept {
    cachedCameraObject_ = nullptr;
    cachedCameraNativePtr_ = nullptr;
    cachedCameraTransform_ = {};
    cachedRigRootTransform_ = {};
    cachedHasRigRoot_ = false;
    cachedRigLookupActive_ = false;
    cachedRigCaseInsensitive_ = true;
    cachedMaxRigRootAscent_ = 0u;
    cachedRigRootName_[0] = '\0';
}

void Il2CppStereoCoordinator::Reset() noexcept {
    InvalidateRigCache();
    discovery_.Reset();
    hierarchy_.Reset();
    discoverySnapshot_.ResetForReuse(Il2CppCameraAbiMode::Direct2018To2023);
    api_ = nullptr;
    bridge_ = nullptr;
    cameraClass_ = nullptr;
    renderTextureClass_ = nullptr;
    transformClass_ = nullptr;
    cachedPtrOffset_ = 0u;
    cachedPtrOffsetResolved_ = false;
    initialized_ = false;
    diagnostics_ = {};
}

Il2CppStereoCoordinatorStatus Il2CppStereoCoordinator::Initialize(
    Il2CppRuntimeApi& runtimeApi,
    ugevr::Il2CppIcallBridge& icallBridge,
    size_t cameraArrayDataOffset) noexcept {
    Reset();

    if (!runtimeApi.IsInitialized() || !runtimeApi.Module()) {
        return Il2CppStereoCoordinatorStatus::NotInitialized;
    }

    Il2CppBridgeDiagnostics bridgeDiag{};
    if (icallBridge.ReadDiagnostics(&bridgeDiag) != Il2CppOk ||
        bridgeDiag.bound == 0u || bridgeDiag.drained != 0u) {
        return Il2CppStereoCoordinatorStatus::NotInitialized;
    }

    diagnostics_.abiTier = bridgeDiag.abiTier;
    diagnostics_.bridgeCapabilities = bridgeDiag.capabilities;

    api_ = &runtimeApi;
    bridge_ = &icallBridge;

    (void)api_->FindClass("UnityEngine", "Camera", &cameraClass_, "UnityEngine.CoreModule", false);
    (void)api_->FindClass("UnityEngine", "RenderTexture", &renderTextureClass_, "UnityEngine.CoreModule", false);
    (void)api_->FindClass("UnityEngine", "Transform", &transformClass_, "UnityEngine.CoreModule", false);
    cachedPtrOffsetResolved_ =
        (api_->ResolveUnityObjectCachedPtrOffset(&cachedPtrOffset_) == Il2CppRuntimeStatus::Ok);

    diagnostics_.hasCameraClass = (cameraClass_ != nullptr);
    diagnostics_.hasRenderTextureClass = (renderTextureClass_ != nullptr);
    diagnostics_.hasTransformClass = (transformClass_ != nullptr);

    const Il2CppRuntimeStatus discStatus = discovery_.Initialize(runtimeApi, cameraArrayDataOffset);
    diagnostics_.hasDiscovery = (discStatus == Il2CppRuntimeStatus::Ok);

    const Il2CppRuntimeStatus hierStatus = hierarchy_.Initialize(runtimeApi);
    diagnostics_.hasHierarchy = (hierStatus == Il2CppRuntimeStatus::Ok);

    const bool hasCoreStereo =
        HasSymbol(bridgeDiag, Il2CppSymCameraGetTargetTexture) &&
        HasSymbol(bridgeDiag, Il2CppSymCameraSetTargetTexture) &&
        HasSymbol(bridgeDiag, Il2CppSymCameraSetWorldToCameraMatrix) &&
        HasSymbol(bridgeDiag, Il2CppSymCameraSetProjectionMatrix) &&
        HasSymbol(bridgeDiag, Il2CppSymCameraGetNearClipPlane) &&
        HasSymbol(bridgeDiag, Il2CppSymCameraGetFarClipPlane) &&
        HasSymbol(bridgeDiag, Il2CppSymCameraRender);

    diagnostics_.hasRequiredStereoIcalls = hasCoreStereo;
    diagnostics_.hasResetViewIcall = HasSymbol(bridgeDiag, Il2CppSymCameraResetWorldToCameraMatrix);
    diagnostics_.hasResetProjectionIcall = HasSymbol(bridgeDiag, Il2CppSymCameraResetProjectionMatrix);
    diagnostics_.hasRenderTextureLifecycleIcalls =
        HasSymbol(bridgeDiag, Il2CppSymRenderTextureIsCreated) &&
        HasSymbol(bridgeDiag, Il2CppSymRenderTextureCreate);

    if (!hasCoreStereo) {
        api_ = nullptr;
        bridge_ = nullptr;
        cameraClass_ = nullptr;
        renderTextureClass_ = nullptr;
        transformClass_ = nullptr;
        discovery_.Reset();
        hierarchy_.Reset();
        return Il2CppStereoCoordinatorStatus::MissingCapabilities;
    }

    // Pre-reserve snapshot camera storage once during init so steady-state frames do zero heap allocations.
    try {
        if (discoverySnapshot_.cameras.capacity() < kInitialDiscoveryReserve) {
            discoverySnapshot_.cameras.reserve(kInitialDiscoveryReserve);
        }
    } catch (...) {
        // Non-fatal; fail-closed checks below still hold.
    }

    initialized_ = true;
    diagnostics_.initialized = true;
    return Il2CppStereoCoordinatorStatus::Ok;
}

static Il2CppStereoCoordinatorStatus ObjectStatus(Il2CppRuntimeStatus status) noexcept {
    using Status = Il2CppStereoCoordinatorStatus;
    switch (status) {
    case Il2CppRuntimeStatus::Ok: return Status::Ok;
    case Il2CppRuntimeStatus::ReadFault: return Status::ReadFault;
    case Il2CppRuntimeStatus::DestroyedObject: return Status::DestroyedObject;
    default: return Status::InvalidTargetObject;
    }
}

Il2CppStereoCoordinatorStatus Il2CppStereoCoordinator::ValidateManagedObject(
    Il2CppObject* obj, Il2CppClass* requiredClass, void*& native, Il2CppRuntimeStatus& runtime) const noexcept {
    native = nullptr;
    if (!obj) {
        runtime = Il2CppRuntimeStatus::InvalidArgument;
        return Il2CppStereoCoordinatorStatus::InvalidArgument;
    }
    if (!api_) {
        runtime = Il2CppRuntimeStatus::NotInitialized;
        return Il2CppStereoCoordinatorStatus::NotInitialized;
    }
    if (!requiredClass) {
        runtime = Il2CppRuntimeStatus::NotUnityObject;
    } else if (cachedPtrOffsetResolved_) {
        runtime = SafeValidateAndReadCachedPtr(api_->Exports(), obj, requiredClass, cachedPtrOffset_, &native);
    } else {
        runtime = api_->TryReadCachedNativePtr(obj, &native);
        if (runtime == Il2CppRuntimeStatus::Ok) {
            const auto sub = SafeCheckSubclass(api_->Exports(), obj, requiredClass);
            if (sub != SubclassCheckResult::Match)
                runtime = sub == SubclassCheckResult::ReadFault ? Il2CppRuntimeStatus::ReadFault
                                                               : Il2CppRuntimeStatus::NotUnityObject;
        }
    }
    if (runtime != Il2CppRuntimeStatus::Ok) native = nullptr;
    return ObjectStatus(runtime);
}

static Il2CppRuntimeStatus SafeReadCachedPtrOnly(
    Il2CppObject* obj,
    size_t cachedPtrOffset,
    void** outNativePtr) noexcept {
    *outNativePtr = nullptr;
    __try {
        void* ptr = *reinterpret_cast<void* const*>(
            reinterpret_cast<const uint8_t*>(obj) + cachedPtrOffset);
        if (!ptr) return Il2CppRuntimeStatus::DestroyedObject;
        *outNativePtr = ptr;
        return Il2CppRuntimeStatus::Ok;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        *outNativePtr = nullptr;
        return Il2CppRuntimeStatus::ReadFault;
    }
}

Il2CppStereoCoordinatorStatus Il2CppStereoCoordinator::ValidateLiveNativePtr(
    Il2CppObject* obj, void* expectedNativePtr, Il2CppRuntimeStatus& runtime) const noexcept {
    if (!obj || !expectedNativePtr || !api_) {
        runtime = Il2CppRuntimeStatus::InvalidArgument;
        return Il2CppStereoCoordinatorStatus::InvalidTargetObject;
    }
    void* native = nullptr;
    runtime = cachedPtrOffsetResolved_
        ? SafeReadCachedPtrOnly(obj, cachedPtrOffset_, &native)
        : api_->TryReadCachedNativePtr(obj, &native);
    if (runtime == Il2CppRuntimeStatus::Ok && native != expectedNativePtr)
        runtime = Il2CppRuntimeStatus::DestroyedObject;
    return ObjectStatus(runtime);
}

Il2CppStereoCoordinatorStatus Il2CppStereoCoordinator::ResolveCameraForFrame(
    const Il2CppStereoFrameRequest& request,
    Il2CppStereoFrameReport& report) noexcept {
    using Status = Il2CppStereoCoordinatorStatus;
    const Il2CppCameraInfo* primary = nullptr;
    Il2CppObject* camera = request.overrideCamera;
    if (!camera) {
        if (!discovery_.IsInitialized()) {
            report.runtimeStatus = Il2CppRuntimeStatus::MissingExport;
            return Status::MissingCapabilities;
        }
        report.runtimeStatus = discovery_.Discover(discoverySnapshot_);
        report.discoveredCameraCount = discoverySnapshot_.inspectedCameraCount;
        if (report.runtimeStatus != Il2CppRuntimeStatus::Ok) return Status::NoPrimaryCamera;
        primary = discoverySnapshot_.PrimaryCamera();
        if (!primary || !primary->managedObject) return Status::NoPrimaryCamera;
        camera = primary->managedObject;
    }

    const auto status = ValidateManagedObject(camera, cameraClass_, report.cameraNativePtr, report.runtimeStatus);
    if (status != Status::Ok) return status;
    report.cameraObject = camera;
    if (primary) CopyFixedString(report.cameraName, sizeof(report.cameraName), primary->name);
    else report.discoveredCameraCount = 1u;
    return Status::Ok;
}

bool Il2CppStereoCoordinator::ValidateCachedRigHandle(const Il2CppTransformHandle& handle) const noexcept {
    if (!handle.managedObject || !api_ || !transformClass_) return false;
    void* currentNative = nullptr;
    Il2CppRuntimeStatus rtStatus = Il2CppRuntimeStatus::Ok;
    if (ValidateManagedObject(handle.managedObject, transformClass_, currentNative, rtStatus) !=
        Il2CppStereoCoordinatorStatus::Ok) {
        return false;
    }
    return handle.nativePtr == nullptr || currentNative == handle.nativePtr;
}

void Il2CppStereoCoordinator::ResolveAndReadRigHandles(
    const Il2CppStereoFrameRequest& request,
    Il2CppObject* cameraObj,
    void* cameraNativePtr,
    Il2CppStereoFrameReport& report) noexcept {
    if (!request.lookupRigRoot || !hierarchy_.IsInitialized()) {
        return;
    }

    const char* reqName = request.rigRootName ? request.rigRootName : "";
    const uint32_t clampedAscent =
        request.maxRigRootAscent > Il2CppTransformHierarchy::kMaxHierarchyDepth
            ? Il2CppTransformHierarchy::kMaxHierarchyDepth
            : request.maxRigRootAscent;

    const bool cacheMatchesRequest =
        !request.forceRediscover &&
        cachedRigLookupActive_ &&
        cachedCameraObject_ == cameraObj &&
        cachedCameraNativePtr_ == cameraNativePtr &&
        cachedRigCaseInsensitive_ == request.rigRootCaseInsensitive &&
        cachedMaxRigRootAscent_ == clampedAscent &&
        std::strcmp(cachedRigRootName_, reqName) == 0;

    if (cacheMatchesRequest &&
        ValidateCachedRigHandle(cachedCameraTransform_) &&
        (!cachedHasRigRoot_ || ValidateCachedRigHandle(cachedRigRootTransform_))) {
        ++diagnostics_.rigCacheHits;
        report.reusedCachedRigHandles = true;
        report.cameraTransform = cachedCameraTransform_;
        if (hierarchy_.ReadPose(cachedCameraTransform_, &report.cameraPose) == Il2CppRuntimeStatus::Ok) {
            report.hasCameraPose = true;
        }
        if (cachedHasRigRoot_) {
            report.rigRootTransform = cachedRigRootTransform_;
            report.hasRigRoot = true;
            if (hierarchy_.ReadPose(cachedRigRootTransform_, &report.rigRootPose) == Il2CppRuntimeStatus::Ok) {
                report.hasRigRootPose = true;
            }
        }
        return;
    }

    ++diagnostics_.rigCacheMisses;
    InvalidateRigCache();

    void* rawCamTransform = nullptr;
    if (bridge_->ComponentGetTransform(cameraObj, &rawCamTransform) != Il2CppOk || !rawCamTransform) {
        return;
    }

    auto* camTransformObj = static_cast<Il2CppObject*>(rawCamTransform);
    void* camTransformNative = nullptr;
    Il2CppRuntimeStatus rtStatus = Il2CppRuntimeStatus::Ok;
    if (ValidateManagedObject(camTransformObj, transformClass_, camTransformNative, rtStatus) !=
        Il2CppStereoCoordinatorStatus::Ok) {
        return;
    }

    const Il2CppTransformHandle camTransformHandle{camTransformObj, camTransformNative};
    report.cameraTransform = camTransformHandle;
    if (hierarchy_.ReadPose(camTransformHandle, &report.cameraPose) == Il2CppRuntimeStatus::Ok) {
        report.hasCameraPose = true;
    }

    // Walk up the parent chain without heap allocation using a fixed stack cycle-guard table.
    void* visitedKeys[Il2CppTransformHierarchy::kMaxHierarchyDepth + 1u]{};
    uint32_t visitedCount = 0u;
    visitedKeys[visitedCount++] = camTransformNative;

    const bool matchByName = (reqName[0] != '\0');
    Il2CppTransformHandle current = camTransformHandle;
    Il2CppTransformHandle foundRig{};
    Il2CppTransformPose foundRigPose{};
    bool hasFoundRig = false;
    bool hasFoundRigPose = false;

    if (matchByName && report.hasCameraPose &&
        NameEquals(report.cameraPose.name, reqName, request.rigRootCaseInsensitive)) {
        foundRig = camTransformHandle;
        foundRigPose = report.cameraPose;
        hasFoundRig = true;
        hasFoundRigPose = true;
    }

    if (!hasFoundRig) {
        Il2CppTransformHandle topMost = camTransformHandle;
        Il2CppTransformPose topMostPose = report.cameraPose;
        bool hasTopMostPose = report.hasCameraPose;

        for (uint32_t step = 0u; step < clampedAscent; ++step) {
            Il2CppTransformHandle parent{};
            const Il2CppRuntimeStatus pStatus = hierarchy_.GetParent(current, &parent);
            if (pStatus != Il2CppRuntimeStatus::Ok || parent.IsEmpty()) {
                break;
            }

            void* parentKey = nullptr;
            if (parent.managedObject != nullptr) {
                if (parent.nativePtr != nullptr) {
                    parentKey = parent.nativePtr;
                } else {
                    void* parentNative = nullptr;
                    if (ValidateManagedObject(parent.managedObject, transformClass_, parentNative, rtStatus) !=
                        Il2CppStereoCoordinatorStatus::Ok) {
                        break;
                    }
                    parent.nativePtr = parentNative;
                    parentKey = parentNative;
                }
            } else if (hierarchy_.AbiMode() == Il2CppHierarchyAbiMode::Marshalled6000 && parent.nativePtr != nullptr) {
                // Provenance is directly from Unity's GetParent_Injected in this frame; do not cache across frames.
                parentKey = parent.nativePtr;
            } else {
                break;
            }

            bool cycle = false;
            for (uint32_t v = 0u; v < visitedCount; ++v) {
                if (visitedKeys[v] == parentKey) {
                    cycle = true;
                    break;
                }
            }
            if (cycle) break;
            if (visitedCount < (Il2CppTransformHierarchy::kMaxHierarchyDepth + 1u)) {
                visitedKeys[visitedCount++] = parentKey;
            }

            Il2CppTransformPose parentPose{};
            const bool parentPoseOk =
                (hierarchy_.ReadPose(parent, &parentPose) == Il2CppRuntimeStatus::Ok);

            current = parent;
            topMost = parent;
            topMostPose = parentPose;
            hasTopMostPose = parentPoseOk;

            if (matchByName && parentPoseOk &&
                NameEquals(parentPose.name, reqName, request.rigRootCaseInsensitive)) {
                foundRig = parent;
                foundRigPose = parentPose;
                hasFoundRig = true;
                hasFoundRigPose = true;
                break;
            }
        }

        if (!matchByName) {
            foundRig = topMost;
            foundRigPose = topMostPose;
            hasFoundRig = true;
            hasFoundRigPose = hasTopMostPose;
        }
    }

    // Only cache rig handles across frames when every cached handle has a managed wrapper
    // whose m_CachedPtr liveness can be SEH-revalidated on subsequent frames.
    if (!hasFoundRig || foundRig.managedObject != nullptr) {
        cachedCameraObject_ = cameraObj;
        cachedCameraNativePtr_ = cameraNativePtr;
        cachedCameraTransform_ = camTransformHandle;
        cachedRigRootTransform_ = foundRig;
        cachedHasRigRoot_ = hasFoundRig;
        cachedRigLookupActive_ = true;
        cachedRigCaseInsensitive_ = request.rigRootCaseInsensitive;
        cachedMaxRigRootAscent_ = clampedAscent;
        CopyFixedString(cachedRigRootName_, sizeof(cachedRigRootName_), reqName);
    }

    if (hasFoundRig) {
        report.rigRootTransform = foundRig;
        report.hasRigRoot = true;
        if (hasFoundRigPose) {
            report.rigRootPose = foundRigPose;
            report.hasRigRootPose = true;
        }
    }
}

// A frame owns one camera snapshot and one rollback, including the failure
// path where a setter mutates the camera and then reports an error.
struct Il2CppStereoCoordinator::CameraPass {
    using Status = Il2CppStereoCoordinatorStatus;
    using Mode = Il2CppMatrixRestoreMode;

    Il2CppStereoCoordinator& owner;
    const Il2CppStereoFrameRequest& request;
    Il2CppStereoFrameReport& report;
    const Il2CppBridgeDiagnostics& bridgeDiag;
    Il2CppIcallBridge& bridge = *owner.bridge_;
    Il2CppObject* camera = report.cameraObject;
    void* originalTarget = nullptr;
    Il2CppMat4 originalView{};
    Il2CppMat4 originalProj{};
    bool targetDirty = false;
    bool viewDirty = false;
    bool projDirty = false;

    Status Failure(Il2CppStatus status) noexcept {
        report.bridgeStatus = status;
        return status == Il2CppDestroyedObject ? Status::DestroyedObject : Status::EyeRenderFailed;
    }

    Status Capture() noexcept {
        float nearClip = 0, farClip = 0;
        auto status = bridge.CameraGetNearClipPlane(camera, &nearClip);
        if (status == Il2CppOk) status = bridge.CameraGetFarClipPlane(camera, &farClip);
        if (status != Il2CppOk) return Failure(status);
        if (!std::isfinite(nearClip) || !std::isfinite(farClip) || nearClip <= 0 || farClip <= nearClip)
            return Status::InvalidValue;
        report.nearClip = nearClip;
        report.farClip = farClip;

        status = bridge.CameraGetTargetTexture(camera, &originalTarget);
        if (status != Il2CppOk) return Failure(status);
        if (request.viewMatrixRestoreMode == Mode::RestoreCapturedMatrix) {
            status = bridge.CameraGetWorldToCameraMatrix(camera, &originalView);
            if (status != Il2CppOk) return Failure(status);
            if (!originalView.IsFinite()) return Status::InvalidValue;
        }
        if (request.projectionMatrixRestoreMode == Mode::RestoreCapturedMatrix) {
            status = bridge.CameraGetProjectionMatrix(camera, &originalProj);
            if (status != Il2CppOk) return Failure(status);
            if (!originalProj.IsFinite()) return Status::InvalidValue;
        }
        return Status::Ok;
    }

    Status Draw(const Il2CppStereoEyeTarget& eye, void* nativeTarget, uint32_t index,
                Il2CppStereoEyeReport& result) noexcept {
        result.bridgeStatus = Il2CppOk;
        // A Unity callback in the first eye can replace either wrapper's backing object.
        auto valid = owner.ValidateLiveNativePtr(camera, report.cameraNativePtr, report.runtimeStatus);
        if (valid == Status::DestroyedObject) report.cameraDestroyedMidFrame = true;
        if (valid == Status::Ok)
            valid = owner.ValidateLiveNativePtr(eye.renderTexture, nativeTarget, report.runtimeStatus);
        if (valid != Status::Ok) {
            if (valid == Status::DestroyedObject) result.bridgeStatus = Il2CppDestroyedObject;
            return valid;
        }

        // Ensure RenderTexture backing GPU resource is created when requested.
        if (eye.ensureRenderTextureCreated) {
            if (!HasSymbol(bridgeDiag, Il2CppSymRenderTextureIsCreated) ||
                !HasSymbol(bridgeDiag, Il2CppSymRenderTextureCreate)) {
                result.bridgeStatus = Il2CppSymbolUnavailable;
                return Status::MissingCapabilities;
            }
            uint8_t isCreated = 0u;
            Il2CppStatus s = bridge.RenderTextureIsCreated(eye.renderTexture, &isCreated);
            if (s != Il2CppOk) {
                result.bridgeStatus = s;
                return (s == Il2CppDestroyedObject)
                    ? Status::DestroyedObject
                    : Status::RenderTextureCreateFailed;
            }
            if (isCreated == 0u) {
                uint8_t created = 0u;
                s = bridge.RenderTextureCreate(eye.renderTexture, &created);
                if (s != Il2CppOk || created == 0u) {
                    result.bridgeStatus = (s != Il2CppOk) ? s : Il2CppInvalidValue;
                    return Status::RenderTextureCreateFailed;
                }
                result.createdRenderTexture = true;
            }
        }

        // Best-effort width/height and native GPU texture pointer query when symbols exist.
        if (HasSymbol(bridgeDiag, Il2CppSymTextureGetWidth) && HasSymbol(bridgeDiag, Il2CppSymTextureGetHeight)) {
            int32_t w = 0;
            int32_t h = 0;
            if (bridge.TextureGetWidth(eye.renderTexture, &w) == Il2CppOk &&
                bridge.TextureGetHeight(eye.renderTexture, &h) == Il2CppOk) {
                result.width = w;
                result.height = h;
            }
        }
        if (HasSymbol(bridgeDiag, Il2CppSymTextureGetNativeTexturePtr)) {
            void* gpuPtr = nullptr;
            if (bridge.TextureGetNativeTexturePtr(eye.renderTexture, &gpuPtr) == Il2CppOk) {
                result.nativeTexturePtr = gpuPtr;
            }
        }

        targetDirty = true;
        auto status = bridge.CameraSetTargetTexture(camera, eye.renderTexture);
        if (status == Il2CppOk) {
            viewDirty = true;
            status = bridge.CameraSetWorldToCameraMatrix(camera, &eye.worldToCameraMatrix);
        }
        if (status == Il2CppOk) {
            projDirty = true;
            status = bridge.CameraSetProjectionMatrix(camera, &eye.projectionMatrix);
        }
        if (status == Il2CppOk) {
            if (request.eyeHook) request.eyeHook(request.eyeHookUser, camera, index, false);
            // Even a failed Camera.Render can enqueue GPU work.
            result.renderAttempted = true;
            status = bridge.CameraRender(camera);
            if (request.eyeHook) request.eyeHook(request.eyeHookUser, camera, index, true);
            result.rendered = status == Il2CppOk;
        }
        result.bridgeStatus = status;
        if (status == Il2CppOk) return Status::Ok;
        return status == Il2CppDestroyedObject ? Status::DestroyedObject : Status::EyeRenderFailed;
    }

    Status Restore() noexcept {
        if (!targetDirty) return Status::Ok;
        report.rollbackAttempted = true;
        ++owner.diagnostics_.totalRollbacks;

        void* native = nullptr;
        Il2CppRuntimeStatus runtime{};
        if (owner.ValidateManagedObject(camera, owner.cameraClass_, native, runtime) != Status::Ok ||
            native != report.cameraNativePtr) {
            report.cameraDestroyedMidFrame = true;
            report.restoreStatus = Il2CppDestroyedObject;
            report.runtimeStatus = runtime;
            ++owner.diagnostics_.totalMidFrameDestructions;
            owner.InvalidateRigCache();
            return Status::DestroyedObject;
        }

        // Keep trying every dirty property while preserving the first failure.
        auto record = [&](Il2CppStatus status) noexcept {
            if (report.restoreStatus == Il2CppOk) report.restoreStatus = status;
        };
        if (viewDirty) record(request.viewMatrixRestoreMode == Mode::ResetToAutomatic
            ? bridge.CameraResetWorldToCameraMatrix(camera)
            : bridge.CameraSetWorldToCameraMatrix(camera, &originalView));
        if (projDirty) record(request.projectionMatrixRestoreMode == Mode::ResetToAutomatic
            ? bridge.CameraResetProjectionMatrix(camera)
            : bridge.CameraSetProjectionMatrix(camera, &originalProj));
        if (originalTarget && owner.ValidateManagedObject(static_cast<Il2CppObject*>(originalTarget),
                owner.renderTextureClass_, native, runtime) != Status::Ok) {
            originalTarget = nullptr;
            record(Il2CppDestroyedObject);
        }
        record(bridge.CameraSetTargetTexture(camera, originalTarget));
        return report.restoreStatus == Il2CppOk ? Status::Ok : Status::RollbackFailed;
    }

    Status Run(void* left, void* right) noexcept {
        auto status = Capture();
        if (status == Status::Ok) status = Draw(request.leftEye, left, 0, report.leftEye);
        if (status == Status::Ok) status = Draw(request.rightEye, right, 1, report.rightEye);
        const auto rollback = Restore();
        report.restoredCleanly = rollback == Status::Ok;
        if (status == Status::Ok) return rollback;
        const auto failure = report.leftEye.bridgeStatus != Il2CppOk
            ? report.leftEye.bridgeStatus : report.rightEye.bridgeStatus;
        if (failure != Il2CppNotBound) report.bridgeStatus = failure;
        return status;
    }
};

Il2CppStereoCoordinatorStatus Il2CppStereoCoordinator::ExecuteFrame(
    const Il2CppStereoFrameRequest& request,
    Il2CppStereoFrameReport* outReport) noexcept {
    using Status = Il2CppStereoCoordinatorStatus;
    using Mode = Il2CppMatrixRestoreMode;
    if (!outReport) return Status::InvalidArgument;
    auto& report = *outReport;
    report = {};
    if (!initialized_ || !api_ || !bridge_) return report.status;
    ++diagnostics_.totalFramesAttempted;

    Il2CppBridgeDiagnostics diag{};
    report.bridgeStatus = bridge_->ReadDiagnostics(&diag);
    if (report.bridgeStatus != Il2CppOk) return report.status;
    if (!diag.bound || diag.drained) {
        report.bridgeStatus = Il2CppDrained;
        return report.status;
    }

    if (!request.HasValidRestoreModes()) return report.status = Status::InvalidArgument;
    if (!HasSymbol(diag, request.viewMatrixRestoreMode == Mode::ResetToAutomatic
            ? Il2CppSymCameraResetWorldToCameraMatrix : Il2CppSymCameraGetWorldToCameraMatrix) ||
        !HasSymbol(diag, request.projectionMatrixRestoreMode == Mode::ResetToAutomatic
            ? Il2CppSymCameraResetProjectionMatrix : Il2CppSymCameraGetProjectionMatrix)) {
        report.bridgeStatus = Il2CppSymbolUnavailable;
        return report.status = Status::MissingCapabilities;
    }

    auto* left = request.leftEye.renderTexture;
    auto* right = request.rightEye.renderTexture;
    if (!left || !right || left == right) return report.status = Status::InvalidArgument;
    if (!request.HasFiniteMatrices()) return report.status = Status::InvalidValue;

    void* leftNative = nullptr;
    void* rightNative = nullptr;
    report.status = ValidateManagedObject(left, renderTextureClass_, leftNative, report.runtimeStatus);
    if (report.status != Status::Ok) return report.status;
    report.status = ValidateManagedObject(right, renderTextureClass_, rightNative, report.runtimeStatus);
    if (report.status != Status::Ok) return report.status;
    // Distinct wrappers may alias the same native RenderTexture.
    if (leftNative == rightNative) return report.status = Status::InvalidArgument;

    report.status = ResolveCameraForFrame(request, report);
    if (report.status != Status::Ok) return report.status;
    ResolveAndReadRigHandles(request, report.cameraObject, report.cameraNativePtr, report);

    CameraPass pass{*this, request, report, diag};
    report.status = pass.Run(leftNative, rightNative);
    if (report.status == Status::Ok) ++diagnostics_.totalFramesSucceeded;
    return report.status;
}

} // namespace ugevr::il2cpp
