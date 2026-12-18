#include "../../src/OpenXRD3D11Transfer.h"
#include <d3d11.h>
#include <wrl/client.h>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <vector>

using Microsoft::WRL::ComPtr;
using ugevr::openxr::CopyStereoD3D11;
using Result = ugevr::openxr::TransferResult;
using Texture = ID3D11Texture2D;

static void Check(bool ok, const char* label) {
    if (!ok) {
        std::fprintf(stderr, "FAILED: %s\n", label);
        std::exit(1);
    }
}

static D3D11_TEXTURE2D_DESC Color(UINT slices, DXGI_FORMAT format = DXGI_FORMAT_R8G8B8A8_UNORM) {
    return {13, 7, 1, slices, format, {1, 0}, D3D11_USAGE_DEFAULT, D3D11_BIND_RENDER_TARGET, 0, 0};
}

// Distinct channels, alpha, rows, columns and eyes. Padding is not image data.
static std::vector<BYTE> Pattern(UINT width, UINT height, UINT seed) {
    std::vector<BYTE> bytes(width * height * 4);
    for (UINT y = 0; y < height; ++y)
        for (UINT x = 0; x < width * 4; ++x)
            bytes[y * width * 4 + x] = static_cast<BYTE>(seed + y * 37 + x * 13);
    return bytes;
}

struct Warp {
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> context;

    Warp() {
        Check(SUCCEEDED(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_WARP, nullptr, 0,
            nullptr, 0, D3D11_SDK_VERSION, &device, nullptr, &context)), "create WARP device");
    }

    ComPtr<Texture> Make(D3D11_TEXTURE2D_DESC desc, UINT seed) {
        ComPtr<Texture> texture;
        Check(SUCCEEDED(device->CreateTexture2D(&desc, nullptr, &texture)), "create fixture");
        if (desc.SampleDesc.Count == 1) {
            for (UINT i = 0; i < desc.ArraySize; ++i) {
                auto bytes = Pattern(desc.Width, desc.Height, seed + i);
                context->UpdateSubresource(texture.Get(), i * desc.MipLevels, nullptr,
                    bytes.data(), desc.Width * 4, 0);
            }
        }
        return texture;
    }

    void Verify(Texture* texture, UINT slice, UINT seed, const char* label, bool solid = false) {
        D3D11_TEXTURE2D_DESC desc{};
        texture->GetDesc(&desc);
        UINT source = slice * desc.MipLevels;
        desc.ArraySize = desc.MipLevels = 1;
        desc.Usage = D3D11_USAGE_STAGING;
        desc.BindFlags = desc.MiscFlags = 0;
        desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
        ComPtr<Texture> staging;
        Check(SUCCEEDED(device->CreateTexture2D(&desc, nullptr, &staging)), "create staging");
        context->CopySubresourceRegion(staging.Get(), 0, 0, 0, 0, texture, source, nullptr);
        D3D11_MAPPED_SUBRESOURCE map{};
        Check(SUCCEEDED(context->Map(staging.Get(), 0, D3D11_MAP_READ, 0, &map)), "map staging");
        auto expected = Pattern(desc.Width, desc.Height, seed);
        if (solid)
            expected.assign(expected.size(), static_cast<BYTE>(seed));
        for (UINT y = 0; y < desc.Height; ++y)
            Check(memcmp(static_cast<BYTE*>(map.pData) + y * map.RowPitch,
                expected.data() + y * desc.Width * 4, desc.Width * 4) == 0, label);
        context->Unmap(staging.Get(), 0);
    }
};

static ULONG References(IUnknown* resource) {
    resource->AddRef();
    return resource->Release();
}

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

int main() {
    Warp warp, other;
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
    std::puts("PASS D3D11 WARP: four exact color formats, stereo readback, ownership and refusals");
}
