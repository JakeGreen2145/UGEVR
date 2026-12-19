#include "OpenXRScriptedInstance.h"
#include "../../src/OpenXRD3D11Handoff.h"

namespace {
constexpr XrTime timeBase = 0x123456789LL;
XrTime predicted;
XrView views[2] = {
    {XR_TYPE_VIEW, nullptr, {{0, 0, 0, 1}, {-.03f, 1, 2}}, {-.9f, .7f, .8f, -.6f}},
    {XR_TYPE_VIEW, nullptr, {{0, 1, 0, 0}, {.03f, 3, 4}}, {-.7f, .9f, .6f, -.8f}}
};
XrResult PredictWait(XrSession, const XrFrameWaitInfo*, XrFrameState* state) {
    trace += 'W';
    state->predictedDisplayTime = ++predicted;
    state->shouldRender = XR_TRUE;
    return XR_SUCCESS;
}
XrResult Locate(XrSession, const XrViewLocateInfo* info, XrViewState* state,
                uint32_t n, uint32_t* count, XrView* out) {
    Check(info->displayTime == predicted && n == 2, "locate identity");
    trace += 'L';
    *count = 2;
    state->viewStateFlags = XR_VIEW_STATE_POSITION_VALID_BIT | XR_VIEW_STATE_ORIENTATION_VALID_BIT;
    memcpy(out, views, sizeof(views));
    return XR_SUCCESS;
}
XrResult Acquire(XrSwapchain, const XrSwapchainImageAcquireInfo*, uint32_t* index) {
    trace += 'A';
    *index = 0;
    return XR_SUCCESS;
}
XrResult WaitImage(XrSwapchain, const XrSwapchainImageWaitInfo*) {
    trace += 'w';
    return fault == "wait-then-loss" ? XR_ERROR_RUNTIME_FAILURE : XR_SUCCESS;
}
XrResult Release(XrSwapchain, const XrSwapchainImageReleaseInfo*) { trace += 'R'; return XR_SUCCESS; }
XrResult Project(XrSession, const XrFrameEndInfo* info) {
    Check(info->displayTime == predicted, "end identity");
    if (info->layerCount) {
        auto layer = reinterpret_cast<const XrCompositionLayerProjection*>(info->layers[0]);
        Check(info->layerCount == 1 && layer->viewCount == 2, "projection");
        for (unsigned i = 0; i < 2; ++i)
            Check(!memcmp(&views[i].pose, &layer->views[i].pose, sizeof(XrPosef)) &&
                  !memcmp(&views[i].fov, &layer->views[i].fov, sizeof(XrFovf)), "original views");
        trace += 'E';
    } else trace += 's';
    return fault == "wait-then-loss" ? XR_ERROR_INSTANCE_LOST : XR_SUCCESS;
}
XrResult Resolve(XrInstance i, const char* name, PFN_xrVoidFunction* out) {
    const std::string key(name);
    auto set = [&](auto fn) { memcpy(out, &fn, sizeof(fn)); };
    if (key == "xrWaitFrame") set(PredictWait);
    else if (key == "xrLocateViews") set(Locate);
    else if (key == "xrAcquireSwapchainImage") set(Acquire);
    else if (key == "xrWaitSwapchainImage") set(WaitImage);
    else if (key == "xrReleaseSwapchainImage") set(Release);
    else if (key == "xrEndFrame") set(Project);
    else return Get(i, name, out);
    return XR_SUCCESS;
}
}
