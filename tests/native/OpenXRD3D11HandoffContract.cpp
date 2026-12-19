#include "OpenXRScriptedStereo.h"

namespace {
struct Fixture {
    Warp warp;
    ComPtr<Texture> target = warp.Make(Color(2), 10);
    ComPtr<Texture> left = warp.Make(Color(1), 38), right = warp.Make(Color(1), 93);
    ULONG refs = References(left.Get());
    uint64_t counter = 0x100000000ULL;
    D3D11Handoff host{counter};
};
Fixture* test;
bool announce;
XrResult PollChange(XrInstance i, XrEventDataBuffer* event) {
    if (!announce) return Poll(i, event);
    announce = false;
    XrEventDataReferenceSpaceChangePending change{XR_TYPE_EVENT_DATA_REFERENCE_SPACE_CHANGE_PENDING,
        nullptr, session, XR_REFERENCE_SPACE_TYPE_LOCAL, timeBase + 2};
    std::memcpy(event, &change, sizeof(change));
    return XR_SUCCESS;
}
XrResult ResolveChange(XrInstance i, const char* name, PFN_xrVoidFunction* out) {
    if (std::strcmp(name, "xrPollEvent")) return Resolve(i, name, out);
    PFN_xrPollEvent poll = PollChange;
    std::memcpy(out, &poll, sizeof(poll));
    return XR_SUCCESS;
}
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
    Check(host.Open(ResolveChange, Fallback) &&
        host.CreateSession(test->warp.device.Get(), DXGI_FORMAT_R8G8B8A8_UNORM) &&
        host.Poll(), "ready");
    announce = true;
    Check(host.Poll(), "scheduled LOCAL change");
    return &host;
}
extern "C" __declspec(dllexport) void Transition(uint64_t number) {
    auto& host = test->host;
    auto prior = test->counter;
    trace.clear();
    auto boundary = host.Predict(prior, number).protocol;
    Prediction empty{};
    Check(boundary.outcome == Outcome::Skipped && boundary.frame.displayTime == timeBase + 2 &&
        trace == "Ws" && !host.Take(empty) && test->counter == prior + 1, "empty boundary frame");
    Check(host.Predict(prior, number + 1).protocol.outcome == Outcome::Stale && trace == "Ws",
        "old generation reached wait");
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
