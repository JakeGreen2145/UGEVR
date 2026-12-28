#include "Il2CppCameraRigBridge.h"
#include "Il2CppBridgeSupport.h"

#include <cmath>
#include <cstring>

namespace ugevr::il2cpp {
namespace {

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

} // namespace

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

Il2CppCameraRigBridge::~Il2CppCameraRigBridge() noexcept {
    if (initialized_ && IsOwnerThread()) (void)Reset();
}

Il2CppRigStatus Il2CppCameraRigBridge::Reset() noexcept {
    if (initialized_) {
        const auto status = RestoreAll();
        if (status != Il2CppRigStatus::Ok) return status;
    }

    api_ = nullptr;
    transformClass_ = nullptr;
    initialized_ = false;
    ownerThreadId_ = 0u;
    diagnostics_ = {};
    world_ = {};
    local_ = {};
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

    auto resolver = runtimeApi.Exports().resolve_icall;
    diagnostics_.hasResolveIcallExport = (resolver != nullptr);
    diagnostics_.hasGcHandles = HasCapability(runtimeApi.Capabilities(), Il2CppRuntimeCapabilities::GcHandles);

    transformClass_ = runtimeApi.FindUnityClass("Transform");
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
        IcallProbe probe(resolver);
        probe.Probe("UnityEngine.Transform::GetParent");
        probe.Probe("UnityEngine.Transform::get_childCount");
        probe.Probe("UnityEngine.Object::GetName");
        detectedAbi = probe.Select(detectedAbi, IcallPreference::RequireMajority);
        if (detectedAbi == Il2CppRigAbiMode::Unknown) {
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

    UnityIcalls calls(resolver, detectedAbi);
    calls.WorldPose(world_);
    calls.LocalPose(local_);
    diagnostics_.abiMode = detectedAbi;
    diagnostics_.resolvedIcallCount = calls.count;
    diagnostics_.hasWorldRead = world_.CanRead();
    diagnostics_.hasWorldWrite = world_.CanWrite();
    diagnostics_.hasLocalRead = local_.CanRead();
    diagnostics_.hasLocalWrite = local_.CanWrite();
    diagnostics_.supportsReversibleWorldWrite =
        diagnostics_.hasWorldRead && diagnostics_.hasWorldWrite && diagnostics_.hasGcHandles;
    diagnostics_.supportsReversibleLocalWrite =
        diagnostics_.hasLocalRead && diagnostics_.hasLocalWrite && diagnostics_.hasGcHandles;

    if (calls.count == 0u) {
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

Il2CppRigStatus Il2CppCameraRigBridge::ResolveTarget(
    Il2CppObject* object, void*& native, void*& target) noexcept {
    // The first call admits the managed type. Every subsequent call checks
    // that the same wrapper still refers to the original native Transform.
    const auto status = native
        ? ValidateTrackedObject<Il2CppRigStatus, false>(api_, diagnostics_.readFaults, object, nullptr, native, nullptr)
        : ValidateTrackedObject<Il2CppRigStatus, true>(api_, diagnostics_.readFaults, object, transformClass_, nullptr, &native);
    if (status == Il2CppRigStatus::Ok)
        target = diagnostics_.abiMode == Il2CppRigAbiMode::Marshalled6000 ? native : static_cast<void*>(object);
    return status;
}

Il2CppRigStatus Il2CppCameraRigBridge::ReadPoseInSpace(
    Il2CppObject* transformObject,
    Il2CppRigPoseSpace space,
    Il2CppRigPose* outPose) noexcept {
    if (!outPose) return Il2CppRigStatus::InvalidArgument;
    *outPose = {};
    if (!initialized_) return Il2CppRigStatus::NotInitialized;
    if (!IsOwnerThread()) return Il2CppRigStatus::WrongThread;

    const auto& calls = Calls(space);
    if (!calls.CanRead()) return Il2CppRigStatus::MissingExport;
    void* native = nullptr;
    UnityPose pose;
    const auto status = calls.Read([&](void*& target) { return ResolveTarget(transformObject, native, target); },
        pose, diagnostics_.readFaults);
    if (status != Il2CppRigStatus::Ok) return status;
    if (!pose.Valid()) return Il2CppRigStatus::InvalidValue;
    *outPose = pose;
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
    if (!pose.Valid()) return Il2CppRigStatus::InvalidValue;

    const auto& calls = Calls(space);
    if (!calls.CanWrite() || !calls.CanRead() || !diagnostics_.hasGcHandles)
        return Il2CppRigStatus::MissingExport;

    void* native = nullptr;
    auto resolve = [&](void*& target) { return ResolveTarget(transformObject, native, target); };
    UnityPose previous;
    auto status = calls.Read(resolve, previous, diagnostics_.readFaults);
    if (status != Il2CppRigStatus::Ok) return status;
    if (!previous.Valid()) return Il2CppRigStatus::InvalidValue;

    Changes::Change change;
    status = tracked_.Remember(change, transformObject, native, {space, previous});
    if (status != Il2CppRigStatus::Ok) return status;

    bool unchanged = false;
    status = calls.Write(resolve, pose, diagnostics_.readFaults, &previous, &unchanged);
    if (status == Il2CppRigStatus::Ok) ++diagnostics_.totalPoseWrites;
    else if (status == Il2CppRigStatus::DestroyedObject) tracked_.Skip(*change.entry);
    else if (unchanged) tracked_.DiscardNew(change);
    return status;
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
    Il2CppObject* object, const Changes::Entry& entry) noexcept {
    const auto& calls = Calls(entry.original.space);
    if (!calls.CanRead() || !calls.CanWrite()) return Il2CppRigStatus::MissingExport;
    void* native = nullptr;
    return calls.Restore([&](void*& target) {
        const auto status = ResolveTarget(object, native, target);
        return status == Il2CppRigStatus::Ok && native != entry.native ? Il2CppRigStatus::DestroyedObject : status;
    }, entry.original.pose, diagnostics_);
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
    return tracked_.RestoreOne(transformObject, nativePtr,
        [this](Il2CppObject* target, const Changes::Entry& entry) { return RestoreEntry(target, entry); });
}

Il2CppRigStatus Il2CppCameraRigBridge::RestoreAll(Il2CppRigRestoreSummary* outSummary) noexcept {
    if (outSummary) *outSummary = {};
    if (!initialized_) return Il2CppRigStatus::NotInitialized;
    if (!IsOwnerThread()) return Il2CppRigStatus::WrongThread;

    return tracked_.RestoreAll(outSummary,
        [this](Il2CppObject* target, const Changes::Entry& entry) { return RestoreEntry(target, entry); });
}

} // namespace ugevr::il2cpp
