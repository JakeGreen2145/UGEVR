#include "OpenXRD3D11Frame.h"

namespace ugevr::openxr {
using Microsoft::WRL::ComPtr;

XrResult D3D11Frame::WarpImages(XrSwapchain chain, std::vector<XrSwapchainImageD3D11KHR>& table) {
    auto result = Enumerate(chain, XR_TYPE_SWAPCHAIN_IMAGE_D3D11_KHR, table);
    if (result != XR_SUCCESS) return result;
    for (const auto& image : table) {
        VerifiedD3D11Target target;
        if (!target.TryVerify(owner.device, image.texture)) return XR_ERROR_GRAPHICS_DEVICE_INVALID;
        const auto& d = target.Desc();
        if (d.Width != static_cast<UINT>(owner.warpExtent.width) ||
            d.Height != static_cast<UINT>(owner.warpExtent.height) ||
            d.MipLevels != 1 || d.ArraySize != 2 || d.SampleDesc.Count != 1 || d.SampleDesc.Quality ||
            d.Usage != D3D11_USAGE_DEFAULT || !(d.BindFlags & D3D11_BIND_SHADER_RESOURCE))
            return XR_ERROR_VALIDATION_FAILURE;
        if (chain == owner.motion) {
            if (!(d.BindFlags & D3D11_BIND_RENDER_TARGET) ||
                (d.Format != DXGI_FORMAT_R16G16B16A16_FLOAT && d.Format != DXGI_FORMAT_R16G16B16A16_TYPELESS))
                return XR_ERROR_SWAPCHAIN_FORMAT_UNSUPPORTED;
        } else if (!(d.BindFlags & D3D11_BIND_DEPTH_STENCIL) ||
                   depth::DepthDsvFormat(d.Format) != owner.warpFormat ||
                   Aliases(depthImages, image.texture, image.texture))
            return XR_ERROR_SWAPCHAIN_FORMAT_UNSUPPORTED;
    }
    return XR_SUCCESS;
}

// Called with the eye's motion RTV bound. SRP also binds the resolved
// eye DSV. Unity may recycle the motion texture immediately after this event.
void D3D11Frame::CaptureMotion(const Frame& frame, unsigned eye) noexcept {
    if (!WarpEnabled() || eye > 1) return;
    if (captured.number != frame.number || captured.generation != frame.generation) {
        seen = valid = 0;
        captured = frame;
    }
    // Only one left event followed by one right event is admissible.
    if (seen != eye) {
        seen = 3;
        valid = 0;
        return;
    }
    const unsigned bit = 1u << eye;
    seen |= bit;
    auto* context = immediateContext.Context();
    ComPtr<ID3D11RenderTargetView> rtv;
    ComPtr<ID3D11DepthStencilView> dsv;
    context->OMGetRenderTargets(1, &rtv, &dsv);
    if (!rtv) return;
    capturedDepth[eye] = 0;
    if (dsv) {
        ComPtr<ID3D11Resource> depthResource;
        ComPtr<ID3D11Texture2D> depthTexture;
        dsv->GetResource(&depthResource);
        if (SUCCEEDED(depthResource.As(&depthTexture)))
            capturedDepth[eye] = reinterpret_cast<uintptr_t>(depthTexture.Get());
    }
    D3D11_RENDER_TARGET_VIEW_DESC view{};
    rtv->GetDesc(&view);
    if (view.ViewDimension != D3D11_RTV_DIMENSION_TEXTURE2D || view.Texture2D.MipSlice ||
        (view.Format != DXGI_FORMAT_R16G16_FLOAT && view.Format != DXGI_FORMAT_R32G32_FLOAT)) return;
    ComPtr<ID3D11Resource> resource;
    ComPtr<ID3D11Texture2D> texture;
    rtv->GetResource(&resource);
    if (FAILED(resource.As(&texture))) return;
    D3D11_TEXTURE2D_DESC d{}, cached{};
    texture->GetDesc(&d);
    const auto typeless = view.Format == DXGI_FORMAT_R16G16_FLOAT ?
        DXGI_FORMAT_R16G16_TYPELESS : DXGI_FORMAT_R32G32_TYPELESS;
    if ((d.Format != view.Format && d.Format != typeless) || d.Width != owner.width || d.Height != owner.height ||
        d.ArraySize != 1 || d.MipLevels != 1 || d.SampleDesc.Count != 1 || d.SampleDesc.Quality ||
        d.Usage != D3D11_USAGE_DEFAULT || d.CPUAccessFlags || !(d.BindFlags & D3D11_BIND_RENDER_TARGET)) return;
    if (vectors[eye]) vectors[eye]->GetDesc(&cached);
    if (cached.Format != view.Format) {
        vectors[eye].Reset();
        d.Format = view.Format;
        d.BindFlags = D3D11_BIND_SHADER_RESOURCE;
        d.MiscFlags = d.CPUAccessFlags = 0;
        if (FAILED(owner.device->CreateTexture2D(&d, nullptr, &vectors[eye]))) return;
    }
    context->CopyResource(vectors[eye].Get(), texture.Get());
    valid |= bit;
}

void D3D11Frame::PrepareWarp(const Frame& frame, const Eyes& eyes) noexcept {
    const auto prior = previous;
    previous = {};
    seed = eligible = converted = false;
    const auto& z = eyes.depth;
    if (captured.number != frame.number || captured.generation != frame.generation ||
        captured.displayTime != frame.displayTime || valid != 3 || !trackingContinuous ||
        !eyes.warp.continuity || eyes.warp.continuity > 2 || !z.left || !z.right || z.left == z.right ||
        !(z.nearMeters > 0 && z.farMeters > z.nearMeters && std::isfinite(z.farMeters)) || z.reversed > 1 ||
        Aliases(warpDepthImages, z.left, z.right)) return;

    current[0] = z.left;
    current[1] = z.right;
    DXGI_FORMAT format = DXGI_FORMAT_UNKNOWN, mv = DXGI_FORMAT_UNKNOWN;
    for (unsigned i = 0; i < 2; ++i) {
        if (z.verifyResolved && capturedDepth[i] != reinterpret_cast<uintptr_t>(current[i])) return;
        VerifiedD3D11Target target;
        if (!target.TryVerify(owner.device, current[i])) return;
        auto d = target.Desc();
        D3D11_TEXTURE2D_DESC motionDesc{};
        vectors[i]->GetDesc(&motionDesc);
        if (d.Width != owner.width || d.Height != owner.height || d.ArraySize != 1 || d.MipLevels != 1 ||
            d.SampleDesc.Count != 1 || d.SampleDesc.Quality || d.Usage != D3D11_USAGE_DEFAULT ||
            !(d.BindFlags & D3D11_BIND_DEPTH_STENCIL) || d.CPUAccessFlags ||
            depth::DepthSrvFormat(d.Format) == DXGI_FORMAT_UNKNOWN ||
            (i && (d.Format != format || motionDesc.Format != mv))) return;
        format = d.Format;
        mv = motionDesc.Format;
        D3D11_TEXTURE2D_DESC cached{};
        if (history[i]) history[i]->GetDesc(&cached);
        if (cached.Format != format) {
            history[i].Reset();
            d.MiscFlags = d.CPUAccessFlags = d.BindFlags = 0;
            if (FAILED(owner.device->CreateTexture2D(&d, nullptr, &history[i]))) return;
        }
    }
    const float nearValue = z.reversed ? z.farMeters : z.nearMeters;
    const float farValue = z.reversed ? z.nearMeters : z.farMeters;
    delta = eyes.warp.delta;
    seed = true;
    eligible = eyes.warp.continuity == 2 && detail::Consecutive(prior, frame) && ViewsContinuous() &&
        detail::ContinuousPose({{0, 0, 0, 1}, {}}, delta) && previousFormat == format &&
        previousMotion == mv && nearValue == warpNear && farValue == warpFar;
    previousFormat = format;
    previousMotion = mv;
    warpNear = nearValue;
    warpFar = farValue;
}

void D3D11Frame::WriteWarp() noexcept {
    if (!motion.index || !warpDepth.index || *motion.index >= motionImages.size() ||
        *warpDepth.index >= warpDepthImages.size()) return;
    SpaceWarpConvertOptions options{};
    options.hasVerifiedSameSurfaceDepthHistory = true;
    for (unsigned i = 0; i < 2; ++i) {
        depth::MotionVectorCaptureDescriptor descriptor{};
        bool skip = true;
        if (!converter.Convert(owner.device, immediateContext.Context(), vectors[i].Get(), current[i],
                history[i].Get(), motionImages[*motion.index].texture, i, options, descriptor, skip,
                warpDepthImages[*warpDepth.index].texture, owner.warpFormat) ||
            skip || !depth::IsSpaceWarpCompatibleMotion(descriptor)) return;
    }
    converted = true;
}
}
