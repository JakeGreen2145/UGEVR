#include "Il2CppDepthTextureDiscovery.h"

#include <cstring>

namespace ugevr::il2cpp {
namespace {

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

bool SehGetInt32(int32_t (*fn)(void*), void* target, int32_t* outValue) noexcept {
    *outValue = 0;
    __try {
        *outValue = fn(target);
        return true;
    } __except (SehFilter(GetExceptionCode())) {
        *outValue = 0;
        return false;
    }
}

bool SehSetInt32(void (*fn)(void*, int32_t), void* target, int32_t value) noexcept {
    __try {
        fn(target, value);
        return true;
    } __except (SehFilter(GetExceptionCode())) {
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

bool SehGetGlobalTexture(void* (*fn)(int32_t), int32_t propId, void** outPtr) noexcept {
    *outPtr = nullptr;
    __try {
        *outPtr = fn(propId);
        return true;
    } __except (SehFilter(GetExceptionCode())) {
        *outPtr = nullptr;
        return false;
    }
}

bool SehPropertyToIdDirect(
    Il2CppString* (*stringNewFn)(const char*),
    int32_t (*propToIdFn)(Il2CppString*),
    const char* name,
    int32_t* outId) noexcept {
    *outId = 0;
    __try {
        Il2CppString* s = stringNewFn(name);
        if (!s) return false;
        *outId = propToIdFn(s);
        return true;
    } __except (SehFilter(GetExceptionCode())) {
        *outId = 0;
        return false;
    }
}

template <typename SpanT>
bool SehPropertyToIdInjected(
    int32_t (*propToIdFn)(const SpanT*),
    const wchar_t* wideName,
    int32_t length,
    int32_t* outId) noexcept {
    *outId = 0;
    SpanT span{ wideName, length };
    __try {
        *outId = propToIdFn(&span);
        return true;
    } __except (SehFilter(GetExceptionCode())) {
        *outId = 0;
        return false;
    }
}

bool SehMarshalObject(
    Il2CppDepthMarshalObjectFn fn,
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

} // namespace

Il2CppDepthTextureDiscovery::~Il2CppDepthTextureDiscovery() noexcept {
    if (initialized_ && IsOwnerThread()) {
        (void)Reset();
    }
    // Off-thread or failed-restore custody: detach any remaining GC handles without calling
    // il2cpp_gchandle_free off-thread or releasing un-restored camera wrappers prematurely.
    for (size_t i = 0u; i < trackedHighWater_; ++i) {
        tracked_[i].occupied = false;
        tracked_[i].managedObject = nullptr;
        tracked_[i].nativePtr = nullptr;
        tracked_[i].gcHandle = 0u;
        tracked_[i].originalMode = 0u;
    }
    trackedHighWater_ = 0u;
    initialized_ = false;
}

bool Il2CppDepthTextureDiscovery::IsOwnerThread() const noexcept {
    return ownerThreadId_ != 0u && GetCurrentThreadId() == ownerThreadId_;
}

void* Il2CppDepthTextureDiscovery::CallTarget(Il2CppObject* managedObj, void* nativePtr) const noexcept {
    return (diagnostics_.abiMode == Il2CppDepthAbiMode::Marshalled6000)
        ? nativePtr
        : static_cast<void*>(managedObj);
}

void Il2CppDepthTextureDiscovery::FreeEntryGcHandle(TrackedCameraEntry& entry) noexcept {
    if (entry.gcHandle != 0u && api_ != nullptr) {
        (void)api_->FreeGcHandle(entry.gcHandle);
        entry.gcHandle = 0u;
    }
}

int32_t Il2CppDepthTextureDiscovery::FindTrackedByNativePtr(void* nativePtr, int32_t* outFreeIdx) const noexcept {
    int32_t firstFree = -1;
    for (size_t i = 0u; i < trackedHighWater_; ++i) {
        if (tracked_[i].occupied) {
            if (tracked_[i].nativePtr == nativePtr) {
                return static_cast<int32_t>(i);
            }
        } else if (firstFree < 0) {
            firstFree = static_cast<int32_t>(i);
        }
    }
    if (firstFree < 0 && trackedHighWater_ < kMaxTrackedCameras) {
        firstFree = static_cast<int32_t>(trackedHighWater_);
    }
    if (outFreeIdx) *outFreeIdx = firstFree;
    return -1;
}

Il2CppDepthStatus Il2CppDepthTextureDiscovery::ValidateLiveNativePtr(
    Il2CppObject* object,
    void* expectedNativePtr,
    void** outNativePtr) noexcept {
    if (outNativePtr) *outNativePtr = nullptr;
    if (!object) return Il2CppDepthStatus::InvalidArgument;
    if (!api_) return Il2CppDepthStatus::MissingExport;

    void* nativePtr = nullptr;
    const Il2CppRuntimeStatus ptrSt = api_->TryReadCachedNativePtr(object, &nativePtr);
    if (ptrSt == Il2CppRuntimeStatus::DestroyedObject) {
        return Il2CppDepthStatus::DestroyedObject;
    }
    if (ptrSt == Il2CppRuntimeStatus::NotUnityObject) {
        return Il2CppDepthStatus::InvalidObjectType;
    }
    if (ptrSt == Il2CppRuntimeStatus::ReadFault) {
        diagnostics_.readFaults++;
        return Il2CppDepthStatus::ReadFault;
    }
    if (ptrSt != Il2CppRuntimeStatus::Ok || nativePtr == nullptr) {
        return Il2CppDepthStatus::DestroyedObject;
    }
    if (expectedNativePtr != nullptr && nativePtr != expectedNativePtr) {
        return Il2CppDepthStatus::DestroyedObject;
    }

    if (outNativePtr) *outNativePtr = nativePtr;
    return Il2CppDepthStatus::Ok;
}

Il2CppDepthStatus Il2CppDepthTextureDiscovery::ValidateManagedObject(
    Il2CppObject* object,
    Il2CppClass* requiredClass,
    void* expectedNativePtr,
    void** outNativePtr) noexcept {
    if (outNativePtr) *outNativePtr = nullptr;
    if (!object) return Il2CppDepthStatus::InvalidArgument;
    if (!api_ || !requiredClass) return Il2CppDepthStatus::MissingExport;

    void* nativePtr = nullptr;
    const Il2CppRuntimeStatus ptrSt = api_->TryReadCachedNativePtr(object, &nativePtr);
    if (ptrSt == Il2CppRuntimeStatus::DestroyedObject) {
        return Il2CppDepthStatus::DestroyedObject;
    }
    if (ptrSt == Il2CppRuntimeStatus::NotUnityObject) {
        return Il2CppDepthStatus::InvalidObjectType;
    }
    if (ptrSt == Il2CppRuntimeStatus::ReadFault) {
        diagnostics_.readFaults++;
        return Il2CppDepthStatus::ReadFault;
    }
    if (ptrSt != Il2CppRuntimeStatus::Ok || nativePtr == nullptr) {
        return Il2CppDepthStatus::DestroyedObject;
    }

    const auto& exports = api_->Exports();
    if (!exports.object_get_class) {
        return Il2CppDepthStatus::MissingExport;
    }

    Il2CppClass* objClass = nullptr;
    if (!SehReadObjectClass(exports.object_get_class, object, &objClass)) {
        diagnostics_.readFaults++;
        return Il2CppDepthStatus::ReadFault;
    }
    if (!objClass) {
        return Il2CppDepthStatus::InvalidObjectType;
    }

    bool isSub = false;
    const Il2CppRuntimeStatus subSt = api_->IsSubclassOf(objClass, requiredClass, &isSub);
    if (subSt != Il2CppRuntimeStatus::Ok) {
        return Il2CppDepthStatus::MissingExport;
    }
    if (!isSub) {
        return Il2CppDepthStatus::InvalidObjectType;
    }

    if (expectedNativePtr != nullptr && nativePtr != expectedNativePtr) {
        return Il2CppDepthStatus::DestroyedObject;
    }

    if (outNativePtr) *outNativePtr = nativePtr;
    return Il2CppDepthStatus::Ok;
}

Il2CppDepthStatus Il2CppDepthTextureDiscovery::Initialize(
    Il2CppRuntimeApi& runtimeApi,
    Il2CppDepthAbiMode abiOverride,
    Il2CppDepthMarshalObjectFn marshalNativeObject,
    void* marshalUser) noexcept {
    if (!runtimeApi.IsInitialized()) {
        return Il2CppDepthStatus::InvalidArgument;
    }

    if (initialized_) {
        if (!IsOwnerThread()) {
            return Il2CppDepthStatus::WrongThread;
        }
        const Il2CppDepthStatus resetSt = Reset();
        if (resetSt != Il2CppDepthStatus::Ok) {
            return resetSt;
        }
    }

    diagnostics_ = {};
    api_ = &runtimeApi;
    marshalNativeObject_ = marshalNativeObject;
    marshalUser_ = marshalUser;
    cameraClass_ = nullptr;
    textureClass_ = nullptr;
    getDepthTextureMode_ = nullptr;
    setDepthTextureMode_ = nullptr;
    propertyToIdDirect_ = nullptr;
    propertyToIdInjected_ = nullptr;
    getGlobalTexture_ = nullptr;
    getNativeTexturePtr_ = nullptr;
    getTextureWidth_ = nullptr;
    getTextureHeight_ = nullptr;
    stringNew_ = nullptr;

    HMODULE mod = runtimeApi.Module();
    auto resolveIcall = reinterpret_cast<ResolveIcallFn>(GetProcAddress(mod, "il2cpp_resolve_icall"));
    diagnostics_.hasResolveIcallExport = (resolveIcall != nullptr);
    if (!resolveIcall) {
        api_ = nullptr;
        return Il2CppDepthStatus::MissingExport;
    }

    stringNew_ = reinterpret_cast<StringNewFn>(GetProcAddress(mod, "il2cpp_string_new"));

    // Resolve Camera & Texture classes + cached m_CachedPtr offset.
    size_t cachedPtrOffset = 0u;
    (void)runtimeApi.ResolveUnityObjectCachedPtrOffset(&cachedPtrOffset);

    Il2CppClass* camCls = nullptr;
    if (runtimeApi.FindClass("UnityEngine", "Camera", &camCls, "UnityEngine.CoreModule.dll", false) == Il2CppRuntimeStatus::Ok && camCls) {
        cameraClass_ = camCls;
        diagnostics_.hasCameraClass = true;
    }

    Il2CppClass* texCls = nullptr;
    if (runtimeApi.FindClass("UnityEngine", "Texture", &texCls, "UnityEngine.CoreModule.dll", false) == Il2CppRuntimeStatus::Ok && texCls) {
        textureClass_ = texCls;
        diagnostics_.hasTextureClass = true;
    }

    diagnostics_.hasGcHandles = HasCapability(runtimeApi.Capabilities(), Il2CppRuntimeCapabilities::GcHandles);

    // Probe Direct 2018-2023 vs Unity 6000 _Injected icalls.
    auto getMode6000 = ResolveSingle<GetInt32Fn>(resolveIcall, "UnityEngine.Camera::get_depthTextureMode_Injected");
    auto setMode6000 = ResolveSingle<SetInt32Fn>(resolveIcall, "UnityEngine.Camera::set_depthTextureMode_Injected");
    auto propId6000 = ResolveSingle<PropertyToIdInjectedFn>(resolveIcall, "UnityEngine.Shader::PropertyToID_Injected");
    auto getGlobal6000 = ResolveSingle<GetGlobalTextureFn>(resolveIcall, "UnityEngine.Shader::GetGlobalTextureImpl_Injected");
    if (!getGlobal6000) {
        getGlobal6000 = ResolveSingle<GetGlobalTextureFn>(resolveIcall, "UnityEngine.Shader::GetGlobalTexture_Injected");
    }
    auto getNativeTex6000 = ResolveSingle<GetPtrFn>(resolveIcall, "UnityEngine.Texture::GetNativeTexturePtr_Injected");
    auto getWidth6000 = ResolveSingle<GetInt32Fn>(resolveIcall, "UnityEngine.Texture::GetDataWidth_Injected");
    auto getHeight6000 = ResolveSingle<GetInt32Fn>(resolveIcall, "UnityEngine.Texture::GetDataHeight_Injected");

    auto getModeDirect = ResolveSingle<GetInt32Fn>(resolveIcall, "UnityEngine.Camera::get_depthTextureMode");
    auto setModeDirect = ResolveSingle<SetInt32Fn>(resolveIcall, "UnityEngine.Camera::set_depthTextureMode");
    auto propIdDirect = ResolveSingle<PropertyToIdDirectFn>(resolveIcall, "UnityEngine.Shader::PropertyToID");
    auto getGlobalDirect = ResolveSingle<GetGlobalTextureFn>(resolveIcall, "UnityEngine.Shader::GetGlobalTextureImpl");
    if (!getGlobalDirect) {
        getGlobalDirect = ResolveSingle<GetGlobalTextureFn>(resolveIcall, "UnityEngine.Shader::GetGlobalTexture");
    }
    auto getNativeTexDirect = ResolveSingle<GetPtrFn>(resolveIcall, "UnityEngine.Texture::GetNativeTexturePtr");
    auto getWidthDirect = ResolveSingle<GetInt32Fn>(resolveIcall, "UnityEngine.Texture::GetDataWidth");
    auto getHeightDirect = ResolveSingle<GetInt32Fn>(resolveIcall, "UnityEngine.Texture::GetDataHeight");

    const bool hasAny6000 = (getMode6000 || setMode6000 || propId6000 || getGlobal6000 || getNativeTex6000);
    const bool hasAnyDirect = (getModeDirect || setModeDirect || propIdDirect || getGlobalDirect || getNativeTexDirect);

    Il2CppDepthAbiMode selectedMode = abiOverride;
    if (selectedMode == Il2CppDepthAbiMode::Unknown) {
        if (hasAny6000) {
            selectedMode = Il2CppDepthAbiMode::Marshalled6000;
        } else if (hasAnyDirect) {
            selectedMode = Il2CppDepthAbiMode::Direct2018To2023;
        }
    }

    if (selectedMode == Il2CppDepthAbiMode::Unknown) {
        api_ = nullptr;
        return Il2CppDepthStatus::MissingExport;
    }

    diagnostics_.abiMode = selectedMode;
    uint32_t resolvedCount = 0u;

    if (selectedMode == Il2CppDepthAbiMode::Marshalled6000) {
        getDepthTextureMode_ = getMode6000;
        setDepthTextureMode_ = setMode6000;
        propertyToIdInjected_ = propId6000;
        getGlobalTexture_ = getGlobal6000;
        getNativeTexturePtr_ = getNativeTex6000;
        getTextureWidth_ = getWidth6000;
        getTextureHeight_ = getHeight6000;
    } else {
        getDepthTextureMode_ = getModeDirect;
        setDepthTextureMode_ = setModeDirect;
        propertyToIdDirect_ = propIdDirect;
        getGlobalTexture_ = getGlobalDirect;
        getNativeTexturePtr_ = getNativeTexDirect;
        getTextureWidth_ = getWidthDirect;
        getTextureHeight_ = getHeightDirect;
    }

    if (getDepthTextureMode_) ++resolvedCount;
    if (setDepthTextureMode_) ++resolvedCount;
    if (propertyToIdDirect_ || propertyToIdInjected_) ++resolvedCount;
    if (getGlobalTexture_) ++resolvedCount;
    if (getNativeTexturePtr_) ++resolvedCount;
    if (getTextureWidth_) ++resolvedCount;
    if (getTextureHeight_) ++resolvedCount;

    diagnostics_.resolvedIcallCount = resolvedCount;
    diagnostics_.hasGetDepthTextureMode = (getDepthTextureMode_ != nullptr);
    diagnostics_.hasSetDepthTextureMode = (setDepthTextureMode_ != nullptr);
    diagnostics_.hasPropertyToId = (propertyToIdDirect_ != nullptr || propertyToIdInjected_ != nullptr);
    diagnostics_.hasGetGlobalTexture = (getGlobalTexture_ != nullptr);
    diagnostics_.hasGetNativeTexturePtr = (getNativeTexturePtr_ != nullptr);
    diagnostics_.hasTextureDimensions = (getTextureWidth_ != nullptr && getTextureHeight_ != nullptr);

    // Cache Shader.PropertyToID handles ONCE at init so steady-state queries do 0 string/heap allocs.
    bool resolvedPropertyIds = false;
    int32_t depthPropId = 0;
    int32_t motionPropId = 0;
    if (selectedMode == Il2CppDepthAbiMode::Marshalled6000 && propertyToIdInjected_) {
        static constexpr wchar_t kDepthNameW[] = L"_CameraDepthTexture";
        static constexpr wchar_t kMotionNameW[] = L"_CameraMotionVectorsTexture";
        const bool ok1 = SehPropertyToIdInjected(
            propertyToIdInjected_, kDepthNameW, static_cast<int32_t>((sizeof(kDepthNameW) / sizeof(wchar_t)) - 1u), &depthPropId);
        const bool ok2 = SehPropertyToIdInjected(
            propertyToIdInjected_, kMotionNameW, static_cast<int32_t>((sizeof(kMotionNameW) / sizeof(wchar_t)) - 1u), &motionPropId);
        if (!ok1 || !ok2) {
            diagnostics_.readFaults++;
        } else {
            resolvedPropertyIds = (depthPropId != 0 && motionPropId != 0);
        }
    } else if (selectedMode == Il2CppDepthAbiMode::Direct2018To2023 && propertyToIdDirect_ && stringNew_) {
        const bool ok1 = SehPropertyToIdDirect(stringNew_, propertyToIdDirect_, "_CameraDepthTexture", &depthPropId);
        const bool ok2 = SehPropertyToIdDirect(stringNew_, propertyToIdDirect_, "_CameraMotionVectorsTexture", &motionPropId);
        if (!ok1 || !ok2) {
            diagnostics_.readFaults++;
        } else {
            resolvedPropertyIds = (depthPropId != 0 && motionPropId != 0);
        }
    }

    diagnostics_.depthPropertyId = resolvedPropertyIds ? depthPropId : 0;
    diagnostics_.motionVectorsPropertyId = resolvedPropertyIds ? motionPropId : 0;

    diagnostics_.supportsDepthModeControl =
        diagnostics_.hasCameraClass &&
        diagnostics_.hasGcHandles &&
        diagnostics_.hasGetDepthTextureMode &&
        diagnostics_.hasSetDepthTextureMode;

    diagnostics_.supportsGlobalTextureQuery =
        resolvedPropertyIds &&
        diagnostics_.hasGetGlobalTexture &&
        diagnostics_.hasGetNativeTexturePtr &&
        (selectedMode == Il2CppDepthAbiMode::Marshalled6000 || diagnostics_.hasTextureClass);

    const bool hasAnyCapability =
        (diagnostics_.hasCameraClass && diagnostics_.hasGetDepthTextureMode) ||
        diagnostics_.supportsGlobalTextureQuery;

    if (!hasAnyCapability) {
        api_ = nullptr;
        return Il2CppDepthStatus::MissingExport;
    }

    ownerThreadId_ = GetCurrentThreadId();
    initialized_ = true;
    diagnostics_.initialized = true;
    diagnostics_.ownerThreadId = ownerThreadId_;
    return Il2CppDepthStatus::Ok;
}

Il2CppDepthStatus Il2CppDepthTextureDiscovery::Reset() noexcept {
    if (!initialized_) {
        return Il2CppDepthStatus::Ok;
    }
    if (!IsOwnerThread()) {
        return Il2CppDepthStatus::WrongThread;
    }

    const Il2CppDepthStatus restoreSt = RestoreAll(nullptr);
    if (restoreSt != Il2CppDepthStatus::Ok) {
        // Fail closed: keep initialized_, icalls, and un-restored entries/GC handles intact for retry.
        return restoreSt;
    }

    api_ = nullptr;
    marshalNativeObject_ = nullptr;
    marshalUser_ = nullptr;
    cameraClass_ = nullptr;
    textureClass_ = nullptr;
    getDepthTextureMode_ = nullptr;
    setDepthTextureMode_ = nullptr;
    propertyToIdDirect_ = nullptr;
    propertyToIdInjected_ = nullptr;
    getGlobalTexture_ = nullptr;
    getNativeTexturePtr_ = nullptr;
    getTextureWidth_ = nullptr;
    getTextureHeight_ = nullptr;
    stringNew_ = nullptr;
    trackedHighWater_ = 0u;
    ownerThreadId_ = 0u;
    initialized_ = false;
    diagnostics_ = {};
    return Il2CppDepthStatus::Ok;
}

Il2CppDepthStatus Il2CppDepthTextureDiscovery::ReadDepthTextureMode(
    Il2CppObject* cameraObject,
    uint32_t* outModeFlags) noexcept {
    if (outModeFlags) *outModeFlags = 0u;
    if (!outModeFlags || !cameraObject) return Il2CppDepthStatus::InvalidArgument;
    if (!initialized_) return Il2CppDepthStatus::NotInitialized;
    if (!IsOwnerThread()) return Il2CppDepthStatus::WrongThread;
    if (!getDepthTextureMode_ || !cameraClass_) return Il2CppDepthStatus::MissingExport;

    void* nativePtr = nullptr;
    const Il2CppDepthStatus valSt = ValidateManagedObject(cameraObject, cameraClass_, nullptr, &nativePtr);
    if (valSt != Il2CppDepthStatus::Ok) return valSt;

    int32_t rawMode = 0;
    if (!SehGetInt32(getDepthTextureMode_, CallTarget(cameraObject, nativePtr), &rawMode)) {
        diagnostics_.readFaults++;
        return Il2CppDepthStatus::ReadFault;
    }

    const uint32_t mode = static_cast<uint32_t>(rawMode);
    if (!IsValidDepthModeFlags(mode)) {
        return Il2CppDepthStatus::InvalidValue;
    }

    *outModeFlags = mode;
    diagnostics_.totalModeReads++;
    return Il2CppDepthStatus::Ok;
}

Il2CppDepthStatus Il2CppDepthTextureDiscovery::ConfigureDepthTextureMode(
    Il2CppObject* cameraObject,
    uint32_t modeFlags,
    bool replaceExisting) noexcept {
    if (!cameraObject) return Il2CppDepthStatus::InvalidArgument;
    if (!IsValidDepthModeFlags(modeFlags)) return Il2CppDepthStatus::InvalidValue;
    if (!initialized_) return Il2CppDepthStatus::NotInitialized;
    if (!IsOwnerThread()) return Il2CppDepthStatus::WrongThread;
    if (!diagnostics_.supportsDepthModeControl) return Il2CppDepthStatus::MissingExport;

    void* nativePtr = nullptr;
    const Il2CppDepthStatus valSt = ValidateManagedObject(cameraObject, cameraClass_, nullptr, &nativePtr);
    if (valSt != Il2CppDepthStatus::Ok) return valSt;

    int32_t rawCurrent = 0;
    if (!SehGetInt32(getDepthTextureMode_, CallTarget(cameraObject, nativePtr), &rawCurrent)) {
        diagnostics_.readFaults++;
        return Il2CppDepthStatus::ReadFault;
    }
    const uint32_t currentMode = static_cast<uint32_t>(rawCurrent);
    if (!IsValidDepthModeFlags(currentMode)) {
        return Il2CppDepthStatus::InvalidValue;
    }

    const uint32_t targetMode = replaceExisting ? modeFlags : (currentMode | modeFlags);

    // Check if an existing entry has the same managed wrapper pointing to a DIFFERENT (replaced)
    // native camera; retire that stale entry cleanly so we never apply old originals to a new camera.
    for (size_t i = 0u; i < trackedHighWater_; ++i) {
        if (tracked_[i].occupied &&
            tracked_[i].managedObject == cameraObject &&
            tracked_[i].nativePtr != nativePtr) {
            FreeEntryGcHandle(tracked_[i]);
            tracked_[i] = {};
            if (diagnostics_.trackedCameraCount > 0u) diagnostics_.trackedCameraCount--;
            diagnostics_.destroyedOrReplacedSkips++;
        }
    }

    int32_t freeIdx = -1;
    int32_t existingIdx = FindTrackedByNativePtr(nativePtr, &freeIdx);
    bool newlyTracked = false;
    int32_t slotIdx = existingIdx;

    if (existingIdx < 0) {
        if (freeIdx < 0) {
            return Il2CppDepthStatus::CapacityReached;
        }
        Il2CppGcHandle gcHandle = 0u;
        if (api_->CreateGcHandle(cameraObject, Il2CppGcHandleKind::Strong, &gcHandle) != Il2CppRuntimeStatus::Ok ||
            gcHandle == 0u) {
            return Il2CppDepthStatus::AllocationFailed;
        }
        slotIdx = freeIdx;
        // Record original state BEFORE invoking set_depthTextureMode.
        TrackedCameraEntry& slot = tracked_[slotIdx];
        slot.occupied = true;
        slot.managedObject = cameraObject;
        slot.nativePtr = nativePtr;
        slot.gcHandle = gcHandle;
        slot.originalMode = currentMode;
        if (static_cast<size_t>(slotIdx) + 1u > trackedHighWater_) {
            trackedHighWater_ = static_cast<size_t>(slotIdx) + 1u;
        }
        diagnostics_.trackedCameraCount++;
        newlyTracked = true;
    }

    // Revalidate nativePtr immediately before writing (CLR class was already verified above).
    void* writeNativePtr = nullptr;
    const Il2CppDepthStatus preWriteVal = ValidateLiveNativePtr(cameraObject, nativePtr, &writeNativePtr);
    if (preWriteVal != Il2CppDepthStatus::Ok) {
        if (newlyTracked) {
            FreeEntryGcHandle(tracked_[slotIdx]);
            tracked_[slotIdx] = {};
            diagnostics_.trackedCameraCount--;
        }
        return preWriteVal;
    }

    if (!SehSetInt32(setDepthTextureMode_, CallTarget(cameraObject, writeNativePtr), static_cast<int32_t>(targetMode))) {
        diagnostics_.readFaults++;
        // Keep entry tracked for caller restoration in case the setter mutated before faulting.
        return Il2CppDepthStatus::ReadFault;
    }

    // Read-back verification (revalidating object liveness & native identity first).
    void* postWriteNativePtr = nullptr;
    const Il2CppDepthStatus postVal = ValidateLiveNativePtr(cameraObject, nativePtr, &postWriteNativePtr);
    if (postVal != Il2CppDepthStatus::Ok) {
        if (postVal == Il2CppDepthStatus::DestroyedObject) {
            FreeEntryGcHandle(tracked_[slotIdx]);
            tracked_[slotIdx] = {};
            if (diagnostics_.trackedCameraCount > 0u) diagnostics_.trackedCameraCount--;
            diagnostics_.destroyedOrReplacedSkips++;
        }
        return postVal;
    }

    int32_t readBack = 0;
    if (!SehGetInt32(getDepthTextureMode_, CallTarget(cameraObject, postWriteNativePtr), &readBack)) {
        diagnostics_.readFaults++;
        return Il2CppDepthStatus::ReadFault;
    }

    if (static_cast<uint32_t>(readBack) != targetMode) {
        diagnostics_.verificationFailures++;
        if (newlyTracked && static_cast<uint32_t>(readBack) == currentMode) {
            // Setter rejected cleanly without mutating -> release the newly added slot.
            FreeEntryGcHandle(tracked_[slotIdx]);
            tracked_[slotIdx] = {};
            if (diagnostics_.trackedCameraCount > 0u) diagnostics_.trackedCameraCount--;
        }
        return Il2CppDepthStatus::WriteVerificationFailed;
    }

    diagnostics_.totalModeWrites++;
    return Il2CppDepthStatus::Ok;
}

Il2CppDepthStatus Il2CppDepthTextureDiscovery::RestoreEntry(
    TrackedCameraEntry& entry,
    bool& outSkippedDestroyedOrReplaced) noexcept {
    outSkippedDestroyedOrReplaced = false;
    if (!entry.occupied) return Il2CppDepthStatus::NotTracked;

    Il2CppObject* targetObj = nullptr;
    if (entry.gcHandle != 0u) {
        (void)api_->GetGcHandleTarget(entry.gcHandle, &targetObj);
    }
    if (!targetObj) {
        targetObj = entry.managedObject;
    }

    void* currentNativePtr = nullptr;
    const Il2CppDepthStatus valSt = ValidateManagedObject(targetObj, cameraClass_, entry.nativePtr, &currentNativePtr);
    if (valSt == Il2CppDepthStatus::DestroyedObject || valSt == Il2CppDepthStatus::InvalidObjectType) {
        // Original native camera was destroyed or replaced -> zero setter icalls!
        FreeEntryGcHandle(entry);
        entry = {};
        if (diagnostics_.trackedCameraCount > 0u) diagnostics_.trackedCameraCount--;
        diagnostics_.destroyedOrReplacedSkips++;
        outSkippedDestroyedOrReplaced = true;
        return Il2CppDepthStatus::Ok;
    }
    if (valSt != Il2CppDepthStatus::Ok) {
        return valSt;
    }

    if (!SehSetInt32(setDepthTextureMode_, CallTarget(targetObj, currentNativePtr), static_cast<int32_t>(entry.originalMode))) {
        diagnostics_.readFaults++;
        return Il2CppDepthStatus::ReadFault;
    }

    // Revalidate nativePtr == entry.nativePtr before read-back verification.
    void* verifyNativePtr = nullptr;
    const Il2CppDepthStatus postVal = ValidateLiveNativePtr(targetObj, entry.nativePtr, &verifyNativePtr);
    if (postVal == Il2CppDepthStatus::DestroyedObject || postVal == Il2CppDepthStatus::InvalidObjectType) {
        FreeEntryGcHandle(entry);
        entry = {};
        if (diagnostics_.trackedCameraCount > 0u) diagnostics_.trackedCameraCount--;
        diagnostics_.destroyedOrReplacedSkips++;
        outSkippedDestroyedOrReplaced = true;
        return Il2CppDepthStatus::Ok;
    }
    if (postVal != Il2CppDepthStatus::Ok) {
        return postVal;
    }

    int32_t readBack = 0;
    if (!SehGetInt32(getDepthTextureMode_, CallTarget(targetObj, verifyNativePtr), &readBack)) {
        diagnostics_.readFaults++;
        return Il2CppDepthStatus::ReadFault;
    }

    if (static_cast<uint32_t>(readBack) != entry.originalMode) {
        diagnostics_.verificationFailures++;
        // Retain entry and GC handle so caller can retry restoration.
        return Il2CppDepthStatus::WriteVerificationFailed;
    }

    FreeEntryGcHandle(entry);
    entry = {};
    if (diagnostics_.trackedCameraCount > 0u) diagnostics_.trackedCameraCount--;
    diagnostics_.totalRestorations++;
    return Il2CppDepthStatus::Ok;
}

Il2CppDepthStatus Il2CppDepthTextureDiscovery::RestoreCamera(Il2CppObject* cameraObject) noexcept {
    if (!cameraObject) return Il2CppDepthStatus::InvalidArgument;
    if (!initialized_) return Il2CppDepthStatus::NotInitialized;
    if (!IsOwnerThread()) return Il2CppDepthStatus::WrongThread;
    if (!diagnostics_.supportsDepthModeControl) return Il2CppDepthStatus::MissingExport;

    // Locate entry by exact live nativePtr first, or fallback to managedObject if destroyed/replaced.
    void* liveNativePtr = nullptr;
    const Il2CppDepthStatus probeSt = ValidateManagedObject(cameraObject, cameraClass_, nullptr, &liveNativePtr);
    int32_t idx = -1;
    if (probeSt == Il2CppDepthStatus::Ok && liveNativePtr != nullptr) {
        idx = FindTrackedByNativePtr(liveNativePtr, nullptr);
    }
    if (idx < 0) {
        for (size_t i = 0u; i < trackedHighWater_; ++i) {
            if (tracked_[i].occupied && tracked_[i].managedObject == cameraObject) {
                idx = static_cast<int32_t>(i);
                break;
            }
        }
    }
    if (idx < 0) {
        return Il2CppDepthStatus::NotTracked;
    }

    bool skipped = false;
    return RestoreEntry(tracked_[idx], skipped);
}

Il2CppDepthStatus Il2CppDepthTextureDiscovery::RestoreAll(Il2CppDepthRestoreSummary* outSummary) noexcept {
    if (outSummary) *outSummary = {};
    if (!initialized_) return Il2CppDepthStatus::NotInitialized;
    if (!IsOwnerThread()) return Il2CppDepthStatus::WrongThread;

    Il2CppDepthRestoreSummary summary{};
    Il2CppDepthStatus firstError = Il2CppDepthStatus::Ok;

    for (size_t i = 0u; i < trackedHighWater_; ++i) {
        if (!tracked_[i].occupied) continue;
        summary.attemptedCount++;
        bool skipped = false;
        const Il2CppDepthStatus st = RestoreEntry(tracked_[i], skipped);
        if (st == Il2CppDepthStatus::Ok) {
            if (skipped) {
                summary.skippedDestroyedOrReplacedCount++;
            } else {
                summary.restoredCount++;
            }
        } else {
            summary.faultCount++;
            if (firstError == Il2CppDepthStatus::Ok) {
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

Il2CppDepthStatus Il2CppDepthTextureDiscovery::QuerySingleGlobalTexture(
    int32_t propertyId,
    Il2CppGlobalTextureInfo* outInfo) noexcept {
    *outInfo = {};
    if (propertyId == 0) return Il2CppDepthStatus::MissingExport;

    void* rawTex = nullptr;
    if (!SehGetGlobalTexture(getGlobalTexture_, propertyId, &rawTex)) {
        diagnostics_.readFaults++;
        return Il2CppDepthStatus::ReadFault;
    }
    if (!rawTex) {
        // Bound texture not currently present (e.g., before first render pass); not an error.
        return Il2CppDepthStatus::Ok;
    }

    void* callTarget = nullptr;
    if (diagnostics_.abiMode == Il2CppDepthAbiMode::Marshalled6000) {
        outInfo->unityNativePtr = rawTex;
        if (marshalNativeObject_ && textureClass_) {
            Il2CppObject* marshalled = nullptr;
            if (!SehMarshalObject(marshalNativeObject_, rawTex, marshalUser_, &marshalled)) {
                diagnostics_.readFaults++;
                return Il2CppDepthStatus::ReadFault;
            }
            if (!marshalled) {
                return Il2CppDepthStatus::Ok;
            }
            void* verifiedNativePtr = nullptr;
            const Il2CppDepthStatus valSt = ValidateManagedObject(marshalled, textureClass_, rawTex, &verifiedNativePtr);
            if (valSt == Il2CppDepthStatus::DestroyedObject) {
                return Il2CppDepthStatus::Ok;
            }
            if (valSt != Il2CppDepthStatus::Ok) {
                return valSt;
            }
            outInfo->managedObject = marshalled;
        }
        callTarget = rawTex;
    } else {
        auto* texObj = static_cast<Il2CppObject*>(rawTex);
        void* nativePtr = nullptr;
        const Il2CppDepthStatus valSt = ValidateManagedObject(texObj, textureClass_, nullptr, &nativePtr);
        if (valSt == Il2CppDepthStatus::DestroyedObject) {
            return Il2CppDepthStatus::Ok;
        }
        if (valSt != Il2CppDepthStatus::Ok) {
            return valSt;
        }
        outInfo->managedObject = texObj;
        outInfo->unityNativePtr = nativePtr;
        callTarget = static_cast<void*>(texObj);
    }

    void* gpuPtr = nullptr;
    if (!SehGetPtr(getNativeTexturePtr_, callTarget, &gpuPtr)) {
        diagnostics_.readFaults++;
        *outInfo = {};
        return Il2CppDepthStatus::ReadFault;
    }
    if (!gpuPtr) {
        *outInfo = {};
        return Il2CppDepthStatus::Ok;
    }

    outInfo->nativeGpuTexturePtr = gpuPtr;

    if (getTextureWidth_ && getTextureHeight_) {
        int32_t w = 0;
        int32_t h = 0;
        const bool okW = SehGetInt32(getTextureWidth_, callTarget, &w);
        const bool okH = SehGetInt32(getTextureHeight_, callTarget, &h);
        if (!okW || !okH) {
            diagnostics_.readFaults++;
            *outInfo = {};
            return Il2CppDepthStatus::ReadFault;
        }
        if (w > 0 && h > 0) {
            outInfo->width = w;
            outInfo->height = h;
        }
    }

    outInfo->available = true;
    return Il2CppDepthStatus::Ok;
}

Il2CppDepthStatus Il2CppDepthTextureDiscovery::QueryGlobalTextures(
    Il2CppGlobalDepthMotionSnapshot* outSnapshot) noexcept {
    if (!outSnapshot) return Il2CppDepthStatus::InvalidArgument;
    auto fail = [outSnapshot](Il2CppDepthStatus status) noexcept -> Il2CppDepthStatus {
        *outSnapshot = {};
        return status;
    };
    if (!initialized_) return fail(Il2CppDepthStatus::NotInitialized);
    if (!IsOwnerThread()) return fail(Il2CppDepthStatus::WrongThread);
    if (!diagnostics_.supportsGlobalTextureQuery) return fail(Il2CppDepthStatus::MissingExport);

    outSnapshot->depthPropertyId = diagnostics_.depthPropertyId;
    outSnapshot->motionVectorsPropertyId = diagnostics_.motionVectorsPropertyId;

    const Il2CppDepthStatus depthSt =
        QuerySingleGlobalTexture(diagnostics_.depthPropertyId, &outSnapshot->depthTexture);
    if (depthSt != Il2CppDepthStatus::Ok) {
        return fail(depthSt);
    }

    const Il2CppDepthStatus motionSt =
        QuerySingleGlobalTexture(diagnostics_.motionVectorsPropertyId, &outSnapshot->motionVectorsTexture);
    if (motionSt != Il2CppDepthStatus::Ok) {
        return fail(motionSt);
    }

    diagnostics_.totalTextureQueries++;
    return Il2CppDepthStatus::Ok;
}

const char* Il2CppDepthTextureDiscovery::StatusName(Il2CppDepthStatus status) noexcept {
    switch (status) {
    case Il2CppDepthStatus::Ok: return "Ok";
    case Il2CppDepthStatus::NotInitialized: return "NotInitialized";
    case Il2CppDepthStatus::WrongThread: return "WrongThread";
    case Il2CppDepthStatus::InvalidArgument: return "InvalidArgument";
    case Il2CppDepthStatus::InvalidValue: return "InvalidValue";
    case Il2CppDepthStatus::MissingExport: return "MissingExport";
    case Il2CppDepthStatus::InvalidObjectType: return "InvalidObjectType";
    case Il2CppDepthStatus::DestroyedObject: return "DestroyedObject";
    case Il2CppDepthStatus::ReadFault: return "ReadFault";
    case Il2CppDepthStatus::CapacityReached: return "CapacityReached";
    case Il2CppDepthStatus::NotTracked: return "NotTracked";
    case Il2CppDepthStatus::WriteVerificationFailed: return "WriteVerificationFailed";
    case Il2CppDepthStatus::AllocationFailed: return "AllocationFailed";
    default: return "Unknown";
    }
}

} // namespace ugevr::il2cpp
