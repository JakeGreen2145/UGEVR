#include "../../src/OpenXRD3D11Frame.h"
#include "OpenXRWarp.h"

using namespace ugevr::openxr;

namespace {
struct FrameImages {
    using Image = XrSwapchainImageD3D11KHR;
    static constexpr auto imageType = XR_TYPE_SWAPCHAIN_IMAGE_D3D11_KHR;
    Texture* images[2];
    void OnRelease(uint32_t) const {}
};
}

#include "OpenXRFrameScript.h"

namespace {
struct Source : StereoSource {
    Eyes eyes{};
    uint64_t number = 0;
    Eyes Render(const Frame& frame, const std::array<XrView, 2>& views) noexcept override {
        Check(frame.displayTime == script.time && frame.generation == 7 && frame.number == number,
            "render identity");
        CheckView(views[0], 0);
        CheckView(views[1], 1);
        script.calls += 'D';
        return eyes;
    }
};

// Fail after both draws were recorded, leaving them pending in the old
// context. Keep it alive to make a reused context unambiguously observable.
ComPtr<ID3D11DeviceContext> discarded;
HRESULT FailFirstFinish(ID3D11DeviceContext* context, ID3D11CommandList** commands) {
    script.calls += 'F';
    if (!discarded) {
        discarded = context;
        return E_FAIL;
    }
    Check(context != discarded.Get(), "fresh deferred context");
    discarded.Reset();
    return context->FinishCommandList(FALSE, commands);
}

void ConversionRetry(Warp& warp, Dispatch api, RunningStereo binding, SceneColor scene) {
    binding.format = scene == SceneColor::Gamma ? DXGI_FORMAT_B8G8R8A8_UNORM_SRGB : DXGI_FORMAT_R8G8B8A8_UNORM_SRGB;
    binding.fallback = scene;
    auto first = warp.Make(Color(2, binding.format), 10);
    auto second = warp.Make(Color(2, binding.format), 20);
    script.images[0] = first.Get();
    script.images[1] = second.Get();
    auto desc = Color(1);
    desc.BindFlags |= D3D11_BIND_SHADER_RESOURCE;
    auto left = warp.Make(desc, 42), right = warp.Make(desc, 94);
    Source source;
    source.eyes = {left.Get(), right.Get(), EyeEncoding::LinearRGBA8};
    D3D11Frame frame(api, binding, 7, FailFirstFinish);
    Check(frame.Initialize() == XR_SUCCESS, "conversion setup");
    script.index = 0;
    auto failed = frame.Run(7, ++source.number, source);
    script.Expect("CIWBLATDFRE");
    Check(failed.transfer == TransferResult::ConversionFailed && failed.protocol.outcome == Outcome::WriteFailed &&
        !failed.protocol.teardownRequired && !failed.protocol.imageOutstanding, "recoverable finish failure");
    warp.Verify(first.Get(), 0, 10, "failed left untouched");
    warp.Verify(first.Get(), 1, 11, "failed right untouched");

    // Change the acquired image so even a replay hidden by the next draw
    // would corrupt the previous image. Use exact sRGB endpoints for readback.
    script.index = 1;
    for (auto* eye : {left.Get(), right.Get()}) {
        ComPtr<ID3D11RenderTargetView> view;
        Check(SUCCEEDED(warp.device->CreateRenderTargetView(eye, nullptr, &view)), "clear view");
        const float value = eye == left.Get() ? 1.f : 0.f;
        const float rgba[] = {value, value, value, value};
        warp.context->ClearRenderTargetView(view.Get(), rgba);
    }
    auto retried = frame.Run(7, ++source.number, source);
    script.Expect("WBLATDFRP");
    Check(retried.protocol.outcome == Outcome::Submitted && !discarded, "next pair projected");
    warp.Verify(second.Get(), 0, 255, "retry left", true);
    warp.Verify(second.Get(), 1, 0, "retry right", true);
    warp.Verify(first.Get(), 0, 10, "no replay left");
    warp.Verify(first.Get(), 1, 11, "no replay right");
}
}

int main() {
    Warp warp;
    auto a = warp.Make(Color(2), 10), b = warp.Make(Color(2), 20);
    auto left = warp.Make(Color(1), 42), right = warp.Make(Color(1), 94);
    script.images[0] = a.Get();
    script.images[1] = b.Get();
    Source source;
    source.eyes = {left.Get(), right.Get()};
    Dispatch api{Enumerate, Wait, Begin, Locate, Acquire, WaitImage, Release, End};
    RunningStereo binding{session, space, chain, warp.device.Get(), XR_ENVIRONMENT_BLEND_MODE_OPAQUE};
    warp.context->Flush();
    auto refsA = References(a.Get()), refsB = References(b.Get());
    D3D11Frame frame(api, binding, 7);
    Check(frame.Run(7, 1, source).protocol.outcome == Outcome::Inactive, "before setup");
    {
        Warp other;
        auto retired = other.Make(Color(2), 30);
        script.images[1] = retired.Get();
        auto refs = References(other.device.Get());
        Check(frame.Initialize() == XR_ERROR_GRAPHICS_DEVICE_INVALID &&
            References(other.device.Get()) == refs, "foreign second image rejected without retaining its device");
        script.Expect("CI");
        script.images[1] = b.Get();
    }
    Check(frame.Initialize() == XR_SUCCESS, "initialize");
    script.Expect("CI");
    Check(frame.Run(6, 1, source).protocol.outcome == Outcome::Stale, "generation");
    auto run = [&](Outcome expected, const char* calls) {
        auto result = frame.Run(7, ++source.number, source);
        Check(result.protocol.outcome == expected, calls);
        script.Expect(calls);
        return result;
    };
    auto submitted = run(Outcome::Submitted, "WBLATDRP");
    Check(submitted.index == 1u && submitted.transfer == TransferResult::CopiesIssued, "selected image");
    warp.Verify(b.Get(), 0, 42, "left");
    warp.Verify(b.Get(), 1, 94, "right");
    script.index = 0;
    script.render = false;
    auto skip = run(Outcome::Skipped, "WBE");
    Check(!skip.index && !skip.transfer, "clear evidence");
    script.render = true;
    script.count = 1;
    run(Outcome::ViewsUnavailable, "WBLE");
    script.count = 2;
    script.flags = XR_VIEW_STATE_ORIENTATION_VALID_BIT;
    run(Outcome::ViewsUnavailable, "WBLE");
    script.flags = valid;
    script.imageWait = XR_TIMEOUT_EXPIRED;
    run(Outcome::Timeout, "WBLATTRE");
    source.eyes.right = b.Get();
    Check(run(Outcome::WriteFailed, "WBLATDRE").transfer == TransferResult::AliasedTexture,
        "unselected swapchain image as eye");
    source.eyes.right = nullptr;
    Check(run(Outcome::WriteFailed, "WBLATDRE").transfer == TransferResult::MissingInput, "refusal");
    warp.Verify(a.Get(), 0, 10, "untouched left");
    warp.Verify(a.Get(), 1, 11, "untouched right");
    source.eyes.right = right.Get();
    run(Outcome::Submitted, "WBLATDRP");
    warp.Verify(a.Get(), 0, 42, "recovered left");
    warp.Verify(a.Get(), 1, 94, "recovered right");
    script.release = XR_ERROR_RUNTIME_FAILURE;
    script.end = XR_ERROR_SESSION_LOST;
    auto failed = run(Outcome::ReleaseFailed, "WBLATDRE").protocol;
    Check(failed.teardownRequired && failed.imageOutstanding && failed.release == XR_ERROR_RUNTIME_FAILURE &&
        failed.end == XR_ERROR_SESSION_LOST, "independent cleanup");
    run(Outcome::Inactive, "");

    D3D11Frame replacement(api, binding, 8);
    Check(replacement.Initialize() == XR_SUCCESS, "new generation");
    script.index = 2;
    script.release = script.end = XR_SUCCESS;
    auto invalid = replacement.Run(8, 1, source);
    Check(invalid.protocol.teardownRequired && invalid.protocol.outcome == Outcome::WriteFailed &&
        !invalid.transfer, "index bounds");
    script.Expect("CIWBLATRE");
    Check(References(a.Get()) == refsA && References(b.Get()) == refsB, "borrowed runtime images");
    D3D11Frame lost(api, binding, 9);
    Check(lost.Initialize() == XR_SUCCESS, "lost setup");
    script.index = 0;
    script.imageWait = XR_ERROR_SESSION_LOST;
    auto loss = lost.Run(9, 1, source);
    Check(loss.protocol.imageOutstanding && loss.protocol.teardownRequired &&
        !loss.protocol.release && !loss.protocol.end && !loss.transfer, "lost during wait");
    script.Expect("CIWBLAT");
    ConversionRetry(warp, api, binding, SceneColor::Linear);
    ConversionRetry(warp, api, binding, SceneColor::Gamma);
    std::puts("PASS OpenXR scripted dispatch + D3D11 WARP: projection, readback, refusal and recovery");
}
