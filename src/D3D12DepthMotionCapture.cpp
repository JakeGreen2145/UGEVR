#include "D3D12DepthMotionCapture.h"
#include <algorithm>

namespace ugevr::d3d12 {

using Microsoft::WRL::ComPtr;

namespace {

constexpr bool IsFullscreenDraw(UINT vertexOrIndexCount, UINT instanceCount) noexcept {
    return instanceCount <= 1 && (vertexOrIndexCount == 3 || vertexOrIndexCount == 4 || vertexOrIndexCount == 6);
}

bool ValidateAndComputeMipDims(const D3D12_RESOURCE_DESC& desc, SubresourceSlice& slice) noexcept {
    if (slice.arraySize == 0 || slice.arraySize > 2) return false;
    if (slice.mipSlice >= desc.MipLevels) return false;
    if (slice.firstArraySlice + slice.arraySize > desc.DepthOrArraySize) return false;
    slice.width = static_cast<UINT>(std::max<UINT64>(1u, desc.Width >> slice.mipSlice));
    slice.height = std::max<UINT>(1u, desc.Height >> slice.mipSlice);
    return true;
}

bool ExtractRtvSlice(const D3D12_RESOURCE_DESC& resDesc, const D3D12_RENDER_TARGET_VIEW_DESC* desc, SubresourceSlice& out) noexcept {
    out = {};
    if (!desc) {
        out.mipSlice = 0;
        out.firstArraySlice = 0;
        out.arraySize = resDesc.DepthOrArraySize;
        return ValidateAndComputeMipDims(resDesc, out);
    }
    switch (desc->ViewDimension) {
    case D3D12_RTV_DIMENSION_TEXTURE2D:
        out.mipSlice = desc->Texture2D.MipSlice;
        out.firstArraySlice = 0;
        out.arraySize = 1;
        break;
    case D3D12_RTV_DIMENSION_TEXTURE2DARRAY:
        out.mipSlice = desc->Texture2DArray.MipSlice;
        out.firstArraySlice = desc->Texture2DArray.FirstArraySlice;
        out.arraySize = desc->Texture2DArray.ArraySize;
        break;
    case D3D12_RTV_DIMENSION_TEXTURE2DMS:
        out.mipSlice = 0;
        out.firstArraySlice = 0;
        out.arraySize = 1;
        break;
    case D3D12_RTV_DIMENSION_TEXTURE2DMSARRAY:
        out.mipSlice = 0;
        out.firstArraySlice = desc->Texture2DMSArray.FirstArraySlice;
        out.arraySize = desc->Texture2DMSArray.ArraySize;
        break;
    default:
        return false;
    }
    return ValidateAndComputeMipDims(resDesc, out);
}

bool ExtractDsvSlice(const D3D12_RESOURCE_DESC& resDesc, const D3D12_DEPTH_STENCIL_VIEW_DESC* desc, SubresourceSlice& out) noexcept {
    out = {};
    if (!desc) {
        out.mipSlice = 0;
        out.firstArraySlice = 0;
        out.arraySize = resDesc.DepthOrArraySize;
        return ValidateAndComputeMipDims(resDesc, out);
    }
    switch (desc->ViewDimension) {
    case D3D12_DSV_DIMENSION_TEXTURE2D:
        out.mipSlice = desc->Texture2D.MipSlice;
        out.firstArraySlice = 0;
        out.arraySize = 1;
        break;
    case D3D12_DSV_DIMENSION_TEXTURE2DARRAY:
        out.mipSlice = desc->Texture2DArray.MipSlice;
        out.firstArraySlice = desc->Texture2DArray.FirstArraySlice;
        out.arraySize = desc->Texture2DArray.ArraySize;
        break;
    case D3D12_DSV_DIMENSION_TEXTURE2DMS:
        out.mipSlice = 0;
        out.firstArraySlice = 0;
        out.arraySize = 1;
        break;
    case D3D12_DSV_DIMENSION_TEXTURE2DMSARRAY:
        out.mipSlice = 0;
        out.firstArraySlice = desc->Texture2DMSArray.FirstArraySlice;
        out.arraySize = desc->Texture2DMSArray.ArraySize;
        break;
    default:
        return false;
    }
    return ValidateAndComputeMipDims(resDesc, out);
}

} // namespace

D3D12DepthMotionCapture::D3D12DepthMotionCapture(
    ID3D12Device* device,
    const DepthMotionCaptureConfig& config) noexcept
    : device_(device), config_(config) {
    if (device_) {
        rtvIncrement_ = device_->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_RTV);
    }
}

void D3D12DepthMotionCapture::Configure(const DepthMotionCaptureConfig& config) noexcept {
    config_ = config;
}

void D3D12DepthMotionCapture::ClearEyeState() noexcept {
    for (size_t i = 0; i < depthCount_; ++i) depthEntries_[i] = {};
    depthCount_ = 0;
    for (size_t i = 0; i < motionCount_; ++i) motionEntries_[i] = {};
    motionCount_ = 0;
    for (uint32_t i = 0; i < boundMotionRtvCount_; ++i) {
        boundMotionRtvs_[i] = {};
        boundMotionEntryIndices_[i] = kUnresolvedCandidate;
    }
    boundMotionRtvCount_ = 0;
    boundRtvCount_ = 0;
    boundDepthIndex_ = kNoCandidate;
    boundDepthCookie_ = 0;
    lastBoundDsvPtr_ = 0;
    earlyDepthSnapshotted_ = false;
    earlyDepthCookie_ = 0;
    eyeCopiedResources_.clear();
    for (ID3D12Resource* res : deferredStateEvictions_) {
        resourceStates_.erase(res);
    }
    deferredStateEvictions_.clear();
}

void D3D12DepthMotionCapture::Reset() noexcept {
    inEye_ = false;
    ClearEyeState();
    rtvTable_.clear();
    dsvTable_.clear();
    resourceStates_.clear();
    inFlightResources_.clear();
    for (int i = 0; i < 2; ++i) {
        depthSnapshot_[i].Reset();
        depthSnapshotDesc_[i] = {};
        motionSnapshot_[i].Reset();
        motionSnapshotDesc_[i] = {};
        prevWinningDepth_[i] = 0;
        prevWinningMotion_[i] = 0;
    }
}

uintptr_t D3D12DepthMotionCapture::EntryCookie(const ID3D12Resource* res, const SubresourceSlice& slice) noexcept {
    const auto base = reinterpret_cast<uintptr_t>(res);
    const uintptr_t mix = (static_cast<uintptr_t>(slice.mipSlice) << 16) ^
                          (static_cast<uintptr_t>(slice.firstArraySlice) << 4) ^
                          static_cast<uintptr_t>(slice.arraySize);
    return base ^ (mix * 0x9E3779B9u);
}

bool D3D12DepthMotionCapture::IsDepthFormat(DXGI_FORMAT fmt) noexcept {
    switch (fmt) {
    case DXGI_FORMAT_R16_TYPELESS:
    case DXGI_FORMAT_D16_UNORM:
    case DXGI_FORMAT_R24G8_TYPELESS:
    case DXGI_FORMAT_D24_UNORM_S8_UINT:
    case DXGI_FORMAT_R32_TYPELESS:
    case DXGI_FORMAT_D32_FLOAT:
    case DXGI_FORMAT_R32G8X24_TYPELESS:
    case DXGI_FORMAT_D32_FLOAT_S8X24_UINT:
        return true;
    default:
        return false;
    }
}

bool D3D12DepthMotionCapture::IsDedicatedTwoChannelMotion(DXGI_FORMAT fmt) noexcept {
    switch (fmt) {
    case DXGI_FORMAT_R16G16_FLOAT:
    case DXGI_FORMAT_R32G32_FLOAT:
    case DXGI_FORMAT_R16G16_SNORM:
        return true;
    default:
        return false;
    }
}

bool D3D12DepthMotionCapture::IsMotionFormat(DXGI_FORMAT fmt) noexcept {
    return IsDedicatedTwoChannelMotion(fmt) || fmt == DXGI_FORMAT_R16G16B16A16_FLOAT;
}

bool D3D12DepthMotionCapture::IsSquarePowerOfTwo(uint64_t w, uint32_t h) noexcept {
    return w > 0 && w == h && (w & (w - 1)) == 0;
}

bool D3D12DepthMotionCapture::MatchesEyeResolution(uint64_t w, uint32_t h) const noexcept {
    if (w < config_.minSceneDimension || h < config_.minSceneDimension) return false;
    if (config_.expectedWidth == 0 || config_.expectedHeight == 0) return true;
    return w == config_.expectedWidth && h == config_.expectedHeight;
}

bool D3D12DepthMotionCapture::MatchesHalfEyeResolution(uint64_t w, uint32_t h) const noexcept {
    if (!config_.allowHalfResMotionVectors) return false;
    if (config_.expectedWidth == 0 || config_.expectedHeight == 0) return false;
    const uint32_t halfW = (config_.expectedWidth + 1u) / 2u;
    const uint32_t halfH = (config_.expectedHeight + 1u) / 2u;
    return (w == halfW || w == config_.expectedWidth / 2u) &&
           (h == halfH || h == config_.expectedHeight / 2u);
}

bool D3D12DepthMotionCapture::IsLikelyShadowMap(
    const D3D12_RESOURCE_DESC& desc,
    const SubresourceSlice& slice,
    uint32_t rtvCount) const noexcept {
    if (rtvCount != 0) return false;
    if (desc.DepthOrArraySize >= 4 && slice.arraySize >= 4) return true;
    if (config_.expectedWidth > 0 && config_.expectedHeight > 0 &&
        slice.width == config_.expectedWidth && slice.height == config_.expectedHeight) {
        return false;
    }
    return IsSquarePowerOfTwo(slice.width, slice.height);
}

void D3D12DepthMotionCapture::OnCreateRenderTargetView(
    ID3D12Resource* resource,
    const D3D12_RENDER_TARGET_VIEW_DESC* desc,
    D3D12_CPU_DESCRIPTOR_HANDLE destDescriptor) noexcept {
    if (!destDescriptor.ptr) return;
    if (!resource) {
        rtvTable_.erase(destDescriptor.ptr);
        return;
    }
    const auto resDesc = resource->GetDesc();
    SubresourceSlice slice{};
    if (resDesc.Dimension != D3D12_RESOURCE_DIMENSION_TEXTURE2D || !ExtractRtvSlice(resDesc, desc, slice)) {
        rtvTable_.erase(destDescriptor.ptr);
        return;
    }
    DescriptorBinding binding{};
    binding.resource = resource;
    binding.desc = resDesc;
    binding.slice = slice;
    binding.viewFormat = (desc && desc->Format != DXGI_FORMAT_UNKNOWN) ? desc->Format : resDesc.Format;
    rtvTable_[destDescriptor.ptr] = binding;
}

void D3D12DepthMotionCapture::OnCreateDepthStencilView(
    ID3D12Resource* resource,
    const D3D12_DEPTH_STENCIL_VIEW_DESC* desc,
    D3D12_CPU_DESCRIPTOR_HANDLE destDescriptor) noexcept {
    if (!destDescriptor.ptr) return;
    if (destDescriptor.ptr == lastBoundDsvPtr_) {
        lastBoundDsvPtr_ = 0;
    }
    if (!resource) {
        dsvTable_.erase(destDescriptor.ptr);
        return;
    }
    const auto resDesc = resource->GetDesc();
    SubresourceSlice slice{};
    if (resDesc.Dimension != D3D12_RESOURCE_DIMENSION_TEXTURE2D || !ExtractDsvSlice(resDesc, desc, slice)) {
        dsvTable_.erase(destDescriptor.ptr);
        return;
    }
    DescriptorBinding binding{};
    binding.resource = resource;
    binding.desc = resDesc;
    binding.slice = slice;
    binding.viewFormat = (desc && desc->Format != DXGI_FORMAT_UNKNOWN) ? desc->Format : resDesc.Format;
    dsvTable_[destDescriptor.ptr] = binding;
}

void D3D12DepthMotionCapture::OnCreateResourceState(
    ID3D12Resource* resource,
    D3D12_RESOURCE_STATES initialState) noexcept {
    if (!resource) return;
    auto& entry = resourceStates_[resource];
    entry.hasDefault = true;
    entry.defaultState = {initialState, false};
    entry.ClearSubresources();
}

void D3D12DepthMotionCapture::OnDestroyResource(ID3D12Resource* resource) noexcept {
    if (!resource) return;
    for (auto it = rtvTable_.begin(); it != rtvTable_.end(); ) {
        if (it->second.resource == resource) it = rtvTable_.erase(it);
        else ++it;
    }
    for (auto it = dsvTable_.begin(); it != dsvTable_.end(); ) {
        if (it->second.resource == resource) {
            if (it->first == lastBoundDsvPtr_) lastBoundDsvPtr_ = 0;
            it = dsvTable_.erase(it);
        } else {
            ++it;
        }
    }
    if (inEye_) {
        deferredStateEvictions_.push_back(resource);
        return;
    }
    resourceStates_.erase(resource);
}

void D3D12DepthMotionCapture::BeginEye(uint64_t frameNumber, uint32_t eyeIndex) noexcept {
    ClearEyeState();
    frameNumber_ = frameNumber;
    eyeIndex_ = eyeIndex & 1u;
    inEye_ = true;
}

void D3D12DepthMotionCapture::OnResourceBarriers(UINT numBarriers, const D3D12_RESOURCE_BARRIER* barriers) noexcept {
    if (!barriers) return;
    ID3D12Resource* lastRes = nullptr;
    ResourceStateEntry* lastEntry = nullptr;
    for (UINT i = 0; i < numBarriers; ++i) {
        const auto& b = barriers[i];
        if (b.Type != D3D12_RESOURCE_BARRIER_TYPE_TRANSITION || !b.Transition.pResource) continue;
        ID3D12Resource* res = b.Transition.pResource;
        const bool beginOnly = (b.Flags & D3D12_RESOURCE_BARRIER_FLAG_BEGIN_ONLY) != 0;

        ResourceStateEntry* entryPtr = (res == lastRes) ? lastEntry : nullptr;
        if (!entryPtr) {
            entryPtr = &resourceStates_[res];
            lastRes = res;
            lastEntry = entryPtr;
        }
        auto& entry = *entryPtr;
        if (b.Transition.Subresource == D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES) {
            entry.hasDefault = true;
            if (beginOnly) {
                entry.defaultState = {b.Transition.StateBefore, true};
                entry.MarkAllSplitPending();
            } else {
                entry.defaultState = {b.Transition.StateAfter, false};
                entry.ClearSubresources();
            }
        } else {
            const TrackedState next{
                beginOnly ? b.Transition.StateBefore : b.Transition.StateAfter,
                beginOnly
            };
            entry.SetSubresource(b.Transition.Subresource, next);
        }
    }
}

bool D3D12DepthMotionCapture::TryGetSubresourceState(
    ID3D12Resource* resource,
    uint32_t subresource,
    D3D12_RESOURCE_STATES& outState) const noexcept {
    if (!resource) return false;
    const auto it = resourceStates_.find(resource);
    if (it == resourceStates_.end()) return false;
    const auto& entry = it->second;
    if (const auto* sub = entry.FindSubresource(subresource)) {
        if (sub->tracked.splitPending) return false;
        outState = sub->tracked.state;
        return true;
    }
    if (entry.hasDefault) {
        if (entry.defaultState.splitPending) return false;
        outState = entry.defaultState.state;
        return true;
    }
    return false;
}

int32_t D3D12DepthMotionCapture::FindOrAddDepthIndex(
    const DescriptorBinding& binding) noexcept {
    if (!binding.resource) return kNoCandidate;
    if (!IsDepthFormat(binding.desc.Format) && !IsDepthFormat(binding.viewFormat)) return kNoCandidate;
    if (binding.slice.arraySize == 0 || binding.slice.arraySize > 2) return kNoCandidate;

    for (size_t i = 0; i < depthCount_; ++i) {
        if (depthEntries_[i].resource.Get() == binding.resource && depthEntries_[i].slice == binding.slice) {
            depthEntries_[i].desc = binding.desc;
            depthEntries_[i].viewFormat = binding.viewFormat;
            return static_cast<int32_t>(i);
        }
    }
    if (depthCount_ >= kMaxCandidates) return kNoCandidate;
    const size_t idx = depthCount_++;
    auto& slot = depthEntries_[idx];
    slot = {};
    slot.resource = binding.resource; // AddRef via ComPtr; released in EndEye/Reset.
    slot.desc = binding.desc;
    slot.slice = binding.slice;
    slot.viewFormat = binding.viewFormat;
    return static_cast<int32_t>(idx);
}

int32_t D3D12DepthMotionCapture::FindOrAddMotionIndex(
    const RetainedBinding& binding) noexcept {
    if (!binding.resource) return kNoCandidate;
    const DXGI_FORMAT fmt = binding.viewFormat != DXGI_FORMAT_UNKNOWN ? binding.viewFormat : binding.desc.Format;
    if (!IsMotionFormat(fmt)) return kNoCandidate;
    if (binding.slice.arraySize == 0 || binding.slice.arraySize > 2) return kNoCandidate;

    for (size_t i = 0; i < motionCount_; ++i) {
        if (motionEntries_[i].resource.Get() == binding.resource.Get() && motionEntries_[i].slice == binding.slice) {
            motionEntries_[i].desc = binding.desc;
            motionEntries_[i].viewFormat = fmt;
            return static_cast<int32_t>(i);
        }
    }
    if (motionCount_ >= kMaxCandidates) return kNoCandidate;
    const size_t idx = motionCount_++;
    auto& slot = motionEntries_[idx];
    slot = {};
    slot.resource = binding.resource; // AddRef via ComPtr; released in EndEye/Reset.
    slot.desc = binding.desc;
    slot.slice = binding.slice;
    slot.viewFormat = fmt;
    slot.dedicatedTwoChannel = IsDedicatedTwoChannelMotion(fmt);
    return static_cast<int32_t>(idx);
}

void D3D12DepthMotionCapture::OnOMSetRenderTargets(
    UINT numRtvDescriptors,
    const D3D12_CPU_DESCRIPTOR_HANDLE* rtvDescriptors,
    BOOL rtsSingleHandleToDescriptorRange,
    const D3D12_CPU_DESCRIPTOR_HANDLE* dsvDescriptor) noexcept {
    if (!inEye_) return;

    for (uint32_t i = 0; i < boundMotionRtvCount_; ++i) {
        boundMotionRtvs_[i] = {};
        boundMotionEntryIndices_[i] = kUnresolvedCandidate;
    }
    boundMotionRtvCount_ = 0;
    boundRtvCount_ = 0;
    const UINT count = std::min<UINT>(numRtvDescriptors, static_cast<UINT>(kMaxBoundRtvs));
    if (rtvDescriptors) {
        for (UINT i = 0; i < count; ++i) {
            const SIZE_T ptr = rtsSingleHandleToDescriptorRange
                ? (rtvDescriptors[0].ptr + static_cast<SIZE_T>(i) * rtvIncrement_)
                : rtvDescriptors[i].ptr;
            auto it = rtvTable_.find(ptr);
            if (it != rtvTable_.end()) {
                boundRtvCount_++;
                const DXGI_FORMAT fmt = it->second.viewFormat != DXGI_FORMAT_UNKNOWN
                    ? it->second.viewFormat
                    : it->second.desc.Format;
                if (IsMotionFormat(fmt)) {
                    auto& dst = boundMotionRtvs_[boundMotionRtvCount_];
                    dst.resource = it->second.resource;
                    dst.desc = it->second.desc;
                    dst.slice = it->second.slice;
                    dst.viewFormat = fmt;
                    boundMotionEntryIndices_[boundMotionRtvCount_] = kUnresolvedCandidate;
                    boundMotionRtvCount_++;
                }
            }
        }
    }

    const SIZE_T dsvPtr = dsvDescriptor ? dsvDescriptor->ptr : 0;
    if (dsvPtr == 0) {
        boundDepthIndex_ = kNoCandidate;
        boundDepthCookie_ = 0;
        lastBoundDsvPtr_ = 0;
    } else if (dsvPtr != lastBoundDsvPtr_) {
        boundDepthIndex_ = kNoCandidate;
        boundDepthCookie_ = 0;
        auto it = dsvTable_.find(dsvPtr);
        if (it != dsvTable_.end()) {
            boundDepthIndex_ = FindOrAddDepthIndex(it->second);
            boundDepthCookie_ = it->second.resource
                ? EntryCookie(it->second.resource, it->second.slice)
                : 0;
        }
        lastBoundDsvPtr_ = dsvPtr;
    }
}

bool D3D12DepthMotionCapture::EnsureSnapshotResource(
    const D3D12_RESOURCE_DESC& sourceDesc,
    const SubresourceSlice& slice,
    ComPtr<ID3D12Resource>& cache,
    D3D12_RESOURCE_DESC& cacheDesc) noexcept {
    if (!device_) return false;
    if (cache &&
        cacheDesc.Width == slice.width &&
        cacheDesc.Height == slice.height &&
        cacheDesc.Format == sourceDesc.Format &&
        cacheDesc.DepthOrArraySize == slice.arraySize &&
        cacheDesc.SampleDesc.Count == sourceDesc.SampleDesc.Count &&
        cacheDesc.SampleDesc.Quality == sourceDesc.SampleDesc.Quality) {
        return true;
    }

    D3D12_HEAP_PROPERTIES heap{};
    heap.Type = D3D12_HEAP_TYPE_DEFAULT;

    D3D12_RESOURCE_DESC desc{};
    desc.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D;
    desc.Width = slice.width;
    desc.Height = slice.height;
    desc.DepthOrArraySize = static_cast<UINT16>(slice.arraySize);
    desc.MipLevels = 1;
    desc.Format = sourceDesc.Format;
    desc.SampleDesc = sourceDesc.SampleDesc;
    desc.Layout = D3D12_TEXTURE_LAYOUT_UNKNOWN;
    desc.Flags = D3D12_RESOURCE_FLAG_NONE;

    ComPtr<ID3D12Resource> created;
    if (FAILED(device_->CreateCommittedResource(
            &heap, D3D12_HEAP_FLAG_NONE, &desc, D3D12_RESOURCE_STATE_COPY_DEST,
            nullptr, IID_PPV_ARGS(&created))) || !created) {
        return false;
    }
    cache = created;
    cacheDesc = desc;
    return true;
}

bool D3D12DepthMotionCapture::RecordSnapshotCopy(
    ID3D12GraphicsCommandList* cmdList,
    ID3D12Resource* source,
    const D3D12_RESOURCE_DESC& sourceDesc,
    const SubresourceSlice& slice,
    ComPtr<ID3D12Resource>& cache,
    D3D12_RESOURCE_DESC& cacheDesc) noexcept {
    if (!cmdList || !source || !device_) return false;
    if (slice.arraySize == 0 || slice.arraySize > 2) return false;
    if (FAILED(device_->GetDeviceRemovedReason())) return false;

    // Validate all bound subresources have a known, non-split-pending state BEFORE
    // allocating snapshot storage or emitting any resource barriers.
    D3D12_RESOURCE_STATES states[2]{};
    UINT srcSubs[2]{};
    for (UINT i = 0; i < slice.arraySize; ++i) {
        srcSubs[i] = slice.mipSlice + (slice.firstArraySlice + i) * sourceDesc.MipLevels;
        if (!TryGetSubresourceState(source, srcSubs[i], states[i])) {
            return false;
        }
    }

    if (!EnsureSnapshotResource(sourceDesc, slice, cache, cacheDesc)) return false;

    D3D12_RESOURCE_BARRIER toCopyBarriers[2]{};
    D3D12_RESOURCE_BARRIER restoreBarriers[2]{};
    UINT barrierCount = 0;
    for (UINT i = 0; i < slice.arraySize; ++i) {
        const D3D12_RESOURCE_STATES currentState = states[i];
        if (currentState != D3D12_RESOURCE_STATE_COPY_SOURCE) {
            auto& toCopy = toCopyBarriers[barrierCount];
            toCopy.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
            toCopy.Transition.pResource = source;
            toCopy.Transition.Subresource = srcSubs[i];
            toCopy.Transition.StateBefore = currentState;
            toCopy.Transition.StateAfter = D3D12_RESOURCE_STATE_COPY_SOURCE;

            auto& restore = restoreBarriers[barrierCount];
            restore.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
            restore.Transition.pResource = source;
            restore.Transition.Subresource = srcSubs[i];
            restore.Transition.StateBefore = D3D12_RESOURCE_STATE_COPY_SOURCE;
            restore.Transition.StateAfter = currentState;
            barrierCount++;
        }
    }

    if (barrierCount > 0) {
        cmdList->ResourceBarrier(barrierCount, toCopyBarriers);
    }

    for (UINT i = 0; i < slice.arraySize; ++i) {
        D3D12_TEXTURE_COPY_LOCATION dst{};
        dst.pResource = cache.Get();
        dst.Type = D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;
        dst.SubresourceIndex = i;

        D3D12_TEXTURE_COPY_LOCATION src{};
        src.pResource = source;
        src.Type = D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;
        src.SubresourceIndex = srcSubs[i];
        cmdList->CopyTextureRegion(&dst, 0, 0, 0, &src, nullptr);
    }

    if (barrierCount > 0) {
        cmdList->ResourceBarrier(barrierCount, restoreBarriers);
    }

    if (FAILED(device_->GetDeviceRemovedReason())) return false;
    // Retain BOTH source and destination resources for the recorded GPU copy so
    // neither can be freed while the command list is still in flight (even if a
    // later eye resizes/replaces the cached destination snapshot texture).
    eyeCopiedResources_.emplace_back(source);
    eyeCopiedResources_.emplace_back(cache);
    return true;
}

void D3D12DepthMotionCapture::OnClearDepthStencilView(
    ID3D12GraphicsCommandList* cmdList,
    D3D12_CPU_DESCRIPTOR_HANDLE dsv,
    D3D12_CLEAR_FLAGS clearFlags,
    FLOAT depth) noexcept {
    if (!inEye_ || !dsv.ptr || !(clearFlags & D3D12_CLEAR_FLAG_DEPTH)) return;

    int32_t entryIndex = kNoCandidate;
    if (dsv.ptr == lastBoundDsvPtr_ &&
        boundDepthIndex_ >= 0 &&
        static_cast<size_t>(boundDepthIndex_) < depthCount_) {
        entryIndex = boundDepthIndex_;
    } else {
        auto it = dsvTable_.find(dsv.ptr);
        if (it == dsvTable_.end()) return;
        entryIndex = FindOrAddDepthIndex(it->second);
    }
    if (entryIndex < 0) return;
    auto* entry = &depthEntries_[static_cast<size_t>(entryIndex)];

    if (config_.captureDepth &&
        !earlyDepthSnapshotted_ &&
        entry->sceneDraws >= config_.minSceneDrawCalls &&
        entry->colorBoundDraws > 0 &&
        MatchesEyeResolution(entry->slice.width, entry->slice.height)) {
        if (RecordSnapshotCopy(cmdList, entry->resource.Get(), entry->desc, entry->slice,
                               depthSnapshot_[eyeIndex_], depthSnapshotDesc_[eyeIndex_])) {
            earlyDepthSnapshotted_ = true;
            earlyDepthCookie_ = EntryCookie(entry->resource.Get(), entry->slice);
            entry->snapshottedBeforeClear = true;
        }
    }

    entry->clearCount++;
    if (depth <= 0.01f) entry->reverseVotes += 2;
    else if (depth >= 0.99f) entry->forwardVotes += 2;
}

void D3D12DepthMotionCapture::OnDraw(UINT vertexOrIndexCount, UINT instanceCount) noexcept {
    if (!inEye_ || vertexOrIndexCount == 0 || instanceCount == 0) return;
    const bool fullscreen = IsFullscreenDraw(vertexOrIndexCount, instanceCount);

    if (boundDepthIndex_ >= 0) {
        auto& entry = depthEntries_[static_cast<size_t>(boundDepthIndex_)];
        if (!fullscreen) entry.sceneDraws++;
        if (boundRtvCount_ > 0) entry.colorBoundDraws++;
    }

    for (uint32_t i = 0; i < boundMotionRtvCount_; ++i) {
        int32_t idx = boundMotionEntryIndices_[i];
        if (idx == kUnresolvedCandidate) {
            idx = FindOrAddMotionIndex(boundMotionRtvs_[i]);
            boundMotionEntryIndices_[i] = idx;
        }
        if (idx >= 0) {
            auto& motion = motionEntries_[static_cast<size_t>(idx)];
            motion.draws++;
            if (fullscreen) motion.fullscreenDraws++;
            if (boundRtvCount_ == 1) motion.singleRtvDraws++;
            else motion.mrtDraws++;
            if (boundDepthCookie_) motion.pairedDepthCookie = boundDepthCookie_;
        }
    }
}

uint32_t D3D12DepthMotionCapture::ScoreDepth(const DepthEntry& e) const noexcept {
    if (e.slice.width < config_.minSceneDimension || e.slice.height < config_.minSceneDimension)
        return 0;
    if (e.sceneDraws < config_.minSceneDrawCalls)
        return 0;
    if (e.colorBoundDraws == 0 && IsLikelyShadowMap(e.desc, e.slice, 0))
        return 0;

    uint32_t score = 0;
    if (config_.expectedWidth > 0 && config_.expectedHeight > 0) {
        score += (e.slice.width == config_.expectedWidth && e.slice.height == config_.expectedHeight) ? 1000u : 50u;
    } else {
        score += 400u;
    }
    if (e.colorBoundDraws > 0) score += 300u;
    score += std::min<uint32_t>(e.sceneDraws * 5u, 400u);
    if (EntryCookie(e.resource.Get(), e.slice) == prevWinningDepth_[eyeIndex_]) score += 150u;
    return score;
}

uint32_t D3D12DepthMotionCapture::ScoreMotion(const MotionEntry& e, uintptr_t winningDepthCookie) const noexcept {
    if (e.draws == 0) return 0;
    const bool exactRes = MatchesEyeResolution(e.slice.width, e.slice.height);
    const bool halfRes = MatchesHalfEyeResolution(e.slice.width, e.slice.height);
    if (config_.expectedWidth > 0 && config_.expectedHeight > 0 && !exactRes && !halfRes)
        return 0;
    if (!e.dedicatedTwoChannel && (e.singleRtvDraws == 0 || e.mrtDraws > 0 || e.fullscreenDraws == 0))
        return 0;

    uint32_t score = exactRes ? 600u : 450u;
    score += e.dedicatedTwoChannel ? 1000u : 100u;
    if (e.singleRtvDraws > 0) score += 250u;
    if (e.fullscreenDraws > 0) score += 200u;
    if (winningDepthCookie && e.pairedDepthCookie == winningDepthCookie) score += 350u;
    if (EntryCookie(e.resource.Get(), e.slice) == prevWinningMotion_[eyeIndex_]) score += 150u;
    return score;
}

CapturedD3D12Snapshot D3D12DepthMotionCapture::EndEye(
    ID3D12GraphicsCommandList* cmdList,
    uint64_t completionFenceValue) noexcept {
    CapturedD3D12Snapshot snapshot{};
    if (!inEye_) return snapshot;
    if (completionFenceValue == 0) {
        // Reject zero fence value so RetireCompleted(0) can never release a pending copy.
        // If an early pre-clear copy was already recorded, keep its resources pinned
        // until explicit Reset() (UINT64_MAX).
        for (auto& copied : eyeCopiedResources_) {
            if (copied) {
                inFlightResources_.push_back(InFlightResource{UINT64_MAX, std::move(copied)});
            }
        }
        inEye_ = false;
        ClearEyeState();
        return snapshot;
    }

    const DepthEntry* bestDepth = nullptr;
    uint32_t bestDepthScore = 0;
    for (size_t i = 0; i < depthCount_; ++i) {
        const uint32_t s = ScoreDepth(depthEntries_[i]);
        if (s > bestDepthScore) {
            bestDepthScore = s;
            bestDepth = &depthEntries_[i];
        }
    }

    uintptr_t winningDepthCookie = 0;
    if (config_.captureDepth && bestDepth) {
        winningDepthCookie = EntryCookie(bestDepth->resource.Get(), bestDepth->slice);
        const bool alreadyCopied = earlyDepthSnapshotted_ && earlyDepthCookie_ == winningDepthCookie;
        bool ok = alreadyCopied;
        if (!ok) {
            ok = RecordSnapshotCopy(cmdList, bestDepth->resource.Get(), bestDepth->desc, bestDepth->slice,
                                    depthSnapshot_[eyeIndex_], depthSnapshotDesc_[eyeIndex_]);
        }
        if (ok) {
            snapshot.depthResource = depthSnapshot_[eyeIndex_];
            snapshot.depthDesc = depthSnapshotDesc_[eyeIndex_];
            snapshot.depthSubresource = bestDepth->slice;
            snapshot.depthViewFormat = bestDepth->viewFormat;
            snapshot.depthReversedZ = bestDepth->reverseVotes > bestDepth->forwardVotes;
            snapshot.depthSceneDraws = bestDepth->sceneDraws;
            snapshot.depthCapturedBeforeClear = alreadyCopied;
            prevWinningDepth_[eyeIndex_] = winningDepthCookie;
        }
    }

    const MotionEntry* bestMotion = nullptr;
    uint32_t bestMotionScore = 0;
    for (size_t i = 0; i < motionCount_; ++i) {
        const uint32_t s = ScoreMotion(motionEntries_[i], winningDepthCookie);
        if (s > bestMotionScore) {
            bestMotionScore = s;
            bestMotion = &motionEntries_[i];
        }
    }

    if (config_.captureMotionVectors && bestMotion) {
        if (RecordSnapshotCopy(cmdList, bestMotion->resource.Get(), bestMotion->desc, bestMotion->slice,
                               motionSnapshot_[eyeIndex_], motionSnapshotDesc_[eyeIndex_])) {
            snapshot.motionVectorResource = motionSnapshot_[eyeIndex_];
            snapshot.motionDesc = motionSnapshotDesc_[eyeIndex_];
            snapshot.motionSubresource = bestMotion->slice;
            snapshot.motionViewFormat = bestMotion->viewFormat;
            snapshot.motionDraws = bestMotion->draws;
            prevWinningMotion_[eyeIndex_] = EntryCookie(bestMotion->resource.Get(), bestMotion->slice);
        }
    }

    // Transfer ownership of all copied source & destination resources into the
    // GPU in-flight retirement queue so they remain alive through GPU execution.
    if (!eyeCopiedResources_.empty()) {
        inFlightResources_.reserve(inFlightResources_.size() + eyeCopiedResources_.size());
        for (auto& copied : eyeCopiedResources_) {
            if (copied) {
                inFlightResources_.push_back(InFlightResource{completionFenceValue, std::move(copied)});
            }
        }
        eyeCopiedResources_.clear();
    }

    inEye_ = false;
    ClearEyeState(); // Release non-copied per-eye candidate references.
    return snapshot;
}

size_t D3D12DepthMotionCapture::RetireCompleted(uint64_t completedFenceValue) noexcept {
    if (inFlightResources_.empty()) return 0;
    inFlightResources_.erase(
        std::remove_if(inFlightResources_.begin(), inFlightResources_.end(),
            [completedFenceValue](const InFlightResource& entry) {
                return entry.fenceValue <= completedFenceValue;
            }),
        inFlightResources_.end());
    return inFlightResources_.size();
}

} // namespace ugevr::d3d12
