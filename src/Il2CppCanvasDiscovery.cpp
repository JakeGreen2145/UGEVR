#include "Il2CppCanvasDiscovery.h"

#include <cmath>
#include <cstring>

namespace ugevr::il2cpp {
namespace {

enum class SubclassCheckResult : uint8_t {
    Match = 0,
    Mismatch = 1,
    ReadFault = 2,
};

SubclassCheckResult SafeCheckSubclass(
    const Il2CppRuntimeExports& exports,
    Il2CppObject* obj,
    Il2CppClass* targetClass) noexcept {
    if (!obj || !targetClass || !exports.object_get_class) {
        return SubclassCheckResult::Mismatch;
    }
    __try {
        Il2CppClass* cls = exports.object_get_class(obj);
        if (!cls) return SubclassCheckResult::Mismatch;
        if (cls == targetClass) return SubclassCheckResult::Match;
        if (exports.class_is_subclass_of) {
            return exports.class_is_subclass_of(cls, targetClass, false)
                ? SubclassCheckResult::Match
                : SubclassCheckResult::Mismatch;
        }
        if (!exports.class_get_parent) return SubclassCheckResult::Mismatch;
        Il2CppClass* current = exports.class_get_parent(cls);
        for (int depth = 0; current && depth < Il2CppRuntimeApi::kMaxInheritanceDepth; ++depth) {
            if (current == targetClass) return SubclassCheckResult::Match;
            Il2CppClass* next = exports.class_get_parent(current);
            if (next == current) break;
            current = next;
        }
        return SubclassCheckResult::Mismatch;
    } __except (GetExceptionCode() == EXCEPTION_ACCESS_VIOLATION ||
                GetExceptionCode() == EXCEPTION_IN_PAGE_ERROR ||
                GetExceptionCode() == EXCEPTION_DATATYPE_MISALIGNMENT
                    ? EXCEPTION_EXECUTE_HANDLER
                    : EXCEPTION_CONTINUE_SEARCH) {
        return SubclassCheckResult::ReadFault;
    }
}

void CopyWidePtrToAscii64(const wchar_t* src, int32_t len, char (&dst)[64]) noexcept {
    dst[0] = '\0';
    if (!src || len <= 0) return;
    int32_t out = 0;
    for (int32_t i = 0; i < len && out < 63; ++i) {
        const wchar_t ch = src[i];
        if (ch == L'\0') break;
        dst[out++] = (ch >= 0x20 && ch <= 0x7E) ? static_cast<char>(ch) : '?';
    }
    dst[out] = '\0';
}

Il2CppCanvasRenderMode ParseRenderMode(int32_t raw) noexcept {
    switch (raw) {
    case 0: return Il2CppCanvasRenderMode::ScreenSpaceOverlay;
    case 1: return Il2CppCanvasRenderMode::ScreenSpaceCamera;
    case 2: return Il2CppCanvasRenderMode::WorldSpace;
    default: return Il2CppCanvasRenderMode::Unknown;
    }
}

template <typename FnPtr>
FnPtr ResolveSingle(void* (*resolver)(const char*), const char* name) noexcept {
    if (!resolver || !name) return nullptr;
    void* fn = resolver(name);
    return fn ? reinterpret_cast<FnPtr>(fn) : nullptr;
}

} // namespace

const char* Il2CppCanvasDiscovery::StatusName(Il2CppCanvasStatus status) noexcept {
    switch (status) {
    case Il2CppCanvasStatus::Ok: return "Ok";
    case Il2CppCanvasStatus::NotInitialized: return "NotInitialized";
    case Il2CppCanvasStatus::InvalidArgument: return "InvalidArgument";
    case Il2CppCanvasStatus::MissingExport: return "MissingExport";
    case Il2CppCanvasStatus::InvalidObjectType: return "InvalidObjectType";
    case Il2CppCanvasStatus::DestroyedObject: return "DestroyedObject";
    case Il2CppCanvasStatus::ReadFault: return "ReadFault";
    case Il2CppCanvasStatus::NotOverlayCanvas: return "NotOverlayCanvas";
    case Il2CppCanvasStatus::NotRootCanvas: return "NotRootCanvas";
    case Il2CppCanvasStatus::UnmarshalledCamera: return "UnmarshalledCamera";
    case Il2CppCanvasStatus::CapacityReached: return "CapacityReached";
    case Il2CppCanvasStatus::MutationVerificationFailed: return "MutationVerificationFailed";
    case Il2CppCanvasStatus::NotAdapted: return "NotAdapted";
    default: return "Unknown";
    }
}

const char* Il2CppCanvasDiscovery::RenderModeName(Il2CppCanvasRenderMode mode) noexcept {
    switch (mode) {
    case Il2CppCanvasRenderMode::ScreenSpaceOverlay: return "ScreenSpaceOverlay";
    case Il2CppCanvasRenderMode::ScreenSpaceCamera: return "ScreenSpaceCamera";
    case Il2CppCanvasRenderMode::WorldSpace: return "WorldSpace";
    default: return "Unknown";
    }
}

void Il2CppCanvasDiscovery::FreeEntryGcHandles(AdaptedCanvasEntry& entry) noexcept {
    if (api_) {
        if (entry.canvasGcHandle != 0u) {
            (void)api_->FreeGcHandle(entry.canvasGcHandle);
        }
        if (entry.originalWorldCameraGcHandle != 0u) {
            (void)api_->FreeGcHandle(entry.originalWorldCameraGcHandle);
        }
    }
    entry.canvasGcHandle = 0u;
    entry.originalWorldCameraGcHandle = 0u;
}

Il2CppCanvasDiscovery::~Il2CppCanvasDiscovery() noexcept {
    (void)Reset();
    for (size_t i = 0u; i < adaptedHighWater_; ++i) {
        if (adapted_[i].occupied) {
            FreeEntryGcHandles(adapted_[i]);
            adapted_[i] = {};
        }
    }
    adaptedHighWater_ = 0u;
}

Il2CppCanvasStatus Il2CppCanvasDiscovery::Reset() noexcept {
    if (initialized_) {
        const Il2CppCanvasStatus restoreSt = RestoreAll(nullptr);
        if (restoreSt != Il2CppCanvasStatus::Ok) {
            // Preserve initialized state, icalls, and un-restored entries so caller can retry safely.
            return restoreSt;
        }
    } else {
        for (size_t i = 0u; i < adaptedHighWater_; ++i) {
            if (adapted_[i].occupied) {
                FreeEntryGcHandles(adapted_[i]);
                adapted_[i] = {};
            }
        }
    }

    api_ = nullptr;
    marshalNativeObject_ = nullptr;
    marshalUser_ = nullptr;
    canvasClass_ = nullptr;
    cameraClass_ = nullptr;
    initialized_ = false;
    hasAnyGetter_ = false;
    hasStringsCapability_ = false;
    adaptedHighWater_ = 0u;
    diagnostics_ = {};
    getRenderMode_ = nullptr;
    setRenderMode_ = nullptr;
    getWorldCamera_ = nullptr;
    setWorldCamera_ = nullptr;
    getPlaneDistance_ = nullptr;
    setPlaneDistance_ = nullptr;
    getIsRootCanvas_ = nullptr;
    getIsActiveAndEnabled_ = nullptr;
    getObjectName_ = nullptr;
    return Il2CppCanvasStatus::Ok;
}

Il2CppCanvasStatus Il2CppCanvasDiscovery::Initialize(
    Il2CppRuntimeApi& runtimeApi,
    Il2CppCanvasMarshalObjectFn marshalNativeObject,
    void* marshalUser) noexcept {
    const Il2CppCanvasStatus resetSt = Reset();
    if (resetSt != Il2CppCanvasStatus::Ok) {
        return resetSt;
    }

    if (!runtimeApi.IsInitialized() || !runtimeApi.Module()) {
        return Il2CppCanvasStatus::NotInitialized;
    }

    auto resolver = reinterpret_cast<ResolveIcallFn>(GetProcAddress(runtimeApi.Module(), "il2cpp_resolve_icall"));
    diagnostics_.hasResolveIcallExport = (resolver != nullptr);
    diagnostics_.hasMarshalCallback = (marshalNativeObject != nullptr);
    diagnostics_.hasGcHandles = HasCapability(runtimeApi.Capabilities(), Il2CppRuntimeCapabilities::GcHandles);

    (void)runtimeApi.FindClass("UnityEngine", "Canvas", &canvasClass_, "UnityEngine.UIModule", false);
    (void)runtimeApi.FindClass("UnityEngine", "Camera", &cameraClass_, "UnityEngine.CoreModule", false);
    diagnostics_.hasCanvasClass = (canvasClass_ != nullptr);
    diagnostics_.hasCameraClass = (cameraClass_ != nullptr);

    if (!resolver) {
        canvasClass_ = nullptr;
        cameraClass_ = nullptr;
        return Il2CppCanvasStatus::MissingExport;
    }

    static constexpr const char* kDirectProbes[] = {
        "UnityEngine.Canvas::get_renderMode",
        "UnityEngine.Canvas::set_renderMode",
        "UnityEngine.Canvas::get_worldCamera",
        "UnityEngine.Canvas::set_worldCamera",
        "UnityEngine.Canvas::get_planeDistance",
        "UnityEngine.Canvas::set_planeDistance",
        "UnityEngine.Canvas::get_isRootCanvas",
    };
    static constexpr const char* kMarshalledProbes[] = {
        "UnityEngine.Canvas::get_renderMode_Injected",
        "UnityEngine.Canvas::set_renderMode_Injected",
        "UnityEngine.Canvas::get_worldCamera_Injected",
        "UnityEngine.Canvas::set_worldCamera_Injected",
        "UnityEngine.Canvas::get_planeDistance_Injected",
        "UnityEngine.Canvas::set_planeDistance_Injected",
        "UnityEngine.Canvas::get_isRootCanvas_Injected",
    };

    constexpr size_t kProbeCount = 7u;
    void* directPtrs[kProbeCount]{};
    uint32_t directHits = 0u;
    for (size_t i = 0u; i < kProbeCount; ++i) {
        directPtrs[i] = resolver(kDirectProbes[i]);
        if (directPtrs[i] != nullptr) ++directHits;
    }
    void* marshalledPtrs[kProbeCount]{};
    uint32_t marshalledHits = 0u;
    for (size_t i = 0u; i < kProbeCount; ++i) {
        marshalledPtrs[i] = resolver(kMarshalledProbes[i]);
        if (marshalledPtrs[i] != nullptr) ++marshalledHits;
    }

    if (directHits == 0u && marshalledHits == 0u) {
        diagnostics_.abiMode = Il2CppCanvasAbiMode::Unknown;
        canvasClass_ = nullptr;
        cameraClass_ = nullptr;
        return Il2CppCanvasStatus::MissingExport;
    }

    const bool marshalled = marshalledHits > directHits;
    diagnostics_.abiMode = marshalled
        ? Il2CppCanvasAbiMode::Marshalled6000
        : Il2CppCanvasAbiMode::Direct2018To2023;

    void* const* selectedPtrs = marshalled ? marshalledPtrs : directPtrs;
    getRenderMode_ = reinterpret_cast<GetInt32Fn>(selectedPtrs[0]);
    setRenderMode_ = reinterpret_cast<SetInt32Fn>(selectedPtrs[1]);
    getWorldCamera_ = reinterpret_cast<GetPtrFn>(selectedPtrs[2]);
    setWorldCamera_ = reinterpret_cast<SetPtrFn>(selectedPtrs[3]);
    getPlaneDistance_ = reinterpret_cast<GetFloatFn>(selectedPtrs[4]);
    setPlaneDistance_ = reinterpret_cast<SetFloatFn>(selectedPtrs[5]);
    getIsRootCanvas_ = reinterpret_cast<GetBoolByteFn>(selectedPtrs[6]);
    getIsActiveAndEnabled_ = ResolveSingle<GetBoolByteFn>(
        resolver, marshalled ? "UnityEngine.Behaviour::get_isActiveAndEnabled_Injected" : "UnityEngine.Behaviour::get_isActiveAndEnabled");
    getObjectName_ = ResolveSingle<GetStringFn>(
        resolver, marshalled ? "UnityEngine.Object::GetName_Injected" : "UnityEngine.Object::GetName");

    diagnostics_.hasGetRenderMode = (getRenderMode_ != nullptr);
    diagnostics_.hasSetRenderMode = (setRenderMode_ != nullptr);
    diagnostics_.hasGetWorldCamera = (getWorldCamera_ != nullptr);
    diagnostics_.hasSetWorldCamera = (setWorldCamera_ != nullptr);
    diagnostics_.hasGetPlaneDistance = (getPlaneDistance_ != nullptr);
    diagnostics_.hasSetPlaneDistance = (setPlaneDistance_ != nullptr);
    diagnostics_.hasGetIsRootCanvas = (getIsRootCanvas_ != nullptr);
    diagnostics_.hasGetIsActiveAndEnabled = (getIsActiveAndEnabled_ != nullptr);
    diagnostics_.hasGetObjectName = (getObjectName_ != nullptr);

    uint32_t count = 0u;
    if (getRenderMode_) ++count;
    if (setRenderMode_) ++count;
    if (getWorldCamera_) ++count;
    if (setWorldCamera_) ++count;
    if (getPlaneDistance_) ++count;
    if (setPlaneDistance_) ++count;
    if (getIsRootCanvas_) ++count;
    if (getIsActiveAndEnabled_) ++count;
    if (getObjectName_) ++count;
    diagnostics_.resolvedIcallCount = count;

    diagnostics_.supportsOverlayAdaptation =
        diagnostics_.hasCanvasClass &&
        diagnostics_.hasCameraClass &&
        getRenderMode_ != nullptr &&
        setRenderMode_ != nullptr &&
        getWorldCamera_ != nullptr &&
        setWorldCamera_ != nullptr;

    api_ = &runtimeApi;
    marshalNativeObject_ = marshalNativeObject;
    marshalUser_ = marshalUser;
    hasAnyGetter_ =
        getRenderMode_ != nullptr || getWorldCamera_ != nullptr ||
        getPlaneDistance_ != nullptr || getIsRootCanvas_ != nullptr ||
        getIsActiveAndEnabled_ != nullptr || getObjectName_ != nullptr;
    hasStringsCapability_ = HasCapability(runtimeApi.Capabilities(), Il2CppRuntimeCapabilities::Strings);
    initialized_ = true;
    diagnostics_.initialized = true;
    return Il2CppCanvasStatus::Ok;
}

Il2CppCanvasStatus Il2CppCanvasDiscovery::ValidateManagedObject(
    Il2CppObject* obj,
    Il2CppClass* requiredClass,
    void** outNativePtr) noexcept {
    if (outNativePtr) *outNativePtr = nullptr;
    if (!obj) return Il2CppCanvasStatus::InvalidArgument;
    if (!api_) return Il2CppCanvasStatus::NotInitialized;

    void* nativePtr = nullptr;
    const Il2CppRuntimeStatus ptrStatus = api_->TryReadCachedNativePtr(obj, &nativePtr);
    if (ptrStatus == Il2CppRuntimeStatus::ReadFault) {
        ++diagnostics_.readFaults;
        return Il2CppCanvasStatus::ReadFault;
    }
    if (ptrStatus == Il2CppRuntimeStatus::DestroyedObject) {
        return Il2CppCanvasStatus::DestroyedObject;
    }
    if (ptrStatus != Il2CppRuntimeStatus::Ok || !nativePtr) {
        return Il2CppCanvasStatus::InvalidObjectType;
    }

    // Fail closed when required UnityEngine.Canvas / UnityEngine.Camera class metadata is missing.
    if (!requiredClass) {
        return Il2CppCanvasStatus::InvalidObjectType;
    }

    const SubclassCheckResult sub = SafeCheckSubclass(api_->Exports(), obj, requiredClass);
    if (sub == SubclassCheckResult::ReadFault) {
        ++diagnostics_.readFaults;
        return Il2CppCanvasStatus::ReadFault;
    }
    if (sub != SubclassCheckResult::Match) {
        return Il2CppCanvasStatus::InvalidObjectType;
    }

    if (outNativePtr) *outNativePtr = nativePtr;
    return Il2CppCanvasStatus::Ok;
}

Il2CppCanvasStatus Il2CppCanvasDiscovery::ValidateLiveNativePtr(
    Il2CppObject* obj,
    void* expectedNativePtr) noexcept {
    if (!obj || !expectedNativePtr) return Il2CppCanvasStatus::InvalidArgument;
    if (!api_) return Il2CppCanvasStatus::NotInitialized;

    void* nativePtr = nullptr;
    const Il2CppRuntimeStatus ptrStatus = api_->TryReadCachedNativePtr(obj, &nativePtr);
    if (ptrStatus == Il2CppRuntimeStatus::ReadFault) {
        ++diagnostics_.readFaults;
        return Il2CppCanvasStatus::ReadFault;
    }
    if (ptrStatus == Il2CppRuntimeStatus::DestroyedObject) {
        return Il2CppCanvasStatus::DestroyedObject;
    }
    if (ptrStatus != Il2CppRuntimeStatus::Ok || nativePtr != expectedNativePtr) {
        return Il2CppCanvasStatus::DestroyedObject;
    }
    return Il2CppCanvasStatus::Ok;
}

void* Il2CppCanvasDiscovery::CallTargetForValidated(Il2CppObject* managedObj, void* nativePtr) const noexcept {
    return (diagnostics_.abiMode == Il2CppCanvasAbiMode::Marshalled6000)
        ? nativePtr
        : static_cast<void*>(managedObj);
}

int32_t Il2CppCanvasDiscovery::FindAdaptedIndex(Il2CppObject* canvasObj, void* canvasNativePtr) const noexcept {
    if (diagnostics_.adaptedCanvasCount == 0u) return -1;
    for (size_t i = 0u; i < adaptedHighWater_; ++i) {
        if (!adapted_[i].occupied) continue;
        if (adapted_[i].canvasObject == canvasObj ||
            (canvasNativePtr != nullptr && adapted_[i].canvasNativePtr == canvasNativePtr)) {
            return static_cast<int32_t>(i);
        }
    }
    return -1;
}

int32_t Il2CppCanvasDiscovery::FindAdaptedOrFreeSlot(
    Il2CppObject* canvasObj,
    void* canvasNativePtr,
    int32_t* outFreeIdx) const noexcept {
    int32_t freeIdx = -1;
    for (size_t i = 0u; i < adaptedHighWater_; ++i) {
        if (!adapted_[i].occupied) {
            if (freeIdx < 0) freeIdx = static_cast<int32_t>(i);
            continue;
        }
        if (adapted_[i].canvasObject == canvasObj ||
            (canvasNativePtr != nullptr && adapted_[i].canvasNativePtr == canvasNativePtr)) {
            if (outFreeIdx) *outFreeIdx = freeIdx;
            return static_cast<int32_t>(i);
        }
    }
    if (freeIdx < 0 && adaptedHighWater_ < kMaxAdaptedCanvases) {
        freeIdx = static_cast<int32_t>(adaptedHighWater_);
    }
    if (outFreeIdx) *outFreeIdx = freeIdx;
    return -1;
}

Il2CppCanvasStatus Il2CppCanvasDiscovery::Inspect(
    Il2CppObject* canvasObject,
    Il2CppCanvasInfo* outInfo) noexcept {
    if (!outInfo) return Il2CppCanvasStatus::InvalidArgument;
    *outInfo = {};
    if (!initialized_ || !api_) return Il2CppCanvasStatus::NotInitialized;

    if (!hasAnyGetter_) return Il2CppCanvasStatus::MissingExport;

    void* canvasNative = nullptr;
    const Il2CppCanvasStatus valSt = ValidateManagedObject(canvasObject, canvasClass_, &canvasNative);
    if (valSt != Il2CppCanvasStatus::Ok) return valSt;

    ++diagnostics_.totalInspections;
    void* callTarget = CallTargetForValidated(canvasObject, canvasNative);

    outInfo->managedObject = canvasObject;
    outInfo->nativePtr = canvasNative;
    outInfo->isCurrentlyAdapted = (FindAdaptedIndex(canvasObject, canvasNative) >= 0);

    if (getRenderMode_) {
        outInfo->renderMode = ParseRenderMode(getRenderMode_(callTarget));
        outInfo->hasRenderMode = true;
    }
    if (getWorldCamera_) {
        void* rawCam = getWorldCamera_(callTarget);
        outInfo->hasWorldCamera = true;
        if (rawCam != nullptr) {
            if (diagnostics_.abiMode == Il2CppCanvasAbiMode::Marshalled6000) {
                outInfo->worldCameraNativePtr = rawCam;
                if (marshalNativeObject_) {
                    Il2CppObject* camObj = marshalNativeObject_(rawCam, marshalUser_);
                    void* verifiedNative = nullptr;
                    if (camObj &&
                        ValidateManagedObject(camObj, cameraClass_, &verifiedNative) == Il2CppCanvasStatus::Ok &&
                        verifiedNative == rawCam) {
                        outInfo->worldCameraManaged = camObj;
                    }
                }
            } else {
                auto* camObj = static_cast<Il2CppObject*>(rawCam);
                void* camNative = nullptr;
                if (ValidateManagedObject(camObj, cameraClass_, &camNative) == Il2CppCanvasStatus::Ok) {
                    outInfo->worldCameraManaged = camObj;
                    outInfo->worldCameraNativePtr = camNative;
                }
            }
        }
    }
    if (getPlaneDistance_) {
        outInfo->planeDistance = getPlaneDistance_(callTarget);
        outInfo->hasPlaneDistance = true;
    }
    if (getIsRootCanvas_) {
        outInfo->isRootCanvas = (getIsRootCanvas_(callTarget) != 0u);
        outInfo->hasIsRootCanvas = true;
    }
    if (getIsActiveAndEnabled_) {
        outInfo->isActiveAndEnabled = (getIsActiveAndEnabled_(callTarget) != 0u);
        outInfo->hasIsActiveAndEnabled = true;
    }
    if (getObjectName_ && hasStringsCapability_) {
        Il2CppString* nameStr = getObjectName_(callTarget);
        if (nameStr) {
            const auto& exports = api_->Exports();
            const int32_t len = exports.string_length(nameStr);
            if (len > 0) {
                CopyWidePtrToAscii64(exports.string_chars(nameStr), len, outInfo->name);
            }
        }
    }

    return Il2CppCanvasStatus::Ok;
}

Il2CppCanvasStatus Il2CppCanvasDiscovery::ConvertOverlayToCamera(
    Il2CppObject* canvasObject,
    Il2CppObject* uiCameraObject,
    float optionalPlaneDistance) noexcept {
    if (!initialized_ || !api_) return Il2CppCanvasStatus::NotInitialized;
    if (!diagnostics_.supportsOverlayAdaptation) return Il2CppCanvasStatus::MissingExport;

    const bool wantPlaneDistance = (optionalPlaneDistance != 0.0f);
    if (wantPlaneDistance) {
        if (!std::isfinite(optionalPlaneDistance) || optionalPlaneDistance <= 0.0f) {
            return Il2CppCanvasStatus::InvalidArgument;
        }
        if (!getPlaneDistance_ || !setPlaneDistance_) {
            return Il2CppCanvasStatus::MissingExport;
        }
    }

    // Validate BOTH Canvas and UI Camera before any mutation.
    void* canvasNative = nullptr;
    const Il2CppCanvasStatus canvasVal = ValidateManagedObject(canvasObject, canvasClass_, &canvasNative);
    if (canvasVal != Il2CppCanvasStatus::Ok) return canvasVal;

    void* uiCamNative = nullptr;
    const Il2CppCanvasStatus camVal = ValidateManagedObject(uiCameraObject, cameraClass_, &uiCamNative);
    if (camVal != Il2CppCanvasStatus::Ok) return camVal;

    void* canvasTarget = CallTargetForValidated(canvasObject, canvasNative);
    void* uiCamTarget = CallTargetForValidated(uiCameraObject, uiCamNative);

    // Single-pass lookup: find existing adapted entry or first free tracking slot.
    int32_t freeIdx = -1;
    const int32_t existingIdx = FindAdaptedOrFreeSlot(canvasObject, canvasNative, &freeIdx);
    if (existingIdx >= 0) {
        AdaptedCanvasEntry& existing = adapted_[static_cast<size_t>(existingIdx)];
        if (wantPlaneDistance && !existing.modifiedPlaneDistance) {
            existing.originalPlaneDistance = getPlaneDistance_(canvasTarget);
            existing.modifiedPlaneDistance = true;
        }
        setWorldCamera_(canvasTarget, uiCamTarget);
        setRenderMode_(canvasTarget, static_cast<int32_t>(Il2CppCanvasRenderMode::ScreenSpaceCamera));
        if (wantPlaneDistance) {
            setPlaneDistance_(canvasTarget, optionalPlaneDistance);
        }
        const Il2CppCanvasStatus postVal = ValidateLiveNativePtr(canvasObject, canvasNative);
        if (postVal != Il2CppCanvasStatus::Ok) {
            FreeEntryGcHandles(existing);
            existing = {};
            if (diagnostics_.adaptedCanvasCount > 0u) --diagnostics_.adaptedCanvasCount;
            ++diagnostics_.destroyedCanvasSkips;
            return (postVal == Il2CppCanvasStatus::ReadFault)
                ? Il2CppCanvasStatus::ReadFault
                : Il2CppCanvasStatus::DestroyedObject;
        }
        if (ParseRenderMode(getRenderMode_(canvasTarget)) != Il2CppCanvasRenderMode::ScreenSpaceCamera ||
            getWorldCamera_(canvasTarget) == nullptr) {
            bool skippedCanvas = false;
            bool skippedCamera = false;
            (void)RestoreEntry(existing, skippedCanvas, skippedCamera);
            ++diagnostics_.totalRollbackFailures;
            return Il2CppCanvasStatus::MutationVerificationFailed;
        }
        return Il2CppCanvasStatus::Ok;
    }

    // Require a free tracking slot BEFORE mutating any Unity Canvas state.
    if (freeIdx < 0) {
        return Il2CppCanvasStatus::CapacityReached;
    }

    // Only adapt root ScreenSpaceOverlay canvases.
    if (getIsRootCanvas_ && getIsRootCanvas_(canvasTarget) == 0u) {
        return Il2CppCanvasStatus::NotRootCanvas;
    }
    const Il2CppCanvasRenderMode origMode = ParseRenderMode(getRenderMode_(canvasTarget));
    if (origMode != Il2CppCanvasRenderMode::ScreenSpaceOverlay) {
        return Il2CppCanvasStatus::NotOverlayCanvas;
    }

    // Capture original worldCamera BEFORE any mutation, ensuring we can safely revalidate it on restore.
    void* rawOrigCam = getWorldCamera_(canvasTarget);
    Il2CppObject* origCamManaged = nullptr;
    void* origCamNative = nullptr;
    bool hadOrigCam = false;
    if (rawOrigCam != nullptr) {
        hadOrigCam = true;
        if (diagnostics_.abiMode == Il2CppCanvasAbiMode::Marshalled6000) {
            if (!marshalNativeObject_) {
                return Il2CppCanvasStatus::UnmarshalledCamera;
            }
            Il2CppObject* marshalledCam = marshalNativeObject_(rawOrigCam, marshalUser_);
            void* verifiedNative = nullptr;
            if (!marshalledCam ||
                ValidateManagedObject(marshalledCam, cameraClass_, &verifiedNative) != Il2CppCanvasStatus::Ok ||
                verifiedNative != rawOrigCam) {
                return Il2CppCanvasStatus::UnmarshalledCamera;
            }
            origCamManaged = marshalledCam;
            origCamNative = verifiedNative;
        } else {
            auto* camObj = static_cast<Il2CppObject*>(rawOrigCam);
            void* camNative = nullptr;
            const Il2CppCanvasStatus origCamSt = ValidateManagedObject(camObj, cameraClass_, &camNative);
            if (origCamSt == Il2CppCanvasStatus::ReadFault) return Il2CppCanvasStatus::ReadFault;
            if (origCamSt == Il2CppCanvasStatus::Ok) {
                origCamManaged = camObj;
                origCamNative = camNative;
            } else {
                // Pre-existing worldCamera is already destroyed -> safe to restore as null later.
                hadOrigCam = false;
            }
        }
    }

    const float origPlaneDistance = wantPlaneDistance ? getPlaneDistance_(canvasTarget) : 0.0f;

    // Record restoration intent BEFORE invoking any setter icalls.
    const size_t slotIdx = static_cast<size_t>(freeIdx);
    if (slotIdx >= adaptedHighWater_) {
        adaptedHighWater_ = slotIdx + 1u;
    }
    AdaptedCanvasEntry& entry = adapted_[slotIdx];
    entry = {};
    entry.occupied = true;
    entry.canvasObject = canvasObject;
    entry.canvasNativePtr = canvasNative;
    entry.originalRenderMode = origMode;
    entry.originalWorldCameraObject = origCamManaged;
    entry.originalWorldCameraNativePtr = origCamNative;
    entry.hadOriginalWorldCamera = hadOrigCam;
    entry.modifiedPlaneDistance = wantPlaneDistance;
    entry.originalPlaneDistance = origPlaneDistance;

    if (diagnostics_.hasGcHandles) {
        (void)api_->CreateGcHandle(canvasObject, Il2CppGcHandleKind::Strong, &entry.canvasGcHandle);
        if (origCamManaged != nullptr) {
            (void)api_->CreateGcHandle(origCamManaged, Il2CppGcHandleKind::Strong, &entry.originalWorldCameraGcHandle);
        }
    }
    ++diagnostics_.adaptedCanvasCount;

    // Apply mutations: bind camera, switch to ScreenSpaceCamera, optionally set planeDistance.
    setWorldCamera_(canvasTarget, uiCamTarget);
    setRenderMode_(canvasTarget, static_cast<int32_t>(Il2CppCanvasRenderMode::ScreenSpaceCamera));
    if (wantPlaneDistance) {
        setPlaneDistance_(canvasTarget, optionalPlaneDistance);
    }

    // Verify canvas survived and took the ScreenSpaceCamera transition; roll back on failure.
    const Il2CppCanvasStatus postVal = ValidateLiveNativePtr(canvasObject, canvasNative);
    if (postVal != Il2CppCanvasStatus::Ok) {
        FreeEntryGcHandles(entry);
        entry = {};
        if (diagnostics_.adaptedCanvasCount > 0u) --diagnostics_.adaptedCanvasCount;
        ++diagnostics_.destroyedCanvasSkips;
        return (postVal == Il2CppCanvasStatus::ReadFault)
            ? Il2CppCanvasStatus::ReadFault
            : Il2CppCanvasStatus::DestroyedObject;
    }

    if (ParseRenderMode(getRenderMode_(canvasTarget)) != Il2CppCanvasRenderMode::ScreenSpaceCamera ||
        getWorldCamera_(canvasTarget) == nullptr) {
        bool skippedCanvas = false;
        bool skippedCamera = false;
        (void)RestoreEntry(entry, skippedCanvas, skippedCamera);
        ++diagnostics_.totalRollbackFailures;
        return Il2CppCanvasStatus::MutationVerificationFailed;
    }

    ++diagnostics_.totalAdaptations;
    return Il2CppCanvasStatus::Ok;
}

Il2CppCanvasStatus Il2CppCanvasDiscovery::RestoreEntry(
    AdaptedCanvasEntry& entry,
    bool& outSkippedDestroyedCanvas,
    bool& outSkippedDestroyedCamera) noexcept {
    outSkippedDestroyedCanvas = false;
    outSkippedDestroyedCamera = false;

    if (!entry.occupied) return Il2CppCanvasStatus::Ok;

    Il2CppObject* validatedCanvasObj = nullptr;
    auto resolveLiveCanvasTarget = [&](void** outTarget) noexcept -> Il2CppCanvasStatus {
        *outTarget = nullptr;
        Il2CppObject* canvasObj = entry.canvasObject;
        if (entry.canvasGcHandle != 0u) {
            Il2CppObject* target = nullptr;
            if (api_->GetGcHandleTarget(entry.canvasGcHandle, &target) == Il2CppRuntimeStatus::Ok && target) {
                canvasObj = target;
            }
        }
        if (validatedCanvasObj != nullptr && canvasObj == validatedCanvasObj) {
            const Il2CppCanvasStatus liveSt = ValidateLiveNativePtr(canvasObj, entry.canvasNativePtr);
            if (liveSt != Il2CppCanvasStatus::Ok) {
                return (liveSt == Il2CppCanvasStatus::ReadFault)
                    ? Il2CppCanvasStatus::ReadFault
                    : Il2CppCanvasStatus::DestroyedObject;
            }
            *outTarget = CallTargetForValidated(canvasObj, entry.canvasNativePtr);
            return Il2CppCanvasStatus::Ok;
        }
        void* currentCanvasNative = nullptr;
        const Il2CppCanvasStatus valSt = ValidateManagedObject(canvasObj, canvasClass_, &currentCanvasNative);
        if (valSt != Il2CppCanvasStatus::Ok || currentCanvasNative != entry.canvasNativePtr) {
            return (valSt == Il2CppCanvasStatus::ReadFault)
                ? Il2CppCanvasStatus::ReadFault
                : Il2CppCanvasStatus::DestroyedObject;
        }
        validatedCanvasObj = canvasObj;
        *outTarget = CallTargetForValidated(canvasObj, currentCanvasNative);
        return Il2CppCanvasStatus::Ok;
    };

    auto finalizeDestroyedCanvas = [&](Il2CppCanvasStatus st) noexcept -> Il2CppCanvasStatus {
        outSkippedDestroyedCanvas = true;
        ++diagnostics_.destroyedCanvasSkips;
        FreeEntryGcHandles(entry);
        entry = {};
        if (diagnostics_.adaptedCanvasCount > 0u) --diagnostics_.adaptedCanvasCount;
        return (st == Il2CppCanvasStatus::ReadFault)
            ? Il2CppCanvasStatus::ReadFault
            : Il2CppCanvasStatus::Ok;
    };

    // Revalidate canvas liveness BEFORE EACH individual setter write so mid-restore
    // destruction never passes a stale target to subsequent setters.
    void* canvasTarget = nullptr;
    if (entry.modifiedPlaneDistance && setPlaneDistance_) {
        const Il2CppCanvasStatus st = resolveLiveCanvasTarget(&canvasTarget);
        if (st != Il2CppCanvasStatus::Ok) return finalizeDestroyedCanvas(st);
        setPlaneDistance_(canvasTarget, entry.originalPlaneDistance);
    }

    if (setRenderMode_) {
        const Il2CppCanvasStatus st = resolveLiveCanvasTarget(&canvasTarget);
        if (st != Il2CppCanvasStatus::Ok) return finalizeDestroyedCanvas(st);
        setRenderMode_(canvasTarget, static_cast<int32_t>(entry.originalRenderMode));
    }

    void* expectedRestoredCamTarget = nullptr;
    if (setWorldCamera_) {
        const Il2CppCanvasStatus st = resolveLiveCanvasTarget(&canvasTarget);
        if (st != Il2CppCanvasStatus::Ok) return finalizeDestroyedCanvas(st);

        void* restoreCamTarget = nullptr;
        if (entry.hadOriginalWorldCamera && entry.originalWorldCameraObject != nullptr) {
            Il2CppObject* origCamObj = entry.originalWorldCameraObject;
            if (entry.originalWorldCameraGcHandle != 0u) {
                Il2CppObject* target = nullptr;
                if (api_->GetGcHandleTarget(entry.originalWorldCameraGcHandle, &target) == Il2CppRuntimeStatus::Ok && target) {
                    origCamObj = target;
                }
            }
            void* currentCamNative = nullptr;
            if (ValidateManagedObject(origCamObj, cameraClass_, &currentCamNative) == Il2CppCanvasStatus::Ok &&
                currentCamNative == entry.originalWorldCameraNativePtr) {
                restoreCamTarget = CallTargetForValidated(origCamObj, currentCamNative);
            } else {
                outSkippedDestroyedCamera = true;
                ++diagnostics_.destroyedCameraSkips;
                restoreCamTarget = nullptr;
            }
        }
        expectedRestoredCamTarget = restoreCamTarget;
        setWorldCamera_(canvasTarget, restoreCamTarget);
    }

    // Revalidate canvas liveness before readback verification.
    {
        const Il2CppCanvasStatus st = resolveLiveCanvasTarget(&canvasTarget);
        if (st != Il2CppCanvasStatus::Ok) return finalizeDestroyedCanvas(st);
    }

    // Verify restored properties stuck before clearing entry; retain entry for retry on mismatch.
    bool verified = true;
    if (getRenderMode_ && ParseRenderMode(getRenderMode_(canvasTarget)) != entry.originalRenderMode) {
        verified = false;
    }
    if (verified && getWorldCamera_ && getWorldCamera_(canvasTarget) != expectedRestoredCamTarget) {
        verified = false;
    }
    if (verified && entry.modifiedPlaneDistance && getPlaneDistance_ &&
        std::fabs(getPlaneDistance_(canvasTarget) - entry.originalPlaneDistance) > 1e-3f) {
        verified = false;
    }

    if (!verified) {
        ++diagnostics_.totalRollbackFailures;
        return Il2CppCanvasStatus::MutationVerificationFailed;
    }

    FreeEntryGcHandles(entry);
    entry = {};
    if (diagnostics_.adaptedCanvasCount > 0u) --diagnostics_.adaptedCanvasCount;
    ++diagnostics_.totalRestorations;
    return Il2CppCanvasStatus::Ok;
}

Il2CppCanvasStatus Il2CppCanvasDiscovery::RestoreCanvas(
    Il2CppObject* canvasObject,
    bool* outSkippedDestroyedCamera) noexcept {
    if (outSkippedDestroyedCamera) *outSkippedDestroyedCamera = false;
    if (!initialized_ || !api_) return Il2CppCanvasStatus::NotInitialized;
    if (!canvasObject) return Il2CppCanvasStatus::InvalidArgument;

    // Look up by managed pointer first (even if canvas was destroyed, we still find & clean up its entry!).
    void* currentNative = nullptr;
    const Il2CppRuntimeStatus ptrSt = api_->TryReadCachedNativePtr(canvasObject, &currentNative);
    if (ptrSt == Il2CppRuntimeStatus::ReadFault) {
        ++diagnostics_.readFaults;
        return Il2CppCanvasStatus::ReadFault;
    }
    const int32_t idx = FindAdaptedIndex(canvasObject, currentNative);
    if (idx < 0) return Il2CppCanvasStatus::NotAdapted;

    bool skippedCanvas = false;
    bool skippedCamera = false;
    const Il2CppCanvasStatus st = RestoreEntry(adapted_[static_cast<size_t>(idx)], skippedCanvas, skippedCamera);
    if (outSkippedDestroyedCamera) *outSkippedDestroyedCamera = skippedCamera;
    return st;
}

Il2CppCanvasStatus Il2CppCanvasDiscovery::RestoreAll(Il2CppCanvasRestoreSummary* outSummary) noexcept {
    Il2CppCanvasRestoreSummary summary{};
    if (!initialized_ || !api_) {
        if (outSummary) *outSummary = summary;
        return Il2CppCanvasStatus::NotInitialized;
    }

    if (diagnostics_.adaptedCanvasCount == 0u) {
        if (outSummary) *outSummary = summary;
        return Il2CppCanvasStatus::Ok;
    }

    Il2CppCanvasStatus firstFailure = Il2CppCanvasStatus::Ok;
    for (size_t i = 0u; i < adaptedHighWater_; ++i) {
        if (!adapted_[i].occupied) continue;
        ++summary.attemptedCount;
        bool skippedCanvas = false;
        bool skippedCamera = false;
        const Il2CppCanvasStatus st = RestoreEntry(adapted_[i], skippedCanvas, skippedCamera);
        if (st != Il2CppCanvasStatus::Ok) {
            ++summary.faultCount;
            if (firstFailure == Il2CppCanvasStatus::Ok) firstFailure = st;
        } else if (skippedCanvas) {
            ++summary.skippedDestroyedCanvases;
        } else {
            ++summary.restoredCount;
            if (skippedCamera) ++summary.skippedDestroyedCameras;
        }
    }

    while (adaptedHighWater_ > 0u && !adapted_[adaptedHighWater_ - 1u].occupied) {
        --adaptedHighWater_;
    }

    if (outSummary) *outSummary = summary;
    return firstFailure;
}

} // namespace ugevr::il2cpp
