#include "../../src/OpenXRD3D11Handoff.h"
#include "OpenXRSessionFixture.h"
#include <limits>

namespace negotiation {
constexpr auto graphicsExtension = XR_KHR_D3D11_ENABLE_EXTENSION_NAME;
#include "OpenXRScriptedNegotiation.h"
}

namespace {
SessionDispatch dispatch;
constexpr auto rgba = DXGI_FORMAT_R8G8B8A8_UNORM;
auto motion = reinterpret_cast<XrSwapchain>(uintptr_t{5});
auto depthChain = reinterpret_cast<XrSwapchain>(uintptr_t{6});
auto khr = reinterpret_cast<XrSwapchain>(uintptr_t{7});
bool advertised = true, refuse = false, useKhr = false, failDepth = false;
bool expected = false, reversed = true, badIndex = false;
bool expectDepth = false;
uint32_t width = 6;
XrTime timeNs = 1;
unsigned created, destroyed, acquired, released, attached;
ComPtr<Texture> output[4];
unsigned state[4]{};

unsigned Index(XrSwapchain handle) {
    if (handle == color) return 0;
    if (handle == motion) return 1;
    if (handle == depthChain) return 2;
    Check(handle == khr, "unknown swapchain");
    return 3;
}

ComPtr<Texture> Make(D3D11_TEXTURE2D_DESC desc) {
    ComPtr<Texture> result;
    Check(SUCCEEDED(device->CreateTexture2D(&desc, nullptr, &result)), "create texture");
    return result;
}

XrResult Extensions(const char*, uint32_t n, uint32_t* count, XrExtensionProperties* out) {
    *count = 1 + unsigned(advertised) + unsigned(useKhr);
    if (n) {
        strcpy_s(out[0].extensionName, negotiation::graphicsExtension);
        if (advertised) strcpy_s(out[1].extensionName, XR_FB_SPACE_WARP_EXTENSION_NAME);
        if (useKhr) strcpy_s(out[*count - 1].extensionName, XR_KHR_COMPOSITION_LAYER_DEPTH_EXTENSION_NAME);
    }
    return XR_SUCCESS;
}

XrResult Open(const XrInstanceCreateInfo* info, XrInstance* out) {
    const bool warp = info->enabledExtensionCount > 1 + unsigned(useKhr);
    Check(!warp || (advertised && !strcmp(info->enabledExtensionNames[info->enabledExtensionCount - 1],
        XR_FB_SPACE_WARP_EXTENSION_NAME)), "only request advertised warp");
    if (refuse && warp) return XR_ERROR_EXTENSION_NOT_PRESENT;
    Check(warp == (advertised && !refuse), "warp negotiation");
    *out = instance;
    return XR_SUCCESS;
}

XrResult Properties(XrInstance, XrSystemId, XrSystemProperties* info) {
    auto* warp = static_cast<XrSystemSpaceWarpPropertiesFB*>(info->next);
    Check(advertised && !refuse && warp && warp->type == XR_TYPE_SYSTEM_SPACE_WARP_PROPERTIES_FB, "query properties");
    warp->recommendedMotionVectorImageRectWidth = width;
    warp->recommendedMotionVectorImageRectHeight = 4;
    return XR_SUCCESS;
}

XrResult Resolve(XrInstance, const char* name, PFN_xrVoidFunction* out) {
#define BIND(symbol, fn) if (!strcmp(name, #symbol)) { *out = detail::Function<PFN_xrVoidFunction>(fn); return XR_SUCCESS; }
    BIND(xrEnumerateInstanceExtensionProperties, &Extensions)
    BIND(xrCreateInstance, &Open)
    BIND(xrDestroyInstance, &negotiation::DestroyInstance)
    BIND(xrGetSystem, &negotiation::System)
    BIND(xrGetSystemProperties, &Properties)
    BIND(xrEnumerateViewConfigurations, &negotiation::Configs)
    BIND(xrEnumerateViewConfigurationViews, &negotiation::Views)
    BIND(xrEnumerateEnvironmentBlendModes, &negotiation::Modes)
    BIND(xrGetD3D11GraphicsRequirementsKHR, dispatch.requirements)
    BIND(xrCreateSession, dispatch.create)
    BIND(xrCreateReferenceSpace, dispatch.createSpace)
    BIND(xrEnumerateSwapchainFormats, dispatch.formats)
    BIND(xrCreateSwapchain, dispatch.createColor)
    BIND(xrPollEvent, dispatch.poll)
    BIND(xrBeginSession, dispatch.begin)
    BIND(xrEndSession, dispatch.end)
    BIND(xrDestroySwapchain, dispatch.destroyColor)
    BIND(xrDestroySpace, dispatch.destroySpace)
    BIND(xrDestroySession, dispatch.destroy)
    BIND(xrEnumerateSwapchainImages, dispatch.frames.enumerate)
    BIND(xrWaitFrame, dispatch.frames.wait)
    BIND(xrBeginFrame, dispatch.frames.begin)
    BIND(xrLocateViews, dispatch.frames.locate)
    BIND(xrAcquireSwapchainImage, dispatch.frames.acquire)
    BIND(xrWaitSwapchainImage, dispatch.frames.waitImage)
    BIND(xrReleaseSwapchainImage, dispatch.frames.release)
    BIND(xrEndFrame, dispatch.frames.end)
#undef BIND
    return XR_ERROR_FUNCTION_UNSUPPORTED;
}

void Setup() {
    dispatch = Api();
    dispatch.formats = [](XrSession, uint32_t n, uint32_t* count, int64_t* formats) {
        *count = 4;
        if (n) {
            formats[0] = rgba;
            formats[1] = DXGI_FORMAT_D32_FLOAT;
            formats[2] = DXGI_FORMAT_R16G16B16A16_FLOAT;
            formats[3] = DXGI_FORMAT_D24_UNORM_S8_UINT;
        }
        return XR_SUCCESS;
    };
    dispatch.createColor = [](XrSession, const XrSwapchainCreateInfo* info, XrSwapchain* out) {
        auto fmt = static_cast<DXGI_FORMAT>(info->format);
        if (fmt == DXGI_FORMAT_D32_FLOAT && failDepth) return XR_ERROR_SWAPCHAIN_FORMAT_UNSUPPORTED;
        *out = fmt == rgba ? color : fmt == DXGI_FORMAT_D32_FLOAT ? depthChain :
            fmt == DXGI_FORMAT_D24_UNORM_S8_UINT ? khr : motion;
        unsigned i = Index(*out);
        Check(!output[i] && info->arraySize == 2 && info->sampleCount == 1, "unique array");
        auto d = Color(2, fmt);
        if (i >= 2) d.BindFlags = D3D11_BIND_DEPTH_STENCIL;
        if (i == 1 || i == 2) {
            Check(info->width == width && info->height == 4 &&
                (info->usageFlags & XR_SWAPCHAIN_USAGE_SAMPLED_BIT), "recommended sampled images");
            d.Width = width;
            d.Height = 4;
            d.BindFlags |= D3D11_BIND_SHADER_RESOURCE;
            d.Format = i == 1 ? DXGI_FORMAT_R16G16B16A16_TYPELESS : DXGI_FORMAT_R32_TYPELESS;
        }
        output[i] = Make(d);
        ++created;
        return XR_SUCCESS;
    };
    dispatch.destroyColor = [](XrSwapchain c) {
        auto i = Index(c);
        Check(!state[i] && output[i] && References(output[i].Get()) == 1, "no retained swapchain image");
        output[i].Reset();
        ++destroyed;
        return XR_SUCCESS;
    };
    auto& f = dispatch.frames;
    f.enumerate = [](XrSwapchain c, uint32_t n, uint32_t* count, XrSwapchainImageBaseHeader* images) {
        *count = 1;
        if (n) reinterpret_cast<XrSwapchainImageD3D11KHR*>(images)->texture = output[Index(c)].Get();
        return XR_SUCCESS;
    };
    f.wait = [](XrSession, const XrFrameWaitInfo*, XrFrameState* s) {
        s->predictedDisplayTime = timeNs += 11'000'000;
        s->shouldRender = XR_TRUE;
        return XR_SUCCESS;
    };
    f.locate = [](XrSession, const XrViewLocateInfo*, XrViewState* s, uint32_t, uint32_t* count, XrView* views) {
        *count = 2;
        s->viewStateFlags = XR_VIEW_STATE_POSITION_VALID_BIT | XR_VIEW_STATE_ORIENTATION_VALID_BIT |
            XR_VIEW_STATE_POSITION_TRACKED_BIT | XR_VIEW_STATE_ORIENTATION_TRACKED_BIT;
        views[0].pose.orientation.w = views[1].pose.orientation.w = 1;
        return XR_SUCCESS;
    };
    f.acquire = [](XrSwapchain c, const XrSwapchainImageAcquireInfo*, uint32_t* index) {
        auto& step = state[Index(c)];
        Check(!step, "double acquire");
        step = 1;
        *index = badIndex && c == depthChain ? 1 : 0;
        ++acquired;
        return XR_SUCCESS;
    };
    f.waitImage = [](XrSwapchain c, const XrSwapchainImageWaitInfo*) {
        auto& step = state[Index(c)];
        Check(step == 1, "wait before acquire");
        step = 2;
        return XR_SUCCESS;
    };
    f.release = [](XrSwapchain c, const XrSwapchainImageReleaseInfo*) {
        auto& step = state[Index(c)];
        Check(step == 2, "release before wait");
        step = 0;
        ++released;
        return XR_SUCCESS;
    };
    f.end = [](XrSession, const XrFrameEndInfo* info) {
        Check(acquired == released && info->layerCount == 1, "released stereo pair");
        auto layer = reinterpret_cast<const XrCompositionLayerProjection*>(info->layers[0]);
        for (unsigned i = 0; i < 2; ++i) {
            auto next = layer->views[i].next;
            if (expectDepth) {
                auto d = static_cast<const XrCompositionLayerDepthInfoKHR*>(next);
                Check(d && d->type == XR_TYPE_COMPOSITION_LAYER_DEPTH_INFO_KHR && d->subImage.swapchain == khr,
                      "independent KHR depth");
                next = d->next;
            }
            Check(bool(next) == expected, "warp eligibility");
            if (!next) continue;
            auto w = static_cast<const XrCompositionLayerSpaceWarpInfoFB*>(next);
            Check(w->type == XR_TYPE_COMPOSITION_LAYER_SPACE_WARP_INFO_FB && !w->next && !w->layerFlags, "warp node");
            Check(w->motionVectorSubImage.swapchain == motion && w->depthSubImage.swapchain == depthChain, "handles");
            for (auto sub : {w->motionVectorSubImage, w->depthSubImage})
                Check(sub.imageArrayIndex == i && sub.imageRect.extent.width == int(width) &&
                    sub.imageRect.extent.height == 4 && !sub.imageRect.offset.x && !sub.imageRect.offset.y, "rect");
            Check(w->minDepth == 0 && w->maxDepth == 1 && w->nearZ == (reversed ? 20.f : .1f) &&
                w->farZ == (reversed ? .1f : 20.f), "depth convention");
            Check(w->appSpaceDeltaPose.orientation.w == 1 && w->appSpaceDeltaPose.position.z == -.1f, "app delta");
            ++attached;
        }
        return XR_SUCCESS;
    };
}

template<class Pixel>
Pixel Read(Warp& gpu, unsigned index, unsigned slice) {
    D3D11_TEXTURE2D_DESC d{};
    output[index]->GetDesc(&d);
    d.Usage = D3D11_USAGE_STAGING;
    d.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    d.BindFlags = 0;
    d.ArraySize = 1;
    auto staging = Make(d);
    gpu.context->CopySubresourceRegion(staging.Get(), 0, 0, 0, 0, output[index].Get(), slice, nullptr);
    D3D11_MAPPED_SUBRESOURCE map{};
    Check(SUCCEEDED(gpu.context->Map(staging.Get(), 0, D3D11_MAP_READ, 0, &map)), "readback");
    auto pixel = reinterpret_cast<Pixel*>(static_cast<BYTE*>(map.pData) + 2 * map.RowPitch)[2];
    gpu.context->Unmap(staging.Get(), 0);
    return pixel;
}

unsigned finishes;
HRESULT FailSecondEye(ID3D11DeviceContext* context, ID3D11CommandList** list) {
    if (++finishes == 2) return E_FAIL;
    return context->FinishCommandList(FALSE, list);
}

void ConversionFailure(Warp& gpu, Texture* mv, Eyes eyes) {
    struct Producer final : StereoSource {
        Eyes pair{};
        Eyes Render(const Frame&, const std::array<XrView, 2>&) noexcept override { return pair; }
    } source;
    source.pair = eyes;
    RunningStereo binding{session, space, color, device, XR_ENVIRONMENT_BLEND_MODE_OPAQUE};
    binding.width = 13;
    binding.height = 7;
    binding.motion = motion;
    binding.warpDepth = depthChain;
    binding.warpFormat = DXGI_FORMAT_D32_FLOAT;
    binding.warpExtent = {int(width), 4};
    D3D11Frame frame(dispatch.frames, binding, 1, FailSecondEye);
    Check(frame.Initialize() == XR_SUCCESS, "conversion fixture");
    ComPtr<ID3D11RenderTargetView> view;
    Check(SUCCEEDED(device->CreateRenderTargetView(mv, nullptr, &view)), "motion view");
    expected = false;
    for (unsigned n = 1; n <= 3; ++n) {
        std::array<XrView, 2> views{};
        auto id = frame.Predict(1, n, views).frame;
        gpu.context->OMSetRenderTargets(1, view.GetAddressOf(), nullptr);
        frame.CaptureMotion(id, 0);
        frame.CaptureMotion(id, 1);
        gpu.context->OMSetRenderTargets(0, nullptr, nullptr);
        Check(frame.Finish(id, &source).protocol.outcome == Outcome::Submitted, "conversion failure kept color");
    }
    Check(finishes == 2, "second-eye failure invalidated history");
    frame.Stop();
}

void Srp(Warp& gpu, D3D11Handoff& host, uint64_t generation, uint64_t& number, Texture* left, Texture* right) {
    auto desc = Color(1, DXGI_FORMAT_D32_FLOAT);
    desc.BindFlags = D3D11_BIND_DEPTH_STENCIL;
    ComPtr<Texture> depth[2];
    ComPtr<ID3D11DepthStencilView> dsv[2];
    for (unsigned i = 0; i < 2; ++i) {
        float samples[91]{};
        samples[17] = i ? .25f : .5f;
        D3D11_SUBRESOURCE_DATA data{samples, 52, 0};
        Check(SUCCEEDED(device->CreateTexture2D(&desc, &data, &depth[i])) &&
            SUCCEEDED(device->CreateDepthStencilView(depth[i].Get(), nullptr, &dsv[i])), "resolved SRP eye");
    }
    auto vectors = Make(Color(1, DXGI_FORMAT_R32G32_FLOAT));
    auto half = Make(Color(1, DXGI_FORMAT_R16G16_FLOAT));
    auto ms = Color(1, DXGI_FORMAT_R32G32_FLOAT);
    ms.SampleDesc.Count = 4;
    auto multi = Make(ms);
    auto reduced = Color(1, DXGI_FORMAT_R32G32_FLOAT);
    --reduced.Height;
    auto narrow = Make(reduced);
    enum Case { Good, Missing, Swapped, Duplicate, Late, Cut, Paused, Teleport, WrongFormat, Mixed,
        Multisampled, Small, InvalidClip, Unresolved };
    auto submit = [&](Case test, bool attach = false) {
        expected = attach;
        expectDepth = useKhr && test != InvalidClip && test != Unresolved;
        Prediction p{};
        (void)host.Predict(generation, ++number);
        Check(host.Take(p), "SRP prediction");
        if (test == Unresolved) gpu.context->ClearDepthStencilView(dsv[1].Get(), D3D11_CLEAR_DEPTH, 1, 0);
        for (unsigned i = 0; i < 2; ++i) {
            if (i && test == Missing) continue;
            Texture* input = vectors.Get();
            if (i && test == WrongFormat) input = left;
            if (i && test == Mixed) input = half.Get();
            if (i && test == Multisampled) input = multi.Get();
            if (i && test == Small) input = narrow.Get();
            ComPtr<ID3D11RenderTargetView> view;
            Check(SUCCEEDED(device->CreateRenderTargetView(input, nullptr, &view)), "SRP motion RTV");
            const float uv[] = {i ? -.125f : .125f, .0625f, 0, 0};
            gpu.context->ClearRenderTargetView(view.Get(), uv);
            auto* z = input == multi.Get() || input == narrow.Get() ? nullptr : dsv[test == Swapped ? 1-i : i].Get();
            gpu.context->OMSetRenderTargets(1, view.GetAddressOf(), z);
            host.CaptureMotion(i && test == Late ? number - 1 : number, i);
            if (i && test == Duplicate) host.CaptureMotion(number, i);
            gpu.context->OMSetRenderTargets(0, nullptr, nullptr);
        }
        const float farClip = test == InvalidClip ? std::numeric_limits<float>::infinity() : 20.f;
        Eyes pair{left, right, EyeEncoding::Typed, {depth[0].Get(), depth[1].Get(), .1f, farClip, unsigned(reversed), true},
            {{{0, 0, 0, 1}, {0, 0, test == Teleport ? 2.f : -.1f}}, test == Paused ? 0u : test == Cut ? 1u : 2u}};
        auto before = acquired;
        Check(host.Complete(host.Queue(p.frame, pair)) && host.Last().protocol.outcome == Outcome::Submitted &&
            !host.Last().protocol.teardownRequired && acquired == released &&
            acquired - before == 1u + unsigned(useKhr) + (attach ? 2u : 0u), "SRP fallback and image balance");
        const auto* sessionStatus = host.Instance().Session();
        Check(sessionStatus && sessionStatus->lastWarpGeneration == generation &&
            sessionStatus->lastWarpFrame == number, "SRP per-frame warp generation/frame tracked");
        const WarpOutcome expectedOutcome = test == Paused ? WarpOutcome::None :
            test == Cut ? WarpOutcome::Seeded :
            attach ? WarpOutcome::Submitted : WarpOutcome::Rejected;
        Check(sessionStatus->lastWarpOutcome == expectedOutcome, "SRP per-frame warp outcome tracks rejection");
    };
    submit(Good);
    submit(Good, true);
    for (auto fault : {Missing, Swapped, Duplicate, Late, WrongFormat, Mixed, Multisampled, Small, Paused, InvalidClip}) {
        submit(fault);
        submit(Good); // A failed eye must invalidate both previous depth histories.
    }
    submit(Cut);
    submit(Teleport);
    submit(Good, true);
    submit(Unresolved);
    expectDepth = useKhr;
}

void Exercise(Warp& gpu, uint64_t& generation) {
    expectDepth = useKhr;
    D3D11Handoff host(generation, useKhr, true);
    Check(host.Open(Resolve, negotiation::DestroyInstance) && host.CreateSession(device, rgba), "startup");
    Queue(XrEventDataSessionStateChanged{XR_TYPE_EVENT_DATA_SESSION_STATE_CHANGED, nullptr, session, XR_SESSION_STATE_READY});
    Check(host.Poll(), "ready");
    const bool enabled = advertised && !refuse && width && !failDepth;
    Check(host.Instance().Session()->warpEnabled == enabled, "optional availability");
    if (!enabled) {
        expected = false;
        Prediction p{};
        (void)host.Predict(generation, 1);
        Check(host.Take(p), "color-only prediction");
        auto l = gpu.Make(Color(1), 3), r = gpu.Make(Color(1), 4);
        Check(host.Complete(host.Queue(p.frame, {l.Get(), r.Get()})) &&
            host.Last().protocol.outcome == Outcome::Submitted, "color-only fallback");
    } else {
        auto l = gpu.Make(Color(1), 1), r = gpu.Make(Color(1), 2);
        auto depth = Color(1, DXGI_FORMAT_D32_FLOAT);
        depth.BindFlags = D3D11_BIND_DEPTH_STENCIL;
        auto dl = Make(depth), dr = Make(depth);
        auto mv = Make(Color(1, DXGI_FORMAT_R16G16_FLOAT));
        auto narrowDesc = Color(1, DXGI_FORMAT_R16G16_FLOAT);
        narrowDesc.Width--;
        auto wrongSize = Make(narrowDesc);
        uint64_t number = 0;
        auto submit = [&](bool attach, unsigned continuity = 2, Texture* overrideRight = nullptr,
                          bool missing = false, float jump = -.1f) {
            expected = attach;
            Prediction p{};
            (void)host.Predict(generation, ++number);
            Check(host.Take(p), "prediction");
            for (unsigned eye = 0; eye < 2; ++eye) {
                ComPtr<ID3D11DepthStencilView> dsv;
                Check(SUCCEEDED(device->CreateDepthStencilView(eye ? dr.Get() : dl.Get(), nullptr, &dsv)), "DSV");
                gpu.context->ClearDepthStencilView(dsv.Get(), D3D11_CLEAR_DEPTH,
                    (eye ? .5f : .25f) + (number == 2 ? .0625f : 0), 0);
                if (eye && missing) continue;
                ComPtr<ID3D11RenderTargetView> view;
                Check(SUCCEEDED(device->CreateRenderTargetView(eye && overrideRight ? overrideRight : mv.Get(),
                    nullptr, &view)), "motion RTV");
                const float uv[] = {eye ? -.125f : .125f, .0625f, 0, 0};
                gpu.context->ClearRenderTargetView(view.Get(), uv);
                gpu.context->OMSetRenderTargets(1, view.GetAddressOf(), nullptr);
                host.CaptureMotion(number, eye);
                gpu.context->OMSetRenderTargets(0, nullptr, nullptr);
            }
            Eyes eyes{l.Get(), r.Get(), EyeEncoding::Typed, {dl.Get(), dr.Get(), .1f, 20, unsigned(reversed)},
                {{{0, 0, 0, 1}, {0, 0, jump}}, continuity}};
            auto ticket = host.Queue(p.frame, eyes);
            Check(host.Complete(ticket) && host.Last().protocol.outcome == Outcome::Submitted, "color retained");
            const auto* sessionStatus = host.Instance().Session();
            Check(sessionStatus && sessionStatus->lastWarpGeneration == generation &&
                sessionStatus->lastWarpFrame == number, "per-frame warp generation/frame tracked");
            const WarpOutcome expectedOutcome = continuity == 0 ? WarpOutcome::None :
                continuity == 1 ? (missing || overrideRight ? WarpOutcome::Rejected : WarpOutcome::Seeded) :
                attach ? WarpOutcome::Submitted : WarpOutcome::Rejected;
            Check(sessionStatus->lastWarpOutcome == expectedOutcome, "per-frame warp outcome tracks rejection");
        };
        submit(false); // even a producer claiming continuity cannot bypass first-frame suppression
        submit(true);
        for (unsigned i = 0; i < 2; ++i) {
            auto pixel = Read<std::array<uint16_t, 4>>(gpu, 1, i);
            Check(pixel[0] == (i ? 0xb400 : 0x3400) && pixel[1] == 0xb000 && pixel[2] == 0x2c00 &&
                !pixel[3], "signed XY and reprojected Z in FP16");
            Check(Read<float>(gpu, 2, i) == (i ? .5625f : .3125f), "matching downsampled depth");
        }
        submit(false, 1); // cut
        submit(false, 2, nullptr, false, 2.f); // teleport
        ++number;
        submit(false); // prediction gap even with a continuous Unity sample
        submit(false, 2, nullptr, true);
        submit(false); // re-prime after missing eye
        submit(false, 2, l.Get());
        submit(false, 2, wrongSize.Get());
        submit(false, 0); // unverified sample
        submit(false);
        timeNs += 500'000'000;
        submit(false);
        badIndex = true;
        submit(false);
        badIndex = false;
        submit(false);
        submit(true);
        reversed = !reversed;
        submit(false);
        submit(true);
        if (!useKhr) ConversionFailure(gpu, mv.Get(), {l.Get(), r.Get(), EyeEncoding::Typed,
            {dl.Get(), dr.Get(), .1f, 20, unsigned(reversed)}, {{{0, 0, 0, 1}, {}}, 2}});
        Srp(gpu, host, generation, number, l.Get(), r.Get());
        Check(References(l.Get()) == 1 && References(dl.Get()) == 1 && References(mv.Get()) == 1, "borrowed inputs");
    }
    Queue(XrEventDataSessionStateChanged{XR_TYPE_EVENT_DATA_SESSION_STATE_CHANGED, nullptr, session, XR_SESSION_STATE_STOPPING});
    Check(host.Poll() && !output[1] && !output[2], "stop releases both auxiliary chains");
    host.Stop();
    Check(created == destroyed && acquired == released, "balanced shutdown");
}
}

int main() {
    auto bgraFirst = [](XrSession, uint32_t n, uint32_t* count, int64_t* formats) {
        *count = 2;
        if (n) {
            formats[0] = DXGI_FORMAT_B8G8R8A8_UNORM_SRGB;
            formats[1] = DXGI_FORMAT_R8G8B8A8_UNORM_SRGB;
        }
        return XR_SUCCESS;
    };
    for (bool gamma : {false, true}) {
        detail::Targets targets{13, 7, rgba, 0, true};
        targets.gammaRgbaBytes = gamma;
        Check(detail::SelectFormat(bgraFirst, session, targets) == XR_SUCCESS &&
              targets.format == (gamma ? DXGI_FORMAT_R8G8B8A8_UNORM_SRGB : DXGI_FORMAT_B8G8R8A8_UNORM_SRGB),
              "prefer byte-compatible fallback only for gamma RGBA");
    }
    auto bgraOnly = [](XrSession, uint32_t n, uint32_t* count, int64_t* formats) {
        *count = 1;
        if (n) formats[0] = DXGI_FORMAT_B8G8R8A8_UNORM_SRGB;
        return XR_SUCCESS;
    };
    {
        detail::Targets rgbaOk{13, 7, rgba, 0, true};
        rgbaOk.gammaRgbaBytes = true;
        rgbaOk.rgbaOnlyFallback = true;
        Check(detail::SelectFormat(bgraFirst, session, rgbaOk) == XR_SUCCESS &&
              rgbaOk.format == DXGI_FORMAT_R8G8B8A8_UNORM_SRGB,
              "rgbaOnlyFallback selects RGBA sRGB when offered alongside BGRA");
        detail::Targets refused{13, 7, rgba, 0, true};
        refused.gammaRgbaBytes = true;
        refused.rgbaOnlyFallback = true;
        Check(detail::SelectFormat(bgraOnly, session, refused) == XR_ERROR_SWAPCHAIN_FORMAT_UNSUPPORTED &&
              refused.format == rgba,
              "rgbaOnlyFallback refuses BGRA-only swapchain runtimes");
    }
    Warp gpu;
    device = gpu.device.Get();
    ComPtr<IDXGIDevice> dxgi;
    ComPtr<IDXGIAdapter> adapter;
    DXGI_ADAPTER_DESC desc{};
    Check(SUCCEEDED(gpu.device.As(&dxgi)) && SUCCEEDED(dxgi->GetAdapter(&adapter)) &&
        SUCCEEDED(adapter->GetDesc(&desc)), "adapter");
    luid = desc.AdapterLuid;
    Setup();
    uint64_t generation = 0;
    advertised = false; Exercise(gpu, generation);
    advertised = true; refuse = true; Exercise(gpu, generation);
    refuse = false; width = 0; Exercise(gpu, generation);
    width = 6; failDepth = true; Exercise(gpu, generation);
    failDepth = false; Exercise(gpu, generation);
    width = 8; useKhr = true; Exercise(gpu, generation);
    Check(attached == 20, "both eyes across resize, with and without KHR depth");
    gpu.context->ClearState();
    gpu.context->Flush();
    adapter.Reset();
    dxgi.Reset();
    gpu.context.Reset();
    Check(gpu.device.Reset() == 0, "no device references after drain");
    std::puts("OpenXR SpaceWarp scripted session and D3D11 WARP readback passed.");
}
