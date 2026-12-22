#include "Il2CppStereoCoordinator.h"

#include <cmath>
#include <cstring>

namespace ugevr::il2cpp {
namespace {

enum class SubclassCheckResult : uint8_t {
    Match = 0,
    Mismatch = 1,
    ReadFault = 2,
};

bool IsSubclass(
    const ugevr::il2cpp::Il2CppRuntimeExports& exports,
    Il2CppClass* cls,
    Il2CppClass* targetClass) noexcept {
    if (!cls || !targetClass) return false;
    if (cls == targetClass) return true;
    if (exports.class_is_subclass_of) {
        return exports.class_is_subclass_of(cls, targetClass, false);
    }
    if (!exports.class_get_parent) return false;
    Il2CppClass* current = exports.class_get_parent(cls);
    for (int depth = 0; current && depth < Il2CppRuntimeApi::kMaxInheritanceDepth; ++depth) {
        if (current == targetClass) return true;
        Il2CppClass* next = exports.class_get_parent(current);
        if (next == current) break;
        current = next;
    }
    return false;
}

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
    } __except (GetExceptionCode() == EXCEPTION_ACCESS_VIOLATION ||
                GetExceptionCode() == EXCEPTION_IN_PAGE_ERROR ||
                GetExceptionCode() == EXCEPTION_DATATYPE_MISALIGNMENT
                    ? EXCEPTION_EXECUTE_HANDLER
                    : EXCEPTION_CONTINUE_SEARCH) {
        *outNativePtr = nullptr;
        return Il2CppRuntimeStatus::ReadFault;
    }
}

SubclassCheckResult SafeCheckSubclass(
    const ugevr::il2cpp::Il2CppRuntimeExports& exports,
    Il2CppObject* obj,
    Il2CppClass* targetClass) noexcept {
    if (!obj || !targetClass || !exports.object_get_class) {
        return SubclassCheckResult::Mismatch;
    }
    __try {
        Il2CppClass* cls = exports.object_get_class(obj);
        return IsSubclass(exports, cls, targetClass)
            ? SubclassCheckResult::Match
            : SubclassCheckResult::Mismatch;
    } __except (GetExceptionCode() == EXCEPTION_ACCESS_VIOLATION ||
                GetExceptionCode() == EXCEPTION_IN_PAGE_ERROR ||
                GetExceptionCode() == EXCEPTION_DATATYPE_MISALIGNMENT
                    ? EXCEPTION_EXECUTE_HANDLER
                    : EXCEPTION_CONTINUE_SEARCH) {
        return SubclassCheckResult::ReadFault;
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

bool Il2CppStereoCoordinator::IsValidRestoreMode(Il2CppMatrixRestoreMode mode) noexcept {
    return mode == Il2CppMatrixRestoreMode::ResetToAutomatic ||
           mode == Il2CppMatrixRestoreMode::RestoreCapturedMatrix;
}

bool Il2CppStereoCoordinator::IsFiniteMat4(const Il2CppMat4& mat) noexcept {
    for (int i = 0; i < 16; ++i) {
        if (!std::isfinite(mat.m[i])) return false;
    }
    return true;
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

Il2CppStereoCoordinatorStatus Il2CppStereoCoordinator::ValidateManagedObject(
    Il2CppObject* obj,
    Il2CppClass* requiredClass,
    void** outNativePtr,
    Il2CppRuntimeStatus* outRuntimeStatus) const noexcept {
    if (outNativePtr) *outNativePtr = nullptr;
    if (outRuntimeStatus) *outRuntimeStatus = Il2CppRuntimeStatus::Ok;
    if (!obj) {
        if (outRuntimeStatus) *outRuntimeStatus = Il2CppRuntimeStatus::InvalidArgument;
        return Il2CppStereoCoordinatorStatus::InvalidArgument;
    }
    if (!api_) {
        if (outRuntimeStatus) *outRuntimeStatus = Il2CppRuntimeStatus::NotInitialized;
        return Il2CppStereoCoordinatorStatus::NotInitialized;
    }

    if (!requiredClass) {
        if (outRuntimeStatus) *outRuntimeStatus = Il2CppRuntimeStatus::NotUnityObject;
        return Il2CppStereoCoordinatorStatus::InvalidTargetObject;
    }

    void* nativePtr = nullptr;
    if (cachedPtrOffsetResolved_) {
        const Il2CppRuntimeStatus fastStatus = SafeValidateAndReadCachedPtr(
            api_->Exports(), obj, requiredClass, cachedPtrOffset_, &nativePtr);
        if (outRuntimeStatus) *outRuntimeStatus = fastStatus;
        if (fastStatus == Il2CppRuntimeStatus::Ok) {
            if (outNativePtr) *outNativePtr = nativePtr;
            return Il2CppStereoCoordinatorStatus::Ok;
        }
        if (fastStatus == Il2CppRuntimeStatus::ReadFault) {
            return Il2CppStereoCoordinatorStatus::ReadFault;
        }
        if (fastStatus == Il2CppRuntimeStatus::DestroyedObject) {
            return Il2CppStereoCoordinatorStatus::DestroyedObject;
        }
        return Il2CppStereoCoordinatorStatus::InvalidTargetObject;
    }

    const Il2CppRuntimeStatus ptrStatus = api_->TryReadCachedNativePtr(obj, &nativePtr);
    if (outRuntimeStatus) *outRuntimeStatus = ptrStatus;
    if (ptrStatus == Il2CppRuntimeStatus::ReadFault) {
        return Il2CppStereoCoordinatorStatus::ReadFault;
    }
    if (ptrStatus == Il2CppRuntimeStatus::DestroyedObject) {
        return Il2CppStereoCoordinatorStatus::DestroyedObject;
    }
    if (ptrStatus != Il2CppRuntimeStatus::Ok) {
        return Il2CppStereoCoordinatorStatus::InvalidTargetObject;
    }

    const SubclassCheckResult sub = SafeCheckSubclass(api_->Exports(), obj, requiredClass);
    if (sub == SubclassCheckResult::ReadFault) {
        if (outRuntimeStatus) *outRuntimeStatus = Il2CppRuntimeStatus::ReadFault;
        return Il2CppStereoCoordinatorStatus::ReadFault;
    }
    if (sub != SubclassCheckResult::Match) {
        if (outRuntimeStatus) *outRuntimeStatus = Il2CppRuntimeStatus::NotUnityObject;
        return Il2CppStereoCoordinatorStatus::InvalidTargetObject;
    }

    if (outNativePtr) *outNativePtr = nativePtr;
    return Il2CppStereoCoordinatorStatus::Ok;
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
    Il2CppObject* obj,
    void* expectedNativePtr,
    Il2CppRuntimeStatus* outRuntimeStatus) const noexcept {
    if (outRuntimeStatus) *outRuntimeStatus = Il2CppRuntimeStatus::Ok;
    if (!obj || !expectedNativePtr || !api_) {
        if (outRuntimeStatus) *outRuntimeStatus = Il2CppRuntimeStatus::InvalidArgument;
        return Il2CppStereoCoordinatorStatus::InvalidTargetObject;
    }

    void* nativePtr = nullptr;
    const Il2CppRuntimeStatus ptrStatus = cachedPtrOffsetResolved_
        ? SafeReadCachedPtrOnly(obj, cachedPtrOffset_, &nativePtr)
        : api_->TryReadCachedNativePtr(obj, &nativePtr);
    if (outRuntimeStatus) *outRuntimeStatus = ptrStatus;
    if (ptrStatus == Il2CppRuntimeStatus::ReadFault) {
        return Il2CppStereoCoordinatorStatus::ReadFault;
    }
    if (ptrStatus == Il2CppRuntimeStatus::DestroyedObject) {
        return Il2CppStereoCoordinatorStatus::DestroyedObject;
    }
    if (ptrStatus != Il2CppRuntimeStatus::Ok) {
        return Il2CppStereoCoordinatorStatus::InvalidTargetObject;
    }
    if (nativePtr != expectedNativePtr) {
        if (outRuntimeStatus) *outRuntimeStatus = Il2CppRuntimeStatus::DestroyedObject;
        return Il2CppStereoCoordinatorStatus::DestroyedObject;
    }
    return Il2CppStereoCoordinatorStatus::Ok;
}

Il2CppStereoCoordinatorStatus Il2CppStereoCoordinator::ResolveCameraForFrame(
    const Il2CppStereoFrameRequest& request,
    Il2CppObject** outCameraObj,
    void** outCameraNativePtr,
    Il2CppStereoFrameReport& report) noexcept {
    *outCameraObj = nullptr;
    *outCameraNativePtr = nullptr;

    if (request.overrideCamera != nullptr) {
        void* camNative = nullptr;
        Il2CppRuntimeStatus rtStatus = Il2CppRuntimeStatus::Ok;
        const Il2CppStereoCoordinatorStatus valStatus =
            ValidateManagedObject(request.overrideCamera, cameraClass_, &camNative, &rtStatus);
        report.runtimeStatus = rtStatus;
        if (valStatus != Il2CppStereoCoordinatorStatus::Ok) {
            return valStatus;
        }
        report.discoveredCameraCount = 1u;
        *outCameraObj = request.overrideCamera;
        *outCameraNativePtr = camNative;
        return Il2CppStereoCoordinatorStatus::Ok;
    }

    if (!discovery_.IsInitialized()) {
        report.runtimeStatus = Il2CppRuntimeStatus::MissingExport;
        return Il2CppStereoCoordinatorStatus::MissingCapabilities;
    }

    const Il2CppRuntimeStatus discStatus = discovery_.Discover(discoverySnapshot_);
    report.runtimeStatus = discStatus;
    report.discoveredCameraCount = discoverySnapshot_.inspectedCameraCount;
    if (discStatus != Il2CppRuntimeStatus::Ok) {
        return Il2CppStereoCoordinatorStatus::NoPrimaryCamera;
    }

    const Il2CppCameraInfo* primary = discoverySnapshot_.PrimaryCamera();
    if (!primary || !primary->managedObject) {
        return Il2CppStereoCoordinatorStatus::NoPrimaryCamera;
    }

    void* camNative = nullptr;
    Il2CppRuntimeStatus rtStatus = Il2CppRuntimeStatus::Ok;
    const Il2CppStereoCoordinatorStatus valStatus =
        ValidateManagedObject(primary->managedObject, cameraClass_, &camNative, &rtStatus);
    report.runtimeStatus = rtStatus;
    if (valStatus != Il2CppStereoCoordinatorStatus::Ok) {
        return valStatus;
    }

    CopyFixedString(report.cameraName, sizeof(report.cameraName), primary->name);
    *outCameraObj = primary->managedObject;
    *outCameraNativePtr = camNative;
    return Il2CppStereoCoordinatorStatus::Ok;
}

bool Il2CppStereoCoordinator::ValidateCachedRigHandle(const Il2CppTransformHandle& handle) const noexcept {
    if (!handle.managedObject || !api_ || !transformClass_) return false;
    void* currentNative = nullptr;
    Il2CppRuntimeStatus rtStatus = Il2CppRuntimeStatus::Ok;
    if (ValidateManagedObject(handle.managedObject, transformClass_, &currentNative, &rtStatus) !=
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
    if (ValidateManagedObject(camTransformObj, transformClass_, &camTransformNative, &rtStatus) !=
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
                    if (ValidateManagedObject(parent.managedObject, transformClass_, &parentNative, &rtStatus) !=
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

Il2CppStereoCoordinatorStatus Il2CppStereoCoordinator::PrepareAndRenderEye(
    Il2CppObject* cameraObj,
    void* expectedCameraNativePtr,
    const Il2CppStereoEyeTarget& eye,
    void* expectedRtNativePtr,
    const Il2CppBridgeDiagnostics& bridgeDiag,
    bool& targetDirty,
    bool& viewDirty,
    bool& projDirty,
    Il2CppStereoEyeReport& outEyeReport,
    Il2CppStereoFrameReport& report) const noexcept {
    outEyeReport = {};
    outEyeReport.bridgeStatus = Il2CppOk;

    // Revalidate camera and eye RenderTexture liveness + exact nativePtr identity immediately
    // before eye mutations (class/subclass checks already passed at ExecuteFrame entry).
    Il2CppRuntimeStatus rtStatus = Il2CppRuntimeStatus::Ok;
    const Il2CppStereoCoordinatorStatus camVal =
        ValidateLiveNativePtr(cameraObj, expectedCameraNativePtr, &rtStatus);
    report.runtimeStatus = rtStatus;
    if (camVal != Il2CppStereoCoordinatorStatus::Ok) {
        if (camVal == Il2CppStereoCoordinatorStatus::DestroyedObject) {
            report.cameraDestroyedMidFrame = true;
            outEyeReport.bridgeStatus = Il2CppDestroyedObject;
        }
        return camVal;
    }

    const Il2CppStereoCoordinatorStatus rtVal =
        ValidateLiveNativePtr(eye.renderTexture, expectedRtNativePtr, &rtStatus);
    report.runtimeStatus = rtStatus;
    if (rtVal != Il2CppStereoCoordinatorStatus::Ok) {
        if (rtVal == Il2CppStereoCoordinatorStatus::DestroyedObject) {
            outEyeReport.bridgeStatus = Il2CppDestroyedObject;
        }
        return rtVal;
    }

    // Ensure RenderTexture backing GPU resource is created when requested.
    if (eye.ensureRenderTextureCreated) {
        if (!HasSymbol(bridgeDiag, Il2CppSymRenderTextureIsCreated) ||
            !HasSymbol(bridgeDiag, Il2CppSymRenderTextureCreate)) {
            outEyeReport.bridgeStatus = Il2CppSymbolUnavailable;
            return Il2CppStereoCoordinatorStatus::MissingCapabilities;
        }
        uint8_t isCreated = 0u;
        Il2CppStatus s = bridge_->RenderTextureIsCreated(eye.renderTexture, &isCreated);
        if (s != Il2CppOk) {
            outEyeReport.bridgeStatus = s;
            return (s == Il2CppDestroyedObject)
                ? Il2CppStereoCoordinatorStatus::DestroyedObject
                : Il2CppStereoCoordinatorStatus::RenderTextureCreateFailed;
        }
        if (isCreated == 0u) {
            uint8_t created = 0u;
            s = bridge_->RenderTextureCreate(eye.renderTexture, &created);
            if (s != Il2CppOk || created == 0u) {
                outEyeReport.bridgeStatus = (s != Il2CppOk) ? s : Il2CppInvalidValue;
                return Il2CppStereoCoordinatorStatus::RenderTextureCreateFailed;
            }
            outEyeReport.createdRenderTexture = true;
        }
    }

    // Best-effort width/height and native GPU texture pointer query when symbols exist.
    if (HasSymbol(bridgeDiag, Il2CppSymTextureGetWidth) && HasSymbol(bridgeDiag, Il2CppSymTextureGetHeight)) {
        int32_t w = 0;
        int32_t h = 0;
        if (bridge_->TextureGetWidth(eye.renderTexture, &w) == Il2CppOk &&
            bridge_->TextureGetHeight(eye.renderTexture, &h) == Il2CppOk) {
            outEyeReport.width = w;
            outEyeReport.height = h;
        }
    }
    if (HasSymbol(bridgeDiag, Il2CppSymTextureGetNativeTexturePtr)) {
        void* gpuPtr = nullptr;
        if (bridge_->TextureGetNativeTexturePtr(eye.renderTexture, &gpuPtr) == Il2CppOk) {
            outEyeReport.nativeTexturePtr = gpuPtr;
        }
    }

    // Record restoration intent BEFORE invoking each setter so partial mutations still roll back.
    targetDirty = true;
    Il2CppStatus s = bridge_->CameraSetTargetTexture(cameraObj, eye.renderTexture);
    if (s != Il2CppOk) {
        outEyeReport.bridgeStatus = s;
        return (s == Il2CppDestroyedObject)
            ? Il2CppStereoCoordinatorStatus::DestroyedObject
            : Il2CppStereoCoordinatorStatus::EyeRenderFailed;
    }

    viewDirty = true;
    s = bridge_->CameraSetWorldToCameraMatrix(cameraObj, &eye.worldToCameraMatrix);
    if (s != Il2CppOk) {
        outEyeReport.bridgeStatus = s;
        return (s == Il2CppDestroyedObject)
            ? Il2CppStereoCoordinatorStatus::DestroyedObject
            : Il2CppStereoCoordinatorStatus::EyeRenderFailed;
    }

    projDirty = true;
    s = bridge_->CameraSetProjectionMatrix(cameraObj, &eye.projectionMatrix);
    if (s != Il2CppOk) {
        outEyeReport.bridgeStatus = s;
        return (s == Il2CppDestroyedObject)
            ? Il2CppStereoCoordinatorStatus::DestroyedObject
            : Il2CppStereoCoordinatorStatus::EyeRenderFailed;
    }

    // Mark renderAttempted BEFORE invoking CameraRender() so downstream GPU lease owners
    // know GPU work may have been queued even if CameraRender() returns a failure status.
    outEyeReport.renderAttempted = true;
    s = bridge_->CameraRender(cameraObj);
    if (s != Il2CppOk) {
        outEyeReport.bridgeStatus = s;
        return (s == Il2CppDestroyedObject)
            ? Il2CppStereoCoordinatorStatus::DestroyedObject
            : Il2CppStereoCoordinatorStatus::EyeRenderFailed;
    }

    outEyeReport.rendered = true;
    outEyeReport.bridgeStatus = Il2CppOk;
    return Il2CppStereoCoordinatorStatus::Ok;
}

Il2CppStereoCoordinatorStatus Il2CppStereoCoordinator::ExecuteFrame(
    const Il2CppStereoFrameRequest& request,
    Il2CppStereoFrameReport* outReport) noexcept {
    if (!outReport) {
        return Il2CppStereoCoordinatorStatus::InvalidArgument;
    }
    *outReport = {};

    if (!initialized_ || !api_ || !bridge_) {
        outReport->status = Il2CppStereoCoordinatorStatus::NotInitialized;
        return outReport->status;
    }

    ++diagnostics_.totalFramesAttempted;

    // 1. Verify bridge is still bound and not drained before any work.
    Il2CppBridgeDiagnostics bridgeDiag{};
    const Il2CppStatus diagStatus = bridge_->ReadDiagnostics(&bridgeDiag);
    if (diagStatus != Il2CppOk || bridgeDiag.bound == 0u || bridgeDiag.drained != 0u) {
        outReport->bridgeStatus = (diagStatus != Il2CppOk) ? diagStatus : Il2CppDrained;
        outReport->status = Il2CppStereoCoordinatorStatus::NotInitialized;
        return outReport->status;
    }
    outReport->bridgeStatus = Il2CppOk;

    // 2. Fail closed before any mutation if caller did not explicitly specify BOTH matrix restore modes.
    if (!IsValidRestoreMode(request.viewMatrixRestoreMode) ||
        !IsValidRestoreMode(request.projectionMatrixRestoreMode)) {
        outReport->status = Il2CppStereoCoordinatorStatus::InvalidArgument;
        return outReport->status;
    }

    // 3. Verify restore-mode icalls are present BEFORE any mutation.
    if (request.viewMatrixRestoreMode == Il2CppMatrixRestoreMode::ResetToAutomatic &&
        !HasSymbol(bridgeDiag, Il2CppSymCameraResetWorldToCameraMatrix)) {
        outReport->bridgeStatus = Il2CppSymbolUnavailable;
        outReport->status = Il2CppStereoCoordinatorStatus::MissingCapabilities;
        return outReport->status;
    }
    if (request.viewMatrixRestoreMode == Il2CppMatrixRestoreMode::RestoreCapturedMatrix &&
        !HasSymbol(bridgeDiag, Il2CppSymCameraGetWorldToCameraMatrix)) {
        outReport->bridgeStatus = Il2CppSymbolUnavailable;
        outReport->status = Il2CppStereoCoordinatorStatus::MissingCapabilities;
        return outReport->status;
    }
    if (request.projectionMatrixRestoreMode == Il2CppMatrixRestoreMode::ResetToAutomatic &&
        !HasSymbol(bridgeDiag, Il2CppSymCameraResetProjectionMatrix)) {
        outReport->bridgeStatus = Il2CppSymbolUnavailable;
        outReport->status = Il2CppStereoCoordinatorStatus::MissingCapabilities;
        return outReport->status;
    }
    if (request.projectionMatrixRestoreMode == Il2CppMatrixRestoreMode::RestoreCapturedMatrix &&
        !HasSymbol(bridgeDiag, Il2CppSymCameraGetProjectionMatrix)) {
        outReport->bridgeStatus = Il2CppSymbolUnavailable;
        outReport->status = Il2CppStereoCoordinatorStatus::MissingCapabilities;
        return outReport->status;
    }

    // 4. Validate eye RenderTexture handles and eye matrices up front before touching any camera state.
    if (!request.leftEye.renderTexture || !request.rightEye.renderTexture ||
        request.leftEye.renderTexture == request.rightEye.renderTexture) {
        outReport->status = Il2CppStereoCoordinatorStatus::InvalidArgument;
        return outReport->status;
    }
    if (!IsFiniteMat4(request.leftEye.worldToCameraMatrix) ||
        !IsFiniteMat4(request.leftEye.projectionMatrix) ||
        !IsFiniteMat4(request.rightEye.worldToCameraMatrix) ||
        !IsFiniteMat4(request.rightEye.projectionMatrix)) {
        outReport->status = Il2CppStereoCoordinatorStatus::InvalidValue;
        return outReport->status;
    }

    Il2CppRuntimeStatus rtStatus = Il2CppRuntimeStatus::Ok;
    void* leftRtNative = nullptr;
    const Il2CppStereoCoordinatorStatus leftRtVal =
        ValidateManagedObject(request.leftEye.renderTexture, renderTextureClass_, &leftRtNative, &rtStatus);
    if (leftRtVal != Il2CppStereoCoordinatorStatus::Ok) {
        outReport->runtimeStatus = rtStatus;
        outReport->status = leftRtVal;
        return outReport->status;
    }
    void* rightRtNative = nullptr;
    const Il2CppStereoCoordinatorStatus rightRtVal =
        ValidateManagedObject(request.rightEye.renderTexture, renderTextureClass_, &rightRtNative, &rtStatus);
    if (rightRtVal != Il2CppStereoCoordinatorStatus::Ok) {
        outReport->runtimeStatus = rtStatus;
        outReport->status = rightRtVal;
        return outReport->status;
    }
    // Reject distinct managed wrappers aliasing the same native RenderTexture m_CachedPtr.
    if (leftRtNative == rightRtNative) {
        outReport->status = Il2CppStereoCoordinatorStatus::InvalidArgument;
        return outReport->status;
    }

    // 5. Resolve primary world camera (or validate explicit override camera).
    Il2CppObject* cameraObj = nullptr;
    void* cameraNativePtr = nullptr;
    const Il2CppStereoCoordinatorStatus camResolveStatus =
        ResolveCameraForFrame(request, &cameraObj, &cameraNativePtr, *outReport);
    if (camResolveStatus != Il2CppStereoCoordinatorStatus::Ok) {
        outReport->status = camResolveStatus;
        return outReport->status;
    }
    outReport->cameraObject = cameraObj;
    outReport->cameraNativePtr = cameraNativePtr;

    // 6. Optional HMD/6DOF rig root lookup (cached across frames with SEH liveness revalidation).
    ResolveAndReadRigHandles(request, cameraObj, cameraNativePtr, *outReport);

    // 7. Capture original camera clip planes, targetTexture, and (if requested) explicit matrices.
    float nearClip = 0.0f;
    float farClip = 0.0f;
    Il2CppStatus s = bridge_->CameraGetNearClipPlane(cameraObj, &nearClip);
    if (s != Il2CppOk) {
        outReport->bridgeStatus = s;
        outReport->status = (s == Il2CppDestroyedObject)
            ? Il2CppStereoCoordinatorStatus::DestroyedObject
            : Il2CppStereoCoordinatorStatus::EyeRenderFailed;
        return outReport->status;
    }
    s = bridge_->CameraGetFarClipPlane(cameraObj, &farClip);
    if (s != Il2CppOk) {
        outReport->bridgeStatus = s;
        outReport->status = (s == Il2CppDestroyedObject)
            ? Il2CppStereoCoordinatorStatus::DestroyedObject
            : Il2CppStereoCoordinatorStatus::EyeRenderFailed;
        return outReport->status;
    }
    if (!std::isfinite(nearClip) || !std::isfinite(farClip) || nearClip <= 0.0f || farClip <= nearClip) {
        outReport->status = Il2CppStereoCoordinatorStatus::InvalidValue;
        return outReport->status;
    }
    outReport->nearClip = nearClip;
    outReport->farClip = farClip;

    void* originalTargetTexture = nullptr;
    s = bridge_->CameraGetTargetTexture(cameraObj, &originalTargetTexture);
    if (s != Il2CppOk) {
        outReport->bridgeStatus = s;
        outReport->status = (s == Il2CppDestroyedObject)
            ? Il2CppStereoCoordinatorStatus::DestroyedObject
            : Il2CppStereoCoordinatorStatus::EyeRenderFailed;
        return outReport->status;
    }

    Il2CppMat4 originalView{};
    if (request.viewMatrixRestoreMode == Il2CppMatrixRestoreMode::RestoreCapturedMatrix) {
        s = bridge_->CameraGetWorldToCameraMatrix(cameraObj, &originalView);
        if (s != Il2CppOk) {
            outReport->bridgeStatus = s;
            outReport->status = (s == Il2CppDestroyedObject)
                ? Il2CppStereoCoordinatorStatus::DestroyedObject
                : Il2CppStereoCoordinatorStatus::EyeRenderFailed;
            return outReport->status;
        }
        if (!IsFiniteMat4(originalView)) {
            outReport->status = Il2CppStereoCoordinatorStatus::InvalidValue;
            return outReport->status;
        }
    }

    Il2CppMat4 originalProj{};
    if (request.projectionMatrixRestoreMode == Il2CppMatrixRestoreMode::RestoreCapturedMatrix) {
        s = bridge_->CameraGetProjectionMatrix(cameraObj, &originalProj);
        if (s != Il2CppOk) {
            outReport->bridgeStatus = s;
            outReport->status = (s == Il2CppDestroyedObject)
                ? Il2CppStereoCoordinatorStatus::DestroyedObject
                : Il2CppStereoCoordinatorStatus::EyeRenderFailed;
            return outReport->status;
        }
        if (!IsFiniteMat4(originalProj)) {
            outReport->status = Il2CppStereoCoordinatorStatus::InvalidValue;
            return outReport->status;
        }
    }

    // 8. Transactional Left/Right eye execution with guaranteed rollback.
    bool targetDirty = false;
    bool viewDirty = false;
    bool projDirty = false;

    Il2CppStereoCoordinatorStatus renderStatus = PrepareAndRenderEye(
        cameraObj, cameraNativePtr, request.leftEye, leftRtNative, bridgeDiag,
        targetDirty, viewDirty, projDirty, outReport->leftEye, *outReport);

    if (renderStatus == Il2CppStereoCoordinatorStatus::Ok) {
        renderStatus = PrepareAndRenderEye(
            cameraObj, cameraNativePtr, request.rightEye, rightRtNative, bridgeDiag,
            targetDirty, viewDirty, projDirty, outReport->rightEye, *outReport);
    }

    // 9. Guaranteed rollback of all mutated camera properties.
    if (targetDirty || viewDirty || projDirty) {
        outReport->rollbackAttempted = true;
        ++diagnostics_.totalRollbacks;

        // Revalidate camera liveness before calling restore icalls so a camera destroyed
        // mid-frame never invokes icalls on a dead native pointer.
        void* postNativePtr = nullptr;
        Il2CppRuntimeStatus postRtStatus = Il2CppRuntimeStatus::Ok;
        const Il2CppStereoCoordinatorStatus postCamVal =
            ValidateManagedObject(cameraObj, cameraClass_, &postNativePtr, &postRtStatus);
        if (postCamVal != Il2CppStereoCoordinatorStatus::Ok || postNativePtr != cameraNativePtr) {
            outReport->cameraDestroyedMidFrame = true;
            outReport->restoredCleanly = false;
            outReport->restoreStatus = Il2CppDestroyedObject;
            outReport->runtimeStatus = postRtStatus;
            ++diagnostics_.totalMidFrameDestructions;
            InvalidateRigCache();
            if (renderStatus == Il2CppStereoCoordinatorStatus::Ok) {
                renderStatus = Il2CppStereoCoordinatorStatus::DestroyedObject;
            }
        } else {
            Il2CppStatus firstRestoreFailure = Il2CppOk;
            auto recordRestore = [&firstRestoreFailure](Il2CppStatus st) noexcept {
                if (st != Il2CppOk && firstRestoreFailure == Il2CppOk) {
                    firstRestoreFailure = st;
                }
            };

            if (viewDirty) {
                if (request.viewMatrixRestoreMode == Il2CppMatrixRestoreMode::ResetToAutomatic) {
                    recordRestore(bridge_->CameraResetWorldToCameraMatrix(cameraObj));
                } else {
                    recordRestore(bridge_->CameraSetWorldToCameraMatrix(cameraObj, &originalView));
                }
            }

            if (projDirty) {
                if (request.projectionMatrixRestoreMode == Il2CppMatrixRestoreMode::ResetToAutomatic) {
                    recordRestore(bridge_->CameraResetProjectionMatrix(cameraObj));
                } else {
                    recordRestore(bridge_->CameraSetProjectionMatrix(cameraObj, &originalProj));
                }
            }

            if (targetDirty) {
                void* restoreTarget = originalTargetTexture;
                if (restoreTarget != nullptr) {
                    void* origRtNative = nullptr;
                    Il2CppRuntimeStatus origRtStatus = Il2CppRuntimeStatus::Ok;
                    if (ValidateManagedObject(static_cast<Il2CppObject*>(restoreTarget),
                                              renderTextureClass_, &origRtNative, &origRtStatus) !=
                        Il2CppStereoCoordinatorStatus::Ok) {
                        // Original targetTexture was destroyed mid-frame: clear to null rather than dangling.
                        restoreTarget = nullptr;
                        recordRestore(Il2CppDestroyedObject);
                    }
                }
                recordRestore(bridge_->CameraSetTargetTexture(cameraObj, restoreTarget));
            }

            outReport->restoreStatus = firstRestoreFailure;
            outReport->restoredCleanly = (firstRestoreFailure == Il2CppOk);
            if (!outReport->restoredCleanly && renderStatus == Il2CppStereoCoordinatorStatus::Ok) {
                renderStatus = Il2CppStereoCoordinatorStatus::RollbackFailed;
            }
        }
    }

    if (outReport->leftEye.bridgeStatus != Il2CppOk && outReport->leftEye.bridgeStatus != Il2CppNotBound) {
        outReport->bridgeStatus = outReport->leftEye.bridgeStatus;
    } else if (outReport->rightEye.bridgeStatus != Il2CppOk && outReport->rightEye.bridgeStatus != Il2CppNotBound) {
        outReport->bridgeStatus = outReport->rightEye.bridgeStatus;
    } else if (renderStatus == Il2CppStereoCoordinatorStatus::Ok) {
        outReport->bridgeStatus = Il2CppOk;
    }

    outReport->status = renderStatus;
    if (renderStatus == Il2CppStereoCoordinatorStatus::Ok) {
        ++diagnostics_.totalFramesSucceeded;
    }
    return renderStatus;
}

} // namespace ugevr::il2cpp
