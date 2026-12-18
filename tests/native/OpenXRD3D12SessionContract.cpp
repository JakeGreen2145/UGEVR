#include "../../src/OpenXRD3D12Instance.h"
#include "OpenXRD3D12Script.h"

namespace {
const auto instance = reinterpret_cast<XrInstance>(uintptr_t{4});
constexpr auto graphicsExtension = XR_KHR_D3D12_ENABLE_EXTENSION_NAME;
}
#include "OpenXRScriptedNegotiation.h"

namespace {
constexpr auto format = DXGI_FORMAT_R8G8B8A8_UNORM;
ID3D12Device* expectedDevice;
ID3D12CommandQueue* expectedQueue;
bool mismatch = false;
XrResult colorResult = XR_SUCCESS, destroyResult = XR_SUCCESS, beginResult = XR_SUCCESS;
XrSessionState nextState = XR_SESSION_STATE_UNKNOWN;

XrResult XRAPI_CALL Requirements(XrInstance owner, XrSystemId system, XrGraphicsRequirementsD3D12KHR* out) {
    CHECK(owner == instance && system == 9);
    Header(out, XR_TYPE_GRAPHICS_REQUIREMENTS_D3D12_KHR);
    out->adapterLuid = expectedDevice->GetAdapterLuid();
    if (mismatch) out->adapterLuid.LowPart ^= 1;
    out->minFeatureLevel = D3D_FEATURE_LEVEL_11_0;
    script.calls += 'Q';
    return XR_SUCCESS;
}

XrResult XRAPI_CALL CreateSession(XrInstance owner, const XrSessionCreateInfo* info, XrSession* out) {
    CHECK(owner == instance && info->type == XR_TYPE_SESSION_CREATE_INFO && info->systemId == 9);
    auto* gpu = static_cast<const XrGraphicsBindingD3D12KHR*>(info->next);
    Header(gpu, XR_TYPE_GRAPHICS_BINDING_D3D12_KHR);
    CHECK(gpu->device == expectedDevice && gpu->queue == expectedQueue);
    script.calls += 'S';
    *out = session;
    return XR_SUCCESS;
}

XrResult XRAPI_CALL Local(XrSession s, const XrReferenceSpaceCreateInfo* info, XrSpace* out) {
    Header(info, XR_TYPE_REFERENCE_SPACE_CREATE_INFO);
    CHECK(s == session && info->referenceSpaceType == XR_REFERENCE_SPACE_TYPE_LOCAL);
    const XrPosef identity{{0, 0, 0, 1}, {}};
    CHECK(!memcmp(&identity, &info->poseInReferenceSpace, sizeof(identity)));
    script.calls += 'H';
    *out = space;
    return XR_SUCCESS;
}

XrResult XRAPI_CALL Color(XrSession s, const XrSwapchainCreateInfo* info, XrSwapchain* out) {
    Header(info, XR_TYPE_SWAPCHAIN_CREATE_INFO);
    CHECK(s == session && info->format == format && info->width == width && info->height == height);
    CHECK(info->sampleCount == 1 && info->faceCount == 1 && info->mipCount == 1 && info->arraySize == 2);
    CHECK(info->usageFlags == (XR_SWAPCHAIN_USAGE_COLOR_ATTACHMENT_BIT | XR_SWAPCHAIN_USAGE_SAMPLED_BIT |
                              XR_SWAPCHAIN_USAGE_TRANSFER_DST_BIT));
    script.calls += 'K';
    *out = chain; // Undefined output on error must never be destroyed.
    return colorResult;
}

XrResult XRAPI_CALL Poll(XrInstance owner, XrEventDataBuffer* event) {
    CHECK(owner == instance);
    Header(event, XR_TYPE_EVENT_DATA_BUFFER);
    if (nextState == XR_SESSION_STATE_UNKNOWN) return XR_EVENT_UNAVAILABLE;
    XrEventDataSessionStateChanged change{XR_TYPE_EVENT_DATA_SESSION_STATE_CHANGED, nullptr, session, nextState};
    memcpy(event, &change, sizeof(change));
    nextState = XR_SESSION_STATE_UNKNOWN;
    script.calls += 'V';
    return XR_SUCCESS;
}

XrResult XRAPI_CALL Start(XrSession s, const XrSessionBeginInfo* info) {
    Header(info, XR_TYPE_SESSION_BEGIN_INFO);
    CHECK(s == session && info->primaryViewConfigurationType == XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO);
    script.calls += 'G';
    return beginResult;
}

XrResult XRAPI_CALL Stop(XrSession s) {
    CHECK(s == session);
    script.calls += 'X';
    return XR_SUCCESS;
}

XrResult XRAPI_CALL DestroyColor(XrSwapchain c) {
    CHECK(c == chain);
    script.calls += 'k';
    return XR_SUCCESS;
}

XrResult XRAPI_CALL DestroySpace(XrSpace h) {
    CHECK(h == space);
    script.calls += 'h';
    return XR_SUCCESS;
}

XrResult XRAPI_CALL Destroy(XrSession s) {
    CHECK(s == session);
    trace += 'S';
    script.calls += 's';
    return destroyResult;
}

XrResult XRAPI_CALL Formats(XrSession s, uint32_t n, uint32_t* count, int64_t* out) {
    CHECK(s == session);
    *count = 2;
    if (n) {
        CHECK(n == 2);
        out[0] = DXGI_FORMAT_B8G8R8A8_UNORM;
        out[1] = fault == "format" ? DXGI_FORMAT_R8G8B8A8_UNORM_SRGB : format;
        if (fault == "overflow") *count = 3;
    }
    return XR_SUCCESS;
}

XrResult Get(XrInstance i, const char* name, PFN_xrVoidFunction* out) {
    const std::string key(name);
    const bool global = key == "xrEnumerateInstanceExtensionProperties" || key == "xrCreateInstance";
    Check(i == (global ? XR_NULL_HANDLE : instance), "lookup scope");
    if (++lookups == missing) return missing % 2 ? XR_SUCCESS : XR_ERROR_FUNCTION_UNSUPPORTED;
    auto set = [&](auto fn) { std::memcpy(out, &fn, sizeof(fn)); };
    if (key == "xrEnumerateInstanceExtensionProperties") set(Extensions);
    else if (key == "xrCreateInstance") set(Create);
    else if (key == "xrDestroyInstance") set(DestroyInstance);
    else if (key == "xrGetSystem") set(System);
    else if (key == "xrEnumerateViewConfigurations") set(Configs);
    else if (key == "xrEnumerateViewConfigurationViews") set(Views);
    else if (key == "xrEnumerateEnvironmentBlendModes") set(Modes);
    else if (key == "xrGetD3D12GraphicsRequirementsKHR") set(Requirements);
    else if (key == "xrCreateSession") set(CreateSession);
    else if (key == "xrCreateReferenceSpace") set(Local);
    else if (key == "xrCreateSwapchain") set(Color);
    else if (key == "xrPollEvent") set(Poll);
    else if (key == "xrDestroySwapchain") set(DestroyColor);
    else if (key == "xrDestroySpace") set(DestroySpace);
    else if (key == "xrDestroySession") set(Destroy);
    else if (key == "xrBeginSession") set(Start);
    else if (key == "xrEnumerateSwapchainImages") set(Enumerate);
    else if (key == "xrWaitFrame") set(Wait);
    else if (key == "xrBeginFrame") set(Begin);
    else if (key == "xrEndFrame") set(End);
    else if (key == "xrEndSession") set(Stop);
    else if (key == "xrLocateViews") set(Locate);
    else if (key == "xrAcquireSwapchainImage") set(Acquire);
    else if (key == "xrWaitSwapchainImage") set(WaitImage);
    else if (key == "xrReleaseSwapchainImage") set(Release);
    else if (key == "xrEnumerateSwapchainFormats") set(Formats);
    else return XR_ERROR_FUNCTION_UNSUPPORTED;
    return XR_SUCCESS;
}
}

int main() {
    ComPtr<IDXGIFactory4> factory;
    OK(CreateDXGIFactory1(IID_PPV_ARGS(&factory)));
    ComPtr<IDXGIAdapter> warp;
    OK(factory->EnumWarpAdapter(IID_PPV_ARGS(&warp)));
    ComPtr<ID3D12Device> device;
    OK(D3D12CreateDevice(warp.Get(), D3D_FEATURE_LEVEL_11_0, IID_PPV_ARGS(&device)));
    auto* d = device.Get();
    auto queue = Queue(d), copy = Queue(d, D3D12_COMMAND_LIST_TYPE_COPY);
    auto* q = queue.Get();
    auto a = Texture2D(d, 2), b = Texture2D(d, 2);
    auto left = Texture2D(d), right = Texture2D(d);
    Paint(d, q, left.Get(), 0);
    Paint(d, q, right.Get(), 1);
    Paint(d, q, a.Get(), 2);
    Paint(d, q, b.Get(), 2);
    script.images[0] = a.Get();
    script.images[1] = b.Get();
    Source source;
    source.eyes = {q, {left.Get(), rt}, {right.Get(), rt}};
    D3D12Dispatch api{Enumerate, Wait, Begin, Locate, Acquire, WaitImage, Release, End};
    expectedDevice = d;
    expectedQueue = q;
    D3D12SessionDispatch dispatch{Requirements, CreateSession, Local, Color, Poll, Start, Stop,
        DestroyColor, DestroySpace, Destroy, api, Formats};
    uint64_t counter = 6;
    auto create = [&](D3D12Session& owner) {
        return owner.Create(instance, 9, d, q, width, height, format);
    };
    {
        D3D12Session refused(dispatch, counter), wrong(dispatch, counter), partial(dispatch, counter);
        mismatch = true;
        CHECK(!create(refused) && refused.Status().restart == D3D12Restart::Device);
        mismatch = false;
        CHECK(!wrong.Create(instance, 9, d, copy.Get(), width, height, format));
        script.Expect("QQ");
        colorResult = XR_ERROR_SWAPCHAIN_FORMAT_UNSUPPORTED;
        destroyResult = XR_ERROR_RUNTIME_FAILURE;
        CHECK(!create(partial) && partial.Status().failure == colorResult);
        CHECK(!partial.Status().destroyColor && partial.Status().destroySpace == XR_SUCCESS &&
              partial.Status().destroySession == destroyResult && partial.Status().restart == D3D12Restart::Instance);
        script.Expect("QSHKhs");
        colorResult = destroyResult = XR_SUCCESS;
    }
    {
        D3D12Session failed(dispatch, counter);
        CHECK(create(failed));
        nextState = XR_SESSION_STATE_READY;
        beginResult = XR_ERROR_SESSION_LOST;
        CHECK(!failed.Poll() && failed.Status().failure == beginResult && counter == 6);
        script.Expect("QSHKVGkhs");
        beginResult = XR_SUCCESS;
    }

    {
        D3D12Session failed(dispatch, counter);
        CHECK(create(failed));
        nextState = XR_SESSION_STATE_READY;
        script.images[0] = nullptr;
        CHECK(!failed.Poll() && failed.Status().reason == D3D12Stage::Images && counter == 6);
        script.images[0] = a.Get();
        script.Expect("QSHKVGCIkhs");
    }
    ComPtr<ID3D12Fence> gate;
    OK(d->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&gate)));
    const auto baseline = References(b.Get());
    auto start = [&](D3D12Session& owner) {
        CHECK(create(owner) && !owner.Poll());
        CHECK(owner.Run(counter, 1, source).protocol.outcome == Outcome::Inactive);
        nextState = XR_SESSION_STATE_READY;
        CHECK(owner.Poll() && owner.Status().generation == counter);
        source.generation = counter;
        source.number = 1;
        script.Expect("QSHKVGCI");
    };
    auto submit = [&](auto& owner, UINT64 value) {
        OK(q->Wait(gate.Get(), value));
        auto result = owner.Run(counter, 1, source);
        CHECK(result.transfer == Result::Queued && References(b.Get()) > baseline);
    };
    auto complete = [&](UINT64 value) {
        OK(gate->Signal(value));
        Verify(d, q, b.Get(), 0, 0);
        Verify(d, q, b.Get(), 1, 1);
    };
    {
        D3D12Session owner(dispatch, counter);
        start(owner);
        CHECK(counter == 7);
        submit(owner, 1);
        nextState = XR_SESSION_STATE_STOPPING;
        CHECK(!owner.Poll() && owner.Status().draining && !owner.Status().generation);
        CHECK(owner.Run(counter, 2, source).protocol.outcome == Outcome::Inactive);
        nextState = XR_SESSION_STATE_IDLE;
        CHECK(!owner.Poll());
        script.Expect("WBLATDRPV");
        complete(1);
        CHECK(owner.Poll() && References(b.Get()) == baseline);
        nextState = XR_SESSION_STATE_READY;
        CHECK(owner.Poll() && counter == 8);
        CHECK(owner.Run(7, 1, source).protocol.outcome == Outcome::Stale);
        script.Expect("XVVGCI");
        script.imageWait = XR_ERROR_SESSION_LOST;
        auto loss = owner.Run(counter, 1, source);
        CHECK(loss.protocol.imageOutstanding && !loss.protocol.release && owner.Status().stopped);
        CHECK(owner.Stop());
        script.Expect("WBLATkhs");
    }
    {
        D3D12Session owner(dispatch, counter);
        start(owner);
        submit(owner, 2);
        nextState = XR_SESSION_STATE_LOSS_PENDING;
        CHECK(!owner.Poll() && owner.Status().stopped && !owner.Stop());
        CHECK(owner.Status().fence == Result::Pending && !owner.Status().destroySession);
        script.Expect("WBLATDRPV");
        complete(2);
        CHECK(owner.Stop() && owner.Stop() && owner.Status().fence == Result::Complete);
        script.Expect("khs");
    }
    {
        D3D12Session owner(dispatch, counter);
        start(owner);
        script.end = XR_ERROR_INSTANCE_LOST;
        submit(owner, 3);
        CHECK(owner.Status().restart == D3D12Restart::Instance && !owner.Status().generation);
        script.Expect("WBLATDRP");
    }
    D3D12SessionStatus saved;
    CHECK(!D3D12Session::Collect(instance, saved) && saved.draining && References(b.Get()) > baseline);
    D3D12Session blocked(dispatch, counter);
    CHECK(!create(blocked));
    script.Expect("");
    complete(3);
    CHECK(D3D12Session::Collect(instance, saved) && saved.destroySession == XR_SUCCESS);
    CHECK(saved.restart == D3D12Restart::Instance && References(b.Get()) == baseline);
    script.Expect("khs");
    {
        D3D12Session owner(dispatch, counter);
        script.end = XR_SUCCESS;
        start(owner);
        submit(owner, 4);
        CHECK(!owner.Stop() && !owner.Stop() && owner.Status().draining);
        CHECK(owner.Run(counter, 2, source).protocol.outcome == Outcome::Inactive);
        script.Expect("WBLATDRP");
        complete(4);
        CHECK(owner.Stop() && References(b.Get()) == baseline);
        script.Expect("khs");
    }
    for (missing = 1; missing <= 26; ++missing) {
        trace.clear();
        lookups = 0;
        D3D12Instance owner(counter);
        CHECK(!owner.Open(Get, Fallback) && owner.Status().failure == XR_ERROR_FUNCTION_UNSUPPORTED);
        CHECK(trace == (missing <= 2 ? "" : missing == 3 ? "CFI" : "CI"));
    }
    missing = 0;
    for (auto name : {"extension", "mono", "count", "limits", "blend"}) {
        trace.clear();
        fault = name;
        D3D12Instance owner(counter);
        CHECK(!owner.Open(Get, Fallback) && owner.Status().stopped);
        CHECK(trace == (fault == "extension" ? "" : "CI"));
    }
    for (auto name : {"format", "overflow"}) {
        fault = name;
        D3D12Instance owner(counter);
        CHECK(owner.Open(Get, Fallback) && !owner.CreateSession(d, q, format));
        CHECK(owner.Session()->reason == D3D12Stage::Formats);
        CHECK(owner.Session()->failure == (fault == "format" ?
            XR_ERROR_SWAPCHAIN_FORMAT_UNSUPPORTED : XR_ERROR_RUNTIME_FAILURE));
        script.Expect("QSs");
    }
    fault.clear();
    for (UINT64 value : {5u, 6u}) {
        trace.clear();
        {
            D3D12Instance owner(counter);
            CHECK(owner.Open(Get, Fallback) && owner.Status().width == width && owner.Status().height == height);
            CHECK(owner.CreateSession(d, q, format) && !owner.CreateSession(d, q, format));
            nextState = XR_SESSION_STATE_READY;
            CHECK(owner.Poll() && owner.Session()->generation == counter);
            source.generation = counter;
            submit(owner, value);
            CHECK(!owner.Stop() && owner.Session()->draining && !owner.Status().destroyInstance);
            CHECK(!owner.Open(Get, Fallback) && !owner.Poll() && trace == "C");
            script.Expect("QSHKVGCIWBLATDRP");
            if (value == 5) {
                complete(value);
                CHECK(owner.Stop() && owner.Stop() && owner.Status().destroyInstance == XR_SUCCESS);
            }
        }
        if (value == 6) {
            CHECK(!D3D12Instance::Collect() && trace == "C" && References(b.Get()) > baseline);
            script.Expect("");
            complete(value);
            CHECK(D3D12Instance::Collect() && D3D12Instance::Collect());
        }
        CHECK(trace == "CSI" && References(b.Get()) == baseline);
        script.Expect("khs");
    }
    std::puts("PASS OpenXR D3D12 instance and session: scripted dispatch, WARP stereo, restart and deferred cleanup");
}
