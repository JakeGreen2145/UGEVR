#include "Il2CppCameraRigBridge.h"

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

bool SehCheckTransformSubclass(
    const Il2CppRuntimeExports& exports,
    Il2CppObject* obj,
    Il2CppClass* transformClass,
    bool* outIsSubclass) noexcept {
    *outIsSubclass = false;
    if (!obj || !transformClass || !exports.object_get_class) return false;
    __try {
        Il2CppClass* cls = exports.object_get_class(obj);
        if (!cls) return true;
        if (cls == transformClass) {
            *outIsSubclass = true;
            return true;
        }
        if (exports.class_is_subclass_of) {
            *outIsSubclass = exports.class_is_subclass_of(cls, transformClass, false);
            return true;
        }
        if (!exports.class_get_parent) return true;
        Il2CppClass* cur = exports.class_get_parent(cls);
        for (int depth = 0; cur && depth < Il2CppRuntimeApi::kMaxInheritanceDepth; ++depth) {
            if (cur == transformClass) {
                *outIsSubclass = true;
                return true;
            }
            Il2CppClass* next = exports.class_get_parent(cur);
            if (next == cur) break;
            cur = next;
        }
        return true;
    } __except (SehFilter(GetExceptionCode())) {
        *outIsSubclass = false;
        return false;
    }
}

bool SehGetVec3(void (*fn)(void*, Il2CppRigVec3*), void* target, Il2CppRigVec3* outVec) noexcept {
    __try {
        fn(target, outVec);
        return true;
    } __except (SehFilter(GetExceptionCode())) {
        *outVec = {};
        return false;
    }
}

bool SehSetVec3(void (*fn)(void*, const Il2CppRigVec3*), void* target, const Il2CppRigVec3* vec) noexcept {
    __try {
        fn(target, vec);
        return true;
    } __except (SehFilter(GetExceptionCode())) {
        return false;
    }
}

bool SehGetQuat(void (*fn)(void*, Il2CppRigQuat*), void* target, Il2CppRigQuat* outQuat) noexcept {
    __try {
        fn(target, outQuat);
        return true;
    } __except (SehFilter(GetExceptionCode())) {
        *outQuat = {};
        return false;
    }
}

bool SehSetQuat(void (*fn)(void*, const Il2CppRigQuat*), void* target, const Il2CppRigQuat* quat) noexcept {
    __try {
        fn(target, quat);
        return true;
    } __except (SehFilter(GetExceptionCode())) {
        return false;
    }
}

bool SehProbeUnityMajorVersion(
    const Il2CppRuntimeExports& exports,
    Il2CppString* (*getVersionFn)(),
    uint32_t* outMajor) noexcept {
    *outMajor = 0u;
    if (!getVersionFn || !exports.string_chars || !exports.string_length) return false;
    __try {
        Il2CppString* str = getVersionFn();
        if (!str) return false;
        const wchar_t* chars = exports.string_chars(str);
        const int32_t len = exports.string_length(str);
        if (!chars || len <= 0) return false;
        uint32_t major = 0u;
        int32_t digits = 0;
        for (int32_t i = 0; i < len && i < 6; ++i) {
            if (chars[i] < L'0' || chars[i] > L'9') break;
            major = major * 10u + static_cast<uint32_t>(chars[i] - L'0');
            ++digits;
        }
        if (digits == 0) return false;
        *outMajor = major;
        return true;
    } __except (SehFilter(GetExceptionCode())) {
        *outMajor = 0u;
        return false;
    }
}

bool Vec3Close(const Il2CppRigVec3& a, const Il2CppRigVec3& b) noexcept {
    return std::fabs(a.x - b.x) <= kPosVerifyTolerance &&
           std::fabs(a.y - b.y) <= kPosVerifyTolerance &&
           std::fabs(a.z - b.z) <= kPosVerifyTolerance;
}

bool QuatClose(const Il2CppRigQuat& a, const Il2CppRigQuat& b) noexcept {
    const float dot = a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w;
    return std::fabs(dot) >= kQuatVerifyDotMin;
}

} // namespace

bool Il2CppCameraRigBridge::IsFiniteVec3(const Il2CppRigVec3& v) noexcept {
    return std::isfinite(v.x) && std::isfinite(v.y) && std::isfinite(v.z);
}

bool Il2CppCameraRigBridge::IsValidUnitQuat(const Il2CppRigQuat& q) noexcept {
    if (!std::isfinite(q.x) || !std::isfinite(q.y) ||
        !std::isfinite(q.z) || !std::isfinite(q.w)) {
        return false;
    }
    const float normSq = q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w;
    return std::fabs(normSq - 1.0f) <= kUnitQuatNormSqTolerance;
}

const char* Il2CppCameraRigBridge::StatusName(Il2CppRigStatus status) noexcept {
    switch (status) {
    case Il2CppRigStatus::Ok: return "Ok";
    case Il2CppRigStatus::NotInitialized: return "NotInitialized";
    case Il2CppRigStatus::WrongThread: return "WrongThread";
    case Il2CppRigStatus::InvalidArgument: return "InvalidArgument";
    case Il2CppRigStatus::InvalidValue: return "InvalidValue";
    case Il2CppRigStatus::MissingExport: return "MissingExport";
    case Il2CppRigStatus::InvalidObjectType: return "InvalidObjectType";
    case Il2CppRigStatus::DestroyedObject: return "DestroyedObject";
    case Il2CppRigStatus::ReadFault: return "ReadFault";
    case Il2CppRigStatus::CapacityReached: return "CapacityReached";
    case Il2CppRigStatus::NotTracked: return "NotTracked";
    case Il2CppRigStatus::WriteVerificationFailed: return "WriteVerificationFailed";
    case Il2CppRigStatus::AllocationFailed: return "AllocationFailed";
    default: return "Unknown";
    }
}

bool Il2CppCameraRigBridge::IsOwnerThread() const noexcept {
    return ownerThreadId_ != 0u && GetCurrentThreadId() == ownerThreadId_;
}

void Il2CppCameraRigBridge::FreeEntryGcHandle(TrackedMountEntry& entry) noexcept {
    if (entry.gcHandle != 0u) {
        if (api_) {
            (void)api_->FreeGcHandle(entry.gcHandle);
        }
        entry.gcHandle = 0u;
    }
}

Il2CppCameraRigBridge::~Il2CppCameraRigBridge() noexcept {
    // Deterministically restore and free GC handles when destroyed on the owner thread.
    // If destroyed on a non-owner thread (or if restore fails on teardown), detach live
    // GC handles without invoking Unity icalls or il2cpp_gchandle_free off-thread.
    if (Reset() != Il2CppRigStatus::Ok) {
        for (size_t i = 0u; i < trackedHighWater_; ++i) {
            tracked_[i].gcHandle = 0u;
            tracked_[i].occupied = false;
        }
        trackedHighWater_ = 0u;
        api_ = nullptr;
        transformClass_ = nullptr;
        initialized_ = false;
        ownerThreadId_ = 0u;
    }
}

Il2CppRigStatus Il2CppCameraRigBridge::Reset() noexcept {
    if (initialized_ && !IsOwnerThread()) {
        return Il2CppRigStatus::WrongThread;
    }
    if (initialized_) {
        const Il2CppRigStatus restoreSt = RestoreAll(nullptr);
        if (restoreSt != Il2CppRigStatus::Ok) {
            // Fail closed: keep initialized state, icalls, and un-restored entries for retry.
            return restoreSt;
        }
    } else {
        for (size_t i = 0u; i < trackedHighWater_; ++i) {
            if (tracked_[i].occupied) {
                FreeEntryGcHandle(tracked_[i]);
                tracked_[i] = {};
            }
        }
    }

    api_ = nullptr;
    transformClass_ = nullptr;
    initialized_ = false;
    ownerThreadId_ = 0u;
    trackedHighWater_ = 0u;
    diagnostics_ = {};
    getPosition_ = nullptr;
    setPosition_ = nullptr;
    getRotation_ = nullptr;
    setRotation_ = nullptr;
    getLocalPosition_ = nullptr;
    setLocalPosition_ = nullptr;
    getLocalRotation_ = nullptr;
    setLocalRotation_ = nullptr;
    return Il2CppRigStatus::Ok;
}

Il2CppRigStatus Il2CppCameraRigBridge::Initialize(
    Il2CppRuntimeApi& runtimeApi,
    Il2CppRigAbiMode abiOverride) noexcept {
    if (initialized_ && !IsOwnerThread()) {
        return Il2CppRigStatus::WrongThread;
    }
    const Il2CppRigStatus resetSt = Reset();
    if (resetSt != Il2CppRigStatus::Ok) {
        return resetSt;
    }

    if (!runtimeApi.IsInitialized() || !runtimeApi.Module()) {
        return Il2CppRigStatus::NotInitialized;
    }

    auto resolver = reinterpret_cast<ResolveIcallFn>(
        GetProcAddress(runtimeApi.Module(), "il2cpp_resolve_icall"));
    diagnostics_.hasResolveIcallExport = (resolver != nullptr);
    diagnostics_.hasGcHandles = HasCapability(runtimeApi.Capabilities(), Il2CppRuntimeCapabilities::GcHandles);

    (void)runtimeApi.FindClass("UnityEngine", "Transform", &transformClass_, "UnityEngine.CoreModule", false);
    diagnostics_.hasTransformClass = (transformClass_ != nullptr);

    if (!resolver || !transformClass_) {
        transformClass_ = nullptr;
        return Il2CppRigStatus::MissingExport;
    }

    // Determine Unity 2018-2023 direct (self = Il2CppObject*) vs Unity 6000 marshalled
    // (self = nativePtr) ABI. Struct pose icall names are shared across both tiers, so
    // probe non-struct Transform/Object icalls (or Application.unityVersion) and fail closed
    // if the ABI cannot be established unambiguously.
    Il2CppRigAbiMode detectedAbi = abiOverride;
    if (detectedAbi == Il2CppRigAbiMode::Unknown) {
        uint32_t directHits = 0u;
        uint32_t marshalledHits = 0u;
        if (resolver("UnityEngine.Transform::GetParent") != nullptr) ++directHits;
        if (resolver("UnityEngine.Transform::get_childCount") != nullptr) ++directHits;
        if (resolver("UnityEngine.Object::GetName") != nullptr) ++directHits;
        if (resolver("UnityEngine.Transform::GetParent_Injected") != nullptr) ++marshalledHits;
        if (resolver("UnityEngine.Transform::get_childCount_Injected") != nullptr) ++marshalledHits;
        if (resolver("UnityEngine.Object::GetName_Injected") != nullptr) ++marshalledHits;

        if (marshalledHits > directHits) {
            detectedAbi = Il2CppRigAbiMode::Marshalled6000;
        } else if (directHits > marshalledHits) {
            detectedAbi = Il2CppRigAbiMode::Direct2018To2023;
        } else {
            auto getVer = ResolveSingle<GetStringNoArgsFn>(resolver, "UnityEngine.Application::get_unityVersion");
            uint32_t major = 0u;
            if (getVer && SehProbeUnityMajorVersion(runtimeApi.Exports(), getVer, &major)) {
                if (major >= 6000u && major < 7000u) {
                    detectedAbi = Il2CppRigAbiMode::Marshalled6000;
                } else if (major >= 2018u && major <= 2023u) {
                    detectedAbi = Il2CppRigAbiMode::Direct2018To2023;
                }
            }
        }
    }

    if (detectedAbi != Il2CppRigAbiMode::Direct2018To2023 &&
        detectedAbi != Il2CppRigAbiMode::Marshalled6000) {
        transformClass_ = nullptr;
        return Il2CppRigStatus::MissingExport;
    }

    getPosition_ = ResolveSingle<GetVec3Fn>(resolver, "UnityEngine.Transform::get_position_Injected");
    setPosition_ = ResolveSingle<SetVec3Fn>(resolver, "UnityEngine.Transform::set_position_Injected");
    getRotation_ = ResolveSingle<GetQuatFn>(resolver, "UnityEngine.Transform::get_rotation_Injected");
    setRotation_ = ResolveSingle<SetQuatFn>(resolver, "UnityEngine.Transform::set_rotation_Injected");
    getLocalPosition_ = ResolveSingle<GetVec3Fn>(resolver, "UnityEngine.Transform::get_localPosition_Injected");
    setLocalPosition_ = ResolveSingle<SetVec3Fn>(resolver, "UnityEngine.Transform::set_localPosition_Injected");
    getLocalRotation_ = ResolveSingle<GetQuatFn>(resolver, "UnityEngine.Transform::get_localRotation_Injected");
    setLocalRotation_ = ResolveSingle<SetQuatFn>(resolver, "UnityEngine.Transform::set_localRotation_Injected");

    uint32_t resolved = 0u;
    if (getPosition_) ++resolved;
    if (setPosition_) ++resolved;
    if (getRotation_) ++resolved;
    if (setRotation_) ++resolved;
    if (getLocalPosition_) ++resolved;
    if (setLocalPosition_) ++resolved;
    if (getLocalRotation_) ++resolved;
    if (setLocalRotation_) ++resolved;

    diagnostics_.abiMode = detectedAbi;
    diagnostics_.resolvedIcallCount = resolved;
    diagnostics_.hasWorldRead = (getPosition_ != nullptr && getRotation_ != nullptr);
    diagnostics_.hasWorldWrite = (setPosition_ != nullptr && setRotation_ != nullptr);
    diagnostics_.hasLocalRead = (getLocalPosition_ != nullptr && getLocalRotation_ != nullptr);
    diagnostics_.hasLocalWrite = (setLocalPosition_ != nullptr && setLocalRotation_ != nullptr);
    diagnostics_.supportsReversibleWorldWrite =
        diagnostics_.hasWorldRead && diagnostics_.hasWorldWrite && diagnostics_.hasGcHandles;
    diagnostics_.supportsReversibleLocalWrite =
        diagnostics_.hasLocalRead && diagnostics_.hasLocalWrite && diagnostics_.hasGcHandles;

    if (resolved == 0u) {
        transformClass_ = nullptr;
        diagnostics_.abiMode = Il2CppRigAbiMode::Unknown;
        return Il2CppRigStatus::MissingExport;
    }

    api_ = &runtimeApi;
    initialized_ = true;
    ownerThreadId_ = GetCurrentThreadId();
    diagnostics_.initialized = true;
    diagnostics_.ownerThreadId = ownerThreadId_;
    return Il2CppRigStatus::Ok;
}

Il2CppRigStatus Il2CppCameraRigBridge::ValidateLiveNativePtr(
    Il2CppObject* transformObject,
    void* expectedNativePtr,
    void** outNativePtr) noexcept {
    *outNativePtr = nullptr;
    if (!transformObject) return Il2CppRigStatus::InvalidArgument;
    if (!api_ || !transformClass_) return Il2CppRigStatus::NotInitialized;

    void* nativePtr = nullptr;
    const Il2CppRuntimeStatus cachedSt = api_->TryReadCachedNativePtr(transformObject, &nativePtr);
    if (cachedSt == Il2CppRuntimeStatus::ReadFault) {
        ++diagnostics_.readFaults;
        return Il2CppRigStatus::ReadFault;
    }
    if (cachedSt == Il2CppRuntimeStatus::NotUnityObject) {
        return Il2CppRigStatus::InvalidObjectType;
    }
    if (cachedSt == Il2CppRuntimeStatus::DestroyedObject || !nativePtr) {
        return Il2CppRigStatus::DestroyedObject;
    }
    if (cachedSt != Il2CppRuntimeStatus::Ok) {
        return Il2CppRigStatus::InvalidArgument;
    }
    if (expectedNativePtr != nullptr && nativePtr != expectedNativePtr) {
        return Il2CppRigStatus::DestroyedObject;
    }

    *outNativePtr = nativePtr;
    return Il2CppRigStatus::Ok;
}

Il2CppRigStatus Il2CppCameraRigBridge::ValidateTransform(
    Il2CppObject* transformObject,
    void** outNativePtr) noexcept {
    void* nativePtr = nullptr;
    const Il2CppRigStatus liveSt = ValidateLiveNativePtr(transformObject, nullptr, &nativePtr);
    if (liveSt != Il2CppRigStatus::Ok) {
        *outNativePtr = nullptr;
        return liveSt;
    }

    bool isTransform = false;
    if (!SehCheckTransformSubclass(api_->Exports(), transformObject, transformClass_, &isTransform)) {
        ++diagnostics_.readFaults;
        *outNativePtr = nullptr;
        return Il2CppRigStatus::ReadFault;
    }
    if (!isTransform) {
        *outNativePtr = nullptr;
        return Il2CppRigStatus::InvalidObjectType;
    }

    *outNativePtr = nativePtr;
    return Il2CppRigStatus::Ok;
}

void* Il2CppCameraRigBridge::CallTarget(Il2CppObject* managedObj, void* nativePtr) const noexcept {
    return (diagnostics_.abiMode == Il2CppRigAbiMode::Marshalled6000)
        ? nativePtr
        : static_cast<void*>(managedObj);
}

int32_t Il2CppCameraRigBridge::FindTrackedIndex(
    Il2CppObject* managedObj,
    void* nativePtr,
    int32_t* outFreeIdx) const noexcept {
    int32_t freeIdx = -1;
    const size_t limit = trackedHighWater_ < kMaxTrackedMounts ? trackedHighWater_ : kMaxTrackedMounts;
    for (size_t i = 0u; i < limit; ++i) {
        if (tracked_[i].occupied) {
            if ((nativePtr && tracked_[i].nativePtr == nativePtr) ||
                (managedObj && tracked_[i].managedObject == managedObj)) {
                return static_cast<int32_t>(i);
            }
        } else if (freeIdx < 0) {
            freeIdx = static_cast<int32_t>(i);
        }
    }
    if (freeIdx < 0 && limit < kMaxTrackedMounts) {
        freeIdx = static_cast<int32_t>(limit);
    }
    if (outFreeIdx) *outFreeIdx = freeIdx;
    return -1;
}

Il2CppRigStatus Il2CppCameraRigBridge::ReadPoseInSpace(
    Il2CppObject* transformObject,
    Il2CppRigPoseSpace space,
    Il2CppRigPose* outPose) noexcept {
    if (!outPose) return Il2CppRigStatus::InvalidArgument;
    *outPose = {};
    if (!initialized_) return Il2CppRigStatus::NotInitialized;
    if (!IsOwnerThread()) return Il2CppRigStatus::WrongThread;

    GetVec3Fn getPos = (space == Il2CppRigPoseSpace::World) ? getPosition_ : getLocalPosition_;
    GetQuatFn getRot = (space == Il2CppRigPoseSpace::World) ? getRotation_ : getLocalRotation_;
    if (!getPos || !getRot) return Il2CppRigStatus::MissingExport;

    void* nativePtr = nullptr;
    const Il2CppRigStatus valSt = ValidateTransform(transformObject, &nativePtr);
    if (valSt != Il2CppRigStatus::Ok) return valSt;

    void* target = CallTarget(transformObject, nativePtr);
    Il2CppRigVec3 pos{};
    if (!SehGetVec3(getPos, target, &pos)) {
        ++diagnostics_.readFaults;
        return Il2CppRigStatus::ReadFault;
    }

    // Revalidate transform liveness and native identity before reading rotation in case an icall hook mutated or rebound it.
    // CLR class is immutable for an object's lifetime, so only m_CachedPtr liveness + identity needs rechecking.
    void* nativePtr2 = nullptr;
    const Il2CppRigStatus valSt2 = ValidateLiveNativePtr(transformObject, nativePtr, &nativePtr2);
    if (valSt2 != Il2CppRigStatus::Ok) return valSt2;

    Il2CppRigQuat rot{};
    if (!SehGetQuat(getRot, CallTarget(transformObject, nativePtr2), &rot)) {
        ++diagnostics_.readFaults;
        return Il2CppRigStatus::ReadFault;
    }

    if (!IsFiniteVec3(pos) || !IsValidUnitQuat(rot)) {
        return Il2CppRigStatus::InvalidValue;
    }

    outPose->position = pos;
    outPose->rotation = rot;
    ++diagnostics_.totalPoseReads;
    return Il2CppRigStatus::Ok;
}

Il2CppRigStatus Il2CppCameraRigBridge::ReadWorldPose(
    Il2CppObject* transformObject,
    Il2CppRigPose* outPose) noexcept {
    return ReadPoseInSpace(transformObject, Il2CppRigPoseSpace::World, outPose);
}

Il2CppRigStatus Il2CppCameraRigBridge::ReadLocalPose(
    Il2CppObject* transformObject,
    Il2CppRigPose* outPose) noexcept {
    return ReadPoseInSpace(transformObject, Il2CppRigPoseSpace::Local, outPose);
}

Il2CppRigStatus Il2CppCameraRigBridge::WritePoseInSpace(
    Il2CppObject* transformObject,
    Il2CppRigPoseSpace space,
    const Il2CppRigPose& pose) noexcept {
    if (!initialized_) return Il2CppRigStatus::NotInitialized;
    if (!IsOwnerThread()) return Il2CppRigStatus::WrongThread;
    if (!transformObject) return Il2CppRigStatus::InvalidArgument;
    if (!IsFiniteVec3(pose.position) || !IsValidUnitQuat(pose.rotation)) {
        return Il2CppRigStatus::InvalidValue;
    }

    const bool supported = (space == Il2CppRigPoseSpace::World)
        ? diagnostics_.supportsReversibleWorldWrite
        : diagnostics_.supportsReversibleLocalWrite;
    if (!supported) return Il2CppRigStatus::MissingExport;

    SetVec3Fn setPos = (space == Il2CppRigPoseSpace::World) ? setPosition_ : setLocalPosition_;
    SetQuatFn setRot = (space == Il2CppRigPoseSpace::World) ? setRotation_ : setLocalRotation_;
    GetVec3Fn getPos = (space == Il2CppRigPoseSpace::World) ? getPosition_ : getLocalPosition_;
    GetQuatFn getRot = (space == Il2CppRigPoseSpace::World) ? getRotation_ : getLocalRotation_;

    void* nativePtr = nullptr;
    const Il2CppRigStatus valSt = ValidateTransform(transformObject, &nativePtr);
    if (valSt != Il2CppRigStatus::Ok) return valSt;

    int32_t freeIdx = -1;
    int32_t idx = FindTrackedIndex(transformObject, nativePtr, &freeIdx);
    if (idx >= 0 && tracked_[static_cast<size_t>(idx)].nativePtr != nativePtr) {
        // Managed wrapper was rebound to a different native Transform; retire the stale
        // tracking entry without touching the replacement and capture its own baseline pose.
        FreeEntryGcHandle(tracked_[static_cast<size_t>(idx)]);
        tracked_[static_cast<size_t>(idx)] = {};
        if (diagnostics_.trackedMountCount > 0u) --diagnostics_.trackedMountCount;
        ++diagnostics_.destroyedSkips;
        freeIdx = idx;
        idx = -1;
    }

    // Capture current pose before mutating (used both for initial tracking and for partial-write rollback).
    Il2CppRigPose priorPose{};
    {
        void* target = CallTarget(transformObject, nativePtr);
        if (!SehGetVec3(getPos, target, &priorPose.position)) {
            ++diagnostics_.readFaults;
            return Il2CppRigStatus::ReadFault;
        }
        void* checkPtr = nullptr;
        const Il2CppRigStatus checkSt = ValidateLiveNativePtr(transformObject, nativePtr, &checkPtr);
        if (checkSt != Il2CppRigStatus::Ok) return checkSt;
        if (!SehGetQuat(getRot, CallTarget(transformObject, checkPtr), &priorPose.rotation)) {
            ++diagnostics_.readFaults;
            return Il2CppRigStatus::ReadFault;
        }
        if (!IsFiniteVec3(priorPose.position) || !IsValidUnitQuat(priorPose.rotation)) {
            return Il2CppRigStatus::InvalidValue;
        }
    }

    bool newlyAllocatedSlot = false;
    if (idx < 0) {
        if (freeIdx < 0) return Il2CppRigStatus::CapacityReached;

        Il2CppGcHandle gcHandle = 0u;
        if (api_->CreateGcHandle(transformObject, Il2CppGcHandleKind::Strong, &gcHandle) != Il2CppRuntimeStatus::Ok ||
            gcHandle == 0u) {
            return Il2CppRigStatus::AllocationFailed;
        }

        idx = freeIdx;
        TrackedMountEntry& slot = tracked_[static_cast<size_t>(idx)];
        slot.occupied = true;
        slot.managedObject = transformObject;
        slot.nativePtr = nativePtr;
        slot.gcHandle = gcHandle;
        slot.savedSpace = space;
        slot.savedPose = priorPose;
        if (static_cast<size_t>(idx) + 1u > trackedHighWater_) {
            trackedHighWater_ = static_cast<size_t>(idx) + 1u;
        }
        ++diagnostics_.trackedMountCount;
        newlyAllocatedSlot = true;
    }

    auto rollbackNewSlot = [&]() noexcept {
        if (newlyAllocatedSlot) {
            FreeEntryGcHandle(tracked_[static_cast<size_t>(idx)]);
            tracked_[static_cast<size_t>(idx)] = {};
            if (diagnostics_.trackedMountCount > 0u) --diagnostics_.trackedMountCount;
        }
    };

    // Revalidate liveness and identity before set_position.
    void* posNativePtr = nullptr;
    const Il2CppRigStatus posValSt = ValidateLiveNativePtr(transformObject, nativePtr, &posNativePtr);
    if (posValSt != Il2CppRigStatus::Ok) {
        rollbackNewSlot();
        return posValSt;
    }
    if (!SehSetVec3(setPos, CallTarget(transformObject, posNativePtr), &pose.position)) {
        ++diagnostics_.readFaults;
        rollbackNewSlot();
        return Il2CppRigStatus::ReadFault;
    }

    // Revalidate liveness and identity before set_rotation; if destroyed/rebound or faulted, roll back position only if original is still alive.
    void* rotNativePtr = nullptr;
    const Il2CppRigStatus rotValSt = ValidateLiveNativePtr(transformObject, nativePtr, &rotNativePtr);
    if (rotValSt != Il2CppRigStatus::Ok) {
        if (rotValSt == Il2CppRigStatus::DestroyedObject) {
            FreeEntryGcHandle(tracked_[static_cast<size_t>(idx)]);
            tracked_[static_cast<size_t>(idx)] = {};
            if (diagnostics_.trackedMountCount > 0u) --diagnostics_.trackedMountCount;
            ++diagnostics_.destroyedSkips;
        }
        return rotValSt;
    }
    if (!SehSetQuat(setRot, CallTarget(transformObject, rotNativePtr), &pose.rotation)) {
        ++diagnostics_.readFaults;
        void* rbPtr = nullptr;
        const Il2CppRigStatus rbValSt = ValidateLiveNativePtr(transformObject, nativePtr, &rbPtr);
        const bool rolledBackOrDestroyed =
            (rbValSt == Il2CppRigStatus::DestroyedObject) ||
            (rbValSt == Il2CppRigStatus::Ok &&
             SehSetVec3(setPos, CallTarget(transformObject, rbPtr), &priorPose.position));
        if (rolledBackOrDestroyed) {
            rollbackNewSlot();
        }
        return Il2CppRigStatus::ReadFault;
    }

    ++diagnostics_.totalPoseWrites;
    return Il2CppRigStatus::Ok;
}

Il2CppRigStatus Il2CppCameraRigBridge::WriteWorldPose(
    Il2CppObject* transformObject,
    const Il2CppRigPose& pose) noexcept {
    return WritePoseInSpace(transformObject, Il2CppRigPoseSpace::World, pose);
}

Il2CppRigStatus Il2CppCameraRigBridge::WriteLocalPose(
    Il2CppObject* transformObject,
    const Il2CppRigPose& pose) noexcept {
    return WritePoseInSpace(transformObject, Il2CppRigPoseSpace::Local, pose);
}

Il2CppRigStatus Il2CppCameraRigBridge::RestoreEntry(
    TrackedMountEntry& entry,
    bool& outSkippedDestroyed) noexcept {
    outSkippedDestroyed = false;

    Il2CppObject* managedObj = entry.managedObject;
    if (entry.gcHandle != 0u && api_) {
        Il2CppObject* targetObj = nullptr;
        if (api_->GetGcHandleTarget(entry.gcHandle, &targetObj) == Il2CppRuntimeStatus::Ok && targetObj) {
            managedObj = targetObj;
        }
    }

    void* nativePtr = nullptr;
    const Il2CppRigStatus valSt = ValidateTransform(managedObj, &nativePtr);
    if (valSt == Il2CppRigStatus::DestroyedObject ||
        (valSt == Il2CppRigStatus::Ok && nativePtr != entry.nativePtr)) {
        outSkippedDestroyed = true;
        ++diagnostics_.destroyedSkips;
        FreeEntryGcHandle(entry);
        entry = {};
        if (diagnostics_.trackedMountCount > 0u) --diagnostics_.trackedMountCount;
        return Il2CppRigStatus::Ok;
    }
    if (valSt != Il2CppRigStatus::Ok) {
        return valSt;
    }

    const bool isWorld = (entry.savedSpace == Il2CppRigPoseSpace::World);
    SetVec3Fn setPos = isWorld ? setPosition_ : setLocalPosition_;
    SetQuatFn setRot = isWorld ? setRotation_ : setLocalRotation_;
    GetVec3Fn getPos = isWorld ? getPosition_ : getLocalPosition_;
    GetQuatFn getRot = isWorld ? getRotation_ : getLocalRotation_;
    if (!setPos || !setRot || !getPos || !getRot) {
        return Il2CppRigStatus::MissingExport;
    }

    // Write saved position (validated immediately above).
    if (!SehSetVec3(setPos, CallTarget(managedObj, nativePtr), &entry.savedPose.position)) {
        ++diagnostics_.readFaults;
        return Il2CppRigStatus::ReadFault;
    }

    // Revalidate BEFORE writing saved rotation (guards against mid-setter destruction or replacement).
    void* rotNativePtr = nullptr;
    const Il2CppRigStatus rotValSt = ValidateTransform(managedObj, &rotNativePtr);
    if (rotValSt == Il2CppRigStatus::DestroyedObject ||
        (rotValSt == Il2CppRigStatus::Ok && rotNativePtr != entry.nativePtr)) {
        outSkippedDestroyed = true;
        ++diagnostics_.destroyedSkips;
        FreeEntryGcHandle(entry);
        entry = {};
        if (diagnostics_.trackedMountCount > 0u) --diagnostics_.trackedMountCount;
        return Il2CppRigStatus::Ok;
    }
    if (rotValSt != Il2CppRigStatus::Ok) {
        return rotValSt;
    }
    if (!SehSetQuat(setRot, CallTarget(managedObj, rotNativePtr), &entry.savedPose.rotation)) {
        ++diagnostics_.readFaults;
        return Il2CppRigStatus::ReadFault;
    }

    // Read back and verify restored pose before releasing entry / GC handle.
    void* verifyPtr = nullptr;
    const Il2CppRigStatus verifyValSt = ValidateTransform(managedObj, &verifyPtr);
    if (verifyValSt == Il2CppRigStatus::DestroyedObject ||
        (verifyValSt == Il2CppRigStatus::Ok && verifyPtr != entry.nativePtr)) {
        outSkippedDestroyed = true;
        ++diagnostics_.destroyedSkips;
        FreeEntryGcHandle(entry);
        entry = {};
        if (diagnostics_.trackedMountCount > 0u) --diagnostics_.trackedMountCount;
        return Il2CppRigStatus::Ok;
    }
    if (verifyValSt != Il2CppRigStatus::Ok) {
        return verifyValSt;
    }

    Il2CppRigVec3 readBackPos{};
    Il2CppRigQuat readBackRot{};
    if (!SehGetVec3(getPos, CallTarget(managedObj, verifyPtr), &readBackPos) ||
        !SehGetQuat(getRot, CallTarget(managedObj, verifyPtr), &readBackRot)) {
        ++diagnostics_.readFaults;
        return Il2CppRigStatus::ReadFault;
    }

    if (!IsFiniteVec3(readBackPos) || !IsValidUnitQuat(readBackRot) ||
        !Vec3Close(readBackPos, entry.savedPose.position) ||
        !QuatClose(readBackRot, entry.savedPose.rotation)) {
        ++diagnostics_.verificationFailures;
        // Retain entry and GC handle so caller can retry restoration cleanly.
        return Il2CppRigStatus::WriteVerificationFailed;
    }

    FreeEntryGcHandle(entry);
    entry = {};
    if (diagnostics_.trackedMountCount > 0u) --diagnostics_.trackedMountCount;
    ++diagnostics_.totalRestorations;
    return Il2CppRigStatus::Ok;
}

Il2CppRigStatus Il2CppCameraRigBridge::RestoreMount(Il2CppObject* transformObject) noexcept {
    if (!initialized_) return Il2CppRigStatus::NotInitialized;
    if (!IsOwnerThread()) return Il2CppRigStatus::WrongThread;
    if (!transformObject) return Il2CppRigStatus::InvalidArgument;

    void* nativePtr = nullptr;
    const Il2CppRuntimeStatus cachedSt = api_->TryReadCachedNativePtr(transformObject, &nativePtr);
    if (cachedSt == Il2CppRuntimeStatus::ReadFault) {
        ++diagnostics_.readFaults;
        return Il2CppRigStatus::ReadFault;
    }
    const int32_t idx = FindTrackedIndex(transformObject, nativePtr, nullptr);
    if (idx < 0) return Il2CppRigStatus::NotTracked;

    bool skipped = false;
    return RestoreEntry(tracked_[static_cast<size_t>(idx)], skipped);
}

Il2CppRigStatus Il2CppCameraRigBridge::RestoreAll(Il2CppRigRestoreSummary* outSummary) noexcept {
    if (outSummary) *outSummary = {};
    if (!initialized_) return Il2CppRigStatus::NotInitialized;
    if (!IsOwnerThread()) return Il2CppRigStatus::WrongThread;

    Il2CppRigRestoreSummary summary{};
    Il2CppRigStatus firstError = Il2CppRigStatus::Ok;

    for (size_t i = 0u; i < trackedHighWater_; ++i) {
        if (!tracked_[i].occupied) continue;
        ++summary.attemptedCount;
        bool skippedDestroyed = false;
        const Il2CppRigStatus st = RestoreEntry(tracked_[i], skippedDestroyed);
        if (st == Il2CppRigStatus::Ok) {
            if (skippedDestroyed) {
                ++summary.skippedDestroyedCount;
            } else {
                ++summary.restoredCount;
            }
        } else {
            ++summary.faultCount;
            if (firstError == Il2CppRigStatus::Ok) firstError = st;
        }
    }

    if (outSummary) *outSummary = summary;
    return firstError;
}

} // namespace ugevr::il2cpp
