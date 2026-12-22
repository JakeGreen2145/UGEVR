#include "Il2CppAudioListenerBridge.h"

#include <cmath>
#include <cstring>

namespace ugevr::il2cpp {
namespace {

constexpr float kUnitQuatNormSqTolerance = 0.004f;
constexpr float kPosVerifyTolerance = 1e-3f;
constexpr float kQuatVerifyDotMin = 0.999f;

template <typename FnPtr>
FnPtr ResolveSingle(void* (*resolver)(const char*), const char* name) noexcept {
    if (!resolver || !name) return nullptr;
    void* fn = resolver(name);
    return fn ? reinterpret_cast<FnPtr>(fn) : nullptr;
}

int SehFilter(unsigned long code) noexcept {
    return (code == EXCEPTION_ACCESS_VIOLATION ||
            code == EXCEPTION_IN_PAGE_ERROR ||
            code == EXCEPTION_DATATYPE_MISALIGNMENT)
        ? EXCEPTION_EXECUTE_HANDLER
        : EXCEPTION_CONTINUE_SEARCH;
}

bool SehReadObjectClass(
    Il2CppClass* (*getClassFn)(Il2CppObject*),
    Il2CppObject* obj,
    Il2CppClass** outClass) noexcept {
    *outClass = nullptr;
    __try {
        *outClass = getClassFn(obj);
        return true;
    } __except (SehFilter(GetExceptionCode())) {
        *outClass = nullptr;
        return false;
    }
}

bool SehFindObjects2(
    Il2CppArray* (*fn)(Il2CppObject*, uint8_t),
    Il2CppObject* typeObj,
    Il2CppArray** outArr) noexcept {
    *outArr = nullptr;
    __try {
        *outArr = fn(typeObj, 0u);
        return true;
    } __except (SehFilter(GetExceptionCode())) {
        *outArr = nullptr;
        return false;
    }
}

bool SehFindObjects1(
    Il2CppArray* (*fn)(Il2CppObject*),
    Il2CppObject* typeObj,
    Il2CppArray** outArr) noexcept {
    *outArr = nullptr;
    __try {
        *outArr = fn(typeObj);
        return true;
    } __except (SehFilter(GetExceptionCode())) {
        *outArr = nullptr;
        return false;
    }
}

bool SehReadArrayLength(uint32_t (*fn)(const Il2CppArray*), const Il2CppArray* arr, uint32_t* outLen) noexcept {
    *outLen = 0u;
    __try {
        *outLen = fn(arr);
        return true;
    } __except (SehFilter(GetExceptionCode())) {
        *outLen = 0u;
        return false;
    }
}

bool SehReadArrayElements(
    const Il2CppArray* arr,
    size_t dataOffset,
    uint32_t count,
    Il2CppObject** outElems) noexcept {
    if (!arr || !outElems) return false;
    if (count == 0u) return true;
    __try {
        const uint8_t* base = reinterpret_cast<const uint8_t*>(arr) + dataOffset;
        std::memcpy(outElems, base, static_cast<size_t>(count) * sizeof(void*));
        return true;
    } __except (SehFilter(GetExceptionCode())) {
        return false;
    }
}

bool SehGetBoolByte(uint8_t (*fn)(void*), void* target, uint8_t* outVal) noexcept {
    *outVal = 0u;
    __try {
        *outVal = fn(target);
        return true;
    } __except (SehFilter(GetExceptionCode())) {
        *outVal = 0u;
        return false;
    }
}

bool SehGetPtr(void* (*fn)(void*), void* target, void** outPtr) noexcept {
    *outPtr = nullptr;
    __try {
        *outPtr = fn(target);
        return true;
    } __except (SehFilter(GetExceptionCode())) {
        *outPtr = nullptr;
        return false;
    }
}

bool SehMarshalObject(
    Il2CppAudioMarshalObjectFn fn,
    void* nativePtr,
    void* user,
    Il2CppObject** outObj) noexcept {
    *outObj = nullptr;
    __try {
        *outObj = fn(nativePtr, user);
        return true;
    } __except (SehFilter(GetExceptionCode())) {
        *outObj = nullptr;
        return false;
    }
}

bool SehGetVec3(void (*fn)(void*, Il2CppAudioVec3*), void* target, Il2CppAudioVec3* outVec) noexcept {
    *outVec = {};
    __try {
        fn(target, outVec);
        return true;
    } __except (SehFilter(GetExceptionCode())) {
        *outVec = {};
        return false;
    }
}

bool SehSetVec3(void (*fn)(void*, const Il2CppAudioVec3*), void* target, const Il2CppAudioVec3* vec) noexcept {
    __try {
        fn(target, vec);
        return true;
    } __except (SehFilter(GetExceptionCode())) {
        return false;
    }
}

bool SehGetQuat(void (*fn)(void*, Il2CppAudioQuat*), void* target, Il2CppAudioQuat* outQuat) noexcept {
    *outQuat = {};
    __try {
        fn(target, outQuat);
        return true;
    } __except (SehFilter(GetExceptionCode())) {
        *outQuat = {};
        return false;
    }
}

bool SehSetQuat(void (*fn)(void*, const Il2CppAudioQuat*), void* target, const Il2CppAudioQuat* quat) noexcept {
    __try {
        fn(target, quat);
        return true;
    } __except (SehFilter(GetExceptionCode())) {
        return false;
    }
}

bool Vec3Close(const Il2CppAudioVec3& a, const Il2CppAudioVec3& b) noexcept {
    return std::fabs(a.x - b.x) <= kPosVerifyTolerance &&
           std::fabs(a.y - b.y) <= kPosVerifyTolerance &&
           std::fabs(a.z - b.z) <= kPosVerifyTolerance;
}

bool QuatClose(const Il2CppAudioQuat& a, const Il2CppAudioQuat& b) noexcept {
    const float dot = a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w;
    return std::fabs(dot) >= kQuatVerifyDotMin;
}

} // namespace

bool Il2CppAudioListenerBridge::IsFiniteVec3(const Il2CppAudioVec3& v) noexcept {
    return std::isfinite(v.x) && std::isfinite(v.y) && std::isfinite(v.z);
}

bool Il2CppAudioListenerBridge::IsValidUnitQuat(const Il2CppAudioQuat& q) noexcept {
    if (!std::isfinite(q.x) || !std::isfinite(q.y) ||
        !std::isfinite(q.z) || !std::isfinite(q.w)) {
        return false;
    }
    const float normSq = q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w;
    return std::fabs(normSq - 1.0f) <= kUnitQuatNormSqTolerance;
}

Il2CppAudioListenerBridge::~Il2CppAudioListenerBridge() noexcept {
    if (initialized_ && IsOwnerThread()) {
        (void)Reset();
    }
    // Off-thread or failed-restore custody: detach all remaining GC handles without calling
    // il2cpp_gchandle_free off-thread or releasing un-restored wrappers prematurely.
    for (size_t i = 0u; i < trackedHighWater_; ++i) {
        tracked_[i] = {};
    }
    trackedHighWater_ = 0u;
    cachedListenerObj_ = nullptr;
    cachedListenerNativePtr_ = nullptr;
    cachedListenerGcHandle_ = 0u;
    listenerReflectionType_ = nullptr;
    reflectionTypeGcHandle_ = 0u;
    initialized_ = false;
}

bool Il2CppAudioListenerBridge::IsOwnerThread() const noexcept {
    return ownerThreadId_ != 0u && GetCurrentThreadId() == ownerThreadId_;
}

void* Il2CppAudioListenerBridge::CallTarget(Il2CppObject* managedObj, void* nativePtr) const noexcept {
    return (diagnostics_.abiMode == Il2CppAudioAbiMode::Marshalled6000)
        ? nativePtr
        : static_cast<void*>(managedObj);
}

void Il2CppAudioListenerBridge::FreeEntryGcHandles(TrackedListenerEntry& entry) noexcept {
    if (api_ != nullptr) {
        if (entry.transformGcHandle != 0u) {
            (void)api_->FreeGcHandle(entry.transformGcHandle);
            entry.transformGcHandle = 0u;
        }
        if (entry.listenerGcHandle != 0u) {
            (void)api_->FreeGcHandle(entry.listenerGcHandle);
            entry.listenerGcHandle = 0u;
        }
    }
}

void Il2CppAudioListenerBridge::ClearCachedActiveListener(bool freeHandle) noexcept {
    if (freeHandle && cachedListenerGcHandle_ != 0u && api_ != nullptr) {
        (void)api_->FreeGcHandle(cachedListenerGcHandle_);
    }
    cachedListenerGcHandle_ = 0u;
    cachedListenerObj_ = nullptr;
    cachedListenerNativePtr_ = nullptr;
}

int32_t Il2CppAudioListenerBridge::FindTrackedByListenerNativePtr(
    void* listenerNativePtr,
    int32_t* outFreeIdx) const noexcept {
    int32_t firstFree = -1;
    for (size_t i = 0u; i < trackedHighWater_; ++i) {
        if (tracked_[i].occupied) {
            if (tracked_[i].listenerNativePtr == listenerNativePtr) {
                return static_cast<int32_t>(i);
            }
        } else if (firstFree < 0) {
            firstFree = static_cast<int32_t>(i);
        }
    }
    if (firstFree < 0 && trackedHighWater_ < kMaxTrackedListeners) {
        firstFree = static_cast<int32_t>(trackedHighWater_);
    }
    if (outFreeIdx) *outFreeIdx = firstFree;
    return -1;
}

Il2CppAudioStatus Il2CppAudioListenerBridge::ValidateLiveNativePtr(
    Il2CppObject* object,
    void* expectedNativePtr,
    void** outNativePtr) noexcept {
    if (outNativePtr) *outNativePtr = nullptr;
    if (!object || !expectedNativePtr) return Il2CppAudioStatus::InvalidArgument;
    if (!api_) return Il2CppAudioStatus::MissingExport;

    void* nativePtr = nullptr;
    const Il2CppRuntimeStatus ptrSt = api_->TryReadCachedNativePtr(object, &nativePtr);
    if (ptrSt == Il2CppRuntimeStatus::DestroyedObject) {
        return Il2CppAudioStatus::DestroyedObject;
    }
    if (ptrSt == Il2CppRuntimeStatus::NotUnityObject) {
        return Il2CppAudioStatus::InvalidObjectType;
    }
    if (ptrSt == Il2CppRuntimeStatus::ReadFault) {
        diagnostics_.readFaults++;
        return Il2CppAudioStatus::ReadFault;
    }
    if (ptrSt != Il2CppRuntimeStatus::Ok || nativePtr != expectedNativePtr) {
        return Il2CppAudioStatus::DestroyedObject;
    }

    if (outNativePtr) *outNativePtr = nativePtr;
    return Il2CppAudioStatus::Ok;
}

Il2CppAudioStatus Il2CppAudioListenerBridge::ValidateManagedObject(
    Il2CppObject* object,
    Il2CppClass* requiredClass,
    void* expectedNativePtr,
    void** outNativePtr) noexcept {
    if (outNativePtr) *outNativePtr = nullptr;
    if (!object) return Il2CppAudioStatus::InvalidArgument;
    if (!api_ || !requiredClass) return Il2CppAudioStatus::MissingExport;

    void* nativePtr = nullptr;
    const Il2CppRuntimeStatus ptrSt = api_->TryReadCachedNativePtr(object, &nativePtr);
    if (ptrSt == Il2CppRuntimeStatus::DestroyedObject) {
        return Il2CppAudioStatus::DestroyedObject;
    }
    if (ptrSt == Il2CppRuntimeStatus::NotUnityObject) {
        return Il2CppAudioStatus::InvalidObjectType;
    }
    if (ptrSt == Il2CppRuntimeStatus::ReadFault) {
        diagnostics_.readFaults++;
        return Il2CppAudioStatus::ReadFault;
    }
    if (ptrSt != Il2CppRuntimeStatus::Ok || nativePtr == nullptr) {
        return Il2CppAudioStatus::DestroyedObject;
    }

    const auto& exports = api_->Exports();
    if (!exports.object_get_class) {
        return Il2CppAudioStatus::MissingExport;
    }

    Il2CppClass* objClass = nullptr;
    if (!SehReadObjectClass(exports.object_get_class, object, &objClass)) {
        diagnostics_.readFaults++;
        return Il2CppAudioStatus::ReadFault;
    }
    if (!objClass) {
        return Il2CppAudioStatus::InvalidObjectType;
    }

    bool isSub = false;
    const Il2CppRuntimeStatus subSt = api_->IsSubclassOf(objClass, requiredClass, &isSub);
    if (subSt != Il2CppRuntimeStatus::Ok) {
        return Il2CppAudioStatus::MissingExport;
    }
    if (!isSub) {
        return Il2CppAudioStatus::InvalidObjectType;
    }

    if (expectedNativePtr != nullptr && nativePtr != expectedNativePtr) {
        return Il2CppAudioStatus::DestroyedObject;
    }

    if (outNativePtr) *outNativePtr = nativePtr;
    return Il2CppAudioStatus::Ok;
}

Il2CppAudioStatus Il2CppAudioListenerBridge::CheckListenerActive(
    Il2CppObject* listenerObject,
    void* listenerNativePtr,
    bool* outActive) noexcept {
    *outActive = false;
    if (!getIsActiveAndEnabled_) {
        // Fail closed when Behaviour.isActiveAndEnabled is stripped so active discovery
        // can never misclassify or move a disabled AudioListener.
        return Il2CppAudioStatus::MissingExport;
    }

    uint8_t activeByte = 0u;
    if (!SehGetBoolByte(getIsActiveAndEnabled_, CallTarget(listenerObject, listenerNativePtr), &activeByte)) {
        diagnostics_.readFaults++;
        return Il2CppAudioStatus::ReadFault;
    }
    *outActive = (activeByte != 0u);
    return Il2CppAudioStatus::Ok;
}

Il2CppAudioStatus Il2CppAudioListenerBridge::ResolveListenerTransform(
    Il2CppObject* listenerObject,
    void* listenerNativePtr,
    void* expectedTransformNativePtr,
    Il2CppObject** outTransformObject,
    void** outTransformNativePtr,
    Il2CppObject* alreadyValidatedTransformObj) noexcept {
    if (outTransformObject) *outTransformObject = nullptr;
    if (outTransformNativePtr) *outTransformNativePtr = nullptr;
    if (!getTransform_) return Il2CppAudioStatus::MissingExport;

    void* rawTransform = nullptr;
    if (!SehGetPtr(getTransform_, CallTarget(listenerObject, listenerNativePtr), &rawTransform)) {
        diagnostics_.readFaults++;
        return Il2CppAudioStatus::ReadFault;
    }
    if (!rawTransform) {
        return Il2CppAudioStatus::DestroyedObject;
    }

    if (diagnostics_.abiMode == Il2CppAudioAbiMode::Marshalled6000) {
        if (expectedTransformNativePtr != nullptr && rawTransform != expectedTransformNativePtr) {
            return Il2CppAudioStatus::DestroyedObject;
        }
        Il2CppObject* marshalledTransform = nullptr;
        if (marshalNativeObject_ && transformClass_) {
            if (!SehMarshalObject(marshalNativeObject_, rawTransform, marshalUser_, &marshalledTransform)) {
                diagnostics_.readFaults++;
                return Il2CppAudioStatus::ReadFault;
            }
            if (!marshalledTransform) {
                return Il2CppAudioStatus::DestroyedObject;
            }
            void* verifiedNative = nullptr;
            const Il2CppAudioStatus valSt =
                (alreadyValidatedTransformObj != nullptr && marshalledTransform == alreadyValidatedTransformObj)
                    ? ValidateLiveNativePtr(marshalledTransform, rawTransform, &verifiedNative)
                    : ValidateManagedObject(marshalledTransform, transformClass_, rawTransform, &verifiedNative);
            if (valSt != Il2CppAudioStatus::Ok) {
                return valSt;
            }
        }
        if (outTransformObject) *outTransformObject = marshalledTransform;
        if (outTransformNativePtr) *outTransformNativePtr = rawTransform;
        return Il2CppAudioStatus::Ok;
    }

    auto* transformObj = static_cast<Il2CppObject*>(rawTransform);
    void* transformNativePtr = nullptr;
    const Il2CppAudioStatus valSt =
        (alreadyValidatedTransformObj != nullptr &&
         transformObj == alreadyValidatedTransformObj &&
         expectedTransformNativePtr != nullptr)
            ? ValidateLiveNativePtr(transformObj, expectedTransformNativePtr, &transformNativePtr)
            : ValidateManagedObject(transformObj, transformClass_, expectedTransformNativePtr, &transformNativePtr);
    if (valSt != Il2CppAudioStatus::Ok) {
        return valSt;
    }

    if (outTransformObject) *outTransformObject = transformObj;
    if (outTransformNativePtr) *outTransformNativePtr = transformNativePtr;
    return Il2CppAudioStatus::Ok;
}

Il2CppAudioStatus Il2CppAudioListenerBridge::Initialize(
    Il2CppRuntimeApi& runtimeApi,
    Il2CppAudioAbiMode abiOverride,
    Il2CppAudioMarshalObjectFn marshalNativeObject,
    void* marshalUser,
    size_t arrayDataOffset) noexcept {
    if (!runtimeApi.IsInitialized() || arrayDataOffset < 16u || arrayDataOffset > 128u) {
        return Il2CppAudioStatus::InvalidArgument;
    }

    if (initialized_) {
        if (!IsOwnerThread()) {
            return Il2CppAudioStatus::WrongThread;
        }
        const Il2CppAudioStatus resetSt = Reset();
        if (resetSt != Il2CppAudioStatus::Ok) {
            return resetSt;
        }
    }

    diagnostics_ = {};
    api_ = &runtimeApi;
    marshalNativeObject_ = marshalNativeObject;
    marshalUser_ = marshalUser;
    arrayDataOffset_ = arrayDataOffset;
    audioListenerClass_ = nullptr;
    transformClass_ = nullptr;
    listenerReflectionType_ = nullptr;
    reflectionTypeGcHandle_ = 0u;
    cachedListenerObj_ = nullptr;
    cachedListenerNativePtr_ = nullptr;
    cachedListenerGcHandle_ = 0u;
    arrayLength_ = nullptr;
    findObjects2_ = nullptr;
    findObjects1_ = nullptr;
    getIsActiveAndEnabled_ = nullptr;
    getTransform_ = nullptr;
    getPosition_ = nullptr;
    setPosition_ = nullptr;
    getRotation_ = nullptr;
    setRotation_ = nullptr;

    HMODULE mod = runtimeApi.Module();
    auto resolveIcall = reinterpret_cast<ResolveIcallFn>(GetProcAddress(mod, "il2cpp_resolve_icall"));
    diagnostics_.hasResolveIcallExport = (resolveIcall != nullptr);
    if (!resolveIcall) {
        api_ = nullptr;
        return Il2CppAudioStatus::MissingExport;
    }

    size_t cachedPtrOffset = 0u;
    (void)runtimeApi.ResolveUnityObjectCachedPtrOffset(&cachedPtrOffset);

    Il2CppClass* listenerCls = nullptr;
    if (runtimeApi.FindClass("UnityEngine", "AudioListener", &listenerCls, "UnityEngine.AudioModule.dll", false) == Il2CppRuntimeStatus::Ok &&
        listenerCls) {
        audioListenerClass_ = listenerCls;
        diagnostics_.hasAudioListenerClass = true;
    }

    Il2CppClass* xformCls = nullptr;
    if (runtimeApi.FindClass("UnityEngine", "Transform", &xformCls, "UnityEngine.CoreModule.dll", false) == Il2CppRuntimeStatus::Ok &&
        xformCls) {
        transformClass_ = xformCls;
        diagnostics_.hasTransformClass = true;
    }

    diagnostics_.hasGcHandles = HasCapability(runtimeApi.Capabilities(), Il2CppRuntimeCapabilities::GcHandles);

    // Probe Unity 6000 _Injected vs Unity 2018-2023 Direct icalls.
    auto getTransform6000 = ResolveSingle<GetPtrFn>(resolveIcall, "UnityEngine.Component::get_transform_Injected");
    auto getActive6000 = ResolveSingle<GetBoolByteFn>(resolveIcall, "UnityEngine.Behaviour::get_isActiveAndEnabled_Injected");
    auto getTransformDirect = ResolveSingle<GetPtrFn>(resolveIcall, "UnityEngine.Component::get_transform");
    auto getActiveDirect = ResolveSingle<GetBoolByteFn>(resolveIcall, "UnityEngine.Behaviour::get_isActiveAndEnabled");

    auto getPos = ResolveSingle<GetVec3Fn>(resolveIcall, "UnityEngine.Transform::get_position_Injected");
    auto setPos = ResolveSingle<SetVec3Fn>(resolveIcall, "UnityEngine.Transform::set_position_Injected");
    auto getRot = ResolveSingle<GetQuatFn>(resolveIcall, "UnityEngine.Transform::get_rotation_Injected");
    auto setRot = ResolveSingle<SetQuatFn>(resolveIcall, "UnityEngine.Transform::set_rotation_Injected");

    findObjects2_ = ResolveSingle<FindObjects2Fn>(resolveIcall, "UnityEngine.Object::FindObjectsOfType(System.Type,System.Boolean)");
    findObjects1_ = ResolveSingle<FindObjects1Fn>(resolveIcall, "UnityEngine.Object::FindObjectsOfType");
    arrayLength_ = reinterpret_cast<ArrayLengthFn>(GetProcAddress(mod, "il2cpp_array_length"));

    Il2CppAudioAbiMode selectedMode = abiOverride;
    if (selectedMode == Il2CppAudioAbiMode::Unknown) {
        if (getTransform6000 || getActive6000) {
            selectedMode = Il2CppAudioAbiMode::Marshalled6000;
        } else if (getTransformDirect || getActiveDirect) {
            selectedMode = Il2CppAudioAbiMode::Direct2018To2023;
        }
    }

    if (selectedMode == Il2CppAudioAbiMode::Unknown) {
        api_ = nullptr;
        return Il2CppAudioStatus::MissingExport;
    }

    diagnostics_.abiMode = selectedMode;
    getTransform_ = (selectedMode == Il2CppAudioAbiMode::Marshalled6000) ? getTransform6000 : getTransformDirect;
    getIsActiveAndEnabled_ = (selectedMode == Il2CppAudioAbiMode::Marshalled6000) ? getActive6000 : getActiveDirect;
    getPosition_ = getPos;
    setPosition_ = setPos;
    getRotation_ = getRot;
    setRotation_ = setRot;

    uint32_t resolvedCount = 0u;
    if (findObjects2_ || findObjects1_) ++resolvedCount;
    if (getIsActiveAndEnabled_) ++resolvedCount;
    if (getTransform_) ++resolvedCount;
    if (getPosition_) ++resolvedCount;
    if (setPosition_) ++resolvedCount;
    if (getRotation_) ++resolvedCount;
    if (setRotation_) ++resolvedCount;

    diagnostics_.resolvedIcallCount = resolvedCount;
    diagnostics_.hasFindObjectsOfType = ((findObjects2_ != nullptr || findObjects1_ != nullptr) && arrayLength_ != nullptr);
    diagnostics_.hasIsActiveAndEnabled = (getIsActiveAndEnabled_ != nullptr);
    diagnostics_.hasGetTransform = (getTransform_ != nullptr);
    diagnostics_.hasWorldPoseRead = (getPosition_ != nullptr && getRotation_ != nullptr);
    diagnostics_.hasWorldPoseWrite = (setPosition_ != nullptr && setRotation_ != nullptr);

    // Resolve and pin System.Type for UnityEngine.AudioListener once at init so discovery does 0 allocs.
    auto classGetType = reinterpret_cast<ClassGetTypeFn>(GetProcAddress(mod, "il2cpp_class_get_type"));
    auto typeGetObject = reinterpret_cast<TypeGetObjectFn>(GetProcAddress(mod, "il2cpp_type_get_object"));
    if (audioListenerClass_ && classGetType && typeGetObject && diagnostics_.hasGcHandles) {
        const Il2CppType* ilType = classGetType(audioListenerClass_);
        Il2CppObject* refType = ilType ? typeGetObject(ilType) : nullptr;
        if (refType) {
            Il2CppGcHandle h = 0u;
            if (runtimeApi.CreateGcHandle(refType, Il2CppGcHandleKind::Strong, &h) == Il2CppRuntimeStatus::Ok && h != 0u) {
                listenerReflectionType_ = refType;
                reflectionTypeGcHandle_ = h;
            }
        }
    }

    const bool transformCapOk =
        (selectedMode == Il2CppAudioAbiMode::Marshalled6000) || diagnostics_.hasTransformClass;

    diagnostics_.supportsDiscovery =
        diagnostics_.hasAudioListenerClass &&
        diagnostics_.hasFindObjectsOfType &&
        diagnostics_.hasIsActiveAndEnabled &&
        (listenerReflectionType_ != nullptr) &&
        diagnostics_.hasGetTransform &&
        transformCapOk;

    diagnostics_.supportsReversibleSync =
        diagnostics_.hasAudioListenerClass &&
        diagnostics_.hasGcHandles &&
        diagnostics_.hasGetTransform &&
        transformCapOk &&
        diagnostics_.hasWorldPoseRead &&
        diagnostics_.hasWorldPoseWrite;

    const bool hasAnyCapability =
        diagnostics_.supportsDiscovery ||
        (diagnostics_.hasAudioListenerClass && diagnostics_.hasGetTransform && transformCapOk && diagnostics_.hasWorldPoseRead);

    if (!hasAnyCapability) {
        if (reflectionTypeGcHandle_ != 0u) {
            (void)runtimeApi.FreeGcHandle(reflectionTypeGcHandle_);
            reflectionTypeGcHandle_ = 0u;
        }
        listenerReflectionType_ = nullptr;
        api_ = nullptr;
        return Il2CppAudioStatus::MissingExport;
    }

    ownerThreadId_ = GetCurrentThreadId();
    initialized_ = true;
    diagnostics_.initialized = true;
    diagnostics_.ownerThreadId = ownerThreadId_;
    return Il2CppAudioStatus::Ok;
}

Il2CppAudioStatus Il2CppAudioListenerBridge::Reset() noexcept {
    if (!initialized_) {
        return Il2CppAudioStatus::Ok;
    }
    if (!IsOwnerThread()) {
        return Il2CppAudioStatus::WrongThread;
    }

    const Il2CppAudioStatus restoreSt = RestoreAll(nullptr);
    if (restoreSt != Il2CppAudioStatus::Ok) {
        // Fail closed: keep initialized_, icalls, and un-restored entries/GC handles for retry.
        return restoreSt;
    }

    ClearCachedActiveListener(true);
    if (reflectionTypeGcHandle_ != 0u && api_ != nullptr) {
        (void)api_->FreeGcHandle(reflectionTypeGcHandle_);
        reflectionTypeGcHandle_ = 0u;
    }
    listenerReflectionType_ = nullptr;

    api_ = nullptr;
    marshalNativeObject_ = nullptr;
    marshalUser_ = nullptr;
    audioListenerClass_ = nullptr;
    transformClass_ = nullptr;
    arrayLength_ = nullptr;
    findObjects2_ = nullptr;
    findObjects1_ = nullptr;
    getIsActiveAndEnabled_ = nullptr;
    getTransform_ = nullptr;
    getPosition_ = nullptr;
    setPosition_ = nullptr;
    getRotation_ = nullptr;
    setRotation_ = nullptr;
    trackedHighWater_ = 0u;
    ownerThreadId_ = 0u;
    initialized_ = false;
    diagnostics_ = {};
    return Il2CppAudioStatus::Ok;
}

Il2CppAudioStatus Il2CppAudioListenerBridge::DiscoverActiveListener(
    Il2CppAudioListenerInfo* outInfo,
    bool forceRediscover) noexcept {
    return DiscoverActiveListenerCore(outInfo, forceRediscover, true);
}

Il2CppAudioStatus Il2CppAudioListenerBridge::DiscoverActiveListenerCore(
    Il2CppAudioListenerInfo* outInfo,
    bool forceRediscover,
    bool readWorldPose) noexcept {
    if (!outInfo) return Il2CppAudioStatus::InvalidArgument;
    *outInfo = {};
    if (!initialized_) return Il2CppAudioStatus::NotInitialized;
    if (!IsOwnerThread()) return Il2CppAudioStatus::WrongThread;
    if (!diagnostics_.supportsDiscovery) return Il2CppAudioStatus::MissingExport;

    // Steady-state fast path: revalidate cached active listener without calling FindObjectsOfType!
    if (!forceRediscover && cachedListenerObj_ != nullptr && cachedListenerNativePtr_ != nullptr) {
        Il2CppObject* targetObj = cachedListenerObj_;
        if (cachedListenerGcHandle_ != 0u) {
            Il2CppObject* gcTarget = nullptr;
            if (api_->GetGcHandleTarget(cachedListenerGcHandle_, &gcTarget) == Il2CppRuntimeStatus::Ok && gcTarget) {
                targetObj = gcTarget;
            }
        }
        void* liveNative = nullptr;
        if (ValidateManagedObject(targetObj, audioListenerClass_, cachedListenerNativePtr_, &liveNative) == Il2CppAudioStatus::Ok) {
            bool active = false;
            if (CheckListenerActive(targetObj, liveNative, &active) == Il2CppAudioStatus::Ok && active) {
                Il2CppObject* xformObj = nullptr;
                void* xformNative = nullptr;
                const Il2CppAudioStatus xfSt =
                    ResolveListenerTransform(targetObj, liveNative, nullptr, &xformObj, &xformNative);
                if (xfSt == Il2CppAudioStatus::Ok) {
                    outInfo->found = true;
                    outInfo->isActiveAndEnabled = true;
                    outInfo->listenerObject = targetObj;
                    outInfo->listenerNativePtr = liveNative;
                    outInfo->transformObject = xformObj;
                    outInfo->transformNativePtr = xformNative;
                    if (readWorldPose && diagnostics_.hasWorldPoseRead) {
                        void* xfTarget = CallTarget(xformObj, xformNative);
                        if (SehGetVec3(getPosition_, xfTarget, &outInfo->worldPose.position) &&
                            SehGetQuat(getRotation_, xfTarget, &outInfo->worldPose.rotation)) {
                            diagnostics_.totalPoseReads++;
                        }
                    }
                    return Il2CppAudioStatus::Ok;
                }
            }
        }
        // Cached listener was destroyed, replaced, or disabled -> drop cache and rescan.
        ClearCachedActiveListener(true);
    }

    // Bounded FindObjectsOfType scan (0 heap allocations: stack buffer of kMaxScannedListeners).
    diagnostics_.discoveryScans++;
    Il2CppArray* arr = nullptr;
    bool findOk = false;
    if (findObjects2_) {
        findOk = SehFindObjects2(findObjects2_, listenerReflectionType_, &arr);
    } else if (findObjects1_) {
        findOk = SehFindObjects1(findObjects1_, listenerReflectionType_, &arr);
    }
    if (!findOk) {
        diagnostics_.readFaults++;
        return Il2CppAudioStatus::ReadFault;
    }
    if (!arr) {
        ClearCachedActiveListener(true);
        return Il2CppAudioStatus::NoActiveListener;
    }

    uint32_t totalLen = 0u;
    if (!SehReadArrayLength(arrayLength_, arr, &totalLen)) {
        diagnostics_.readFaults++;
        return Il2CppAudioStatus::ReadFault;
    }

    const uint32_t scanCount = (totalLen <= kMaxScannedListeners) ? totalLen : kMaxScannedListeners;
    if (scanCount == 0u) {
        ClearCachedActiveListener(true);
        return Il2CppAudioStatus::NoActiveListener;
    }

    Il2CppObject* elems[kMaxScannedListeners]{};
    if (!SehReadArrayElements(arr, arrayDataOffset_, scanCount, elems)) {
        diagnostics_.readFaults++;
        return Il2CppAudioStatus::ReadFault;
    }

    for (uint32_t i = 0u; i < scanCount; ++i) {
        Il2CppObject* cand = elems[i];
        if (!cand) continue;
        void* candNative = nullptr;
        if (ValidateManagedObject(cand, audioListenerClass_, nullptr, &candNative) != Il2CppAudioStatus::Ok) {
            continue;
        }
        bool active = false;
        if (CheckListenerActive(cand, candNative, &active) != Il2CppAudioStatus::Ok || !active) {
            continue;
        }
        Il2CppObject* xformObj = nullptr;
        void* xformNative = nullptr;
        if (ResolveListenerTransform(cand, candNative, nullptr, &xformObj, &xformNative) != Il2CppAudioStatus::Ok) {
            continue;
        }

        // Update cached active listener pin cleanly.
        if (cachedListenerObj_ != cand || cachedListenerNativePtr_ != candNative) {
            ClearCachedActiveListener(true);
            if (diagnostics_.hasGcHandles) {
                Il2CppGcHandle h = 0u;
                if (api_->CreateGcHandle(cand, Il2CppGcHandleKind::Strong, &h) == Il2CppRuntimeStatus::Ok && h != 0u) {
                    cachedListenerGcHandle_ = h;
                    cachedListenerObj_ = cand;
                    cachedListenerNativePtr_ = candNative;
                }
            }
        }

        outInfo->found = true;
        outInfo->isActiveAndEnabled = true;
        outInfo->listenerObject = cand;
        outInfo->listenerNativePtr = candNative;
        outInfo->transformObject = xformObj;
        outInfo->transformNativePtr = xformNative;
        if (readWorldPose && diagnostics_.hasWorldPoseRead) {
            void* xfTarget = CallTarget(xformObj, xformNative);
            if (SehGetVec3(getPosition_, xfTarget, &outInfo->worldPose.position) &&
                SehGetQuat(getRotation_, xfTarget, &outInfo->worldPose.rotation)) {
                diagnostics_.totalPoseReads++;
            }
        }
        return Il2CppAudioStatus::Ok;
    }

    ClearCachedActiveListener(true);
    return Il2CppAudioStatus::NoActiveListener;
}

Il2CppAudioStatus Il2CppAudioListenerBridge::ReadListenerPose(
    Il2CppObject* listenerObject,
    Il2CppAudioPose* outPose) noexcept {
    if (outPose) *outPose = {};
    if (!listenerObject || !outPose) return Il2CppAudioStatus::InvalidArgument;
    if (!initialized_) return Il2CppAudioStatus::NotInitialized;
    if (!IsOwnerThread()) return Il2CppAudioStatus::WrongThread;
    if (!diagnostics_.hasGetTransform || !diagnostics_.hasWorldPoseRead) {
        return Il2CppAudioStatus::MissingExport;
    }

    void* listenerNative = nullptr;
    const Il2CppAudioStatus lSt = ValidateManagedObject(listenerObject, audioListenerClass_, nullptr, &listenerNative);
    if (lSt != Il2CppAudioStatus::Ok) return lSt;

    Il2CppObject* xformObj = nullptr;
    void* xformNative = nullptr;
    const Il2CppAudioStatus xfSt =
        ResolveListenerTransform(listenerObject, listenerNative, nullptr, &xformObj, &xformNative);
    if (xfSt != Il2CppAudioStatus::Ok) return xfSt;

    Il2CppAudioPose pose{};
    void* xfTarget = CallTarget(xformObj, xformNative);
    if (!SehGetVec3(getPosition_, xfTarget, &pose.position) ||
        !SehGetQuat(getRotation_, xfTarget, &pose.rotation)) {
        diagnostics_.readFaults++;
        return Il2CppAudioStatus::ReadFault;
    }

    *outPose = pose;
    diagnostics_.totalPoseReads++;
    return Il2CppAudioStatus::Ok;
}

Il2CppAudioStatus Il2CppAudioListenerBridge::SyncListenerPose(
    Il2CppObject* listenerObject,
    const Il2CppAudioPose& hmdWorldPose) noexcept {
    if (!listenerObject) return Il2CppAudioStatus::InvalidArgument;
    if (!IsFiniteVec3(hmdWorldPose.position) || !IsValidUnitQuat(hmdWorldPose.rotation)) {
        return Il2CppAudioStatus::InvalidValue;
    }
    if (!initialized_) return Il2CppAudioStatus::NotInitialized;
    if (!IsOwnerThread()) return Il2CppAudioStatus::WrongThread;
    if (!diagnostics_.supportsReversibleSync) return Il2CppAudioStatus::MissingExport;

    void* listenerNative = nullptr;
    const Il2CppAudioStatus lSt = ValidateManagedObject(listenerObject, audioListenerClass_, nullptr, &listenerNative);
    if (lSt != Il2CppAudioStatus::Ok) return lSt;

    Il2CppObject* xformObj = nullptr;
    void* xformNative = nullptr;
    const Il2CppAudioStatus xfSt =
        ResolveListenerTransform(listenerObject, listenerNative, nullptr, &xformObj, &xformNative);
    if (xfSt != Il2CppAudioStatus::Ok) return xfSt;

    // Retire any stale tracked entry whose managed wrapper was reassigned to a different native object.
    for (size_t i = 0u; i < trackedHighWater_; ++i) {
        if (tracked_[i].occupied &&
            tracked_[i].listenerObject == listenerObject &&
            (tracked_[i].listenerNativePtr != listenerNative || tracked_[i].transformNativePtr != xformNative)) {
            FreeEntryGcHandles(tracked_[i]);
            tracked_[i] = {};
            if (diagnostics_.trackedListenerCount > 0u) diagnostics_.trackedListenerCount--;
            diagnostics_.destroyedOrReplacedSkips++;
        }
    }

    int32_t freeIdx = -1;
    int32_t existingIdx = FindTrackedByListenerNativePtr(listenerNative, &freeIdx);
    if (existingIdx >= 0 && tracked_[existingIdx].transformNativePtr != xformNative) {
        FreeEntryGcHandles(tracked_[existingIdx]);
        tracked_[existingIdx] = {};
        if (diagnostics_.trackedListenerCount > 0u) diagnostics_.trackedListenerCount--;
        diagnostics_.destroyedOrReplacedSkips++;
        freeIdx = existingIdx;
        existingIdx = -1;
    }

    Il2CppAudioPose originalPose{};
    void* xfTarget = CallTarget(xformObj, xformNative);
    if (!SehGetVec3(getPosition_, xfTarget, &originalPose.position) ||
        !SehGetQuat(getRotation_, xfTarget, &originalPose.rotation)) {
        diagnostics_.readFaults++;
        return Il2CppAudioStatus::ReadFault;
    }

    bool newlyTracked = false;
    int32_t slotIdx = existingIdx;
    if (existingIdx < 0) {
        if (freeIdx < 0) {
            return Il2CppAudioStatus::CapacityReached;
        }
        Il2CppGcHandle listenerHandle = 0u;
        if (api_->CreateGcHandle(listenerObject, Il2CppGcHandleKind::Strong, &listenerHandle) != Il2CppRuntimeStatus::Ok ||
            listenerHandle == 0u) {
            return Il2CppAudioStatus::AllocationFailed;
        }
        Il2CppGcHandle xformHandle = 0u;
        if (xformObj != nullptr) {
            if (api_->CreateGcHandle(xformObj, Il2CppGcHandleKind::Strong, &xformHandle) != Il2CppRuntimeStatus::Ok ||
                xformHandle == 0u) {
                (void)api_->FreeGcHandle(listenerHandle);
                return Il2CppAudioStatus::AllocationFailed;
            }
        }
        slotIdx = freeIdx;
        // Record original pre-VR pose and identities BEFORE any mutation.
        TrackedListenerEntry& slot = tracked_[slotIdx];
        slot.occupied = true;
        slot.listenerObject = listenerObject;
        slot.listenerNativePtr = listenerNative;
        slot.listenerGcHandle = listenerHandle;
        slot.transformObject = xformObj;
        slot.transformNativePtr = xformNative;
        slot.transformGcHandle = xformHandle;
        slot.savedPose = originalPose;
        if (static_cast<size_t>(slotIdx) + 1u > trackedHighWater_) {
            trackedHighWater_ = static_cast<size_t>(slotIdx) + 1u;
        }
        diagnostics_.trackedListenerCount++;
        newlyTracked = true;
    }

    // Revalidate listener + transform identity right before writing position.
    void* prePosListenerNative = nullptr;
    Il2CppObject* prePosXfObj = nullptr;
    void* prePosXfNative = nullptr;
    Il2CppAudioStatus preVal = ValidateLiveNativePtr(listenerObject, listenerNative, &prePosListenerNative);
    if (preVal == Il2CppAudioStatus::Ok) {
        preVal = ResolveListenerTransform(listenerObject, prePosListenerNative, xformNative, &prePosXfObj, &prePosXfNative, xformObj);
    }
    if (preVal != Il2CppAudioStatus::Ok) {
        if (newlyTracked) {
            FreeEntryGcHandles(tracked_[slotIdx]);
            tracked_[slotIdx] = {};
            if (diagnostics_.trackedListenerCount > 0u) diagnostics_.trackedListenerCount--;
        }
        return preVal;
    }

    if (!SehSetVec3(setPosition_, CallTarget(prePosXfObj, prePosXfNative), &hmdWorldPose.position)) {
        diagnostics_.readFaults++;
        return Il2CppAudioStatus::ReadFault;
    }

    // Revalidate before writing rotation.
    void* preRotListenerNative = nullptr;
    Il2CppObject* preRotXfObj = nullptr;
    void* preRotXfNative = nullptr;
    Il2CppAudioStatus midVal = ValidateLiveNativePtr(listenerObject, listenerNative, &preRotListenerNative);
    if (midVal == Il2CppAudioStatus::Ok) {
        midVal = ResolveListenerTransform(listenerObject, preRotListenerNative, xformNative, &preRotXfObj, &preRotXfNative, xformObj);
    }
    if (midVal != Il2CppAudioStatus::Ok) {
        return midVal;
    }

    if (!SehSetQuat(setRotation_, CallTarget(preRotXfObj, preRotXfNative), &hmdWorldPose.rotation)) {
        diagnostics_.readFaults++;
        // Roll back position write if rotation faulted.
        (void)SehSetVec3(setPosition_, CallTarget(preRotXfObj, preRotXfNative), &originalPose.position);
        return Il2CppAudioStatus::ReadFault;
    }

    // Read-back verification.
    void* postListenerNative = nullptr;
    Il2CppObject* postXfObj = nullptr;
    void* postXfNative = nullptr;
    Il2CppAudioStatus postVal = ValidateLiveNativePtr(listenerObject, listenerNative, &postListenerNative);
    if (postVal == Il2CppAudioStatus::Ok) {
        postVal = ResolveListenerTransform(listenerObject, postListenerNative, xformNative, &postXfObj, &postXfNative, xformObj);
    }
    if (postVal != Il2CppAudioStatus::Ok) {
        return postVal;
    }

    Il2CppAudioPose readBack{};
    void* postTarget = CallTarget(postXfObj, postXfNative);
    if (!SehGetVec3(getPosition_, postTarget, &readBack.position) ||
        !SehGetQuat(getRotation_, postTarget, &readBack.rotation)) {
        diagnostics_.readFaults++;
        return Il2CppAudioStatus::ReadFault;
    }

    if (!Vec3Close(readBack.position, hmdWorldPose.position) ||
        !QuatClose(readBack.rotation, hmdWorldPose.rotation)) {
        diagnostics_.verificationFailures++;
        if (newlyTracked &&
            Vec3Close(readBack.position, originalPose.position) &&
            QuatClose(readBack.rotation, originalPose.rotation)) {
            // Setters rejected cleanly without mutating -> release newly allocated slot.
            FreeEntryGcHandles(tracked_[slotIdx]);
            tracked_[slotIdx] = {};
            if (diagnostics_.trackedListenerCount > 0u) diagnostics_.trackedListenerCount--;
        }
        return Il2CppAudioStatus::WriteVerificationFailed;
    }

    diagnostics_.totalPoseSyncs++;
    return Il2CppAudioStatus::Ok;
}

Il2CppAudioStatus Il2CppAudioListenerBridge::SyncActiveListenerPose(
    const Il2CppAudioPose& hmdWorldPose,
    Il2CppAudioListenerInfo* outSyncedInfo,
    bool forceRediscover) noexcept {
    if (outSyncedInfo) *outSyncedInfo = {};
    if (!IsFiniteVec3(hmdWorldPose.position) || !IsValidUnitQuat(hmdWorldPose.rotation)) {
        return Il2CppAudioStatus::InvalidValue;
    }
    if (!initialized_) return Il2CppAudioStatus::NotInitialized;
    if (!IsOwnerThread()) return Il2CppAudioStatus::WrongThread;
    if (!diagnostics_.supportsDiscovery || !diagnostics_.supportsReversibleSync) {
        return Il2CppAudioStatus::MissingExport;
    }

    Il2CppAudioListenerInfo info{};
    const Il2CppAudioStatus discSt = DiscoverActiveListenerCore(&info, forceRediscover, false);
    if (discSt != Il2CppAudioStatus::Ok) {
        return discSt;
    }

    const Il2CppAudioStatus syncSt = SyncListenerPose(info.listenerObject, hmdWorldPose);
    if (syncSt != Il2CppAudioStatus::Ok) {
        return syncSt;
    }

    if (outSyncedInfo) {
        info.worldPose = hmdWorldPose;
        *outSyncedInfo = info;
    }
    return Il2CppAudioStatus::Ok;
}

Il2CppAudioStatus Il2CppAudioListenerBridge::RestoreEntry(
    TrackedListenerEntry& entry,
    bool& outSkippedDestroyedOrReplaced) noexcept {
    outSkippedDestroyedOrReplaced = false;
    if (!entry.occupied) return Il2CppAudioStatus::NotTracked;

    Il2CppObject* targetListener = entry.listenerObject;
    if (entry.listenerGcHandle != 0u) {
        Il2CppObject* gcObj = nullptr;
        if (api_->GetGcHandleTarget(entry.listenerGcHandle, &gcObj) == Il2CppRuntimeStatus::Ok && gcObj) {
            targetListener = gcObj;
        }
    }

    // Revalidate listener liveness, subclass, exact listenerNativePtr, AND exact transformNativePtr!
    void* liveListenerNative = nullptr;
    const Il2CppAudioStatus lVal =
        ValidateManagedObject(targetListener, audioListenerClass_, entry.listenerNativePtr, &liveListenerNative);
    if (lVal == Il2CppAudioStatus::DestroyedObject || lVal == Il2CppAudioStatus::InvalidObjectType) {
        FreeEntryGcHandles(entry);
        entry = {};
        if (diagnostics_.trackedListenerCount > 0u) diagnostics_.trackedListenerCount--;
        diagnostics_.destroyedOrReplacedSkips++;
        outSkippedDestroyedOrReplaced = true;
        return Il2CppAudioStatus::Ok;
    }
    if (lVal != Il2CppAudioStatus::Ok) {
        return lVal;
    }

    Il2CppObject* xfObj = nullptr;
    void* xfNative = nullptr;
    const Il2CppAudioStatus xfVal =
        ResolveListenerTransform(targetListener, liveListenerNative, entry.transformNativePtr, &xfObj, &xfNative);
    if (xfVal == Il2CppAudioStatus::DestroyedObject || xfVal == Il2CppAudioStatus::InvalidObjectType) {
        // Transform destroyed or swapped to a replacement -> ZERO setter icalls!
        FreeEntryGcHandles(entry);
        entry = {};
        if (diagnostics_.trackedListenerCount > 0u) diagnostics_.trackedListenerCount--;
        diagnostics_.destroyedOrReplacedSkips++;
        outSkippedDestroyedOrReplaced = true;
        return Il2CppAudioStatus::Ok;
    }
    if (xfVal != Il2CppAudioStatus::Ok) {
        return xfVal;
    }

    if (!SehSetVec3(setPosition_, CallTarget(xfObj, xfNative), &entry.savedPose.position)) {
        diagnostics_.readFaults++;
        return Il2CppAudioStatus::ReadFault;
    }

    // Revalidate again before rotation setter!
    Il2CppObject* validatedXfObj = xfObj;
    Il2CppAudioStatus midVal =
        ValidateLiveNativePtr(targetListener, entry.listenerNativePtr, &liveListenerNative);
    if (midVal == Il2CppAudioStatus::Ok) {
        midVal = ResolveListenerTransform(targetListener, liveListenerNative, entry.transformNativePtr, &xfObj, &xfNative, validatedXfObj);
    }
    if (midVal == Il2CppAudioStatus::DestroyedObject || midVal == Il2CppAudioStatus::InvalidObjectType) {
        FreeEntryGcHandles(entry);
        entry = {};
        if (diagnostics_.trackedListenerCount > 0u) diagnostics_.trackedListenerCount--;
        diagnostics_.destroyedOrReplacedSkips++;
        outSkippedDestroyedOrReplaced = true;
        return Il2CppAudioStatus::Ok;
    }
    if (midVal != Il2CppAudioStatus::Ok) {
        return midVal;
    }

    if (!SehSetQuat(setRotation_, CallTarget(xfObj, xfNative), &entry.savedPose.rotation)) {
        diagnostics_.readFaults++;
        return Il2CppAudioStatus::ReadFault;
    }

    // Revalidate and verify read-back before clearing tracked entry.
    Il2CppAudioStatus postVal =
        ValidateLiveNativePtr(targetListener, entry.listenerNativePtr, &liveListenerNative);
    if (postVal == Il2CppAudioStatus::Ok) {
        postVal = ResolveListenerTransform(targetListener, liveListenerNative, entry.transformNativePtr, &xfObj, &xfNative, validatedXfObj);
    }
    if (postVal == Il2CppAudioStatus::DestroyedObject || postVal == Il2CppAudioStatus::InvalidObjectType) {
        FreeEntryGcHandles(entry);
        entry = {};
        if (diagnostics_.trackedListenerCount > 0u) diagnostics_.trackedListenerCount--;
        diagnostics_.destroyedOrReplacedSkips++;
        outSkippedDestroyedOrReplaced = true;
        return Il2CppAudioStatus::Ok;
    }
    if (postVal != Il2CppAudioStatus::Ok) {
        return postVal;
    }

    Il2CppAudioPose readBack{};
    void* postTarget = CallTarget(xfObj, xfNative);
    if (!SehGetVec3(getPosition_, postTarget, &readBack.position) ||
        !SehGetQuat(getRotation_, postTarget, &readBack.rotation)) {
        diagnostics_.readFaults++;
        return Il2CppAudioStatus::ReadFault;
    }

    if (!Vec3Close(readBack.position, entry.savedPose.position) ||
        !QuatClose(readBack.rotation, entry.savedPose.rotation)) {
        diagnostics_.verificationFailures++;
        // Retain entry and GC handles so caller can retry restoration.
        return Il2CppAudioStatus::WriteVerificationFailed;
    }

    FreeEntryGcHandles(entry);
    entry = {};
    if (diagnostics_.trackedListenerCount > 0u) diagnostics_.trackedListenerCount--;
    diagnostics_.totalRestorations++;
    return Il2CppAudioStatus::Ok;
}

Il2CppAudioStatus Il2CppAudioListenerBridge::RestoreListener(Il2CppObject* listenerObject) noexcept {
    if (!listenerObject) return Il2CppAudioStatus::InvalidArgument;
    if (!initialized_) return Il2CppAudioStatus::NotInitialized;
    if (!IsOwnerThread()) return Il2CppAudioStatus::WrongThread;
    if (!diagnostics_.supportsReversibleSync) return Il2CppAudioStatus::MissingExport;

    void* liveNative = nullptr;
    const Il2CppAudioStatus probeSt = ValidateManagedObject(listenerObject, audioListenerClass_, nullptr, &liveNative);
    int32_t idx = -1;
    if (probeSt == Il2CppAudioStatus::Ok && liveNative != nullptr) {
        idx = FindTrackedByListenerNativePtr(liveNative, nullptr);
    }
    if (idx < 0) {
        for (size_t i = 0u; i < trackedHighWater_; ++i) {
            if (tracked_[i].occupied && tracked_[i].listenerObject == listenerObject) {
                idx = static_cast<int32_t>(i);
                break;
            }
        }
    }
    if (idx < 0) {
        return Il2CppAudioStatus::NotTracked;
    }

    bool skipped = false;
    return RestoreEntry(tracked_[idx], skipped);
}

Il2CppAudioStatus Il2CppAudioListenerBridge::RestoreAll(Il2CppAudioRestoreSummary* outSummary) noexcept {
    if (outSummary) *outSummary = {};
    if (!initialized_) return Il2CppAudioStatus::NotInitialized;
    if (!IsOwnerThread()) return Il2CppAudioStatus::WrongThread;

    Il2CppAudioRestoreSummary summary{};
    Il2CppAudioStatus firstError = Il2CppAudioStatus::Ok;

    for (size_t i = 0u; i < trackedHighWater_; ++i) {
        if (!tracked_[i].occupied) continue;
        summary.attemptedCount++;
        bool skipped = false;
        const Il2CppAudioStatus st = RestoreEntry(tracked_[i], skipped);
        if (st == Il2CppAudioStatus::Ok) {
            if (skipped) {
                summary.skippedDestroyedOrReplacedCount++;
            } else {
                summary.restoredCount++;
            }
        } else {
            summary.faultCount++;
            if (firstError == Il2CppAudioStatus::Ok) {
                firstError = st;
            }
        }
    }

    while (trackedHighWater_ > 0u && !tracked_[trackedHighWater_ - 1u].occupied) {
        --trackedHighWater_;
    }

    if (outSummary) *outSummary = summary;
    return firstError;
}

const char* Il2CppAudioListenerBridge::StatusName(Il2CppAudioStatus status) noexcept {
    switch (status) {
    case Il2CppAudioStatus::Ok: return "Ok";
    case Il2CppAudioStatus::NotInitialized: return "NotInitialized";
    case Il2CppAudioStatus::WrongThread: return "WrongThread";
    case Il2CppAudioStatus::InvalidArgument: return "InvalidArgument";
    case Il2CppAudioStatus::InvalidValue: return "InvalidValue";
    case Il2CppAudioStatus::MissingExport: return "MissingExport";
    case Il2CppAudioStatus::InvalidObjectType: return "InvalidObjectType";
    case Il2CppAudioStatus::DestroyedObject: return "DestroyedObject";
    case Il2CppAudioStatus::NoActiveListener: return "NoActiveListener";
    case Il2CppAudioStatus::ReadFault: return "ReadFault";
    case Il2CppAudioStatus::CapacityReached: return "CapacityReached";
    case Il2CppAudioStatus::NotTracked: return "NotTracked";
    case Il2CppAudioStatus::WriteVerificationFailed: return "WriteVerificationFailed";
    case Il2CppAudioStatus::AllocationFailed: return "AllocationFailed";
    default: return "Unknown";
    }
}

} // namespace ugevr::il2cpp
