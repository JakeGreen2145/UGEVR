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
XrResult WaitImage(XrSwapchain, const XrSwapchainImageWaitInfo*) { trace += 'w'; return XR_SUCCESS; }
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
    return XR_SUCCESS;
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
struct Fixture {
    Warp warp;
    ComPtr<Texture> target = warp.Make(Color(2), 10);
    ComPtr<Texture> left = warp.Make(Color(1), 38), right = warp.Make(Color(1), 93);
    ULONG refs = References(left.Get());
    uint64_t counter = 0x100000000ULL;
    D3D11Handoff host{counter};
};
Fixture* test;
}

extern "C" __declspec(dllexport) void* Start(Texture** left, Texture** right) {
    test = new Fixture;
    auto& host = test->host;
    image = test->target.Get();
    *left = test->left.Get();
    *right = test->right.Get();
    ComPtr<IDXGIDevice> dxgi;
    ComPtr<IDXGIAdapter> adapter;
    DXGI_ADAPTER_DESC desc{};
    Check(SUCCEEDED(test->warp.device.As(&dxgi)) && SUCCEEDED(dxgi->GetAdapter(&adapter)) &&
        SUCCEEDED(adapter->GetDesc(&desc)), "WARP LUID");
    luid = desc.AdapterLuid;
    predicted = timeBase;
    Check(host.Open(Resolve, Fallback) &&
        host.CreateSession(test->warp.device.Get(), DXGI_FORMAT_R8G8B8A8_UNORM) &&
        host.Poll(), "ready");
    return &host;
}
extern "C" __declspec(dllexport) void Predict(uint64_t number) {
    trace.clear();
    auto& host = test->host;
    Check(host.Predict(test->counter, number).protocol.outcome == Outcome::Predicted &&
        host.Predict(test->counter, number + 1).protocol.outcome == Outcome::Inactive &&
        !host.Poll() && trace == "WL", "exactly one prediction, no acquisition");
}
extern "C" __declspec(dllexport) void Verify(int step) {
    auto& host = test->host;
    if (step == -1) {
        Check(trace == "WL", "wrong thread and stale callback cannot consume queued frame");
        return;
    }
    if (step == 0) {
        Check(trace == "WL" && References(test->left.Get()) == test->refs + 1, "queued only");
        test->warp.Verify(image, 0, 10, "untouched");
        Check(host.Abandon() && !host.Abandon(), "abandon once");
    }
    if (step == 3) {
        host.Stop();
        host.Stop();
        Check(trace == "WLsABSI", "end before stop");
    } else if (step == 1) {
        Check(trace == "WLAwRE" && host.Last().protocol.outcome == Outcome::Submitted, "one submission");
    } else Check(trace == "WLs" && host.Last().protocol.outcome == Outcome::Skipped, "skip");
    Check(References(test->left.Get()) == test->refs, "released");
    test->warp.Verify(image, 0, step ? 38 : 10, "left");
    test->warp.Verify(image, 1, step ? 93 : 11, "right");
}
extern "C" __declspec(dllexport) void DestroyFixture() {
    Check(trace == "WLsABSI", "late event ignored");
    delete test;
}
