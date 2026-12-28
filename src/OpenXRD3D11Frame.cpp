#include "OpenXRD3D11Frame.h"
#include <cmath>
#include <cstring>

namespace ugevr::openxr {

XrResult D3D11Frame::Initialize() {
    if (!images.empty()) return XR_ERROR_CALL_ORDER_INVALID;
    if (!owner.session || !owner.space || !owner.color || !owner.device ||
        !xr.Complete())
        return XR_ERROR_VALIDATION_FAILURE;

    std::vector<XrSwapchainImageD3D11KHR> colors;
    std::vector<VerifiedD3D11Target> targets;
    auto result = Images(owner.color, colors, &targets);
    if (result != XR_SUCCESS) return result;
    if (owner.depth) {
        result = Images(owner.depth, depthImages);
        if (result != XR_SUCCESS) return result;
    }
    if (owner.fallback != SceneColor::Exact && !conversion.Initialize(owner.device, owner.fallback, owner.format))
        return XR_ERROR_FEATURE_UNSUPPORTED;
    if (!immediateContext.TryVerify(owner.device)) return XR_ERROR_GRAPHICS_DEVICE_INVALID;
    if (owner.motion && owner.warpDepth) {
        auto warp = WarpImages(owner.motion, motionImages);
        if (warp == XR_SUCCESS) warp = WarpImages(owner.warpDepth, warpDepthImages);
        if (warp == XR_ERROR_INSTANCE_LOST || warp == XR_ERROR_SESSION_LOST || warp == XR_SESSION_LOSS_PENDING)
            return warp;
        if (warp != XR_SUCCESS || !converter.Initialize(owner.device)) {
            motionImages.clear();
            warpDepthImages.clear();
        }
    }
    images.swap(colors);
    imageTargets.swap(targets);
    return XR_SUCCESS;
}

XrResult D3D11Frame::Images(XrSwapchain chain, std::vector<XrSwapchainImageD3D11KHR>& output,
                            std::vector<VerifiedD3D11Target>* targets) {
    std::vector<XrSwapchainImageD3D11KHR> table;
    auto result = Enumerate(chain, XR_TYPE_SWAPCHAIN_IMAGE_D3D11_KHR, table);
    if (result != XR_SUCCESS) return result;
    std::vector<VerifiedD3D11Target> measured;
    if (targets) measured.reserve(table.size());
    // A replacement device can share the old adapter LUID. Validate the
    // whole borrowed image table before publishing a new generation.
    for (const auto& image : table) {
        VerifiedD3D11Target verified;
        if (!verified.TryVerify(owner.device, image.texture)) return XR_ERROR_GRAPHICS_DEVICE_INVALID;
        const auto& desc = verified.Desc();
        if ((owner.depth || owner.motion) && (desc.Width != owner.width || desc.Height != owner.height ||
            desc.ArraySize != 2 || desc.MipLevels != 1 || desc.SampleDesc.Count != 1 ||
            desc.SampleDesc.Quality != 0 || desc.Usage != D3D11_USAGE_DEFAULT))
            return XR_ERROR_VALIDATION_FAILURE;
        if (chain == owner.depth) {
            if ((desc.Format != DXGI_FORMAT_R24G8_TYPELESS && desc.Format != DXGI_FORMAT_D24_UNORM_S8_UINT) ||
                !(desc.BindFlags & D3D11_BIND_DEPTH_STENCIL))
                return XR_ERROR_SWAPCHAIN_FORMAT_UNSUPPORTED;
        } else if (owner.format != DXGI_FORMAT_UNKNOWN && !MatchesStorage(desc.Format, owner.format))
            return XR_ERROR_SWAPCHAIN_FORMAT_UNSUPPORTED;
        if (targets) measured.push_back(verified);
    }
    output.swap(table);
    if (targets) targets->swap(measured);
    return XR_SUCCESS;
}

bool D3D11Frame::TransferFailed(const Report& report) const noexcept {
    return (report.depth.acquire && *report.depth.acquire >= 0 && depth.index >= depthImages.size()) ||
        (owner.depth && report.outcome == Outcome::WriteFailed) ||
        (transfer == TransferResult::ConversionFailed && !conversion.Ready());
}

// An allocated depth attachment and successful SRP callbacks alone say
// nothing about the final resolve. Reject clears, uniform buffers and the
// near/far endpoints used by the hidden-area mask. Only opted-in SRP pays
// for this synchronous check. Never inspect Unity's immediate context off-thread.
bool D3D11Frame::Resolved(ID3D11Texture2D* texture, D3D11_TEXTURE2D_DESC desc, bool floating) noexcept {
    const bool wide = desc.Format == DXGI_FORMAT_R32G8X24_TYPELESS || desc.Format == DXGI_FORMAT_D32_FLOAT_S8X24_UINT;
    desc.Format = !floating ? DXGI_FORMAT_R24G8_TYPELESS :
        wide ? DXGI_FORMAT_R32G8X24_TYPELESS : DXGI_FORMAT_R32_TYPELESS;
    if (readback) {
        D3D11_TEXTURE2D_DESC existing{};
        readback->GetDesc(&existing);
        if (existing.Format != desc.Format || existing.Width != desc.Width || existing.Height != desc.Height)
            readback.Reset();
    }
    if (!readback) {
        desc.Usage = D3D11_USAGE_STAGING;
        desc.BindFlags = desc.MiscFlags = 0;
        desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
        if (FAILED(owner.device->CreateTexture2D(&desc, nullptr, &readback))) return false;
    }
    auto* context = immediateContext.Context();
    context->CopyResource(readback.Get(), texture);
    D3D11_MAPPED_SUBRESOURCE mapped{};
    if (FAILED(context->Map(readback.Get(), 0, D3D11_MAP_READ, 0, &mapped))) return false;
    bool interior = false, varying = false, depthValid = true;
    uint32_t first = 0;
    for (UINT y = 0; y < desc.Height && depthValid; ++y) {
        auto* row = static_cast<const BYTE*>(mapped.pData) + size_t(y) * mapped.RowPitch;
        for (UINT x = 0; x < desc.Width; ++x) {
            uint32_t bits;
            std::memcpy(&bits, row + x * (wide ? 8 : 4), sizeof(bits));
            if (floating) {
                float z;
                std::memcpy(&z, &bits, sizeof(z));
                if (!(z >= 0 && z <= 1)) { depthValid = false; break; }
                interior |= z > 0 && z < 1;
            } else {
                bits &= 0xffffffu;
                interior |= bits > 0 && bits < 0xffffffu;
            }
            if (!x && !y) first = bits;
            varying |= bits != first;
            if (!floating && varying && interior) break;
        }
        if (!floating && varying && interior) break;
    }
    context->Unmap(readback.Get(), 0);
    return depthValid && varying && interior;
}

bool D3D11Frame::WriteStereo(const Frame& frame, uint32_t index) noexcept {
    if (index >= images.size()) return false;
    auto* target = images[index].texture;
    auto eyes = source->Render(frame, views);
    D3D11_TEXTURE2D_DESC depthSource{};
    bool floating = false;
    submitDepth = owner.depth != XR_NULL_HANDLE;
    const bool optionalSrp = WarpEnabled() && eyes.depth.verifyResolved;
    auto verifyDepth = [&]() {
        const auto& z = eyes.depth;
        transfer = TransferResult::DepthLayout;
        // A color-only flip would misregister depth and motion.
        if (eyes.orientation != EyeOrientation::TopDown) return false;
        if (!z.left || !z.right || z.left == z.right ||
            !(z.nearMeters > 0 && z.farMeters > z.nearMeters && std::isfinite(z.farMeters)) ||
            z.reversed > 1) return false;
        if (Aliases(depthImages, z.left, z.right)) return false;
        for (auto* texture : {z.left, z.right}) {
            VerifiedD3D11Target input;
            if (!input.TryVerify(owner.device, texture)) return false;
            const auto& desc = input.Desc();
            if (desc.Width != owner.width || desc.Height != owner.height ||
                desc.ArraySize != 1 || desc.MipLevels != 1 || desc.SampleDesc.Count != 1 ||
                desc.SampleDesc.Quality != 0 || desc.Usage != D3D11_USAGE_DEFAULT ||
                !(desc.BindFlags & D3D11_BIND_DEPTH_STENCIL) || desc.CPUAccessFlags)
                return false;
            if (depthSource.Format != DXGI_FORMAT_UNKNOWN && depthSource.Format != desc.Format) {
                transfer = TransferResult::DepthFormat;
                return false;
            }
            depthSource = desc;
        }
        switch (depthSource.Format) {
        case DXGI_FORMAT_R24G8_TYPELESS:
        case DXGI_FORMAT_D24_UNORM_S8_UINT: break;
        case DXGI_FORMAT_R32_TYPELESS:
        case DXGI_FORMAT_D32_FLOAT:
        case DXGI_FORMAT_R32G8X24_TYPELESS:
        case DXGI_FORMAT_D32_FLOAT_S8X24_UINT: floating = true; break;
        default:
            transfer = TransferResult::DepthFormat;
            return false;
        }
        if (z.verifyResolved && (!Resolved(z.left, depthSource, floating) || !Resolved(z.right, depthSource, floating))) {
            transfer = TransferResult::DepthUnverified;
            return false;
        }
        return true;
    };
    if (submitDepth && (!depth.index || *depth.index >= depthImages.size())) {
        transfer = TransferResult::DepthIndex;
        return false;
    }
    // A warp-only session still needs the same resolved SRP attachments.
    // An invalid optional source must never publish stale KHR depth either.
    if ((submitDepth || (optionalSrp && eyes.warp.continuity && valid == 3)) && !verifyDepth()) {
        if (!optionalSrp) return false;
        submitDepth = false;
        eyes.warp = {};
    }
    if (Aliases(images, eyes.left, eyes.right)) {
        transfer = TransferResult::AliasedTexture;
        return false;
    }
    transfer = CopyStereoD3D11Verified(owner.device, immediateContext, imageTargets[index],
        eyes.left, eyes.right, target, eyes.encoding,
        owner.format, &conversion, owner.runtimeSharedColorCopy, eyes.orientation);
    if (transfer != TransferResult::CopiesIssued) return false;
    if (submitDepth) {
        const auto& z = eyes.depth;
        auto* destination = depthImages[*depth.index].texture;
        ID3D11DeviceContext* context = immediateContext.Context();
        if (floating) {
            if (!floatDepth.Draw(owner.device, context, z.left, z.right, destination, depthSource)) {
                transfer = FAILED(owner.device->GetDeviceRemovedReason()) ?
                    TransferResult::DeviceLost : TransferResult::DepthConversion;
                return false;
            }
        } else {
            context->CopySubresourceRegion(destination, 0, 0, 0, 0, z.left, 0, nullptr);
            context->CopySubresourceRegion(destination, 1, 0, 0, 0, z.right, 0, nullptr);
        }
        if (FAILED(owner.device->GetDeviceRemovedReason())) {
            transfer = TransferResult::DeviceLost;
            return false;
        }
        // nearZ/farZ are distances at minDepth/maxDepth respectively.
        nearZ = z.reversed ? z.farMeters : z.nearMeters;
        farZ = z.reversed ? z.nearMeters : z.farMeters;
    }
    if (WarpEnabled()) PrepareWarp(frame, eyes);
    const auto& targetDesc = imageTargets[index].Desc();
    if (!owner.depth && !WarpEnabled() &&
        eyes.subRectExtent.width > 0 && eyes.subRectExtent.height > 0 &&
        static_cast<uint32_t>(eyes.subRectExtent.width) <= targetDesc.Width &&
        static_cast<uint32_t>(eyes.subRectExtent.height) <= targetDesc.Height) {
        extent = eyes.subRectExtent;
    } else {
        extent = {static_cast<int32_t>(targetDesc.Width), static_cast<int32_t>(targetDesc.Height)};
    }
    return true;
}

void D3D11Frame::ChainExtensions(const Frame& frame, detail::Projection& projection) noexcept {
    // Reached only after successful release. Keep private copies because Unity
    // overwrites both eye attachments on its next draw.
    if (seed && (!eligible || converted)) {
        for (unsigned eye = 0; eye < 2; ++eye)
            immediateContext.Context()->CopyResource(history[eye].Get(), current[eye]);
        previous = frame;
    }
    current[0] = current[1] = nullptr;
    projection.extensions.AttachCopied(
        projection.pair, submitDepth ? owner.depth : XR_NULL_HANDLE, nearZ, farZ,
        converted, owner.motion, owner.warpDepth, owner.warpExtent, delta, warpNear, warpFar);
}

}
