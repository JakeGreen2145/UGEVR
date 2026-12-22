#include "OpenXrDepthMotionSessionProvider.h"
#include <cstring>

namespace ugevr::openxr {

OpenXrDepthMotionExtensionSupport DiscoverOpenXrDepthMotionExtensions(
    const XrExtensionProperties* properties,
    uint32_t propertyCount) noexcept {
    OpenXrDepthMotionExtensionSupport support{};
    if (!properties || propertyCount == 0u) {
        return support;
    }
    for (uint32_t i = 0; i < propertyCount; ++i) {
        const char* name = properties[i].extensionName;
        if (!support.depthSupported &&
            std::strncmp(name, XR_KHR_COMPOSITION_LAYER_DEPTH_EXTENSION_NAME, XR_MAX_EXTENSION_NAME_SIZE) == 0) {
            support.depthSupported = true;
            if (support.spaceWarpSupported) break;
        } else if (!support.spaceWarpSupported &&
                   std::strncmp(name, XR_FB_SPACE_WARP_EXTENSION_NAME, XR_MAX_EXTENSION_NAME_SIZE) == 0) {
            support.spaceWarpSupported = true;
            if (support.depthSupported) break;
        }
    }
    return support;
}

std::vector<const char*> SelectOpenXrDepthMotionExtensions(
    bool optInEnabled,
    const OpenXrDepthMotionExtensionSupport& advertised) noexcept {
    std::vector<const char*> selected;
    if (!optInEnabled || !advertised.depthSupported) {
        return selected;
    }
    try {
        selected.push_back(XR_KHR_COMPOSITION_LAYER_DEPTH_EXTENSION_NAME);
        if (advertised.spaceWarpSupported) {
            selected.push_back(XR_FB_SPACE_WARP_EXTENSION_NAME);
        }
    } catch (...) {
        selected.clear();
    }
    return selected;
}

bool OpenXrDepthMotionSessionProvider::SameComObject(IUnknown* a, IUnknown* b) noexcept {
    if (!a || !b) return false;
    if (a == b) return true;
    Microsoft::WRL::ComPtr<IUnknown> ua;
    Microsoft::WRL::ComPtr<IUnknown> ub;
    if (FAILED(a->QueryInterface(IID_PPV_ARGS(&ua))) ||
        FAILED(b->QueryInterface(IID_PPV_ARGS(&ub)))) {
        return false;
    }
    return ua.Get() == ub.Get();
}

OpenXrDepthMotionSessionProvider::~OpenXrDepthMotionSessionProvider() {
    (void)Shutdown(nullptr, 5000);
}

bool OpenXrDepthMotionSessionProvider::BindD3D11Session(
    ID3D11Device* device,
    const OpenXrDepthSessionBinding& binding) noexcept {
    if (coordinator_.Draining()) {
        ++providerFailClosedCount_;
        return false;
    }
    if (bound_ && !Shutdown(nullptr, 0)) {
        ++providerFailClosedCount_;
        return false;
    }

    // Zero-cost clean no-op when disabled or depth extension is absent.
    if (!binding.optInEnabled || !binding.enabledExtensions.depthSupported) {
        OpenXrDepthCoordinatorConfig disabledCfg{};
        disabledCfg.enabled = false;
        disabledCfg.depthExtensionEnabled = false;
        disabledCfg.spaceWarpExtensionEnabled = false;
        (void)coordinator_.InitializeD3D11(nullptr, disabledCfg);
        binding_ = {};
        bound_ = false;
        return true;
    }

    // Fail closed if required session, swapchain, or device is missing.
    if (!device || binding.session == XR_NULL_HANDLE || binding.depthSwapchain == XR_NULL_HANDLE) {
        ++providerFailClosedCount_;
        return false;
    }

    const bool spaceWarpReady =
        binding.enabledExtensions.spaceWarpSupported && binding.motionSwapchain != XR_NULL_HANDLE;

    OpenXrDepthCoordinatorConfig cfg{};
    cfg.enabled = true;
    cfg.depthExtensionEnabled = true;
    cfg.spaceWarpExtensionEnabled = spaceWarpReady;
    cfg.expectedWidth = binding.expectedWidth;
    cfg.expectedHeight = binding.expectedHeight;
    cfg.minSceneDrawCalls = binding.minSceneDrawCalls > 0u ? binding.minSceneDrawCalls : 2u;

    if (!coordinator_.InitializeD3D11(device, cfg)) {
        ++providerFailClosedCount_;
        return false;
    }

    binding_ = binding;
    binding_.enabledExtensions.spaceWarpSupported = spaceWarpReady;
    boundD3D12Queue_.Reset();
    bound_ = true;
    return true;
}

bool OpenXrDepthMotionSessionProvider::BindD3D12Session(
    ID3D12Device* device,
    ID3D12CommandQueue* submitQueue,
    const OpenXrDepthSessionBinding& binding) noexcept {
    if (coordinator_.Draining()) {
        ++providerFailClosedCount_;
        return false;
    }
    if (bound_ && !Shutdown(nullptr, 0)) {
        ++providerFailClosedCount_;
        return false;
    }

    // Zero-cost clean no-op when disabled or depth extension is absent.
    if (!binding.optInEnabled || !binding.enabledExtensions.depthSupported) {
        OpenXrDepthCoordinatorConfig disabledCfg{};
        disabledCfg.enabled = false;
        disabledCfg.depthExtensionEnabled = false;
        disabledCfg.spaceWarpExtensionEnabled = false;
        (void)coordinator_.InitializeD3D12(nullptr, disabledCfg);
        binding_ = {};
        boundD3D12Queue_.Reset();
        bound_ = false;
        return true;
    }

    // Fail closed if required device, submit queue, session, or swapchain is missing.
    if (!device || !submitQueue || binding.session == XR_NULL_HANDLE ||
        binding.depthSwapchain == XR_NULL_HANDLE) {
        ++providerFailClosedCount_;
        return false;
    }

    const bool spaceWarpReady =
        binding.enabledExtensions.spaceWarpSupported && binding.motionSwapchain != XR_NULL_HANDLE;

    OpenXrDepthCoordinatorConfig cfg{};
    cfg.enabled = true;
    cfg.depthExtensionEnabled = true;
    cfg.spaceWarpExtensionEnabled = spaceWarpReady;
    cfg.expectedWidth = binding.expectedWidth;
    cfg.expectedHeight = binding.expectedHeight;
    cfg.minSceneDrawCalls = binding.minSceneDrawCalls > 0u ? binding.minSceneDrawCalls : 2u;

    if (!coordinator_.InitializeD3D12(device, cfg)) {
        ++providerFailClosedCount_;
        return false;
    }

    binding_ = binding;
    binding_.enabledExtensions.spaceWarpSupported = spaceWarpReady;
    boundD3D12Queue_ = submitQueue;
    bound_ = true;
    return true;
}

bool OpenXrDepthMotionSessionProvider::AssembleD3D11FrameLayers(
    const OpenXrD3D11LayerAssemblyInput& input,
    std::array<XrCompositionLayerProjectionView, 2>& views,
    OpenXrProjectionExtensions::AttachResult& outResult) noexcept {
    outResult = {};
    auto detachD3D11 = [&]() noexcept {
        if (views[0].next == nullptr && views[1].next == nullptr) return;
        OpenXrProjectionExtensions::AttachInput disabled{};
        (void)d3d11ProjectionExtensions_.AttachToViews(views, disabled);
    };

    if (!bound_ || !coordinator_.Active() || coordinator_.Draining() || !coordinator_.D3D11Bridge()) {
        detachD3D11();
        return false;
    }

    ++layerAssemblies_;

    // Verify session ownership, valid display time, and current-frame depth release.
    if (input.activeSession != binding_.session ||
        input.predictedDisplayTime <= 0 ||
        !input.depthImageReleasedForFrame) {
        // Strip any previously attached nodes from reused views so fallback is clean color-only.
        detachD3D11();
        ++providerFailClosedCount_;
        return false;
    }

    OpenXrProjectionExtensions::AttachInput attach{};
    attach.depthSwapchain = binding_.depthSwapchain;
    attach.motionSwapchain = binding_.motionSwapchain;
    attach.depthRect = input.depthRect;
    attach.motionRect = input.motionRect;
    attach.enableDepthLayer = coordinator_.DepthActive();
    attach.enableSpaceWarp =
        coordinator_.SpaceWarpActive() &&
        binding_.motionSwapchain != XR_NULL_HANDLE &&
        input.motionImageReleasedForFrame;
    attach.depth[0] = input.depth[0];
    attach.depth[1] = input.depth[1];
    attach.motion[0] = input.motion[0];
    attach.motion[1] = input.motion[1];
    attach.appSpaceDelta = input.appSpaceDelta;

    outResult = d3d11ProjectionExtensions_.AttachToViews(views, attach);
    if (!outResult.depthAttached) {
        ++providerFailClosedCount_;
        return false;
    }

    ++depthLayersEmitted_;
    if (outResult.spaceWarpAttached) {
        ++spaceWarpLayersEmitted_;
    }
    return true;
}

bool OpenXrDepthMotionSessionProvider::AssembleD3D12FrameLayers(
    XrSession activeSession,
    const Frame& frame,
    std::array<XrCompositionLayerProjectionView, 2>& views,
    OpenXrProjectionExtensions::AttachResult& outResult) noexcept {
    outResult = {};
    if (!bound_ || !coordinator_.Active() || coordinator_.Draining() || !coordinator_.D3D12Bridge()) {
        if (views[0].next != nullptr || views[1].next != nullptr) {
            coordinator_.DetachProjectionLayers(views);
        }
        return false;
    }

    ++layerAssemblies_;

    if (activeSession != binding_.session || frame.displayTime <= 0) {
        if (views[0].next != nullptr || views[1].next != nullptr) {
            coordinator_.DetachProjectionLayers(views);
        }
        ++providerFailClosedCount_;
        return false;
    }

    if (!coordinator_.EmitD3D12ProjectionLayers(frame, views, outResult)) {
        ++providerFailClosedCount_;
        return false;
    }

    ++depthLayersEmitted_;
    if (outResult.spaceWarpAttached) {
        ++spaceWarpLayersEmitted_;
    }
    return true;
}

void OpenXrDepthMotionSessionProvider::DetachProjectionLayers(
    std::array<XrCompositionLayerProjectionView, 2>& views) noexcept {
    OpenXrProjectionExtensions::AttachInput disabled{};
    (void)d3d11ProjectionExtensions_.AttachToViews(views, disabled);
    coordinator_.DetachProjectionLayers(views);
}

bool OpenXrDepthMotionSessionProvider::Shutdown(
    ID3D12CommandQueue* submitQueueOverride,
    uint32_t timeoutMs) noexcept {
    if (boundD3D12Queue_ && submitQueueOverride &&
        !SameComObject(submitQueueOverride, boundD3D12Queue_.Get())) {
        // Refuse drain on an unrelated queue; quiesce coordinator if GPU work is pending
        // while keeping boundD3D12Queue_ and bridge custody intact for a valid retry.
        (void)coordinator_.Shutdown(submitQueueOverride, timeoutMs);
        ++providerFailClosedCount_;
        return false;
    }

    ID3D12CommandQueue* drainQueue = submitQueueOverride ? submitQueueOverride : boundD3D12Queue_.Get();
    if (!coordinator_.Shutdown(drainQueue, timeoutMs)) {
        // Keep boundD3D12Queue_ and session metadata intact for subsequent retry.
        ++providerFailClosedCount_;
        return false;
    }

    boundD3D12Queue_.Reset();
    binding_ = {};
    bound_ = false;
    return true;
}

OpenXrDepthSessionProviderDiagnostics OpenXrDepthMotionSessionProvider::Diagnostics() const noexcept {
    OpenXrDepthSessionProviderDiagnostics d{};
    d.coordinator = coordinator_.Diagnostics();
    d.bound = bound_;
    d.depthExtensionEnabled = bound_ && binding_.enabledExtensions.depthSupported;
    d.spaceWarpExtensionEnabled = bound_ && binding_.enabledExtensions.spaceWarpSupported;
    d.layerAssemblies = layerAssemblies_;
    d.depthLayersEmitted = depthLayersEmitted_;
    d.spaceWarpLayersEmitted = spaceWarpLayersEmitted_;
    d.providerFailClosedCount = providerFailClosedCount_;
    return d;
}

} // namespace ugevr::openxr
