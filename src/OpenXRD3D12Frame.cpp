#include "OpenXRD3D12Frame.h"

namespace ugevr::openxr {

XrResult D3D12Frame::Initialize() {
    if (!images.empty()) return XR_ERROR_CALL_ORDER_INVALID;
    if (!owner.session || !owner.space || !owner.color || owner.graphics.type != XR_TYPE_GRAPHICS_BINDING_D3D12_KHR ||
        !xr.enumerate || !xr.wait || !xr.begin || !xr.locate || !xr.acquire ||
        !xr.waitImage || !xr.release || !xr.end)
        return XR_ERROR_VALIDATION_FAILURE;

    if (copy.Poll() != d3d12::Result::Ready) return XR_ERROR_GRAPHICS_DEVICE_INVALID;
    uint32_t count = 0;
    auto result = xr.enumerate(owner.color, 0, &count, nullptr);
    if (result != XR_SUCCESS) return result;
    if (!count) return XR_ERROR_RUNTIME_FAILURE;
    std::vector<XrSwapchainImageD3D12KHR> table(count, {XR_TYPE_SWAPCHAIN_IMAGE_D3D12_KHR});
    uint32_t written = 0;
    result = xr.enumerate(owner.color, count, &written,
        reinterpret_cast<XrSwapchainImageBaseHeader*>(table.data()));
    if (result != XR_SUCCESS) return result;
    if (written != count) return XR_ERROR_RUNTIME_FAILURE;
    std::vector<XrExtent2Di> extents;
    extents.reserve(count);
    for (const auto& image : table) {
        if (!image.texture) return XR_ERROR_RUNTIME_FAILURE;
        const auto desc = image.texture->GetDesc();
        extents.push_back({static_cast<int32_t>(desc.Width), static_cast<int32_t>(desc.Height)});
    }
    images.swap(table);
    imageExtents.swap(extents);
    return XR_SUCCESS;
}

D3D12StereoReport D3D12Frame::Run(uint64_t generation, uint64_t number, D3D12StereoSource& producer) noexcept {
    std::array<XrView, 2> predicted{};
    auto report = Predict(generation, number, predicted);
    if (report.outcome != Outcome::Predicted) return {report, {}, {}};
    return Finish(report.frame, &producer);
}

Report D3D12Frame::Predict(uint64_t generation, uint64_t number, std::array<XrView, 2>& predicted,
                           bool* positionTracked) noexcept {
    if (positionTracked) *positionTracked = false;
    if (images.empty()) return {{generation, number, 0}};
    auto report = loop.Predict(generation, number);
    if (report.outcome == Outcome::Predicted) {
        predicted = views;
        if (positionTracked) *positionTracked = trackedPosition;
    }
    return report;
}

D3D12StereoReport D3D12Frame::Finish(const Frame& frame, D3D12StereoSource* producer) noexcept {
    source = producer;
    acquired.reset();
    transfer.reset();
    auto report = loop.Finish(frame, producer != nullptr);
    source = nullptr;
    if ((acquired && *acquired >= images.size()) || transfer == d3d12::Result::DeviceLost ||
        transfer == d3d12::Result::SignalFailed) {
        report.teardownRequired = true;
        loop.Stop();
    }
    return {report, acquired, transfer};
}

int32_t D3D12Frame::WaitFrame(int64_t& time, bool& render) noexcept {
    XrFrameWaitInfo info{XR_TYPE_FRAME_WAIT_INFO};
    XrFrameState state{XR_TYPE_FRAME_STATE};
    auto result = xr.wait(owner.session, &info, &state);
    if (XR_SUCCEEDED(result)) {
        time = state.predictedDisplayTime;
        render = state.shouldRender == XR_TRUE;
    }
    return result;
}

int32_t D3D12Frame::BeginFrame() noexcept {
    XrFrameBeginInfo info{XR_TYPE_FRAME_BEGIN_INFO};
    return xr.begin(owner.session, &info);
}

int32_t D3D12Frame::LocateStereo(const Frame& frame, bool& valid) noexcept {
    XrViewLocateInfo info{XR_TYPE_VIEW_LOCATE_INFO, nullptr,
        XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO, frame.displayTime, owner.space};
    XrViewState state{XR_TYPE_VIEW_STATE};
    views.fill(XrView{XR_TYPE_VIEW});
    uint32_t count = 0;
    auto result = xr.locate(owner.session, &info, &state, 2, &count, views.data());
    constexpr auto required = XR_VIEW_STATE_ORIENTATION_VALID_BIT | XR_VIEW_STATE_POSITION_VALID_BIT;
    valid = result == XR_SUCCESS && count == 2 && (state.viewStateFlags & required) == required;
    trackedPosition = valid && (state.viewStateFlags & XR_VIEW_STATE_POSITION_TRACKED_BIT) != 0;
    return result;
}

int32_t D3D12Frame::Acquire(uint32_t& index) noexcept {
    XrSwapchainImageAcquireInfo info{XR_TYPE_SWAPCHAIN_IMAGE_ACQUIRE_INFO};
    auto result = xr.acquire(owner.color, &info, &index);
    if (XR_SUCCEEDED(result)) acquired = index;
    return result;
}

int32_t D3D12Frame::WaitImage(int64_t timeout) noexcept {
    XrSwapchainImageWaitInfo info{XR_TYPE_SWAPCHAIN_IMAGE_WAIT_INFO, nullptr, timeout};
    return xr.waitImage(owner.color, &info);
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
    // Reject even an unselected runtime image before inspecting either eye.
    for (const auto& image : images) {
        if (eyes.left.resource == image.texture || eyes.right.resource == image.texture) {
            transfer = d3d12::Result::InvalidTexture;
            return false;
        }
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

int32_t D3D12Frame::Release() noexcept {
    XrSwapchainImageReleaseInfo info{XR_TYPE_SWAPCHAIN_IMAGE_RELEASE_INFO};
    return xr.release(owner.color, &info);
}

int32_t D3D12Frame::EndFrame(const Frame& frame, bool project) noexcept {
    XrFrameEndInfo info{XR_TYPE_FRAME_END_INFO, nullptr, frame.displayTime, owner.blend};
    if (!project) return xr.end(owner.session, &info);

    XrCompositionLayerProjectionView pair[2];
    XrCompositionLayerDepthInfoKHR depthInfos[2];
    XrCompositionLayerSpaceWarpInfoFB spaceWarpInfos[2];
    for (uint32_t i = 0; i < 2; ++i) {
        pair[i] = {XR_TYPE_COMPOSITION_LAYER_PROJECTION_VIEW, nullptr, views[i].pose,
            views[i].fov, {owner.color, {{0, 0}, extent}, i}};
    }

    if ((owner.depthExtensionEnabled || owner.spaceWarpExtensionEnabled) && source) {
        D3D12ProjectionExtensions ext{};
        if (source->FillProjectionExtensions(frame, ext) &&
            ext.ownerSession == owner.session &&
            ext.frameDisplayTime == frame.displayTime) {
            bool depthReady = owner.depthExtensionEnabled &&
                              ext.enableDepthLayer &&
                              ext.depthImageReleasedForFrame;
            if (depthReady) {
                depthInfos[0] = {};
                depthInfos[1] = {};
                for (uint32_t i = 0; i < 2; ++i) {
                    if (!ugevr::depth::BuildDepthLayerInfo(
                            ext.depth[i], ext.depthSwapchain, i, ext.depthRect, depthInfos[i])) {
                        depthReady = false;
                        break;
                    }
                }
            }
            bool spaceWarpReady = owner.spaceWarpExtensionEnabled &&
                                  ext.enableSpaceWarp &&
                                  ext.depthImageReleasedForFrame &&
                                  ext.motionImageReleasedForFrame;
            if (spaceWarpReady) {
                spaceWarpInfos[0] = {};
                spaceWarpInfos[1] = {};
                for (uint32_t i = 0; i < 2; ++i) {
                    if (!ugevr::depth::BuildSpaceWarpLayerInfo(
                            ext.depth[i], ext.motion[i], ext.appSpaceDelta,
                            ext.depthSwapchain, ext.motionSwapchain, i,
                            ext.depthRect, ext.motionRect, spaceWarpInfos[i])) {
                        spaceWarpReady = false;
                        break;
                    }
                }
            }
            for (uint32_t i = 0; i < 2; ++i) {
                const void* tail = nullptr;
                if (spaceWarpReady) {
                    spaceWarpInfos[i].next = tail;
                    tail = &spaceWarpInfos[i];
                }
                if (depthReady) {
                    depthInfos[i].next = tail;
                    tail = &depthInfos[i];
                }
                pair[i].next = tail;
            }
        }
    }

    XrCompositionLayerProjection layer{XR_TYPE_COMPOSITION_LAYER_PROJECTION, nullptr,
        0, owner.space, 2, pair};
    const auto* base = reinterpret_cast<const XrCompositionLayerBaseHeader*>(&layer);
    info.layerCount = 1;
    info.layers = &base;
    return xr.end(owner.session, &info);
}

}
