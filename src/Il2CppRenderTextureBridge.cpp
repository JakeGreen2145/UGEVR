#include "Il2CppRenderTextureBridge.h"

namespace ugevr::il2cpp {
namespace {

static_assert(sizeof(void*) == 8u, "Il2CppRenderTextureBridge targets Windows x64 IL2CPP.");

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

template <typename FnPtr>
FnPtr ResolvePair(
    void* (*resolver)(const char*),
    const char* primary,
    const char* alternate,
    bool marshalled,
    Il2CppRenderTextureIcallSource* outSource) noexcept {
    if (outSource) *outSource = Il2CppRenderTextureIcallSource::Missing;
    if (!resolver) return nullptr;
    if (primary) {
        if (void* fn = resolver(primary)) {
            if (outSource) {
                *outSource = marshalled
                    ? Il2CppRenderTextureIcallSource::MarshalledPrimary
                    : Il2CppRenderTextureIcallSource::DirectPrimary;
            }
            return reinterpret_cast<FnPtr>(fn);
        }
    }
    if (alternate) {
        if (void* fn = resolver(alternate)) {
            if (outSource) {
                *outSource = marshalled
                    ? Il2CppRenderTextureIcallSource::MarshalledAlternate
                    : Il2CppRenderTextureIcallSource::DirectAlternate;
            }
            return reinterpret_cast<FnPtr>(fn);
        }
    }
    return nullptr;
}

} // namespace

const char* Il2CppRenderTextureBridge::SlotName(Il2CppRenderTextureIcallSlot slot) noexcept {
    switch (slot) {
    case Il2CppRenderTextureIcallSlot::GetWidth: return "RenderTexture.get_width";
    case Il2CppRenderTextureIcallSlot::GetHeight: return "RenderTexture.get_height";
    case Il2CppRenderTextureIcallSlot::GetColorFormat: return "RenderTexture.GetColorFormat";
    case Il2CppRenderTextureIcallSlot::GetGraphicsFormat: return "RenderTexture.get_graphicsFormat";
    case Il2CppRenderTextureIcallSlot::GetLegacyFormat: return "RenderTexture.get_format";
    case Il2CppRenderTextureIcallSlot::GetDepthStencilFormat: return "RenderTexture.get_depthStencilFormat";
    case Il2CppRenderTextureIcallSlot::GetAntiAliasing: return "RenderTexture.get_antiAliasing";
    case Il2CppRenderTextureIcallSlot::GetSrgb: return "RenderTexture.get_sRGB";
    case Il2CppRenderTextureIcallSlot::Create: return "RenderTexture.Create";
    case Il2CppRenderTextureIcallSlot::Release: return "RenderTexture.Release";
    case Il2CppRenderTextureIcallSlot::IsCreated: return "RenderTexture.IsCreated";
    case Il2CppRenderTextureIcallSlot::GetNativeTexturePtr: return "Texture.GetNativeTexturePtr";
    case Il2CppRenderTextureIcallSlot::GetNativeDepthBufferPtr: return "RenderTexture.GetNativeDepthBufferPtr";
    default: return "Unknown";
    }
}

void Il2CppRenderTextureBridge::Reset() noexcept {
    api_ = nullptr;
    renderTextureClass_ = nullptr;
    textureClass_ = nullptr;
    initialized_ = false;
    diagnostics_ = {};
    getWidth_ = nullptr;
    getHeight_ = nullptr;
    getColorFormat_ = nullptr;
    getGraphicsFormat_ = nullptr;
    getLegacyFormat_ = nullptr;
    getDepthStencilFormat_ = nullptr;
    getAntiAliasing_ = nullptr;
    getSrgb_ = nullptr;
    create_ = nullptr;
    release_ = nullptr;
    isCreated_ = nullptr;
    getNativeTexturePtr_ = nullptr;
    getNativeDepthBufferPtr_ = nullptr;
}

void Il2CppRenderTextureBridge::RecordSlot(
    Il2CppRenderTextureIcallSlot slot,
    Il2CppRenderTextureIcallSource source,
    Il2CppRenderTextureCapabilities capability) noexcept {
    const size_t idx = static_cast<size_t>(slot);
    if (idx >= Il2CppRenderTextureDiagnostics::kSlotCount) return;
    diagnostics_.slotSources[idx] = source;
    if (source != Il2CppRenderTextureIcallSource::Missing) {
        ++diagnostics_.resolvedIcallCount;
        if (diagnostics_.missingIcallCount > 0u) {
            --diagnostics_.missingIcallCount;
        }
        diagnostics_.capabilities = diagnostics_.capabilities | capability;
    }
}

Il2CppRuntimeStatus Il2CppRenderTextureBridge::Initialize(Il2CppRuntimeApi& runtimeApi) noexcept {
    Reset();
    if (!runtimeApi.IsInitialized() || !runtimeApi.Module()) {
        return Il2CppRuntimeStatus::NotInitialized;
    }

    auto resolver = reinterpret_cast<ResolveIcallFn>(GetProcAddress(runtimeApi.Module(), "il2cpp_resolve_icall"));
    if (!resolver) {
        return Il2CppRuntimeStatus::MissingExport;
    }
    diagnostics_.hasResolveIcallExport = true;

    api_ = &runtimeApi;
    (void)api_->FindClass("UnityEngine", "RenderTexture", &renderTextureClass_, "UnityEngine.CoreModule", false);
    (void)api_->FindClass("UnityEngine", "Texture", &textureClass_, "UnityEngine.CoreModule", false);
    diagnostics_.hasRenderTextureClass = (renderTextureClass_ != nullptr);
    diagnostics_.hasTextureClass = (textureClass_ != nullptr);

    size_t cachedPtrOffset = 0u;
    diagnostics_.hasCachedPtrOffset =
        (api_->ResolveUnityObjectCachedPtrOffset(&cachedPtrOffset) == Il2CppRuntimeStatus::Ok);

    // Probe direct (Unity 2018-2023) vs marshalled (Unity 6000 _Injected) ABI across all 13 slots.
    // Never mix direct and _Injected icalls in the same bridge instance because their
    // `self` pointer semantics differ (Il2CppObject* vs native RenderTexture*/Texture*).
    static constexpr const char* kDirectProbeNames[] = {
        "UnityEngine.RenderTexture::get_width",
        "UnityEngine.Texture::GetDataWidth",
        "UnityEngine.RenderTexture::get_height",
        "UnityEngine.Texture::GetDataHeight",
        "UnityEngine.RenderTexture::GetColorFormat",
        "UnityEngine.RenderTexture::get_graphicsFormat",
        "UnityEngine.RenderTexture::get_format",
        "UnityEngine.RenderTexture::get_depthStencilFormat",
        "UnityEngine.RenderTexture::get_antiAliasing",
        "UnityEngine.RenderTexture::get_sRGB",
        "UnityEngine.RenderTexture::Create",
        "UnityEngine.RenderTexture::Release",
        "UnityEngine.RenderTexture::IsCreated",
        "UnityEngine.Texture::GetNativeTexturePtr",
        "UnityEngine.RenderTexture::GetNativeTexturePtr",
        "UnityEngine.RenderTexture::GetNativeDepthBufferPtr",
    };
    static constexpr const char* kMarshalledProbeNames[] = {
        "UnityEngine.RenderTexture::get_width_Injected",
        "UnityEngine.Texture::GetDataWidth_Injected",
        "UnityEngine.RenderTexture::get_height_Injected",
        "UnityEngine.Texture::GetDataHeight_Injected",
        "UnityEngine.RenderTexture::GetColorFormat_Injected",
        "UnityEngine.RenderTexture::get_graphicsFormat_Injected",
        "UnityEngine.RenderTexture::get_format_Injected",
        "UnityEngine.RenderTexture::get_depthStencilFormat_Injected",
        "UnityEngine.RenderTexture::get_antiAliasing_Injected",
        "UnityEngine.RenderTexture::get_sRGB_Injected",
        "UnityEngine.RenderTexture::Create_Injected",
        "UnityEngine.RenderTexture::Release_Injected",
        "UnityEngine.RenderTexture::IsCreated_Injected",
        "UnityEngine.Texture::GetNativeTexturePtr_Injected",
        "UnityEngine.RenderTexture::GetNativeTexturePtr_Injected",
        "UnityEngine.RenderTexture::GetNativeDepthBufferPtr_Injected",
    };

    uint32_t directProbeHits = 0u;
    for (const char* name : kDirectProbeNames) {
        if (resolver(name) != nullptr) ++directProbeHits;
    }
    uint32_t marshalledProbeHits = 0u;
    for (const char* name : kMarshalledProbeNames) {
        if (resolver(name) != nullptr) ++marshalledProbeHits;
    }

    if (directProbeHits == 0u && marshalledProbeHits == 0u) {
        diagnostics_.abiMode = Il2CppRenderTextureAbiMode::Unknown;
        api_ = nullptr;
        renderTextureClass_ = nullptr;
        textureClass_ = nullptr;
        return Il2CppRuntimeStatus::MissingExport;
    }

    const bool marshalled = marshalledProbeHits > directProbeHits;
    diagnostics_.abiMode = marshalled
        ? Il2CppRenderTextureAbiMode::Marshalled6000
        : Il2CppRenderTextureAbiMode::Direct2018To2023;

    Il2CppRenderTextureIcallSource src = Il2CppRenderTextureIcallSource::Missing;

    getWidth_ = ResolvePair<GetInt32Fn>(
        resolver,
        marshalled ? "UnityEngine.RenderTexture::get_width_Injected" : "UnityEngine.RenderTexture::get_width",
        marshalled ? "UnityEngine.Texture::GetDataWidth_Injected" : "UnityEngine.Texture::GetDataWidth",
        marshalled, &src);
    RecordSlot(Il2CppRenderTextureIcallSlot::GetWidth, src, Il2CppRenderTextureCapabilities::Width);

    getHeight_ = ResolvePair<GetInt32Fn>(
        resolver,
        marshalled ? "UnityEngine.RenderTexture::get_height_Injected" : "UnityEngine.RenderTexture::get_height",
        marshalled ? "UnityEngine.Texture::GetDataHeight_Injected" : "UnityEngine.Texture::GetDataHeight",
        marshalled, &src);
    RecordSlot(Il2CppRenderTextureIcallSlot::GetHeight, src, Il2CppRenderTextureCapabilities::Height);

    getColorFormat_ = ResolvePair<GetColorFormatFn>(
        resolver,
        marshalled ? "UnityEngine.RenderTexture::GetColorFormat_Injected" : "UnityEngine.RenderTexture::GetColorFormat",
        nullptr, marshalled, &src);
    RecordSlot(Il2CppRenderTextureIcallSlot::GetColorFormat, src, Il2CppRenderTextureCapabilities::GraphicsFormat);

    getGraphicsFormat_ = ResolvePair<GetInt32Fn>(
        resolver,
        marshalled ? "UnityEngine.RenderTexture::get_graphicsFormat_Injected" : "UnityEngine.RenderTexture::get_graphicsFormat",
        nullptr, marshalled, &src);
    RecordSlot(Il2CppRenderTextureIcallSlot::GetGraphicsFormat, src, Il2CppRenderTextureCapabilities::GraphicsFormat);

    getLegacyFormat_ = ResolvePair<GetInt32Fn>(
        resolver,
        marshalled ? "UnityEngine.RenderTexture::get_format_Injected" : "UnityEngine.RenderTexture::get_format",
        nullptr, marshalled, &src);
    RecordSlot(Il2CppRenderTextureIcallSlot::GetLegacyFormat, src, Il2CppRenderTextureCapabilities::LegacyFormat);

    getDepthStencilFormat_ = ResolvePair<GetInt32Fn>(
        resolver,
        marshalled ? "UnityEngine.RenderTexture::get_depthStencilFormat_Injected" : "UnityEngine.RenderTexture::get_depthStencilFormat",
        nullptr, marshalled, &src);
    RecordSlot(Il2CppRenderTextureIcallSlot::GetDepthStencilFormat, src, Il2CppRenderTextureCapabilities::DepthStencilFormat);

    getAntiAliasing_ = ResolvePair<GetInt32Fn>(
        resolver,
        marshalled ? "UnityEngine.RenderTexture::get_antiAliasing_Injected" : "UnityEngine.RenderTexture::get_antiAliasing",
        nullptr, marshalled, &src);
    RecordSlot(Il2CppRenderTextureIcallSlot::GetAntiAliasing, src, Il2CppRenderTextureCapabilities::AntiAliasing);

    getSrgb_ = ResolvePair<GetBoolByteFn>(
        resolver,
        marshalled ? "UnityEngine.RenderTexture::get_sRGB_Injected" : "UnityEngine.RenderTexture::get_sRGB",
        nullptr, marshalled, &src);
    RecordSlot(Il2CppRenderTextureIcallSlot::GetSrgb, src, Il2CppRenderTextureCapabilities::Srgb);

    create_ = ResolvePair<GetBoolByteFn>(
        resolver,
        marshalled ? "UnityEngine.RenderTexture::Create_Injected" : "UnityEngine.RenderTexture::Create",
        nullptr, marshalled, &src);
    RecordSlot(Il2CppRenderTextureIcallSlot::Create, src, Il2CppRenderTextureCapabilities::Create);

    release_ = ResolvePair<VoidCallFn>(
        resolver,
        marshalled ? "UnityEngine.RenderTexture::Release_Injected" : "UnityEngine.RenderTexture::Release",
        nullptr, marshalled, &src);
    RecordSlot(Il2CppRenderTextureIcallSlot::Release, src, Il2CppRenderTextureCapabilities::Release);

    isCreated_ = ResolvePair<GetBoolByteFn>(
        resolver,
        marshalled ? "UnityEngine.RenderTexture::IsCreated_Injected" : "UnityEngine.RenderTexture::IsCreated",
        nullptr, marshalled, &src);
    RecordSlot(Il2CppRenderTextureIcallSlot::IsCreated, src, Il2CppRenderTextureCapabilities::IsCreated);

    getNativeTexturePtr_ = ResolvePair<GetPtrFn>(
        resolver,
        marshalled ? "UnityEngine.Texture::GetNativeTexturePtr_Injected" : "UnityEngine.Texture::GetNativeTexturePtr",
        marshalled ? "UnityEngine.RenderTexture::GetNativeTexturePtr_Injected" : "UnityEngine.RenderTexture::GetNativeTexturePtr",
        marshalled, &src);
    RecordSlot(Il2CppRenderTextureIcallSlot::GetNativeTexturePtr, src, Il2CppRenderTextureCapabilities::NativeTexturePtr);

    getNativeDepthBufferPtr_ = ResolvePair<GetPtrFn>(
        resolver,
        marshalled ? "UnityEngine.RenderTexture::GetNativeDepthBufferPtr_Injected" : "UnityEngine.RenderTexture::GetNativeDepthBufferPtr",
        nullptr, marshalled, &src);
    RecordSlot(Il2CppRenderTextureIcallSlot::GetNativeDepthBufferPtr, src, Il2CppRenderTextureCapabilities::NativeDepthBufferPtr);

    if (diagnostics_.resolvedIcallCount == 0u) {
        api_ = nullptr;
        renderTextureClass_ = nullptr;
        textureClass_ = nullptr;
        return Il2CppRuntimeStatus::MissingExport;
    }

    initialized_ = true;
    diagnostics_.initialized = true;
    return Il2CppRuntimeStatus::Ok;
}

Il2CppRuntimeStatus Il2CppRenderTextureBridge::ValidateAndResolveTarget(
    const Il2CppRenderTextureHandle& handle,
    Il2CppClass* requiredClass,
    void** outCallTarget,
    void** outNativeObjectPtr) const noexcept {
    if (!outCallTarget) return Il2CppRuntimeStatus::InvalidArgument;
    *outCallTarget = nullptr;
    if (outNativeObjectPtr) *outNativeObjectPtr = nullptr;

    if (!initialized_ || !api_) return Il2CppRuntimeStatus::NotInitialized;
    if (handle.IsEmpty()) return Il2CppRuntimeStatus::InvalidArgument;

    if (handle.managedObject != nullptr) {
        void* nativePtr = nullptr;
        const Il2CppRuntimeStatus ptrStatus = api_->TryReadCachedNativePtr(handle.managedObject, &nativePtr);
        if (ptrStatus != Il2CppRuntimeStatus::Ok) {
            return ptrStatus;
        }
        if (handle.nativePtr != nullptr && handle.nativePtr != nativePtr) {
            return Il2CppRuntimeStatus::InvalidArgument;
        }
        // Fail closed when the required UnityEngine.RenderTexture / Texture class could not be resolved.
        if (!requiredClass) {
            return Il2CppRuntimeStatus::NotUnityObject;
        }
        const SubclassCheckResult sub = SafeCheckSubclass(api_->Exports(), handle.managedObject, requiredClass);
        if (sub == SubclassCheckResult::ReadFault) {
            return Il2CppRuntimeStatus::ReadFault;
        }
        if (sub != SubclassCheckResult::Match) {
            return Il2CppRuntimeStatus::NotUnityObject;
        }
        *outCallTarget = (diagnostics_.abiMode == Il2CppRenderTextureAbiMode::Marshalled6000)
            ? nativePtr
            : static_cast<void*>(handle.managedObject);
        if (outNativeObjectPtr) *outNativeObjectPtr = nativePtr;
        return Il2CppRuntimeStatus::Ok;
    }

    // Native-pointer-only handles are valid only in Unity 6000 marshalled mode.
    if (diagnostics_.abiMode != Il2CppRenderTextureAbiMode::Marshalled6000) {
        return Il2CppRuntimeStatus::InvalidArgument;
    }
    *outCallTarget = handle.nativePtr;
    if (outNativeObjectPtr) *outNativeObjectPtr = handle.nativePtr;
    return Il2CppRuntimeStatus::Ok;
}

Il2CppRuntimeStatus Il2CppRenderTextureBridge::ValidateRenderTexture(
    const Il2CppRenderTextureHandle& handle,
    void** outNativeObjectPtr) const noexcept {
    void* target = nullptr;
    return ValidateAndResolveTarget(handle, renderTextureClass_, &target, outNativeObjectPtr);
}

Il2CppRuntimeStatus Il2CppRenderTextureBridge::ValidateTexture(
    const Il2CppRenderTextureHandle& handle,
    void** outNativeObjectPtr) const noexcept {
    void* target = nullptr;
    Il2CppClass* targetClass = textureClass_ ? textureClass_ : renderTextureClass_;
    return ValidateAndResolveTarget(handle, targetClass, &target, outNativeObjectPtr);
}

Il2CppRuntimeStatus Il2CppRenderTextureBridge::GetWidth(
    const Il2CppRenderTextureHandle& handle,
    int32_t* outWidth) const noexcept {
    if (!outWidth) return Il2CppRuntimeStatus::InvalidArgument;
    *outWidth = 0;
    if (!initialized_) return Il2CppRuntimeStatus::NotInitialized;
    if (!getWidth_) return Il2CppRuntimeStatus::MissingExport;

    void* target = nullptr;
    const Il2CppRuntimeStatus s = ValidateAndResolveTarget(handle, renderTextureClass_, &target, nullptr);
    if (s != Il2CppRuntimeStatus::Ok) return s;

    *outWidth = getWidth_(target);
    return Il2CppRuntimeStatus::Ok;
}

Il2CppRuntimeStatus Il2CppRenderTextureBridge::GetHeight(
    const Il2CppRenderTextureHandle& handle,
    int32_t* outHeight) const noexcept {
    if (!outHeight) return Il2CppRuntimeStatus::InvalidArgument;
    *outHeight = 0;
    if (!initialized_) return Il2CppRuntimeStatus::NotInitialized;
    if (!getHeight_) return Il2CppRuntimeStatus::MissingExport;

    void* target = nullptr;
    const Il2CppRuntimeStatus s = ValidateAndResolveTarget(handle, renderTextureClass_, &target, nullptr);
    if (s != Il2CppRuntimeStatus::Ok) return s;

    *outHeight = getHeight_(target);
    return Il2CppRuntimeStatus::Ok;
}

Il2CppRuntimeStatus Il2CppRenderTextureBridge::GetDimensions(
    const Il2CppRenderTextureHandle& handle,
    int32_t* outWidth,
    int32_t* outHeight) const noexcept {
    if (!outWidth || !outHeight) return Il2CppRuntimeStatus::InvalidArgument;
    *outWidth = 0;
    *outHeight = 0;
    if (!initialized_) return Il2CppRuntimeStatus::NotInitialized;
    if (!getWidth_ || !getHeight_) return Il2CppRuntimeStatus::MissingExport;

    void* target = nullptr;
    const Il2CppRuntimeStatus s = ValidateAndResolveTarget(handle, renderTextureClass_, &target, nullptr);
    if (s != Il2CppRuntimeStatus::Ok) return s;

    *outWidth = getWidth_(target);
    *outHeight = getHeight_(target);
    return Il2CppRuntimeStatus::Ok;
}

Il2CppRuntimeStatus Il2CppRenderTextureBridge::GetGraphicsFormat(
    const Il2CppRenderTextureHandle& handle,
    int32_t* outGraphicsFormat) const noexcept {
    if (!outGraphicsFormat) return Il2CppRuntimeStatus::InvalidArgument;
    *outGraphicsFormat = 0;
    if (!initialized_) return Il2CppRuntimeStatus::NotInitialized;
    if (!getColorFormat_ && !getGraphicsFormat_) return Il2CppRuntimeStatus::MissingExport;

    void* target = nullptr;
    const Il2CppRuntimeStatus s = ValidateAndResolveTarget(handle, renderTextureClass_, &target, nullptr);
    if (s != Il2CppRuntimeStatus::Ok) return s;

    *outGraphicsFormat = getColorFormat_ ? getColorFormat_(target, 1u) : getGraphicsFormat_(target);
    return Il2CppRuntimeStatus::Ok;
}

Il2CppRuntimeStatus Il2CppRenderTextureBridge::GetLegacyFormat(
    const Il2CppRenderTextureHandle& handle,
    int32_t* outLegacyFormat) const noexcept {
    if (!outLegacyFormat) return Il2CppRuntimeStatus::InvalidArgument;
    *outLegacyFormat = 0;
    if (!initialized_) return Il2CppRuntimeStatus::NotInitialized;
    if (!getLegacyFormat_) return Il2CppRuntimeStatus::MissingExport;

    void* target = nullptr;
    const Il2CppRuntimeStatus s = ValidateAndResolveTarget(handle, renderTextureClass_, &target, nullptr);
    if (s != Il2CppRuntimeStatus::Ok) return s;

    *outLegacyFormat = getLegacyFormat_(target);
    return Il2CppRuntimeStatus::Ok;
}

Il2CppRuntimeStatus Il2CppRenderTextureBridge::GetDepthStencilFormat(
    const Il2CppRenderTextureHandle& handle,
    int32_t* outDepthStencilFormat) const noexcept {
    if (!outDepthStencilFormat) return Il2CppRuntimeStatus::InvalidArgument;
    *outDepthStencilFormat = 0;
    if (!initialized_) return Il2CppRuntimeStatus::NotInitialized;
    if (!getDepthStencilFormat_) return Il2CppRuntimeStatus::MissingExport;

    void* target = nullptr;
    const Il2CppRuntimeStatus s = ValidateAndResolveTarget(handle, renderTextureClass_, &target, nullptr);
    if (s != Il2CppRuntimeStatus::Ok) return s;

    *outDepthStencilFormat = getDepthStencilFormat_(target);
    return Il2CppRuntimeStatus::Ok;
}

Il2CppRuntimeStatus Il2CppRenderTextureBridge::GetAntiAliasing(
    const Il2CppRenderTextureHandle& handle,
    int32_t* outAntiAliasing) const noexcept {
    if (!outAntiAliasing) return Il2CppRuntimeStatus::InvalidArgument;
    *outAntiAliasing = 0;
    if (!initialized_) return Il2CppRuntimeStatus::NotInitialized;
    if (!getAntiAliasing_) return Il2CppRuntimeStatus::MissingExport;

    void* target = nullptr;
    const Il2CppRuntimeStatus s = ValidateAndResolveTarget(handle, renderTextureClass_, &target, nullptr);
    if (s != Il2CppRuntimeStatus::Ok) return s;

    *outAntiAliasing = getAntiAliasing_(target);
    return Il2CppRuntimeStatus::Ok;
}

Il2CppRuntimeStatus Il2CppRenderTextureBridge::GetSrgb(
    const Il2CppRenderTextureHandle& handle,
    bool* outSrgb) const noexcept {
    if (!outSrgb) return Il2CppRuntimeStatus::InvalidArgument;
    *outSrgb = false;
    if (!initialized_) return Il2CppRuntimeStatus::NotInitialized;
    if (!getSrgb_) return Il2CppRuntimeStatus::MissingExport;

    void* target = nullptr;
    const Il2CppRuntimeStatus s = ValidateAndResolveTarget(handle, renderTextureClass_, &target, nullptr);
    if (s != Il2CppRuntimeStatus::Ok) return s;

    *outSrgb = (getSrgb_(target) != 0u);
    return Il2CppRuntimeStatus::Ok;
}

Il2CppRuntimeStatus Il2CppRenderTextureBridge::Create(
    const Il2CppRenderTextureHandle& handle,
    bool* outCreated) const noexcept {
    if (!outCreated) return Il2CppRuntimeStatus::InvalidArgument;
    *outCreated = false;
    if (!initialized_) return Il2CppRuntimeStatus::NotInitialized;
    if (!create_) return Il2CppRuntimeStatus::MissingExport;

    void* target = nullptr;
    const Il2CppRuntimeStatus s = ValidateAndResolveTarget(handle, renderTextureClass_, &target, nullptr);
    if (s != Il2CppRuntimeStatus::Ok) return s;

    *outCreated = (create_(target) != 0u);
    return Il2CppRuntimeStatus::Ok;
}

Il2CppRuntimeStatus Il2CppRenderTextureBridge::Release(
    const Il2CppRenderTextureHandle& handle) const noexcept {
    if (!initialized_) return Il2CppRuntimeStatus::NotInitialized;
    if (!release_) return Il2CppRuntimeStatus::MissingExport;

    void* target = nullptr;
    const Il2CppRuntimeStatus s = ValidateAndResolveTarget(handle, renderTextureClass_, &target, nullptr);
    if (s != Il2CppRuntimeStatus::Ok) return s;

    release_(target);
    return Il2CppRuntimeStatus::Ok;
}

Il2CppRuntimeStatus Il2CppRenderTextureBridge::IsCreated(
    const Il2CppRenderTextureHandle& handle,
    bool* outIsCreated) const noexcept {
    if (!outIsCreated) return Il2CppRuntimeStatus::InvalidArgument;
    *outIsCreated = false;
    if (!initialized_) return Il2CppRuntimeStatus::NotInitialized;
    if (!isCreated_) return Il2CppRuntimeStatus::MissingExport;

    void* target = nullptr;
    const Il2CppRuntimeStatus s = ValidateAndResolveTarget(handle, renderTextureClass_, &target, nullptr);
    if (s != Il2CppRuntimeStatus::Ok) return s;

    *outIsCreated = (isCreated_(target) != 0u);
    return Il2CppRuntimeStatus::Ok;
}

Il2CppRuntimeStatus Il2CppRenderTextureBridge::GetNativeTexturePtr(
    const Il2CppRenderTextureHandle& handle,
    void** outNativeTexturePtr) const noexcept {
    if (!outNativeTexturePtr) return Il2CppRuntimeStatus::InvalidArgument;
    *outNativeTexturePtr = nullptr;
    if (!initialized_) return Il2CppRuntimeStatus::NotInitialized;
    if (!getNativeTexturePtr_) return Il2CppRuntimeStatus::MissingExport;

    const Il2CppRenderTextureIcallSource nativePtrSource =
        diagnostics_.slotSources[static_cast<size_t>(Il2CppRenderTextureIcallSlot::GetNativeTexturePtr)];
    const bool isRenderTextureOnlyIcall =
        nativePtrSource == Il2CppRenderTextureIcallSource::DirectAlternate ||
        nativePtrSource == Il2CppRenderTextureIcallSource::MarshalledAlternate;
    Il2CppClass* requiredClass = isRenderTextureOnlyIcall
        ? renderTextureClass_
        : (textureClass_ ? textureClass_ : renderTextureClass_);
    void* target = nullptr;
    const Il2CppRuntimeStatus s = ValidateAndResolveTarget(handle, requiredClass, &target, nullptr);
    if (s != Il2CppRuntimeStatus::Ok) return s;

    *outNativeTexturePtr = getNativeTexturePtr_(target);
    return Il2CppRuntimeStatus::Ok;
}

Il2CppRuntimeStatus Il2CppRenderTextureBridge::GetNativeDepthBufferPtr(
    const Il2CppRenderTextureHandle& handle,
    void** outNativeDepthPtr) const noexcept {
    if (!outNativeDepthPtr) return Il2CppRuntimeStatus::InvalidArgument;
    *outNativeDepthPtr = nullptr;
    if (!initialized_) return Il2CppRuntimeStatus::NotInitialized;
    if (!getNativeDepthBufferPtr_) return Il2CppRuntimeStatus::MissingExport;

    void* target = nullptr;
    const Il2CppRuntimeStatus s = ValidateAndResolveTarget(handle, renderTextureClass_, &target, nullptr);
    if (s != Il2CppRuntimeStatus::Ok) return s;

    *outNativeDepthPtr = getNativeDepthBufferPtr_(target);
    return Il2CppRuntimeStatus::Ok;
}

Il2CppRuntimeStatus Il2CppRenderTextureBridge::EnsureCreatedAndGetNativeTexturePtr(
    const Il2CppRenderTextureHandle& handle,
    void** outNativeTexturePtr,
    bool* outCreatedNow) const noexcept {
    if (!outNativeTexturePtr) return Il2CppRuntimeStatus::InvalidArgument;
    *outNativeTexturePtr = nullptr;
    if (outCreatedNow) *outCreatedNow = false;

    if (!initialized_) return Il2CppRuntimeStatus::NotInitialized;
    if (!isCreated_ || !create_ || !getNativeTexturePtr_) {
        return Il2CppRuntimeStatus::MissingExport;
    }

    void* target = nullptr;
    const Il2CppRuntimeStatus s = ValidateAndResolveTarget(handle, renderTextureClass_, &target, nullptr);
    if (s != Il2CppRuntimeStatus::Ok) return s;

    if (isCreated_(target) == 0u) {
        if (create_(target) == 0u) {
            return Il2CppRuntimeStatus::NotFound;
        }
        if (outCreatedNow) *outCreatedNow = true;
    }

    void* gpuPtr = getNativeTexturePtr_(target);
    if (!gpuPtr) {
        return Il2CppRuntimeStatus::NotFound;
    }
    *outNativeTexturePtr = gpuPtr;
    return Il2CppRuntimeStatus::Ok;
}

Il2CppRuntimeStatus Il2CppRenderTextureBridge::Inspect(
    const Il2CppRenderTextureHandle& handle,
    Il2CppRenderTextureInfo* outInfo) const noexcept {
    if (!outInfo) return Il2CppRuntimeStatus::InvalidArgument;
    *outInfo = {};
    if (!initialized_) return Il2CppRuntimeStatus::NotInitialized;

    const bool hasAnyGetter =
        getWidth_ != nullptr || getHeight_ != nullptr ||
        getColorFormat_ != nullptr || getGraphicsFormat_ != nullptr ||
        getLegacyFormat_ != nullptr || getDepthStencilFormat_ != nullptr ||
        getAntiAliasing_ != nullptr || getSrgb_ != nullptr ||
        isCreated_ != nullptr || getNativeTexturePtr_ != nullptr ||
        getNativeDepthBufferPtr_ != nullptr;
    if (!hasAnyGetter) return Il2CppRuntimeStatus::MissingExport;

    void* target = nullptr;
    void* nativeObjPtr = nullptr;
    const Il2CppRuntimeStatus s = ValidateAndResolveTarget(handle, renderTextureClass_, &target, &nativeObjPtr);
    if (s != Il2CppRuntimeStatus::Ok) return s;

    outInfo->managedObject = handle.managedObject;
    outInfo->nativeObjectPtr = nativeObjPtr;

    if (getWidth_) {
        outInfo->width = getWidth_(target);
        outInfo->hasWidth = true;
    }
    if (getHeight_) {
        outInfo->height = getHeight_(target);
        outInfo->hasHeight = true;
    }
    if (getColorFormat_) {
        outInfo->graphicsFormat = getColorFormat_(target, 1u);
        outInfo->hasGraphicsFormat = true;
    } else if (getGraphicsFormat_) {
        outInfo->graphicsFormat = getGraphicsFormat_(target);
        outInfo->hasGraphicsFormat = true;
    }
    if (getLegacyFormat_) {
        outInfo->legacyFormat = getLegacyFormat_(target);
        outInfo->hasLegacyFormat = true;
    }
    if (getDepthStencilFormat_) {
        outInfo->depthStencilFormat = getDepthStencilFormat_(target);
        outInfo->hasDepthStencilFormat = true;
    }
    if (getAntiAliasing_) {
        outInfo->antiAliasing = getAntiAliasing_(target);
        outInfo->hasAntiAliasing = true;
    }
    if (getSrgb_) {
        outInfo->srgb = (getSrgb_(target) != 0u);
        outInfo->hasSrgb = true;
    }
    if (isCreated_) {
        outInfo->isCreated = (isCreated_(target) != 0u);
        outInfo->hasIsCreated = true;
    }
    if (getNativeTexturePtr_) {
        outInfo->nativeTexturePtr = getNativeTexturePtr_(target);
        outInfo->hasNativeTexturePtr = true;
    }
    if (getNativeDepthBufferPtr_) {
        outInfo->nativeDepthBufferPtr = getNativeDepthBufferPtr_(target);
        outInfo->hasNativeDepthBufferPtr = true;
    }

    return Il2CppRuntimeStatus::Ok;
}

} // namespace ugevr::il2cpp
