#pragma once
#include "NativeDepthMotionContract.h"
#include <array>

namespace ugevr::openxr {

struct ProjectionImages {
    XrRect2Di depthRect{}, motionRect{};
    ugevr::depth::DepthCaptureDescriptor depth[2]{};
    ugevr::depth::MotionVectorCaptureDescriptor motion[2]{};
    ugevr::depth::SpaceWarpPoseDelta appSpaceDelta{};
};

// Own the extension nodes through xrEndFrame. Callers retain the color views.
class OpenXrProjectionExtensions final {
    using Views = std::array<XrCompositionLayerProjectionView, 2>;
    XrCompositionLayerDepthInfoKHR depthInfo[2];
    XrCompositionLayerSpaceWarpInfoFB warpInfo[2];

public:
    struct AttachInput : ProjectionImages {
        XrSwapchain depthSwapchain{}, motionSwapchain{};
        bool enableDepthLayer = false, enableSpaceWarp = false;
    };
    struct AttachResult {
        bool depthAttached = false, spaceWarpAttached = false;
    };

    // Only remove the prefix we installed, leaving the caller's tail intact.
    void Detach(Views& views) noexcept {
        for (unsigned i = 0; i < 2; ++i) {
            auto& next = views[i].next;
            if (next == &depthInfo[i]) next = depthInfo[i].next;
            if (next == &warpInfo[i]) next = warpInfo[i].next;
        }
    }

    // The local D3D11 copy already verified both slices and the clip planes.
    void AttachCopiedDepth(Views& views, XrSwapchain chain, float nearZ, float farZ) noexcept {
        Detach(views);
        for (unsigned i = 0; i < 2; ++i) {
            depthInfo[i] = {XR_TYPE_COMPOSITION_LAYER_DEPTH_INFO_KHR, views[i].next,
                {chain, views[i].subImage.imageRect, i}, 0, 1, nearZ, farZ};
            views[i].next = &depthInfo[i];
        }
    }

    // Local D3D11 copy with optional Application SpaceWarp extension chain.
    void AttachCopied(Views& views, XrSwapchain depthChain, float nearZ, float farZ,
                      bool hasWarp, XrSwapchain motionChain, XrSwapchain warpDepthChain,
                      XrExtent2Di warpExtent, const XrPosef& delta, float warpNear, float warpFar) noexcept {
        Detach(views);
        for (unsigned i = 0; i < 2; ++i) {
            auto& next = views[i].next;
            if (hasWarp) {
                XrRect2Di rect{{0, 0}, warpExtent};
                warpInfo[i] = {XR_TYPE_COMPOSITION_LAYER_SPACE_WARP_INFO_FB, next, 0,
                    {motionChain, rect, i}, delta, {warpDepthChain, rect, i}, 0, 1, warpNear, warpFar};
                next = &warpInfo[i];
            }
            if (depthChain) {
                depthInfo[i] = {XR_TYPE_COMPOSITION_LAYER_DEPTH_INFO_KHR, next,
                    {depthChain, views[i].subImage.imageRect, i}, 0, 1, nearZ, farZ};
                next = &depthInfo[i];
            }
        }
    }

    [[nodiscard]] AttachResult AttachToViews(Views& views, const AttachInput& input) noexcept {
        Detach(views);
        if (!depth::MatchedDepthPair(input.depth[0], input.depth[1], input.depthRect)) return {};
        bool hasDepth = input.enableDepthLayer;
        bool hasWarp = input.enableSpaceWarp && input.motionSwapchain != input.depthSwapchain;
        for (unsigned i = 0; i < 2; ++i) {
            const auto& color = views[i].subImage;
            if (!color.swapchain || color.swapchain == input.depthSwapchain ||
                color.imageRect.extent.width != input.depthRect.extent.width ||
                color.imageRect.extent.height != input.depthRect.extent.height) return {};
            hasDepth = hasDepth && depth::BuildDepthLayerInfo(
                input.depth[i], input.depthSwapchain, i, input.depthRect, depthInfo[i]);
            hasWarp = hasWarp && color.swapchain != input.motionSwapchain && depth::BuildSpaceWarpLayerInfo(
                input.depth[i], input.motion[i], input.appSpaceDelta, input.depthSwapchain,
                input.motionSwapchain, i, input.depthRect, input.motionRect, warpInfo[i]);
        }
        // Publish only complete pairs, with depth before SpaceWarp on both eyes.
        for (unsigned i = 0; i < 2; ++i) {
            auto& next = views[i].next;
            if (hasWarp) { warpInfo[i].next = next; next = &warpInfo[i]; }
            if (hasDepth) { depthInfo[i].next = next; next = &depthInfo[i]; }
        }
        return {hasDepth, hasWarp};
    }
};

}
