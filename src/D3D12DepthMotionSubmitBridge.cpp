#include "D3D12DepthMotionSubmitBridge.h"
#include <cmath>
#include <cstdlib>
#include <cstring>

namespace ugevr::d3d12 {

namespace {

bool IsValidClipRange(float nearZ, float farZ) noexcept {
    return std::isfinite(nearZ) && std::isfinite(farZ) && nearZ > 0.0f && farZ > nearZ;
}

bool ValidateSwapchainBinding(const OpenXrSwapchainBinding& b, XrSession activeSession) noexcept {
    return activeSession != XR_NULL_HANDLE &&
           b.ownerSession == activeSession &&
           b.swapchain != XR_NULL_HANDLE &&
           b.acquire != nullptr &&
           b.waitImage != nullptr &&
           b.release != nullptr &&
           b.images != nullptr &&
           b.imageCount > 0;
}

bool AreDepthFormatsCopyCompatible(DXGI_FORMAT srcFmt, DXGI_FORMAT dstFmt) noexcept {
    auto group = [](DXGI_FORMAT f) noexcept -> int {
        switch (f) {
        case DXGI_FORMAT_D32_FLOAT:
        case DXGI_FORMAT_R32_FLOAT:
        case DXGI_FORMAT_R32_TYPELESS:
            return 1;
        case DXGI_FORMAT_D24_UNORM_S8_UINT:
        case DXGI_FORMAT_R24G8_TYPELESS:
        case DXGI_FORMAT_R24_UNORM_X8_TYPELESS:
            return 2;
        case DXGI_FORMAT_D32_FLOAT_S8X24_UINT:
        case DXGI_FORMAT_R32G8X24_TYPELESS:
        case DXGI_FORMAT_R32_FLOAT_X8X24_TYPELESS:
            return 3;
        case DXGI_FORMAT_D16_UNORM:
        case DXGI_FORMAT_R16_UNORM:
        case DXGI_FORMAT_R16_TYPELESS:
            return 4;
        default:
            return 0;
        }
    };
    const int g1 = group(srcFmt);
    return g1 != 0 && g1 == group(dstFmt);
}

} // namespace

bool ResolveDepthMotionSubmitEnabledFromEnv() noexcept {
    char buf[16]{};
    size_t len = 0;
    if (getenv_s(&len, buf, sizeof(buf), "UGEVR_D3D12_DEPTH_CAPTURE_SUBMIT") != 0 || len == 0) {
        return false;
    }
    return std::strcmp(buf, "1") == 0;
}

D3D12DepthMotionSubmitBridge::D3D12DepthMotionSubmitBridge(
    ID3D12Device* device,
    const DepthMotionSubmitConfig& config) noexcept
    : device_(device),
      config_(config),
      captures_{
          D3D12DepthMotionCapture(device, config.capture),
          D3D12DepthMotionCapture(device, config.capture)} {
    if (config_.enabled && device_) {
        initialized_ = EnsureCopyPipeline();
    }
}

D3D12DepthMotionSubmitBridge::~D3D12DepthMotionSubmitBridge() {
    RetireInternalCompleted();
    if (!HasPendingOrQuarantinedWork()) {
        return;
    }
    // GPU completion was NOT proven before destruction (e.g. after a Signal()
    // failure without a successful DrainForShutdown()). Detach unproven GPU
    // objects rather than calling Release() while the GPU may still read them.
    const uint64_t completed = copyFence_ ? copyFence_->GetCompletedValue() : 0;
    for (auto& entry : inFlight_) {
        if (entry.resource &&
            (completed == UINT64_MAX || entry.fenceValue == UINT64_MAX || entry.fenceValue > completed)) {
            entry.resource.Detach();
        }
    }
    inFlight_.clear();
    for (auto& slot : allocators_) {
        if (slot.allocator &&
            (completed == UINT64_MAX || slot.fenceValue == UINT64_MAX || slot.fenceValue > completed)) {
            slot.allocator.Detach();
        }
    }
    if (cmdList_) cmdList_.Detach();
    if (copyFence_) copyFence_.Detach();
}

bool D3D12DepthMotionSubmitBridge::EnsureCopyPipeline() noexcept {
    if (initialized_) return true;
    if (!device_) return false;

    for (auto& slot : allocators_) {
        if (FAILED(device_->CreateCommandAllocator(
                D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&slot.allocator))) || !slot.allocator) {
            return false;
        }
        slot.fenceValue = 0;
    }
    if (FAILED(device_->CreateCommandList(
            0, D3D12_COMMAND_LIST_TYPE_DIRECT, allocators_[0].allocator.Get(), nullptr,
            IID_PPV_ARGS(&cmdList_))) || !cmdList_) {
        return false;
    }
    if (FAILED(cmdList_->Close())) {
        cmdList_.Reset();
        return false;
    }
    if (FAILED(device_->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&copyFence_))) || !copyFence_) {
        cmdList_.Reset();
        return false;
    }
    copyFenceValue_ = 0;
    initialized_ = true;
    return true;
}

D3D12DepthMotionSubmitBridge::AllocatorSlot* D3D12DepthMotionSubmitBridge::AcquireFreeAllocator() noexcept {
    if (!copyFence_) return nullptr;
    const uint64_t completed = copyFence_->GetCompletedValue();
    if (completed == UINT64_MAX) return nullptr;
    for (auto& slot : allocators_) {
        if (slot.allocator && slot.fenceValue != UINT64_MAX && slot.fenceValue <= completed) {
            return &slot;
        }
    }
    return nullptr;
}

bool D3D12DepthMotionSubmitBridge::FinishEyeCapture(
    uint32_t eyeIndex,
    uint64_t frameNumber,
    ID3D12GraphicsCommandList* cmdList,
    uint64_t captureFenceValue,
    float nearZ,
    float farZ) noexcept {
    if (eyeIndex >= 2) return false;
    auto& slot = slots_[eyeIndex];
    slot.depthValid = false;
    slot.snapshot = {};
    slot.frameNumber = 0;

    if (!config_.enabled || !cmdList || captureFenceValue == 0 || frameNumber == 0 ||
        !IsValidClipRange(nearZ, farZ)) {
        return false;
    }

    auto snap = captures_[eyeIndex].EndEye(cmdList, captureFenceValue);
    if (!snap.HasDepth()) {
        return false;
    }

    slot.frameNumber = frameNumber;
    slot.snapshot = std::move(snap);
    slot.nearZ = nearZ;
    slot.farZ = farZ;
    slot.depthValid = true;
    return true;
}

bool D3D12DepthMotionSubmitBridge::SetEyeSnapshots(uint32_t eyeIndex, uint64_t frameNumber,
    ID3D12Resource* depth, ID3D12Resource* motion, float nearZ, float farZ,
    bool reversed, uint32_t sceneDraws, uint32_t width, uint32_t height) noexcept {
    if (eyeIndex >= slots_.size()) return false;
    auto& slot = slots_[eyeIndex];
    slot = {};
    if (!initialized_ || !config_.enableSpaceWarp || !frameNumber || !depth || !motion ||
        !IsValidClipRange(nearZ, farZ) || sceneDraws < 2) return false;
    for (auto* resource : {depth, motion}) {
        Microsoft::WRL::ComPtr<ID3D12Device> owner;
        const auto desc = resource->GetDesc();
        if (FAILED(resource->GetDevice(IID_PPV_ARGS(&owner))) || owner.Get() != device_.Get() ||
            desc.Dimension != D3D12_RESOURCE_DIMENSION_TEXTURE2D || desc.Width != width ||
            desc.Height != height || desc.DepthOrArraySize != 1 || desc.MipLevels != 1 ||
            desc.SampleDesc.Count != 1 || desc.SampleDesc.Quality != 0) return false;
    }
    const auto desc = depth->GetDesc();
    if ((desc.Format != DXGI_FORMAT_R32_TYPELESS && desc.Format != DXGI_FORMAT_D32_FLOAT) ||
        motion->GetDesc().Format != DXGI_FORMAT_R16G16B16A16_FLOAT ||
        !(motion->GetDesc().Flags & D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET)) return false;
    ugevr::depth::MotionVectorCaptureDescriptor verified{};
    verified.valid = 1;
    verified.encoding = ugevr::depth::MotionVectorEncoding::SpaceWarpRgba16F;
    verified.target.dxgiFormat = DXGI_FORMAT_R16G16B16A16_FLOAT;
    verified.target.width = width;
    verified.target.height = height;
    if (!SetVerifiedSpaceWarpMotion(eyeIndex, frameNumber, motion,
        D3D12_RESOURCE_STATE_RENDER_TARGET, verified)) return false;
    slot.snapshot.depthResource = depth;
    slot.snapshot.depthDesc = desc;
    slot.snapshot.depthViewFormat = DXGI_FORMAT_D32_FLOAT;
    slot.snapshot.depthReversedZ = reversed;
    slot.snapshot.depthSceneDraws = sceneDraws;
    slot.nearZ = nearZ;
    slot.farZ = farZ;
    slot.frameNumber = frameNumber;
    slot.depthValid = true;
    return true;
}

bool D3D12DepthMotionSubmitBridge::SetVerifiedSpaceWarpMotion(
    uint32_t eyeIndex,
    uint64_t frameNumber,
    ID3D12Resource* resource,
    D3D12_RESOURCE_STATES resourceState,
    const ugevr::depth::MotionVectorCaptureDescriptor& descriptor) noexcept {
    if (eyeIndex >= 2) return false;
    auto& slot = slots_[eyeIndex];
    slot.verifiedMotionValid = false;
    slot.verifiedMotionResource.Reset();
    slot.motionFrameNumber = 0;

    if (!config_.enabled || !config_.enableSpaceWarp || !resource || frameNumber == 0) {
        return false;
    }
    // Fail-closed: only explicitly verified SpaceWarp RGBA16F RGB NDC delta encoding is accepted.
    if (!descriptor.valid ||
        descriptor.encoding != ugevr::depth::MotionVectorEncoding::SpaceWarpRgba16F ||
        descriptor.target.width == 0 || descriptor.target.height == 0) {
        return false;
    }

    slot.motionFrameNumber = frameNumber;
    slot.verifiedMotionResource = resource;
    slot.verifiedMotionState = resourceState;
    slot.verifiedMotionDesc = descriptor;
    slot.verifiedMotionValid = true;
    return true;
}

bool D3D12DepthMotionSubmitBridge::ValidateStereoCopySpec(const StereoCopySpec& spec) noexcept {
    if (!spec.leftSrc || !spec.rightSrc || !spec.dstSwapchainTex || spec.width == 0 || spec.height == 0) {
        return false;
    }
    return spec.leftSrc != spec.rightSrc && spec.leftSrc != spec.dstSwapchainTex &&
           spec.rightSrc != spec.dstSwapchainTex &&
           spec.leftDesc.SampleDesc.Count == 1 && spec.rightDesc.SampleDesc.Count == 1 &&
           spec.dstDesc.SampleDesc.Count == 1 &&
           spec.dstDesc.Dimension == D3D12_RESOURCE_DIMENSION_TEXTURE2D &&
           spec.leftDesc.Dimension == D3D12_RESOURCE_DIMENSION_TEXTURE2D &&
           spec.rightDesc.Dimension == D3D12_RESOURCE_DIMENSION_TEXTURE2D &&
           spec.dstDesc.DepthOrArraySize >= 2 &&
           spec.dstDesc.Width == spec.width && spec.dstDesc.Height == spec.height &&
           spec.leftDesc.Width == spec.width && spec.leftDesc.Height == spec.height &&
           spec.rightDesc.Width == spec.width && spec.rightDesc.Height == spec.height;
}

bool D3D12DepthMotionSubmitBridge::CopyStereoPairsToSwapchains(
    ID3D12CommandQueue* queue,
    const StereoCopySpec* specs,
    size_t specCount,
    ID3D12Fence* producerFence,
    uint64_t producerFenceValue) noexcept {
    if (!queue || !specs || specCount == 0 || specCount > 2) {
        return false;
    }
    for (size_t s = 0; s < specCount; ++s) {
        if (!ValidateStereoCopySpec(specs[s])) {
            return false;
        }
    }
    if (!EnsureCopyPipeline()) return false;

    Microsoft::WRL::ComPtr<IUnknown> queueIdentity;
    if (FAILED(queue->QueryInterface(IID_PPV_ARGS(&queueIdentity))) || !queueIdentity) {
        return false;
    }
    if (submitQueueIdentity_ &&
        submitQueueIdentity_.Get() != queueIdentity.Get() &&
        HasPendingOrQuarantinedWork()) {
        return false;
    }

    AllocatorSlot* alloc = AcquireFreeAllocator();
    if (!alloc) return false;
    if (FAILED(alloc->allocator->Reset())) return false;
    if (FAILED(cmdList_->Reset(alloc->allocator.Get(), nullptr))) return false;

    D3D12_RESOURCE_BARRIER toCopy[8]{};
    UINT toCopyCount = 0;
    D3D12_RESOURCE_BARRIER restore[8]{};
    UINT restoreCount = 0;

    auto addTransition = [&](ID3D12Resource* res, UINT sub, D3D12_RESOURCE_STATES before, D3D12_RESOURCE_STATES after) {
        if (before == after) return;
        auto& b = toCopy[toCopyCount++];
        b.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
        b.Transition.pResource = res;
        b.Transition.Subresource = sub;
        b.Transition.StateBefore = before;
        b.Transition.StateAfter = after;

        auto& r = restore[restoreCount++];
        r.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
        r.Transition.pResource = res;
        r.Transition.Subresource = sub;
        r.Transition.StateBefore = after;
        r.Transition.StateAfter = before;
    };

    for (size_t s = 0; s < specCount; ++s) {
        const auto& spec = specs[s];
        const UINT mipLevels = spec.dstDesc.MipLevels > 0 ? spec.dstDesc.MipLevels : 1u;
        const UINT leftDstSub = 0u;
        const UINT rightDstSub = mipLevels; // mip 0, array slice 1

        addTransition(spec.leftSrc, 0, spec.leftSrcState, D3D12_RESOURCE_STATE_COPY_SOURCE);
        if (spec.rightSrc != spec.leftSrc) {
            addTransition(spec.rightSrc, 0, spec.rightSrcState, D3D12_RESOURCE_STATE_COPY_SOURCE);
        }
        addTransition(spec.dstSwapchainTex, leftDstSub, spec.dstSwapchainState, D3D12_RESOURCE_STATE_COPY_DEST);
        addTransition(spec.dstSwapchainTex, rightDstSub, spec.dstSwapchainState, D3D12_RESOURCE_STATE_COPY_DEST);
    }

    if (toCopyCount > 0) {
        cmdList_->ResourceBarrier(toCopyCount, toCopy);
    }

    for (size_t s = 0; s < specCount; ++s) {
        const auto& spec = specs[s];
        const UINT mipLevels = spec.dstDesc.MipLevels > 0 ? spec.dstDesc.MipLevels : 1u;
        const UINT leftDstSub = 0u;
        const UINT rightDstSub = mipLevels;

        // Depth/stencil copies require an entire subresource and a null source box.
        D3D12_TEXTURE_COPY_LOCATION srcLoc{};
        srcLoc.Type = D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;
        srcLoc.SubresourceIndex = 0;

        D3D12_TEXTURE_COPY_LOCATION dstLoc{};
        dstLoc.Type = D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;
        dstLoc.pResource = spec.dstSwapchainTex;

        srcLoc.pResource = spec.leftSrc;
        dstLoc.SubresourceIndex = leftDstSub;
        cmdList_->CopyTextureRegion(&dstLoc, 0, 0, 0, &srcLoc, nullptr);

        srcLoc.pResource = spec.rightSrc;
        dstLoc.SubresourceIndex = rightDstSub;
        cmdList_->CopyTextureRegion(&dstLoc, 0, 0, 0, &srcLoc, nullptr);
    }

    if (restoreCount > 0) {
        cmdList_->ResourceBarrier(restoreCount, restore);
    }

    if (FAILED(cmdList_->Close())) return false;

    if (producerFence && producerFenceValue > 0) {
        if (FAILED(queue->Wait(producerFence, producerFenceValue))) {
            return false;
        }
    }

    // Establish custody of source/destination resources and quarantine the allocator
    // BEFORE submitting GPU work so allocation failure never leaves unowned GPU work
    // and Signal() failure keeps both allocator and resources quarantined.
    size_t needed = 0;
    for (size_t s = 0; s < specCount; ++s) {
        needed += (specs[s].rightSrc != specs[s].leftSrc) ? 3u : 2u;
    }
    try {
        inFlight_.reserve(inFlight_.size() + needed);
    } catch (...) {
        return false;
    }

    const size_t firstIndex = inFlight_.size();
    for (size_t s = 0; s < specCount; ++s) {
        inFlight_.push_back({UINT64_MAX, specs[s].leftSrc});
        if (specs[s].rightSrc != specs[s].leftSrc) {
            inFlight_.push_back({UINT64_MAX, specs[s].rightSrc});
        }
        inFlight_.push_back({UINT64_MAX, specs[s].dstSwapchainTex});
    }
    alloc->fenceValue = UINT64_MAX;
    submitQueueIdentity_ = queueIdentity;

    ID3D12CommandList* lists[] = {cmdList_.Get()};
    queue->ExecuteCommandLists(1, lists);

    const uint64_t nextFence = copyFenceValue_ + 1;
    if (FAILED(queue->Signal(copyFence_.Get(), nextFence))) {
        hasQuarantinedGpuWork_ = true;
        return false;
    }
    copyFenceValue_ = nextFence;
    alloc->fenceValue = nextFence;
    for (size_t i = firstIndex; i < inFlight_.size(); ++i) {
        inFlight_[i].fenceValue = nextFence;
    }
    RetireInternalCompleted();
    return true;
}

bool D3D12DepthMotionSubmitBridge::PrepareFrameForSubmit(
    const openxr::Frame& frame,
    XrSession activeSession,
    ID3D12CommandQueue* sessionQueue,
    const OpenXrSwapchainBinding& depthBinding,
    const OpenXrSwapchainBinding* motionBinding,
    const ugevr::depth::SpaceWarpPoseDelta* appSpaceDelta,
    ID3D12Fence* producerFence,
    uint64_t producerFenceValue) noexcept {
    ClearPrepared();
    RetireInternalCompleted();

    if (!config_.enabled) return false;
    if (!frame.generation || !frame.number || frame.displayTime <= 0 || !sessionQueue ||
        (producerFence == nullptr) != (producerFenceValue == 0)) {
        failClosedCount_++;
        return false;
    }
    if (activeSession == blockedSession_ || !ValidateSwapchainBinding(depthBinding, activeSession)) {
        failClosedCount_++;
        return false;
    }

    // Both eyes must have valid depth snapshots from this exact frame with matching dimensions.
    if (!slots_[0].depthValid || !slots_[1].depthValid ||
        slots_[0].frameNumber != frame.number || slots_[1].frameNumber != frame.number ||
        !slots_[0].snapshot.HasDepth() || !slots_[1].snapshot.HasDepth()) {
        failClosedCount_++;
        return false;
    }
    const auto& lDesc = slots_[0].snapshot.depthDesc;
    const auto& rDesc = slots_[1].snapshot.depthDesc;
    if (lDesc.Width == 0 || lDesc.Height == 0 ||
        lDesc.Width != rDesc.Width || lDesc.Height != rDesc.Height ||
        lDesc.Width > INT32_MAX || lDesc.Height > INT32_MAX ||
        slots_[0].nearZ != slots_[1].nearZ || slots_[0].farZ != slots_[1].farZ ||
        slots_[0].snapshot.depthReversedZ != slots_[1].snapshot.depthReversedZ ||
        slots_[0].snapshot.depthResource.Get() == slots_[1].snapshot.depthResource.Get()) {
        failClosedCount_++;
        return false;
    }
    const uint32_t depthW = static_cast<uint32_t>(lDesc.Width);
    const uint32_t depthH = lDesc.Height;

    // Acquire -> Wait -> Copy -> Release OpenXR depth swapchain image.
    // Qualified successes (timeout/loss pending) never authorize a copy.
    // A release is legal only after the acquired image became available.
    bool abortSession = false;
    auto acquireReady = [&](const OpenXrSwapchainBinding& binding, uint32_t& index, bool& release) {
        XrSwapchainImageAcquireInfo acquire{XR_TYPE_SWAPCHAIN_IMAGE_ACQUIRE_INFO};
        const auto acquired = binding.acquire(binding.swapchain, &acquire, &index);
        if (XR_FAILED(acquired)) {
            abortSession |= acquired == XR_ERROR_SESSION_LOST || acquired == XR_ERROR_INSTANCE_LOST;
            return false;
        }
        XrSwapchainImageWaitInfo wait{XR_TYPE_SWAPCHAIN_IMAGE_WAIT_INFO, nullptr, XR_INFINITE_DURATION};
        const auto waited = binding.waitImage(binding.swapchain, &wait);
        release = waited == XR_SUCCESS || waited == XR_SESSION_LOSS_PENDING;
        // Without a successful wait the next wait could select the old
        // image instead of the newly acquired one. Require a new session.
        abortSession |= acquired != XR_SUCCESS || waited != XR_SUCCESS;
        return acquired == XR_SUCCESS && waited == XR_SUCCESS &&
               index < binding.imageCount && binding.images[index].texture;
    };
    uint32_t depthIndex = 0;
    bool depthCopied = false;
    bool depthReady = false;
    bool mvReady = false;
    bool mvBatched = false;
    uint32_t mvW = 0;
    uint32_t mvH = 0;
    XrSwapchainImageReleaseInfo relInfo{XR_TYPE_SWAPCHAIN_IMAGE_RELEASE_INFO};

    if (acquireReady(depthBinding, depthIndex, depthReady)) {
        ID3D12Resource* dstDepth = depthBinding.images[depthIndex].texture;
        const auto dstDepthDesc = dstDepth->GetDesc();
        if (AreDepthFormatsCopyCompatible(lDesc.Format, dstDepthDesc.Format) &&
            AreDepthFormatsCopyCompatible(rDesc.Format, dstDepthDesc.Format)) {
            StereoCopySpec specs[2]{};
            specs[0].leftSrc = slots_[0].snapshot.depthResource.Get();
            specs[0].leftSrcState = D3D12_RESOURCE_STATE_COPY_DEST;
            specs[0].leftDesc = lDesc;
            specs[0].rightSrc = slots_[1].snapshot.depthResource.Get();
            specs[0].rightSrcState = D3D12_RESOURCE_STATE_COPY_DEST;
            specs[0].rightDesc = rDesc;
            specs[0].dstSwapchainTex = dstDepth;
            specs[0].dstSwapchainState = depthBinding.swapchainState;
            specs[0].dstDesc = dstDepthDesc;
            specs[0].width = depthW;
            specs[0].height = depthH;
            if (ValidateStereoCopySpec(specs[0])) {
                size_t specCount = 1u;

                // Optional SpaceWarp layer: strictly requires opt-in, valid binding, AND explicitly
                // verified SpaceWarpRgba16F motion resources on both eyes for this exact frame.
                // When eligible and validated, batch into the same command list as the depth copy
                // to eliminate a second allocator/cmdList reset, ExecuteCommandLists, Wait, and Signal.
                if (config_.enableSpaceWarp && appSpaceDelta && !appSpaceDelta->frameSkip &&
                    motionBinding != nullptr &&
                    motionBinding->swapchain != depthBinding.swapchain &&
                    ValidateSwapchainBinding(*motionBinding, activeSession) &&
                    slots_[0].verifiedMotionValid && slots_[1].verifiedMotionValid &&
                    slots_[0].motionFrameNumber == frame.number &&
                    slots_[1].motionFrameNumber == frame.number &&
                    slots_[0].verifiedMotionDesc.target.width == slots_[1].verifiedMotionDesc.target.width &&
                    slots_[0].verifiedMotionDesc.target.height == slots_[1].verifiedMotionDesc.target.height) {
                    mvW = slots_[0].verifiedMotionDesc.target.width;
                    mvH = slots_[0].verifiedMotionDesc.target.height;
                    uint32_t mvIndex = 0;
                    if (acquireReady(*motionBinding, mvIndex, mvReady)) {
                        ID3D12Resource* dstMv = motionBinding->images[mvIndex].texture;
                        const auto dstMvDesc = dstMv->GetDesc();
                        if (dstMvDesc.Format == DXGI_FORMAT_R16G16B16A16_FLOAT ||
                            dstMvDesc.Format == DXGI_FORMAT_R16G16B16A16_TYPELESS) {
                            StereoCopySpec mvSpec{};
                            mvSpec.leftSrc = slots_[0].verifiedMotionResource.Get();
                            mvSpec.leftSrcState = slots_[0].verifiedMotionState;
                            mvSpec.leftDesc = mvSpec.leftSrc->GetDesc();
                            mvSpec.rightSrc = slots_[1].verifiedMotionResource.Get();
                            mvSpec.rightSrcState = slots_[1].verifiedMotionState;
                            mvSpec.rightDesc = mvSpec.rightSrc->GetDesc();
                            mvSpec.dstSwapchainTex = dstMv;
                            mvSpec.dstSwapchainState = motionBinding->swapchainState;
                            mvSpec.dstDesc = dstMvDesc;
                            mvSpec.width = mvW;
                            mvSpec.height = mvH;
                            const bool distinctFromDepth =
                                mvSpec.leftSrc != specs[0].leftSrc &&
                                mvSpec.leftSrc != specs[0].rightSrc &&
                                mvSpec.leftSrc != specs[0].dstSwapchainTex &&
                                mvSpec.rightSrc != specs[0].leftSrc &&
                                mvSpec.rightSrc != specs[0].rightSrc &&
                                mvSpec.rightSrc != specs[0].dstSwapchainTex &&
                                mvSpec.dstSwapchainTex != specs[0].leftSrc &&
                                mvSpec.dstSwapchainTex != specs[0].rightSrc &&
                                mvSpec.dstSwapchainTex != specs[0].dstSwapchainTex &&
                                mvSpec.dstSwapchainTex != mvSpec.leftSrc &&
                                mvSpec.dstSwapchainTex != mvSpec.rightSrc;
                            if (distinctFromDepth && ValidateStereoCopySpec(mvSpec)) {
                                specs[1] = mvSpec;
                                specCount = 2u;
                                mvBatched = true;
                            }
                        }
                    }
                }

                depthCopied = !abortSession && CopyStereoPairsToSwapchains(
                    sessionQueue,
                    specs,
                    specCount,
                    producerFence,
                    producerFenceValue);
            }
        }
    }

    const XrResult relResult = depthReady ? depthBinding.release(depthBinding.swapchain, &relInfo)
                                          : XR_ERROR_RUNTIME_FAILURE;
    XrResult mvRel = XR_ERROR_RUNTIME_FAILURE;
    if (mvReady) {
        mvRel = motionBinding->release(motionBinding->swapchain, &relInfo);
    }
    if (abortSession || (depthReady && relResult != XR_SUCCESS) || (mvReady && mvRel != XR_SUCCESS))
        blockedSession_ = activeSession;
    if (!depthCopied || blockedSession_ == activeSession) {
        failClosedCount_++;
        return false;
    }

    openxr::D3D12ProjectionExtensions ext{};
    ext.ownerSession = activeSession;
    ext.frameDisplayTime = frame.displayTime;
    ext.depthImageReleasedForFrame = true;
    ext.enableDepthLayer = true;
    ext.depthSwapchain = depthBinding.swapchain;
    ext.depthRect = {{0, 0}, {static_cast<int32_t>(depthW), static_cast<int32_t>(depthH)}};
    for (uint32_t eye = 0; eye < 2; ++eye) {
        auto& d = ext.depth[eye];
        d.valid = 1u;
        d.target.width = depthW;
        d.target.height = depthH;
        d.target.arraySize = 1u;
        d.target.mipLevels = 1u;
        d.target.sampleCount = 1u;
        d.target.dxgiFormat = static_cast<uint32_t>(
            slots_[eye].snapshot.depthViewFormat != DXGI_FORMAT_UNKNOWN
                ? slots_[eye].snapshot.depthViewFormat
                : slots_[eye].snapshot.depthDesc.Format);
        d.calibration.nearMeters = slots_[eye].nearZ;
        d.calibration.farMeters = slots_[eye].farZ;
        d.calibration.worldScale = 1.0f;
        d.calibration.convention = slots_[eye].snapshot.depthReversedZ
                                       ? ugevr::depth::DepthConvention::ReversedOneToZero
                                       : ugevr::depth::DepthConvention::ForwardZeroToOne;
        d.sceneDrawCalls = slots_[eye].snapshot.depthSceneDraws;
    }

    if (mvBatched && mvRel == XR_SUCCESS) {
        ext.motionImageReleasedForFrame = true;
        ext.enableSpaceWarp = true;
        ext.motionSwapchain = motionBinding->swapchain;
        ext.motionRect = {{0, 0}, {static_cast<int32_t>(mvW), static_cast<int32_t>(mvH)}};
        ext.motion[0] = slots_[0].verifiedMotionDesc;
        ext.motion[1] = slots_[1].verifiedMotionDesc;
        ext.appSpaceDelta = *appSpaceDelta;
        spaceWarpSubmissions_++;
    }

    preparedExt_ = ext;
    preparedFrame_ = frame;
    preparedValid_ = true;
    framesPrepared_++;
    depthSubmissions_++;
    return true;
}

bool D3D12DepthMotionSubmitBridge::FillProjectionExtensions(
    const openxr::Frame& frame,
    openxr::D3D12ProjectionExtensions& out) const noexcept {
    out = {};
    if (!config_.enabled || !preparedValid_ ||
        preparedFrame_.generation != frame.generation || preparedFrame_.number != frame.number ||
        preparedExt_.frameDisplayTime != frame.displayTime) {
        return false;
    }
    out = preparedExt_;
    return true;
}

void D3D12DepthMotionSubmitBridge::RetireInternalCompleted() noexcept {
    if (!copyFence_ || inFlight_.empty()) return;
    const uint64_t completed = copyFence_->GetCompletedValue();
    if (completed == UINT64_MAX) return;
    size_t write = 0;
    for (size_t read = 0; read < inFlight_.size(); ++read) {
        if (inFlight_[read].fenceValue == UINT64_MAX || inFlight_[read].fenceValue > completed) {
            if (write != read) inFlight_[write] = std::move(inFlight_[read]);
            ++write;
        }
    }
    inFlight_.resize(write);
}

size_t D3D12DepthMotionSubmitBridge::RetireCompleted(uint64_t producerCompletedFenceValue) noexcept {
    size_t remaining = 0;
    remaining += captures_[0].RetireCompleted(producerCompletedFenceValue);
    remaining += captures_[1].RetireCompleted(producerCompletedFenceValue);
    RetireInternalCompleted();
    remaining += inFlight_.size();
    return remaining;
}

bool D3D12DepthMotionSubmitBridge::HasPendingOrQuarantinedWork() const noexcept {
    if (hasQuarantinedGpuWork_) return true;
    if (!copyFence_) return !inFlight_.empty();
    const uint64_t completed = copyFence_->GetCompletedValue();
    if (completed == UINT64_MAX) return !inFlight_.empty() || copyFenceValue_ > 0;
    for (const auto& entry : inFlight_) {
        if (entry.fenceValue == UINT64_MAX || entry.fenceValue > completed) return true;
    }
    for (const auto& slot : allocators_) {
        if (slot.allocator && (slot.fenceValue == UINT64_MAX || slot.fenceValue > completed)) return true;
    }
    return false;
}

bool D3D12DepthMotionSubmitBridge::DrainForShutdown(
    ID3D12CommandQueue* queue,
    uint32_t timeoutMs) noexcept {
    RetireInternalCompleted();
    if (!HasPendingOrQuarantinedWork()) {
        return true;
    }
    if (!queue || !copyFence_) {
        return false;
    }
    Microsoft::WRL::ComPtr<IUnknown> drainIdentity;
    if (FAILED(queue->QueryInterface(IID_PPV_ARGS(&drainIdentity))) || !drainIdentity) {
        return false;
    }
    if (submitQueueIdentity_ && drainIdentity.Get() != submitQueueIdentity_.Get()) {
        return false;
    }
    const uint64_t drainFence = copyFenceValue_ + 1;
    if (FAILED(queue->Signal(copyFence_.Get(), drainFence))) {
        return false;
    }
    copyFenceValue_ = drainFence;
    const uint64_t current = copyFence_->GetCompletedValue();
    if (current == UINT64_MAX) {
        return false;
    }
    if (current < drainFence) {
        HANDLE evt = CreateEventW(nullptr, FALSE, FALSE, nullptr);
        if (!evt) return false;
        const HRESULT hr = copyFence_->SetEventOnCompletion(drainFence, evt);
        DWORD waitResult = WAIT_FAILED;
        if (SUCCEEDED(hr)) {
            waitResult = WaitForSingleObject(evt, timeoutMs);
        }
        CloseHandle(evt);
        if (FAILED(hr) || waitResult != WAIT_OBJECT_0) {
            return false;
        }
        const uint64_t after = copyFence_->GetCompletedValue();
        if (after == UINT64_MAX || after < drainFence) {
            return false;
        }
    }

    hasQuarantinedGpuWork_ = false;
    submitQueueIdentity_.Reset();
    inFlight_.clear();
    for (auto& slot : allocators_) {
        slot.fenceValue = 0;
    }
    return true;
}

void D3D12DepthMotionSubmitBridge::ClearPrepared() noexcept {
    preparedValid_ = false;
    preparedFrame_ = {};
    preparedExt_ = {};
}

void D3D12DepthMotionSubmitBridge::Reset() noexcept {
    ClearPrepared();
    for (auto& slot : slots_) {
        slot = {};
    }
    captures_[0].Reset();
    captures_[1].Reset();
    RetireInternalCompleted();
}

DepthMotionSubmitDiagnostics D3D12DepthMotionSubmitBridge::Diagnostics() const noexcept {
    DepthMotionSubmitDiagnostics d{};
    d.enabled = config_.enabled;
    d.preparedForCurrentFrame = preparedValid_;
    d.depthReady = preparedValid_ && preparedExt_.enableDepthLayer && preparedExt_.depthImageReleasedForFrame;
    d.spaceWarpReady = preparedValid_ && preparedExt_.enableSpaceWarp && preparedExt_.motionImageReleasedForFrame;
    d.framesPrepared = framesPrepared_;
    d.depthSubmissions = depthSubmissions_;
    d.spaceWarpSubmissions = spaceWarpSubmissions_;
    d.failClosedCount = failClosedCount_;
    d.inFlightCopyResources = inFlight_.size();
    return d;
}

} // namespace ugevr::d3d12
