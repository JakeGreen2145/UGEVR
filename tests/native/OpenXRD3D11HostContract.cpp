#include "OpenXRScriptedStereo.h"
#include <cmath>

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
bool offerMask, changeMask;
unsigned queries[2]{};
XrResult MaskExtensions(const char* layer, uint32_t n, uint32_t* count, XrExtensionProperties* out) {
    auto result = Extensions(layer, n, count, out);
    if (n) strcpy_s(out[0].extensionName, XR_KHR_VISIBILITY_MASK_EXTENSION_NAME);
    return result;
}
XrResult MaskCreate(const XrInstanceCreateInfo* info, XrInstance* out) {
    Check(info->enabledExtensionCount == 2 &&
        !strcmp(info->enabledExtensionNames[1], XR_KHR_VISIBILITY_MASK_EXTENSION_NAME), "optional mask extension");
    auto copy = *info;
    --copy.enabledExtensionCount;
    return Create(&copy, out);
}
XrResult Mask(XrSession s, XrViewConfigurationType type, uint32_t eye,
              XrVisibilityMaskTypeKHR kind, XrVisibilityMaskKHR* out) {
    Check(s == session && type == XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO && eye < 2 &&
        kind == XR_VISIBILITY_MASK_TYPE_HIDDEN_TRIANGLE_MESH_KHR && out->type == XR_TYPE_VISIBILITY_MASK_KHR,
        "hidden mesh request");
    ++queries[eye];
    if (eye == 1) return XR_SUCCESS; // valid empty mesh
    out->vertexCountOutput = 4;
    out->indexCountOutput = 3;
    if (out->vertexCapacityInput) {
        Check(out->vertexCapacityInput == 4 && out->indexCapacityInput == 3, "mask capacities");
        const auto& f = views[eye].fov;
        out->vertices[0] = {std::tan(f.angleLeft), std::tan(f.angleUp)};
        out->vertices[1] = {std::tan(f.angleRight), std::tan(f.angleDown)};
        out->vertices[2] = {0, 0};
        out->indices[0] = 1;
        out->indices[1] = 0;
        out->indices[2] = queries[eye] > 2 ? 4u : 2u; // malformed replacement
    }
    return XR_SUCCESS;
}
XrResult EventQueue(XrInstance i, XrEventDataBuffer* out) {
    if (changeMask) {
        changeMask = false;
        XrEventDataVisibilityMaskChangedKHR changed{XR_TYPE_EVENT_DATA_VISIBILITY_MASK_CHANGED_KHR,
            nullptr, session, XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO, 0};
        std::memcpy(out, &changed, sizeof(changed));
        return XR_SUCCESS;
    }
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
    if (offerMask) {
        auto set = [&](auto fn) { std::memcpy(out, &fn, sizeof(fn)); return XR_SUCCESS; };
        if (!std::strcmp(name, "xrEnumerateInstanceExtensionProperties")) return set(MaskExtensions);
        if (!std::strcmp(name, "xrCreateInstance")) return set(MaskCreate);
        if (!std::strcmp(name, "xrGetVisibilityMaskKHR")) return set(Mask);
    }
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

extern "C" __declspec(dllexport) void Configure(DXGI_FORMAT first, DXGI_FORMAT second,
    DXGI_FORMAT selected, DXGI_FORMAT storage, int noRightView, Texture** left, Texture** right) {
    offered = {first};
    if (second) offered.push_back(second);
    expectedFormat = selected;
    auto eye = Color(1, storage == DXGI_FORMAT_R8G8B8A8_UNORM_SRGB ?
        DXGI_FORMAT_R8G8B8A8_UNORM : DXGI_FORMAT_R8G8B8A8_TYPELESS);
    eye.BindFlags |= D3D11_BIND_SHADER_RESOURCE;
    test->left = test->warp.Make(eye, 38);
    if (noRightView) eye.BindFlags = D3D11_BIND_RENDER_TARGET;
    test->right = test->warp.Make(eye, 93);
    test->target = test->warp.Make(Color(2, storage), 10);
    image = test->target.Get();
    *left = test->left.Get();
    *right = test->right.Get();
    test->warp.context->Flush();
    test->refs = References(*left);
    test->warp.context->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_LINELIST);
}

static void VerifySrgb(UINT slice, UINT seed, bool gamma) {
    auto& warp = test->warp;
    D3D11_TEXTURE2D_DESC desc{};
    image->GetDesc(&desc);
    desc.ArraySize = 1;
    desc.BindFlags = 0;
    desc.Usage = D3D11_USAGE_STAGING;
    desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    ComPtr<Texture> staging;
    Check(SUCCEEDED(warp.device->CreateTexture2D(&desc, nullptr, &staging)), "sRGB staging");
    warp.context->CopySubresourceRegion(staging.Get(), 0, 0, 0, 0, image, slice, nullptr);
    D3D11_MAPPED_SUBRESOURCE map{};
    Check(SUCCEEDED(warp.context->Map(staging.Get(), 0, D3D11_MAP_READ, 0, &map)), "sRGB map");
    const auto linear = Pattern(desc.Width, desc.Height, seed);
    for (UINT y = 0; y < desc.Height; ++y) {
        auto row = static_cast<BYTE*>(map.pData) + y * map.RowPitch;
        for (UINT x = 0; x < desc.Width; ++x) {
            auto rgb = linear.data() + 4 * (y * desc.Width + x);
            for (UINT c = 0; c < 3; ++c) {
                double v = rgb[c] / 255.0;
                double encoded = v <= .0031308 ? 12.92 * v : 1.055 * std::pow(v, 1.0 / 2.4) - .055;
                UINT channel = expectedFormat == DXGI_FORMAT_B8G8R8A8_UNORM_SRGB ? 2 - c : c;
                if (gamma) Check(row[4*x + channel] == rgb[c], "exact Gamma bytes");
                else Check(std::abs(row[4*x + channel] - std::lround(encoded * 255)) <= 1, "sRGB midtones");
            }
            Check(row[4*x + 3] == rgb[3], "unchanged alpha");
        }
    }
    warp.context->Unmap(staging.Get(), 0);
}

extern "C" __declspec(dllexport) void Verify(const char* expected, unsigned retained, int copied) {
    if (trace != expected) std::fprintf(stderr, "expected %s, observed %s\n", expected, trace.c_str());
    Check(trace == expected, "host ordering");
    trace.clear();
    if (copied == 2 || copied == 3) {
        VerifySrgb(0, 38, copied == 3);
        VerifySrgb(1, 93, copied == 3);
        D3D11_PRIMITIVE_TOPOLOGY topology{};
        test->warp.context->IAGetPrimitiveTopology(&topology);
        Check(topology == D3D11_PRIMITIVE_TOPOLOGY_LINELIST, "restore Unity pipeline");
        test->warp.Verify(test->left.Get(), 0, 38, "original left");
        test->warp.Verify(test->right.Get(), 0, 93, "original right");
        Check(References(test->left.Get()) == test->refs, "released converted eye");
        return;
    }
    Check(References(test->left.Get()) == test->refs + retained, "texture ownership");
    test->warp.Verify(image, 0, copied ? 38 : 10, "left");
    test->warp.Verify(image, 1, copied ? 93 : 11, "right");
}
extern "C" __declspec(dllexport) void Fault(const char* value) {
    if (!std::strcmp(value, "burst")) burst = 18;
    else if (!std::strcmp(value, "mask")) offerMask = true;
    else if (!std::strcmp(value, "change-mask")) changeMask = true;
    else if (!std::strcmp(value, "check-mask")) {
        Check(queries[0] == 4 && queries[1] == 1, "only refresh changed eye");
        offerMask = false;
    }
    else fault = value;
}
extern "C" __declspec(dllexport) void Finish() { delete replacement; delete test; }
