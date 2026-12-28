#include "../../src/D3D11BuiltInShadowBridge.h"
#include <d3d11.h>
#include <wrl/client.h>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <initializer_list>

namespace {
using Microsoft::WRL::ComPtr;
#define CHECK(condition) do { if (!(condition)) { \
    std::fprintf(stderr, "Check failed at line %d: %s\n", __LINE__, #condition); std::exit(1); } } while (0)

constexpr int64_t pair = 0x100000003LL;
constexpr int32_t light = -37;
constexpr UINT width = 96, height = 48;
constexpr UINT flags = D3D11_CLEAR_DEPTH | D3D11_CLEAR_STENCIL;

ULONG References(IUnknown* object) {
    object->AddRef();
    return object->Release();
}

ComPtr<ID3D11Device> CreateDevice() {
    ComPtr<ID3D11Device> device;
    CHECK(SUCCEEDED(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_WARP, nullptr, 0, nullptr, 0,
        D3D11_SDK_VERSION, &device, nullptr, nullptr)));
    return device;
}

struct Surface {
    ComPtr<ID3D11Texture2D> texture;
    ComPtr<ID3D11DepthStencilView> view;
    D3D11_TEXTURE2D_DESC desc{};

    Surface(ID3D11Device* device, DXGI_FORMAT format, DXGI_FORMAT depth,
            UINT w = width, UINT samples = 1, UINT mips = 1, UINT layers = 1) {
        desc.Width = w;
        desc.Height = height;
        desc.Format = format;
        desc.MipLevels = mips;
        desc.ArraySize = layers;
        desc.SampleDesc.Count = samples;
        desc.BindFlags = D3D11_BIND_DEPTH_STENCIL;
        CHECK(SUCCEEDED(device->CreateTexture2D(&desc, nullptr, &texture)));
        D3D11_DEPTH_STENCIL_VIEW_DESC dsv{};
        dsv.Format = depth;
        dsv.ViewDimension = samples > 1 ? D3D11_DSV_DIMENSION_TEXTURE2DMS : D3D11_DSV_DIMENSION_TEXTURE2D;
        if (layers > 1) {
            dsv.ViewDimension = D3D11_DSV_DIMENSION_TEXTURE2DARRAY;
            dsv.Texture2DArray.ArraySize = 1;
        }
        CHECK(SUCCEEDED(device->CreateDepthStencilView(texture.Get(), &dsv, &view)));
    }

    void CheckPixels(ID3D11Device* device, ID3D11DeviceContext* ctx, uint32_t expected) const {
        auto staging = desc;
        staging.Usage = D3D11_USAGE_STAGING;
        staging.BindFlags = 0;
        staging.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
        ComPtr<ID3D11Texture2D> readback;
        CHECK(SUCCEEDED(device->CreateTexture2D(&staging, nullptr, &readback)));
        ctx->CopyResource(readback.Get(), texture.Get());
        D3D11_MAPPED_SUBRESOURCE map{};
        CHECK(SUCCEEDED(ctx->Map(readback.Get(), 0, D3D11_MAP_READ, 0, &map)));
        const UINT bytes = desc.Format == DXGI_FORMAT_R16_TYPELESS ? 2 : 4;
        for (UINT y = 0; y < desc.Height; ++y) {
            auto* row = static_cast<const uint8_t*>(map.pData) + y * map.RowPitch;
            for (UINT x = 0; x < desc.Width; ++x)
                CHECK(std::memcmp(row + x * bytes, &expected, bytes) == 0);
        }
        ctx->Unmap(readback.Get(), 0);
    }
};

UgevrShadowReceipt Invoke(Surface& anchor, Surface* dst) {
    const auto anchorRefs = References(anchor.texture.Get());
    const auto dstRefs = dst ? References(dst->texture.Get()) : 0;
    auto token = UgevrShadow_QueueCapture(anchor.texture.Get(), dst ? dst->texture.Get() : nullptr, pair, light);
    UgevrShadowReceipt receipt{};
    CHECK(token && UgevrShadow_ReadReceipt(token, &receipt) == 0);
    auto render = UgevrShadow_GetRenderEventFunc();
    render(0, token);
    CHECK(UgevrShadow_ReadReceipt(token, &receipt) == 0);
    render(UgevrShadowCaptureEvent, token);
    CHECK(UgevrShadow_ReadReceipt(token, &receipt) == 1);
    CHECK(receipt.PairId == pair && receipt.LightInstanceId == light);
    CHECK(References(anchor.texture.Get()) == anchorRefs);
    CHECK(!dst || References(dst->texture.Get()) == dstRefs);
    return receipt;
}

void CheckFormat(ID3D11Device* device, ID3D11DeviceContext* ctx, DXGI_FORMAT format,
                 DXGI_FORMAT depth, uint32_t expected) {
    Surface dst(device, format, depth);
    for (auto sourceFormat : { format, depth }) {
        Surface src(device, sourceFormat, depth);
        ctx->OMSetRenderTargets(0, nullptr, src.view.Get());
        const UINT clear = depth == DXGI_FORMAT_D24_UNORM_S8_UINT ? flags : D3D11_CLEAR_DEPTH;
        ctx->ClearDepthStencilView(src.view.Get(), clear, depth == DXGI_FORMAT_D32_FLOAT ? 0.5f : 1.f, 0xab);
        ctx->ClearDepthStencilView(dst.view.Get(), clear, 0, 0);
        const auto viewRefs = References(src.view.Get());
        const auto srcRefs = References(src.texture.Get());
        const auto ctxRefs = References(ctx);
        for (int copy = 0; copy <= 1; ++copy) {
            auto receipt = Invoke(dst, copy ? &dst : nullptr);
            CHECK(receipt.ValidSource == 1 && receipt.CopySucceeded == static_cast<UINT>(copy));
            CHECK(receipt.ObservedWidth == width && receipt.ObservedHeight == height);
            CHECK(receipt.ObservedFormat == static_cast<UINT>(sourceFormat));
            dst.CheckPixels(device, ctx, copy ? expected : 0);
        }
        CHECK(References(src.view.Get()) == viewRefs && References(src.texture.Get()) == srcRefs);
        CHECK(References(ctx) == ctxRefs);
        ctx->OMSetRenderTargets(0, nullptr, nullptr);
    }
}

void CheckRefusals(ID3D11Device* device, ID3D11DeviceContext* ctx) {
    constexpr auto f = DXGI_FORMAT_R24G8_TYPELESS;
    constexpr auto d = DXGI_FORMAT_D24_UNORM_S8_UINT;
    Surface dst(device, f, d), src(device, f, d), halfSize(device, f, d, width / 2);
    Surface wrong(device, DXGI_FORMAT_R32_TYPELESS, DXGI_FORMAT_D32_FLOAT);
    Surface msaa(device, f, d, width, 4), mips(device, f, d, width, 1, 2), array(device, f, d, width, 1, 1, 2);
    ctx->ClearDepthStencilView(dst.view.Get(), flags, 1, 0x45);
    for (Surface* source : { &halfSize, &wrong, &msaa, &mips, &array }) {
        ctx->OMSetRenderTargets(0, nullptr, source->view.Get());
        ctx->ClearDepthStencilView(source->view.Get(), D3D11_CLEAR_DEPTH, 0, 0);
        auto receipt = Invoke(dst, &dst);
        CHECK(!receipt.CopySucceeded && receipt.ObservedWidth == source->desc.Width &&
            receipt.ObservedHeight == height && receipt.ObservedFormat == static_cast<UINT>(source->desc.Format));
        CHECK((receipt.ValidSource == 1) == (source == &halfSize || source == &wrong));
        dst.CheckPixels(device, ctx, 0x45ffffff);
    }
    auto colorDesc = dst.desc;
    colorDesc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
    colorDesc.BindFlags = D3D11_BIND_RENDER_TARGET;
    ComPtr<ID3D11Texture2D> color;
    ComPtr<ID3D11RenderTargetView> rtv;
    CHECK(SUCCEEDED(device->CreateTexture2D(&colorDesc, nullptr, &color)));
    CHECK(SUCCEEDED(device->CreateRenderTargetView(color.Get(), nullptr, &rtv)));
    ctx->OMSetRenderTargets(1, rtv.GetAddressOf(), nullptr);
    const auto rtvRefs = References(rtv.Get());
    auto unbound = Invoke(dst, &dst);
    CHECK(!unbound.ValidSource && !unbound.CopySucceeded && !unbound.ObservedWidth);
    CHECK(References(rtv.Get()) == rtvRefs);
    ctx->OMSetRenderTargets(1, rtv.GetAddressOf(), src.view.Get());
    CHECK(Invoke(dst, nullptr).ValidSource == 1 && References(rtv.Get()) == rtvRefs);
    ctx->OMSetRenderTargets(0, nullptr, dst.view.Get());
    CHECK(!Invoke(dst, &dst).CopySucceeded);
    ctx->OMSetRenderTargets(0, nullptr, src.view.Get());
    auto otherDevice = CreateDevice();
    Surface other(otherDevice.Get(), f, d);
    CHECK(!Invoke(other, &dst).CopySucceeded);
    dst.CheckPixels(device, ctx, 0x45ffffff);

    auto render = UgevrShadow_GetRenderEventFunc();
    auto refs = References(dst.texture.Get());
    void* stale = UgevrShadow_QueueCapture(src.texture.Get(), dst.texture.Get(), pair, light);
    CHECK(stale && References(dst.texture.Get()) > refs);
    unsigned queued = 1;
    while (UgevrShadow_QueueCapture(src.texture.Get(), dst.texture.Get(), pair, light)) CHECK(++queued < 1024);
    UgevrShadow_Reset();
    CHECK(References(dst.texture.Get()) == refs);
    auto fresh = UgevrShadow_QueueCapture(src.texture.Get(), dst.texture.Get(), pair, light);
    CHECK(fresh && stale != fresh);
    render(UgevrShadowCaptureEvent, stale);
    UgevrShadowReceipt receipt{};
    CHECK(UgevrShadow_ReadReceipt(stale, &receipt) == -1 && UgevrShadow_ReadReceipt(fresh, &receipt) == 0);
    UgevrShadow_ReadReceipt(fresh, nullptr);
    render(UgevrShadowCaptureEvent, fresh);
    CHECK(References(dst.texture.Get()) == refs && UgevrShadow_ReadReceipt(fresh, &receipt) == -1);
    dst.CheckPixels(device, ctx, 0x45ffffff);
    // Verify legacy IssuePluginEvent(callback, eventId) simple callback path for Unity < 2018.2.
    auto simpleRender = UgevrShadow_GetSimpleRenderEventFunc();
    CHECK(simpleRender);
    simpleRender(0);
    simpleRender(-1);
    ctx->OMSetRenderTargets(0, nullptr, src.view.Get());
    auto simpleToken = UgevrShadow_QueueCapture(src.texture.Get(), dst.texture.Get(), pair + 1, light);
    CHECK(simpleToken && reinterpret_cast<uintptr_t>(simpleToken) <= INT32_MAX);
    simpleRender(static_cast<int>(reinterpret_cast<uintptr_t>(simpleToken)));
    UgevrShadowReceipt simpleReceipt{};
    CHECK(UgevrShadow_ReadReceipt(simpleToken, &simpleReceipt) == 1 &&
          simpleReceipt.ValidSource == 1 && simpleReceipt.CopySucceeded == 1 &&
          simpleReceipt.PairId == pair + 1 && simpleReceipt.LightInstanceId == light);
    ctx->OMSetRenderTargets(0, nullptr, nullptr);
}
}

int main() {
    CHECK(UgevrShadow_GetAbiVersion() == 1 && UgevrShadow_GetRenderEventFunc() && UgevrShadow_GetSimpleRenderEventFunc());
    auto device = CreateDevice();
    ComPtr<ID3D11DeviceContext> ctx;
    device->GetImmediateContext(&ctx);
    const auto refs = References(device.Get());
    CheckFormat(device.Get(), ctx.Get(), DXGI_FORMAT_R16_TYPELESS, DXGI_FORMAT_D16_UNORM, 0xffff);
    CheckFormat(device.Get(), ctx.Get(), DXGI_FORMAT_R24G8_TYPELESS, DXGI_FORMAT_D24_UNORM_S8_UINT, 0xabffffff);
    CheckFormat(device.Get(), ctx.Get(), DXGI_FORMAT_R32_TYPELESS, DXGI_FORMAT_D32_FLOAT, 0x3f000000);
    CheckRefusals(device.Get(), ctx.Get());
    ctx->ClearState();
    ctx->Flush();
    CHECK(References(device.Get()) == refs);
    std::puts("D3D11 WARP shadow bridge: copies, probes, refusals, reset and COM references passed.");
}
