#include "../../src/D3D11HiddenAreaDepth.h"
#include "../../src/HiddenAreaMesh.h"
#include <d3dcompiler.h>
#include <wrl/client.h>
#include <cstdio>
#include <cstdlib>

using Microsoft::WRL::ComPtr;

static void Check(bool ok, const char* operation) {
    if (ok) return;
    std::fprintf(stderr, "%s failed\n", operation);
    std::exit(1);
}

int main() {
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> ctx;
    Check(SUCCEEDED(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_WARP, nullptr, 0, nullptr, 0,
                                    D3D11_SDK_VERSION, &device, nullptr, &ctx)), "create WARP device");
    constexpr UINT size = 16;
    auto texture = [&](DXGI_FORMAT format, UINT binding) {
        const CD3D11_TEXTURE2D_DESC desc(format, size, size, 1, 1, binding,
            binding ? D3D11_USAGE_DEFAULT : D3D11_USAGE_STAGING, binding ? 0 : D3D11_CPU_ACCESS_READ);
        ComPtr<ID3D11Texture2D> result;
        Check(SUCCEEDED(device->CreateTexture2D(&desc, nullptr, &result)), "create texture");
        return result;
    };
    const auto depth = texture(DXGI_FORMAT_D32_FLOAT, D3D11_BIND_DEPTH_STENCIL);
    const auto color = texture(DXGI_FORMAT_R8G8B8A8_UNORM, D3D11_BIND_RENDER_TARGET);
    const auto depthCopy = texture(DXGI_FORMAT_D32_FLOAT, 0);
    const auto colorCopy = texture(DXGI_FORMAT_R8G8B8A8_UNORM, 0);
    ComPtr<ID3D11DepthStencilView> dsv;
    ComPtr<ID3D11RenderTargetView> rtv;
    Check(SUCCEEDED(device->CreateDepthStencilView(depth.Get(), nullptr, &dsv)), "create DSV");
    Check(SUCCEEDED(device->CreateRenderTargetView(color.Get(), nullptr, &rtv)), "create RTV");
    const D3D11_VIEWPORT viewport{0, 0, size, size, 0, 1};
    ctx->RSSetViewports(1, &viewport);
    ctx->OMSetRenderTargets(1, rtv.GetAddressOf(), dsv.Get());

    constexpr char source[] = "float4 VS(float4 p : POSITION) : SV_Position {return p;}\n"
                              "float4 PS() : SV_Target {return 1;}\n";
    auto compile = [&](const char* entry, const char* target) {
        ComPtr<ID3DBlob> blob;
        Check(SUCCEEDED(D3DCompile(source, sizeof(source) - 1, nullptr, nullptr, nullptr, entry, target,
                                   0, 0, &blob, nullptr)), "compile prior shader");
        return blob;
    };
    const auto vsCode = compile("VS", "vs_4_0"), psCode = compile("PS", "ps_4_0");
    ComPtr<ID3D11VertexShader> vs;
    ComPtr<ID3D11PixelShader> ps;
    ComPtr<ID3D11InputLayout> layout;
    ComPtr<ID3D11Buffer> vb;
    ComPtr<ID3D11RasterizerState> rs;
    ComPtr<ID3D11DepthStencilState> ds;
    ComPtr<ID3D11BlendState> bs;
    const D3D11_INPUT_ELEMENT_DESC element{"POSITION", 0, DXGI_FORMAT_R32G32B32A32_FLOAT, 0, 0,
                                        D3D11_INPUT_PER_VERTEX_DATA, 0};
    const CD3D11_BUFFER_DESC buffer(64, D3D11_BIND_VERTEX_BUFFER);
    auto raster = CD3D11_RASTERIZER_DESC(D3D11_DEFAULT);
    raster.ScissorEnable = TRUE;
    const auto depthState = CD3D11_DEPTH_STENCIL_DESC(D3D11_DEFAULT);
    const auto blend = CD3D11_BLEND_DESC(D3D11_DEFAULT);
    Check(SUCCEEDED(device->CreateVertexShader(vsCode->GetBufferPointer(), vsCode->GetBufferSize(), nullptr, &vs)) &&
          SUCCEEDED(device->CreatePixelShader(psCode->GetBufferPointer(), psCode->GetBufferSize(), nullptr, &ps)) &&
          SUCCEEDED(device->CreateInputLayout(&element, 1, vsCode->GetBufferPointer(), vsCode->GetBufferSize(), &layout)) &&
          SUCCEEDED(device->CreateBuffer(&buffer, nullptr, &vb)) &&
          SUCCEEDED(device->CreateRasterizerState(&raster, &rs)) &&
          SUCCEEDED(device->CreateDepthStencilState(&depthState, &ds)) &&
          SUCCEEDED(device->CreateBlendState(&blend, &bs)), "create prior pipeline state");
    constexpr UINT stride = 16, offset = 4, stencil = 23, mask = 0x80;
    constexpr auto topology = D3D11_PRIMITIVE_TOPOLOGY_LINELIST;
    const float factor[]{.25f, .5f, .75f, 1}, clear[]{1, 0, 1, 1};
    ctx->VSSetShader(vs.Get(), nullptr, 0);
    ctx->PSSetShader(ps.Get(), nullptr, 0);
    ctx->IASetInputLayout(layout.Get());
    ctx->IASetVertexBuffers(0, 1, vb.GetAddressOf(), &stride, &offset);
    ctx->IASetPrimitiveTopology(topology);
    ctx->RSSetState(rs.Get());
    ctx->OMSetDepthStencilState(ds.Get(), stencil);
    ctx->OMSetBlendState(bs.Get(), factor, mask);

    for (int eye = 0; eye < 2; ++eye) {
        ugevr::HiddenAreaMesh mesh;
        mesh.Reset();
        const float edge = eye ? 1.0f : -1.0f;
        mesh.xy = {edge, 1, edge / 16, 1, edge, 1.0f / 16};
        for (int reversed = 0; reversed < 2; ++reversed) {
            const int event = eye | (reversed << 1);
            if (eye == 0 && reversed) {
                const auto other = texture(DXGI_FORMAT_R8G8B8A8_UNORM, D3D11_BIND_RENDER_TARGET);
                Check(ugevr::PrepareHiddenAreaDepth(device.Get(), mesh, event, other.Get()), "stage different target");
                ctx->ClearDepthStencilView(dsv.Get(), D3D11_CLEAR_DEPTH, 0.0f, 0);
                ugevr::HiddenAreaDepthEvent(event);
                ctx->CopyResource(depthCopy.Get(), depth.Get());
                D3D11_MAPPED_SUBRESOURCE skipped{};
                Check(SUCCEEDED(ctx->Map(depthCopy.Get(), 0, D3D11_MAP_READ, 0, &skipped)), "map skipped mask");
                Check(*static_cast<const float*>(skipped.pData) == 0.0f, "skip a different bound target");
                ctx->Unmap(depthCopy.Get(), 0);
            }
            Check(ugevr::PrepareHiddenAreaDepth(device.Get(), mesh, event, reversed ? color.Get() : nullptr),
                  "prepare hidden area");
            ctx->ClearDepthStencilView(dsv.Get(), D3D11_CLEAR_DEPTH, reversed ? 0.0f : 1.0f, 0);
            ctx->ClearRenderTargetView(rtv.Get(), clear);
            ugevr::HiddenAreaDepthEvent(event);
            if (eye == 1 && reversed) {
                // Verify zero-COM-call deferred staging acquires device on the render thread cleanly.
                Check(ugevr::PrepareHiddenAreaDepthDeferred(color.Get(), mesh, event), "prepare deferred hidden area");
                ctx->ClearDepthStencilView(dsv.Get(), D3D11_CLEAR_DEPTH, 0.0f, 0);
                ugevr::HiddenAreaDepthEvent(event);
                ugevr::ClearStagedHiddenAreaDepth();
            }

            ComPtr<ID3D11VertexShader> actualVs;
            ComPtr<ID3D11PixelShader> actualPs;
            ComPtr<ID3D11InputLayout> actualLayout;
            ComPtr<ID3D11Buffer> actualVb;
            ComPtr<ID3D11RasterizerState> actualRs;
            ComPtr<ID3D11DepthStencilState> actualDs;
            ComPtr<ID3D11BlendState> actualBs;
            ComPtr<ID3D11DepthStencilView> actualDsv;
            ComPtr<ID3D11RenderTargetView> actualRtv;
            UINT actualStride{}, actualOffset{}, actualStencil{}, actualMask{};
            float actualFactor[4]{};
            D3D11_PRIMITIVE_TOPOLOGY actualTopology{};
            ctx->VSGetShader(&actualVs, nullptr, nullptr);
            ctx->PSGetShader(&actualPs, nullptr, nullptr);
            ctx->IAGetInputLayout(&actualLayout);
            ctx->IAGetVertexBuffers(0, 1, &actualVb, &actualStride, &actualOffset);
            ctx->IAGetPrimitiveTopology(&actualTopology);
            ctx->RSGetState(&actualRs);
            ctx->OMGetDepthStencilState(&actualDs, &actualStencil);
            ctx->OMGetBlendState(&actualBs, actualFactor, &actualMask);
            ctx->OMGetRenderTargets(1, &actualRtv, &actualDsv);
            Check(actualVs.Get() == vs.Get() && actualPs.Get() == ps.Get(), "restore VS and PS");
            Check(actualLayout.Get() == layout.Get() && actualVb.Get() == vb.Get() && actualStride == stride &&
                  actualOffset == offset && actualTopology == topology, "restore IA");
            Check(actualRs.Get() == rs.Get(), "restore rasterizer");
            Check(actualDs.Get() == ds.Get() && actualStencil == stencil, "restore depth and stencil reference");
            Check(actualBs.Get() == bs.Get() && actualMask == mask &&
                  !std::memcmp(actualFactor, factor, sizeof(factor)), "restore blend");
            Check(actualRtv.Get() == rtv.Get() && actualDsv.Get() == dsv.Get(), "preserve attachments");

            ctx->CopyResource(depthCopy.Get(), depth.Get());
            ctx->CopyResource(colorCopy.Get(), color.Get());
            D3D11_MAPPED_SUBRESOURCE depthPixels{}, colorPixels{};
            Check(SUCCEEDED(ctx->Map(depthCopy.Get(), 0, D3D11_MAP_READ, 0, &depthPixels)) &&
                  SUCCEEDED(ctx->Map(colorCopy.Get(), 0, D3D11_MAP_READ, 0, &colorPixels)), "map readback");
            for (UINT y = 0; y < size; ++y) for (UINT x = 0; x < size; ++x) {
                const bool covered = (eye ? size - 1 - x : x) + y < 7;
                const auto* depthRow = static_cast<const BYTE*>(depthPixels.pData) + y * depthPixels.RowPitch;
                const auto* colorRow = static_cast<const BYTE*>(colorPixels.pData) + y * colorPixels.RowPitch;
                const float expected = static_cast<float>(covered ? reversed : 1 - reversed);
                Check(reinterpret_cast<const float*>(depthRow)[x] == expected, "depth triangle coverage");
                Check(reinterpret_cast<const uint32_t*>(colorRow)[x] == 0xffff00ff, "preserve color pixels");
            }
            ctx->Unmap(colorCopy.Get(), 0);
            ctx->Unmap(depthCopy.Get(), 0);
        }
    }
    ugevr::ResetHiddenAreaDepth();

    // Regression (R4 P1 #2): Deferred single-threaded device records singleThreaded on the
    // render thread so ResetHiddenAreaDepth() clears CPU staged state without releasing
    // single-threaded COM objects from the owner thread.
    {
        ComPtr<ID3D11Device> stDevice;
        ComPtr<ID3D11DeviceContext> stCtx;
        Check(SUCCEEDED(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_WARP, nullptr,
            D3D11_CREATE_DEVICE_SINGLETHREADED, nullptr, 0, D3D11_SDK_VERSION,
            &stDevice, nullptr, &stCtx)), "create single-threaded WARP device");
        CD3D11_TEXTURE2D_DESC stColorDesc(DXGI_FORMAT_R8G8B8A8_UNORM, size, size, 1, 1, D3D11_BIND_RENDER_TARGET);
        CD3D11_TEXTURE2D_DESC stDepthDesc(DXGI_FORMAT_D32_FLOAT, size, size, 1, 1, D3D11_BIND_DEPTH_STENCIL);
        ComPtr<ID3D11Texture2D> stColor, stDepth;
        ComPtr<ID3D11RenderTargetView> stRtv;
        ComPtr<ID3D11DepthStencilView> stDsv;
        Check(SUCCEEDED(stDevice->CreateTexture2D(&stColorDesc, nullptr, &stColor)) &&
              SUCCEEDED(stDevice->CreateTexture2D(&stDepthDesc, nullptr, &stDepth)) &&
              SUCCEEDED(stDevice->CreateRenderTargetView(stColor.Get(), nullptr, &stRtv)) &&
              SUCCEEDED(stDevice->CreateDepthStencilView(stDepth.Get(), nullptr, &stDsv)), "create single-threaded views");
        stCtx->OMSetRenderTargets(1, stRtv.GetAddressOf(), stDsv.Get());
        D3D11_VIEWPORT stVp{0, 0, static_cast<float>(size), static_cast<float>(size), 0, 1};
        stCtx->RSSetViewports(1, &stVp);
        ugevr::HiddenAreaMesh stMesh;
        stMesh.xy = {-1.0f, 1.0f, 1.0f, 1.0f, -1.0f, -1.0f};
        stMesh.generation = 99;
        Check(ugevr::PrepareHiddenAreaDepthDeferred(stColor.Get(), stMesh, 0), "prepare deferred single-threaded");
        ugevr::HiddenAreaDepthEvent(0);
        // ResetHiddenAreaDepth() must safely preserve single-threaded pipeline COM ownership while clearing staged CPU data.
        ugevr::ResetHiddenAreaDepth();
        // Verify subsequent ResetHiddenAreaDepth() is safe and subsequent re-staging works.
        Check(ugevr::PrepareHiddenAreaDepthDeferred(stColor.Get(), stMesh, 0), "re-prepare after reset");
        ugevr::ClearStagedHiddenAreaDepth();
    }

    std::puts("D3D11 hidden-area WARP contract passed for both eyes and depth conventions.");
}
