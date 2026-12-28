#include "Il2CppStereoRuntimeHost.h"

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
    using Status = Il2CppStereoHostStatus;
    if (!outSubmission) return Status::InvalidArgument;
    *outSubmission = {};
    if (!initialized_) return outSubmission->status;
    if (shuttingDown_) {
        ++diagnostics_.rejectedWhileShuttingDown;
        return outSubmission->status = Status::ShuttingDown;
    }

    ++diagnostics_.framesAttempted;
    auto finish = [&](Status status) noexcept {
        if (status == Status::Ok) ++diagnostics_.framesSucceeded;
        else ++diagnostics_.framesFailed;
        RefreshPoolDiagnostics();
        return outSubmission->status = status;
    };

    // Preflight the same request the coordinator will consume before disturbing the pool.
    Il2CppStereoFrameRequest request{};
    request.leftEye = { nullptr, frameDesc.leftWorldToCameraMatrix, frameDesc.leftProjectionMatrix, false };
    request.rightEye = { nullptr, frameDesc.rightWorldToCameraMatrix, frameDesc.rightProjectionMatrix, false };
    request.viewMatrixRestoreMode = frameDesc.viewMatrixRestoreMode;
    request.projectionMatrixRestoreMode = frameDesc.projectionMatrixRestoreMode;
    request.overrideCamera = frameDesc.overrideCamera;
    request.lookupRigRoot = frameDesc.lookupRigRoot;
    request.rigRootName = frameDesc.rigRootName;
    request.rigRootCaseInsensitive = frameDesc.rigRootCaseInsensitive;
    request.maxRigRootAscent = frameDesc.maxRigRootAscent;
    request.forceRediscover = frameDesc.forceRediscover;

    const auto& desc = frameDesc.eyeTextureDesc;
    if (!Il2CppEyeTexturePool::IsValidDesc(desc) || !request.HasValidRestoreModes())
        return finish(Status::InvalidArgument);
    if (!request.HasFiniteMatrices()) return finish(Status::InvalidValue);

    // A size/format change quarantines the old pair. Reusing it would overwrite a live GPU lease.
    if (eyePool_.HasActivePair() && eyePool_.ActiveLeaseCount() && eyePool_.ActiveDesc() == desc) {
        ++diagnostics_.rejectedWhilePairLeased;
        return finish(Status::InFlightLeaseActive);
    }

    Il2CppEyeTexturePair pair{};
    auto& poolStatus = outSubmission->poolStatus;
    poolStatus = eyePool_.AcquirePair(desc, &pair);
    if (poolStatus != Il2CppEyeTexturePoolStatus::Ok) return finish(MapPoolStatus(poolStatus));

    uint64_t leaseToken = 0;
    poolStatus = eyePool_.AcquireLease(pair.generation, &leaseToken);
    if (poolStatus != Il2CppEyeTexturePoolStatus::Ok) return finish(MapPoolStatus(poolStatus));
    if (!leaseToken) return finish(Status::PoolError);

    struct LeasedTargets final : Il2CppStereoTargets {
        const Il2CppEyeTexturePool& pool;
        uint32_t generation;
        LeasedTargets(const Il2CppEyeTexturePool& pool, uint32_t generation) noexcept
            : pool(pool), generation(generation) {}
        bool Current() const noexcept override { return pool.IsCurrent(generation); }
    } targets(eyePool_, pair.generation);
    request.targets = &targets;
    request.leftEye.renderTexture = pair.left.managedObject;
    request.rightEye.renderTexture = pair.right.managedObject;
    auto& report = outSubmission->coordinatorReport;
    auto status = MapCoordinatorStatus(coordinator_.ExecuteFrame(request, &report));
    if (status == Status::Ok && !report.BothEyesRendered()) status = Status::RenderFailed;

    // Even a failed first Camera.Render may queue GPU work. Publish exactly the
    // same retirement information as success once either render was attempted.
    if (status != Status::Ok) {
        if (!report.leftEye.renderAttempted && !report.rightEye.renderAttempted) {
            (void)eyePool_.ReleaseLease(leaseToken);
            ++diagnostics_.autoReleasedFailedLeases;
            return finish(status);
        }
        ++diagnostics_.retainedPartialFailureLeases;
    }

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

    return finish(status);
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
