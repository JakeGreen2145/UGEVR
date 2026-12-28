#pragma once
#include "UnityD3D12OpenXR.h"
#include "D3D12DepthMotionSubmitBridge.h"

namespace ugevr::d3d12 {
// Both XR chains belong to the same session as color. The session calls
// Drain before destroying its handles, including on failure inside Finish.
class LiveSpaceWarp final : public openxr::D3D12ProjectionProducer {
    struct Chain {
        OpenXrSwapchainBinding binding;
        std::vector<XrSwapchainImageD3D12KHR> images;
    } depthChain, motionChain;
    ID3D12Device* device;
    ID3D12CommandQueue* queue;
    uint32_t width, height;
    XrSession boundSession{XR_NULL_HANDLE};
    openxr::D3D12SessionDispatch dispatch{};
    PFN_xrDestroySwapchain destroy{};
    bool swapchainsCreated{};
    bool failed{};
    D3D12DepthMotionSubmitBridge bridge;

    bool EnsureSwapchains() noexcept {
        if (swapchainsCreated) return true;
        if (failed || !boundSession || !dispatch.createColor) return false;
        try {
            if (!Create(depthChain, boundSession, dispatch, false) ||
                !Create(motionChain, boundSession, dispatch, true) ||
                depthChain.binding.swapchain == motionChain.binding.swapchain) {
                failed = true;
                for (auto* chain : {&motionChain, &depthChain}) {
                    auto& handle = chain->binding.swapchain;
                    if (handle && destroy) destroy(handle);
                    handle = XR_NULL_HANDLE;
                    chain->images.clear();
                }
                return false;
            }
            swapchainsCreated = true;
            return true;
        } catch (const std::bad_alloc&) {
            failed = true;
            return false;
        }
    }

    bool Create(Chain& chain, XrSession session, const openxr::D3D12SessionDispatch& xr, bool motion) {
        auto& b = chain.binding;
        b.ownerSession = session;
        b.acquire = xr.frames.acquire;
        b.waitImage = xr.frames.waitImage;
        b.release = xr.frames.release;
        b.swapchainState = motion ? D3D12_RESOURCE_STATE_RENDER_TARGET : D3D12_RESOURCE_STATE_DEPTH_WRITE;
        const auto usage = motion ? XR_SWAPCHAIN_USAGE_COLOR_ATTACHMENT_BIT : XR_SWAPCHAIN_USAGE_DEPTH_STENCIL_ATTACHMENT_BIT;
        const auto format = motion ? DXGI_FORMAT_R16G16B16A16_FLOAT : DXGI_FORMAT_D32_FLOAT;
        XrSwapchainCreateInfo info{XR_TYPE_SWAPCHAIN_CREATE_INFO, nullptr, 0,
            usage | XR_SWAPCHAIN_USAGE_TRANSFER_DST_BIT | XR_SWAPCHAIN_USAGE_SAMPLED_BIT,
            format, 1, width, height, 1, 2, 1};
        if (openxr::detail::CreateHandle(xr.createColor, session, info, b.swapchain) != XR_SUCCESS) return false;
        auto result = openxr::detail::ReadList(XrSwapchainImageD3D12KHR{XR_TYPE_SWAPCHAIN_IMAGE_D3D12_KHR},
            [&](uint32_t n, uint32_t* count, XrSwapchainImageD3D12KHR* out) {
                return xr.frames.enumerate(b.swapchain, n, count, reinterpret_cast<XrSwapchainImageBaseHeader*>(out));
            }, chain.images, XR_ERROR_RUNTIME_FAILURE);
        if (result != XR_SUCCESS || chain.images.empty()) return false;
        for (auto& image : chain.images) {
            Microsoft::WRL::ComPtr<ID3D12Device> owner;
            if (!image.texture || FAILED(image.texture->GetDevice(IID_PPV_ARGS(&owner))) || owner.Get() != device)
                return false;
            const auto desc = image.texture->GetDesc();
            const auto storage = motion ? DXGI_FORMAT_R16G16B16A16_TYPELESS : DXGI_FORMAT_R32_TYPELESS;
            if ((desc.Format != format && desc.Format != storage) || desc.Width != width || desc.Height != height ||
                desc.Dimension != D3D12_RESOURCE_DIMENSION_TEXTURE2D || desc.DepthOrArraySize != 2 ||
                desc.MipLevels != 1 || desc.SampleDesc.Count != 1 || desc.SampleDesc.Quality != 0) return false;
        }
        b.imageCount = static_cast<uint32_t>(chain.images.size());
        b.images = chain.images.data();
        return true;
    }

public:
    LiveSpaceWarp(ID3D12Device* graphics, ID3D12CommandQueue* direct, uint32_t w, uint32_t h)
        : device(graphics), queue(direct), width(w), height(h), bridge(graphics, {true, true}) {}

    bool AllocationFailed() const noexcept { return failed; }

    bool Bind(XrSession session, const openxr::D3D12SessionDispatch& xr) noexcept override {
        boundSession = session;
        dispatch = xr;
        destroy = xr.destroyColor;
        swapchainsCreated = false;
        failed = false;
        try {
            std::vector<int64_t> formats;
            if (!bridge.Ready() || openxr::detail::ReadList(int64_t{},
                [&](uint32_t n, uint32_t* count, int64_t* out) { return xr.formats(session, n, count, out); },
                formats, XR_ERROR_SWAPCHAIN_FORMAT_UNSUPPORTED) != XR_SUCCESS) return false;
            for (auto format : {DXGI_FORMAT_D32_FLOAT, DXGI_FORMAT_R16G16B16A16_FLOAT})
                if (std::find(formats.begin(), formats.end(), format) == formats.end()) return false;
            // Defer auxiliary depth/motion swapchain allocation until SpaceWarp actually
            // engages so dormant Auto sessions incur zero auxiliary swapchain overhead.
            return true;
        } catch (const std::bad_alloc&) { return false; }
    }

    bool Submit(const XRSpaceWarpFrame& input, openxr::D3D12ProjectionExtensions& ext) noexcept {
        if (!EnsureSwapchains()) return false;
        for (unsigned i = 0; i < 2; ++i) {
            for (const auto* chain : {&depthChain, &motionChain})
                for (const auto& image : chain->images)
                    if (image.texture == input.depth[i] || image.texture == input.motion[i]) return false;
            if (!bridge.SetEyeSnapshots(i, input.frame.number, input.depth[i], input.motion[i],
                input.nearMeters, input.farMeters, input.reversed != 0, input.sceneDraws[i], width, height)) return false;
        }
        return bridge.PrepareFrameForSubmit(input.frame, depthChain.binding.ownerSession, queue,
                   depthChain.binding, &motionChain.binding, &input.delta) &&
               bridge.FillProjectionExtensions(input.frame, ext) && ext.enableDepthLayer && ext.enableSpaceWarp;
    }

    bool Drain(bool closing, XrResult& cleanup) noexcept override {
        if (!bridge.DrainForShutdown(queue, 1)) return false;
        bridge.Reset();
        if (closing) {
            for (auto* chain : {&motionChain, &depthChain}) {
                auto& handle = chain->binding.swapchain;
                if (!handle) continue;
                const auto result = destroy(handle);
                if (result != XR_SUCCESS) cleanup = result;
                handle = XR_NULL_HANDLE;
            }
        }
        return true;
    }
};
}
