#pragma once

// Scripted XR runtime with actual WARP resources. Every auxiliary chain
// must be waited and released before the projection reaches xrEndFrame.
namespace {
bool warpFixture;
const auto depthHandle = reinterpret_cast<XrSwapchain>(uintptr_t{5});
const auto motionHandle = reinterpret_cast<XrSwapchain>(uintptr_t{6});
Resource warpDepth, warpMotion, depthSources[2], motionSources[2];
int depthStage, motionStage, warpFrames;

Resource DepthTexture(bool destination) {
    D3D12_HEAP_PROPERTIES heap{};
    heap.Type = D3D12_HEAP_TYPE_DEFAULT;
    D3D12_RESOURCE_DESC desc{};
    desc.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D;
    desc.Width = width;
    desc.Height = height;
    desc.DepthOrArraySize = destination ? 2 : 1;
    desc.MipLevels = 1;
    desc.Format = destination ? DXGI_FORMAT_D32_FLOAT : DXGI_FORMAT_R32_TYPELESS;
    desc.SampleDesc.Count = 1;
    desc.Flags = destination ? D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL : D3D12_RESOURCE_FLAG_NONE;
    Resource resource;
    OK(expectedDevice->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &desc,
        destination ? D3D12_RESOURCE_STATE_DEPTH_WRITE : D3D12_RESOURCE_STATE_COPY_DEST,
        nullptr, IID_PPV_ARGS(&resource)));
    return resource;
}

XrResult XRAPI_CALL WarpExtensions(const char*, uint32_t n, uint32_t* count, XrExtensionProperties* out) {
    *count = 3;
    if (n) {
        CHECK(n == 3);
        strcpy_s(out[0].extensionName, graphicsExtension);
        strcpy_s(out[1].extensionName, XR_KHR_COMPOSITION_LAYER_DEPTH_EXTENSION_NAME);
        strcpy_s(out[2].extensionName, XR_FB_SPACE_WARP_EXTENSION_NAME);
    }
    return XR_SUCCESS;
}

XrResult XRAPI_CALL WarpInstance(const XrInstanceCreateInfo* info, XrInstance* out) {
    CHECK(info->enabledExtensionCount == 3);
    *out = instance;
    trace += 'C';
    return XR_SUCCESS;
}

XrResult XRAPI_CALL WarpProperties(XrInstance owner, XrSystemId, XrSystemProperties* info) {
    CHECK(owner == instance && info && info->type == XR_TYPE_SYSTEM_PROPERTIES);
    auto* warp = static_cast<XrSystemSpaceWarpPropertiesFB*>(info->next);
    CHECK(warp && warp->type == XR_TYPE_SYSTEM_SPACE_WARP_PROPERTIES_FB);
    warp->recommendedMotionVectorImageRectWidth = width;
    warp->recommendedMotionVectorImageRectHeight = height;
    return XR_SUCCESS;
}

XrResult XRAPI_CALL WarpFormats(XrSession, uint32_t n, uint32_t* count, int64_t* out) {
    *count = 3;
    if (n) {
        CHECK(n == 3);
        out[0] = format;
        out[1] = DXGI_FORMAT_D32_FLOAT;
        out[2] = DXGI_FORMAT_R16G16B16A16_FLOAT;
    }
    return XR_SUCCESS;
}

XrResult XRAPI_CALL WarpCreate(XrSession s, const XrSwapchainCreateInfo* info, XrSwapchain* out) {
    if (info->format == format) return Color(s, info, out);
    CHECK(s == session && info->arraySize == 2 && info->width == width && info->height == height);
    *out = info->format == DXGI_FORMAT_D32_FLOAT ? depthHandle : motionHandle;
    return XR_SUCCESS;
}

XrResult XRAPI_CALL WarpEnumerate(XrSwapchain c, uint32_t n, uint32_t* count, XrSwapchainImageBaseHeader* data) {
    if (c == chain) return Enumerate(c, n, count, data);
    *count = 1;
    if (n) {
        CHECK(n == 1 && data->type == XR_TYPE_SWAPCHAIN_IMAGE_D3D12_KHR);
        reinterpret_cast<XrSwapchainImageD3D12KHR*>(data)->texture = (c == depthHandle ? warpDepth : warpMotion).Get();
    }
    return XR_SUCCESS;
}

int& StageFor(XrSwapchain c) {
    CHECK(c == depthHandle || c == motionHandle);
    return c == depthHandle ? depthStage : motionStage;
}

XrResult XRAPI_CALL WarpLocate(XrSession s, const XrViewLocateInfo* info, XrViewState* state,
    uint32_t capacity, uint32_t* count, XrView* views) {
    auto result = Locate(s, info, state, capacity, count, views);
    // The general scheduler fixture encodes time in Y, a 100 metre jump.
    // Supply a stationary tracked head for the continuity check.
    state->viewStateFlags |= XR_VIEW_STATE_POSITION_TRACKED_BIT | XR_VIEW_STATE_ORIENTATION_TRACKED_BIT;
    for (uint32_t i = 0; i < *count; ++i) {
        views[i].pose.position.y = 1.6f;
        script.pair[i] = views[i];
    }
    return result;
}

XrResult XRAPI_CALL WarpAcquire(XrSwapchain c, const XrSwapchainImageAcquireInfo* info, uint32_t* index) {
    if (c == chain) return Acquire(c, info, index);
    CHECK(StageFor(c)++ == 0);
    *index = 0;
    return XR_SUCCESS;
}

XrResult XRAPI_CALL WarpWait(XrSwapchain c, const XrSwapchainImageWaitInfo* info) {
    if (c == chain) return WaitImage(c, info);
    CHECK(StageFor(c)++ == 1);
    return XR_SUCCESS;
}

XrResult XRAPI_CALL WarpRelease(XrSwapchain c, const XrSwapchainImageReleaseInfo* info) {
    if (c == chain) return Release(c, info);
    CHECK(StageFor(c)++ == 2);
    return XR_SUCCESS;
}

XrResult XRAPI_CALL WarpDestroy(XrSwapchain c) {
    if (c == chain) return DestroyColor(c);
    CHECK(StageFor(c)++ == 3);
    return XR_SUCCESS;
}

XrResult XRAPI_CALL WarpEnd(XrSession s, const XrFrameEndInfo* info) {
    if (!depthStage && !motionStage && !warpFrames) return End(s, info); // Color-only history seed.
    CHECK(s == session && info->layerCount == 1 && depthStage == 3 && motionStage == 3);
    auto* layer = reinterpret_cast<const XrCompositionLayerProjection*>(info->layers[0]);
    CHECK(layer->viewCount == 2);
    for (uint32_t i = 0; i < 2; ++i) {
        auto* depth = static_cast<const XrCompositionLayerDepthInfoKHR*>(layer->views[i].next);
        CHECK(depth && depth->type == XR_TYPE_COMPOSITION_LAYER_DEPTH_INFO_KHR &&
              depth->subImage.swapchain == depthHandle && depth->subImage.imageArrayIndex == i &&
              depth->nearZ == 100 && depth->farZ == .1f);
        auto* motion = static_cast<const XrCompositionLayerSpaceWarpInfoFB*>(depth->next);
        if (warpFrames == 0) {
            CHECK(!motion); // The first depth frame establishes history.
            continue;
        }
        CHECK(motion && motion->type == XR_TYPE_COMPOSITION_LAYER_SPACE_WARP_INFO_FB && !motion->next &&
              motion->motionVectorSubImage.swapchain == motionHandle && motion->motionVectorSubImage.imageArrayIndex == i &&
              motion->depthSubImage.swapchain == depthHandle && motion->depthSubImage.imageArrayIndex == i);
    }
    if (++warpFrames == 1) depthStage = motionStage = 0;
    script.calls += 'P';
    return XR_SUCCESS;
}

bool WarpDispatch(const std::string& name, PFN_xrVoidFunction* out) {
    auto set = [&](auto f) { *out = ugevr::openxr::detail::Function<PFN_xrVoidFunction>(f); };
    if (name == "xrEnumerateInstanceExtensionProperties") set(WarpExtensions);
    else if (name == "xrCreateInstance") set(WarpInstance);
    else if (name == "xrLocateViews") set(WarpLocate);
    else if (name == "xrGetSystemProperties") set(WarpProperties);
    else if (name == "xrEnumerateSwapchainFormats") set(WarpFormats);
    else if (name == "xrCreateSwapchain") set(WarpCreate);
    else if (name == "xrEnumerateSwapchainImages") set(WarpEnumerate);
    else if (name == "xrAcquireSwapchainImage") set(WarpAcquire);
    else if (name == "xrWaitSwapchainImage") set(WarpWait);
    else if (name == "xrReleaseSwapchainImage") set(WarpRelease);
    else if (name == "xrDestroySwapchain") set(WarpDestroy);
    else if (name == "xrEndFrame") set(WarpEnd);
    else return false;
    return true;
}
}

extern "C" __declspec(dllexport) void WarpXR(ID3D12Resource** resources) {
    warpFixture = resources != nullptr;
    CHECK(_putenv_s("UGEVR_OPENXR_DEPTH_HANDOFF", warpFixture ? "1" : "") == 0);
    CHECK(_putenv_s("UGEVR_OPENXR_SPACE_WARP", warpFixture ? "1" : "") == 0);
    CHECK(_putenv_s("UGEVR_D3D12_DEPTH_CAPTURE_SUBMIT", warpFixture ? "1" : "") == 0);
    if (!warpFixture) {
        CHECK(warpFrames == 2 && depthStage == 4 && motionStage == 4);
        return;
    }
    warpDepth = DepthTexture(true);
    warpMotion = Texture2D(expectedDevice, 2, width, DXGI_FORMAT_R16G16B16A16_FLOAT);
    for (int i = 0; i < 2; ++i) {
        depthSources[i] = DepthTexture(false);
        motionSources[i] = Texture2D(expectedDevice, 1, width, DXGI_FORMAT_R16G16B16A16_FLOAT);
        resources[i] = depthSources[i].Get();
        resources[i + 2] = motionSources[i].Get();
    }
}
