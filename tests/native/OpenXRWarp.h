#pragma once
#include <d3d11.h>
#include <wrl/client.h>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <vector>

using Microsoft::WRL::ComPtr;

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
