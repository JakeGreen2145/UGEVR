#include "Il2CppAudioListenerBridge.h"
#include "Il2CppBridgeSupport.h"

#include <cmath>
#include <cstring>

namespace ugevr::il2cpp {
namespace {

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

} // namespace

Il2CppAudioListenerBridge::~Il2CppAudioListenerBridge() noexcept {
    if (initialized_ && IsOwnerThread()) (void)Reset();
}

bool Il2CppAudioListenerBridge::IsOwnerThread() const noexcept {
    return ownerThreadId_ != 0u && GetCurrentThreadId() == ownerThreadId_;
}

void* Il2CppAudioListenerBridge::CallTarget(Il2CppObject* managedObj, void* nativePtr) const noexcept {
    return (diagnostics_.abiMode == Il2CppAudioAbiMode::Marshalled6000)
        ? nativePtr
        : static_cast<void*>(managedObj);
}

void Il2CppAudioListenerBridge::ClearCachedActiveListener() noexcept {
    if (cachedListenerGcHandle_ != 0u && api_ != nullptr) {
        (void)api_->FreeGcHandle(cachedListenerGcHandle_);
    }
    cachedListenerGcHandle_ = 0u;
    cachedListenerObj_ = nullptr;
    cachedListenerNativePtr_ = nullptr;
}

Il2CppAudioStatus Il2CppAudioListenerBridge::ValidateLiveNativePtr(
    Il2CppObject* object,
    void* expectedNativePtr,
    void** outNativePtr) noexcept {
    if (!expectedNativePtr) {
        if (outNativePtr) *outNativePtr = nullptr;
        return Il2CppAudioStatus::InvalidArgument;
    }
    return ValidateTrackedObject<Il2CppAudioStatus, false>(api_, diagnostics_.readFaults, object,
        nullptr, expectedNativePtr, outNativePtr);
}

Il2CppAudioStatus Il2CppAudioListenerBridge::ValidateManagedObject(
    Il2CppObject* object,
    Il2CppClass* requiredClass,
    void* expectedNativePtr,
    void** outNativePtr) noexcept {
    return ValidateTrackedObject<Il2CppAudioStatus, true>(api_, diagnostics_.readFaults, object,
        requiredClass, expectedNativePtr, outNativePtr);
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
    if (!SehRead(&activeByte, getIsActiveAndEnabled_, CallTarget(listenerObject, listenerNativePtr))) {
        diagnostics_.readFaults++;
        return Il2CppAudioStatus::ReadFault;
    }
    *outActive = (activeByte != 0u);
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
    world_ = {};

    auto resolveIcall = runtimeApi.Exports().resolve_icall;
    diagnostics_.hasResolveIcallExport = (resolveIcall != nullptr);
    if (!resolveIcall) {
        api_ = nullptr;
        return Il2CppAudioStatus::MissingExport;
    }

    size_t cachedPtrOffset = 0u;
    (void)runtimeApi.ResolveUnityObjectCachedPtrOffset(&cachedPtrOffset);

    audioListenerClass_ = runtimeApi.FindUnityClass("AudioListener", "UnityEngine.AudioModule");
    transformClass_ = runtimeApi.FindUnityClass("Transform");
    diagnostics_.hasAudioListenerClass = audioListenerClass_ != nullptr;
    diagnostics_.hasTransformClass = transformClass_ != nullptr;
    diagnostics_.hasGcHandles = HasCapability(runtimeApi.Capabilities(), Il2CppRuntimeCapabilities::GcHandles);

    // Probe Unity 6000 _Injected vs Unity 2018-2023 Direct icalls.
    IcallProbe probe(resolveIcall);
    const auto transform = probe.Probe("UnityEngine.Component::get_transform");
    const auto active = probe.Probe("UnityEngine.Behaviour::get_isActiveAndEnabled");
    const auto selectedMode = abiOverride != Il2CppAudioAbiMode::Unknown
        ? abiOverride : probe.Select(abiOverride, IcallPreference::PreferInjected);
    if (selectedMode == Il2CppAudioAbiMode::Unknown) {
        api_ = nullptr;
        return Il2CppAudioStatus::MissingExport;
    }

    diagnostics_.abiMode = selectedMode;
    UnityIcalls calls(resolveIcall, selectedMode);
    calls.Bind(getTransform_, transform);
    calls.Bind(getIsActiveAndEnabled_, active);
    calls.WorldPose(world_);
    findObjects2_ = ResolveSingle<FindObjects2Fn>(resolveIcall, "UnityEngine.Object::FindObjectsOfType(System.Type,System.Boolean)");
    findObjects1_ = ResolveSingle<FindObjects1Fn>(resolveIcall, "UnityEngine.Object::FindObjectsOfType");
    arrayLength_ = runtimeApi.Exports().array_length;
    diagnostics_.resolvedIcallCount = calls.count + (findObjects2_ || findObjects1_ ? 1u : 0u);
    diagnostics_.hasFindObjectsOfType = ((findObjects2_ != nullptr || findObjects1_ != nullptr) && arrayLength_ != nullptr);
    diagnostics_.hasIsActiveAndEnabled = (getIsActiveAndEnabled_ != nullptr);
    diagnostics_.hasGetTransform = (getTransform_ != nullptr);
    diagnostics_.hasWorldPoseRead = world_.CanRead();
    diagnostics_.hasWorldPoseWrite = world_.CanWrite();

    // Resolve and pin System.Type for UnityEngine.AudioListener once at init so discovery does 0 allocs.
    auto classGetType = runtimeApi.Exports().class_get_type;
    auto typeGetObject = runtimeApi.Exports().type_get_object;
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

    ClearCachedActiveListener();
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
    world_ = {};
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

    auto activeListener = [&](Il2CppObject* object, void* expected) {
        Il2CppAudioListenerInfo info{};
        info.listenerObject = object;
        if (ValidateManagedObject(object, audioListenerClass_, expected, &info.listenerNativePtr) != Il2CppAudioStatus::Ok ||
            CheckListenerActive(object, info.listenerNativePtr, &info.isActiveAndEnabled) != Il2CppAudioStatus::Ok ||
            !info.isActiveAndEnabled) return false;
        info.found = true;
        void* target = nullptr;
        if (ResolvePoseTarget(info, target) != Il2CppAudioStatus::Ok) return false;
        // Discovery can succeed without readable pose exports. Publish a pose
        // only when both components came from the same live Transform.
        if (readWorldPose && world_.CanRead()) {
            auto resolve = [&](void*& current) { return ResolvePoseTarget(info, current); };
            const auto status = world_.Read(resolve, info.worldPose, diagnostics_.readFaults, target);
            if (status == Il2CppAudioStatus::Ok) ++diagnostics_.totalPoseReads;
            else if (status != Il2CppAudioStatus::ReadFault) return false;
        }
        *outInfo = info;
        return true;
    };

    if (!forceRediscover && cachedListenerObj_ && cachedListenerNativePtr_) {
        Il2CppObject* object = nullptr;
        if (api_->GetGcHandleTarget(cachedListenerGcHandle_, &object) != Il2CppRuntimeStatus::Ok || !object)
            object = cachedListenerObj_;
        if (activeListener(object, cachedListenerNativePtr_)) return Il2CppAudioStatus::Ok;
        ClearCachedActiveListener();
    }

    // Bounded FindObjectsOfType scan (0 heap allocations: stack buffer of kMaxScannedListeners).
    diagnostics_.discoveryScans++;
    Il2CppArray* arr = nullptr;
    bool findOk = false;
    if (findObjects2_) {
        findOk = SehRead(&arr, findObjects2_, listenerReflectionType_, uint8_t{0});
    } else if (findObjects1_) {
        findOk = SehRead(&arr, findObjects1_, listenerReflectionType_);
    }
    if (!findOk) {
        diagnostics_.readFaults++;
        return Il2CppAudioStatus::ReadFault;
    }
    if (!arr) {
        ClearCachedActiveListener();
        return Il2CppAudioStatus::NoActiveListener;
    }

    uint32_t totalLen = 0u;
    if (!SehRead(&totalLen, arrayLength_, arr)) {
        diagnostics_.readFaults++;
        return Il2CppAudioStatus::ReadFault;
    }

    const uint32_t scanCount = (totalLen <= kMaxScannedListeners) ? totalLen : kMaxScannedListeners;
    if (scanCount == 0u) {
        ClearCachedActiveListener();
        return Il2CppAudioStatus::NoActiveListener;
    }

    Il2CppObject* elems[kMaxScannedListeners]{};
    if (!SehReadArrayElements(arr, arrayDataOffset_, scanCount, elems)) {
        diagnostics_.readFaults++;
        return Il2CppAudioStatus::ReadFault;
    }

    for (uint32_t i = 0u; i < scanCount; ++i) {
        Il2CppObject* cand = elems[i];
        if (!cand || !activeListener(cand, nullptr)) continue;
        void* candNative = outInfo->listenerNativePtr;

        // Update cached active listener pin cleanly.
        if (cachedListenerObj_ != cand || cachedListenerNativePtr_ != candNative) {
            ClearCachedActiveListener();
            if (diagnostics_.hasGcHandles) {
                Il2CppGcHandle h = 0u;
                if (api_->CreateGcHandle(cand, Il2CppGcHandleKind::Strong, &h) == Il2CppRuntimeStatus::Ok && h != 0u) {
                    cachedListenerGcHandle_ = h;
                    cachedListenerObj_ = cand;
                    cachedListenerNativePtr_ = candNative;
                }
            }
        }

        return Il2CppAudioStatus::Ok;
    }

    ClearCachedActiveListener();
    return Il2CppAudioStatus::NoActiveListener;
}

Il2CppAudioStatus Il2CppAudioListenerBridge::ResolvePoseTarget(
    Il2CppAudioListenerInfo& info, void*& target) noexcept {
    void* native = nullptr;
    auto status = info.found
        ? ValidateLiveNativePtr(info.listenerObject, info.listenerNativePtr, &native)
        : ValidateManagedObject(info.listenerObject, audioListenerClass_, info.listenerNativePtr, &native);
    if (status != Il2CppAudioStatus::Ok) return status;

    void* raw = nullptr;
    if (!SehRead(&raw, getTransform_, CallTarget(info.listenerObject, native))) {
        ++diagnostics_.readFaults;
        return Il2CppAudioStatus::ReadFault;
    }
    if (!raw) return Il2CppAudioStatus::DestroyedObject;

    auto* transform = static_cast<Il2CppObject*>(raw);
    void* transformNative = info.transformNativePtr;
    if (diagnostics_.abiMode == Il2CppAudioAbiMode::Marshalled6000) {
        if (transformNative && transformNative != raw) return Il2CppAudioStatus::DestroyedObject;
        transformNative = raw;
        transform = nullptr;
        if (marshalNativeObject_ && transformClass_) {
            if (!SehRead(&transform, marshalNativeObject_, raw, marshalUser_)) {
                ++diagnostics_.readFaults;
                return Il2CppAudioStatus::ReadFault;
            }
            if (!transform) return Il2CppAudioStatus::DestroyedObject;
        }
    }
    if (transform) {
        status = transform == info.transformObject
            ? ValidateLiveNativePtr(transform, transformNative, &transformNative)
            : ValidateManagedObject(transform, transformClass_, transformNative, &transformNative);
        if (status != Il2CppAudioStatus::Ok) return status;
    }
    info.found = true;
    info.listenerNativePtr = native;
    info.transformObject = transform;
    info.transformNativePtr = transformNative;
    target = CallTarget(transform, transformNative);
    return Il2CppAudioStatus::Ok;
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

    Il2CppAudioListenerInfo info{};
    info.listenerObject = listenerObject;
    const auto status = world_.Read([&](void*& target) { return ResolvePoseTarget(info, target); },
        *outPose, diagnostics_.readFaults);
    if (status == Il2CppAudioStatus::Ok) ++diagnostics_.totalPoseReads;
    return status;
}

Il2CppAudioStatus Il2CppAudioListenerBridge::SyncListenerPose(
    Il2CppObject* listenerObject,
    const Il2CppAudioPose& hmdWorldPose) noexcept {
    if (!listenerObject) return Il2CppAudioStatus::InvalidArgument;
    if (!hmdWorldPose.Valid()) {
        return Il2CppAudioStatus::InvalidValue;
    }
    if (!initialized_) return Il2CppAudioStatus::NotInitialized;
    if (!IsOwnerThread()) return Il2CppAudioStatus::WrongThread;
    if (!diagnostics_.supportsReversibleSync) return Il2CppAudioStatus::MissingExport;

    Il2CppAudioListenerInfo info{};
    info.listenerObject = listenerObject;
    return SyncPose(info, hmdWorldPose);
}

Il2CppAudioStatus Il2CppAudioListenerBridge::SyncPose(
    Il2CppAudioListenerInfo& info, const UnityPose& hmdWorldPose) noexcept {
    auto resolve = [&](void*& target) { return ResolvePoseTarget(info, target); };
    UnityPose previous;
    auto status = world_.Read(resolve, previous, diagnostics_.readFaults);
    if (status != Il2CppAudioStatus::Ok) return status;
    if (!previous.Valid()) return Il2CppAudioStatus::InvalidValue;

    Changes::Change change;
    status = tracked_.Remember(change, info.listenerObject, info.listenerNativePtr, previous,
        info.transformObject, info.transformNativePtr);
    if (status != Il2CppAudioStatus::Ok) return status;

    bool unchanged = false;
    status = world_.Write(resolve, hmdWorldPose, diagnostics_.readFaults, &previous, &unchanged);
    if (status == Il2CppAudioStatus::Ok) {
        UnityPose actual;
        status = world_.Verify(resolve, hmdWorldPose, actual, diagnostics_);
        unchanged = status == Il2CppAudioStatus::WriteVerificationFailed && actual.Matches(previous);
    }
    if (status == Il2CppAudioStatus::Ok) ++diagnostics_.totalPoseSyncs;
    else if (unchanged) tracked_.DiscardNew(change);
    return status;
}

Il2CppAudioStatus Il2CppAudioListenerBridge::SyncActiveListenerPose(
    const Il2CppAudioPose& hmdWorldPose,
    Il2CppAudioListenerInfo* outSyncedInfo,
    bool forceRediscover) noexcept {
    if (outSyncedInfo) *outSyncedInfo = {};
    if (!hmdWorldPose.Valid()) {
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

    const Il2CppAudioStatus syncSt = SyncPose(info, hmdWorldPose);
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
    Il2CppObject* object, const Changes::Entry& entry) noexcept {
    Il2CppAudioListenerInfo info{};
    info.listenerObject = object;
    info.listenerNativePtr = entry.native;
    info.transformNativePtr = entry.dependency;
    const auto status = world_.Restore([&](void*& target) { return ResolvePoseTarget(info, target); },
        entry.original, diagnostics_);
    return status == Il2CppAudioStatus::InvalidObjectType ? Il2CppAudioStatus::DestroyedObject : status;
}

Il2CppAudioStatus Il2CppAudioListenerBridge::RestoreListener(Il2CppObject* listenerObject) noexcept {
    if (!listenerObject) return Il2CppAudioStatus::InvalidArgument;
    if (!initialized_) return Il2CppAudioStatus::NotInitialized;
    if (!IsOwnerThread()) return Il2CppAudioStatus::WrongThread;
    if (!diagnostics_.supportsReversibleSync) return Il2CppAudioStatus::MissingExport;

    void* liveNative = nullptr;
    (void)ValidateManagedObject(listenerObject, audioListenerClass_, nullptr, &liveNative);
    return tracked_.RestoreOne(listenerObject, liveNative,
        [this](Il2CppObject* target, const Changes::Entry& entry) { return RestoreEntry(target, entry); });
}

Il2CppAudioStatus Il2CppAudioListenerBridge::RestoreAll(Il2CppAudioRestoreSummary* outSummary) noexcept {
    if (outSummary) *outSummary = {};
    if (!initialized_) return Il2CppAudioStatus::NotInitialized;
    if (!IsOwnerThread()) return Il2CppAudioStatus::WrongThread;

    return tracked_.RestoreAll(outSummary,
        [this](Il2CppObject* target, const Changes::Entry& entry) { return RestoreEntry(target, entry); });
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
