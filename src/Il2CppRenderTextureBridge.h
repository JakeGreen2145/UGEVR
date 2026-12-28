#pragma once

#include "Il2CppRuntimeApi.h"

#include <cstddef>
#include <cstdint>

namespace ugevr::il2cpp {

enum class Il2CppRenderTextureAbiMode : uint8_t {
    Unknown = 0,
    Direct2018To2023 = 1,
    Marshalled6000 = 2,
};

enum class Il2CppRenderTextureIcallSlot : uint32_t {
    GetWidth = 0,
    GetHeight = 1,
    GetColorFormat = 2,
    GetGraphicsFormat = 3,
    GetLegacyFormat = 4,
    GetDepthStencilFormat = 5,
    GetAntiAliasing = 6,
    GetSrgb = 7,
    Create = 8,
    Release = 9,
    IsCreated = 10,
    GetNativeTexturePtr = 11,
    GetNativeDepthBufferPtr = 12,
    Count = 13,
};

enum class Il2CppRenderTextureIcallSource : uint8_t {
    Missing = 0,
    DirectPrimary = 1,
    DirectAlternate = 2,
    MarshalledPrimary = 3,
    MarshalledAlternate = 4,
};

enum class Il2CppRenderTextureCapabilities : uint32_t {
    None = 0u,
    Width = 1u << 0,
    Height = 1u << 1,
    GraphicsFormat = 1u << 2,
    LegacyFormat = 1u << 3,
    DepthStencilFormat = 1u << 4,
    AntiAliasing = 1u << 5,
    Srgb = 1u << 6,
    Create = 1u << 7,
    Release = 1u << 8,
    IsCreated = 1u << 9,
    NativeTexturePtr = 1u << 10,
    NativeDepthBufferPtr = 1u << 11,
};

inline constexpr uint32_t operator&(Il2CppRenderTextureCapabilities a, Il2CppRenderTextureCapabilities b) noexcept {
    return static_cast<uint32_t>(a) & static_cast<uint32_t>(b);
}

inline constexpr Il2CppRenderTextureCapabilities operator|(Il2CppRenderTextureCapabilities a,
                                                           Il2CppRenderTextureCapabilities b) noexcept {
    return static_cast<Il2CppRenderTextureCapabilities>(static_cast<uint32_t>(a) | static_cast<uint32_t>(b));
}

inline constexpr bool HasCapability(Il2CppRenderTextureCapabilities caps,
                                    Il2CppRenderTextureCapabilities flag) noexcept {
    return (caps & flag) == static_cast<uint32_t>(flag);
}

// Handle identifying a Unity Texture / RenderTexture.
// managedObject is always required (including on Unity 6000 _Injected ABIs) so the bridge
// can SEH-safely validate liveness (m_CachedPtr != nullptr) and UnityEngine.RenderTexture /
// Texture class inheritance before invoking any icall. Optional nativePtr, when non-null,
// must match the validated managedObject's m_CachedPtr.
struct Il2CppRenderTextureHandle {
    Il2CppObject* managedObject = nullptr;
    void* nativePtr = nullptr;

    bool IsEmpty() const noexcept { return managedObject == nullptr && nativePtr == nullptr; }
};

struct Il2CppRenderTextureInfo {
    Il2CppObject* managedObject = nullptr;
    void* nativeObjectPtr = nullptr;
    void* nativeTexturePtr = nullptr;
    void* nativeDepthBufferPtr = nullptr;
    int32_t width = 0;
    int32_t height = 0;
    int32_t graphicsFormat = 0;
    int32_t legacyFormat = 0;
    int32_t depthStencilFormat = 0;
    int32_t antiAliasing = 0;
    bool srgb = false;
    bool isCreated = false;
    bool hasWidth = false;
    bool hasHeight = false;
    bool hasGraphicsFormat = false;
    bool hasLegacyFormat = false;
    bool hasDepthStencilFormat = false;
    bool hasAntiAliasing = false;
    bool hasSrgb = false;
    bool hasIsCreated = false;
    bool hasNativeTexturePtr = false;
    bool hasNativeDepthBufferPtr = false;

    bool HasValidDimensions() const noexcept { return hasWidth && hasHeight && width > 0 && height > 0; }
};

struct Il2CppRenderTextureDiagnostics {
    static constexpr size_t kSlotCount = static_cast<size_t>(Il2CppRenderTextureIcallSlot::Count);

    Il2CppRenderTextureAbiMode abiMode = Il2CppRenderTextureAbiMode::Unknown;
    Il2CppRenderTextureCapabilities capabilities = Il2CppRenderTextureCapabilities::None;
    uint32_t resolvedIcallCount = 0u;
    uint32_t missingIcallCount = static_cast<uint32_t>(kSlotCount);
    Il2CppRenderTextureIcallSource slotSources[kSlotCount]{};
    bool initialized = false;
    bool hasResolveIcallExport = false;
    bool hasRenderTextureClass = false;
    bool hasTextureClass = false;
    bool hasCachedPtrOffset = false;
};

// Native IL2CPP RenderTexture / Texture::GetNativeTexturePtr icall bridge.
// Composes Il2CppRuntimeApi + il2cpp_resolve_icall across Unity 2018-2023 direct
// and Unity 6000 _Injected marshalled ABIs with zero steady-state allocations.
class Il2CppRenderTextureBridge final {
public:
    Il2CppRenderTextureBridge() = default;
    ~Il2CppRenderTextureBridge() = default;
    Il2CppRenderTextureBridge(const Il2CppRenderTextureBridge&) = delete;
    Il2CppRenderTextureBridge& operator=(const Il2CppRenderTextureBridge&) = delete;

    // Initializes against an already-initialized Il2CppRuntimeApi.
    // Auto-detects Unity 2018-2023 direct icalls vs Unity 6000 _Injected marshalled icalls.
    // Fails closed with MissingExport if il2cpp_resolve_icall or all core RenderTexture/Texture
    // icalls are stripped, while retaining Diagnostics() for callers.
    Il2CppRuntimeStatus Initialize(Il2CppRuntimeApi& runtimeApi) noexcept;
    void Reset() noexcept;

    bool IsInitialized() const noexcept { return initialized_; }
    Il2CppRenderTextureAbiMode AbiMode() const noexcept { return diagnostics_.abiMode; }
    Il2CppRenderTextureCapabilities Capabilities() const noexcept { return diagnostics_.capabilities; }
    const Il2CppRenderTextureDiagnostics& Diagnostics() const noexcept { return diagnostics_; }

    bool SupportsDimensions() const noexcept {
        return HasCapability(diagnostics_.capabilities,
                             Il2CppRenderTextureCapabilities::Width | Il2CppRenderTextureCapabilities::Height);
    }
    bool SupportsFormat() const noexcept {
        return HasCapability(diagnostics_.capabilities, Il2CppRenderTextureCapabilities::GraphicsFormat) ||
               HasCapability(diagnostics_.capabilities, Il2CppRenderTextureCapabilities::LegacyFormat);
    }
    bool SupportsLifecycle() const noexcept {
        return HasCapability(diagnostics_.capabilities,
                             Il2CppRenderTextureCapabilities::Create |
                             Il2CppRenderTextureCapabilities::Release |
                             Il2CppRenderTextureCapabilities::IsCreated);
    }
    bool SupportsNativeTextureExtraction() const noexcept {
        return HasCapability(diagnostics_.capabilities, Il2CppRenderTextureCapabilities::NativeTexturePtr);
    }

    Il2CppRuntimeStatus ValidateRenderTexture(
        const Il2CppRenderTextureHandle& handle,
        void** outNativeObjectPtr = nullptr) const noexcept;

    Il2CppRuntimeStatus ValidateTexture(
        const Il2CppRenderTextureHandle& handle,
        void** outNativeObjectPtr = nullptr) const noexcept;

    Il2CppRuntimeStatus GetWidth(const Il2CppRenderTextureHandle& handle, int32_t* outWidth) const noexcept;
    Il2CppRuntimeStatus GetHeight(const Il2CppRenderTextureHandle& handle, int32_t* outHeight) const noexcept;
    Il2CppRuntimeStatus GetDimensions(
        const Il2CppRenderTextureHandle& handle,
        int32_t* outWidth,
        int32_t* outHeight) const noexcept;

    Il2CppRuntimeStatus GetGraphicsFormat(
        const Il2CppRenderTextureHandle& handle,
        int32_t* outGraphicsFormat) const noexcept;
    Il2CppRuntimeStatus GetLegacyFormat(
        const Il2CppRenderTextureHandle& handle,
        int32_t* outLegacyFormat) const noexcept;
    Il2CppRuntimeStatus GetDepthStencilFormat(
        const Il2CppRenderTextureHandle& handle,
        int32_t* outDepthStencilFormat) const noexcept;
    Il2CppRuntimeStatus GetAntiAliasing(
        const Il2CppRenderTextureHandle& handle,
        int32_t* outAntiAliasing) const noexcept;
    Il2CppRuntimeStatus GetSrgb(
        const Il2CppRenderTextureHandle& handle,
        bool* outSrgb) const noexcept;

    Il2CppRuntimeStatus Create(const Il2CppRenderTextureHandle& handle, bool* outCreated) const noexcept;
    Il2CppRuntimeStatus Release(const Il2CppRenderTextureHandle& handle) const noexcept;
    Il2CppRuntimeStatus IsCreated(const Il2CppRenderTextureHandle& handle, bool* outIsCreated) const noexcept;

    // Works on any live UnityEngine.Texture subclass (including RenderTexture and Texture2D).
    Il2CppRuntimeStatus GetNativeTexturePtr(
        const Il2CppRenderTextureHandle& handle,
        void** outNativeTexturePtr) const noexcept;

    // RenderTexture-only native depth buffer pointer (e.g. D3D11/D3D12 depth resource).
    Il2CppRuntimeStatus GetNativeDepthBufferPtr(
        const Il2CppRenderTextureHandle& handle,
        void** outNativeDepthPtr) const noexcept;

    bool MatchesBuffers(const Il2CppRenderTextureHandle& handle, void* color, void* depth) const noexcept;

    // Ensures a RenderTexture is created (calling Create() if IsCreated() is false)
    // and extracts a non-null native GPU texture pointer. Returns NotFound if the
    // texture remains uncreated or produces a null native pointer.
    Il2CppRuntimeStatus EnsureCreatedAndGetNativeTexturePtr(
        const Il2CppRenderTextureHandle& handle,
        void** outNativeTexturePtr,
        bool* outCreatedNow = nullptr) const noexcept;

    // Single-pass zero-allocation inspection of a RenderTexture.
    Il2CppRuntimeStatus Inspect(
        const Il2CppRenderTextureHandle& handle,
        Il2CppRenderTextureInfo* outInfo) const noexcept;

    // Single-pass zero-allocation inspection that checks IsCreated() first and returns early
    // without invoking GetNativeTexturePtr() / GetNativeDepthBufferPtr() (or property getters)
    // when IsCreated() is unavailable or returns false.
    Il2CppRuntimeStatus InspectIfCreated(
        const Il2CppRenderTextureHandle& handle,
        Il2CppRenderTextureInfo* outInfo) const noexcept;

    static const char* SlotName(Il2CppRenderTextureIcallSlot slot) noexcept;

private:
    using GetInt32Fn = int32_t (*)(void*);
    using GetColorFormatFn = int32_t (*)(void*, uint8_t);
    using GetBoolByteFn = uint8_t (*)(void*);
    using VoidCallFn = void (*)(void*);
    using GetPtrFn = void* (*)(void*);

    template<class Result, class Fn>
    Il2CppRuntimeStatus ReadProperty(const Il2CppRenderTextureHandle& handle,
        Il2CppClass* requiredClass, Fn getter, Result* output) const noexcept;

    Il2CppRuntimeStatus ValidateAndResolveTarget(
        const Il2CppRenderTextureHandle& handle,
        Il2CppClass* requiredClass,
        void** outCallTarget,
        void** outNativeObjectPtr) const noexcept;

    Il2CppRuntimeStatus InspectImpl(
        const Il2CppRenderTextureHandle& handle,
        Il2CppRenderTextureInfo* outInfo,
        bool stopIfUncreated) const noexcept;

    void RecordSlot(
        Il2CppRenderTextureIcallSlot slot,
        Il2CppRenderTextureIcallSource source,
        Il2CppRenderTextureCapabilities capability) noexcept;

    Il2CppRuntimeApi* api_ = nullptr;
    Il2CppClass* renderTextureClass_ = nullptr;
    Il2CppClass* textureClass_ = nullptr;
    Il2CppClass* nativeTextureRequiredClass_ = nullptr;
    bool initialized_ = false;
    bool hasAnyGetter_ = false;
    Il2CppRenderTextureDiagnostics diagnostics_{};

    GetInt32Fn getWidth_ = nullptr;
    GetInt32Fn getHeight_ = nullptr;
    GetColorFormatFn getColorFormat_ = nullptr;
    GetInt32Fn getGraphicsFormat_ = nullptr;
    GetInt32Fn getLegacyFormat_ = nullptr;
    GetInt32Fn getDepthStencilFormat_ = nullptr;
    GetInt32Fn getAntiAliasing_ = nullptr;
    GetBoolByteFn getSrgb_ = nullptr;
    GetBoolByteFn create_ = nullptr;
    VoidCallFn release_ = nullptr;
    GetBoolByteFn isCreated_ = nullptr;
    GetPtrFn getNativeTexturePtr_ = nullptr;
    GetPtrFn getNativeDepthBufferPtr_ = nullptr;
};

} // namespace ugevr::il2cpp
