#include "OpenXrDepthMotionSessionProvider.h"
#include <cstring>
#include <type_traits>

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

template<class Device>
bool OpenXrDepthMotionSessionProvider::Bind(
    Device* device, ID3D12CommandQueue* queue, const OpenXrDepthSessionBinding& binding) noexcept {
    if (Draining() || (session_ && !Shutdown(nullptr, 0))) {
        ++providerFailClosedCount_;
        return false;
    }

    constexpr bool needsQueue = std::is_same_v<Device, ID3D12Device>;
    OpenXrDepthCoordinatorConfig config{};
    if (binding.optInEnabled && binding.enabledExtensions.depthSupported) {
        if (!device || (needsQueue && !queue) || !binding.session || !binding.depthSwapchain) {
            ++providerFailClosedCount_;
            return false;
        }
        config.enabled = config.depthExtensionEnabled = true;
        config.session = binding.session;
        config.depthSwapchain = binding.depthSwapchain;
        config.motionSwapchain = binding.motionSwapchain;
        config.spaceWarpExtensionEnabled = binding.enabledExtensions.spaceWarpSupported && binding.motionSwapchain;
        config.expectedWidth = binding.expectedWidth;
        config.expectedHeight = binding.expectedHeight;
        if (binding.minSceneDrawCalls) config.minSceneDrawCalls = binding.minSceneDrawCalls;
    }

    bool initialized;
    if constexpr (needsQueue) initialized = coordinator_.InitializeD3D12(device, config);
    else initialized = coordinator_.InitializeD3D11(device, config);
    if (!initialized) {
        ++providerFailClosedCount_;
        return false;
    }
    session_ = config.session;
    spaceWarpEnabled_ = config.spaceWarpExtensionEnabled;
    boundD3D12Queue_ = session_ ? queue : nullptr;
    return true;
}

bool OpenXrDepthMotionSessionProvider::BindD3D11Session(
    ID3D11Device* device, const OpenXrDepthSessionBinding& binding) noexcept {
    return Bind(device, nullptr, binding);
}

bool OpenXrDepthMotionSessionProvider::BindD3D12Session(
    ID3D12Device* device, ID3D12CommandQueue* submitQueue, const OpenXrDepthSessionBinding& binding) noexcept {
    return Bind(device, submitQueue, binding);
}

template<class Emit>
bool OpenXrDepthMotionSessionProvider::Assemble(
    XrSession session, XrTime displayTime, bool backendReady,
    std::array<XrCompositionLayerProjectionView, 2>& views,
    OpenXrProjectionExtensions::AttachResult& result, Emit emit) noexcept {
    result = {};
    if (session_ && backendReady) {
        ++layerAssemblies_;
        if (session == session_ && displayTime > 0 && emit()) {
            ++depthLayersEmitted_;
            if (result.spaceWarpAttached) ++spaceWarpLayersEmitted_;
            return true;
        }
        ++providerFailClosedCount_;
    }
    DetachProjectionLayers(views);
    return false;
}

bool OpenXrDepthMotionSessionProvider::AssembleD3D11FrameLayers(
    const OpenXrD3D11LayerAssemblyInput& input,
    std::array<XrCompositionLayerProjectionView, 2>& views,
    OpenXrProjectionExtensions::AttachResult& outResult) noexcept {
    return Assemble(input.activeSession, input.predictedDisplayTime, D3D11Bridge() != nullptr, views, outResult, [&] {
        if (!input.depthImageReleasedForFrame) return false;
        outResult = coordinator_.EmitD3D11ProjectionLayers(views, input, input.motionImageReleasedForFrame);
        return outResult.depthAttached;
    });
}

bool OpenXrDepthMotionSessionProvider::AssembleD3D12FrameLayers(
    XrSession activeSession, const Frame& frame,
    std::array<XrCompositionLayerProjectionView, 2>& views,
    OpenXrProjectionExtensions::AttachResult& outResult) noexcept {
    return Assemble(activeSession, frame.displayTime, D3D12Bridge() != nullptr, views, outResult, [&] {
        return coordinator_.EmitD3D12ProjectionLayers(frame, views, outResult);
    });
}

void OpenXrDepthMotionSessionProvider::DetachProjectionLayers(
    std::array<XrCompositionLayerProjectionView, 2>& views) noexcept {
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
    session_ = XR_NULL_HANDLE;
    spaceWarpEnabled_ = false;
    return true;
}

OpenXrDepthSessionProviderDiagnostics OpenXrDepthMotionSessionProvider::Diagnostics() const noexcept {
    OpenXrDepthSessionProviderDiagnostics d{};
    d.coordinator = coordinator_.Diagnostics();
    d.bound = session_ != XR_NULL_HANDLE;
    d.depthExtensionEnabled = d.bound;
    d.spaceWarpExtensionEnabled = spaceWarpEnabled_;
    d.layerAssemblies = layerAssemblies_;
    d.depthLayersEmitted = depthLayersEmitted_;
    d.spaceWarpLayersEmitted = spaceWarpLayersEmitted_;
    d.providerFailClosedCount = providerFailClosedCount_;
    return d;
}

} // namespace ugevr::openxr
