#include "../../src/D3D11SpatialUpscaler.h"
#include <d3dcompiler.h>
#include <wrl/client.h>
#include <algorithm>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <vector>

using Microsoft::WRL::ComPtr;

static void Check(bool ok, const char* operation) {
    if (ok) return;
    std::fprintf(stderr, "D3D11SpatialUpscalerContract FAILED: %s\n", operation);
    std::exit(1);
}

static uint32_t PackRgba(uint8_t r, uint8_t g, uint8_t b, uint8_t a = 255) {
    return static_cast<uint32_t>(r) |
           (static_cast<uint32_t>(g) << 8) |
           (static_cast<uint32_t>(b) << 16) |
           (static_cast<uint32_t>(a) << 24);
}

static uint8_t ChannelR(uint32_t px) { return static_cast<uint8_t>(px & 0xffu); }
static uint8_t ChannelG(uint32_t px) { return static_cast<uint8_t>((px >> 8) & 0xffu); }
static uint8_t ChannelB(uint32_t px) { return static_cast<uint8_t>((px >> 16) & 0xffu); }
static uint8_t ChannelA(uint32_t px) { return static_cast<uint8_t>((px >> 24) & 0xffu); }

static ComPtr<ID3D11Texture2D> CreateTexture(ID3D11Device* device, UINT w, UINT h,
                                             DXGI_FORMAT format, UINT bindFlags,
                                             const uint32_t* initial = nullptr) {
    CD3D11_TEXTURE2D_DESC desc(format, w, h, 1, 1, bindFlags,
        bindFlags ? D3D11_USAGE_DEFAULT : D3D11_USAGE_STAGING,
        bindFlags ? 0u : D3D11_CPU_ACCESS_READ);
    D3D11_SUBRESOURCE_DATA initData{initial, w * 4u, 0};
    ComPtr<ID3D11Texture2D> tex;
    Check(SUCCEEDED(device->CreateTexture2D(&desc, initial ? &initData : nullptr, &tex)), "create texture");
    return tex;
}

static std::vector<uint32_t> ReadPixels(ID3D11Device* device, ID3D11DeviceContext* ctx,
                                        ID3D11Texture2D* tex) {
    D3D11_TEXTURE2D_DESC desc{};
    tex->GetDesc(&desc);
    auto staging = CreateTexture(device, desc.Width, desc.Height, desc.Format, 0, nullptr);
    ctx->CopyResource(staging.Get(), tex);
    D3D11_MAPPED_SUBRESOURCE mapped{};
    Check(SUCCEEDED(ctx->Map(staging.Get(), 0, D3D11_MAP_READ, 0, &mapped)), "map readback");
    std::vector<uint32_t> out(static_cast<size_t>(desc.Width) * desc.Height);
    for (UINT y = 0; y < desc.Height; ++y) {
        const auto* row = static_cast<const BYTE*>(mapped.pData) + static_cast<size_t>(y) * mapped.RowPitch;
        std::memcpy(out.data() + static_cast<size_t>(y) * desc.Width, row, desc.Width * sizeof(uint32_t));
    }
    ctx->Unmap(staging.Get(), 0);
    return out;
}

static ULONG RefCount(IUnknown* obj) {
    obj->AddRef();
    return obj->Release();
}

int main() {
    Check(ugevr::IsSpatialUpscalerCompilerAvailable(), "d3dcompiler_47.dll available");

    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> ctx;
    Check(SUCCEEDED(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_WARP, nullptr, 0, nullptr, 0,
                                      D3D11_SDK_VERSION, &device, nullptr, &ctx)), "create WARP device");

    // 1. Test 0.70x -> 1.0x upscaling + CAS sharpening vs bilinear (sharpness=0) on a mid-contrast edge.
    constexpr UINT srcW = 70, srcH = 56;
    constexpr UINT dstW = 100, dstH = 80;
    std::vector<uint32_t> edgeInput(srcW * srcH);
    for (UINT y = 0; y < srcH; ++y) {
        for (UINT x = 0; x < srcW; ++x) {
            const uint8_t v = x < srcW / 2 ? 51 : 204; // 0.2 -> 0.8 linear step edge
            const uint8_t a = static_cast<uint8_t>(100 + (y * 100) / srcH);
            edgeInput[y * srcW + x] = PackRgba(v, v, v, a);
        }
    }
    auto srcEdge = CreateTexture(device.Get(), srcW, srcH, DXGI_FORMAT_R8G8B8A8_UNORM,
                                 D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_RENDER_TARGET, edgeInput.data());
    auto dstBilinear = CreateTexture(device.Get(), dstW, dstH, DXGI_FORMAT_R8G8B8A8_UNORM,
                                     D3D11_BIND_RENDER_TARGET);
    auto dstCas = CreateTexture(device.Get(), dstW, dstH, DXGI_FORMAT_R8G8B8A8_UNORM,
                                D3D11_BIND_RENDER_TARGET);

    // Stage both eye slots simultaneously (slot 0 = bilinear, slot 1 = CAS 0.6).
    Check(ugevr::StageSpatialUpscale(0, srcEdge.Get(), dstBilinear.Get(), 0.0f), "stage slot 0 bilinear");
    Check(ugevr::StageSpatialUpscale(1, srcEdge.Get(), dstCas.Get(), 0.6f), "stage slot 1 CAS");
    ugevr::SpatialUpscaleEvent(0);
    Check(ugevr::GetSpatialUpscalerStatus() == ugevr::SpatialUpscalerOk, "bilinear event ok");
    ugevr::SpatialUpscaleEvent(1);
    Check(ugevr::GetSpatialUpscalerStatus() == ugevr::SpatialUpscalerOk, "CAS event ok");

    const auto pxBilinear = ReadPixels(device.Get(), ctx.Get(), dstBilinear.Get());
    const auto pxCas = ReadPixels(device.Get(), ctx.Get(), dstCas.Get());

    const UINT midRow = dstH / 2;
    // Far from the edge: exact flat color preservation.
    Check(ChannelR(pxCas[midRow * dstW + 5]) == 51 && ChannelR(pxBilinear[midRow * dstW + 5]) == 51,
          "flat dark region preserved");
    Check(ChannelR(pxCas[midRow * dstW + dstW - 6]) == 204 && ChannelR(pxBilinear[midRow * dstW + dstW - 6]) == 204,
          "flat bright region preserved");
    // Alpha preserved cleanly across CAS vs bilinear.
    for (UINT x = 0; x < dstW; ++x) {
        const int aDiff = std::abs(static_cast<int>(ChannelA(pxCas[midRow * dstW + x])) -
                                   static_cast<int>(ChannelA(pxBilinear[midRow * dstW + x])));
        Check(aDiff <= 1, "alpha preserved without sharpening distortion");
    }
    // Near the mid-contrast edge (x around dstW/2 = 50): CAS must darken the dark side
    // and brighten the bright side relative to bilinear (strictly steeper contrast!).
    int minDarkCas = 255, minDarkBil = 255;
    int maxBrightCas = 0, maxBrightBil = 0;
    for (UINT x = 44; x < 50; ++x) {
        minDarkCas = (std::min)(minDarkCas, static_cast<int>(ChannelR(pxCas[midRow * dstW + x])));
        minDarkBil = (std::min)(minDarkBil, static_cast<int>(ChannelR(pxBilinear[midRow * dstW + x])));
    }
    for (UINT x = 50; x < 56; ++x) {
        maxBrightCas = (std::max)(maxBrightCas, static_cast<int>(ChannelR(pxCas[midRow * dstW + x])));
        maxBrightBil = (std::max)(maxBrightBil, static_cast<int>(ChannelR(pxBilinear[midRow * dstW + x])));
    }
    Check(minDarkCas < minDarkBil && maxBrightCas > maxBrightBil,
          "CAS increases mid-contrast edge sharpness vs bilinear");

    // 2. Hard 0..255 black/white edge must have ZERO ringing/overshoot (contrast-adaptive suppression).
    std::vector<uint32_t> bwInput(srcW * srcH);
    for (UINT y = 0; y < srcH; ++y) {
        for (UINT x = 0; x < srcW; ++x) {
            const uint8_t v = x < srcW / 2 ? 0 : 255;
            bwInput[y * srcW + x] = PackRgba(v, v, v, 255);
        }
    }
    auto srcBw = CreateTexture(device.Get(), srcW, srcH, DXGI_FORMAT_R8G8B8A8_UNORM,
                               D3D11_BIND_SHADER_RESOURCE, bwInput.data());
    Check(ugevr::StageSpatialUpscale(0, srcBw.Get(), dstCas.Get(), 1.0f), "stage bw CAS 1.0");
    ugevr::SpatialUpscaleEvent(0);
    Check(ugevr::GetSpatialUpscalerStatus() == ugevr::SpatialUpscalerOk, "bw CAS event ok");
    const auto pxBw = ReadPixels(device.Get(), ctx.Get(), dstCas.Get());
    Check(ChannelR(pxBw[midRow * dstW + 0]) == 0 && ChannelR(pxBw[midRow * dstW + dstW - 1]) == 255,
          "bw endpoints preserved");
    for (UINT x = 1; x < dstW; ++x) {
        Check(ChannelR(pxBw[midRow * dstW + x]) >= ChannelR(pxBw[midRow * dstW + x - 1]),
              "hard 0..255 edge stays monotonic with zero halo ringing");
    }

    // 3. sRGB and TYPELESS+sRGB exactness round-trip on flat color.
    std::vector<uint32_t> srgbInput(srcW * srcH, PackRgba(188, 128, 64, 210));
    auto srcSrgb = CreateTexture(device.Get(), srcW, srcH, DXGI_FORMAT_R8G8B8A8_UNORM_SRGB,
                                 D3D11_BIND_SHADER_RESOURCE, srgbInput.data());
    auto dstSrgb = CreateTexture(device.Get(), dstW, dstH, DXGI_FORMAT_R8G8B8A8_UNORM_SRGB,
                                 D3D11_BIND_RENDER_TARGET);
    Check(ugevr::StageSpatialUpscale(0, srcSrgb.Get(), dstSrgb.Get(), 0.6f,
                                     ugevr::SpatialUpscaleFlagSrcSrgb | ugevr::SpatialUpscaleFlagDstSrgb),
          "stage typed sRGB");
    ugevr::SpatialUpscaleEvent(0);
    Check(ugevr::GetSpatialUpscalerStatus() == ugevr::SpatialUpscalerOk, "typed sRGB event ok");
    const auto pxSrgb = ReadPixels(device.Get(), ctx.Get(), dstSrgb.Get());
    const uint32_t centerSrgb = pxSrgb[midRow * dstW + dstW / 2];
    Check(ChannelR(centerSrgb) == 188 && ChannelG(centerSrgb) == 128 &&
          ChannelB(centerSrgb) == 64 && ChannelA(centerSrgb) == 210,
          "typed sRGB flat color exact round-trip");

    auto srcTypeless = CreateTexture(device.Get(), srcW, srcH, DXGI_FORMAT_R8G8B8A8_TYPELESS,
                                     D3D11_BIND_SHADER_RESOURCE, srgbInput.data());
    auto dstTypeless = CreateTexture(device.Get(), dstW, dstH, DXGI_FORMAT_R8G8B8A8_TYPELESS,
                                     D3D11_BIND_RENDER_TARGET);
    Check(ugevr::StageSpatialUpscale(0, srcTypeless.Get(), dstTypeless.Get(), 0.6f,
                                     ugevr::SpatialUpscaleFlagSrcSrgb | ugevr::SpatialUpscaleFlagDstSrgb),
          "stage typeless sRGB");
    ugevr::SpatialUpscaleEvent(0);
    Check(ugevr::GetSpatialUpscalerStatus() == ugevr::SpatialUpscalerOk, "typeless sRGB event ok");
    const auto pxTypeless = ReadPixels(device.Get(), ctx.Get(), dstTypeless.Get());
    const uint32_t centerTypeless = pxTypeless[midRow * dstW + dstW / 2];
    Check(ChannelR(centerTypeless) == 188 && ChannelG(centerTypeless) == 128 &&
          ChannelB(centerTypeless) == 64 && ChannelA(centerTypeless) == 210,
          "typeless sRGB flat color exact round-trip");

    // 4. Full D3D11 pipeline state restoration (including RTV/SRV hazard when source is bound as RTV0).
    {
        auto depthTex = CreateTexture(device.Get(), srcW, srcH, DXGI_FORMAT_D32_FLOAT, D3D11_BIND_DEPTH_STENCIL);
        auto rtv1Tex = CreateTexture(device.Get(), srcW, srcH, DXGI_FORMAT_R8G8B8A8_UNORM, D3D11_BIND_RENDER_TARGET);
        auto priorSrvTex = CreateTexture(device.Get(), 4, 4, DXGI_FORMAT_R8G8B8A8_UNORM, D3D11_BIND_SHADER_RESOURCE);
        ComPtr<ID3D11RenderTargetView> rtv0, rtv1;
        ComPtr<ID3D11DepthStencilView> dsv;
        ComPtr<ID3D11ShaderResourceView> priorSrv;
        Check(SUCCEEDED(device->CreateRenderTargetView(srcEdge.Get(), nullptr, &rtv0)) &&
              SUCCEEDED(device->CreateRenderTargetView(rtv1Tex.Get(), nullptr, &rtv1)) &&
              SUCCEEDED(device->CreateDepthStencilView(depthTex.Get(), nullptr, &dsv)) &&
              SUCCEEDED(device->CreateShaderResourceView(priorSrvTex.Get(), nullptr, &priorSrv)),
              "create prior views");

        constexpr char priorSource[] =
            "cbuffer CB : register(b0) { float4 v; };\n"
            "float4 VS(float4 p : POSITION) : SV_Position { return p; }\n"
            "float4 PS() : SV_Target { return v; }\n";
        ComPtr<ID3DBlob> vsCode, psCode;
        Check(SUCCEEDED(D3DCompile(priorSource, sizeof(priorSource) - 1, nullptr, nullptr, nullptr,
                                   "VS", "vs_4_0", 0, 0, &vsCode, nullptr)) &&
              SUCCEEDED(D3DCompile(priorSource, sizeof(priorSource) - 1, nullptr, nullptr, nullptr,
                                   "PS", "ps_4_0", 0, 0, &psCode, nullptr)), "compile prior shaders");
        ComPtr<ID3D11VertexShader> vs;
        ComPtr<ID3D11PixelShader> ps;
        ComPtr<ID3D11InputLayout> layout;
        ComPtr<ID3D11Buffer> priorCb;
        ComPtr<ID3D11RasterizerState> rs;
        ComPtr<ID3D11DepthStencilState> ds;
        ComPtr<ID3D11BlendState> bs;
        const D3D11_INPUT_ELEMENT_DESC elem{"POSITION", 0, DXGI_FORMAT_R32G32B32A32_FLOAT, 0, 0,
                                            D3D11_INPUT_PER_VERTEX_DATA, 0};
        const CD3D11_BUFFER_DESC cbDesc(16, D3D11_BIND_CONSTANT_BUFFER);
        auto raster = CD3D11_RASTERIZER_DESC(D3D11_DEFAULT);
        raster.ScissorEnable = TRUE;
        const auto depthState = CD3D11_DEPTH_STENCIL_DESC(D3D11_DEFAULT);
        const auto blend = CD3D11_BLEND_DESC(D3D11_DEFAULT);
        Check(SUCCEEDED(device->CreateVertexShader(vsCode->GetBufferPointer(), vsCode->GetBufferSize(), nullptr, &vs)) &&
              SUCCEEDED(device->CreatePixelShader(psCode->GetBufferPointer(), psCode->GetBufferSize(), nullptr, &ps)) &&
              SUCCEEDED(device->CreateInputLayout(&elem, 1, vsCode->GetBufferPointer(), vsCode->GetBufferSize(), &layout)) &&
              SUCCEEDED(device->CreateBuffer(&cbDesc, nullptr, &priorCb)) &&
              SUCCEEDED(device->CreateRasterizerState(&raster, &rs)) &&
              SUCCEEDED(device->CreateDepthStencilState(&depthState, &ds)) &&
              SUCCEEDED(device->CreateBlendState(&blend, &bs)), "create prior pipeline state");

        ID3D11RenderTargetView* priorRtvs[2] = {rtv0.Get(), rtv1.Get()};
        const D3D11_VIEWPORT priorVps[2] = {
            {1.0f, 2.0f, 30.0f, 20.0f, 0.1f, 0.9f},
            {5.0f, 6.0f, 12.0f, 14.0f, 0.0f, 1.0f}
        };
        const float factor[4] = {0.25f, 0.5f, 0.75f, 1.0f};
        constexpr UINT stencil = 42, mask = 0x55;
        constexpr auto topology = D3D11_PRIMITIVE_TOPOLOGY_LINELIST;

        ctx->OMSetRenderTargets(2, priorRtvs, dsv.Get());
        ctx->RSSetViewports(2, priorVps);
        ctx->RSSetState(rs.Get());
        ctx->OMSetDepthStencilState(ds.Get(), stencil);
        ctx->OMSetBlendState(bs.Get(), factor, mask);
        ctx->IASetInputLayout(layout.Get());
        ctx->IASetPrimitiveTopology(topology);
        ctx->VSSetShader(vs.Get(), nullptr, 0);
        ctx->PSSetShader(ps.Get(), nullptr, 0);
        ctx->PSSetShaderResources(0, 1, priorSrv.GetAddressOf());
        ctx->PSSetConstantBuffers(0, 1, priorCb.GetAddressOf());

        Check(ugevr::StageSpatialUpscale(0, srcEdge.Get(), dstCas.Get(), 0.6f), "stage with bound RTV0 hazard");
        ugevr::SpatialUpscaleEvent(0);
        Check(ugevr::GetSpatialUpscalerStatus() == ugevr::SpatialUpscalerOk, "draw with prior state ok");

        ID3D11RenderTargetView* actualRtvs[2]{};
        ComPtr<ID3D11DepthStencilView> actualDsv;
        ComPtr<ID3D11VertexShader> actualVs;
        ComPtr<ID3D11PixelShader> actualPs;
        ComPtr<ID3D11InputLayout> actualLayout;
        ComPtr<ID3D11RasterizerState> actualRs;
        ComPtr<ID3D11DepthStencilState> actualDs;
        ComPtr<ID3D11BlendState> actualBs;
        ComPtr<ID3D11ShaderResourceView> actualSrv;
        ComPtr<ID3D11Buffer> actualCb;
        UINT actualStencil{}, actualMask{}, actualVpCount = 2;
        float actualFactor[4]{};
        D3D11_VIEWPORT actualVps[2]{};
        D3D11_PRIMITIVE_TOPOLOGY actualTopology{};

        ctx->OMGetRenderTargets(2, actualRtvs, &actualDsv);
        ctx->RSGetViewports(&actualVpCount, actualVps);
        ctx->RSGetState(&actualRs);
        ctx->OMGetDepthStencilState(&actualDs, &actualStencil);
        ctx->OMGetBlendState(&actualBs, actualFactor, &actualMask);
        ctx->IAGetInputLayout(&actualLayout);
        ctx->IAGetPrimitiveTopology(&actualTopology);
        ctx->VSGetShader(&actualVs, nullptr, nullptr);
        ctx->PSGetShader(&actualPs, nullptr, nullptr);
        ctx->PSGetShaderResources(0, 1, &actualSrv);
        ctx->PSGetConstantBuffers(0, 1, &actualCb);

        Check(actualRtvs[0] == rtv0.Get() && actualRtvs[1] == rtv1.Get() && actualDsv.Get() == dsv.Get(),
              "restore RTV0, RTV1, and DSV");
        if (actualRtvs[0]) actualRtvs[0]->Release();
        if (actualRtvs[1]) actualRtvs[1]->Release();
        Check(actualVpCount == 2 && std::memcmp(actualVps, priorVps, sizeof(priorVps)) == 0,
              "restore all viewports");
        Check(actualRs.Get() == rs.Get(), "restore rasterizer");
        Check(actualDs.Get() == ds.Get() && actualStencil == stencil, "restore depth-stencil");
        Check(actualBs.Get() == bs.Get() && actualMask == mask &&
              std::memcmp(actualFactor, factor, sizeof(factor)) == 0, "restore blend");
        Check(actualLayout.Get() == layout.Get() && actualTopology == topology, "restore IA");
        Check(actualVs.Get() == vs.Get() && actualPs.Get() == ps.Get(), "restore VS/PS");
        Check(actualSrv.Get() == priorSrv.Get() && actualCb.Get() == priorCb.Get(), "restore PS SRV0 and CB0");

        // Unbind prior state before leak check.
        ctx->ClearState();
    }

    // 5. Steady-state zero-leak verification across 100 upscaling passes.
    {
        const ULONG srcRefsBefore = RefCount(srcEdge.Get());
        const ULONG dstRefsBefore = RefCount(dstCas.Get());
        for (int i = 0; i < 100; ++i) {
            Check(ugevr::StageSpatialUpscale(i & 1, srcEdge.Get(), dstCas.Get(), 0.6f), "steady-state stage");
            ugevr::SpatialUpscaleEvent(i & 1);
            Check(ugevr::GetSpatialUpscalerStatus() == ugevr::SpatialUpscalerOk, "steady-state event ok");
        }
        Check(RefCount(srcEdge.Get()) == srcRefsBefore && RefCount(dstCas.Get()) == dstRefsBefore,
              "zero steady-state COM refcount leaks");
    }

    // Reject invalid inputs cleanly.
    Check(!ugevr::StageSpatialUpscale(-1, srcEdge.Get(), dstCas.Get(), 0.6f), "reject negative slot");
    Check(!ugevr::StageSpatialUpscale(2, srcEdge.Get(), dstCas.Get(), 0.6f), "reject out-of-range slot");
    Check(!ugevr::StageSpatialUpscale(0, srcEdge.Get(), srcEdge.Get(), 0.6f), "reject aliased src/dst");
    Check(!ugevr::StageSpatialUpscale(0, nullptr, dstCas.Get(), 0.6f), "reject null src");
    ugevr::ResetSpatialUpscaler();

    // 6. Single-threaded D3D11 device shutdown safety (matching D3D11HiddenAreaDepthContract).
    {
        ComPtr<ID3D11Device> stDevice;
        ComPtr<ID3D11DeviceContext> stCtx;
        Check(SUCCEEDED(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_WARP, nullptr,
                                          D3D11_CREATE_DEVICE_SINGLETHREADED, nullptr, 0,
                                          D3D11_SDK_VERSION, &stDevice, nullptr, &stCtx)),
              "create single-threaded WARP device");
        auto stSrc = CreateTexture(stDevice.Get(), srcW, srcH, DXGI_FORMAT_R8G8B8A8_UNORM,
                                   D3D11_BIND_SHADER_RESOURCE, edgeInput.data());
        auto stDst = CreateTexture(stDevice.Get(), dstW, dstH, DXGI_FORMAT_R8G8B8A8_UNORM,
                                   D3D11_BIND_RENDER_TARGET);
        const ULONG stSrcRefs = RefCount(stSrc.Get());
        const ULONG stDstRefs = RefCount(stDst.Get());
        Check(ugevr::StageSpatialUpscale(0, stSrc.Get(), stDst.Get(), 0.6f), "stage single-threaded");
        ugevr::SpatialUpscaleEvent(0);
        Check(ugevr::GetSpatialUpscalerStatus() == ugevr::SpatialUpscalerOk, "single-threaded event ok");
        // ResetSpatialUpscaler() must safely preserve single-threaded pipeline COM ownership
        // while clearing staged CPU state.
        ugevr::ResetSpatialUpscaler();
        Check(ugevr::StageSpatialUpscale(0, stSrc.Get(), stDst.Get(), 0.6f), "re-stage after reset");
        ugevr::ClearStagedSpatialUpscale();
        // Consuming an unarmed slot is a harmless no-op.
        ugevr::SpatialUpscaleEvent(0);
        Check(RefCount(stSrc.Get()) == stSrcRefs && RefCount(stDst.Get()) == stDstRefs,
              "single-threaded texture refcounts clean");
    }

    std::puts("D3D11 spatial CAS upscaler WARP contract passed.");
    return 0;
}
