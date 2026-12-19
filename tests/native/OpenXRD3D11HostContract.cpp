#include "OpenXRScriptedStereo.h"

namespace {
struct Fixture {
    Warp warp;
    ComPtr<Texture> target = warp.Make(Color(2), 10);
    ComPtr<Texture> left = warp.Make(Color(1), 38), right = warp.Make(Color(1), 93);
    ULONG refs = References(left.Get());
};
Fixture* test;
Fixture* replacement;
unsigned burst;
XrResult EventQueue(XrInstance i, XrEventDataBuffer* out) {
    if (!burst) return Poll(i, out);
    trace += 'P';
    if (--burst) {
        XrEventDataSessionStateChanged visible{XR_TYPE_EVENT_DATA_SESSION_STATE_CHANGED, nullptr,
            session, XR_SESSION_STATE_VISIBLE};
        std::memcpy(out, &visible, sizeof(visible));
    } else {
        XrEventDataReferenceSpaceChangePending change{XR_TYPE_EVENT_DATA_REFERENCE_SPACE_CHANGE_PENDING,
            nullptr, session, XR_REFERENCE_SPACE_TYPE_LOCAL, predicted};
        std::memcpy(out, &change, sizeof(change));
    }
    return XR_SUCCESS;
}
}

extern "C" __declspec(dllexport) XrResult ScriptedGet(XrInstance i, const char* name, PFN_xrVoidFunction* out) {
    if (!std::strcmp(name, "xrPollEvent")) {
        PFN_xrPollEvent poll = EventQueue;
        std::memcpy(out, &poll, sizeof(poll));
        return XR_SUCCESS;
    }
    return Resolve(i, name, out);
}
extern "C" __declspec(dllexport) XrResult ScriptedDestroy(XrInstance i) { return Fallback(i); }

extern "C" __declspec(dllexport) void Setup(Texture** left, Texture** right) {
    test = new Fixture;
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
}

// Keep the old resources live to exercise stale submissions after the
// production host has released its references. Both devices use WARP.
extern "C" __declspec(dllexport) void NewDevice(Texture** left, Texture** right) {
    Check(!replacement, "one replacement");
    replacement = new Fixture;
    Check(replacement->warp.device.Get() != test->warp.device.Get(), "distinct devices");
    *left = replacement->left.Get();
    *right = replacement->right.Get();
    // Keep returning the retired swapchain until the caller explicitly switches.
}

extern "C" __declspec(dllexport) void ReplaceImages() {
    Check(replacement && image == test->target.Get(), "replace images once");
    std::swap(test, replacement);
    image = test->target.Get();
}

extern "C" __declspec(dllexport) void Verify(const char* expected, unsigned retained, int copied) {
    if (trace != expected) std::fprintf(stderr, "expected %s, observed %s\n", expected, trace.c_str());
    Check(trace == expected, "host ordering");
    trace.clear();
    Check(References(test->left.Get()) == test->refs + retained, "texture ownership");
    test->warp.Verify(image, 0, copied ? 38 : 10, "left");
    test->warp.Verify(image, 1, copied ? 93 : 11, "right");
}
extern "C" __declspec(dllexport) void Fault(const char* value) {
    if (!std::strcmp(value, "burst")) burst = 18;
    else fault = value;
}
extern "C" __declspec(dllexport) void Finish() { delete replacement; delete test; }
