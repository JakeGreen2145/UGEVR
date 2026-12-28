#include "Il2CppEyeTexturePool.h"
#include <algorithm>
#include <cmath>

#include "Il2CppBridgeSupport.h"

namespace ugevr::il2cpp {
namespace {

constexpr uint64_t kScaledPoolBudget = 192ull * 1024 * 1024;

uint64_t EstimatePairBytes(const Il2CppEyeTextureDesc& desc) noexcept {
    // Up to RGBA32F color and a 64-bit depth/stencil surface per sample,
    // plus the resolved color surface when multisampling is used.
    const int bytesPerPixel = 24 * desc.antiAliasing + (desc.antiAliasing > 1 ? 16 : 0);
    return 2ull * desc.width * desc.height * bytesPerPixel;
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
            const Il2CppRenderTextureHandle handle{managedObj, slot.target.nativeObjectPtr};
            void* currentNativePtr = nullptr;
            if (rtBridge_->ValidateRenderTexture(handle, &currentNativePtr) == Il2CppRuntimeStatus::Ok &&
                currentNativePtr != nullptr) {
                void* target =
                    (diagnostics_.abiMode == Il2CppRenderTextureAbiMode::Marshalled6000)
                        ? currentNativePtr
                        : static_cast<void*>(managedObj);
                // Never Release() or DestroyImmediate() a RenderTexture while it is still
                // bound as Unity's active render target; clear RenderTexture.active first.
                if (calls_.getActive && calls_.setActive && calls_.getActive() == target) {
                    calls_.setActive(nullptr);
                    ++diagnostics_.clearedActiveTargets;
                }
                (void)rtBridge_->Release(handle);
                if (calls_.destroyImmediate) {
                    calls_.destroyImmediate(target, 0u);
                }
                ++diagnostics_.releasedTargets;
            }
        }
        if (api_) {
            (void)api_->FreeGcHandle(slot.gcHandle);
        }
    }
    slot = {};
}

Il2CppEyeTexturePool::~Il2CppEyeTexturePool() noexcept {
    // Reset frees unleased targets. Entries still in use intentionally retain
    // their strong GC handles when the pool disappears without proof of drain.
    (void)Reset();
}

bool Il2CppEyeTexturePool::HasOutstandingLeases() const noexcept {
    // A quarantined pair exists only until its last consumer retires.
    return active_.leaseCount || diagnostics_.quarantinedPairCount;
}

Il2CppEyeTexturePoolStatus Il2CppEyeTexturePool::AcquireLease(
    uint32_t generation, uint64_t* outLeaseToken) noexcept {
    using Status = Il2CppEyeTexturePoolStatus;
    if (!outLeaseToken) return Status::InvalidArgument;
    *outLeaseToken = 0;
    if (!IsInitialized()) return Status::NotInitialized;
    if (!generation || !HasActivePair() || generation != diagnostics_.generation) return Status::InvalidArgument;
    for (auto& token : active_.leaseTokens) {
        if (token) continue;
        if (!nextLeaseToken_) ++nextLeaseToken_;
        *outLeaseToken = token = nextLeaseToken_++;
        diagnostics_.activeLeaseCount = ++active_.leaseCount;
        return Status::Ok;
    }
    return Status::LeaseCapacityReached;
}

bool Il2CppEyeTexturePool::Pair::Retire(uint64_t token) noexcept {
    if (!leaseCount) return false;
    for (auto& borrowed : leaseTokens) {
        if (borrowed != token) continue;
        borrowed = 0;
        --leaseCount;
        return true;
    }
    return false;
}

Il2CppEyeTexturePoolStatus Il2CppEyeTexturePool::ReleaseLease(uint64_t leaseToken) noexcept {
    using Status = Il2CppEyeTexturePoolStatus;
    if (!IsInitialized()) return Status::NotInitialized;
    if (!leaseToken) return Status::InvalidArgument;
    if (active_.Retire(leaseToken)) {
        diagnostics_.activeLeaseCount = active_.leaseCount;
        return Status::Ok;
    }
    for (auto& pair : quarantine_) {
        if (!pair.Retire(leaseToken)) continue;
        if (!pair.leaseCount) {
            DestroySlot(pair.left);
            DestroySlot(pair.right);
            pair.estimatedBytes = 0;
            --diagnostics_.quarantinedPairCount;
            ++diagnostics_.quarantineRetirements;
        }
        return Status::Ok;
    }
    return Status::InvalidArgument;
}

Il2CppEyeTexturePoolStatus Il2CppEyeTexturePool::ReleasePair() noexcept {
    using Status = Il2CppEyeTexturePoolStatus;
    if (!HasActivePair()) return Status::Ok;
    const bool deferred = active_.leaseCount != 0;
    if (deferred) {
        Pair* freePair = nullptr;
        for (auto& pair : quarantine_) {
            if (!pair.leaseCount) { freePair = &pair; break; }
        }
        if (!freePair) return Status::QuarantineFull;
        *freePair = active_;
        ++diagnostics_.quarantinedPairCount;
        ++diagnostics_.quarantinedTransitions;
    } else {
        DestroySlot(active_.left);
        DestroySlot(active_.right);
    }
    active_ = {};
    activeDesc_ = {};
    diagnostics_.hasActivePair = false;
    diagnostics_.activeLeaseCount = 0;
    return deferred ? Status::DeferredInFlight : Status::Ok;
}

Il2CppEyeTexturePoolStatus Il2CppEyeTexturePool::Reset() noexcept {
    if (!active_.leaseCount) (void)ReleasePair();
    if (HasOutstandingLeases()) return Il2CppEyeTexturePoolStatus::InFlightLeaseActive;
    api_ = nullptr;
    rtBridge_ = nullptr;
    renderTextureClass_ = nullptr;
    diagnostics_ = {};
    calls_ = {};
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
    diagnostics_.abiMode = abiMode;

    calls_.objectNew = runtimeApi.Exports().object_new;
    diagnostics_.hasObjectNewExport = (calls_.objectNew != nullptr);

    diagnostics_.hasGcHandles = HasCapability(runtimeApi.Capabilities(), Il2CppRuntimeCapabilities::GcHandles);

    renderTextureClass_ = runtimeApi.FindUnityClass("RenderTexture");
    diagnostics_.hasRenderTextureClass = (renderTextureClass_ != nullptr);

    auto resolver = runtimeApi.Exports().resolve_icall;
    if (resolver) {
        // Internal_Create([Writable] RenderTexture mono) takes the managed Il2CppObject*
        // on both Unity 2018-2023 and Unity 6000 so Unity can populate m_CachedPtr.
        calls_.internalCreate = ResolveSingle<InternalCreateFn>(resolver, "UnityEngine.RenderTexture::Internal_Create");
        UnityIcalls icalls(resolver, abiMode);
        icalls.Bind(calls_.setWidth, "UnityEngine.RenderTexture::set_width");
        icalls.Bind(calls_.setHeight, "UnityEngine.RenderTexture::set_height");
        if (!icalls.Bind(calls_.setGraphicsFormat, "UnityEngine.RenderTexture::SetColorFormat"))
            icalls.Bind(calls_.setGraphicsFormat, "UnityEngine.RenderTexture::set_graphicsFormat");
        icalls.Bind(calls_.setLegacyFormat, "UnityEngine.RenderTexture::set_format");
        icalls.Bind(calls_.setDepthStencilFormat, "UnityEngine.RenderTexture::set_depthStencilFormat");
        icalls.Bind(calls_.setDepthBits, "UnityEngine.RenderTexture::set_depth");
        icalls.Bind(calls_.setAntiAliasing, "UnityEngine.RenderTexture::set_antiAliasing");
        icalls.Bind(calls_.setSrgbReadWrite, "UnityEngine.RenderTexture::SetSRGBReadWrite");
        icalls.Bind(calls_.getActive, "UnityEngine.RenderTexture::GetActive", "UnityEngine.RenderTexture::get_active");
        icalls.Bind(calls_.setActive, "UnityEngine.RenderTexture::SetActive", "UnityEngine.RenderTexture::set_active");
        icalls.Bind(calls_.destroyImmediate, "UnityEngine.Object::DestroyImmediate");
    }

    diagnostics_.hasInternalCreate = (calls_.internalCreate != nullptr);
    diagnostics_.hasSetWidth = (calls_.setWidth != nullptr);
    diagnostics_.hasSetHeight = (calls_.setHeight != nullptr);
    diagnostics_.hasSetGraphicsFormat = (calls_.setGraphicsFormat != nullptr);
    diagnostics_.hasSetLegacyFormat = (calls_.setLegacyFormat != nullptr);
    diagnostics_.hasSetDepthStencilFormat = (calls_.setDepthStencilFormat != nullptr);
    diagnostics_.hasSetDepthBits = (calls_.setDepthBits != nullptr);
    diagnostics_.hasSetAntiAliasing = (calls_.setAntiAliasing != nullptr);
    diagnostics_.hasSetSrgb = (calls_.setSrgbReadWrite != nullptr);
    diagnostics_.hasDestroyImmediate = (calls_.destroyImmediate != nullptr);

    if (!diagnostics_.hasObjectNewExport || !diagnostics_.hasGcHandles || !diagnostics_.hasRenderTextureClass ||
        !diagnostics_.hasInternalCreate || !diagnostics_.hasSetWidth || !diagnostics_.hasSetHeight ||
        !renderTextureBridge.SupportsLifecycle() || !renderTextureBridge.SupportsNativeTextureExtraction()) {
        // Clear callable pointers while preserving diagnostics_ for callers.
        renderTextureClass_ = nullptr;
        calls_ = {};
        return Il2CppEyeTexturePoolStatus::MissingExport;
    }

    api_ = &runtimeApi;
    rtBridge_ = &renderTextureBridge;
    diagnostics_.initialized = true;
    return Il2CppEyeTexturePoolStatus::Ok;
}

bool Il2CppEyeTexturePool::Supports(const Il2CppEyeTextureDesc& desc) const noexcept {
    constexpr auto unset = Il2CppEyeTextureDesc::kUnspecifiedFormat;
    return (desc.graphicsFormat == unset || calls_.setGraphicsFormat) &&
           (desc.legacyFormat == unset || calls_.setLegacyFormat) &&
           (desc.depthStencilFormat == unset || calls_.setDepthStencilFormat) &&
           (desc.depthBits == 0 || calls_.setDepthBits) &&
           (desc.antiAliasing == 1 || calls_.setAntiAliasing) &&
           (!desc.configureSrgb || calls_.setSrgbReadWrite);
}

Il2CppEyeTexturePoolStatus Il2CppEyeTexturePool::CreateSlot(
    const Il2CppEyeTextureDesc& desc,
    EyeSlot& outSlot) noexcept {
    DestroySlot(outSlot);

    Il2CppObject* obj = calls_.objectNew(renderTextureClass_);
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

    calls_.internalCreate(obj);

    Il2CppRenderTextureHandle rtHandle{obj, nullptr};
    void* nativeObjPtr = nullptr;
    if (rtBridge_->ValidateRenderTexture(rtHandle, &nativeObjPtr) != Il2CppRuntimeStatus::Ok ||
        !nativeObjPtr) {
        DestroySlot(outSlot);
        return Il2CppEyeTexturePoolStatus::CreationFailed;
    }
    rtHandle.nativePtr = outSlot.target.nativeObjectPtr = nativeObjPtr;

    void* callTarget =
        (diagnostics_.abiMode == Il2CppRenderTextureAbiMode::Marshalled6000)
            ? nativeObjPtr
            : static_cast<void*>(obj);

    calls_.setWidth(callTarget, desc.width);
    calls_.setHeight(callTarget, desc.height);

    constexpr auto unset = Il2CppEyeTextureDesc::kUnspecifiedFormat;
    if (desc.graphicsFormat != unset) calls_.setGraphicsFormat(callTarget, desc.graphicsFormat);
    if (desc.legacyFormat != unset) calls_.setLegacyFormat(callTarget, desc.legacyFormat);
    if (desc.depthStencilFormat != unset) calls_.setDepthStencilFormat(callTarget, desc.depthStencilFormat);
    if (desc.depthBits > 0) calls_.setDepthBits(callTarget, desc.depthBits);
    if (calls_.setAntiAliasing) calls_.setAntiAliasing(callTarget, desc.antiAliasing);
    if (desc.configureSrgb) calls_.setSrgbReadWrite(callTarget, desc.srgb ? 1u : 0u);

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
    bool destroyed = false;
    outSlot.target.nativeTexturePtr = gpuTexPtr;
    if (!InspectSlot(desc, outSlot, info, destroyed)) {
        DestroySlot(outSlot);
        return Il2CppEyeTexturePoolStatus::ValidationFailed;
    }
    outSlot.target = {obj, nativeObjPtr, gpuTexPtr, info.nativeDepthBufferPtr,
        info.width, info.height, info.graphicsFormat, info.legacyFormat, info.depthStencilFormat,
        info.hasAntiAliasing ? info.antiAliasing : 1, info.srgb, true};
    return Il2CppEyeTexturePoolStatus::Ok;
}

bool Il2CppEyeTexturePool::InspectSlot(
    const Il2CppEyeTextureDesc& desc, const EyeSlot& slot, Il2CppRenderTextureInfo& info,
    bool& destroyed) const noexcept {
    const auto& expected = slot.target;
    const auto managed = GetSlotManagedTarget(slot);
    // InspectIfCreated validates the wrapper and its native object before reading
    // any GPU pointers. A replacement behind a live wrapper is a new generation.
    if (!managed || (expected.managedObject && managed != expected.managedObject) ||
        rtBridge_->InspectIfCreated({managed, expected.nativeObjectPtr}, &info) != Il2CppRuntimeStatus::Ok ||
        !info.isCreated || !info.nativeTexturePtr || info.nativeTexturePtr != expected.nativeTexturePtr ||
        (expected.isCreated && info.nativeDepthBufferPtr != expected.nativeDepthBufferPtr)) {
        destroyed = true;
        return false;
    }
    constexpr auto unset = Il2CppEyeTextureDesc::kUnspecifiedFormat;
    return (!info.hasWidth || info.width == desc.width) &&
           (!info.hasHeight || info.height == desc.height) &&
           (desc.graphicsFormat == unset || !info.hasGraphicsFormat || info.graphicsFormat == desc.graphicsFormat) &&
           (desc.legacyFormat == unset || !info.hasLegacyFormat || info.legacyFormat == desc.legacyFormat) &&
           (desc.depthStencilFormat == unset || !info.hasDepthStencilFormat || info.depthStencilFormat == desc.depthStencilFormat) &&
           (!info.hasAntiAliasing || info.antiAliasing == desc.antiAliasing) &&
           (!desc.configureSrgb || !info.hasSrgb || info.srgb == desc.srgb);
}

bool Il2CppEyeTexturePool::Current(bool& destroyed) const noexcept {
    Il2CppRenderTextureInfo info{};
    return InspectSlot(activeDesc_, active_.left, info, destroyed) &&
           InspectSlot(activeDesc_, active_.right, info, destroyed);
}

bool Il2CppEyeTexturePool::IsCurrent(uint32_t generation) const noexcept {
    if (!HasActivePair() || generation != diagnostics_.generation) return false;
    // Full descriptor inspection runs on acquisition. At eye boundaries only
    // check custody of the exact color/depth resources, without reallocating.
    auto matches = [&](const EyeSlot& slot) {
        const auto& target = slot.target;
        return GetSlotManagedTarget(slot) == target.managedObject &&
               rtBridge_->MatchesBuffers({target.managedObject, target.nativeObjectPtr},
                                          target.nativeTexturePtr, target.nativeDepthBufferPtr);
    };
    return matches(active_.left) && matches(active_.right);
}

Il2CppEyeTexturePoolStatus Il2CppEyeTexturePool::AcquirePair(
    const Il2CppEyeTextureDesc& desc,
    Il2CppEyeTexturePair* outPair,
    bool scaled) noexcept {
    if (!outPair) {
        return Il2CppEyeTexturePoolStatus::InvalidArgument;
    }
    *outPair = {};

    if (!IsInitialized() || !api_ || !rtBridge_ || !rtBridge_->IsInitialized()) {
        return Il2CppEyeTexturePoolStatus::NotInitialized;
    }
    if (!IsValidDesc(desc)) {
        return Il2CppEyeTexturePoolStatus::InvalidArgument;
    }

    using Status = Il2CppEyeTexturePoolStatus;
    if (!Supports(desc)) return Status::MissingExport;
    const uint64_t scaledBytes = scaled ? EstimatePairBytes(desc) : 0;
    uint64_t quarantinedBytes = 0;
    if (scaled) {
        for (const auto& pair : quarantine_) {
            if (pair.leaseCount) quarantinedBytes += pair.estimatedBytes;
        }
        if (scaledBytes + quarantinedBytes > kScaledPoolBudget) return Status::ScaledBudgetExceeded;
    }
    const bool wasActive = HasActivePair();
    bool destroyed = false;
    if (wasActive && desc == activeDesc_ && Current(destroyed)) {
        if (scaled) active_.estimatedBytes = scaledBytes;
        ++diagnostics_.steadyStateReuses;
    } else {
        if (scaled && active_.leaseCount && scaledBytes + quarantinedBytes + active_.estimatedBytes > kScaledPoolBudget)
            return Status::ScaledBudgetExceeded;
        const auto release = ReleasePair();
        if (release != Status::Ok && release != Status::DeferredInFlight) return release;

        auto& left = active_.left;
        auto& right = active_.right;
        auto status = CreateSlot(desc, left);
        if (status != Status::Ok) {
            ++diagnostics_.failedAllocations;
            return status;
        }
        status = CreateSlot(desc, right);
        if (status == Status::Ok) {
            const auto& a = left.target;
            const auto& b = right.target;
            // Never destroy a shared Unity object twice, even on failed creation.
            if (a.managedObject == b.managedObject || a.nativeObjectPtr == b.nativeObjectPtr) {
                (void)api_->FreeGcHandle(right.gcHandle);
                right = {};
                status = Status::ValidationFailed;
            } else if (a.nativeTexturePtr == b.nativeTexturePtr) {
                status = Status::ValidationFailed;
            }
        }
        if (status != Status::Ok) {
            DestroySlot(right);
            DestroySlot(left);
            ++diagnostics_.failedAllocations;
            ++diagnostics_.rollbacks;
            return status;
        }

        activeDesc_ = desc;
        active_.estimatedBytes = scaledBytes;
        diagnostics_.hasActivePair = true;
        if (++diagnostics_.generation == 0) ++diagnostics_.generation;
        ++diagnostics_.allocations;
        if (wasActive) ++diagnostics_.reallocations;
        if (destroyed) ++diagnostics_.destructionRecoveries;
        outPair->reallocatedThisCall = true;
        outPair->recoveredFromDestruction = destroyed;
        outPair->recoveredFromConfigChange = wasActive && !destroyed;
    }
    outPair->left = active_.left.target;
    outPair->right = active_.right.target;
    outPair->generation = diagnostics_.generation;
    return Status::Ok;
}

} // namespace ugevr::il2cpp
