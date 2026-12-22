#include "Il2CppEyeTexturePool.h"

namespace ugevr::il2cpp {
namespace {

template <typename FnPtr>
FnPtr ResolveFirst(void* (*resolver)(const char*), const char* primary, const char* alternate = nullptr) noexcept {
    if (!resolver) return nullptr;
    if (primary) {
        if (void* fn = resolver(primary)) return reinterpret_cast<FnPtr>(fn);
    }
    if (alternate) {
        if (void* fn = resolver(alternate)) return reinterpret_cast<FnPtr>(fn);
    }
    return nullptr;
}

} // namespace

const char* Il2CppEyeTexturePool::StatusName(Il2CppEyeTexturePoolStatus status) noexcept {
    switch (status) {
    case Il2CppEyeTexturePoolStatus::Ok: return "Ok";
    case Il2CppEyeTexturePoolStatus::NotInitialized: return "NotInitialized";
    case Il2CppEyeTexturePoolStatus::InvalidArgument: return "InvalidArgument";
    case Il2CppEyeTexturePoolStatus::MissingExport: return "MissingExport";
    case Il2CppEyeTexturePoolStatus::CreationFailed: return "CreationFailed";
    case Il2CppEyeTexturePoolStatus::NativePointerUnavailable: return "NativePointerUnavailable";
    case Il2CppEyeTexturePoolStatus::ValidationFailed: return "ValidationFailed";
    default: return "Unknown";
    }
}

bool Il2CppEyeTexturePool::IsValidDesc(const Il2CppEyeTextureDesc& desc) noexcept {
    if (desc.width <= 0 || desc.width > Il2CppEyeTextureDesc::kMaxDimension) return false;
    if (desc.height <= 0 || desc.height > Il2CppEyeTextureDesc::kMaxDimension) return false;
    if (desc.graphicsFormat < Il2CppEyeTextureDesc::kUnspecifiedFormat) return false;
    if (desc.legacyFormat < Il2CppEyeTextureDesc::kUnspecifiedFormat) return false;
    if (desc.depthStencilFormat < Il2CppEyeTextureDesc::kUnspecifiedFormat) return false;
    if (desc.depthBits < 0 || desc.depthBits > 32) return false;
    if (desc.antiAliasing != 1 && desc.antiAliasing != 2 &&
        desc.antiAliasing != 4 && desc.antiAliasing != 8) {
        return false;
    }
    return true;
}

void Il2CppEyeTexturePool::DestroySlot(EyeSlot& slot) noexcept {
    if (slot.gcHandle.IsValid()) {
        Il2CppObject* managedObj = slot.gcHandle.Target();
        if (managedObj && rtBridge_ && rtBridge_->IsInitialized()) {
            const Il2CppRenderTextureHandle handle{managedObj, nullptr};
            void* currentNativePtr = nullptr;
            if (rtBridge_->ValidateRenderTexture(handle, &currentNativePtr) == Il2CppRuntimeStatus::Ok &&
                currentNativePtr != nullptr) {
                (void)rtBridge_->Release(handle);
                if (destroyImmediate_) {
                    void* destroyTarget =
                        (diagnostics_.abiMode == Il2CppRenderTextureAbiMode::Marshalled6000)
                            ? currentNativePtr
                            : static_cast<void*>(managedObj);
                    destroyImmediate_(destroyTarget, 0u);
                }
                ++diagnostics_.releasedTargets;
            }
        }
        slot.gcHandle.Release();
    }
    slot.nativeObjectPtr = nullptr;
    slot.nativeTexturePtr = nullptr;
    slot.nativeDepthBufferPtr = nullptr;
    slot.lastInfo = {};
    slot.active = false;
}

void Il2CppEyeTexturePool::ReleasePair() noexcept {
    DestroySlot(left_);
    DestroySlot(right_);
    hasActivePair_ = false;
    activeDesc_ = {};
    diagnostics_.hasActivePair = false;
}

void Il2CppEyeTexturePool::Reset() noexcept {
    ReleasePair();
    api_ = nullptr;
    rtBridge_ = nullptr;
    renderTextureClass_ = nullptr;
    initialized_ = false;
    diagnostics_ = {};
    objectNew_ = nullptr;
    internalCreate_ = nullptr;
    setWidth_ = nullptr;
    setHeight_ = nullptr;
    setColorFormat_ = nullptr;
    setGraphicsFormat_ = nullptr;
    setLegacyFormat_ = nullptr;
    setDepthStencilFormat_ = nullptr;
    setDepthBits_ = nullptr;
    setAntiAliasing_ = nullptr;
    setSrgbReadWrite_ = nullptr;
    destroyImmediate_ = nullptr;
}

Il2CppEyeTexturePoolStatus Il2CppEyeTexturePool::Initialize(
    Il2CppRuntimeApi& runtimeApi,
    Il2CppRenderTextureBridge& renderTextureBridge) noexcept {
    Reset();

    if (!runtimeApi.IsInitialized() || !runtimeApi.Module() || !renderTextureBridge.IsInitialized()) {
        return Il2CppEyeTexturePoolStatus::NotInitialized;
    }

    const Il2CppRenderTextureAbiMode abiMode = renderTextureBridge.AbiMode();
    if (abiMode != Il2CppRenderTextureAbiMode::Direct2018To2023 &&
        abiMode != Il2CppRenderTextureAbiMode::Marshalled6000) {
        return Il2CppEyeTexturePoolStatus::NotInitialized;
    }
    const bool marshalled = (abiMode == Il2CppRenderTextureAbiMode::Marshalled6000);
    diagnostics_.abiMode = abiMode;

    objectNew_ = reinterpret_cast<ObjectNewFn>(GetProcAddress(runtimeApi.Module(), "il2cpp_object_new"));
    diagnostics_.hasObjectNewExport = (objectNew_ != nullptr);

    diagnostics_.hasGcHandles = HasCapability(runtimeApi.Capabilities(), Il2CppRuntimeCapabilities::GcHandles);

    (void)runtimeApi.FindClass("UnityEngine", "RenderTexture", &renderTextureClass_, "UnityEngine.CoreModule", false);
    diagnostics_.hasRenderTextureClass = (renderTextureClass_ != nullptr);

    auto resolver = reinterpret_cast<ResolveIcallFn>(GetProcAddress(runtimeApi.Module(), "il2cpp_resolve_icall"));
    if (resolver) {
        // Internal_Create([Writable] RenderTexture mono) takes the managed Il2CppObject*
        // on both Unity 2018-2023 and Unity 6000 so Unity can populate m_CachedPtr.
        internalCreate_ = ResolveFirst<InternalCreateFn>(
            resolver,
            "UnityEngine.RenderTexture::Internal_Create");

        // Resolve setter icalls strictly matching renderTextureBridge.AbiMode() — never mix ABIs.
        setWidth_ = ResolveFirst<SetInt32Fn>(
            resolver,
            marshalled ? "UnityEngine.RenderTexture::set_width_Injected" : "UnityEngine.RenderTexture::set_width");
        setHeight_ = ResolveFirst<SetInt32Fn>(
            resolver,
            marshalled ? "UnityEngine.RenderTexture::set_height_Injected" : "UnityEngine.RenderTexture::set_height");
        setColorFormat_ = ResolveFirst<SetInt32Fn>(
            resolver,
            marshalled ? "UnityEngine.RenderTexture::SetColorFormat_Injected" : "UnityEngine.RenderTexture::SetColorFormat");
        setGraphicsFormat_ = ResolveFirst<SetInt32Fn>(
            resolver,
            marshalled ? "UnityEngine.RenderTexture::set_graphicsFormat_Injected" : "UnityEngine.RenderTexture::set_graphicsFormat");
        setLegacyFormat_ = ResolveFirst<SetInt32Fn>(
            resolver,
            marshalled ? "UnityEngine.RenderTexture::set_format_Injected" : "UnityEngine.RenderTexture::set_format");
        setDepthStencilFormat_ = ResolveFirst<SetInt32Fn>(
            resolver,
            marshalled ? "UnityEngine.RenderTexture::set_depthStencilFormat_Injected" : "UnityEngine.RenderTexture::set_depthStencilFormat");
        setDepthBits_ = ResolveFirst<SetInt32Fn>(
            resolver,
            marshalled ? "UnityEngine.RenderTexture::set_depth_Injected" : "UnityEngine.RenderTexture::set_depth");
        setAntiAliasing_ = ResolveFirst<SetInt32Fn>(
            resolver,
            marshalled ? "UnityEngine.RenderTexture::set_antiAliasing_Injected" : "UnityEngine.RenderTexture::set_antiAliasing");
        setSrgbReadWrite_ = ResolveFirst<SetBoolByteFn>(
            resolver,
            marshalled ? "UnityEngine.RenderTexture::SetSRGBReadWrite_Injected" : "UnityEngine.RenderTexture::SetSRGBReadWrite");
        destroyImmediate_ = ResolveFirst<DestroyImmediateFn>(
            resolver,
            marshalled ? "UnityEngine.Object::DestroyImmediate_Injected" : "UnityEngine.Object::DestroyImmediate");
    }

    diagnostics_.hasInternalCreate = (internalCreate_ != nullptr);
    diagnostics_.hasSetWidth = (setWidth_ != nullptr);
    diagnostics_.hasSetHeight = (setHeight_ != nullptr);
    diagnostics_.hasSetGraphicsFormat = (setColorFormat_ != nullptr || setGraphicsFormat_ != nullptr);
    diagnostics_.hasSetLegacyFormat = (setLegacyFormat_ != nullptr);
    diagnostics_.hasSetDepthStencilFormat = (setDepthStencilFormat_ != nullptr);
    diagnostics_.hasSetDepthBits = (setDepthBits_ != nullptr);
    diagnostics_.hasSetAntiAliasing = (setAntiAliasing_ != nullptr);
    diagnostics_.hasSetSrgb = (setSrgbReadWrite_ != nullptr);
    diagnostics_.hasDestroyImmediate = (destroyImmediate_ != nullptr);

    const bool hasBridgeLifecycleAndPtr =
        renderTextureBridge.SupportsLifecycle() &&
        renderTextureBridge.SupportsNativeTextureExtraction();

    const bool hasCoreExports =
        objectNew_ != nullptr &&
        diagnostics_.hasGcHandles &&
        renderTextureClass_ != nullptr &&
        internalCreate_ != nullptr &&
        setWidth_ != nullptr &&
        setHeight_ != nullptr &&
        hasBridgeLifecycleAndPtr;

    if (!hasCoreExports) {
        // Clear callable pointers while preserving diagnostics_ for callers.
        renderTextureClass_ = nullptr;
        objectNew_ = nullptr;
        internalCreate_ = nullptr;
        setWidth_ = nullptr;
        setHeight_ = nullptr;
        setColorFormat_ = nullptr;
        setGraphicsFormat_ = nullptr;
        setLegacyFormat_ = nullptr;
        setDepthStencilFormat_ = nullptr;
        setDepthBits_ = nullptr;
        setAntiAliasing_ = nullptr;
        setSrgbReadWrite_ = nullptr;
        destroyImmediate_ = nullptr;
        return Il2CppEyeTexturePoolStatus::MissingExport;
    }

    api_ = &runtimeApi;
    rtBridge_ = &renderTextureBridge;
    initialized_ = true;
    diagnostics_.initialized = true;
    return Il2CppEyeTexturePoolStatus::Ok;
}

Il2CppEyeTexturePoolStatus Il2CppEyeTexturePool::ValidateCapabilitiesForDesc(
    const Il2CppEyeTextureDesc& desc) const noexcept {
    if (desc.graphicsFormat != Il2CppEyeTextureDesc::kUnspecifiedFormat &&
        !setColorFormat_ && !setGraphicsFormat_) {
        return Il2CppEyeTexturePoolStatus::MissingExport;
    }
    if (desc.legacyFormat != Il2CppEyeTextureDesc::kUnspecifiedFormat && !setLegacyFormat_) {
        return Il2CppEyeTexturePoolStatus::MissingExport;
    }
    if (desc.depthStencilFormat != Il2CppEyeTextureDesc::kUnspecifiedFormat && !setDepthStencilFormat_) {
        return Il2CppEyeTexturePoolStatus::MissingExport;
    }
    if (desc.depthBits > 0 && !setDepthBits_) {
        return Il2CppEyeTexturePoolStatus::MissingExport;
    }
    if (desc.antiAliasing > 1 && !setAntiAliasing_) {
        return Il2CppEyeTexturePoolStatus::MissingExport;
    }
    if (desc.configureSrgb && !setSrgbReadWrite_) {
        return Il2CppEyeTexturePoolStatus::MissingExport;
    }
    return Il2CppEyeTexturePoolStatus::Ok;
}

Il2CppEyeTexturePoolStatus Il2CppEyeTexturePool::CreateSlot(
    const Il2CppEyeTextureDesc& desc,
    EyeSlot& outSlot) noexcept {
    DestroySlot(outSlot);

    Il2CppObject* obj = objectNew_(renderTextureClass_);
    if (!obj) {
        return Il2CppEyeTexturePoolStatus::CreationFailed;
    }

    // Pin via strong GC handle BEFORE Internal_Create so GC cannot collect the wrapper.
    ScopedIl2CppGcHandle handle(*api_, obj, Il2CppGcHandleKind::Strong);
    if (!handle.IsValid()) {
        return Il2CppEyeTexturePoolStatus::CreationFailed;
    }
    outSlot.gcHandle = std::move(handle);

    internalCreate_(obj);

    const Il2CppRenderTextureHandle rtHandle{obj, nullptr};
    void* nativeObjPtr = nullptr;
    if (rtBridge_->ValidateRenderTexture(rtHandle, &nativeObjPtr) != Il2CppRuntimeStatus::Ok ||
        !nativeObjPtr) {
        DestroySlot(outSlot);
        return Il2CppEyeTexturePoolStatus::CreationFailed;
    }
    outSlot.nativeObjectPtr = nativeObjPtr;

    void* callTarget =
        (diagnostics_.abiMode == Il2CppRenderTextureAbiMode::Marshalled6000)
            ? nativeObjPtr
            : static_cast<void*>(obj);

    setWidth_(callTarget, desc.width);
    setHeight_(callTarget, desc.height);

    if (desc.graphicsFormat != Il2CppEyeTextureDesc::kUnspecifiedFormat) {
        if (setColorFormat_) {
            setColorFormat_(callTarget, desc.graphicsFormat);
        } else if (setGraphicsFormat_) {
            setGraphicsFormat_(callTarget, desc.graphicsFormat);
        }
    }
    if (desc.legacyFormat != Il2CppEyeTextureDesc::kUnspecifiedFormat && setLegacyFormat_) {
        setLegacyFormat_(callTarget, desc.legacyFormat);
    }
    if (desc.depthStencilFormat != Il2CppEyeTextureDesc::kUnspecifiedFormat && setDepthStencilFormat_) {
        setDepthStencilFormat_(callTarget, desc.depthStencilFormat);
    }
    if (desc.depthBits > 0 && setDepthBits_) {
        setDepthBits_(callTarget, desc.depthBits);
    }
    if (setAntiAliasing_) {
        setAntiAliasing_(callTarget, desc.antiAliasing);
    }
    if (desc.configureSrgb && setSrgbReadWrite_) {
        setSrgbReadWrite_(callTarget, desc.srgb ? 1u : 0u);
    }

    void* gpuTexPtr = nullptr;
    bool createdNow = false;
    const Il2CppRuntimeStatus ensureStatus =
        rtBridge_->EnsureCreatedAndGetNativeTexturePtr(rtHandle, &gpuTexPtr, &createdNow);
    if (ensureStatus != Il2CppRuntimeStatus::Ok || !gpuTexPtr) {
        DestroySlot(outSlot);
        return (ensureStatus == Il2CppRuntimeStatus::NotFound)
            ? Il2CppEyeTexturePoolStatus::NativePointerUnavailable
            : Il2CppEyeTexturePoolStatus::CreationFailed;
    }

    Il2CppRenderTextureInfo info{};
    if (rtBridge_->Inspect(rtHandle, &info) != Il2CppRuntimeStatus::Ok) {
        DestroySlot(outSlot);
        return Il2CppEyeTexturePoolStatus::ValidationFailed;
    }
    if (info.hasWidth && info.width != desc.width) {
        DestroySlot(outSlot);
        return Il2CppEyeTexturePoolStatus::ValidationFailed;
    }
    if (info.hasHeight && info.height != desc.height) {
        DestroySlot(outSlot);
        return Il2CppEyeTexturePoolStatus::ValidationFailed;
    }
    if (desc.graphicsFormat != Il2CppEyeTextureDesc::kUnspecifiedFormat &&
        info.hasGraphicsFormat && info.graphicsFormat != desc.graphicsFormat) {
        DestroySlot(outSlot);
        return Il2CppEyeTexturePoolStatus::ValidationFailed;
    }
    if (desc.legacyFormat != Il2CppEyeTextureDesc::kUnspecifiedFormat &&
        info.hasLegacyFormat && info.legacyFormat != desc.legacyFormat) {
        DestroySlot(outSlot);
        return Il2CppEyeTexturePoolStatus::ValidationFailed;
    }
    if (desc.depthStencilFormat != Il2CppEyeTextureDesc::kUnspecifiedFormat &&
        info.hasDepthStencilFormat && info.depthStencilFormat != desc.depthStencilFormat) {
        DestroySlot(outSlot);
        return Il2CppEyeTexturePoolStatus::ValidationFailed;
    }
    if (info.hasAntiAliasing && info.antiAliasing != desc.antiAliasing) {
        DestroySlot(outSlot);
        return Il2CppEyeTexturePoolStatus::ValidationFailed;
    }
    if (desc.configureSrgb && info.hasSrgb && info.srgb != desc.srgb) {
        DestroySlot(outSlot);
        return Il2CppEyeTexturePoolStatus::ValidationFailed;
    }

    outSlot.nativeTexturePtr = gpuTexPtr;
    outSlot.nativeDepthBufferPtr = info.hasNativeDepthBufferPtr ? info.nativeDepthBufferPtr : nullptr;
    outSlot.lastInfo = info;
    outSlot.active = true;
    return Il2CppEyeTexturePoolStatus::Ok;
}

bool Il2CppEyeTexturePool::RevalidateSteadyStateSlot(
    const Il2CppEyeTextureDesc& desc,
    EyeSlot& slot,
    bool& outDestroyed) noexcept {
    outDestroyed = false;
    if (!slot.active || !slot.gcHandle.IsValid()) {
        outDestroyed = true;
        return false;
    }

    Il2CppObject* managedObj = slot.gcHandle.Target();
    if (!managedObj) {
        outDestroyed = true;
        return false;
    }

    const Il2CppRenderTextureHandle handle{managedObj, nullptr};
    void* currentNativeObj = nullptr;
    const Il2CppRuntimeStatus valStatus = rtBridge_->ValidateRenderTexture(handle, &currentNativeObj);
    if (valStatus != Il2CppRuntimeStatus::Ok || currentNativeObj != slot.nativeObjectPtr) {
        outDestroyed = true;
        return false;
    }

    bool isCreated = false;
    if (rtBridge_->IsCreated(handle, &isCreated) != Il2CppRuntimeStatus::Ok || !isCreated) {
        outDestroyed = true;
        return false;
    }

    Il2CppRenderTextureInfo info{};
    if (rtBridge_->Inspect(handle, &info) != Il2CppRuntimeStatus::Ok) {
        outDestroyed = true;
        return false;
    }
    if (!info.hasNativeTexturePtr || !info.nativeTexturePtr) {
        outDestroyed = true;
        return false;
    }
    if ((info.hasWidth && info.width != desc.width) ||
        (info.hasHeight && info.height != desc.height)) {
        return false;
    }
    if (desc.graphicsFormat != Il2CppEyeTextureDesc::kUnspecifiedFormat &&
        info.hasGraphicsFormat && info.graphicsFormat != desc.graphicsFormat) {
        return false;
    }
    if (desc.legacyFormat != Il2CppEyeTextureDesc::kUnspecifiedFormat &&
        info.hasLegacyFormat && info.legacyFormat != desc.legacyFormat) {
        return false;
    }
    if (desc.depthStencilFormat != Il2CppEyeTextureDesc::kUnspecifiedFormat &&
        info.hasDepthStencilFormat && info.depthStencilFormat != desc.depthStencilFormat) {
        return false;
    }
    if (info.hasAntiAliasing && info.antiAliasing != desc.antiAliasing) {
        return false;
    }
    if (desc.configureSrgb && info.hasSrgb && info.srgb != desc.srgb) {
        return false;
    }

    slot.nativeTexturePtr = info.nativeTexturePtr;
    slot.nativeDepthBufferPtr = info.hasNativeDepthBufferPtr ? info.nativeDepthBufferPtr : nullptr;
    slot.lastInfo = info;
    return true;
}

void Il2CppEyeTexturePool::PopulateTarget(
    const EyeSlot& slot,
    Il2CppObject* managedObj,
    Il2CppEyeTextureTarget& outTarget) noexcept {
    outTarget = {};
    outTarget.managedObject = managedObj;
    outTarget.nativeObjectPtr = slot.nativeObjectPtr;
    outTarget.nativeTexturePtr = slot.nativeTexturePtr;
    outTarget.nativeDepthBufferPtr = slot.nativeDepthBufferPtr;
    outTarget.width = slot.lastInfo.width;
    outTarget.height = slot.lastInfo.height;
    outTarget.graphicsFormat = slot.lastInfo.graphicsFormat;
    outTarget.legacyFormat = slot.lastInfo.legacyFormat;
    outTarget.depthStencilFormat = slot.lastInfo.depthStencilFormat;
    outTarget.antiAliasing = slot.lastInfo.hasAntiAliasing ? slot.lastInfo.antiAliasing : 1;
    outTarget.srgb = slot.lastInfo.srgb;
    outTarget.isCreated = slot.lastInfo.hasIsCreated ? slot.lastInfo.isCreated : true;
}

Il2CppEyeTexturePoolStatus Il2CppEyeTexturePool::AcquirePair(
    const Il2CppEyeTextureDesc& desc,
    Il2CppEyeTexturePair* outPair) noexcept {
    if (!outPair) {
        return Il2CppEyeTexturePoolStatus::InvalidArgument;
    }
    *outPair = {};

    if (!initialized_ || !api_ || !rtBridge_ || !rtBridge_->IsInitialized()) {
        return Il2CppEyeTexturePoolStatus::NotInitialized;
    }
    if (!IsValidDesc(desc)) {
        return Il2CppEyeTexturePoolStatus::InvalidArgument;
    }

    const Il2CppEyeTexturePoolStatus capStatus = ValidateCapabilitiesForDesc(desc);
    if (capStatus != Il2CppEyeTexturePoolStatus::Ok) {
        return capStatus;
    }

    bool recoveredFromDestruction = false;
    bool recoveredFromConfigChange = false;

    if (hasActivePair_) {
        if (desc == activeDesc_) {
            bool leftDestroyed = false;
            bool rightDestroyed = false;
            const bool leftOk = RevalidateSteadyStateSlot(desc, left_, leftDestroyed);
            const bool rightOk = RevalidateSteadyStateSlot(desc, right_, rightDestroyed);
            if (leftOk && rightOk) {
                ++diagnostics_.steadyStateReuses;
                PopulateTarget(left_, left_.gcHandle.Target(), outPair->left);
                PopulateTarget(right_, right_.gcHandle.Target(), outPair->right);
                outPair->reallocatedThisCall = false;
                outPair->recoveredFromDestruction = false;
                outPair->recoveredFromConfigChange = false;
                outPair->generation = diagnostics_.generation;
                return Il2CppEyeTexturePoolStatus::Ok;
            }
            recoveredFromDestruction = leftDestroyed || rightDestroyed;
            recoveredFromConfigChange = !recoveredFromDestruction;
        } else {
            recoveredFromConfigChange = true;
        }
    }

    const bool wasActive = hasActivePair_;
    ReleasePair();

    EyeSlot newLeft{};
    const Il2CppEyeTexturePoolStatus leftStatus = CreateSlot(desc, newLeft);
    if (leftStatus != Il2CppEyeTexturePoolStatus::Ok) {
        ++diagnostics_.failedAllocations;
        return leftStatus;
    }

    EyeSlot newRight{};
    const Il2CppEyeTexturePoolStatus rightStatus = CreateSlot(desc, newRight);
    if (rightStatus != Il2CppEyeTexturePoolStatus::Ok) {
        // Atomic rollback: deterministically release and destroy newLeft so zero RT or GC handles leak.
        DestroySlot(newLeft);
        ++diagnostics_.failedAllocations;
        ++diagnostics_.rollbacks;
        return rightStatus;
    }

    // Fail closed if Left and Right ever alias the same managed, native, or GPU texture identity.
    Il2CppObject* leftObj = newLeft.gcHandle.Target();
    Il2CppObject* rightObj = newRight.gcHandle.Target();
    if (!leftObj || !rightObj ||
        leftObj == rightObj ||
        newLeft.nativeObjectPtr == newRight.nativeObjectPtr ||
        newLeft.nativeTexturePtr == newRight.nativeTexturePtr) {
        const bool sameUnderlyingObject = (leftObj == rightObj || newLeft.nativeObjectPtr == newRight.nativeObjectPtr);
        if (sameUnderlyingObject) {
            newRight.gcHandle.Release();
            newRight.nativeObjectPtr = nullptr;
            newRight.nativeTexturePtr = nullptr;
            newRight.active = false;
        } else {
            DestroySlot(newRight);
        }
        DestroySlot(newLeft);
        ++diagnostics_.failedAllocations;
        ++diagnostics_.rollbacks;
        return Il2CppEyeTexturePoolStatus::ValidationFailed;
    }

    left_ = std::move(newLeft);
    right_ = std::move(newRight);
    activeDesc_ = desc;
    hasActivePair_ = true;
    diagnostics_.hasActivePair = true;
    ++diagnostics_.generation;
    ++diagnostics_.allocations;
    if (wasActive) {
        ++diagnostics_.reallocations;
    }
    if (recoveredFromDestruction) {
        ++diagnostics_.destructionRecoveries;
    }

    PopulateTarget(left_, left_.gcHandle.Target(), outPair->left);
    PopulateTarget(right_, right_.gcHandle.Target(), outPair->right);
    outPair->reallocatedThisCall = true;
    outPair->recoveredFromDestruction = recoveredFromDestruction;
    outPair->recoveredFromConfigChange = recoveredFromConfigChange;
    outPair->generation = diagnostics_.generation;
    return Il2CppEyeTexturePoolStatus::Ok;
}

} // namespace ugevr::il2cpp
