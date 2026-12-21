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

constexpr bool IsFullscreenDraw(UINT vertexOrIndexCount, UINT instanceCount) noexcept {
    return instanceCount <= 1 && (vertexOrIndexCount == 3 || vertexOrIndexCount == 4 || vertexOrIndexCount == 6);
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

uintptr_t D3D11DepthMotionCapture::EntryCookie(const ID3D11Texture2D* tex, const SubresourceSlice& slice) noexcept {
    const auto base = reinterpret_cast<uintptr_t>(tex);
    const uintptr_t mix = (static_cast<uintptr_t>(slice.mipSlice) << 16) ^
                          (static_cast<uintptr_t>(slice.firstArraySlice) << 4) ^
                          static_cast<uintptr_t>(slice.arraySize);
    return base ^ (mix * 0x9E3779B9u);
}

bool D3D11DepthMotionCapture::IsDepthFormat(DXGI_FORMAT fmt) noexcept {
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

bool D3D11DepthMotionCapture::IsDedicatedTwoChannelMotion(DXGI_FORMAT fmt) noexcept {
    switch (fmt) {
    case DXGI_FORMAT_R16G16_FLOAT:
    case DXGI_FORMAT_R32G32_FLOAT:
    case DXGI_FORMAT_R16G16_SNORM:
        return true;
    default:
        return false;
    }
}

bool D3D11DepthMotionCapture::IsMotionFormat(DXGI_FORMAT fmt) noexcept {
    return IsDedicatedTwoChannelMotion(fmt) || fmt == DXGI_FORMAT_R16G16B16A16_FLOAT;
}

bool D3D11DepthMotionCapture::IsSquarePowerOfTwo(uint32_t w, uint32_t h) noexcept {
    return w > 0 && w == h && (w & (w - 1)) == 0;
}

bool D3D11DepthMotionCapture::MatchesEyeResolution(uint32_t w, uint32_t h) const noexcept {
    if (w < config_.minSceneDimension || h < config_.minSceneDimension) return false;
    if (config_.expectedWidth == 0 || config_.expectedHeight == 0) return true;
    return w == config_.expectedWidth && h == config_.expectedHeight;
}

bool D3D11DepthMotionCapture::MatchesHalfEyeResolution(uint32_t w, uint32_t h) const noexcept {
    if (!config_.allowHalfResMotionVectors) return false;
    if (config_.expectedWidth == 0 || config_.expectedHeight == 0) return false;
    const uint32_t halfW = (config_.expectedWidth + 1u) / 2u;
    const uint32_t halfH = (config_.expectedHeight + 1u) / 2u;
    return (w == halfW || w == config_.expectedWidth / 2u) &&
           (h == halfH || h == config_.expectedHeight / 2u);
}

bool D3D11DepthMotionCapture::IsLikelyShadowMap(
    const D3D11_TEXTURE2D_DESC& desc,
    const SubresourceSlice& slice,
    uint32_t rtvCount) const noexcept {
    if (rtvCount != 0) return false;
    if (desc.ArraySize >= 4 && slice.arraySize >= 4) return true;
    if (config_.expectedWidth > 0 && config_.expectedHeight > 0 &&
        slice.width == config_.expectedWidth && slice.height == config_.expectedHeight) {
        return false;
    }
    return IsSquarePowerOfTwo(slice.width, slice.height);
}

void D3D11DepthMotionCapture::BeginEye(uint64_t frameNumber, uint32_t eyeIndex) noexcept {
    ClearEyeState();
    frameNumber_ = frameNumber;
    eyeIndex_ = eyeIndex & 1u;
    inEye_ = true;
}

D3D11DepthMotionCapture::DepthEntry* D3D11DepthMotionCapture::FindOrAddDepth(
    ID3D11Texture2D* tex,
    const D3D11_TEXTURE2D_DESC& desc,
    const SubresourceSlice& slice) noexcept {
    if (!tex || !IsDepthFormat(desc.Format)) return nullptr;
    if (slice.arraySize == 0 || slice.arraySize > 2) return nullptr;
    for (size_t i = 0; i < depthCount_; ++i) {
        if (depthEntries_[i].texture.Get() == tex && depthEntries_[i].slice == slice) {
            depthEntries_[i].desc = desc;
            return &depthEntries_[i];
        }
    }
    if (depthCount_ >= kMaxCandidates) return nullptr;
    auto& slot = depthEntries_[depthCount_++];
    slot = {};
    slot.texture = tex; // AddRef via ComPtr; released at EndEye/Reset.
    slot.desc = desc;
    slot.slice = slice;
    return &slot;
}

D3D11DepthMotionCapture::MotionEntry* D3D11DepthMotionCapture::FindOrAddMotion(
    ID3D11Texture2D* tex,
    const D3D11_TEXTURE2D_DESC& desc,
    const SubresourceSlice& slice) noexcept {
    if (!tex || !IsMotionFormat(desc.Format)) return nullptr;
    if (slice.arraySize == 0 || slice.arraySize > 2) return nullptr;
    for (size_t i = 0; i < motionCount_; ++i) {
        if (motionEntries_[i].texture.Get() == tex && motionEntries_[i].slice == slice) {
            motionEntries_[i].desc = desc;
            return &motionEntries_[i];
        }
    }
    if (motionCount_ >= kMaxCandidates) return nullptr;
    auto& slot = motionEntries_[motionCount_++];
    slot = {};
    slot.texture = tex; // AddRef via ComPtr; released at EndEye/Reset.
    slot.desc = desc;
    slot.slice = slice;
    slot.dedicatedTwoChannel = IsDedicatedTwoChannelMotion(desc.Format);
    return &slot;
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
    if (IsDepthFormat(sourceDesc.Format)) {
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
        if (vd.Format != DXGI_FORMAT_UNKNOWN && !IsMotionFormat(vd.Format)) {
            ++boundRtvCount_;
            continue;
        }

        BoundView bv{};
        bv.slice = slice;
        if (ExtractRtvTextureFromView(rtvs[i], bv.texture, bv.desc, bv.slice)) {
            ++boundRtvCount_;
            if (IsMotionFormat(bv.desc.Format)) {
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
        if (ExtractDsvBinding(dsv, bv.texture, bv.desc, bv.slice)) {
            boundDsvView_ = dsv;
            boundDsv_ = std::move(bv);
            boundDepthCookie_ = EntryCookie(boundDsv_.texture.Get(), boundDsv_.slice);
            auto* entry = FindOrAddDepth(boundDsv_.texture.Get(), boundDsv_.desc, boundDsv_.slice);
            if (entry) {
                boundDepthIndex_ = static_cast<int32_t>(entry - depthEntries_.data());
            }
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

    ID3D11Texture2D* texPtr = nullptr;
    const D3D11_TEXTURE2D_DESC* descPtr = nullptr;
    const SubresourceSlice* slicePtr = nullptr;
    DepthEntry* entry = nullptr;

    ComPtr<ID3D11Texture2D> extractedTex;
    D3D11_TEXTURE2D_DESC extractedDesc{};
    SubresourceSlice extractedSlice{};

    if (dsv == boundDsvView_.Get() &&
        boundDepthIndex_ >= 0 &&
        static_cast<size_t>(boundDepthIndex_) < depthCount_) {
        entry = &depthEntries_[static_cast<size_t>(boundDepthIndex_)];
        texPtr = boundDsv_.texture.Get();
        descPtr = &boundDsv_.desc;
        slicePtr = &boundDsv_.slice;
    } else {
        if (!ExtractDsvBinding(dsv, extractedTex, extractedDesc, extractedSlice)) return;
        entry = FindOrAddDepth(extractedTex.Get(), extractedDesc, extractedSlice);
        if (!entry) return;
        texPtr = extractedTex.Get();
        descPtr = &extractedDesc;
        slicePtr = &extractedSlice;
    }

    if (config_.captureDepth &&
        !earlyDepthSnapshotted_ &&
        entry->sceneDraws >= config_.minSceneDrawCalls &&
        entry->colorBoundDraws > 0 &&
        MatchesEyeResolution(slicePtr->width, slicePtr->height)) {
        if (CopyToSnapshot(context, texPtr, *descPtr, *slicePtr, depthSnapshot_[eyeIndex_], depthSnapshotDesc_[eyeIndex_])) {
            earlyDepthSnapshotted_ = true;
            earlyDepthCookie_ = EntryCookie(texPtr, *slicePtr);
            entry->snapshottedBeforeClear = true;
        }
    }

    entry->clearCount++;
    entry->lastClearDepth = depth;
    entry->hasClear = true;
    if (depth <= 0.01f) {
        entry->reverseVotes += 2;
    } else if (depth >= 0.99f) {
        entry->forwardVotes += 2;
    }
}

void D3D11DepthMotionCapture::OnDraw(
    ID3D11DeviceContext* /*context*/,
    UINT vertexOrIndexCount,
    UINT instanceCount) noexcept {
    if (!inEye_ || vertexOrIndexCount == 0 || instanceCount == 0) return;
    const bool fullscreen = IsFullscreenDraw(vertexOrIndexCount, instanceCount);

    if (boundDepthIndex_ >= 0 && static_cast<size_t>(boundDepthIndex_) < depthCount_) {
        auto* entry = &depthEntries_[static_cast<size_t>(boundDepthIndex_)];
        if (!fullscreen) entry->sceneDraws++;
        if (boundRtvCount_ > 0) entry->colorBoundDraws++;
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
            auto* resolved = FindOrAddMotion(boundMotionRtvs_[i].texture.Get(), boundMotionRtvs_[i].desc, boundMotionRtvs_[i].slice);
            entryIndex = resolved ? static_cast<int32_t>(resolved - motionEntries_.data()) : kInvalidEntryIndex;
            boundMotionEntryIndices_[i] = entryIndex;
        }
        if (entryIndex < 0 || static_cast<size_t>(entryIndex) >= motionCount_) continue;
        auto* motion = &motionEntries_[static_cast<size_t>(entryIndex)];
        motion->draws++;
        if (fullscreen) motion->fullscreenDraws++;
        if (boundRtvCount_ == 1) motion->singleRtvDraws++;
        else motion->mrtDraws++;
        if (boundDepthCookie_) motion->pairedDepthCookie = boundDepthCookie_;
    }
}

uint32_t D3D11DepthMotionCapture::ScoreDepth(const DepthEntry& e) const noexcept {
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
    if (EntryCookie(e.texture.Get(), e.slice) == prevWinningDepth_[eyeIndex_]) score += 150u;
    return score;
}

uint32_t D3D11DepthMotionCapture::ScoreMotion(const MotionEntry& e, uintptr_t winningDepthCookie) const noexcept {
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
    if (EntryCookie(e.texture.Get(), e.slice) == prevWinningMotion_[eyeIndex_]) score += 150u;
    return score;
}

CapturedD3D11Snapshot D3D11DepthMotionCapture::EndEye(ID3D11DeviceContext* context) noexcept {
    CapturedD3D11Snapshot snapshot{};
    if (!inEye_) return snapshot;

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
        winningDepthCookie = EntryCookie(bestDepth->texture.Get(), bestDepth->slice);
        const bool alreadyCopied = earlyDepthSnapshotted_ && earlyDepthCookie_ == winningDepthCookie;
        bool ok = alreadyCopied;
        if (!ok) {
            ok = CopyToSnapshot(context, bestDepth->texture.Get(), bestDepth->desc, bestDepth->slice,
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
        if (CopyToSnapshot(context, bestMotion->texture.Get(), bestMotion->desc, bestMotion->slice,
                           motionSnapshot_[eyeIndex_], motionSnapshotDesc_[eyeIndex_])) {
            snapshot.motionVectorTexture = motionSnapshot_[eyeIndex_];
            snapshot.motionDesc = motionSnapshotDesc_[eyeIndex_];
            snapshot.motionSubresource = bestMotion->slice;
            snapshot.motionDraws = bestMotion->draws;
            prevWinningMotion_[eyeIndex_] = EntryCookie(bestMotion->texture.Get(), bestMotion->slice);
        }
    }

    inEye_ = false;
    ClearEyeState(); // Release all retained COM references to Unity's textures.
    return snapshot;
}

} // namespace ugevr::d3d11
