#include "../../src/OpenXRD3D11Frame.h"
#include "OpenXRWarp.h"
#include <limits>

using namespace ugevr::openxr;
namespace {
auto color = reinterpret_cast<XrSwapchain>(uintptr_t{3});
auto depth = reinterpret_cast<XrSwapchain>(uintptr_t{4});
auto motion = reinterpret_cast<XrSwapchain>(uintptr_t{5});
auto warpDepth = reinterpret_cast<XrSwapchain>(uintptr_t{6});
Texture *colorImage, *depthImage, *motionImage, *warpDepthImage;
bool projected, expectDepth = true;
int released;

struct Source final : StereoSource {
    Eyes eyes;
    Eyes Render(const Frame&, const std::array<XrView, 2>&) noexcept override { return eyes; }
};

Dispatch Api() {
    return {
        [](XrSwapchain c, uint32_t n, uint32_t* count, XrSwapchainImageBaseHeader* out) {
            *count = 1;
            if (n) reinterpret_cast<XrSwapchainImageD3D11KHR*>(out)->texture =
                c == color ? colorImage : c == depth ? depthImage : c == motion ? motionImage : warpDepthImage;
            return XR_SUCCESS;
        },
        [](XrSession, const XrFrameWaitInfo*, XrFrameState* s) {
            s->predictedDisplayTime = 77;
            s->shouldRender = XR_TRUE;
            return XR_SUCCESS;
        },
        [](XrSession, const XrFrameBeginInfo*) { return XR_SUCCESS; },
        [](XrSession, const XrViewLocateInfo*, XrViewState* s, uint32_t, uint32_t* count, XrView*) {
            s->viewStateFlags = XR_VIEW_STATE_ORIENTATION_VALID_BIT | XR_VIEW_STATE_POSITION_VALID_BIT;
            *count = 2;
            return XR_SUCCESS;
        },
        [](XrSwapchain c, const XrSwapchainImageAcquireInfo*, uint32_t* index) {
            Check(c == color || c == depth, "missing motion acquired auxiliary image");
            *index = 0;
            return XR_SUCCESS;
        },
        [](XrSwapchain, const XrSwapchainImageWaitInfo*) { return XR_SUCCESS; },
        [](XrSwapchain, const XrSwapchainImageReleaseInfo*) { ++released; return XR_SUCCESS; },
        [](XrSession, const XrFrameEndInfo* info) {
            projected = info->layerCount == 1;
            if (projected) {
                auto* layer = reinterpret_cast<const XrCompositionLayerProjection*>(info->layers[0]);
                for (uint32_t i = 0; i < 2; ++i) {
                    auto* z = static_cast<const XrCompositionLayerDepthInfoKHR*>(layer->views[i].next);
                    if (!expectDepth) { Check(!z, "unverified depth chained"); continue; }
                    Check(z && !z->next && z->type == XR_TYPE_COMPOSITION_LAYER_DEPTH_INFO_KHR && z->nearZ == 50 &&
                          z->farZ == .1f && z->subImage.swapchain == depth && z->subImage.imageArrayIndex == i &&
                          z->subImage.imageRect.extent.width == 13 && z->subImage.imageRect.extent.height == 7,
                          "matched projection");
                }
            }
            return XR_SUCCESS;
        }
    };
}

ComPtr<Texture> Depth(Warp& gpu, DXGI_FORMAT format, UINT slices, bool clear, bool invalid = false) {
    auto desc = Color(slices, format);
    desc.BindFlags = D3D11_BIND_DEPTH_STENCIL;
    uint32_t values[91]{};
    if (!clear) {
        if (format == DXGI_FORMAT_R32_TYPELESS) {
            float sample = invalid ? std::numeric_limits<float>::quiet_NaN() : .5f;
            std::memcpy(values + 17, &sample, sizeof(sample));
        } else values[17] = 0x800000;
    }
    D3D11_SUBRESOURCE_DATA data{values, 52, 0};
    ComPtr<Texture> texture;
    Check(SUCCEEDED(gpu.device->CreateTexture2D(&desc, slices == 1 ? &data : nullptr, &texture)), "depth texture");
    return texture;
}
}

int main() {
    Warp gpu;
    auto target = gpu.Make(Color(2), 0);
    auto z = Depth(gpu, DXGI_FORMAT_R24G8_TYPELESS, 2, true);
    colorImage = target.Get();
    depthImage = z.Get();
    auto left = gpu.Make(Color(1), 1), right = gpu.Make(Color(1), 2);
    RunningStereo binding{reinterpret_cast<XrSession>(uintptr_t{1}), reinterpret_cast<XrSpace>(uintptr_t{2}),
        color, gpu.device.Get(), XR_ENVIRONMENT_BLEND_MODE_OPAQUE, DXGI_FORMAT_R8G8B8A8_UNORM,
        SceneColor::Exact, depth, 13, 7};
    auto mvDesc = Color(2, DXGI_FORMAT_R16G16B16A16_FLOAT);
    mvDesc.BindFlags |= D3D11_BIND_SHADER_RESOURCE;
    auto zDesc = Color(2, DXGI_FORMAT_R32_TYPELESS);
    zDesc.BindFlags = D3D11_BIND_DEPTH_STENCIL | D3D11_BIND_SHADER_RESOURCE;
    ComPtr<Texture> mv, warpZ;
    Check(SUCCEEDED(gpu.device->CreateTexture2D(&mvDesc, nullptr, &mv)) &&
        SUCCEEDED(gpu.device->CreateTexture2D(&zDesc, nullptr, &warpZ)), "warp images");
    motionImage = mv.Get();
    warpDepthImage = warpZ.Get();
    auto optional = binding;
    optional.motion = motion;
    optional.warpDepth = warpDepth;
    optional.warpExtent = {13, 7};
    optional.warpFormat = DXGI_FORMAT_D32_FLOAT;
    for (auto format : {DXGI_FORMAT_R24G8_TYPELESS, DXGI_FORMAT_R32_TYPELESS}) {
        for (int test = 0; test < (format == DXGI_FORMAT_R32_TYPELESS ? 4 : 3); ++test) {
            auto a = Depth(gpu, format, 1, false);
            auto b = Depth(gpu, format, 1, test == 1, test == 3);
            Source source;
            source.eyes = {left.Get(), right.Get(), EyeEncoding::Typed,
                {a.Get(), b.Get(), .1f, test == 2 ? std::numeric_limits<float>::infinity() : 50.f, 1, true}};
            D3D11Frame frame(Api(), binding, 1);
            Check(frame.Initialize() == XR_SUCCESS, "initialize");
            released = 0;
            projected = test != 0;
            auto result = frame.Run(1, 1, source);
            Check(projected == (test == 0) && released == 2, "balanced depth and color");
            Check(result.protocol.outcome == (test ? Outcome::WriteFailed : Outcome::Submitted), "depth outcome");
            if (test == 1 || test == 3) Check(result.transfer == TransferResult::DepthUnverified, "resolve diagnostic");

            D3D11Frame warpFrame(Api(), optional, 1);
            Check(warpFrame.Initialize() == XR_SUCCESS && warpFrame.WarpEnabled(), "optional warp session");
            released = 0;
            projected = false;
            expectDepth = test == 0;
            source.eyes.warp.continuity = 2;
            auto fallback = warpFrame.Run(1, 1, source);
            Check(projected && released == 2 && fallback.protocol.outcome == Outcome::Submitted &&
                !fallback.protocol.teardownRequired && !warpFrame.WarpSubmitted(), "missing motion preserves stereo");
            expectDepth = true;
        }
    }
    std::puts("D3D11 SRP matched D24/D32, color-only, nonfinite clips and NaN refusal passed.");
}
