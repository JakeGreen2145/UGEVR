#pragma once
#include "../../src/OpenXRD3D12Frame.h"
#include "D3D12Warp.h"
#include <string>

using namespace ugevr::openxr;

static void Check(bool condition, const char* message) {
    if (!condition) {
        std::fprintf(stderr, "Failed: %s\n", message);
        ExitProcess(1);
    }
}

namespace {
const auto session = reinterpret_cast<XrSession>(uintptr_t{1});
const auto space = reinterpret_cast<XrSpace>(uintptr_t{2});
const auto chain = reinterpret_cast<XrSwapchain>(uintptr_t{3});
constexpr auto valid = XR_VIEW_STATE_POSITION_VALID_BIT | XR_VIEW_STATE_ORIENTATION_VALID_BIT;

struct Script {
    ID3D12Resource* images[2];
    ID3D12Device* verifyDevice = nullptr;
    ID3D12CommandQueue* verifyQueue = nullptr;
    std::string calls;
    XrTime time = 500;
    uint32_t index = 1, count = 2;
    XrViewStateFlags flags = valid;
    XrResult imageWait = XR_SUCCESS, release = XR_SUCCESS, end = XR_SUCCESS;
    bool render = true;
    XrView pair[2]{};

    void Expect(const char* trace) {
        Check(calls == trace, trace);
        calls.clear();
        time += 100;
    }
} script;

template<class T>
void Header(const T* value, XrStructureType type) {
    Check(value && value->type == type && !value->next, "structure header");
}

XrResult XRAPI_CALL Enumerate(XrSwapchain swap, uint32_t capacity, uint32_t* count,
    XrSwapchainImageBaseHeader* data) {
    Check(swap == chain, "enumerate chain");
    *count = 2;
    if (!capacity) {
        Check(!data, "count only");
        script.calls += 'C';
    } else {
        Check(capacity == 2, "image capacity");
        auto* images = reinterpret_cast<XrSwapchainImageD3D12KHR*>(data);
        for (int i = 0; i < 2; ++i) {
            Header(images + i, XR_TYPE_SWAPCHAIN_IMAGE_D3D12_KHR);
            images[i].texture = script.images[i];
        }
        script.calls += 'I';
    }
    return XR_SUCCESS;
}

XrResult XRAPI_CALL Wait(XrSession s, const XrFrameWaitInfo* info, XrFrameState* state) {
    Check(s == session, "wait session");
    Header(info, XR_TYPE_FRAME_WAIT_INFO);
    Header(state, XR_TYPE_FRAME_STATE);
    state->predictedDisplayTime = script.time;
    state->shouldRender = script.render ? XR_TRUE : XR_FALSE;
    script.calls += 'W';
    return XR_SUCCESS;
}

XrResult XRAPI_CALL Begin(XrSession s, const XrFrameBeginInfo* info) {
    Check(s == session, "begin session");
    Header(info, XR_TYPE_FRAME_BEGIN_INFO);
    script.calls += 'B';
    return XR_SUCCESS;
}

XrResult XRAPI_CALL Locate(XrSession s, const XrViewLocateInfo* info, XrViewState* state,
    uint32_t capacity, uint32_t* count, XrView* views) {
    Header(info, XR_TYPE_VIEW_LOCATE_INFO);
    Header(state, XR_TYPE_VIEW_STATE);
    Check(s == session && capacity == 2 && info->space == space && info->displayTime == script.time &&
        info->viewConfigurationType == XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO, "predicted stereo");
    *count = script.count;
    state->viewStateFlags = script.flags;
    for (uint32_t i = 0; i < *count; ++i) {
        Header(views + i, XR_TYPE_VIEW);
        views[i].pose = {{0, 0, 0, 1}, {i ? .032f : -.032f, static_cast<float>(script.time), 0}};
        views[i].fov = {i ? -.7f : -.8f, .8f, .9f, -.6f};
        script.pair[i] = views[i];
    }
    script.calls += 'L';
    return XR_SUCCESS;
}

XrResult XRAPI_CALL Acquire(XrSwapchain swap, const XrSwapchainImageAcquireInfo* info, uint32_t* index) {
    Header(info, XR_TYPE_SWAPCHAIN_IMAGE_ACQUIRE_INFO);
    Check(swap == chain, "acquire chain");
    *index = script.index;
    script.calls += 'A';
    return XR_SUCCESS;
}

XrResult XRAPI_CALL WaitImage(XrSwapchain swap, const XrSwapchainImageWaitInfo* info) {
    Header(info, XR_TYPE_SWAPCHAIN_IMAGE_WAIT_INFO);
    Check(swap == chain && info->timeout == 1000000, "bounded image wait");
    script.calls += 'T';
    auto result = script.imageWait;
    script.imageWait = XR_SUCCESS;
    return result;
}

XrResult XRAPI_CALL Release(XrSwapchain swap, const XrSwapchainImageReleaseInfo* info) {
    Header(info, XR_TYPE_SWAPCHAIN_IMAGE_RELEASE_INFO);
    Check(swap == chain, "release chain");
    // Act as the consumer on the binding queue at the point of release.
    if (script.verifyDevice) {
        for (UINT eye = 0; eye < 2; ++eye)
            Verify(script.verifyDevice, script.verifyQueue, script.images[script.index], eye, eye);
    }
    script.calls += 'R';
    return script.release;
}

template<class T>
void CheckView(const T& view, int i) {
    Check(!memcmp(&view.pose, &script.pair[i].pose, sizeof(view.pose)) &&
          !memcmp(&view.fov, &script.pair[i].fov, sizeof(view.fov)), "same pose and FOV");
}

XrResult XRAPI_CALL End(XrSession s, const XrFrameEndInfo* info) {
    Header(info, XR_TYPE_FRAME_END_INFO);
    Check(s == session && info->displayTime == script.time &&
        info->environmentBlendMode == XR_ENVIRONMENT_BLEND_MODE_OPAQUE, "end prediction");
    if (info->layerCount == 0) {
        Check(!info->layers, "empty end");
        script.calls += 'E';
        return script.end;
    }
    Check(info->layerCount == 1 && info->layers, "single layer");
    auto* layer = reinterpret_cast<const XrCompositionLayerProjection*>(info->layers[0]);
    Header(layer, XR_TYPE_COMPOSITION_LAYER_PROJECTION);
    Check(layer->space == space && !layer->layerFlags && layer->viewCount == 2, "projection");
    for (int i = 0; i < 2; ++i) {
        const auto& v = layer->views[i];
        Header(&v, XR_TYPE_COMPOSITION_LAYER_PROJECTION_VIEW);
        CheckView(v, i);
        const auto& rect = v.subImage.imageRect;
        Check(v.subImage.swapchain == chain && v.subImage.imageArrayIndex == static_cast<uint32_t>(i) &&
            !rect.offset.x && !rect.offset.y && rect.extent.width == 13 && rect.extent.height == 7,
            "full eye subimage");
    }
    script.calls += 'P';
    return script.end;
}

struct Source : D3D12StereoSource {
    D3D12Eyes eyes{};
    uint64_t generation = 7, number = 0;
    D3D12Eyes Render(const Frame& frame, const std::array<XrView, 2>& views) noexcept override {
        Check(frame.displayTime == script.time && frame.generation == generation && frame.number == number,
            "render identity");
        CheckView(views[0], 0);
        CheckView(views[1], 1);
        script.calls += 'D';
        return eyes;
    }
};
}
