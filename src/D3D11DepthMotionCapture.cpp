#include "D3D11DepthMotionCapture.h"
#include <algorithm>

namespace ugevr::d3d11 {

using Microsoft::WRL::ComPtr;

namespace {

bool ValidateAndComputeMipDims(const D3D11_TEXTURE2D_DESC& desc, SubresourceSlice& slice) noexcept {
    if (slice.arraySize == 0 || slice.arraySize > 2) return false;
    if (slice.mipSlice >= desc.MipLevels) return false;
    if (slice.firstArraySlice + slice.arraySize > desc.ArraySize) return false;
    slice.width = std::max<UINT>(1u, desc.Width >> slice.mipSlice);
    slice.height = std::max<UINT>(1u, desc.Height >> slice.mipSlice);
    return true;
}

bool ExtractDsvSliceFromDesc(const D3D11_DEPTH_STENCIL_VIEW_DESC& vd, SubresourceSlice& outSlice) noexcept {
    outSlice = {};
    switch (vd.ViewDimension) {
    case D3D11_DSV_DIMENSION_TEXTURE2D:
        outSlice.mipSlice = vd.Texture2D.MipSlice;
        outSlice.firstArraySlice = 0;
        outSlice.arraySize = 1;
        return true;
    case D3D11_DSV_DIMENSION_TEXTURE2DARRAY:
        outSlice.mipSlice = vd.Texture2DArray.MipSlice;
        outSlice.firstArraySlice = vd.Texture2DArray.FirstArraySlice;
        outSlice.arraySize = vd.Texture2DArray.ArraySize;
        return outSlice.arraySize >= 1 && outSlice.arraySize <= 2;
    case D3D11_DSV_DIMENSION_TEXTURE2DMS:
        outSlice.mipSlice = 0;
        outSlice.firstArraySlice = 0;
        outSlice.arraySize = 1;
        return true;
    case D3D11_DSV_DIMENSION_TEXTURE2DMSARRAY:
        outSlice.mipSlice = 0;
        outSlice.firstArraySlice = vd.Texture2DMSArray.FirstArraySlice;
        outSlice.arraySize = vd.Texture2DMSArray.ArraySize;
        return outSlice.arraySize >= 1 && outSlice.arraySize <= 2;
    default:
        return false;
    }
}

bool ExtractRtvSliceFromDesc(const D3D11_RENDER_TARGET_VIEW_DESC& vd, SubresourceSlice& outSlice) noexcept {
    outSlice = {};
    switch (vd.ViewDimension) {
    case D3D11_RTV_DIMENSION_TEXTURE2D:
        outSlice.mipSlice = vd.Texture2D.MipSlice;
        outSlice.firstArraySlice = 0;
        outSlice.arraySize = 1;
        return true;
    case D3D11_RTV_DIMENSION_TEXTURE2DARRAY:
        outSlice.mipSlice = vd.Texture2DArray.MipSlice;
        outSlice.firstArraySlice = vd.Texture2DArray.FirstArraySlice;
        outSlice.arraySize = vd.Texture2DArray.ArraySize;
        return outSlice.arraySize >= 1 && outSlice.arraySize <= 2;
    case D3D11_RTV_DIMENSION_TEXTURE2DMS:
        outSlice.mipSlice = 0;
        outSlice.firstArraySlice = 0;
        outSlice.arraySize = 1;
        return true;
    case D3D11_RTV_DIMENSION_TEXTURE2DMSARRAY:
        outSlice.mipSlice = 0;
        outSlice.firstArraySlice = vd.Texture2DMSArray.FirstArraySlice;
        outSlice.arraySize = vd.Texture2DMSArray.ArraySize;
        return outSlice.arraySize >= 1 && outSlice.arraySize <= 2;
    default:
        return false;
    }
}

bool ExtractDsvBinding(
    ID3D11DepthStencilView* dsv,
    ComPtr<ID3D11Texture2D>& outTex,
    D3D11_TEXTURE2D_DESC& outDesc,
    SubresourceSlice& outSlice) noexcept {
    if (!dsv) return false;
    D3D11_DEPTH_STENCIL_VIEW_DESC vd{};
    dsv->GetDesc(&vd);
    if (!ExtractDsvSliceFromDesc(vd, outSlice)) return false;

    ComPtr<ID3D11Resource> res;
    dsv->GetResource(&res);
    if (!res || FAILED(res.As(&outTex)) || !outTex) return false;
    outTex->GetDesc(&outDesc);
    return ValidateAndComputeMipDims(outDesc, outSlice);
}

bool ExtractRtvTextureFromView(
    ID3D11RenderTargetView* rtv,
    ComPtr<ID3D11Texture2D>& outTex,
    D3D11_TEXTURE2D_DESC& outDesc,
    SubresourceSlice& inOutSlice) noexcept {
    ComPtr<ID3D11Resource> res;
    rtv->GetResource(&res);
    if (!res || FAILED(res.As(&outTex)) || !outTex) return false;
    outTex->GetDesc(&outDesc);
    return ValidateAndComputeMipDims(outDesc, inOutSlice);
}

} // namespace

D3D11DepthMotionCapture::D3D11DepthMotionCapture(
    ID3D11Device* device,
    const DepthMotionCaptureConfig& config) noexcept
    : device_(device), config_(config) {}

void D3D11DepthMotionCapture::Configure(const DepthMotionCaptureConfig& config) noexcept {
    config_ = config;
}

void D3D11DepthMotionCapture::ClearEyeState() noexcept {
    for (size_t i = 0; i < depthCount_; ++i) depthEntries_[i] = {};
    depthCount_ = 0;
    for (size_t i = 0; i < motionCount_; ++i) motionEntries_[i] = {};
    motionCount_ = 0;
    for (uint32_t i = 0; i < boundMotionRtvCount_; ++i) boundMotionRtvs_[i] = {};
    boundRtvCount_ = 0;
    boundMotionRtvCount_ = 0;
    boundDsvView_.Reset();
    boundDsv_ = {};
    boundDepthIndex_ = kInvalidEntryIndex;
    boundDepthCookie_ = 0;
    boundDepthStencilState_.Reset();
    hasDepthFunc_ = false;
    earlyDepthSnapshotted_ = false;
    earlyDepthCookie_ = 0;
}

void D3D11DepthMotionCapture::Reset() noexcept {
    inEye_ = false;
    ClearEyeState();
    for (int i = 0; i < 2; ++i) {
        depthSnapshot_[i].Reset();
        depthSnapshotDesc_[i] = {};
        motionSnapshot_[i].Reset();
        motionSnapshotDesc_[i] = {};
        prevWinningDepth_[i] = 0;
        prevWinningMotion_[i] = 0;
    }
}

void D3D11DepthMotionCapture::BeginEye(uint64_t frameNumber, uint32_t eyeIndex) noexcept {
    ClearEyeState();
    frameNumber_ = frameNumber;
    eyeIndex_ = eyeIndex & 1u;
    inEye_ = true;
}

int32_t D3D11DepthMotionCapture::FindOrAddDepthIndex(const BoundView& view) noexcept {
    if (!depth::IsCaptureDepthFormat(view.desc.Format)) return kInvalidEntryIndex;
    return depth::TrackTarget(depthEntries_, depthCount_, view.resource.Get(), view.desc, view.slice);
}

bool D3D11DepthMotionCapture::EnsureSnapshotTexture(
    const D3D11_TEXTURE2D_DESC& sourceDesc,
    const SubresourceSlice& slice,
    ComPtr<ID3D11Texture2D>& cache,
    D3D11_TEXTURE2D_DESC& cacheDesc) noexcept {
    if (!device_) return false;
    if (cache &&
        cacheDesc.Width == slice.width &&
        cacheDesc.Height == slice.height &&
        cacheDesc.Format == sourceDesc.Format &&
        cacheDesc.ArraySize == slice.arraySize &&
        cacheDesc.SampleDesc.Count == sourceDesc.SampleDesc.Count &&
        cacheDesc.SampleDesc.Quality == sourceDesc.SampleDesc.Quality) {
        return true;
    }

    D3D11_TEXTURE2D_DESC desc{};
    desc.Width = slice.width;
    desc.Height = slice.height;
    desc.MipLevels = 1;
    desc.ArraySize = slice.arraySize;
    desc.Format = sourceDesc.Format;
    desc.SampleDesc = sourceDesc.SampleDesc;
    desc.Usage = D3D11_USAGE_DEFAULT;
    desc.BindFlags = 0;
    if (depth::IsCaptureDepthFormat(sourceDesc.Format)) {
        desc.BindFlags |= D3D11_BIND_DEPTH_STENCIL;
        if (sourceDesc.Format == DXGI_FORMAT_R32_TYPELESS ||
            sourceDesc.Format == DXGI_FORMAT_R24G8_TYPELESS ||
            sourceDesc.Format == DXGI_FORMAT_R32G8X24_TYPELESS ||
            sourceDesc.Format == DXGI_FORMAT_R16_TYPELESS) {
            desc.BindFlags |= D3D11_BIND_SHADER_RESOURCE;
        }
    } else {
        desc.BindFlags |= D3D11_BIND_SHADER_RESOURCE;
    }

    ComPtr<ID3D11Texture2D> created;
    if (FAILED(device_->CreateTexture2D(&desc, nullptr, &created)) || !created) return false;
    cache = created;
    cacheDesc = desc;
    return true;
}

bool D3D11DepthMotionCapture::CopyToSnapshot(
    ID3D11DeviceContext* context,
    ID3D11Texture2D* source,
    const D3D11_TEXTURE2D_DESC& sourceDesc,
    const SubresourceSlice& slice,
    ComPtr<ID3D11Texture2D>& cache,
    D3D11_TEXTURE2D_DESC& cacheDesc) noexcept {
    if (!context || !source || !device_) return false;
    if (FAILED(device_->GetDeviceRemovedReason())) return false;
    if (!EnsureSnapshotTexture(sourceDesc, slice, cache, cacheDesc)) return false;

    for (UINT i = 0; i < slice.arraySize; ++i) {
        const UINT srcSub = D3D11CalcSubresource(slice.mipSlice, slice.firstArraySlice + i, sourceDesc.MipLevels);
        const UINT dstSub = D3D11CalcSubresource(0, i, 1);
        context->CopySubresourceRegion(cache.Get(), dstSub, 0, 0, 0, source, srcSub, nullptr);
    }
    return SUCCEEDED(device_->GetDeviceRemovedReason());
}

void D3D11DepthMotionCapture::OnOMSetRenderTargets(
    ID3D11DeviceContext* /*context*/,
    UINT numViews,
    ID3D11RenderTargetView* const* rtvs,
    ID3D11DepthStencilView* dsv) noexcept {
    if (!inEye_) return;

    for (uint32_t i = 0; i < boundMotionRtvCount_; ++i) boundMotionRtvs_[i] = {};
    boundRtvCount_ = 0;
    boundMotionRtvCount_ = 0;
    const UINT count = std::min<UINT>(numViews, static_cast<UINT>(kMaxBoundRtvs));
    for (UINT i = 0; i < count; ++i) {
        if (!rtvs || !rtvs[i]) continue;
        D3D11_RENDER_TARGET_VIEW_DESC vd{};
        rtvs[i]->GetDesc(&vd);
        SubresourceSlice slice{};
        if (!ExtractRtvSliceFromDesc(vd, slice)) continue;

        // Fast path: non-motion-format 2D color RTVs (the vast majority of OMSetRenderTargets
        // bindings) only contribute to boundRtvCount_ and never need GetResource / QueryInterface
        // / ID3D11Texture2D::GetDesc / COM AddRef+Release.
        if (vd.Format != DXGI_FORMAT_UNKNOWN && !depth::IsMotionVectorFormat(vd.Format)) {
            ++boundRtvCount_;
            continue;
        }

        BoundView bv{};
        bv.slice = slice;
        if (ExtractRtvTextureFromView(rtvs[i], bv.resource, bv.desc, bv.slice)) {
            ++boundRtvCount_;
            if (depth::IsMotionVectorFormat(bv.desc.Format)) {
                boundMotionEntryIndices_[boundMotionRtvCount_] = kUnresolvedEntryIndex;
                boundMotionRtvs_[boundMotionRtvCount_++] = std::move(bv);
            }
        }
    }

    if (dsv != nullptr && dsv == boundDsvView_.Get()) {
        return;
    }

    boundDsvView_.Reset();
    boundDsv_ = {};
    boundDepthIndex_ = kInvalidEntryIndex;
    boundDepthCookie_ = 0;
    if (dsv) {
        BoundView bv{};
        if (ExtractDsvBinding(dsv, bv.resource, bv.desc, bv.slice)) {
            boundDsvView_ = dsv;
            boundDsv_ = std::move(bv);
            boundDepthCookie_ = EntryCookie(boundDsv_.resource.Get(), boundDsv_.slice);
            boundDepthIndex_ = FindOrAddDepthIndex(boundDsv_);
        }
    }
}

void D3D11DepthMotionCapture::OnOMSetDepthStencilState(ID3D11DepthStencilState* state) noexcept {
    if (!inEye_) return;
    if (!state) {
        boundDepthStencilState_.Reset();
        currentDepthFunc_ = D3D11_COMPARISON_LESS;
        hasDepthFunc_ = true;
        return;
    }
    if (state == boundDepthStencilState_.Get()) {
        return;
    }
    boundDepthStencilState_ = state;
    D3D11_DEPTH_STENCIL_DESC desc{};
    state->GetDesc(&desc);
    if (desc.DepthEnable) {
        currentDepthFunc_ = desc.DepthFunc;
        hasDepthFunc_ = true;
    }
}

void D3D11DepthMotionCapture::OnClearDepthStencilView(
    ID3D11DeviceContext* context,
    ID3D11DepthStencilView* dsv,
    UINT clearFlags,
    FLOAT depth) noexcept {
    if (!inEye_ || !dsv || !(clearFlags & D3D11_CLEAR_DEPTH)) return;

    int32_t index = boundDepthIndex_;
    if (dsv != boundDsvView_.Get() || index < 0) {
        BoundView view{};
        if (!ExtractDsvBinding(dsv, view.resource, view.desc, view.slice)) return;
        index = FindOrAddDepthIndex(view);
        if (index < 0) return;
    }

    auto* entry = &depthEntries_[static_cast<size_t>(index)];
    if (depth::ShouldCopyBeforeClear(config_, entry->slice, *entry, earlyDepthSnapshotted_)) {
        if (CopyToSnapshot(context, entry->resource.Get(), entry->desc, entry->slice,
                           depthSnapshot_[eyeIndex_], depthSnapshotDesc_[eyeIndex_])) {
            earlyDepthSnapshotted_ = true;
            earlyDepthCookie_ = EntryCookie(entry->resource.Get(), entry->slice);
        }
    }

    entry->RecordClear(depth);
}

void D3D11DepthMotionCapture::OnDraw(
    ID3D11DeviceContext* /*context*/,
    UINT vertexOrIndexCount,
    UINT instanceCount) noexcept {
    if (!inEye_ || vertexOrIndexCount == 0 || instanceCount == 0) return;
    const bool fullscreen = depth::IsFullscreenDraw(vertexOrIndexCount, instanceCount);

    if (boundDepthIndex_ >= 0 && static_cast<size_t>(boundDepthIndex_) < depthCount_) {
        auto* entry = &depthEntries_[static_cast<size_t>(boundDepthIndex_)];
        entry->RecordDraw(fullscreen, boundRtvCount_);
        if (hasDepthFunc_) {
            if (currentDepthFunc_ == D3D11_COMPARISON_GREATER ||
                currentDepthFunc_ == D3D11_COMPARISON_GREATER_EQUAL) {
                entry->reverseVotes++;
            } else if (currentDepthFunc_ == D3D11_COMPARISON_LESS ||
                       currentDepthFunc_ == D3D11_COMPARISON_LESS_EQUAL) {
                entry->forwardVotes++;
            }
        }
    }

    for (uint32_t i = 0; i < boundMotionRtvCount_; ++i) {
        int32_t entryIndex = boundMotionEntryIndices_[i];
        if (entryIndex == kUnresolvedEntryIndex) {
            const auto& view = boundMotionRtvs_[i]; // Filtered for supported motion formats at bind.
            entryIndex = depth::TrackTarget(motionEntries_, motionCount_, view.resource.Get(), view.desc, view.slice);
            if (entryIndex >= 0)
                motionEntries_[static_cast<size_t>(entryIndex)].dedicatedTwoChannel =
                    depth::IsDedicatedTwoChannelMotionFormat(view.desc.Format);
            boundMotionEntryIndices_[i] = entryIndex;
        }
        if (entryIndex < 0 || static_cast<size_t>(entryIndex) >= motionCount_) continue;
        auto* motion = &motionEntries_[static_cast<size_t>(entryIndex)];
        motion->RecordDraw(fullscreen, boundRtvCount_, boundDepthCookie_);
    }
}

CapturedD3D11Snapshot D3D11DepthMotionCapture::EndEye(ID3D11DeviceContext* context) noexcept {
    CapturedD3D11Snapshot snapshot{};
    if (!inEye_) return snapshot;

    const auto* bestDepth = depth::BestCandidate(depthEntries_, depthCount_, [&](const DepthEntry& e) {
        const bool previous = EntryCookie(e.resource.Get(), e.slice) == prevWinningDepth_[eyeIndex_];
        return depth::ScoreDepth(config_, e.slice, e, previous);
    });

    uintptr_t winningDepthCookie = 0;
    if (config_.captureDepth && bestDepth) {
        winningDepthCookie = EntryCookie(bestDepth->resource.Get(), bestDepth->slice);
        const bool alreadyCopied = earlyDepthSnapshotted_ && earlyDepthCookie_ == winningDepthCookie;
        bool ok = alreadyCopied;
        if (!ok) {
            ok = CopyToSnapshot(context, bestDepth->resource.Get(), bestDepth->desc, bestDepth->slice,
                                depthSnapshot_[eyeIndex_], depthSnapshotDesc_[eyeIndex_]);
        }
        if (ok) {
            snapshot.depthTexture = depthSnapshot_[eyeIndex_];
            snapshot.depthDesc = depthSnapshotDesc_[eyeIndex_];
            snapshot.depthSubresource = bestDepth->slice;
            snapshot.depthReversedZ = bestDepth->reverseVotes > bestDepth->forwardVotes;
            snapshot.depthSceneDraws = bestDepth->sceneDraws;
            snapshot.depthCapturedBeforeClear = alreadyCopied;
            prevWinningDepth_[eyeIndex_] = winningDepthCookie;
        }
    }

    const auto* bestMotion = depth::BestCandidate(motionEntries_, motionCount_, [&](const MotionEntry& e) {
        const bool previous = EntryCookie(e.resource.Get(), e.slice) == prevWinningMotion_[eyeIndex_];
        return depth::ScoreMotion(config_, e.slice, e, winningDepthCookie, previous);
    });

    if (config_.captureMotionVectors && bestMotion) {
        if (CopyToSnapshot(context, bestMotion->resource.Get(), bestMotion->desc, bestMotion->slice,
                           motionSnapshot_[eyeIndex_], motionSnapshotDesc_[eyeIndex_])) {
            snapshot.motionVectorTexture = motionSnapshot_[eyeIndex_];
            snapshot.motionDesc = motionSnapshotDesc_[eyeIndex_];
            snapshot.motionSubresource = bestMotion->slice;
            snapshot.motionDraws = bestMotion->draws;
            prevWinningMotion_[eyeIndex_] = EntryCookie(bestMotion->resource.Get(), bestMotion->slice);
        }
    }

    inEye_ = false;
    ClearEyeState(); // Release all retained COM references to Unity's textures.
    return snapshot;
}

} // namespace ugevr::d3d11
