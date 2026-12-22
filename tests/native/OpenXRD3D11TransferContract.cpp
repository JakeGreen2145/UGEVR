#include "../../src/OpenXRD3D11Transfer.h"
#include "OpenXRWarp.h"
using ugevr::openxr::CopyStereoD3D11;
using Result = ugevr::openxr::TransferResult;

static void Success(Warp& warp, DXGI_FORMAT format) {
    auto left = warp.Make(Color(1, format), 11);
    auto right = warp.Make(Color(1, format), 123);
    auto target = warp.Make(Color(2, format), 200);
    warp.context->Flush();
    const auto l = References(left.Get()), r = References(right.Get()), t = References(target.Get());
    Check(CopyStereoD3D11(warp.device.Get(), left.Get(), right.Get(), target.Get()) ==
        Result::CopiesIssued, "compatible copy");
    warp.Verify(target.Get(), 0, 11, "left slice");
    warp.Verify(target.Get(), 1, 123, "right slice");
    warp.Verify(left.Get(), 0, 11, "original left");
    warp.Verify(right.Get(), 0, 123, "original right");
    Check(l == References(left.Get()) && r == References(right.Get()) && t == References(target.Get()),
        "caller retains texture ownership");
}

static void LinearUnityEyes(Warp& warp) {
    using ugevr::openxr::EyeEncoding;
    auto left = warp.Make(Color(1, DXGI_FORMAT_R8G8B8A8_TYPELESS), 11);
    auto right = warp.Make(Color(1, DXGI_FORMAT_R8G8B8A8_TYPELESS), 123);
    auto target = warp.Make(Color(2), 200);
    auto copy = [&](Texture* r, Texture* dest) {
        return CopyStereoD3D11(warp.device.Get(), left.Get(), r, dest, EyeEncoding::LinearRGBA8);
    };
    Check(CopyStereoD3D11(warp.device.Get(), left.Get(), right.Get(), target.Get()) ==
        Result::UnsupportedFormat, "typeless storage needs explicit encoding");
    for (auto format : {DXGI_FORMAT_R8G8B8A8_UNORM, DXGI_FORMAT_R8G8B8A8_UNORM_SRGB,
                        DXGI_FORMAT_B8G8R8A8_TYPELESS}) {
        auto mixed = warp.Make(Color(1, format), 123);
        Check(copy(mixed.Get(), target.Get()) == Result::FormatMismatch, "mixed eye storage");
    }
    warp.Verify(target.Get(), 0, 200, "refusal left untouched");
    warp.Verify(target.Get(), 1, 201, "refusal right untouched");
    for (auto format : {DXGI_FORMAT_R8G8B8A8_TYPELESS, DXGI_FORMAT_R8G8B8A8_UNORM_SRGB,
                        DXGI_FORMAT_B8G8R8A8_UNORM}) {
        auto invalid = warp.Make(Color(2, format), 200);
        Check(copy(right.Get(), invalid.Get()) != Result::CopiesIssued, "ambiguous or mismatched target");
        warp.Verify(invalid.Get(), 0, 200, "invalid target left");
        warp.Verify(invalid.Get(), 1, 201, "invalid target right");
    }
    auto taller = Color(2);
    taller.Height++;
    auto resized = warp.Make(taller, 200);
    Check(copy(right.Get(), resized.Get()) == Result::SizeMismatch, "reject old linear eyes after resize");
    warp.Verify(resized.Get(), 0, 200, "resized left untouched");
    warp.Verify(resized.Get(), 1, 201, "resized right untouched");
    Check(copy(right.Get(), target.Get()) == Result::CopiesIssued, "declared linear Unity pair");
    warp.Verify(target.Get(), 0, 11, "linear left");
    warp.Verify(target.Get(), 1, 123, "linear right");
}

int main() {
    Warp warp, other;
    LinearUnityEyes(warp);
    for (auto format : {DXGI_FORMAT_R8G8B8A8_UNORM, DXGI_FORMAT_R8G8B8A8_UNORM_SRGB,
                        DXGI_FORMAT_B8G8R8A8_UNORM, DXGI_FORMAT_B8G8R8A8_UNORM_SRGB})
        Success(warp, format);

    auto left = warp.Make(Color(1), 11);
    auto right = warp.Make(Color(1), 123);
    auto target = warp.Make(Color(2), 200);
    auto* device = warp.device.Get();
    auto* a = left.Get();
    auto* b = right.Get();
    auto* image = target.Get();
    auto refuse = [&](ID3D11Device* session, Texture* l, Texture* r, Result expected, const char* label) {
        Check(CopyStereoD3D11(session, l, r, image) == expected, label);
        warp.Verify(image, 0, 200, label);
        warp.Verify(image, 1, 201, label);
    };
    refuse(nullptr, a, b, Result::MissingInput, "null session device");
    refuse(device, nullptr, b, Result::MissingInput, "null left");
    refuse(device, a, nullptr, Result::MissingInput, "null right");
    Check(CopyStereoD3D11(device, a, b, nullptr) == Result::MissingInput, "null target");
    refuse(device, a, a, Result::AliasedTexture, "duplicate eye");
    refuse(device, a, image, Result::AliasedTexture, "target alias");
    refuse(other.device.Get(), a, b, Result::WrongDevice, "wrong session device");
    refuse(device, a, other.Make(Color(1), 123).Get(), Result::WrongDevice, "foreign right");
    refuse(device, a, warp.Make(Color(2), 123).Get(), Result::UnsupportedLayout, "array eye");
    refuse(device, a, warp.Make(Color(1, DXGI_FORMAT_R8G8B8A8_TYPELESS), 123).Get(),
        Result::UnsupportedFormat, "ambiguous encoding");
    refuse(device, a, warp.Make(Color(1, DXGI_FORMAT_R8G8B8A8_UNORM_SRGB), 123).Get(),
        Result::FormatMismatch, "gamma mismatch");
    refuse(device, a, warp.Make(Color(1, DXGI_FORMAT_B8G8R8A8_UNORM), 123).Get(),
        Result::FormatMismatch, "channel mismatch");
    auto eye = Color(1);
    eye.Width++;
    refuse(device, a, warp.Make(eye, 123).Get(), Result::SizeMismatch, "right width");
    eye = Color(1);
    eye.BindFlags = D3D11_BIND_SHADER_RESOURCE;
    refuse(device, a, warp.Make(eye, 123).Get(), Result::UnsupportedLayout, "non-renderable eye");
    eye = Color(1);
    eye.SampleDesc.Count = 4;
    refuse(device, a, warp.Make(eye, 123).Get(), Result::UnsupportedSamples, "MSAA right");

    auto badTarget = [&](Warp& owner, D3D11_TEXTURE2D_DESC desc, Result expected, const char* label) {
        auto invalid = owner.Make(desc, 200);
        Check(CopyStereoD3D11(device, a, b, invalid.Get()) == expected, label);
        for (UINT i = 0; i < desc.ArraySize; ++i)
            owner.Verify(invalid.Get(), i, 200 + i, label);
    };
    badTarget(other, Color(2), Result::WrongDevice, "foreign target");
    badTarget(warp, Color(1), Result::UnsupportedLayout, "mono target");
    badTarget(warp, Color(3), Result::UnsupportedLayout, "extra slice");
    badTarget(warp, Color(2, DXGI_FORMAT_B8G8R8A8_UNORM), Result::FormatMismatch, "target format");
    auto desc = Color(2);
    desc.Height++;
    badTarget(warp, desc, Result::SizeMismatch, "target height");
    desc = Color(2);
    desc.MipLevels = 2;
    badTarget(warp, desc, Result::UnsupportedLayout, "target mips");

    // Multisample resources cannot be initialized by UpdateSubresource or
    // mapped directly. Only the test performs a resolve, after refusal.
    desc = Color(2);
    desc.SampleDesc.Count = 4;
    auto msaa = warp.Make(desc, 0);
    ComPtr<ID3D11RenderTargetView> view;
    Check(SUCCEEDED(device->CreateRenderTargetView(msaa.Get(), nullptr, &view)), "MSAA view");
    const float white[] = {1, 1, 1, 1};
    warp.context->ClearRenderTargetView(view.Get(), white);
    Check(CopyStereoD3D11(device, a, b, msaa.Get()) == Result::UnsupportedSamples, "MSAA target");
    auto resolved = warp.Make(Color(1), 0);
    for (UINT i = 0; i < 2; ++i) {
        warp.context->ResolveSubresource(resolved.Get(), 0, msaa.Get(), i, desc.Format);
        warp.Verify(resolved.Get(), 0, 255, "MSAA target unchanged", true);
    }
    // Regression: CopyStereoD3D11Verified refuses mismatched device context or mismatched target
    // descriptor before issuing any copy, and succeeds cleanly when bound to the exact device+target.
    {
        using ugevr::openxr::VerifiedD3D11Context;
        using ugevr::openxr::VerifiedD3D11Target;
        using ugevr::openxr::CopyStereoD3D11Verified;
        VerifiedD3D11Context goodCtx, otherCtx;
        Check(goodCtx.TryVerify(device), "verify session context");
        Check(otherCtx.TryVerify(other.device.Get()), "verify foreign context");
        VerifiedD3D11Target goodTarget, otherTarget, wrongDeviceTarget;
        auto secondTarget = warp.Make(Color(2), 200);
        Check(goodTarget.TryVerify(device, image), "verify session target");
        Check(otherTarget.TryVerify(device, secondTarget.Get()), "verify second target");
        Check(!wrongDeviceTarget.TryVerify(device, other.Make(Color(2), 200).Get()), "reject foreign target verify");

        // Mismatched context (from other device) must fail closed before any copy.
        Check(CopyStereoD3D11Verified(device, otherCtx, goodTarget, a, b, image) == Result::WrongDevice,
            "verified copy rejects foreign context");
        warp.Verify(image, 0, 200, "foreign context left untouched");
        warp.Verify(image, 1, 201, "foreign context right untouched");

        // Mismatched target (descriptor for secondTarget passed with `image`) must fail closed before any copy.
        Check(CopyStereoD3D11Verified(device, goodCtx, otherTarget, a, b, image) == Result::MissingInput,
            "verified copy rejects mismatched target");
        warp.Verify(image, 0, 200, "mismatched target left untouched");
        warp.Verify(image, 1, 201, "mismatched target right untouched");

        // Exact verified context + target succeeds and copies exact stereo pixels.
        Check(CopyStereoD3D11Verified(device, goodCtx, goodTarget, a, b, image) == Result::CopiesIssued,
            "verified copy succeeds with matching context and target");
        warp.Verify(image, 0, 11, "verified left slice");
        warp.Verify(image, 1, 123, "verified right slice");
    }
    std::puts("PASS D3D11 WARP: four exact color formats, stereo readback, ownership and refusals");
}
