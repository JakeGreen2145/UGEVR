#include "Il2CppEyeTexturePool.h"
#include <algorithm>
#include <cmath>

namespace ugevr::il2cpp {
namespace {

constexpr uint64_t kScaledPoolBudget = 192ull * 1024 * 1024;

uint64_t EstimatePairBytes(const Il2CppEyeTextureDesc& desc) noexcept {
    // Up to RGBA32F color and a 64-bit depth/stencil surface per sample,
    // plus the resolved color surface when multisampling is used.
    const int bytesPerPixel = 24 * desc.antiAliasing + (desc.antiAliasing > 1 ? 16 : 0);
    return 2ull * desc.width * desc.height * bytesPerPixel;
}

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
    case Il2CppEyeTexturePoolStatus::DeferredInFlight: return "DeferredInFlight";
    case Il2CppEyeTexturePoolStatus::InFlightLeaseActive: return "InFlightLeaseActive";
    case Il2CppEyeTexturePoolStatus::QuarantineFull: return "QuarantineFull";
    case Il2CppEyeTexturePoolStatus::LeaseCapacityReached: return "LeaseCapacityReached";
    case Il2CppEyeTexturePoolStatus::ScaledBudgetExceeded: return "ScaledBudgetExceeded";
    default: return "Unknown";
    }
}

bool Il2CppEyeTexturePool::ApplyScale(Il2CppEyeTextureDesc& desc, float scale) noexcept {
    if (!IsValidDesc(desc) || !std::isfinite(scale) || scale < 0.5f || scale > 1.0f) return false;
    const int step = static_cast<int>(std::round(scale * 20.0f));
    desc.width = (std::max)(1, (desc.width * step + 10) / 20);
    desc.height = (std::max)(1, (desc.height * step + 10) / 20);
    return true;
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

Il2CppObject* Il2CppEyeTexturePool::GetSlotManagedTarget(const EyeSlot& slot) const noexcept {
    if (!api_ || slot.gcHandle == 0u) return nullptr;
    Il2CppObject* target = nullptr;
    if (api_->GetGcHandleTarget(slot.gcHandle, &target) != Il2CppRuntimeStatus::Ok) {
        return nullptr;
    }
    return target;
}

void Il2CppEyeTexturePool::DestroySlot(EyeSlot& slot) noexcept {
    if (slot.gcHandle != 0u) {
        Il2CppObject* managedObj = GetSlotManagedTarget(slot);
        if (managedObj && rtBridge_ && rtBridge_->IsInitialized()) {
            const Il2CppRenderTextureHandle handle{managedObj, nullptr};
            void* currentNativePtr = nullptr;
            if (rtBridge_->ValidateRenderTexture(handle, &currentNativePtr) == Il2CppRuntimeStatus::Ok &&
                currentNativePtr != nullptr) {
                void* target =
                    (diagnostics_.abiMode == Il2CppRenderTextureAbiMode::Marshalled6000)
                        ? currentNativePtr
                        : static_cast<void*>(managedObj);
                // Never Release() or DestroyImmediate() a RenderTexture while it is still
                // bound as Unity's active render target; clear RenderTexture.active first.
                if (getActive_ && setActive_ && getActive_() == target) {
                    setActive_(nullptr);
                    ++diagnostics_.clearedActiveTargets;
                }
                (void)rtBridge_->Release(handle);
                if (destroyImmediate_) {
                    destroyImmediate_(target, 0u);
                }
                ++diagnostics_.releasedTargets;
            }
        }
        if (api_) {
            (void)api_->FreeGcHandle(slot.gcHandle);
        }
        slot.gcHandle = 0u;
    }
    slot.nativeObjectPtr = nullptr;
    slot.nativeTexturePtr = nullptr;
    slot.nativeDepthBufferPtr = nullptr;
    slot.lastInfo = {};
    slot.active = false;
}

Il2CppEyeTexturePool::~Il2CppEyeTexturePool() noexcept {
    // Deterministically release all unleased active/quarantined pairs.
    // For any pair that still has active unretired GPU leases at destruction time,
    // intentionally detach (retain) its strong GC handles without calling Release(),
    // DestroyImmediate(), or FreeGcHandle() so Unity GC cannot reclaim the wrappers
    // while unproven GPU work still holds raw texture pointers.
    (void)Reset();
    for (size_t i = 0u; i < kMaxQuarantinedPairs; ++i) {
        if (quarantine_[i].occupied) {
            if (quarantine_[i].leaseCount == 0u) {
                DestroySlot(quarantine_[i].left);
                DestroySlot(quarantine_[i].right);
            } else {
                // Detach strong GC handles so Unity retains custody while GPU work is unproven.
                quarantine_[i].left.gcHandle = 0u;
                quarantine_[i].right.gcHandle = 0u;
            }
            quarantine_[i].occupied = false;
        }
    }
    if (hasActivePair_) {
        if (activeLeaseCount_ == 0u) {
            DestroySlot(left_);
            DestroySlot(right_);
        } else {
            left_.gcHandle = 0u;
            right_.gcHandle = 0u;
        }
        hasActivePair_ = false;
    }
}

bool Il2CppEyeTexturePool::HasOutstandingLeases() const noexcept {
    if (activeLeaseCount_ > 0u) return true;
    if (diagnostics_.quarantinedPairCount == 0u) return false;
    for (size_t i = 0u; i < kMaxQuarantinedPairs; ++i) {
        if (quarantine_[i].occupied && quarantine_[i].leaseCount > 0u) return true;
    }
    return false;
}

bool Il2CppEyeTexturePool::MoveActivePairToQuarantine() noexcept {
    for (size_t i = 0u; i < kMaxQuarantinedPairs; ++i) {
        if (!quarantine_[i].occupied) {
            quarantine_[i].left = left_;
            quarantine_[i].right = right_;
            quarantine_[i].generation = activeGeneration_;
            quarantine_[i].leaseCount = activeLeaseCount_;
            quarantine_[i].estimatedBytes = activeScaledBytes_;
            for (size_t t = 0u; t < kMaxLeasesPerPair; ++t) {
                quarantine_[i].leaseTokens[t] = activeLeaseTokens_[t];
                activeLeaseTokens_[t] = 0ull;
            }
            quarantine_[i].occupied = true;

            left_ = {};
            right_ = {};
            hasActivePair_ = false;
            activeGeneration_ = 0u;
            activeLeaseCount_ = 0u;
            activeDesc_ = {};
            activeScaledBytes_ = 0;
            diagnostics_.hasActivePair = false;
            diagnostics_.activeLeaseCount = 0u;
            ++diagnostics_.quarantinedPairCount;
            ++diagnostics_.quarantinedTransitions;
            return true;
        }
    }
    return false;
}

Il2CppEyeTexturePoolStatus Il2CppEyeTexturePool::AcquireLease(
    uint32_t generation,
    uint64_t* outLeaseToken) noexcept {
    if (!outLeaseToken) return Il2CppEyeTexturePoolStatus::InvalidArgument;
    *outLeaseToken = 0ull;
    if (!initialized_) return Il2CppEyeTexturePoolStatus::NotInitialized;
    if (generation == 0u || !hasActivePair_ || generation != activeGeneration_) {
        return Il2CppEyeTexturePoolStatus::InvalidArgument;
    }

    for (size_t i = 0u; i < kMaxLeasesPerPair; ++i) {
        if (activeLeaseTokens_[i] == 0ull) {
            uint64_t token = nextLeaseToken_++;
            if (token == 0ull) token = nextLeaseToken_++;
            activeLeaseTokens_[i] = token;
            ++activeLeaseCount_;
            diagnostics_.activeLeaseCount = activeLeaseCount_;
            *outLeaseToken = token;
            return Il2CppEyeTexturePoolStatus::Ok;
        }
    }

    return Il2CppEyeTexturePoolStatus::LeaseCapacityReached;
}

Il2CppEyeTexturePoolStatus Il2CppEyeTexturePool::ReleaseLease(uint64_t leaseToken) noexcept {
    if (!initialized_) return Il2CppEyeTexturePoolStatus::NotInitialized;
    if (leaseToken == 0ull) return Il2CppEyeTexturePoolStatus::InvalidArgument;

    if (hasActivePair_ && activeLeaseCount_ > 0u) {
        for (size_t i = 0u; i < kMaxLeasesPerPair; ++i) {
            if (activeLeaseTokens_[i] == leaseToken) {
                activeLeaseTokens_[i] = 0ull;
                --activeLeaseCount_;
                diagnostics_.activeLeaseCount = activeLeaseCount_;
                return Il2CppEyeTexturePoolStatus::Ok;
            }
        }
    }

    if (diagnostics_.quarantinedPairCount == 0u) {
        return Il2CppEyeTexturePoolStatus::InvalidArgument;
    }

    for (size_t q = 0u; q < kMaxQuarantinedPairs; ++q) {
        if (!quarantine_[q].occupied || quarantine_[q].leaseCount == 0u) continue;
        for (size_t i = 0u; i < kMaxLeasesPerPair; ++i) {
            if (quarantine_[q].leaseTokens[i] == leaseToken) {
                quarantine_[q].leaseTokens[i] = 0ull;
                --quarantine_[q].leaseCount;
                if (quarantine_[q].leaseCount == 0u) {
                    DestroySlot(quarantine_[q].left);
                    DestroySlot(quarantine_[q].right);
                    quarantine_[q].generation = 0u;
                    quarantine_[q].occupied = false;
                    if (diagnostics_.quarantinedPairCount > 0u) {
                        --diagnostics_.quarantinedPairCount;
                    }
                    ++diagnostics_.quarantineRetirements;
                }
                return Il2CppEyeTexturePoolStatus::Ok;
            }
        }
    }

    return Il2CppEyeTexturePoolStatus::InvalidArgument;
}

Il2CppEyeTexturePoolStatus Il2CppEyeTexturePool::ReleasePair() noexcept {
    if (!hasActivePair_) {
        return Il2CppEyeTexturePoolStatus::Ok;
    }
    if (activeLeaseCount_ > 0u) {
        if (!MoveActivePairToQuarantine()) {
            return Il2CppEyeTexturePoolStatus::QuarantineFull;
        }
        return Il2CppEyeTexturePoolStatus::DeferredInFlight;
    }
    DestroySlot(left_);
    DestroySlot(right_);
    hasActivePair_ = false;
    activeGeneration_ = 0u;
    activeLeaseCount_ = 0u;
    for (size_t i = 0u; i < kMaxLeasesPerPair; ++i) activeLeaseTokens_[i] = 0ull;
    activeDesc_ = {};
    activeScaledBytes_ = 0;
    diagnostics_.hasActivePair = false;
    diagnostics_.activeLeaseCount = 0u;
    return Il2CppEyeTexturePoolStatus::Ok;
}

Il2CppEyeTexturePoolStatus Il2CppEyeTexturePool::Reset() noexcept {
    // Refuse to tear down resolved bridge/runtime state or prematurely release targets while
    // any active or quarantined pair still has an in-flight GPU consumer lease.
    if (HasOutstandingLeases()) {
        // Still release the active pair immediately if IT has 0 leases while only quarantine holds leases.
        if (hasActivePair_ && activeLeaseCount_ == 0u) {
            (void)ReleasePair();
        }
        return Il2CppEyeTexturePoolStatus::InFlightLeaseActive;
    }

    (void)ReleasePair();
    for (size_t i = 0u; i < kMaxQuarantinedPairs; ++i) {
        if (quarantine_[i].occupied) {
            DestroySlot(quarantine_[i].left);
            DestroySlot(quarantine_[i].right);
            quarantine_[i].generation = 0u;
            quarantine_[i].leaseCount = 0u;
            quarantine_[i].occupied = false;
        }
    }
    api_ = nullptr;
    rtBridge_ = nullptr;
    renderTextureClass_ = nullptr;
    initialized_ = false;
    activeGeneration_ = 0u;
    activeLeaseCount_ = 0u;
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
    getActive_ = nullptr;
    setActive_ = nullptr;
    destroyImmediate_ = nullptr;
    return Il2CppEyeTexturePoolStatus::Ok;
}

Il2CppEyeTexturePoolStatus Il2CppEyeTexturePool::Initialize(
    Il2CppRuntimeApi& runtimeApi,
    Il2CppRenderTextureBridge& renderTextureBridge) noexcept {
    const Il2CppEyeTexturePoolStatus resetStatus = Reset();
    if (resetStatus != Il2CppEyeTexturePoolStatus::Ok) {
        return resetStatus;
    }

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
        getActive_ = ResolveFirst<GetActiveRtFn>(
            resolver,
            marshalled ? "UnityEngine.RenderTexture::GetActive_Injected" : "UnityEngine.RenderTexture::GetActive",
            marshalled ? nullptr : "UnityEngine.RenderTexture::get_active");
        setActive_ = ResolveFirst<SetActiveRtFn>(
            resolver,
            marshalled ? "UnityEngine.RenderTexture::SetActive_Injected" : "UnityEngine.RenderTexture::SetActive",
            marshalled ? nullptr : "UnityEngine.RenderTexture::set_active");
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
        getActive_ = nullptr;
        setActive_ = nullptr;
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
    Il2CppGcHandle gcHandle = 0u;
    if (api_->CreateGcHandle(obj, Il2CppGcHandleKind::Strong, &gcHandle) != Il2CppRuntimeStatus::Ok ||
        gcHandle == 0u) {
        return Il2CppEyeTexturePoolStatus::CreationFailed;
    }
    outSlot.gcHandle = gcHandle;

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
    bool& outDestroyed,
    Il2CppObject*& outManagedObj) noexcept {
    outDestroyed = false;
    outManagedObj = nullptr;
    if (!slot.active || slot.gcHandle == 0u || !slot.nativeObjectPtr) {
        outDestroyed = true;
        return false;
    }

    Il2CppObject* managedObj = GetSlotManagedTarget(slot);
    if (!managedObj) {
        outDestroyed = true;
        return false;
    }

    // Single-pass validation + inspection: passing slot.nativeObjectPtr verifies both
    // m_CachedPtr liveness/equality and RenderTexture subclassing once, checks IsCreated()
    // first (returning early without touching native buffer getters if uncreated), and
    // reads dimensions/formats/native pointers only for live created textures.
    const Il2CppRenderTextureHandle handle{managedObj, slot.nativeObjectPtr};
    Il2CppRenderTextureInfo info{};
    if (rtBridge_->InspectIfCreated(handle, &info) != Il2CppRuntimeStatus::Ok ||
        info.nativeObjectPtr != slot.nativeObjectPtr ||
        !info.hasIsCreated || !info.isCreated) {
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
    outManagedObj = managedObj;
    return true;
}

void Il2CppEyeTexturePool::PopulateTarget(
    const EyeSlot& slot,
    Il2CppObject* managedObj,
    Il2CppEyeTextureTarget& outTarget) noexcept {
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
    Il2CppEyeTexturePair* outPair,
    bool scaled) noexcept {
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

    const uint64_t scaledBytes = scaled ? EstimatePairBytes(desc) : 0;
    uint64_t quarantinedBytes = 0;
    if (scaled) {
        for (const auto& pair : quarantine_) {
            if (pair.occupied) quarantinedBytes += pair.estimatedBytes;
        }
        if (scaledBytes + quarantinedBytes > kScaledPoolBudget) return Il2CppEyeTexturePoolStatus::ScaledBudgetExceeded;
    }

    if (hasActivePair_) {
        if (desc == activeDesc_) {
            bool leftDestroyed = false;
            bool rightDestroyed = false;
            Il2CppObject* leftManaged = nullptr;
            Il2CppObject* rightManaged = nullptr;
            const bool leftOk = RevalidateSteadyStateSlot(desc, left_, leftDestroyed, leftManaged);
            const bool rightOk = RevalidateSteadyStateSlot(desc, right_, rightDestroyed, rightManaged);
            if (leftOk && rightOk) {
                if (scaled) activeScaledBytes_ = scaledBytes;
                ++diagnostics_.steadyStateReuses;
                PopulateTarget(left_, leftManaged, outPair->left);
                PopulateTarget(right_, rightManaged, outPair->right);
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
    if (scaled && activeLeaseCount_ && scaledBytes + quarantinedBytes + activeScaledBytes_ > kScaledPoolBudget)
        return Il2CppEyeTexturePoolStatus::ScaledBudgetExceeded;
    if (wasActive && activeLeaseCount_ > 0u && diagnostics_.quarantinedPairCount >= kMaxQuarantinedPairs) {
        // Fail closed without mutating or releasing the in-flight active pair when quarantine is saturated.
        return Il2CppEyeTexturePoolStatus::QuarantineFull;
    }

    const Il2CppEyeTexturePoolStatus releaseStatus = ReleasePair();
    if (releaseStatus != Il2CppEyeTexturePoolStatus::Ok &&
        releaseStatus != Il2CppEyeTexturePoolStatus::DeferredInFlight) {
        return releaseStatus;
    }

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
    Il2CppObject* leftObj = GetSlotManagedTarget(newLeft);
    Il2CppObject* rightObj = GetSlotManagedTarget(newRight);
    if (!leftObj || !rightObj ||
        leftObj == rightObj ||
        newLeft.nativeObjectPtr == newRight.nativeObjectPtr ||
        newLeft.nativeTexturePtr == newRight.nativeTexturePtr) {
        const bool sameUnderlyingObject = (leftObj == rightObj || newLeft.nativeObjectPtr == newRight.nativeObjectPtr);
        if (sameUnderlyingObject) {
            if (api_ && newRight.gcHandle != 0u) {
                (void)api_->FreeGcHandle(newRight.gcHandle);
            }
            newRight.gcHandle = 0u;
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

    left_ = newLeft;
    right_ = newRight;
    activeDesc_ = desc;
    activeScaledBytes_ = scaledBytes;
    hasActivePair_ = true;
    diagnostics_.hasActivePair = true;
    ++diagnostics_.generation;
    activeGeneration_ = diagnostics_.generation;
    activeLeaseCount_ = 0u;
    for (size_t i = 0u; i < kMaxLeasesPerPair; ++i) activeLeaseTokens_[i] = 0ull;
    diagnostics_.activeLeaseCount = 0u;
    ++diagnostics_.allocations;
    if (wasActive) {
        ++diagnostics_.reallocations;
    }
    if (recoveredFromDestruction) {
        ++diagnostics_.destructionRecoveries;
    }

    PopulateTarget(left_, leftObj, outPair->left);
    PopulateTarget(right_, rightObj, outPair->right);
    outPair->reallocatedThisCall = true;
    outPair->recoveredFromDestruction = recoveredFromDestruction;
    outPair->recoveredFromConfigChange = recoveredFromConfigChange;
    outPair->generation = diagnostics_.generation;
    return Il2CppEyeTexturePoolStatus::Ok;
}

} // namespace ugevr::il2cpp
