#include "D3D11DepthMotionSubmitBridge.h"
#include <cmath>
#include <cstdlib>
#include <cstring>

namespace ugevr::d3d11 {

namespace {

bool IsValidClipRange(float nearMeters, float farMeters) noexcept {
    return std::isfinite(nearMeters) && std::isfinite(farMeters) &&
           nearMeters > 0.0f && farMeters > nearMeters;
}

} // namespace

bool ResolveD3D11DepthSubmitEnabledFromEnv() noexcept {
    char buf[16]{};
    size_t len = 0;
    if (getenv_s(&len, buf, sizeof(buf), "UGEVR_D3D11_DEPTH_CAPTURE_SUBMIT") != 0 || len == 0) {
        return false;
    }
    return std::strcmp(buf, "1") == 0;
}

D3D11DepthMotionSubmitBridge::D3D11DepthMotionSubmitBridge(
    ID3D11Device* device,
    const D3D11DepthSubmitConfig& config) noexcept
    : device_(device),
      config_(config),
      captures_{
          D3D11DepthMotionCapture(device, config.capture),
          D3D11DepthMotionCapture(device, config.capture)} {
    if (config_.enabled && config_.enableSpaceWarp && device_) {
        (void)converter_.Initialize(device_.Get());
    }
}

bool D3D11DepthMotionSubmitBridge::FinishEyeCapture(
    uint32_t eyeIndex,
    uint64_t frameNumber,
    ID3D11DeviceContext* context,
    float nearMeters,
    float farMeters) noexcept {
    if (eyeIndex >= 2) return false;
    auto& slot = slots_[eyeIndex];
    slot.valid = false;
    slot.snapshot = {};
    slot.frameNumber = 0;

    if (!config_.enabled || !context || frameNumber == 0 || !IsValidClipRange(nearMeters, farMeters)) {
        return false;
    }

    auto snap = captures_[eyeIndex].EndEye(context);
    if (!snap.HasDepth()) {
        return false;
    }

    if (!EnsureSubmitDepthCopy(eyeIndex, context, snap.depthTexture.Get(), snap.depthDesc)) {
        return false;
    }

    slot.frameNumber = frameNumber;
    slot.snapshot = std::move(snap);
    slot.nearMeters = nearMeters;
    slot.farMeters = farMeters;
    slot.valid = true;
    return true;
}

bool D3D11DepthMotionSubmitBridge::EnsureSubmitDepthCopy(
    uint32_t eyeIndex,
    ID3D11DeviceContext* context,
    ID3D11Texture2D* srcDepth,
    const D3D11_TEXTURE2D_DESC& desc) noexcept {
    if (!device_ || !context || !srcDepth) return false;
    DXGI_FORMAT targetFmt = desc.Format;
    UINT bindFlags = D3D11_BIND_DEPTH_STENCIL;
    switch (desc.Format) {
    case DXGI_FORMAT_D32_FLOAT:
    case DXGI_FORMAT_R32_TYPELESS:
        targetFmt = DXGI_FORMAT_R32_TYPELESS;
        bindFlags = D3D11_BIND_DEPTH_STENCIL | D3D11_BIND_SHADER_RESOURCE;
        break;
    case DXGI_FORMAT_D24_UNORM_S8_UINT:
    case DXGI_FORMAT_R24G8_TYPELESS:
        targetFmt = DXGI_FORMAT_R24G8_TYPELESS;
        bindFlags = D3D11_BIND_DEPTH_STENCIL;
        break;
    default:
        break;
    }

    auto& slot = slots_[eyeIndex];
    // Fast path: captures_[eyeIndex].EndEye() already copied the game's depth into an
    // owned single-slice non-MSAA D3D11 snapshot texture. Strictly restrict reuse to
    // the intended typeless formats (R32_TYPELESS / R24G8_TYPELESS) with the required
    // bind flags so typed depth formats that fall through the switch still get a private copy.
    const bool reusableTypeless =
        desc.Format == DXGI_FORMAT_R32_TYPELESS ||
        desc.Format == DXGI_FORMAT_R24G8_TYPELESS;
    if (reusableTypeless &&
        desc.Format == targetFmt &&
        (desc.BindFlags & bindFlags) == bindFlags &&
        desc.MipLevels == 1 &&
        desc.ArraySize == 1 &&
        desc.SampleDesc.Count == 1 &&
        desc.SampleDesc.Quality == 0) {
        slot.submitDepthCopy = srcDepth;
        slot.submitDepthDesc = desc;
        slot.submitDepthOwned = false;
        return true;
    }

    const bool needsAlloc = !slot.submitDepthOwned ||
                            !slot.submitDepthCopy ||
                            slot.submitDepthCopy.Get() == srcDepth ||
                            slot.submitDepthDesc.Width != desc.Width ||
                            slot.submitDepthDesc.Height != desc.Height ||
                            slot.submitDepthDesc.Format != targetFmt ||
                            slot.submitDepthDesc.BindFlags != bindFlags;
    if (needsAlloc) {
        D3D11_TEXTURE2D_DESC copyDesc{};
        copyDesc.Width = desc.Width;
        copyDesc.Height = desc.Height;
        copyDesc.MipLevels = 1;
        copyDesc.ArraySize = 1;
        copyDesc.Format = targetFmt;
        copyDesc.SampleDesc = {1, 0};
        copyDesc.Usage = D3D11_USAGE_DEFAULT;
        copyDesc.BindFlags = bindFlags;
        Microsoft::WRL::ComPtr<ID3D11Texture2D> created;
        if (FAILED(device_->CreateTexture2D(&copyDesc, nullptr, &created)) || !created) {
            return false;
        }
        slot.submitDepthCopy = created;
        slot.submitDepthDesc = copyDesc;
        slot.submitDepthOwned = true;
    }
    context->CopySubresourceRegion(slot.submitDepthCopy.Get(), 0, 0, 0, 0, srcDepth, 0, nullptr);
    return true;
}

bool D3D11DepthMotionSubmitBridge::BuildDepthPair(
    uint64_t frameNumber,
    openxr::DepthPair& outDepth) noexcept {
    outDepth = {};
    if (!config_.enabled || frameNumber == 0) {
        return false;
    }

    const auto& l = slots_[0];
    const auto& r = slots_[1];
    if (!l.valid || !r.valid ||
        l.frameNumber != frameNumber || r.frameNumber != frameNumber ||
        !l.snapshot.HasDepth() || !r.snapshot.HasDepth()) {
        failClosedCount_++;
        return false;
    }

    if (l.snapshot.depthDesc.Width == 0 || l.snapshot.depthDesc.Height == 0 ||
        l.snapshot.depthDesc.Width != r.snapshot.depthDesc.Width ||
        l.snapshot.depthDesc.Height != r.snapshot.depthDesc.Height ||
        l.snapshot.depthReversedZ != r.snapshot.depthReversedZ ||
        l.nearMeters != r.nearMeters || l.farMeters != r.farMeters) {
        failClosedCount_++;
        return false;
    }

    if (!l.submitDepthCopy || !r.submitDepthCopy || l.submitDepthCopy.Get() == r.submitDepthCopy.Get() ||
        l.submitDepthDesc.Format != r.submitDepthDesc.Format) {
        failClosedCount_++;
        return false;
    }

    outDepth.left = l.submitDepthCopy.Get();
    outDepth.right = r.submitDepthCopy.Get();
    outDepth.nearMeters = l.nearMeters;
    outDepth.farMeters = l.farMeters;
    outDepth.reversed = l.snapshot.depthReversedZ ? 1u : 0u;
    depthPairsBuilt_++;
    return true;
}

bool D3D11DepthMotionSubmitBridge::SaveDepthHistory(
    uint32_t eyeIndex,
    uint64_t frameNumber,
    ID3D11DeviceContext* context,
    ID3D11Texture2D* currDepth,
    const D3D11_TEXTURE2D_DESC& desc) noexcept {
    if (!device_ || !context || !currDepth) return false;
    auto& slot = slots_[eyeIndex];
    const bool needsAlloc = !slot.prevDepthCopy ||
                            slot.prevDepthDesc.Width != desc.Width ||
                            slot.prevDepthDesc.Height != desc.Height ||
                            slot.prevDepthDesc.Format != desc.Format;
    if (needsAlloc) {
        D3D11_TEXTURE2D_DESC copyDesc{};
        copyDesc.Width = desc.Width;
        copyDesc.Height = desc.Height;
        copyDesc.MipLevels = 1;
        copyDesc.ArraySize = 1;
        copyDesc.Format = desc.Format;
        copyDesc.SampleDesc = {1, 0};
        copyDesc.Usage = D3D11_USAGE_DEFAULT;
        copyDesc.BindFlags = 0;
        Microsoft::WRL::ComPtr<ID3D11Texture2D> created;
        if (FAILED(device_->CreateTexture2D(&copyDesc, nullptr, &created)) || !created) {
            return false;
        }
        slot.prevDepthCopy = created;
        slot.prevDepthDesc = copyDesc;
    }
    context->CopySubresourceRegion(slot.prevDepthCopy.Get(), 0, 0, 0, 0, currDepth, 0, nullptr);
    slot.prevDepthFrame = frameNumber;
    slot.prevNearMeters = slot.nearMeters;
    slot.prevFarMeters = slot.farMeters;
    slot.prevReversed = slot.snapshot.depthReversedZ;
    return true;
}

bool D3D11DepthMotionSubmitBridge::ConvertSpaceWarpMotion(
    uint64_t frameNumber,
    ID3D11DeviceContext* immediateContext,
    ID3D11Texture2D* destRgba16fArray,
    const openxr::SpaceWarpConvertOptions& options,
    ugevr::depth::MotionVectorCaptureDescriptor outDescriptors[2],
    bool& outFrameSkip) noexcept {
    outDescriptors[0] = {};
    outDescriptors[1] = {};
    outFrameSkip = true;

    if (!config_.enabled || !config_.enableSpaceWarp || !device_ ||
        !immediateContext || !destRgba16fArray || frameNumber == 0) {
        failClosedCount_++;
        return false;
    }
    if (!converter_.Ready() && !converter_.Initialize(device_.Get())) {
        failClosedCount_++;
        return false;
    }

    D3D11_TEXTURE2D_DESC dstDesc{};
    destRgba16fArray->GetDesc(&dstDesc);
    if (dstDesc.Format != DXGI_FORMAT_R16G16B16A16_FLOAT || dstDesc.ArraySize < 2) {
        failClosedCount_++;
        return false;
    }

    for (uint32_t eye = 0; eye < 2; ++eye) {
        const auto& slot = slots_[eye];
        if (!slot.valid || slot.frameNumber != frameNumber ||
            !slot.snapshot.HasDepth() || !slot.snapshot.HasMotionVectors()) {
            failClosedCount_++;
            return false;
        }
    }

    ugevr::depth::MotionVectorCaptureDescriptor tempDesc[2]{};
    bool anySkip = false;
    for (uint32_t eye = 0; eye < 2; ++eye) {
        auto& slot = slots_[eye];
        ID3D11Texture2D* prevDepth = nullptr;
        if (slot.prevDepthCopy &&
            slot.prevDepthFrame + 1 == frameNumber &&
            slot.prevNearMeters == slot.nearMeters && slot.prevFarMeters == slot.farMeters &&
            slot.prevReversed == slot.snapshot.depthReversedZ &&
            slot.prevDepthDesc.Width == slot.snapshot.depthDesc.Width &&
            slot.prevDepthDesc.Height == slot.snapshot.depthDesc.Height &&
            slot.prevDepthDesc.Format == slot.snapshot.depthDesc.Format) {
            prevDepth = slot.prevDepthCopy.Get();
        }

        bool eyeSkip = true;
        if (!converter_.Convert(
                device_.Get(),
                immediateContext,
                slot.snapshot.motionVectorTexture.Get(),
                slot.snapshot.depthTexture.Get(),
                prevDepth,
                destRgba16fArray,
                eye,
                options,
                tempDesc[eye],
                eyeSkip)) {
            failClosedCount_++;
            return false;
        }
        if (eyeSkip) anySkip = true;
    }

    outDescriptors[0] = tempDesc[0];
    outDescriptors[1] = tempDesc[1];

    for (uint32_t eye = 0; eye < 2; ++eye) {
        auto& slot = slots_[eye];
        (void)SaveDepthHistory(
            eye,
            frameNumber,
            immediateContext,
            slot.snapshot.depthTexture.Get(),
            slot.snapshot.depthDesc);
    }

    outFrameSkip = anySkip;
    spaceWarpConversions_++;
    return true;
}

void D3D11DepthMotionSubmitBridge::Reset() noexcept {
    for (auto& slot : slots_) {
        slot = {};
    }
    captures_[0].Reset();
    captures_[1].Reset();
    converter_.Reset();
}

D3D11DepthSubmitDiagnostics D3D11DepthMotionSubmitBridge::Diagnostics() const noexcept {
    D3D11DepthSubmitDiagnostics d{};
    d.enabled = config_.enabled;
    d.spaceWarpConverterReady = converter_.Ready();
    d.depthPairsBuilt = depthPairsBuilt_;
    d.spaceWarpConversions = spaceWarpConversions_;
    d.failClosedCount = failClosedCount_;
    return d;
}

} // namespace ugevr::d3d11
