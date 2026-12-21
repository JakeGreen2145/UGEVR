#include "../../src/D3D11DepthMotionCapture.h"
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <d3dcompiler.h>
#include <wrl/client.h>

using Microsoft::WRL::ComPtr;
using namespace ugevr::d3d11;

namespace {

void Check(bool cond, const char* msg) {
    if (!cond) {
        std::fprintf(stderr, "FAIL: %s\n", msg);
        std::exit(1);
    }
}

ULONG RefCount(IUnknown* obj) {
    obj->AddRef();
    return obj->Release();
}

float HalfToFloat(uint16_t h) {
    const uint32_t sign = (h & 0x8000u) << 16;
    const uint32_t exp = (h >> 10) & 0x1Fu;
    const uint32_t mant = h & 0x03FFu;
    uint32_t bits = 0;
    if (exp == 0) {
        bits = sign;
    } else if (exp == 31) {
        bits = sign | 0x7F800000u | (mant << 13);
    } else {
        bits = sign | ((exp + 112u) << 23) | (mant << 13);
    }
    float out = 0.0f;
    std::memcpy(&out, &bits, sizeof(out));
    return out;
}

struct WarpDevice {
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> context;

    WarpDevice() {
        D3D_FEATURE_LEVEL levels[] = {D3D_FEATURE_LEVEL_11_0};
        D3D_FEATURE_LEVEL actual{};
        const HRESULT hr = D3D11CreateDevice(
            nullptr, D3D_DRIVER_TYPE_WARP, nullptr, 0, levels, 1,
            D3D11_SDK_VERSION, &device, &actual, &context);
        Check(SUCCEEDED(hr) && device && context, "Create WARP D3D11 device");
    }
};

void CompileShaders(
    ID3D11Device* device,
    const char* hlsl,
    ComPtr<ID3D11VertexShader>& vs,
    ComPtr<ID3D11PixelShader>& ps) {
    ComPtr<ID3DBlob> vsBlob, psBlob;
    Check(SUCCEEDED(D3DCompile(hlsl, std::strlen(hlsl), nullptr, nullptr, nullptr, "VS", "vs_4_0", 0, 0, &vsBlob, nullptr)), "Compile VS");
    Check(SUCCEEDED(D3DCompile(hlsl, std::strlen(hlsl), nullptr, nullptr, nullptr, "PS", "ps_4_0", 0, 0, &psBlob, nullptr)), "Compile PS");
    Check(SUCCEEDED(device->CreateVertexShader(vsBlob->GetBufferPointer(), vsBlob->GetBufferSize(), nullptr, &vs)), "Create VS");
    Check(SUCCEEDED(device->CreatePixelShader(psBlob->GetBufferPointer(), psBlob->GetBufferSize(), nullptr, &ps)), "Create PS");
}

void TestReverseZPreClearAndMotionVectorCapture() {
    WarpDevice warp;
    constexpr UINT kW = 64, kH = 48;

    // Shaders: scene writes depth=0.75f, motion shader writes RG16F=(0.25f, -0.5f).
    constexpr char sceneHlsl[] = R"(
        float4 VS(uint id : SV_VertexID) : SV_Position {
            uint tri = id % 3;
            float2 p = float2(tri == 1 ? 3.0 : -1.0, tri == 2 ? -3.0 : 1.0);
            return float4(p, 0.75, 1.0);
        }
        float4 PS() : SV_Target { return float4(0.2, 0.4, 0.6, 1.0); }
    )";
    constexpr char mvHlsl[] = R"(
        float4 VS(uint id : SV_VertexID) : SV_Position {
            float2 p = float2(id == 1 ? 3.0 : -1.0, id == 2 ? -3.0 : 1.0);
            return float4(p, 1.0, 1.0);
        }
        float2 PS() : SV_Target { return float2(0.25, -0.5); }
    )";
    ComPtr<ID3D11VertexShader> sceneVs, mvVs;
    ComPtr<ID3D11PixelShader> scenePs, mvPs;
    CompileShaders(warp.device.Get(), sceneHlsl, sceneVs, scenePs);
    CompileShaders(warp.device.Get(), mvHlsl, mvVs, mvPs);

    // 1. Shadow map (128x128 square D32F)
    D3D11_TEXTURE2D_DESC shadowDesc{128, 128, 1, 1, DXGI_FORMAT_R32_TYPELESS, {1, 0},
        D3D11_USAGE_DEFAULT, D3D11_BIND_DEPTH_STENCIL | D3D11_BIND_SHADER_RESOURCE, 0, 0};
    ComPtr<ID3D11Texture2D> shadowTex;
    ComPtr<ID3D11DepthStencilView> shadowDsv;
    Check(SUCCEEDED(warp.device->CreateTexture2D(&shadowDesc, nullptr, &shadowTex)), "shadowTex");
    D3D11_DEPTH_STENCIL_VIEW_DESC dsv32{};
    dsv32.Format = DXGI_FORMAT_D32_FLOAT;
    dsv32.ViewDimension = D3D11_DSV_DIMENSION_TEXTURE2D;
    Check(SUCCEEDED(warp.device->CreateDepthStencilView(shadowTex.Get(), &dsv32, &shadowDsv)), "shadowDsv");

    // 2. Scene color + reverse-Z D32F depth + RG16F motion vectors
    D3D11_TEXTURE2D_DESC colorDesc{kW, kH, 1, 1, DXGI_FORMAT_R8G8B8A8_UNORM, {1, 0},
        D3D11_USAGE_DEFAULT, D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE, 0, 0};
    D3D11_TEXTURE2D_DESC depthDesc{kW, kH, 1, 1, DXGI_FORMAT_R32_TYPELESS, {1, 0},
        D3D11_USAGE_DEFAULT, D3D11_BIND_DEPTH_STENCIL | D3D11_BIND_SHADER_RESOURCE, 0, 0};
    D3D11_TEXTURE2D_DESC mvDesc{kW, kH, 1, 1, DXGI_FORMAT_R16G16_FLOAT, {1, 0},
        D3D11_USAGE_DEFAULT, D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE, 0, 0};

    ComPtr<ID3D11Texture2D> colorTex, depthTex, mvTex;
    ComPtr<ID3D11RenderTargetView> colorRtv, mvRtv;
    ComPtr<ID3D11DepthStencilView> depthDsv;
    Check(SUCCEEDED(warp.device->CreateTexture2D(&colorDesc, nullptr, &colorTex)), "colorTex");
    Check(SUCCEEDED(warp.device->CreateTexture2D(&depthDesc, nullptr, &depthTex)), "depthTex");
    Check(SUCCEEDED(warp.device->CreateTexture2D(&mvDesc, nullptr, &mvTex)), "mvTex");
    Check(SUCCEEDED(warp.device->CreateRenderTargetView(colorTex.Get(), nullptr, &colorRtv)), "colorRtv");
    Check(SUCCEEDED(warp.device->CreateRenderTargetView(mvTex.Get(), nullptr, &mvRtv)), "mvRtv");
    Check(SUCCEEDED(warp.device->CreateDepthStencilView(depthTex.Get(), &dsv32, &depthDsv)), "depthDsv");

    D3D11_DEPTH_STENCIL_DESC revStateDesc{};
    revStateDesc.DepthEnable = TRUE;
    revStateDesc.DepthWriteMask = D3D11_DEPTH_WRITE_MASK_ALL;
    revStateDesc.DepthFunc = D3D11_COMPARISON_GREATER_EQUAL;
    ComPtr<ID3D11DepthStencilState> revState;
    Check(SUCCEEDED(warp.device->CreateDepthStencilState(&revStateDesc, &revState)), "revState");

    D3D11_DEPTH_STENCIL_DESC noWriteDesc{};
    noWriteDesc.DepthEnable = FALSE;
    noWriteDesc.DepthWriteMask = D3D11_DEPTH_WRITE_MASK_ZERO;
    ComPtr<ID3D11DepthStencilState> noWriteState;
    Check(SUCCEEDED(warp.device->CreateDepthStencilState(&noWriteDesc, &noWriteState)), "noWriteState");

    const ULONG depthRefsBefore = RefCount(depthTex.Get());
    const ULONG mvRefsBefore = RefCount(mvTex.Get());

    DepthMotionCaptureConfig cfg{};
    cfg.expectedWidth = kW;
    cfg.expectedHeight = kH;
    cfg.minSceneDimension = 32;
    cfg.minSceneDrawCalls = 2;
    D3D11DepthMotionCapture capture(warp.device.Get(), cfg);

    capture.BeginEye(1, 0);

    // Pass 1: Shadow map (must be ignored)
    D3D11_VIEWPORT shadowVp{0, 0, 128, 128, 0, 1};
    warp.context->RSSetViewports(1, &shadowVp);
    capture.OnClearDepthStencilView(warp.context.Get(), shadowDsv.Get(), D3D11_CLEAR_DEPTH, 0.0f);
    warp.context->ClearDepthStencilView(shadowDsv.Get(), D3D11_CLEAR_DEPTH, 0.0f, 0);
    capture.OnOMSetRenderTargets(warp.context.Get(), 0, nullptr, shadowDsv.Get());
    warp.context->OMSetRenderTargets(0, nullptr, shadowDsv.Get());
    capture.OnOMSetDepthStencilState(revState.Get());
    warp.context->OMSetDepthStencilState(revState.Get(), 0);
    warp.context->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
    warp.context->VSSetShader(sceneVs.Get(), nullptr, 0);
    warp.context->PSSetShader(nullptr, nullptr, 0);
    for (int i = 0; i < 6; ++i) {
        capture.OnDraw(warp.context.Get(), 12, 1);
        warp.context->Draw(12, 0);
    }

    // Pass 2: Scene opaque (reverse-Z, depth=0.75)
    D3D11_VIEWPORT eyeVp{0, 0, static_cast<float>(kW), static_cast<float>(kH), 0, 1};
    warp.context->RSSetViewports(1, &eyeVp);
    capture.OnClearDepthStencilView(warp.context.Get(), depthDsv.Get(), D3D11_CLEAR_DEPTH, 0.0f);
    warp.context->ClearDepthStencilView(depthDsv.Get(), D3D11_CLEAR_DEPTH, 0.0f, 0);
    ID3D11RenderTargetView* sceneRtvs[] = {colorRtv.Get()};
    capture.OnOMSetRenderTargets(warp.context.Get(), 1, sceneRtvs, depthDsv.Get());
    warp.context->OMSetRenderTargets(1, sceneRtvs, depthDsv.Get());
    warp.context->VSSetShader(sceneVs.Get(), nullptr, 0);
    warp.context->PSSetShader(scenePs.Get(), nullptr, 0);
    for (int i = 0; i < 3; ++i) {
        capture.OnDraw(warp.context.Get(), 9, 1);
        warp.context->Draw(9, 0);
    }

    // Pass 3: Motion vectors (RG16F paired with scene depth, depth-write disabled)
    ID3D11RenderTargetView* mvRtvs[] = {mvRtv.Get()};
    capture.OnOMSetRenderTargets(warp.context.Get(), 1, mvRtvs, depthDsv.Get());
    warp.context->OMSetRenderTargets(1, mvRtvs, depthDsv.Get());
    capture.OnOMSetDepthStencilState(noWriteState.Get());
    warp.context->OMSetDepthStencilState(noWriteState.Get(), 0);
    warp.context->VSSetShader(mvVs.Get(), nullptr, 0);
    warp.context->PSSetShader(mvPs.Get(), nullptr, 0);
    capture.OnDraw(warp.context.Get(), 3, 1);
    warp.context->Draw(3, 0);

    // Pass 4: UI overlay clears scene depth to 0.0f (capture MUST snapshot depth BEFORE this clear!)
    capture.OnClearDepthStencilView(warp.context.Get(), depthDsv.Get(), D3D11_CLEAR_DEPTH, 0.0f);
    warp.context->ClearDepthStencilView(depthDsv.Get(), D3D11_CLEAR_DEPTH, 0.0f, 0);

    auto snap = capture.EndEye(warp.context.Get());
    Check(snap.HasDepth(), "Depth snapshot captured");
    Check(snap.HasMotionVectors(), "Motion vector snapshot captured");
    Check(snap.depthReversedZ, "Reverse-Z detected");
    Check(snap.depthCapturedBeforeClear, "Depth captured BEFORE UI clear");
    Check(snap.depthDesc.Width == kW && snap.depthDesc.Height == kH, "Depth dimensions match eye");
    Check(snap.motionDesc.Format == DXGI_FORMAT_R16G16_FLOAT, "Motion vector format RG16F");

    // Read back captured depth snapshot -> must be 0.75f (NOT 0.0f from the UI clear!).
    D3D11_TEXTURE2D_DESC depthStageDesc = snap.depthDesc;
    depthStageDesc.Usage = D3D11_USAGE_STAGING;
    depthStageDesc.BindFlags = 0;
    depthStageDesc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    ComPtr<ID3D11Texture2D> depthStage;
    Check(SUCCEEDED(warp.device->CreateTexture2D(&depthStageDesc, nullptr, &depthStage)), "depthStage");
    warp.context->CopyResource(depthStage.Get(), snap.depthTexture.Get());
    D3D11_MAPPED_SUBRESOURCE dMap{};
    Check(SUCCEEDED(warp.context->Map(depthStage.Get(), 0, D3D11_MAP_READ, 0, &dMap)), "Map depthStage");
    const auto* depthRow = reinterpret_cast<const float*>(static_cast<const BYTE*>(dMap.pData) + (kH / 2) * dMap.RowPitch);
    const float sampledDepth = depthRow[kW / 2];
    warp.context->Unmap(depthStage.Get(), 0);
    Check(std::fabs(sampledDepth - 0.75f) < 1e-4f, "Captured depth pixel equals 0.75f despite subsequent UI clear");

    // Verify original depthTex really WAS cleared to 0.0f (proving snapshot isolation!).
    warp.context->CopyResource(depthStage.Get(), depthTex.Get());
    Check(SUCCEEDED(warp.context->Map(depthStage.Get(), 0, D3D11_MAP_READ, 0, &dMap)), "Map cleared depthTex");
    const auto* clearedRow = reinterpret_cast<const float*>(static_cast<const BYTE*>(dMap.pData) + (kH / 2) * dMap.RowPitch);
    const float clearedVal = clearedRow[kW / 2];
    warp.context->Unmap(depthStage.Get(), 0);
    Check(std::fabs(clearedVal - 0.0f) < 1e-4f, "Original depth texture was indeed cleared to 0.0f");

    // Read back captured motion vector snapshot -> must be (0.25f, -0.5f).
    D3D11_TEXTURE2D_DESC mvStageDesc = snap.motionDesc;
    mvStageDesc.Usage = D3D11_USAGE_STAGING;
    mvStageDesc.BindFlags = 0;
    mvStageDesc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    ComPtr<ID3D11Texture2D> mvStage;
    Check(SUCCEEDED(warp.device->CreateTexture2D(&mvStageDesc, nullptr, &mvStage)), "mvStage");
    warp.context->CopyResource(mvStage.Get(), snap.motionVectorTexture.Get());
    D3D11_MAPPED_SUBRESOURCE mvMap{};
    Check(SUCCEEDED(warp.context->Map(mvStage.Get(), 0, D3D11_MAP_READ, 0, &mvMap)), "Map mvStage");
    const auto* mvRow = reinterpret_cast<const uint16_t*>(static_cast<const BYTE*>(mvMap.pData) + (kH / 2) * mvMap.RowPitch);
    const float vx = HalfToFloat(mvRow[(kW / 2) * 2 + 0]);
    const float vy = HalfToFloat(mvRow[(kW / 2) * 2 + 1]);
    warp.context->Unmap(mvStage.Get(), 0);
    Check(std::fabs(vx - 0.25f) < 1e-3f && std::fabs(vy - (-0.5f)) < 1e-3f, "Captured motion vector pixel equals (0.25, -0.5)");

    // Release context bindings and verify zero COM reference leaks on Unity's textures.
    warp.context->ClearState();
    warp.context->Flush();
    snap = {};
    capture.Reset();
    Check(RefCount(depthTex.Get()) == depthRefsBefore, "Zero COM ref leaks on depthTex");
    Check(RefCount(mvTex.Get()) == mvRefsBefore, "Zero COM ref leaks on mvTex");
}

void TestForwardZD24EndEyeCapture() {
    WarpDevice warp;
    constexpr UINT kW = 48, kH = 32;

    constexpr char hlsl[] = R"(
        float4 VS(uint id : SV_VertexID) : SV_Position {
            uint tri = id % 3;
            float2 p = float2(tri == 1 ? 3.0 : -1.0, tri == 2 ? -3.0 : 1.0);
            return float4(p, 0.25, 1.0);
        }
        float4 PS() : SV_Target { return float4(1, 1, 1, 1); }
    )";
    ComPtr<ID3D11VertexShader> vs;
    ComPtr<ID3D11PixelShader> ps;
    CompileShaders(warp.device.Get(), hlsl, vs, ps);

    D3D11_TEXTURE2D_DESC colorDesc{kW, kH, 1, 1, DXGI_FORMAT_R8G8B8A8_UNORM, {1, 0},
        D3D11_USAGE_DEFAULT, D3D11_BIND_RENDER_TARGET, 0, 0};
    D3D11_TEXTURE2D_DESC depthDesc{kW, kH, 1, 1, DXGI_FORMAT_R24G8_TYPELESS, {1, 0},
        D3D11_USAGE_DEFAULT, D3D11_BIND_DEPTH_STENCIL | D3D11_BIND_SHADER_RESOURCE, 0, 0};
    ComPtr<ID3D11Texture2D> colorTex, depthTex;
    ComPtr<ID3D11RenderTargetView> colorRtv;
    ComPtr<ID3D11DepthStencilView> depthDsv;
    Check(SUCCEEDED(warp.device->CreateTexture2D(&colorDesc, nullptr, &colorTex)), "fwd colorTex");
    Check(SUCCEEDED(warp.device->CreateTexture2D(&depthDesc, nullptr, &depthTex)), "fwd depthTex");
    Check(SUCCEEDED(warp.device->CreateRenderTargetView(colorTex.Get(), nullptr, &colorRtv)), "fwd colorRtv");
    D3D11_DEPTH_STENCIL_VIEW_DESC dsv24{};
    dsv24.Format = DXGI_FORMAT_D24_UNORM_S8_UINT;
    dsv24.ViewDimension = D3D11_DSV_DIMENSION_TEXTURE2D;
    Check(SUCCEEDED(warp.device->CreateDepthStencilView(depthTex.Get(), &dsv24, &depthDsv)), "fwd depthDsv");

    D3D11_DEPTH_STENCIL_DESC fwdStateDesc{};
    fwdStateDesc.DepthEnable = TRUE;
    fwdStateDesc.DepthWriteMask = D3D11_DEPTH_WRITE_MASK_ALL;
    fwdStateDesc.DepthFunc = D3D11_COMPARISON_LESS_EQUAL;
    ComPtr<ID3D11DepthStencilState> fwdState;
    Check(SUCCEEDED(warp.device->CreateDepthStencilState(&fwdStateDesc, &fwdState)), "fwdState");

    DepthMotionCaptureConfig cfg{};
    cfg.expectedWidth = kW;
    cfg.expectedHeight = kH;
    cfg.minSceneDimension = 32;
    cfg.minSceneDrawCalls = 2;
    D3D11DepthMotionCapture capture(warp.device.Get(), cfg);

    capture.BeginEye(2, 1);
    D3D11_VIEWPORT vp{0, 0, static_cast<float>(kW), static_cast<float>(kH), 0, 1};
    warp.context->RSSetViewports(1, &vp);
    capture.OnClearDepthStencilView(warp.context.Get(), depthDsv.Get(), D3D11_CLEAR_DEPTH, 1.0f);
    warp.context->ClearDepthStencilView(depthDsv.Get(), D3D11_CLEAR_DEPTH, 1.0f, 0);
    ID3D11RenderTargetView* rtvs[] = {colorRtv.Get()};
    capture.OnOMSetRenderTargets(warp.context.Get(), 1, rtvs, depthDsv.Get());
    warp.context->OMSetRenderTargets(1, rtvs, depthDsv.Get());
    capture.OnOMSetDepthStencilState(fwdState.Get());
    warp.context->OMSetDepthStencilState(fwdState.Get(), 0);
    warp.context->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
    warp.context->VSSetShader(vs.Get(), nullptr, 0);
    warp.context->PSSetShader(ps.Get(), nullptr, 0);
    for (int i = 0; i < 2; ++i) {
        capture.OnDraw(warp.context.Get(), 9, 1);
        warp.context->Draw(9, 0);
    }

    auto snap = capture.EndEye(warp.context.Get());
    Check(snap.HasDepth(), "Forward-Z D24S8 snapshot captured at EndEye");
    Check(!snap.depthReversedZ, "Forward-Z convention detected");
    Check(!snap.depthCapturedBeforeClear, "No early pre-clear snapshot needed");

    D3D11_TEXTURE2D_DESC stageDesc = snap.depthDesc;
    stageDesc.Usage = D3D11_USAGE_STAGING;
    stageDesc.BindFlags = 0;
    stageDesc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    ComPtr<ID3D11Texture2D> stage;
    Check(SUCCEEDED(warp.device->CreateTexture2D(&stageDesc, nullptr, &stage)), "fwd stage");
    warp.context->CopyResource(stage.Get(), snap.depthTexture.Get());
    D3D11_MAPPED_SUBRESOURCE map{};
    Check(SUCCEEDED(warp.context->Map(stage.Get(), 0, D3D11_MAP_READ, 0, &map)), "Map fwd stage");
    const auto* row = reinterpret_cast<const uint32_t*>(static_cast<const BYTE*>(map.pData) + (kH / 2) * map.RowPitch);
    const double d24 = (row[kW / 2] & 0x00FFFFFFu) / 16777215.0;
    warp.context->Unmap(stage.Get(), 0);
    Check(std::fabs(d24 - 0.25) < 1e-4, "Captured D24S8 pixel equals 0.25");
}

void TestReleasedSourceBeforeEndEyeAndSubresourceSlice() {
    WarpDevice warp;
    constexpr UINT kBaseW = 64, kBaseH = 48;
    constexpr UINT kMipW = 32, kMipH = 24;

    // 1. Source-released-before-EndEye regression + non-zero mip/array-slice selection:
    //    2-slice, 2-mip Texture2DArray where slice 0 mip 0 is cleared to 0.1f (sentinel),
    //    and slice 1 mip 1 (32x24) is the bound DSV/RTV cleared/rendered to 0.875f depth
    //    and (0.5f, 0.75f) motion vectors.
    D3D11_TEXTURE2D_DESC colorDesc{kMipW, kMipH, 1, 1, DXGI_FORMAT_R8G8B8A8_UNORM, {1, 0},
        D3D11_USAGE_DEFAULT, D3D11_BIND_RENDER_TARGET, 0, 0};
    D3D11_TEXTURE2D_DESC depthArrDesc{kBaseW, kBaseH, 2, 2, DXGI_FORMAT_R32_TYPELESS, {1, 0},
        D3D11_USAGE_DEFAULT, D3D11_BIND_DEPTH_STENCIL | D3D11_BIND_SHADER_RESOURCE, 0, 0};
    D3D11_TEXTURE2D_DESC mvArrDesc{kBaseW, kBaseH, 2, 2, DXGI_FORMAT_R16G16_FLOAT, {1, 0},
        D3D11_USAGE_DEFAULT, D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE, 0, 0};

    ComPtr<ID3D11Texture2D> colorTex, depthArr, mvArr;
    ComPtr<ID3D11RenderTargetView> colorRtv, mvSlice0Mip0Rtv, mvSlice1Mip1Rtv;
    ComPtr<ID3D11DepthStencilView> depthSlice0Mip0Dsv, depthSlice1Mip1Dsv;
    Check(SUCCEEDED(warp.device->CreateTexture2D(&colorDesc, nullptr, &colorTex)), "sub colorTex");
    Check(SUCCEEDED(warp.device->CreateTexture2D(&depthArrDesc, nullptr, &depthArr)), "sub depthArr");
    Check(SUCCEEDED(warp.device->CreateTexture2D(&mvArrDesc, nullptr, &mvArr)), "sub mvArr");
    Check(SUCCEEDED(warp.device->CreateRenderTargetView(colorTex.Get(), nullptr, &colorRtv)), "sub colorRtv");

    D3D11_DEPTH_STENCIL_VIEW_DESC dsv0{};
    dsv0.Format = DXGI_FORMAT_D32_FLOAT;
    dsv0.ViewDimension = D3D11_DSV_DIMENSION_TEXTURE2DARRAY;
    dsv0.Texture2DArray = {0, 0, 1};
    D3D11_DEPTH_STENCIL_VIEW_DESC dsv1 = dsv0;
    dsv1.Texture2DArray = {1, 1, 1}; // mip 1, slice 1
    Check(SUCCEEDED(warp.device->CreateDepthStencilView(depthArr.Get(), &dsv0, &depthSlice0Mip0Dsv)), "dsv0");
    Check(SUCCEEDED(warp.device->CreateDepthStencilView(depthArr.Get(), &dsv1, &depthSlice1Mip1Dsv)), "dsv1");

    D3D11_RENDER_TARGET_VIEW_DESC rtv0{};
    rtv0.Format = DXGI_FORMAT_R16G16_FLOAT;
    rtv0.ViewDimension = D3D11_RTV_DIMENSION_TEXTURE2DARRAY;
    rtv0.Texture2DArray = {0, 0, 1};
    D3D11_RENDER_TARGET_VIEW_DESC rtv1 = rtv0;
    rtv1.Texture2DArray = {1, 1, 1}; // mip 1, slice 1
    Check(SUCCEEDED(warp.device->CreateRenderTargetView(mvArr.Get(), &rtv0, &mvSlice0Mip0Rtv)), "rtv0");
    Check(SUCCEEDED(warp.device->CreateRenderTargetView(mvArr.Get(), &rtv1, &mvSlice1Mip1Rtv)), "rtv1");

    // Paint sentinel values into slice 0 mip 0 so copying mip 0 / slice 0 would fail loudly.
    warp.context->ClearDepthStencilView(depthSlice0Mip0Dsv.Get(), D3D11_CLEAR_DEPTH, 0.1f, 0);
    const float sentinelMv[4] = {-0.75f, 0.125f, 0.0f, 0.0f};
    warp.context->ClearRenderTargetView(mvSlice0Mip0Rtv.Get(), sentinelMv);

    // Paint target values into slice 1 mip 1 (32x24).
    warp.context->ClearDepthStencilView(depthSlice1Mip1Dsv.Get(), D3D11_CLEAR_DEPTH, 0.875f, 0);
    const float targetMv[4] = {0.5f, 0.75f, 0.0f, 0.0f};
    warp.context->ClearRenderTargetView(mvSlice1Mip1Rtv.Get(), targetMv);

    DepthMotionCaptureConfig cfg{};
    cfg.expectedWidth = kMipW;
    cfg.expectedHeight = kMipH;
    cfg.minSceneDimension = 16;
    cfg.minSceneDrawCalls = 2;
    D3D11DepthMotionCapture capture(warp.device.Get(), cfg);

    capture.BeginEye(3, 0);
    ID3D11RenderTargetView* sceneRtvs[] = {colorRtv.Get()};
    capture.OnOMSetRenderTargets(warp.context.Get(), 1, sceneRtvs, depthSlice1Mip1Dsv.Get());
    for (int i = 0; i < 3; ++i) capture.OnDraw(warp.context.Get(), 12, 1);

    ID3D11RenderTargetView* mvRtvs[] = {mvSlice1Mip1Rtv.Get()};
    capture.OnOMSetRenderTargets(warp.context.Get(), 1, mvRtvs, depthSlice1Mip1Dsv.Get());
    capture.OnDraw(warp.context.Get(), 3, 1);

    // Unbind and RELEASE the owner's last references to depthArr and mvArr BEFORE EndEye()!
    // Capture must have retained ComPtr references for the current eye and must not UAF.
    capture.OnOMSetRenderTargets(warp.context.Get(), 0, nullptr, nullptr);
    depthSlice0Mip0Dsv.Reset();
    depthSlice1Mip1Dsv.Reset();
    mvSlice0Mip0Rtv.Reset();
    mvSlice1Mip1Rtv.Reset();
    depthArr.Reset();
    mvArr.Reset();

    auto snap = capture.EndEye(warp.context.Get());
    Check(snap.HasDepth() && snap.HasMotionVectors(), "Captured after owner released textures before EndEye");
    Check(snap.depthDesc.Width == kMipW && snap.depthDesc.Height == kMipH, "Snapshot depth matches mip 1 dims (32x24)");
    Check(snap.depthSubresource.mipSlice == 1 && snap.depthSubresource.firstArraySlice == 1, "Exact depth subresource metadata");
    Check(snap.motionDesc.Width == kMipW && snap.motionDesc.Height == kMipH, "Snapshot motion matches mip 1 dims (32x24)");
    Check(snap.motionSubresource.mipSlice == 1 && snap.motionSubresource.firstArraySlice == 1, "Exact motion subresource metadata");

    // Readback depth snapshot -> must be 0.875f (slice 1 mip 1), NOT 0.1f (slice 0 mip 0).
    D3D11_TEXTURE2D_DESC dStageDesc = snap.depthDesc;
    dStageDesc.Usage = D3D11_USAGE_STAGING;
    dStageDesc.BindFlags = 0;
    dStageDesc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    ComPtr<ID3D11Texture2D> dStage;
    Check(SUCCEEDED(warp.device->CreateTexture2D(&dStageDesc, nullptr, &dStage)), "sub dStage");
    warp.context->CopyResource(dStage.Get(), snap.depthTexture.Get());
    D3D11_MAPPED_SUBRESOURCE dMap{};
    Check(SUCCEEDED(warp.context->Map(dStage.Get(), 0, D3D11_MAP_READ, 0, &dMap)), "Map sub dStage");
    const auto* dRow = reinterpret_cast<const float*>(static_cast<const BYTE*>(dMap.pData) + (kMipH / 2) * dMap.RowPitch);
    Check(std::fabs(dRow[kMipW / 2] - 0.875f) < 1e-4f, "Copied exact slice 1 mip 1 depth (0.875f)");
    warp.context->Unmap(dStage.Get(), 0);

    // Readback motion snapshot -> must be (0.5f, 0.75f), NOT (-0.75f, 0.125f).
    D3D11_TEXTURE2D_DESC mStageDesc = snap.motionDesc;
    mStageDesc.Usage = D3D11_USAGE_STAGING;
    mStageDesc.BindFlags = 0;
    mStageDesc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    ComPtr<ID3D11Texture2D> mStage;
    Check(SUCCEEDED(warp.device->CreateTexture2D(&mStageDesc, nullptr, &mStage)), "sub mStage");
    warp.context->CopyResource(mStage.Get(), snap.motionVectorTexture.Get());
    D3D11_MAPPED_SUBRESOURCE mMap{};
    Check(SUCCEEDED(warp.context->Map(mStage.Get(), 0, D3D11_MAP_READ, 0, &mMap)), "Map sub mStage");
    const auto* mRow = reinterpret_cast<const uint16_t*>(static_cast<const BYTE*>(mMap.pData) + (kMipH / 2) * mMap.RowPitch);
    const float vx = HalfToFloat(mRow[(kMipW / 2) * 2 + 0]);
    const float vy = HalfToFloat(mRow[(kMipW / 2) * 2 + 1]);
    warp.context->Unmap(mStage.Get(), 0);
    Check(std::fabs(vx - 0.5f) < 1e-3f && std::fabs(vy - 0.75f) < 1e-3f, "Copied exact slice 1 mip 1 motion (0.5, 0.75)");
}

} // namespace

int main() {
    TestReverseZPreClearAndMotionVectorCapture();
    TestForwardZD24EndEyeCapture();
    TestReleasedSourceBeforeEndEyeAndSubresourceSlice();
    std::printf("D3D11DepthMotionCaptureContract: ALL PASSED\n");
    return 0;
}
