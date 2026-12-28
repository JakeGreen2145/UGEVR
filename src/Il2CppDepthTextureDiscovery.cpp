#include "Il2CppDepthTextureDiscovery.h"
#include "Il2CppBridgeSupport.h"

#include <cstring>

namespace ugevr::il2cpp {
namespace {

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

} // namespace

Il2CppDepthTextureDiscovery::~Il2CppDepthTextureDiscovery() noexcept {
    if (initialized_ && IsOwnerThread()) {
        (void)Reset();
    }
}

bool Il2CppDepthTextureDiscovery::IsOwnerThread() const noexcept {
    return ownerThreadId_ != 0u && GetCurrentThreadId() == ownerThreadId_;
}

void* Il2CppDepthTextureDiscovery::CallTarget(Il2CppObject* managedObj, void* nativePtr) const noexcept {
    return (diagnostics_.abiMode == Il2CppDepthAbiMode::Marshalled6000)
        ? nativePtr
        : static_cast<void*>(managedObj);
}

Il2CppDepthStatus Il2CppDepthTextureDiscovery::ValidateLiveNativePtr(
    Il2CppObject* object,
    void* expectedNativePtr,
    void** outNativePtr) noexcept {
    return ValidateTrackedObject<Il2CppDepthStatus, false>(api_, diagnostics_.readFaults, object,
        nullptr, expectedNativePtr, outNativePtr);
}

Il2CppDepthStatus Il2CppDepthTextureDiscovery::ValidateManagedObject(
    Il2CppObject* object,
    Il2CppClass* requiredClass,
    void* expectedNativePtr,
    void** outNativePtr) noexcept {
    return ValidateTrackedObject<Il2CppDepthStatus, true>(api_, diagnostics_.readFaults, object,
        requiredClass, expectedNativePtr, outNativePtr);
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

    auto resolveIcall = runtimeApi.Exports().resolve_icall;
    diagnostics_.hasResolveIcallExport = (resolveIcall != nullptr);
    if (!resolveIcall) {
        api_ = nullptr;
        return Il2CppDepthStatus::MissingExport;
    }

    stringNew_ = runtimeApi.Exports().string_new;

    // Resolve Camera & Texture classes + cached m_CachedPtr offset.
    size_t cachedPtrOffset = 0u;
    (void)runtimeApi.ResolveUnityObjectCachedPtrOffset(&cachedPtrOffset);

    cameraClass_ = runtimeApi.FindUnityClass("Camera");
    textureClass_ = runtimeApi.FindUnityClass("Texture");
    diagnostics_.hasCameraClass = cameraClass_ != nullptr;
    diagnostics_.hasTextureClass = textureClass_ != nullptr;
    diagnostics_.hasGcHandles = HasCapability(runtimeApi.Capabilities(), Il2CppRuntimeCapabilities::GcHandles);

    IcallProbe probe(resolveIcall);
    const auto getMode = probe.Probe("UnityEngine.Camera::get_depthTextureMode");
    const auto setMode = probe.Probe("UnityEngine.Camera::set_depthTextureMode");
    const auto property = probe.Probe("UnityEngine.Shader::PropertyToID");
    const auto global = probe.Probe("UnityEngine.Shader::GetGlobalTextureImpl", "UnityEngine.Shader::GetGlobalTexture");
    const auto native = probe.Probe("UnityEngine.Texture::GetNativeTexturePtr");
    const auto selectedMode = abiOverride != Il2CppDepthAbiMode::Unknown
        ? abiOverride : probe.Select(abiOverride, IcallPreference::PreferInjected);
    if (selectedMode == Il2CppDepthAbiMode::Unknown) {
        api_ = nullptr;
        return Il2CppDepthStatus::MissingExport;
    }

    diagnostics_.abiMode = selectedMode;
    UnityIcalls calls(resolveIcall, selectedMode);
    calls.Bind(getDepthTextureMode_, getMode);
    calls.Bind(setDepthTextureMode_, setMode);
    calls.BindVariant(propertyToIdDirect_, propertyToIdInjected_, property);
    calls.Bind(getGlobalTexture_, global);
    calls.Bind(getNativeTexturePtr_, native);
    calls.Bind(getTextureWidth_, "UnityEngine.Texture::GetDataWidth");
    calls.Bind(getTextureHeight_, "UnityEngine.Texture::GetDataHeight");
    diagnostics_.resolvedIcallCount = calls.count;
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
    if (!SehRead(&rawMode, getDepthTextureMode_, CallTarget(cameraObject, nativePtr))) {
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
    if (!SehRead(&rawCurrent, getDepthTextureMode_, CallTarget(cameraObject, nativePtr))) {
        diagnostics_.readFaults++;
        return Il2CppDepthStatus::ReadFault;
    }
    const uint32_t currentMode = static_cast<uint32_t>(rawCurrent);
    if (!IsValidDepthModeFlags(currentMode)) {
        return Il2CppDepthStatus::InvalidValue;
    }

    const uint32_t targetMode = replaceExisting ? modeFlags : (currentMode | modeFlags);

    Changes::Change change;
    const auto tracked = tracked_.Remember(change, cameraObject, nativePtr, currentMode);
    if (tracked != Il2CppDepthStatus::Ok) return tracked;

    const auto live = ValidateLiveNativePtr(cameraObject, nativePtr, nullptr);
    if (live != Il2CppDepthStatus::Ok) {
        tracked_.DiscardNew(change);
        return live;
    }

    uint32_t observed = 0;
    const auto status = WriteAndVerify(cameraObject, nativePtr, targetMode, observed);
    if (status == Il2CppDepthStatus::DestroyedObject) tracked_.Skip(*change.entry);
    else if (status == Il2CppDepthStatus::WriteVerificationFailed && observed == currentMode)
        tracked_.DiscardNew(change);
    else if (status == Il2CppDepthStatus::Ok) ++diagnostics_.totalModeWrites;
    return status;
}

Il2CppDepthStatus Il2CppDepthTextureDiscovery::WriteAndVerify(
    Il2CppObject* camera, void* native, uint32_t mode, uint32_t& observed) noexcept {
    // A faulting setter may already have mutated Unity. Retain the baseline.
    void* target = CallTarget(camera, native);
    if (!SehInvoke(setDepthTextureMode_, target, static_cast<int32_t>(mode))) {
        ++diagnostics_.readFaults;
        return Il2CppDepthStatus::ReadFault;
    }
    const auto live = ValidateLiveNativePtr(camera, native, nullptr);
    if (live != Il2CppDepthStatus::Ok) return live;

    int32_t readBack = 0;
    if (!SehRead(&readBack, getDepthTextureMode_, target)) {
        ++diagnostics_.readFaults;
        return Il2CppDepthStatus::ReadFault;
    }
    observed = static_cast<uint32_t>(readBack);
    if (observed == mode) return Il2CppDepthStatus::Ok;
    ++diagnostics_.verificationFailures;
    return Il2CppDepthStatus::WriteVerificationFailed;
}

Il2CppDepthStatus Il2CppDepthTextureDiscovery::RestoreEntry(
    Il2CppObject* object, const Changes::Entry& entry) noexcept {
    const auto live = ValidateManagedObject(object, cameraClass_, entry.native, nullptr);
    if (live == Il2CppDepthStatus::InvalidObjectType) return Il2CppDepthStatus::DestroyedObject;
    if (live != Il2CppDepthStatus::Ok) return live;
    uint32_t observed = 0;
    return WriteAndVerify(object, entry.native, entry.original, observed);
}

Il2CppDepthStatus Il2CppDepthTextureDiscovery::RestoreCamera(Il2CppObject* cameraObject) noexcept {
    if (!cameraObject) return Il2CppDepthStatus::InvalidArgument;
    if (!initialized_) return Il2CppDepthStatus::NotInitialized;
    if (!IsOwnerThread()) return Il2CppDepthStatus::WrongThread;
    if (!diagnostics_.supportsDepthModeControl) return Il2CppDepthStatus::MissingExport;

    // Locate entry by exact live nativePtr first, or fallback to managedObject if destroyed/replaced.
    void* liveNativePtr = nullptr;
    (void)ValidateManagedObject(cameraObject, cameraClass_, nullptr, &liveNativePtr);
    return tracked_.RestoreOne(cameraObject, liveNativePtr,
        [this](Il2CppObject* target, const Changes::Entry& entry) { return RestoreEntry(target, entry); });
}

Il2CppDepthStatus Il2CppDepthTextureDiscovery::RestoreAll(Il2CppDepthRestoreSummary* outSummary) noexcept {
    if (outSummary) *outSummary = {};
    if (!initialized_) return Il2CppDepthStatus::NotInitialized;
    if (!IsOwnerThread()) return Il2CppDepthStatus::WrongThread;

    return tracked_.RestoreAll(outSummary,
        [this](Il2CppObject* target, const Changes::Entry& entry) { return RestoreEntry(target, entry); });
}

Il2CppDepthStatus Il2CppDepthTextureDiscovery::QuerySingleGlobalTexture(
    int32_t propertyId,
    Il2CppGlobalTextureInfo* outInfo) noexcept {
    *outInfo = {};
    if (propertyId == 0) return Il2CppDepthStatus::MissingExport;

    void* rawTex = nullptr;
    if (!SehRead(&rawTex, getGlobalTexture_, propertyId)) {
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
            if (!SehRead(&marshalled, marshalNativeObject_, rawTex, marshalUser_)) {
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
    if (!SehRead(&gpuPtr, getNativeTexturePtr_, callTarget)) {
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
        const bool okW = SehRead(&w, getTextureWidth_, callTarget);
        const bool okH = SehRead(&h, getTextureHeight_, callTarget);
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
