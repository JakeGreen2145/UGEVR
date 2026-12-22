#include "OpenXRD3D11Frame.h"
#include <cmath>

namespace ugevr::openxr {

XrResult D3D11Frame::Initialize() {
    if (!images.empty()) return XR_ERROR_CALL_ORDER_INVALID;
    if (!owner.session || !owner.space || !owner.color || !owner.device ||
        !xr.enumerate || !xr.wait || !xr.begin || !xr.locate || !xr.acquire ||
        !xr.waitImage || !xr.release || !xr.end)
        return XR_ERROR_VALIDATION_FAILURE;

    std::vector<XrSwapchainImageD3D11KHR> colors;
    std::vector<D3D11_TEXTURE2D_DESC> descs;
    auto result = Images(owner.color, colors, &descs);
    if (result != XR_SUCCESS) return result;
    if (owner.depth) {
        result = Images(owner.depth, depthImages);
        if (result != XR_SUCCESS) return result;
    }
    if (owner.fallback != SceneColor::Exact && !conversion.Initialize(owner.device, owner.fallback, owner.format))
        return XR_ERROR_FEATURE_UNSUPPORTED;
    owner.device->GetImmediateContext(&immediateContext);
    if (!immediateContext) return XR_ERROR_GRAPHICS_DEVICE_INVALID;
    images.swap(colors);
    imageDescs.swap(descs);
    return XR_SUCCESS;
}

XrResult D3D11Frame::Images(XrSwapchain chain, std::vector<XrSwapchainImageD3D11KHR>& output,
                            std::vector<D3D11_TEXTURE2D_DESC>* descs) {
    uint32_t count = 0;
    auto result = xr.enumerate(chain, 0, &count, nullptr);
    if (result != XR_SUCCESS) return result;
    if (!count) return XR_ERROR_RUNTIME_FAILURE;
    std::vector<XrSwapchainImageD3D11KHR> table(count, {XR_TYPE_SWAPCHAIN_IMAGE_D3D11_KHR});
    std::vector<D3D11_TEXTURE2D_DESC> measured;
    if (descs) measured.reserve(count);
    uint32_t written = 0;
    result = xr.enumerate(chain, count, &written,
        reinterpret_cast<XrSwapchainImageBaseHeader*>(table.data()));
    if (result != XR_SUCCESS) return result;
    if (written != count) return XR_ERROR_RUNTIME_FAILURE;
    // A replacement device can share the old adapter LUID. Validate the
    // whole borrowed image table before publishing a new generation.
    for (const auto& image : table) {
        if (!image.texture) return XR_ERROR_RUNTIME_FAILURE;
        ID3D11Device* device = nullptr;
        image.texture->GetDevice(&device);
        const bool matches = device == owner.device;
        device->Release();
        if (!matches) return XR_ERROR_GRAPHICS_DEVICE_INVALID;
        D3D11_TEXTURE2D_DESC desc{};
        image.texture->GetDesc(&desc);
        if (owner.depth && (desc.Width != owner.width || desc.Height != owner.height ||
            desc.ArraySize != 2 || desc.MipLevels != 1 || desc.SampleDesc.Count != 1 ||
            desc.SampleDesc.Quality != 0 || desc.Usage != D3D11_USAGE_DEFAULT))
            return XR_ERROR_VALIDATION_FAILURE;
        if (chain == owner.depth) {
            if ((desc.Format != DXGI_FORMAT_R24G8_TYPELESS && desc.Format != DXGI_FORMAT_D24_UNORM_S8_UINT) ||
                !(desc.BindFlags & D3D11_BIND_DEPTH_STENCIL))
                return XR_ERROR_SWAPCHAIN_FORMAT_UNSUPPORTED;
        } else if (owner.format != DXGI_FORMAT_UNKNOWN && !MatchesStorage(desc.Format, owner.format))
            return XR_ERROR_SWAPCHAIN_FORMAT_UNSUPPORTED;
        if (descs) measured.push_back(desc);
    }
    output.swap(table);
    if (descs) descs->swap(measured);
    return XR_SUCCESS;
}

StereoReport D3D11Frame::Run(uint64_t generation, uint64_t number, StereoSource& producer) noexcept {
    std::array<XrView, 2> predicted{};
    auto report = Predict(generation, number, predicted);
    if (report.outcome != Outcome::Predicted) return {report, {}, {}};
    return Finish(report.frame, &producer);
}

Report D3D11Frame::Predict(uint64_t generation, uint64_t number, std::array<XrView, 2>& predicted) noexcept {
    if (images.empty()) return {{generation, number, 0}};
    auto report = loop.Predict(generation, number);
    if (report.outcome == Outcome::Predicted) predicted = views;
    return report;
}

StereoReport D3D11Frame::Finish(const Frame& frame, StereoSource* producer) noexcept {
    source = producer;
    acquired.reset();
    transfer.reset();
    auto report = loop.Finish(frame, producer != nullptr);
    source = nullptr;
    if ((acquired && *acquired >= images.size()) ||
        (report.depth.acquire && *report.depth.acquire >= 0 && depth.index >= depthImages.size()) ||
        (owner.depth && report.outcome == Outcome::WriteFailed) ||
        transfer == TransferResult::DeviceLost ||
        (transfer == TransferResult::ConversionFailed && !conversion.Ready())) {
        report.teardownRequired = true;
        loop.Stop();
    }
    return {report, acquired, transfer};
}

int32_t D3D11Frame::WaitFrame(int64_t& time, bool& render) noexcept {
    XrFrameWaitInfo info{XR_TYPE_FRAME_WAIT_INFO};
    XrFrameState state{XR_TYPE_FRAME_STATE};
    auto result = xr.wait(owner.session, &info, &state);
    if (XR_SUCCEEDED(result)) {
        time = state.predictedDisplayTime;
        // Never expose the transition frame to a producer using old calibration.
        render = state.shouldRender == XR_TRUE && (!localChange || time < localChange);
    }
    return result;
}

int32_t D3D11Frame::BeginFrame() noexcept {
    XrFrameBeginInfo info{XR_TYPE_FRAME_BEGIN_INFO};
    return xr.begin(owner.session, &info);
}

int32_t D3D11Frame::LocateStereo(const Frame& frame, bool& valid) noexcept {
    XrViewLocateInfo info{XR_TYPE_VIEW_LOCATE_INFO, nullptr,
        XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO, frame.displayTime, owner.space};
    XrViewState state{XR_TYPE_VIEW_STATE};
    views.fill(XrView{XR_TYPE_VIEW});
    uint32_t count = 0;
    auto result = xr.locate(owner.session, &info, &state, 2, &count, views.data());
    constexpr auto required = XR_VIEW_STATE_ORIENTATION_VALID_BIT | XR_VIEW_STATE_POSITION_VALID_BIT;
    valid = result == XR_SUCCESS && count == 2 && (state.viewStateFlags & required) == required;
    return result;
}

int32_t D3D11Frame::Acquire(uint32_t& index) noexcept {
    XrSwapchainImageAcquireInfo info{XR_TYPE_SWAPCHAIN_IMAGE_ACQUIRE_INFO};
    auto result = xr.acquire(owner.color, &info, &index);
    if (XR_SUCCEEDED(result)) acquired = index;
    return result;
}

int32_t D3D11Frame::WaitImage(int64_t timeout) noexcept {
    XrSwapchainImageWaitInfo info{XR_TYPE_SWAPCHAIN_IMAGE_WAIT_INFO, nullptr, timeout};
    return xr.waitImage(owner.color, &info);
}

int32_t D3D11Frame::DepthChain::Acquire(uint32_t& acquiredIndex) noexcept {
    XrSwapchainImageAcquireInfo info{XR_TYPE_SWAPCHAIN_IMAGE_ACQUIRE_INFO};
    auto result = xr.acquire(handle, &info, &acquiredIndex);
    index = acquiredIndex;
    return result;
}

int32_t D3D11Frame::DepthChain::WaitImage(int64_t timeout) noexcept {
    XrSwapchainImageWaitInfo info{XR_TYPE_SWAPCHAIN_IMAGE_WAIT_INFO, nullptr, timeout};
    return xr.waitImage(handle, &info);
}

int32_t D3D11Frame::DepthChain::Release() noexcept {
    XrSwapchainImageReleaseInfo info{XR_TYPE_SWAPCHAIN_IMAGE_RELEASE_INFO};
    return xr.release(handle, &info);
}

bool D3D11Frame::WriteStereo(const Frame& frame, uint32_t index) noexcept {
    if (index >= images.size()) return false;
    auto* target = images[index].texture;
    auto eyes = source->Render(frame, views);
    D3D11_TEXTURE2D_DESC depthSource{};
    bool floating = false;
    if (owner.depth) {
        const auto& z = eyes.depth;
        transfer = TransferResult::DepthIndex;
        if (depth.index >= depthImages.size()) return false;
        transfer = TransferResult::DepthLayout;
        if (!z.left || !z.right || z.left == z.right ||
            !(z.nearMeters > 0 && z.farMeters > z.nearMeters && std::isfinite(z.farMeters)) ||
            z.reversed > 1) return false;
        for (const auto& image : depthImages)
            if (image.texture == z.left || image.texture == z.right) return false;
        for (auto* texture : {z.left, z.right}) {
            Microsoft::WRL::ComPtr<ID3D11Device> device;
            texture->GetDevice(&device);
            D3D11_TEXTURE2D_DESC desc{};
            texture->GetDesc(&desc);
            if (device.Get() != owner.device || desc.Width != owner.width || desc.Height != owner.height ||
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
    }
    // Reject even an unselected runtime image before inspecting either eye.
    for (const auto& image : images) {
        if (eyes.left == image.texture || eyes.right == image.texture) {
            transfer = TransferResult::AliasedTexture;
            return false;
        }
    }
    transfer = CopyStereoD3D11(owner.device, eyes.left, eyes.right, target, eyes.encoding,
        owner.format, owner.fallback != SceneColor::Exact ? &conversion : nullptr, owner.runtimeSharedColorCopy,
        immediateContext.Get(), &imageDescs[index]);
    if (transfer != TransferResult::CopiesIssued) return false;
    if (owner.depth) {
        const auto& z = eyes.depth;
        auto* destination = depthImages[depth.index].texture;
        ID3D11DeviceContext* context = immediateContext.Get();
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
    extent = {static_cast<int32_t>(imageDescs[index].Width), static_cast<int32_t>(imageDescs[index].Height)};
    return true;
}

int32_t D3D11Frame::Release() noexcept {
    XrSwapchainImageReleaseInfo info{XR_TYPE_SWAPCHAIN_IMAGE_RELEASE_INFO};
    return xr.release(owner.color, &info);
}

int32_t D3D11Frame::EndFrame(const Frame& frame, bool project) noexcept {
    XrFrameEndInfo info{XR_TYPE_FRAME_END_INFO, nullptr, frame.displayTime, owner.blend};
    if (!project) return xr.end(owner.session, &info);

    XrCompositionLayerProjectionView pair[2]{};
    XrCompositionLayerDepthInfoKHR depths[2]{};
    for (uint32_t i = 0; i < 2; ++i) {
        pair[i] = {XR_TYPE_COMPOSITION_LAYER_PROJECTION_VIEW, nullptr, views[i].pose,
            views[i].fov, {owner.color, {{0, 0}, extent}, i}};
        if (owner.depth) {
            depths[i] = {XR_TYPE_COMPOSITION_LAYER_DEPTH_INFO_KHR, nullptr,
                {owner.depth, {{0, 0}, extent}, i}, 0, 1, nearZ, farZ};
            pair[i].next = &depths[i];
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
