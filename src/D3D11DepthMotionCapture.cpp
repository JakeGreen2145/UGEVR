#include "D3D11DepthMotionCapture.h"
#include <algorithm>

namespace ugevr::d3d11 {

using Microsoft::WRL::ComPtr;

namespace {

bool ExtractTexture2D(ID3D11View* view, ComPtr<ID3D11Texture2D>& outTex, D3D11_TEXTURE2D_DESC& outDesc) noexcept {
    if (!view) return false;
    ComPtr<ID3D11Resource> res;
    view->GetResource(&res);
    if (!res) return false;
    if (FAILED(res.As(&outTex)) || !outTex) return false;
    outTex->GetDesc(&outDesc);
    return true;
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

void D3D11DepthMotionCapture::Reset() noexcept {
    inEye_ = false;
    depthCount_ = 0;
    motionCount_ = 0;
    boundRtvCount_ = 0;
    boundDsv_ = nullptr;
    earlyDepthSnapshotted_ = false;
    earlyDepthSource_ = nullptr;
    for (int i = 0; i < 2; ++i) {
        depthSnapshot_[i].Reset();
        depthSnapshotDesc_[i] = {};
        motionSnapshot_[i].Reset();
        motionSnapshotDesc_[i] = {};
        prevWinningDepth_[i] = nullptr;
        prevWinningMotion_[i] = nullptr;
    }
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

bool D3D11DepthMotionCapture::IsLikelyShadowMap(const D3D11_TEXTURE2D_DESC& desc, uint32_t rtvCount) const noexcept {
    if (rtvCount != 0) return false;
    if (desc.ArraySize >= 4) return true;
    if (config_.expectedWidth > 0 && config_.expectedHeight > 0 &&
        desc.Width == config_.expectedWidth && desc.Height == config_.expectedHeight) {
        return false;
    }
    return IsSquarePowerOfTwo(desc.Width, desc.Height);
}

void D3D11DepthMotionCapture::BeginEye(uint64_t frameNumber, uint32_t eyeIndex) noexcept {
    frameNumber_ = frameNumber;
    eyeIndex_ = eyeIndex & 1u;
    inEye_ = true;
    depthCount_ = 0;
    motionCount_ = 0;
    boundRtvCount_ = 0;
    boundDsv_ = nullptr;
    boundDsvDesc_ = {};
    hasDepthFunc_ = false;
    earlyDepthSnapshotted_ = false;
    earlyDepthSource_ = nullptr;
}

D3D11DepthMotionCapture::DepthEntry* D3D11DepthMotionCapture::FindOrAddDepth(
    ID3D11Texture2D* tex,
    const D3D11_TEXTURE2D_DESC& desc) noexcept {
    if (!tex || !IsDepthFormat(desc.Format)) return nullptr;
    if (desc.ArraySize > 2) return nullptr;
    for (size_t i = 0; i < depthCount_; ++i) {
        if (depthEntries_[i].rawPtr == tex) {
            depthEntries_[i].desc = desc;
            return &depthEntries_[i];
        }
    }
    if (depthCount_ >= kMaxCandidates) return nullptr;
    auto& slot = depthEntries_[depthCount_++];
    slot = {};
    slot.rawPtr = tex;
    slot.desc = desc;
    return &slot;
}

D3D11DepthMotionCapture::DepthEntry* D3D11DepthMotionCapture::FindDepth(ID3D11Texture2D* tex) noexcept {
    if (!tex) return nullptr;
    for (size_t i = 0; i < depthCount_; ++i) {
        if (depthEntries_[i].rawPtr == tex) return &depthEntries_[i];
    }
    return nullptr;
}

D3D11DepthMotionCapture::MotionEntry* D3D11DepthMotionCapture::FindOrAddMotion(
    ID3D11Texture2D* tex,
    const D3D11_TEXTURE2D_DESC& desc) noexcept {
    if (!tex || !IsMotionFormat(desc.Format)) return nullptr;
    if (desc.ArraySize > 2) return nullptr;
    for (size_t i = 0; i < motionCount_; ++i) {
        if (motionEntries_[i].rawPtr == tex) {
            motionEntries_[i].desc = desc;
            return &motionEntries_[i];
        }
    }
    if (motionCount_ >= kMaxCandidates) return nullptr;
    auto& slot = motionEntries_[motionCount_++];
    slot = {};
    slot.rawPtr = tex;
    slot.desc = desc;
    slot.dedicatedTwoChannel = IsDedicatedTwoChannelMotion(desc.Format);
    return &slot;
}

bool D3D11DepthMotionCapture::EnsureSnapshotTexture(
    const D3D11_TEXTURE2D_DESC& sourceDesc,
    ComPtr<ID3D11Texture2D>& cache,
    D3D11_TEXTURE2D_DESC& cacheDesc) noexcept {
    if (!device_) return false;
    if (cache &&
        cacheDesc.Width == sourceDesc.Width &&
        cacheDesc.Height == sourceDesc.Height &&
        cacheDesc.Format == sourceDesc.Format &&
        cacheDesc.ArraySize == sourceDesc.ArraySize &&
        cacheDesc.SampleDesc.Count == sourceDesc.SampleDesc.Count &&
        cacheDesc.SampleDesc.Quality == sourceDesc.SampleDesc.Quality) {
        return true;
    }

    D3D11_TEXTURE2D_DESC desc{};
    desc.Width = sourceDesc.Width;
    desc.Height = sourceDesc.Height;
    desc.MipLevels = 1;
    desc.ArraySize = sourceDesc.ArraySize;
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
    ComPtr<ID3D11Texture2D>& cache,
    D3D11_TEXTURE2D_DESC& cacheDesc) noexcept {
    if (!context || !source || !device_) return false;
    if (FAILED(device_->GetDeviceRemovedReason())) return false;
    if (!EnsureSnapshotTexture(sourceDesc, cache, cacheDesc)) return false;

    if (sourceDesc.MipLevels == 1) {
        context->CopyResource(cache.Get(), source);
    } else {
        for (UINT slice = 0; slice < sourceDesc.ArraySize; ++slice) {
            const UINT srcSub = D3D11CalcSubresource(0, slice, sourceDesc.MipLevels);
            const UINT dstSub = D3D11CalcSubresource(0, slice, 1);
            context->CopySubresourceRegion(cache.Get(), dstSub, 0, 0, 0, source, srcSub, nullptr);
        }
    }
    return SUCCEEDED(device_->GetDeviceRemovedReason());
}

void D3D11DepthMotionCapture::OnOMSetRenderTargets(
    ID3D11DeviceContext* /*context*/,
    UINT numViews,
    ID3D11RenderTargetView* const* rtvs,
    ID3D11DepthStencilView* dsv) noexcept {
    if (!inEye_) return;

    boundRtvCount_ = 0;
    const UINT count = std::min<UINT>(numViews, static_cast<UINT>(kMaxBoundRtvs));
    for (UINT i = 0; i < count; ++i) {
        if (!rtvs || !rtvs[i]) continue;
        ComPtr<ID3D11Texture2D> tex;
        D3D11_TEXTURE2D_DESC desc{};
        if (ExtractTexture2D(rtvs[i], tex, desc)) {
            boundRtvs_[boundRtvCount_] = tex.Get();
            boundRtvDescs_[boundRtvCount_] = desc;
            boundRtvCount_++;
        }
    }

    boundDsv_ = nullptr;
    boundDsvDesc_ = {};
    if (dsv) {
        ComPtr<ID3D11Texture2D> tex;
        D3D11_TEXTURE2D_DESC desc{};
        if (ExtractTexture2D(dsv, tex, desc)) {
            boundDsv_ = tex.Get();
            boundDsvDesc_ = desc;
            FindOrAddDepth(boundDsv_, boundDsvDesc_);
        }
    }
}

void D3D11DepthMotionCapture::OnOMSetDepthStencilState(ID3D11DepthStencilState* state) noexcept {
    if (!inEye_) return;
    if (!state) {
        currentDepthFunc_ = D3D11_COMPARISON_LESS;
        hasDepthFunc_ = true;
        return;
    }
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

    ComPtr<ID3D11Texture2D> tex;
    D3D11_TEXTURE2D_DESC desc{};
    if (!ExtractTexture2D(dsv, tex, desc)) return;

    auto* entry = FindOrAddDepth(tex.Get(), desc);
    if (!entry) return;

    // If this depth buffer already accumulated opaque 3D scene geometry at eye
    // resolution, snapshot it right before the mid-frame clear (e.g. UI overlay).
    if (config_.captureDepth &&
        !earlyDepthSnapshotted_ &&
        entry->sceneDraws >= config_.minSceneDrawCalls &&
        entry->colorBoundDraws > 0 &&
        MatchesEyeResolution(desc.Width, desc.Height)) {
        if (CopyToSnapshot(context, tex.Get(), desc, depthSnapshot_[eyeIndex_], depthSnapshotDesc_[eyeIndex_])) {
            earlyDepthSnapshotted_ = true;
            earlyDepthSource_ = tex.Get();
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

    if (boundDsv_) {
        if (auto* entry = FindOrAddDepth(boundDsv_, boundDsvDesc_)) {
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
    }

    for (uint32_t i = 0; i < boundRtvCount_; ++i) {
        if (!IsMotionFormat(boundRtvDescs_[i].Format)) continue;
        if (auto* motion = FindOrAddMotion(boundRtvs_[i], boundRtvDescs_[i])) {
            motion->draws++;
            if (fullscreen) motion->fullscreenDraws++;
            if (boundRtvCount_ == 1) motion->singleRtvDraws++;
            else motion->mrtDraws++;
            if (boundDsv_) motion->pairedDepthPtr = boundDsv_;
        }
    }
}

uint32_t D3D11DepthMotionCapture::ScoreDepth(const DepthEntry& e) const noexcept {
    if (e.desc.Width < config_.minSceneDimension || e.desc.Height < config_.minSceneDimension)
        return 0;
    if (e.sceneDraws < config_.minSceneDrawCalls)
        return 0;
    if (e.colorBoundDraws == 0 && IsLikelyShadowMap(e.desc, 0))
        return 0;

    uint32_t score = 0;
    if (config_.expectedWidth > 0 && config_.expectedHeight > 0) {
        score += (e.desc.Width == config_.expectedWidth && e.desc.Height == config_.expectedHeight) ? 1000u : 50u;
    } else {
        score += 400u;
    }
    if (e.colorBoundDraws > 0) score += 300u;
    score += std::min<uint32_t>(e.sceneDraws * 5u, 400u);
    if (e.rawPtr == prevWinningDepth_[eyeIndex_]) score += 150u;
    return score;
}

uint32_t D3D11DepthMotionCapture::ScoreMotion(const MotionEntry& e, ID3D11Texture2D* winningDepth) const noexcept {
    if (e.draws == 0) return 0;
    const bool exactRes = MatchesEyeResolution(e.desc.Width, e.desc.Height);
    const bool halfRes = MatchesHalfEyeResolution(e.desc.Width, e.desc.Height);
    if (config_.expectedWidth > 0 && config_.expectedHeight > 0 && !exactRes && !halfRes)
        return 0;
    if (!e.dedicatedTwoChannel && (e.singleRtvDraws == 0 || e.mrtDraws > 0 || e.fullscreenDraws == 0))
        return 0;

    uint32_t score = exactRes ? 600u : 450u;
    score += e.dedicatedTwoChannel ? 1000u : 100u;
    if (e.singleRtvDraws > 0) score += 250u;
    if (e.fullscreenDraws > 0) score += 200u;
    if (winningDepth && e.pairedDepthPtr == winningDepth) score += 350u;
    if (e.rawPtr == prevWinningMotion_[eyeIndex_]) score += 150u;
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

    ID3D11Texture2D* winningDepthPtr = nullptr;
    if (config_.captureDepth && bestDepth) {
        winningDepthPtr = bestDepth->rawPtr;
        const bool alreadyCopied = earlyDepthSnapshotted_ && earlyDepthSource_ == bestDepth->rawPtr;
        bool ok = alreadyCopied;
        if (!ok) {
            ok = CopyToSnapshot(context, bestDepth->rawPtr, bestDepth->desc,
                                depthSnapshot_[eyeIndex_], depthSnapshotDesc_[eyeIndex_]);
        }
        if (ok) {
            snapshot.depthTexture = depthSnapshot_[eyeIndex_];
            snapshot.depthDesc = depthSnapshotDesc_[eyeIndex_];
            snapshot.depthReversedZ = bestDepth->reverseVotes > bestDepth->forwardVotes;
            snapshot.depthSceneDraws = bestDepth->sceneDraws;
            snapshot.depthCapturedBeforeClear = alreadyCopied;
            prevWinningDepth_[eyeIndex_] = bestDepth->rawPtr;
        }
    }

    const MotionEntry* bestMotion = nullptr;
    uint32_t bestMotionScore = 0;
    for (size_t i = 0; i < motionCount_; ++i) {
        const uint32_t s = ScoreMotion(motionEntries_[i], winningDepthPtr);
        if (s > bestMotionScore) {
            bestMotionScore = s;
            bestMotion = &motionEntries_[i];
        }
    }

    if (config_.captureMotionVectors && bestMotion) {
        if (CopyToSnapshot(context, bestMotion->rawPtr, bestMotion->desc,
                           motionSnapshot_[eyeIndex_], motionSnapshotDesc_[eyeIndex_])) {
            snapshot.motionVectorTexture = motionSnapshot_[eyeIndex_];
            snapshot.motionDesc = motionSnapshotDesc_[eyeIndex_];
            snapshot.motionDraws = bestMotion->draws;
            prevWinningMotion_[eyeIndex_] = bestMotion->rawPtr;
        }
    }

    inEye_ = false;
    return snapshot;
}

} // namespace ugevr::d3d11
