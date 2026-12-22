#include "Il2CppStereoRuntimeHost.h"

#include <cmath>

namespace ugevr::il2cpp {

const char* Il2CppStereoRuntimeHost::StatusName(Il2CppStereoHostStatus status) noexcept {
    switch (status) {
    case Il2CppStereoHostStatus::Ok: return "Ok";
    case Il2CppStereoHostStatus::NotInitialized: return "NotInitialized";
    case Il2CppStereoHostStatus::ShuttingDown: return "ShuttingDown";
    case Il2CppStereoHostStatus::InvalidArgument: return "InvalidArgument";
    case Il2CppStereoHostStatus::InvalidValue: return "InvalidValue";
    case Il2CppStereoHostStatus::MissingCapabilities: return "MissingCapabilities";
    case Il2CppStereoHostStatus::PoolError: return "PoolError";
    case Il2CppStereoHostStatus::QuarantineFull: return "QuarantineFull";
    case Il2CppStereoHostStatus::LeaseCapacityReached: return "LeaseCapacityReached";
    case Il2CppStereoHostStatus::InFlightLeaseActive: return "InFlightLeaseActive";
    case Il2CppStereoHostStatus::NoPrimaryCamera: return "NoPrimaryCamera";
    case Il2CppStereoHostStatus::DestroyedObject: return "DestroyedObject";
    case Il2CppStereoHostStatus::ReadFault: return "ReadFault";
    case Il2CppStereoHostStatus::RenderFailed: return "RenderFailed";
    case Il2CppStereoHostStatus::RollbackFailed: return "RollbackFailed";
    default: return "Unknown";
    }
}

bool Il2CppStereoRuntimeHost::IsFiniteMat4(const Il2CppMat4& mat) noexcept {
    for (int i = 0; i < 16; ++i) {
        if (!std::isfinite(mat.m[i])) return false;
    }
    return true;
}

bool Il2CppStereoRuntimeHost::IsValidRestoreMode(Il2CppMatrixRestoreMode mode) noexcept {
    return mode == Il2CppMatrixRestoreMode::ResetToAutomatic ||
           mode == Il2CppMatrixRestoreMode::RestoreCapturedMatrix;
}

Il2CppStereoHostStatus Il2CppStereoRuntimeHost::MapPoolStatus(Il2CppEyeTexturePoolStatus st) noexcept {
    switch (st) {
    case Il2CppEyeTexturePoolStatus::Ok: return Il2CppStereoHostStatus::Ok;
    case Il2CppEyeTexturePoolStatus::NotInitialized: return Il2CppStereoHostStatus::NotInitialized;
    case Il2CppEyeTexturePoolStatus::InvalidArgument: return Il2CppStereoHostStatus::InvalidArgument;
    case Il2CppEyeTexturePoolStatus::MissingExport: return Il2CppStereoHostStatus::MissingCapabilities;
    case Il2CppEyeTexturePoolStatus::QuarantineFull: return Il2CppStereoHostStatus::QuarantineFull;
    case Il2CppEyeTexturePoolStatus::LeaseCapacityReached: return Il2CppStereoHostStatus::LeaseCapacityReached;
    case Il2CppEyeTexturePoolStatus::InFlightLeaseActive: return Il2CppStereoHostStatus::InFlightLeaseActive;
    default: return Il2CppStereoHostStatus::PoolError;
    }
}

Il2CppStereoHostStatus Il2CppStereoRuntimeHost::MapCoordinatorStatus(Il2CppStereoCoordinatorStatus st) noexcept {
    switch (st) {
    case Il2CppStereoCoordinatorStatus::Ok: return Il2CppStereoHostStatus::Ok;
    case Il2CppStereoCoordinatorStatus::NotInitialized: return Il2CppStereoHostStatus::NotInitialized;
    case Il2CppStereoCoordinatorStatus::InvalidArgument: return Il2CppStereoHostStatus::InvalidArgument;
    case Il2CppStereoCoordinatorStatus::InvalidValue: return Il2CppStereoHostStatus::InvalidValue;
    case Il2CppStereoCoordinatorStatus::MissingCapabilities: return Il2CppStereoHostStatus::MissingCapabilities;
    case Il2CppStereoCoordinatorStatus::NoPrimaryCamera: return Il2CppStereoHostStatus::NoPrimaryCamera;
    case Il2CppStereoCoordinatorStatus::DestroyedObject: return Il2CppStereoHostStatus::DestroyedObject;
    case Il2CppStereoCoordinatorStatus::ReadFault: return Il2CppStereoHostStatus::ReadFault;
    case Il2CppStereoCoordinatorStatus::RollbackFailed: return Il2CppStereoHostStatus::RollbackFailed;
    default: return Il2CppStereoHostStatus::RenderFailed;
    }
}

void Il2CppStereoRuntimeHost::RefreshPoolDiagnostics() noexcept {
    diagnostics_.activeLeaseCount = eyePool_.ActiveLeaseCount();
    diagnostics_.quarantinedPairCount = eyePool_.QuarantinedPairCount();
}

Il2CppStereoRuntimeHost::~Il2CppStereoRuntimeHost() noexcept {
    (void)Shutdown();
}

Il2CppStereoHostStatus Il2CppStereoRuntimeHost::Initialize(
    Il2CppRuntimeApi& runtimeApi,
    ugevr::Il2CppIcallBridge& icallBridge,
    size_t cameraArrayDataOffset) noexcept {
    if (eyePool_.HasOutstandingLeases()) {
        return Il2CppStereoHostStatus::InFlightLeaseActive;
    }

    if (initialized_ || shuttingDown_) {
        const Il2CppStereoHostStatus shutSt = Shutdown();
        if (shutSt != Il2CppStereoHostStatus::Ok) {
            return shutSt;
        }
    }

    diagnostics_ = {};

    if (!runtimeApi.IsInitialized() || !runtimeApi.Module()) {
        return Il2CppStereoHostStatus::NotInitialized;
    }

    Il2CppBridgeDiagnostics bridgeDiag{};
    if (icallBridge.ReadDiagnostics(&bridgeDiag) != Il2CppOk ||
        bridgeDiag.bound == 0u || bridgeDiag.drained != 0u) {
        return Il2CppStereoHostStatus::NotInitialized;
    }

    const Il2CppRuntimeStatus rtStatus = rtBridge_.Initialize(runtimeApi);
    diagnostics_.hasRenderTextureBridge = (rtStatus == Il2CppRuntimeStatus::Ok);
    diagnostics_.renderTextureAbi = rtBridge_.AbiMode();
    if (rtStatus != Il2CppRuntimeStatus::Ok) {
        rtBridge_.Reset();
        return Il2CppStereoHostStatus::MissingCapabilities;
    }

    const Il2CppEyeTexturePoolStatus poolStatus = eyePool_.Initialize(runtimeApi, rtBridge_);
    diagnostics_.hasEyeTexturePool = (poolStatus == Il2CppEyeTexturePoolStatus::Ok);
    if (poolStatus != Il2CppEyeTexturePoolStatus::Ok) {
        (void)eyePool_.Reset();
        rtBridge_.Reset();
        return MapPoolStatus(poolStatus);
    }

    const Il2CppStereoCoordinatorStatus coordStatus =
        coordinator_.Initialize(runtimeApi, icallBridge, cameraArrayDataOffset);
    diagnostics_.hasStereoCoordinator = (coordStatus == Il2CppStereoCoordinatorStatus::Ok);
    if (coordStatus != Il2CppStereoCoordinatorStatus::Ok) {
        coordinator_.Reset();
        (void)eyePool_.Reset();
        rtBridge_.Reset();
        return MapCoordinatorStatus(coordStatus);
    }

    initialized_ = true;
    shuttingDown_ = false;
    diagnostics_.initialized = true;
    diagnostics_.shuttingDown = false;
    RefreshPoolDiagnostics();
    return Il2CppStereoHostStatus::Ok;
}

Il2CppStereoHostStatus Il2CppStereoRuntimeHost::RenderStereoFrame(
    const Il2CppStereoHostFrameDesc& frameDesc,
    Il2CppStereoSubmission* outSubmission) noexcept {
    if (!outSubmission) {
        return Il2CppStereoHostStatus::InvalidArgument;
    }
    *outSubmission = {};

    if (!initialized_) {
        outSubmission->status = Il2CppStereoHostStatus::NotInitialized;
        return outSubmission->status;
    }
    if (shuttingDown_) {
        ++diagnostics_.rejectedWhileShuttingDown;
        outSubmission->status = Il2CppStereoHostStatus::ShuttingDown;
        return outSubmission->status;
    }

    ++diagnostics_.framesAttempted;

    // 1. Pre-validate descriptor, restore modes, and eye matrices BEFORE touching eye pool.
    if (!Il2CppEyeTexturePool::IsValidDesc(frameDesc.eyeTextureDesc) ||
        !IsValidRestoreMode(frameDesc.viewMatrixRestoreMode) ||
        !IsValidRestoreMode(frameDesc.projectionMatrixRestoreMode)) {
        ++diagnostics_.framesFailed;
        outSubmission->status = Il2CppStereoHostStatus::InvalidArgument;
        return outSubmission->status;
    }
    if (!IsFiniteMat4(frameDesc.leftWorldToCameraMatrix) ||
        !IsFiniteMat4(frameDesc.leftProjectionMatrix) ||
        !IsFiniteMat4(frameDesc.rightWorldToCameraMatrix) ||
        !IsFiniteMat4(frameDesc.rightProjectionMatrix)) {
        ++diagnostics_.framesFailed;
        outSubmission->status = Il2CppStereoHostStatus::InvalidValue;
        return outSubmission->status;
    }

    // 2. Refuse same-size reuse while the current eye pair still has an active GPU lease so
    // the next render can never overwrite textures a downstream GPU consumer is still reading.
    // (A descriptor change to a different size/format is allowed and quarantines the old pair.)
    if (eyePool_.HasActivePair() &&
        eyePool_.ActiveLeaseCount() > 0u &&
        eyePool_.ActiveDesc() == frameDesc.eyeTextureDesc) {
        ++diagnostics_.rejectedWhilePairLeased;
        ++diagnostics_.framesFailed;
        RefreshPoolDiagnostics();
        outSubmission->status = Il2CppStereoHostStatus::InFlightLeaseActive;
        return outSubmission->status;
    }

    // 3. Acquire or reuse Left/Right stereo RenderTexture pair.
    Il2CppEyeTexturePair pair{};
    const Il2CppEyeTexturePoolStatus poolStatus = eyePool_.AcquirePair(frameDesc.eyeTextureDesc, &pair);
    outSubmission->poolStatus = poolStatus;
    RefreshPoolDiagnostics();
    if (poolStatus != Il2CppEyeTexturePoolStatus::Ok) {
        ++diagnostics_.framesFailed;
        outSubmission->status = MapPoolStatus(poolStatus);
        return outSubmission->status;
    }

    // 3. Borrow a unique monotonic GPU lease token for this frame's eye textures.
    uint64_t leaseToken = 0ull;
    const Il2CppEyeTexturePoolStatus leaseStatus = eyePool_.AcquireLease(pair.generation, &leaseToken);
    outSubmission->poolStatus = leaseStatus;
    RefreshPoolDiagnostics();
    if (leaseStatus != Il2CppEyeTexturePoolStatus::Ok || leaseToken == 0ull) {
        ++diagnostics_.framesFailed;
        outSubmission->status = MapPoolStatus(leaseStatus);
        return outSubmission->status;
    }

    // 4. Execute transactional Left/Right eye stereo rendering via Il2CppStereoCoordinator.
    Il2CppStereoFrameRequest coordReq{};
    coordReq.leftEye.renderTexture = pair.left.managedObject;
    coordReq.leftEye.worldToCameraMatrix = frameDesc.leftWorldToCameraMatrix;
    coordReq.leftEye.projectionMatrix = frameDesc.leftProjectionMatrix;
    coordReq.leftEye.ensureRenderTextureCreated = false; // Pool already created & validated GPU targets.

    coordReq.rightEye.renderTexture = pair.right.managedObject;
    coordReq.rightEye.worldToCameraMatrix = frameDesc.rightWorldToCameraMatrix;
    coordReq.rightEye.projectionMatrix = frameDesc.rightProjectionMatrix;
    coordReq.rightEye.ensureRenderTextureCreated = false;

    coordReq.viewMatrixRestoreMode = frameDesc.viewMatrixRestoreMode;
    coordReq.projectionMatrixRestoreMode = frameDesc.projectionMatrixRestoreMode;
    coordReq.overrideCamera = frameDesc.overrideCamera;
    coordReq.lookupRigRoot = frameDesc.lookupRigRoot;
    coordReq.rigRootName = frameDesc.rigRootName;
    coordReq.rigRootCaseInsensitive = frameDesc.rigRootCaseInsensitive;
    coordReq.maxRigRootAscent = frameDesc.maxRigRootAscent;
    coordReq.forceRediscover = frameDesc.forceRediscover;

    Il2CppStereoFrameReport coordReport{};
    const Il2CppStereoCoordinatorStatus coordStatus = coordinator_.ExecuteFrame(coordReq, &coordReport);
    outSubmission->coordinatorReport = coordReport;

    // 5. Lease custody on coordinator failure:
    //    - If NEITHER eye attempted Camera::Render(), zero GPU work was queued against these textures -> auto-release lease.
    //    - If EITHER eye attempted Camera::Render() (even if the first Camera::Render() returned an error after
    //      queuing GPU work), RETAIN lease and return `leaseToken` with `leaseRetained = true` so caller must call RetireFrameLease().
    if (coordStatus != Il2CppStereoCoordinatorStatus::Ok || !coordReport.BothEyesRendered()) {
        ++diagnostics_.framesFailed;
        const bool anyEyeRenderAttempted =
            coordReport.leftEye.renderAttempted || coordReport.rightEye.renderAttempted ||
            coordReport.leftEye.rendered || coordReport.rightEye.rendered;
        if (!anyEyeRenderAttempted) {
            (void)eyePool_.ReleaseLease(leaseToken);
            ++diagnostics_.autoReleasedFailedLeases;
            outSubmission->leaseToken = 0ull;
            outSubmission->hasValidLease = false;
            outSubmission->leaseRetained = false;
        } else {
            ++diagnostics_.retainedPartialFailureLeases;
            outSubmission->leaseToken = leaseToken;
            outSubmission->textureGeneration = pair.generation;
            outSubmission->hasValidLease = true;
            outSubmission->leaseRetained = true;
            outSubmission->reallocatedTextures = pair.reallocatedThisCall;
            outSubmission->leftNativeTexturePtr = pair.left.nativeTexturePtr;
            outSubmission->rightNativeTexturePtr = pair.right.nativeTexturePtr;
            outSubmission->leftNativeDepthBufferPtr = pair.left.nativeDepthBufferPtr;
            outSubmission->rightNativeDepthBufferPtr = pair.right.nativeDepthBufferPtr;
            outSubmission->width = pair.left.width;
            outSubmission->height = pair.left.height;
            outSubmission->graphicsFormat = pair.left.graphicsFormat;
            outSubmission->antiAliasing = pair.left.antiAliasing;
            outSubmission->srgb = pair.left.srgb;
        }
        RefreshPoolDiagnostics();
        outSubmission->status = (coordStatus != Il2CppStereoCoordinatorStatus::Ok)
            ? MapCoordinatorStatus(coordStatus)
            : Il2CppStereoHostStatus::RenderFailed;
        return outSubmission->status;
    }

    // 6. Publish submission with GPU texture pointers + unique lease token for downstream retirement.
    outSubmission->status = Il2CppStereoHostStatus::Ok;
    outSubmission->poolStatus = Il2CppEyeTexturePoolStatus::Ok;
    outSubmission->leaseToken = leaseToken;
    outSubmission->textureGeneration = pair.generation;
    outSubmission->hasValidLease = true;
    outSubmission->leaseRetained = true;
    outSubmission->reallocatedTextures = pair.reallocatedThisCall;
    outSubmission->leftNativeTexturePtr = pair.left.nativeTexturePtr;
    outSubmission->rightNativeTexturePtr = pair.right.nativeTexturePtr;
    outSubmission->leftNativeDepthBufferPtr = pair.left.nativeDepthBufferPtr;
    outSubmission->rightNativeDepthBufferPtr = pair.right.nativeDepthBufferPtr;
    outSubmission->width = pair.left.width;
    outSubmission->height = pair.left.height;
    outSubmission->graphicsFormat = pair.left.graphicsFormat;
    outSubmission->antiAliasing = pair.left.antiAliasing;
    outSubmission->srgb = pair.left.srgb;

    ++diagnostics_.framesSucceeded;
    RefreshPoolDiagnostics();
    return Il2CppStereoHostStatus::Ok;
}

Il2CppStereoHostStatus Il2CppStereoRuntimeHost::RetireFrameLease(uint64_t leaseToken) noexcept {
    if (!initialized_) {
        return Il2CppStereoHostStatus::NotInitialized;
    }
    const Il2CppEyeTexturePoolStatus st = eyePool_.ReleaseLease(leaseToken);
    RefreshPoolDiagnostics();
    if (st != Il2CppEyeTexturePoolStatus::Ok) {
        return MapPoolStatus(st);
    }
    ++diagnostics_.retiredLeases;
    return Il2CppStereoHostStatus::Ok;
}

Il2CppStereoHostStatus Il2CppStereoRuntimeHost::Shutdown() noexcept {
    if (!initialized_ && !shuttingDown_) {
        return Il2CppStereoHostStatus::Ok;
    }

    // Quiesce all new RenderStereoFrame() calls immediately.
    shuttingDown_ = true;
    diagnostics_.shuttingDown = true;

    // Release any unleased active eye pair immediately, or move a leased active pair to quarantine.
    const Il2CppEyeTexturePoolStatus releaseSt = eyePool_.ReleasePair();
    RefreshPoolDiagnostics();
    if (releaseSt != Il2CppEyeTexturePoolStatus::Ok &&
        releaseSt != Il2CppEyeTexturePoolStatus::DeferredInFlight &&
        releaseSt != Il2CppEyeTexturePoolStatus::QuarantineFull) {
        return MapPoolStatus(releaseSt);
    }

    // Refuse premature teardown while any active or quarantined GPU lease remains unretired.
    if (eyePool_.HasOutstandingLeases()) {
        return Il2CppStereoHostStatus::InFlightLeaseActive;
    }

    coordinator_.Reset();
    const Il2CppEyeTexturePoolStatus poolResetSt = eyePool_.Reset();
    if (poolResetSt != Il2CppEyeTexturePoolStatus::Ok) {
        RefreshPoolDiagnostics();
        return MapPoolStatus(poolResetSt);
    }
    rtBridge_.Reset();

    initialized_ = false;
    shuttingDown_ = false;
    diagnostics_.initialized = false;
    diagnostics_.shuttingDown = false;
    RefreshPoolDiagnostics();
    return Il2CppStereoHostStatus::Ok;
}

} // namespace ugevr::il2cpp
