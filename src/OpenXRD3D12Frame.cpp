#include "OpenXRD3D12Frame.h"

namespace ugevr::openxr {

XrResult D3D12Frame::Initialize() {
    if (!images.empty()) return XR_ERROR_CALL_ORDER_INVALID;
    if (!owner.session || !owner.space || !owner.color || owner.graphics.type != XR_TYPE_GRAPHICS_BINDING_D3D12_KHR ||
        !xr.Complete())
        return XR_ERROR_VALIDATION_FAILURE;

    if (copy.Poll() != d3d12::Result::Ready) return XR_ERROR_GRAPHICS_DEVICE_INVALID;
    std::vector<XrSwapchainImageD3D12KHR> table;
    auto result = Enumerate(owner.color, XR_TYPE_SWAPCHAIN_IMAGE_D3D12_KHR, table);
    if (result != XR_SUCCESS) return result;
    std::vector<XrExtent2Di> extents;
    extents.reserve(table.size());
    for (const auto& image : table) {
        const auto desc = image.texture->GetDesc();
        extents.push_back({static_cast<int32_t>(desc.Width), static_cast<int32_t>(desc.Height)});
    }
    images.swap(table);
    imageExtents.swap(extents);
    return XR_SUCCESS;
}

bool D3D12Frame::TransferFailed(const Report&) const noexcept {
    return transfer == d3d12::Result::SignalFailed;
}

bool D3D12Frame::WriteStereo(const Frame& frame, uint32_t index) noexcept {
    if (index >= images.size()) return false;
    const auto status = copy.SlotReady();
    if (status != d3d12::Result::Ready && status != d3d12::Result::Complete) {
        transfer = status;
        return false;
    }
    auto* target = images[index].texture;
    auto eyes = source->Render(frame, views);
    if (Aliases(images, eyes.left.resource, eyes.right.resource)) {
        transfer = d3d12::Result::InvalidTexture;
        return false;
    }
    // XR_KHR_D3D12_enable orders release on the binding queue. Copy enqueues
    // both restores before returning. Its fence guards reuse and destruction.
    const d3d12::Stereo pair{eyes.left, eyes.right, {target, D3D12_RESOURCE_STATE_RENDER_TARGET}};
    if (source->IsStaged())
        transfer = copy.CopyStaged(frame.generation, pair);
    else
        transfer = copy.CopyXR(eyes.producer, frame.generation, pair, owner.runtimeFormat);
    if (transfer != d3d12::Result::Queued) return false;
    extent = imageExtents[index];
    return true;
}

void D3D12Frame::ChainExtensions(const Frame& frame, detail::Projection& projection) noexcept {
    if ((!owner.depthExtensionEnabled && !owner.spaceWarpExtensionEnabled) || !source) return;
    const auto prior = previous;
    previous = {};
    D3D12ProjectionExtensions ext{};
    if (!source->FillProjectionExtensions(frame, ext) ||
        !ext.Admit(owner.session, frame.displayTime, owner.depthExtensionEnabled, owner.spaceWarpExtensionEnabled)) return;
    if (ext.enableSpaceWarp) {
        const bool extentOk = trackingContinuous && !ext.appSpaceDelta.frameSkip &&
            owner.warpExtent.width > 0 && owner.warpExtent.height > 0 &&
            ext.motionRect.offset.x == 0 && ext.motionRect.offset.y == 0 &&
            ext.motionRect.extent.width == owner.warpExtent.width &&
            ext.motionRect.extent.height == owner.warpExtent.height &&
            ext.motion[0].target.width == static_cast<uint32_t>(owner.warpExtent.width) &&
            ext.motion[0].target.height == static_cast<uint32_t>(owner.warpExtent.height) &&
            ext.motion[1].target.width == static_cast<uint32_t>(owner.warpExtent.width) &&
            ext.motion[1].target.height == static_cast<uint32_t>(owner.warpExtent.height);
        XrCompositionLayerSpaceWarpInfoFB probe{};
        const bool probeOk = extentOk && ugevr::depth::BuildSpaceWarpLayerInfo(
            ext.depth[0], ext.motion[0], ext.appSpaceDelta, ext.depthSwapchain, ext.motionSwapchain,
            0, ext.depthRect, ext.motionRect, probe);
        if (probeOk) {
            previous = frame;
            ext.enableSpaceWarp = detail::Consecutive(prior, frame) && ViewsContinuous() &&
                detail::ContinuousPose({{0, 0, 0, 1}, {}}, probe.appSpaceDeltaPose) &&
                previousNear == probe.nearZ && previousFar == probe.farZ;
            previousNear = probe.nearZ;
            previousFar = probe.farZ;
        } else {
            ext.enableSpaceWarp = false;
        }
    }
    (void)projection.extensions.AttachToViews(projection.pair, ext);
}

}
