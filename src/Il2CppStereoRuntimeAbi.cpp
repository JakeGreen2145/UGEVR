#ifndef UGEVR_IL2CPP_STEREO_ABI_EXPORTS
#define UGEVR_IL2CPP_STEREO_ABI_EXPORTS
#endif
#include "Il2CppStereoRuntimeAbi.h"

#include "Il2CppSrpDiscovery.h"
#include "Il2CppStereoRuntimeHost.h"

#include <atomic>
#include <cstring>
#include <new>

namespace {

using namespace ugevr::il2cpp;

struct AbiRuntimeState {
    // Declared in dependency order so destruction tears down host -> srpDiscovery -> icallBridge -> runtimeApi.
    Il2CppRuntimeApi runtimeApi{};
    ugevr::Il2CppIcallBridge icallBridge{};
    Il2CppSrpDiscovery srpDiscovery{};
    Il2CppStereoRuntimeHost host{};
    Il2CppMarshalObjectFn userMarshalFn = nullptr;
    void* userMarshalCtx = nullptr;
    Il2CppUnmarshallObjectFn userUnmarshallFn = nullptr;
    uint32_t ownerThreadId = 0u;
    bool hasSrpDiscovery = false;
};

// Pure aggregate zero-static-constructor synchronization and state pointer.
// No DllMain, no global C++ constructors/destructors, no global hooks.
SRWLOCK g_stateLock = SRWLOCK_INIT;
std::atomic<uint32_t> g_lockHolderTid{0u};
static_assert(std::atomic<uint32_t>::is_always_lock_free, "g_lockHolderTid must be lock-free");
AbiRuntimeState* g_state = nullptr;

class SrwExclusiveGuard final {
public:
    explicit SrwExclusiveGuard(SRWLOCK& lock) noexcept
        : lock_(lock), tid_(GetCurrentThreadId()) {
        // Same-thread reentrancy check needs only relaxed load: if this thread holds the lock,
        // its own store happened earlier in program order; no other thread can store tid_.
        if (g_lockHolderTid.load(std::memory_order_relaxed) == tid_) {
            reentrant_ = true;
            return;
        }
        AcquireSRWLockExclusive(&lock_);
        g_lockHolderTid.store(tid_, std::memory_order_relaxed);
        acquired_ = true;
    }
    ~SrwExclusiveGuard() noexcept {
        if (acquired_) {
            g_lockHolderTid.store(0u, std::memory_order_relaxed);
            ReleaseSRWLockExclusive(&lock_);
        }
    }
    bool IsReentrant() const noexcept { return reentrant_; }
    uint32_t CallerThreadId() const noexcept { return tid_; }
    SrwExclusiveGuard(const SrwExclusiveGuard&) = delete;
    SrwExclusiveGuard& operator=(const SrwExclusiveGuard&) = delete;

private:
    SRWLOCK& lock_;
    uint32_t tid_ = 0u;
    bool acquired_ = false;
    bool reentrant_ = false;
};

class SrwSharedGuard final {
public:
    explicit SrwSharedGuard(SRWLOCK& lock) noexcept
        : lock_(lock), tid_(GetCurrentThreadId()) {
        if (g_lockHolderTid.load(std::memory_order_relaxed) == tid_) {
            reentrant_ = true;
            return;
        }
        AcquireSRWLockShared(&lock_);
        acquired_ = true;
    }
    ~SrwSharedGuard() noexcept {
        if (acquired_) {
            ReleaseSRWLockShared(&lock_);
        }
    }
    bool IsReentrant() const noexcept { return reentrant_; }
    SrwSharedGuard(const SrwSharedGuard&) = delete;
    SrwSharedGuard& operator=(const SrwSharedGuard&) = delete;

private:
    SRWLOCK& lock_;
    uint32_t tid_ = 0u;
    bool acquired_ = false;
    bool reentrant_ = false;
};

void* __cdecl TrampolineUnmarshall(void* managedObj, void* user) {
    auto* state = static_cast<AbiRuntimeState*>(user);
    if (!state || !managedObj) return nullptr;
    if (state->userUnmarshallFn) {
        return state->userUnmarshallFn(managedObj, state->userMarshalCtx);
    }
    void* nativePtr = nullptr;
    if (state->runtimeApi.TryReadCachedNativePtr(
            static_cast<Il2CppObject*>(managedObj), &nativePtr) != Il2CppRuntimeStatus::Ok) {
        return nullptr;
    }
    return nativePtr;
}

void* __cdecl TrampolineMarshalBridge(void* nativeObj, void* user) {
    auto* state = static_cast<AbiRuntimeState*>(user);
    if (!state || !state->userMarshalFn || !nativeObj) return nullptr;
    return state->userMarshalFn(nativeObj, state->userMarshalCtx);
}

Il2CppObject* TrampolineMarshalSrp(void* nativeObj, void* user) {
    auto* state = static_cast<AbiRuntimeState*>(user);
    if (!state || !state->userMarshalFn || !nativeObj) return nullptr;
    return static_cast<Il2CppObject*>(state->userMarshalFn(nativeObj, state->userMarshalCtx));
}

template <typename T>
UgevrIl2CppAbiStatus ValidateHeader(const T* ptr) noexcept {
    if (!ptr) return UgevrIl2CppAbi_InvalidArgument;
    if (ptr->abiVersion != UGEVR_IL2CPP_STEREO_ABI_VERSION) return UgevrIl2CppAbi_AbiVersionMismatch;
    if (ptr->structSize != sizeof(T)) return UgevrIl2CppAbi_StructSizeMismatch;
    return UgevrIl2CppAbi_Ok;
}

template <typename T>
void ClearOutputKeepingHeader(T* ptr) noexcept {
    const uint32_t sz = ptr->structSize;
    const uint32_t ver = ptr->abiVersion;
    std::memset(ptr, 0, sizeof(T));
    ptr->structSize = sz;
    ptr->abiVersion = ver;
}

UgevrIl2CppAbiStatus MapHostStatus(Il2CppStereoHostStatus st) noexcept {
    switch (st) {
    case Il2CppStereoHostStatus::Ok: return UgevrIl2CppAbi_Ok;
    case Il2CppStereoHostStatus::NotInitialized: return UgevrIl2CppAbi_NotInitialized;
    case Il2CppStereoHostStatus::ShuttingDown: return UgevrIl2CppAbi_ShuttingDown;
    case Il2CppStereoHostStatus::InvalidArgument: return UgevrIl2CppAbi_InvalidArgument;
    case Il2CppStereoHostStatus::InvalidValue: return UgevrIl2CppAbi_InvalidValue;
    case Il2CppStereoHostStatus::MissingCapabilities: return UgevrIl2CppAbi_MissingCapabilities;
    case Il2CppStereoHostStatus::PoolError: return UgevrIl2CppAbi_PoolError;
    case Il2CppStereoHostStatus::QuarantineFull: return UgevrIl2CppAbi_QuarantineFull;
    case Il2CppStereoHostStatus::LeaseCapacityReached: return UgevrIl2CppAbi_LeaseCapacityReached;
    case Il2CppStereoHostStatus::InFlightLeaseActive: return UgevrIl2CppAbi_InFlightLeaseActive;
    case Il2CppStereoHostStatus::NoPrimaryCamera: return UgevrIl2CppAbi_NoPrimaryCamera;
    case Il2CppStereoHostStatus::DestroyedObject: return UgevrIl2CppAbi_DestroyedObject;
    case Il2CppStereoHostStatus::ReadFault: return UgevrIl2CppAbi_ReadFault;
    case Il2CppStereoHostStatus::RenderFailed: return UgevrIl2CppAbi_RenderFailed;
    case Il2CppStereoHostStatus::RollbackFailed: return UgevrIl2CppAbi_RollbackFailed;
    default: return UgevrIl2CppAbi_InternalError;
    }
}

UgevrIl2CppAbiStatus MapBridgeStatus(Il2CppStatus st) noexcept {
    switch (st) {
    case Il2CppOk: return UgevrIl2CppAbi_Ok;
    case Il2CppNotBound: return UgevrIl2CppAbi_NotInitialized;
    case Il2CppWrongThread: return UgevrIl2CppAbi_WrongThread;
    case Il2CppInvalidArgument: return UgevrIl2CppAbi_InvalidArgument;
    case Il2CppInvalidValue: return UgevrIl2CppAbi_InvalidValue;
    case Il2CppDestroyedObject: return UgevrIl2CppAbi_DestroyedObject;
    default: return UgevrIl2CppAbi_MissingCapabilities;
    }
}

UgevrIl2CppAbiStatus MapSrpStatus(Il2CppSrpDiscoveryStatus st) noexcept {
    switch (st) {
    case Il2CppSrpDiscoveryStatus::Ok: return UgevrIl2CppAbi_Ok;
    case Il2CppSrpDiscoveryStatus::NotInitialized: return UgevrIl2CppAbi_NotInitialized;
    case Il2CppSrpDiscoveryStatus::InvalidArgument: return UgevrIl2CppAbi_InvalidArgument;
    case Il2CppSrpDiscoveryStatus::MissingExport: return UgevrIl2CppAbi_MissingCapabilities;
    case Il2CppSrpDiscoveryStatus::DestroyedAsset: return UgevrIl2CppAbi_DestroyedObject;
    case Il2CppSrpDiscoveryStatus::ReadFault: return UgevrIl2CppAbi_ReadFault;
    case Il2CppSrpDiscoveryStatus::InvalidObjectType: return UgevrIl2CppAbi_InvalidValue;
    case Il2CppSrpDiscoveryStatus::UnmarshalledNativeAsset: return UgevrIl2CppAbi_MissingCapabilities;
    default: return UgevrIl2CppAbi_InternalError;
    }
}

void CopyFixed64(char (&dst)[64], const char* src) noexcept {
    dst[0] = '\0';
    if (!src) return;
    size_t i = 0u;
    while (i < 63u && src[i] != '\0') {
        dst[i] = src[i];
        ++i;
    }
    dst[i] = '\0';
}

void CopyFixed128(char (&dst)[128], const char* src) noexcept {
    dst[0] = '\0';
    if (!src) return;
    size_t i = 0u;
    while (i < 127u && src[i] != '\0') {
        dst[i] = src[i];
        ++i;
    }
    dst[i] = '\0';
}

} // namespace

UGEVR_IL2CPP_STEREO_API uint32_t __cdecl UgevrIl2Cpp_GetAbiVersion() noexcept {
    return UGEVR_IL2CPP_STEREO_ABI_VERSION;
}

UGEVR_IL2CPP_STEREO_API int32_t __cdecl UgevrIl2Cpp_Initialize(
    const UgevrIl2CppInitParams* params) noexcept {
    try {
        const UgevrIl2CppAbiStatus hdrSt = ValidateHeader(params);
        if (hdrSt != UgevrIl2CppAbi_Ok) return hdrSt;
        if (!params->gameAssemblyModule) return UgevrIl2CppAbi_InvalidArgument;

        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppAbi_Busy;
        if (g_state != nullptr) {
            if (g_state->host.HasOutstandingLeases()) {
                return UgevrIl2CppAbi_InFlightLeaseActive;
            }
            return UgevrIl2CppAbi_AlreadyInitialized;
        }

        auto* state = new (std::nothrow) AbiRuntimeState();
        if (!state) return UgevrIl2CppAbi_OutOfMemory;

        state->ownerThreadId = guard.CallerThreadId();
        state->userMarshalFn = params->marshalObject;
        state->userMarshalCtx = params->marshalUser;
        state->userUnmarshallFn = params->unmarshallObject;

        const Il2CppRuntimeStatus rtSt =
            state->runtimeApi.Initialize(static_cast<HMODULE>(params->gameAssemblyModule));
        if (rtSt != Il2CppRuntimeStatus::Ok) {
            delete state;
            return (rtSt == Il2CppRuntimeStatus::MissingExport)
                ? UgevrIl2CppAbi_MissingCapabilities
                : UgevrIl2CppAbi_InvalidArgument;
        }

        const Il2CppStatus bridgeSt = state->icallBridge.BindFromModule(
            params->gameAssemblyModule,
            params->unityVersionOverride,
            params->fallbacks,
            &TrampolineUnmarshall,
            params->marshalObject ? &TrampolineMarshalBridge : nullptr,
            state);
        if (bridgeSt != Il2CppOk) {
            state->runtimeApi.Reset();
            delete state;
            return MapBridgeStatus(bridgeSt);
        }

        const size_t arrayOffset = (params->cameraArrayDataOffset != 0ull)
            ? static_cast<size_t>(params->cameraArrayDataOffset)
            : Il2CppCameraDiscovery::kDefaultArrayDataOffset;

        const Il2CppStereoHostStatus hostSt =
            state->host.Initialize(state->runtimeApi, state->icallBridge, arrayOffset);
        if (hostSt != Il2CppStereoHostStatus::Ok) {
            (void)state->icallBridge.Drain();
            state->runtimeApi.Reset();
            delete state;
            return MapHostStatus(hostSt);
        }

        // Best-effort SRP discovery initialization (a build with stripped SRP getters can still render stereo).
        const Il2CppSrpDiscoveryStatus srpSt = state->srpDiscovery.Initialize(
            state->runtimeApi,
            params->marshalObject ? &TrampolineMarshalSrp : nullptr,
            state);
        state->hasSrpDiscovery = (srpSt == Il2CppSrpDiscoveryStatus::Ok);

        g_state = state;
        return UgevrIl2CppAbi_Ok;
    } catch (...) {
        return UgevrIl2CppAbi_InternalError;
    }
}

UGEVR_IL2CPP_STEREO_API int32_t __cdecl UgevrIl2Cpp_PollSrp(
    UgevrIl2CppSrpInfoC* outInfo) noexcept {
    try {
        const UgevrIl2CppAbiStatus hdrSt = ValidateHeader(outInfo);
        if (hdrSt != UgevrIl2CppAbi_Ok) return hdrSt;
        ClearOutputKeepingHeader(outInfo);

        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppAbi_Busy;
        if (!g_state) return UgevrIl2CppAbi_NotInitialized;
        if (guard.CallerThreadId() != g_state->ownerThreadId) return UgevrIl2CppAbi_WrongThread;
        if (!g_state->hasSrpDiscovery) return UgevrIl2CppAbi_MissingCapabilities;

        Il2CppSrpInfo info;
        const Il2CppSrpDiscoveryStatus st = g_state->srpDiscovery.Poll(&info);
        outInfo->discoveryStatus = static_cast<int32_t>(st);
        outInfo->kind = static_cast<uint32_t>(info.kind);
        outInfo->source = static_cast<uint32_t>(info.source);
        outInfo->pipelineGeneration = info.pipelineGeneration;
        outInfo->changed = info.changed ? 1u : 0u;
        outInfo->isLightweightLegacyUrp = info.isLightweightLegacyUrp ? 1u : 0u;
        outInfo->isCustomSubclassOfStandardSrp = info.isCustomSubclassOfStandardSrp ? 1u : 0u;
        outInfo->pipelineAssetObject = info.pipelineAssetObject;
        outInfo->pipelineAssetNativePtr = info.pipelineAssetNativePtr;
        outInfo->pipelineInstanceObject = info.pipelineInstanceObject;
        if (info.classNamespace[0] != '\0') CopyFixed128(outInfo->classNamespace, info.classNamespace);
        if (info.className[0] != '\0') CopyFixed128(outInfo->className, info.className);
        return MapSrpStatus(st);
    } catch (...) {
        return UgevrIl2CppAbi_InternalError;
    }
}

UGEVR_IL2CPP_STEREO_API int32_t __cdecl UgevrIl2Cpp_RenderStereoFrame(
    const UgevrIl2CppFrameDescC* frameDesc,
    UgevrIl2CppSubmissionC* outSubmission) noexcept {
    try {
        const UgevrIl2CppAbiStatus descHdr = ValidateHeader(frameDesc);
        if (descHdr != UgevrIl2CppAbi_Ok) return descHdr;
        const UgevrIl2CppAbiStatus outHdr = ValidateHeader(outSubmission);
        if (outHdr != UgevrIl2CppAbi_Ok) return outHdr;
        ClearOutputKeepingHeader(outSubmission);

        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppAbi_Busy;
        if (!g_state) return UgevrIl2CppAbi_NotInitialized;
        if (guard.CallerThreadId() != g_state->ownerThreadId) return UgevrIl2CppAbi_WrongThread;

        Il2CppStereoHostFrameDesc desc{};
        desc.eyeTextureDesc.width = frameDesc->width;
        desc.eyeTextureDesc.height = frameDesc->height;
        desc.eyeTextureDesc.graphicsFormat = frameDesc->graphicsFormat;
        desc.eyeTextureDesc.legacyFormat = frameDesc->legacyFormat;
        desc.eyeTextureDesc.depthStencilFormat = frameDesc->depthStencilFormat;
        desc.eyeTextureDesc.depthBits = frameDesc->depthBits;
        desc.eyeTextureDesc.antiAliasing = frameDesc->antiAliasing;
        desc.eyeTextureDesc.configureSrgb = (frameDesc->configureSrgb != 0u);
        desc.eyeTextureDesc.srgb = (frameDesc->srgb != 0u);
        desc.leftWorldToCameraMatrix = frameDesc->leftWorldToCameraMatrix;
        desc.leftProjectionMatrix = frameDesc->leftProjectionMatrix;
        desc.rightWorldToCameraMatrix = frameDesc->rightWorldToCameraMatrix;
        desc.rightProjectionMatrix = frameDesc->rightProjectionMatrix;
        desc.viewMatrixRestoreMode = static_cast<Il2CppMatrixRestoreMode>(frameDesc->viewMatrixRestoreMode);
        desc.projectionMatrixRestoreMode = static_cast<Il2CppMatrixRestoreMode>(frameDesc->projectionMatrixRestoreMode);
        desc.overrideCamera = static_cast<Il2CppObject*>(frameDesc->overrideCamera);
        desc.lookupRigRoot = (frameDesc->lookupRigRoot != 0u);
        desc.rigRootName = frameDesc->rigRootName;
        desc.rigRootCaseInsensitive = (frameDesc->rigRootCaseInsensitive != 0u);
        desc.maxRigRootAscent = frameDesc->maxRigRootAscent;
        desc.forceRediscover = (frameDesc->forceRediscover != 0u);

        Il2CppStereoSubmission sub;
        const Il2CppStereoHostStatus hostSt = g_state->host.RenderStereoFrame(desc, &sub);

        outSubmission->hostStatus = static_cast<int32_t>(sub.status);
        outSubmission->poolStatus = static_cast<int32_t>(sub.poolStatus);
        outSubmission->coordinatorStatus = static_cast<int32_t>(sub.coordinatorReport.status);
        outSubmission->textureGeneration = sub.textureGeneration;
        outSubmission->leaseToken = sub.leaseToken;
        outSubmission->hasValidLease = sub.hasValidLease ? 1u : 0u;
        outSubmission->leaseRetained = sub.leaseRetained ? 1u : 0u;
        outSubmission->reallocatedTextures = sub.reallocatedTextures ? 1u : 0u;
        outSubmission->leftEyeRenderAttempted = sub.coordinatorReport.leftEye.renderAttempted ? 1u : 0u;
        outSubmission->leftEyeRendered = sub.coordinatorReport.leftEye.rendered ? 1u : 0u;
        outSubmission->rightEyeRenderAttempted = sub.coordinatorReport.rightEye.renderAttempted ? 1u : 0u;
        outSubmission->rightEyeRendered = sub.coordinatorReport.rightEye.rendered ? 1u : 0u;
        outSubmission->restoredCleanly = sub.coordinatorReport.restoredCleanly ? 1u : 0u;
        outSubmission->cameraDestroyedMidFrame = sub.coordinatorReport.cameraDestroyedMidFrame ? 1u : 0u;
        outSubmission->hasRigRoot = sub.coordinatorReport.hasRigRoot ? 1u : 0u;
        outSubmission->hasRigRootPose = sub.coordinatorReport.hasRigRootPose ? 1u : 0u;
        outSubmission->srgb = sub.srgb ? 1u : 0u;
        outSubmission->width = sub.width;
        outSubmission->height = sub.height;
        outSubmission->graphicsFormat = sub.graphicsFormat;
        outSubmission->antiAliasing = sub.antiAliasing;
        outSubmission->leftNativeTexturePtr = sub.leftNativeTexturePtr;
        outSubmission->rightNativeTexturePtr = sub.rightNativeTexturePtr;
        outSubmission->leftNativeDepthBufferPtr = sub.leftNativeDepthBufferPtr;
        outSubmission->rightNativeDepthBufferPtr = sub.rightNativeDepthBufferPtr;
        outSubmission->cameraObject = sub.coordinatorReport.cameraObject;
        outSubmission->nearClip = sub.coordinatorReport.nearClip;
        outSubmission->farClip = sub.coordinatorReport.farClip;
        outSubmission->rigRootPosition = {
            sub.coordinatorReport.rigRootPose.position.x,
            sub.coordinatorReport.rigRootPose.position.y,
            sub.coordinatorReport.rigRootPose.position.z
        };
        outSubmission->rigRootRotation = {
            sub.coordinatorReport.rigRootPose.rotation.x,
            sub.coordinatorReport.rigRootPose.rotation.y,
            sub.coordinatorReport.rigRootPose.rotation.z,
            sub.coordinatorReport.rigRootPose.rotation.w
        };
        if (sub.coordinatorReport.cameraName[0] != '\0') {
            CopyFixed64(outSubmission->cameraName, sub.coordinatorReport.cameraName);
        }
        if (sub.coordinatorReport.rigRootPose.name[0] != '\0') {
            CopyFixed64(outSubmission->rigRootName, sub.coordinatorReport.rigRootPose.name);
        }

        return MapHostStatus(hostSt);
    } catch (...) {
        return UgevrIl2CppAbi_InternalError;
    }
}

UGEVR_IL2CPP_STEREO_API int32_t __cdecl UgevrIl2Cpp_RetireFrameLease(
    uint64_t leaseToken) noexcept {
    try {
        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppAbi_Busy;
        if (!g_state) return UgevrIl2CppAbi_NotInitialized;
        if (guard.CallerThreadId() != g_state->ownerThreadId) return UgevrIl2CppAbi_WrongThread;
        return MapHostStatus(g_state->host.RetireFrameLease(leaseToken));
    } catch (...) {
        return UgevrIl2CppAbi_InternalError;
    }
}

UGEVR_IL2CPP_STEREO_API int32_t __cdecl UgevrIl2Cpp_Shutdown() noexcept {
    try {
        SrwExclusiveGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppAbi_Busy;
        if (!g_state) return UgevrIl2CppAbi_Ok;
        if (guard.CallerThreadId() != g_state->ownerThreadId) return UgevrIl2CppAbi_WrongThread;

        const Il2CppStereoHostStatus shutSt = g_state->host.Shutdown();
        if (shutSt != Il2CppStereoHostStatus::Ok) {
            // Preserve state & GPU lease custody across shutdown retries while leases remain active.
            return MapHostStatus(shutSt);
        }

        g_state->srpDiscovery.Reset();
        (void)g_state->icallBridge.Drain();
        g_state->runtimeApi.Reset();
        delete g_state;
        g_state = nullptr;
        return UgevrIl2CppAbi_Ok;
    } catch (...) {
        return UgevrIl2CppAbi_InternalError;
    }
}

UGEVR_IL2CPP_STEREO_API int32_t __cdecl UgevrIl2Cpp_ReadDiagnostics(
    UgevrIl2CppDiagnosticsC* outDiagnostics) noexcept {
    try {
        const UgevrIl2CppAbiStatus hdrSt = ValidateHeader(outDiagnostics);
        if (hdrSt != UgevrIl2CppAbi_Ok) return hdrSt;
        ClearOutputKeepingHeader(outDiagnostics);

        SrwSharedGuard guard(g_stateLock);
        if (guard.IsReentrant()) return UgevrIl2CppAbi_Busy;
        if (!g_state) {
            return UgevrIl2CppAbi_Ok;
        }

        const auto& hostDiag = g_state->host.Diagnostics();
        const auto& srpDiag = g_state->srpDiscovery.Diagnostics();

        outDiagnostics->ownerThreadId = g_state->ownerThreadId;
        outDiagnostics->renderTextureAbi = static_cast<uint32_t>(hostDiag.renderTextureAbi);
        outDiagnostics->srpAbi = static_cast<uint32_t>(srpDiag.abiMode);
        outDiagnostics->activeLeaseCount = hostDiag.activeLeaseCount;
        outDiagnostics->quarantinedPairCount = hostDiag.quarantinedPairCount;
        outDiagnostics->srpGeneration = srpDiag.currentGeneration;
        outDiagnostics->initialized = hostDiag.initialized ? 1u : 0u;
        outDiagnostics->shuttingDown = hostDiag.shuttingDown ? 1u : 0u;
        outDiagnostics->hasSrpDiscovery = g_state->hasSrpDiscovery ? 1u : 0u;
        outDiagnostics->hasOutstandingLeases = g_state->host.HasOutstandingLeases() ? 1u : 0u;
        outDiagnostics->framesAttempted = hostDiag.framesAttempted;
        outDiagnostics->framesSucceeded = hostDiag.framesSucceeded;
        outDiagnostics->framesFailed = hostDiag.framesFailed;
        outDiagnostics->autoReleasedFailedLeases = hostDiag.autoReleasedFailedLeases;
        outDiagnostics->retainedPartialFailureLeases = hostDiag.retainedPartialFailureLeases;
        outDiagnostics->rejectedWhilePairLeased = hostDiag.rejectedWhilePairLeased;
        outDiagnostics->retiredLeases = hostDiag.retiredLeases;
        outDiagnostics->rejectedWhileShuttingDown = hostDiag.rejectedWhileShuttingDown;
        outDiagnostics->srpTotalPolls = srpDiag.totalPolls;
        outDiagnostics->srpSwapCount = srpDiag.pipelineSwapCount;
        return UgevrIl2CppAbi_Ok;
    } catch (...) {
        return UgevrIl2CppAbi_InternalError;
    }
}
