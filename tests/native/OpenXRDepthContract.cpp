#include "OpenXRScriptedStereo.h"
#include <cmath>
#include <d3dcompiler.h>

namespace {
auto depth = reinterpret_cast<XrSwapchain>(uintptr_t{5});
struct Fixture {
    Warp warp;
    ComPtr<Texture> colors[2], buffers[2], colorImage, depthImages[2];
    bool useDepth = false, reverse = true, reclip = false, cutoff = false;
    float expectedScale = 1;
    struct Sample { double raw, meters; } samples[2][7][13]{};
    int waits = 0;
    std::string mode;
    ULONG colorRefs = 0, depthRefs = 0;
};
Fixture* test;

ComPtr<Texture> MakeDepth(unsigned slices, unsigned width = 13) {
    DXGI_FORMAT storage = DXGI_FORMAT_R24G8_TYPELESS;
    if (slices == 1) {
        if (test->mode == "float") storage = DXGI_FORMAT_R32_TYPELESS;
        if (test->mode == "float-typed") storage = DXGI_FORMAT_D32_FLOAT;
        if (test->mode == "float-stencil") storage = DXGI_FORMAT_R32G8X24_TYPELESS;
        if (test->mode == "float-stencil-typed") storage = DXGI_FORMAT_D32_FLOAT_S8X24_UINT;
    }
    auto desc = Color(slices, storage);
    desc.Width = width;
    desc.BindFlags = D3D11_BIND_DEPTH_STENCIL;
    ComPtr<Texture> texture;
    Check(SUCCEEDED(test->warp.device->CreateTexture2D(&desc, nullptr, &texture)), "depth allocation");
    return texture;
}

XrResult Offered(const char* layer, uint32_t capacity, uint32_t* count, XrExtensionProperties* out) {
    auto result = Extensions(layer, capacity, count, out);
    if (capacity && test->mode != "unavailable") {
        strcpy_s(out[0].extensionName, XR_KHR_COMPOSITION_LAYER_DEPTH_EXTENSION_NAME);
        out[0].extensionVersion = 1;
    }
    return result;
}
XrResult CreateWithDepth(const XrInstanceCreateInfo* info, XrInstance* out) {
    if (test->mode == "default" || test->mode == "unavailable") return Create(info, out);
    Check(info->enabledExtensionCount == 2 && !strcmp(info->enabledExtensionNames[0], graphicsExtension) &&
          !strcmp(info->enabledExtensionNames[1], XR_KHR_COMPOSITION_LAYER_DEPTH_EXTENSION_NAME), "depth negotiation");
    trace += 'C';
    *out = instance;
    return XR_SUCCESS;
}
XrResult CreateSwap(XrSession s, const XrSwapchainCreateInfo* info, XrSwapchain* out) {
    if (info->format == expectedFormat) return CreateColor(s, info, out);
    Check(test->useDepth && info->format == DXGI_FORMAT_D24_UNORM_S8_UINT &&
          info->width == 13 && info->height == 7 && info->arraySize == 2 && info->sampleCount == 1 &&
          info->faceCount == 1 && info->mipCount == 1 && info->usageFlags ==
          (XR_SWAPCHAIN_USAGE_DEPTH_STENCIL_ATTACHMENT_BIT | XR_SWAPCHAIN_USAGE_TRANSFER_DST_BIT), "depth swapchain");
    trace += 'D';
    if (test->mode == "create") return XR_ERROR_RUNTIME_FAILURE;
    *out = depth;
    return XR_SUCCESS;
}
XrResult Enumerate(XrSwapchain chain, uint32_t n, uint32_t* count, XrSwapchainImageBaseHeader* out) {
    if (chain == color) return Images(chain, n, count, out);
    Check(chain == depth, "depth enumerate");
    *count = 2;
    if (n) {
        Check(n == 2, "depth image count");
        for (int i = 0; i < 2; ++i)
            reinterpret_cast<XrSwapchainImageD3D11KHR*>(out)[i].texture = test->depthImages[i].Get();
    }
    return XR_SUCCESS;
}
XrResult AcquirePair(XrSwapchain chain, const XrSwapchainImageAcquireInfo* info, uint32_t* index) {
    if (chain == color) return Acquire(chain, info, index);
    Check(chain == depth, "depth acquire");
    trace += 'a';
    *index = test->mode == "invalid-index" ? 2 : 1;
    if (test->mode == "acquire") return XR_ERROR_RUNTIME_FAILURE;
    return XR_SUCCESS;
}
XrResult WaitPair(XrSwapchain chain, const XrSwapchainImageWaitInfo* info) {
    if (chain == color) return WaitImage(chain, info);
    Check(chain == depth && info->timeout == 1000000, "bounded depth wait");
    trace += 'd';
    ++test->waits;
    if (test->mode == "timeout" && test->waits == 1) return XR_TIMEOUT_EXPIRED;
    if (test->mode == "exhausted") return XR_TIMEOUT_EXPIRED;
    if (test->mode == "loss") return XR_ERROR_SESSION_LOST;
    if (test->mode == "pending") return XR_SESSION_LOSS_PENDING;
    return XR_SUCCESS;
}

// The scripted loader knows the target distances in meters from its own
// timeline. Never derive the reference from the submitted layer or camera.
bool MovedPlane() { return test->reclip && predicted > timeBase + 1; }
float NearMeters() { return MovedPlane() || (test->cutoff && predicted == timeBase + 1) ? .5f : .25f; }
float FarMeters() { return MovedPlane() ? 8.f : 12.f; }

void CheckPixels(Texture* texture, unsigned eye, bool isDepth) {
    auto& warp = test->warp;
    D3D11_TEXTURE2D_DESC desc{};
    texture->GetDesc(&desc);
    desc.BindFlags = 0;
    desc.ArraySize = 1;
    desc.Usage = D3D11_USAGE_STAGING;
    desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    ComPtr<Texture> staging;
    Check(SUCCEEDED(warp.device->CreateTexture2D(&desc, nullptr, &staging)), "staging");
    warp.context->CopySubresourceRegion(staging.Get(), 0, 0, 0, 0, texture, eye, nullptr);
    D3D11_MAPPED_SUBRESOURCE map{};
    Check(SUCCEEDED(warp.context->Map(staging.Get(), 0, D3D11_MAP_READ, 0, &map)), "readback");
    const auto& fov = views[eye].fov;
    unsigned visible = 0;
    for (unsigned y = 0; y < 7; ++y) {
        auto row = reinterpret_cast<const uint32_t*>(static_cast<BYTE*>(map.pData) + y * map.RowPitch);
        for (unsigned x = 0; x < 13; ++x) {
            // Independent ray/plane intersection from the loader's original asymmetric views.
            double u = (x + .5) / 13, v = (y + .5) / 7;
            double dx = (1 - u) * std::tan(fov.angleLeft) + u * std::tan(fov.angleRight);
            double dy = (1 - v) * std::tan(fov.angleUp) + v * std::tan(fov.angleDown);
            if (test->cutoff) {
                // Independent intersection in metres with z = .2625 - .25*x.
                const double z = (.2625 - .25 * views[eye].pose.position.x) / (1 + .25 * dx);
                const bool inside = z >= NearMeters();
                if (inside) ++visible;
                if (!isDepth) {
                    Check(row[x] == (inside ? 0xffffffffu : 0u), "near cutoff color silhouette");
                } else if (inside) {
                    test->samples[eye][y][x] = {(row[x] & 0xffffff) / 16777215.0, z};
                } else {
                    Check((row[x] & 0xffffff) == (test->reverse ? 0u : 0xffffffu), "clipped depth stays clear");
                }
                continue;
            }
            // The replacement owner sees a closer plane but the same physical
            // clip range. Old pixels must fail even if frame IDs repeat.
            const bool closer = MovedPlane() || test->mode == "recovered-forward" || test->mode == "recovered-reversed";
            double meters = ((closer ? 1.5 : 2) - views[eye].pose.position.x * .25) / (1 + dx * .25 + dy * .125);
            if (isDepth) {
                double raw = (row[x] & 0xffffff) / 16777215.0;
                test->samples[eye][y][x] = {raw, meters};
                double forward = test->reverse ? 1 - raw : raw;
                double distance = 1 / ((1 - forward) / NearMeters() + forward / FarMeters());
                Check(std::abs(distance - meters) < .0001, "depth eye, geometry, orientation and scale");
            } else {
                Check(row[x] == (0xff000000u | (eye << 20) | (y << 12) | (x << 8) |
                    static_cast<uint32_t>(std::round(meters * 32))), "matching color geometry and eye");
            }
        }
    }
    warp.context->Unmap(staging.Get(), 0);
    if (test->cutoff)
        Check(NearMeters() == .5f ? visible == 0 : visible > 0 && visible < 13 * 7,
            "geometry hidden at baseline and straddling adjusted plane");
}

XrResult ReleasePair(XrSwapchain chain, const XrSwapchainImageReleaseInfo* info) {
    Check(chain == color || chain == depth, "release identity");
    if (test->expectedScale != 1 || test->cutoff || test->reclip || test->mode == "forward" || test->mode == "reverse" || test->mode.find("float") == 0 || !test->useDepth) {
        if (test->mode.find("float") == 0) {
            UINT count = 1;
            D3D11_VIEWPORT vp{};
            test->warp.context->RSGetViewports(&count, &vp);
            Check(count == 1 && vp.Width == 6 && vp.Height == 3, "Unity viewport restored");
        }
        for (unsigned eye = 0; eye < 2; ++eye)
            CheckPixels(chain == depth ? test->depthImages[1].Get() : image, eye, chain == depth);
    }
    if (chain == color) return Release(chain, info);
    trace += 'r';
    return test->mode == "release" ? XR_ERROR_RUNTIME_FAILURE : XR_SUCCESS;
}
XrResult EndPair(XrSession s, const XrFrameEndInfo* info) {
    if (info->layerCount) {
        Check(trace.back() == 'R', "color released before projection");
        const auto* layer = reinterpret_cast<const XrCompositionLayerProjection*>(info->layers[0]);
        for (uint32_t eye = 0; eye < 2; ++eye) {
            const auto& view = layer->views[eye];
            const auto& sub = view.subImage;
            Check(sub.swapchain == color && sub.imageArrayIndex == eye && sub.imageRect.extent.width == 13 &&
                sub.imageRect.extent.height == 7 && !sub.imageRect.offset.x && !sub.imageRect.offset.y, "color subimage");
            if (!test->useDepth) { Check(!view.next, "color-only projection"); continue; }
            auto z = static_cast<const XrCompositionLayerDepthInfoKHR*>(view.next);
            Check(z && z->type == XR_TYPE_COMPOSITION_LAYER_DEPTH_INFO_KHR && !z->next &&
                z->subImage.swapchain == depth && z->subImage.imageArrayIndex == eye &&
                !memcmp(&sub.imageRect, &z->subImage.imageRect, sizeof(XrRect2Di)) &&
                z->minDepth == 0 && z->maxDepth == 1 &&
                z->nearZ == test->expectedScale * (test->reverse ? FarMeters() : NearMeters()) &&
                z->farZ == test->expectedScale * (test->reverse ? NearMeters() : FarMeters()), "composition depth mapping");
            // Use the actual end-frame endpoints with pixels retained before release.
            // The raw raster and color checks above always use the unscaled scene.
            if (test->expectedScale != 1 || test->cutoff) {
                for (const auto& row : test->samples[eye]) for (const auto& sample : row) {
                    if (test->cutoff && !sample.meters) continue; // cleared pixel
                    double meters = 1 / ((1 - sample.raw) / z->nearZ + sample.raw / z->farZ);
                    Check(sample.meters > 0 && std::abs(meters - sample.meters * test->expectedScale) < .0002,
                        "submitted metric distance from D24 and composition endpoints");
                }
            }
        }
    }
    auto result = Project(s, info);
    return test->mode == "cascade" ? XR_ERROR_VALIDATION_FAILURE : result;
}
XrResult DestroySwap(XrSwapchain chain) {
    if (chain == color) {
        auto result = DestroyColor(chain);
        return test->mode == "cascade" || test->mode == "color-fault" ? XR_ERROR_VALIDATION_FAILURE : result;
    }
    Check(chain == depth, "depth destroy");
    trace += 'Z';
    if (test->mode == "cascade") return XR_ERROR_VALIDATION_FAILURE;
    return test->mode == "destroy" ? XR_ERROR_RUNTIME_FAILURE : XR_SUCCESS;
}
XrResult DestroyPairSession(XrSession s) {
    auto result = DestroySession(s);
    return test->mode == "cascade" || test->mode == "session-fault" ? XR_ERROR_VALIDATION_FAILURE : result;
}
}

extern "C" __declspec(dllexport) XrResult ScriptedGet(XrInstance i, const char* name, PFN_xrVoidFunction* out) {
    auto set = [&](auto fn) { memcpy(out, &fn, sizeof(fn)); };
    const std::string key(name);
    if (key == "xrEnumerateInstanceExtensionProperties") set(Offered);
    else if (key == "xrCreateInstance") set(CreateWithDepth);
    else if (key == "xrCreateSwapchain") set(CreateSwap);
    else if (key == "xrEnumerateSwapchainImages") set(Enumerate);
    else if (key == "xrAcquireSwapchainImage") set(AcquirePair);
    else if (key == "xrWaitSwapchainImage") set(WaitPair);
    else if (key == "xrReleaseSwapchainImage") set(ReleasePair);
    else if (key == "xrEndFrame") set(EndPair);
    else if (key == "xrDestroySwapchain") set(DestroySwap);
    else if (key == "xrDestroySession") set(DestroyPairSession);
    else return Resolve(i, name, out);
    return XR_SUCCESS;
}
extern "C" __declspec(dllexport) XrResult ScriptedDestroy(XrInstance i) { return Fallback(i); }

extern "C" __declspec(dllexport) void SetupDepth(const char* mode) {
    test = new Fixture;
    test->mode = mode;
    if (test->mode == "half-forward") test->expectedScale = .5f;
    if (test->mode == "double-reverse") test->expectedScale = 2;
    if (test->mode == "original-forward" || test->mode == "original-reversed" ||
        test->mode == "recovered-forward" || test->mode == "recovered-reversed") test->expectedScale = 1.25f;
    test->useDepth = test->mode != "default" && test->mode != "unavailable" && test->mode != "format";
    test->cutoff = test->mode == "cutoff-reversed" || test->mode == "cutoff-forward";
    test->reclip = test->mode == "reclip" || test->mode == "reclip-forward";
    test->reverse = test->mode != "forward" && test->mode != "float-typed" && test->mode != "reclip-forward" &&
        test->mode != "half-forward" && test->mode != "original-forward" && test->mode != "recovered-forward" &&
        test->mode != "cutoff-forward";
    offered = {expectedFormat};
    if (test->mode != "format") offered.push_back(DXGI_FORMAT_D24_UNORM_S8_UINT);
    test->colorImage = test->warp.Make(Color(2), 10);
    image = test->colorImage.Get();
    test->depthImages[0] = MakeDepth(2, test->mode == "bad-table" ? 12 : 13);
    test->depthImages[1] = MakeDepth(2);
    for (unsigned eye = 0; eye < 2; ++eye) {
        views[eye].pose = {{0, 0, 0, 1}, {eye ? .03f : -.03f, 0, 0}};
        test->colors[eye] = test->warp.Make(Color(1), 0);
        test->buffers[eye] = MakeDepth(1, eye && (test->mode == "wrong-size" || test->mode == "cascade") ? 12 : 13);
    }
    test->warp.context->Flush();
    test->colorRefs = References(test->colors[0].Get());
    test->depthRefs = References(test->buffers[0].Get());
    ComPtr<IDXGIDevice> dxgi;
    ComPtr<IDXGIAdapter> adapter;
    DXGI_ADAPTER_DESC desc{};
    Check(SUCCEEDED(test->warp.device.As(&dxgi)) && SUCCEEDED(dxgi->GetAdapter(&adapter)) &&
        SUCCEEDED(adapter->GetDesc(&desc)), "WARP LUID");
    luid = desc.AdapterLuid;
    predicted = timeBase;
}
extern "C" __declspec(dllexport) Texture* TextureFor(int index, Texture** z) {
    Check(index >= 0 && index <= 2, "eye allocation index");
    int eye = index == 2 ? 1 : 0;
    *z = test->buffers[eye].Get();
    return test->colors[eye].Get();
}
// Send an uncut quad through the D3D11 clipper. Both eyes see the same
// game-space plane at two units per metre. No pixel mask or depth upload.
extern "C" __declspec(dllexport) void DrawCutoff(int index, float eyeX, float l, float r,
    float b, float t, float n, float f, int reversed) {
    Check(test->cutoff && (index == 0 || index == 1), "cutoff target");
    auto& device = test->warp.device;
    auto& context = test->warp.context;
    constexpr char shader[] = R"(
        cbuffer Quad : register(b0) { float4 corners[4]; };
        float4 VS(uint i : SV_VertexID) : SV_Position { return corners[i]; }
        float4 PS() : SV_Target { return float4(1,1,1,1); }
    )";
    ComPtr<ID3DBlob> vs, ps;
    ComPtr<ID3D11VertexShader> vertex;
    ComPtr<ID3D11PixelShader> pixel;
    Check(SUCCEEDED(D3DCompile(shader, sizeof(shader)-1, nullptr, nullptr, nullptr, "VS", "vs_4_0", 0, 0, &vs, nullptr)) &&
        SUCCEEDED(D3DCompile(shader, sizeof(shader)-1, nullptr, nullptr, nullptr, "PS", "ps_4_0", 0, 0, &ps, nullptr)) &&
        SUCCEEDED(device->CreateVertexShader(vs->GetBufferPointer(), vs->GetBufferSize(), nullptr, &vertex)) &&
        SUCCEEDED(device->CreatePixelShader(ps->GetBufferPointer(), ps->GetBufferSize(), nullptr, &pixel)), "cutoff shaders");
    float corners[4][4]{};
    for (unsigned i = 0; i < 4; ++i) {
        const float x = (i & 1) ? 1.f : -2.f;
        const float y = (i & 2) ? -2.f : 2.f;
        const float z = .525f - .25f * x;
        corners[i][0] = (2 * n * (x - eyeX) - (r + l) * z) / (r - l);
        corners[i][1] = (2 * n * y - (t + b) * z) / (t - b);
        corners[i][2] = reversed ? n * (f - z) / (f - n) : f * (z - n) / (f - n);
        corners[i][3] = z;
    }
    D3D11_BUFFER_DESC desc{};
    desc.ByteWidth = sizeof(corners);
    desc.BindFlags = D3D11_BIND_CONSTANT_BUFFER;
    desc.Usage = D3D11_USAGE_IMMUTABLE;
    D3D11_SUBRESOURCE_DATA data{corners, 0, 0};
    ComPtr<ID3D11Buffer> quad;
    ComPtr<ID3D11RenderTargetView> target;
    ComPtr<ID3D11DepthStencilView> depthView;
    D3D11_DEPTH_STENCIL_VIEW_DESC view{};
    view.Format = DXGI_FORMAT_D24_UNORM_S8_UINT;
    view.ViewDimension = D3D11_DSV_DIMENSION_TEXTURE2D;
    D3D11_DEPTH_STENCIL_DESC rule{};
    rule.DepthEnable = TRUE;
    rule.DepthWriteMask = D3D11_DEPTH_WRITE_MASK_ALL;
    rule.DepthFunc = reversed ? D3D11_COMPARISON_GREATER : D3D11_COMPARISON_LESS;
    ComPtr<ID3D11DepthStencilState> state;
    Check(SUCCEEDED(device->CreateBuffer(&desc, &data, &quad)) &&
        SUCCEEDED(device->CreateRenderTargetView(test->colors[index].Get(), nullptr, &target)) &&
        SUCCEEDED(device->CreateDepthStencilView(test->buffers[index].Get(), &view, &depthView)) &&
        SUCCEEDED(device->CreateDepthStencilState(&rule, &state)), "cutoff attachments");
    D3D11_VIEWPORT viewport{0, 0, 13, 7, 0, 1};
    const float black[4]{};
    context->ClearRenderTargetView(target.Get(), black);
    context->ClearDepthStencilView(depthView.Get(), D3D11_CLEAR_DEPTH, reversed ? 0.f : 1.f, 0);
    context->OMSetRenderTargets(1, target.GetAddressOf(), depthView.Get());
    context->OMSetDepthStencilState(state.Get(), 0);
    context->RSSetViewports(1, &viewport);
    context->VSSetConstantBuffers(0, 1, quad.GetAddressOf());
    context->VSSetShader(vertex.Get(), nullptr, 0);
    context->PSSetShader(pixel.Get(), nullptr, 0);
    context->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLESTRIP);
    context->Draw(4, 0);
    context->ClearState(); // private fixture device
}
extern "C" __declspec(dllexport) void DrawEye(int index, const uint32_t* rgba, const uint32_t* raw) {
    auto& warp = test->warp;
    warp.context->UpdateSubresource(test->colors[index].Get(), 0, nullptr, rgba, 13 * 4, 0);
    D3D11_TEXTURE2D_DESC desc{};
    test->buffers[index]->GetDesc(&desc);
    D3D11_SUBRESOURCE_DATA data{raw, 13 * 4, 0};
    float pixels32[13 * 7 * 2]{};
    if (test->mode.find("float") == 0) {
        const UINT stride = test->mode.find("stencil") == std::string::npos ? 1 : 2;
        for (unsigned i = 0; i < 13 * 7; ++i)
            pixels32[i * stride] = raw[i] / 16777215.f;
        data = {pixels32, 13 * 4 * stride, 0};
        D3D11_VIEWPORT viewport{0, 0, 6, 3, 0, 1};
        warp.context->RSSetViewports(1, &viewport);
    }
    ComPtr<Texture> pixels;
    Check(SUCCEEDED(warp.device->CreateTexture2D(&desc, &data, &pixels)), "D24 chart");
    warp.context->CopyResource(test->buffers[index].Get(), pixels.Get());
}
extern "C" __declspec(dllexport) void VerifyDepth(const char* expected, unsigned retained) {
    if (trace != expected) std::fprintf(stderr, "Expected %s, observed %s\n", expected, trace.c_str());
    Check(trace == expected, "depth lifetime");
    trace.clear();
    test->warp.context->Flush();
    Check(References(test->colors[0].Get()) == test->colorRefs + retained, "color lifetime");
    Check(References(test->buffers[0].Get()) == test->depthRefs + retained, "depth lifetime");
}
extern "C" __declspec(dllexport) void FinishDepth() {
    delete test;
    test = nullptr;
}
