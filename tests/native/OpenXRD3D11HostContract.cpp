#include "OpenXRScriptedStereo.h"

namespace {
struct Fixture {
    Warp warp;
    ComPtr<Texture> target = warp.Make(Color(2), 10);
    ComPtr<Texture> left = warp.Make(Color(1), 38), right = warp.Make(Color(1), 93);
    ULONG refs = References(left.Get());
};
Fixture* test;
}

extern "C" __declspec(dllexport) XrResult ScriptedGet(XrInstance i, const char* name, PFN_xrVoidFunction* out) {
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

extern "C" __declspec(dllexport) void Verify(const char* expected, unsigned retained, int copied) {
    if (trace != expected) std::fprintf(stderr, "expected %s, observed %s\n", expected, trace.c_str());
    Check(trace == expected, "host ordering");
    trace.clear();
    Check(References(test->left.Get()) == test->refs + retained, "texture ownership");
    test->warp.Verify(image, 0, copied ? 38 : 10, "left");
    test->warp.Verify(image, 1, copied ? 93 : 11, "right");
}
extern "C" __declspec(dllexport) void Fault(const char* value) { fault = value; }
extern "C" __declspec(dllexport) void Finish() { delete test; }
