#include "../../src/OpenXrDepthSpaceWarpHandoff.h"
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <wrl/client.h>

using Microsoft::WRL::ComPtr;
using namespace ugevr::openxr;
using namespace ugevr::depth;

namespace {

void Check(bool cond, const char* msg) {
    if (!cond) {
        std::fprintf(stderr, "FAIL: %s\n", msg);
        std::exit(1);
    }
}

float HalfToFloat(uint16_t h) {
    const uint32_t sign = (h & 0x8000u) << 16;
    const uint32_t exp = (h >> 10) & 0x1Fu;
    const uint32_t mant = h & 0x03FFu;
    uint32_t bits = 0;
    if (exp == 0) bits = sign;
    else if (exp == 31) bits = sign | 0x7F800000u | (mant << 13);
    else bits = sign | ((exp + 112u) << 23) | (mant << 13);
    float out = 0.0f;
    std::memcpy(&out, &bits, sizeof(out));
    return out;
}

ULONG RefCount(IUnknown* obj) {
    obj->AddRef();
    return obj->Release();
}

void TestWarpSpaceWarpConversionAndOpenXrChaining() {
    D3D_FEATURE_LEVEL levels[] = {D3D_FEATURE_LEVEL_11_0};
    D3D_FEATURE_LEVEL actual{};
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> ctx;
    Check(SUCCEEDED(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_WARP, nullptr, 0, levels, 1,
                                      D3D11_SDK_VERSION, &device, &actual, &ctx)), "WARP D3D11 device");

    constexpr UINT kW = 32, kH = 24;

    D3D11_TEXTURE2D_DESC mvDesc{kW, kH, 1, 1, DXGI_FORMAT_R16G16_FLOAT, {1, 0},
        D3D11_USAGE_DEFAULT, D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE, 0, 0};
    D3D11_TEXTURE2D_DESC depthDesc{kW, kH, 1, 1, DXGI_FORMAT_R32_TYPELESS, {1, 0},
        D3D11_USAGE_DEFAULT, D3D11_BIND_DEPTH_STENCIL, 0, 0};
    D3D11_TEXTURE2D_DESC swDesc{kW, kH, 1, 2, DXGI_FORMAT_R16G16B16A16_FLOAT, {1, 0},
        D3D11_USAGE_DEFAULT, D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE, 0, 0};

    ComPtr<ID3D11Texture2D> mvTex, currDepth, prevDepth, swArray;
    ComPtr<ID3D11RenderTargetView> mvRtv;
    ComPtr<ID3D11DepthStencilView> currDsv, prevDsv;
    Check(SUCCEEDED(device->CreateTexture2D(&mvDesc, nullptr, &mvTex)), "mvTex");
    Check(SUCCEEDED(device->CreateTexture2D(&depthDesc, nullptr, &currDepth)), "currDepth");
    Check(SUCCEEDED(device->CreateTexture2D(&depthDesc, nullptr, &prevDepth)), "prevDepth");
    Check(SUCCEEDED(device->CreateTexture2D(&swDesc, nullptr, &swArray)), "swArray");

    Check(SUCCEEDED(device->CreateRenderTargetView(mvTex.Get(), nullptr, &mvRtv)), "mvRtv");
    D3D11_DEPTH_STENCIL_VIEW_DESC dsvDesc{};
    dsvDesc.Format = DXGI_FORMAT_D32_FLOAT;
    dsvDesc.ViewDimension = D3D11_DSV_DIMENSION_TEXTURE2D;
    Check(SUCCEEDED(device->CreateDepthStencilView(currDepth.Get(), &dsvDesc, &currDsv)), "currDsv");
    Check(SUCCEEDED(device->CreateDepthStencilView(prevDepth.Get(), &dsvDesc, &prevDsv)), "prevDsv");

    // Paint Unity screen-UV motion = (0.125, -0.25), currDepth = 0.75, prevDepth = 0.65 (|dz| = 0.10 <= 0.15).
    const float mvVal[4] = {0.125f, -0.25f, 0.0f, 0.0f};
    ctx->ClearRenderTargetView(mvRtv.Get(), mvVal);
    ctx->ClearDepthStencilView(currDsv.Get(), D3D11_CLEAR_DEPTH, 0.75f, 0);
    ctx->ClearDepthStencilView(prevDsv.Get(), D3D11_CLEAR_DEPTH, 0.65f, 0);

    // Set a sentinel Unity viewport on the immediate context to prove deferred execution restores it!
    D3D11_VIEWPORT unityVp{3.0f, 5.0f, 11.0f, 7.0f, 0.0f, 1.0f};
    ctx->RSSetViewports(1, &unityVp);

    const ULONG mvRefsBefore = RefCount(mvTex.Get());
    const ULONG depthRefsBefore = RefCount(currDepth.Get());

    D3D11SpaceWarpMotionConverter converter;
    Check(converter.Initialize(device.Get()), "Converter Initialize");

    // 1. Default fail-closed: even with prevDepth provided, if hasVerifiedSameSurfaceDepthHistory
    //    is false (default), converter MUST set outFrameSkip=true and NOT claim SpaceWarpRgba16F!
    MotionVectorCaptureDescriptor mvUnverified{};
    bool unverifiedSkip = false;
    SpaceWarpConvertOptions opts{}; // hasVerifiedSameSurfaceDepthHistory == false by default
    Check(converter.Convert(device.Get(), ctx.Get(), mvTex.Get(), currDepth.Get(), prevDepth.Get(),
                            swArray.Get(), 0, opts, mvUnverified, unverifiedSkip),
          "Unverified history convert succeeds in fail-closed mode");
    Check(unverifiedSkip, "Unverified depth history sets outFrameSkip=true");
    Check(mvUnverified.encoding == MotionVectorEncoding::Unknown && !IsSpaceWarpCompatibleMotion(mvUnverified),
          "Unverified depth history does NOT claim SpaceWarpRgba16F");

    // 1b. Missing prevDepth with verified flag still fails closed (outFrameSkip=true, Unknown).
    opts.hasVerifiedSameSurfaceDepthHistory = true;
    MotionVectorCaptureDescriptor mvFirst{};
    bool firstSkip = false;
    Check(converter.Convert(device.Get(), ctx.Get(), mvTex.Get(), currDepth.Get(), nullptr,
                            swArray.Get(), 0, opts, mvFirst, firstSkip), "First-frame convert without prevDepth");
    Check(firstSkip, "First frame without prevDepth signals frameSkip=true");
    Check(!IsSpaceWarpCompatibleMotion(mvFirst), "First frame without prevDepth does not claim SpaceWarpRgba16F");

    // 2. Verified continuous same-surface depth history -> computes exact RGB NDC delta (0.25, 0.50, 0.10, 0.0) on slice 1!
    MotionVectorCaptureDescriptor mvSecond{};
    bool secondSkip = true;
    Check(converter.Convert(device.Get(), ctx.Get(), mvTex.Get(), currDepth.Get(), prevDepth.Get(),
                            swArray.Get(), 1, opts, mvSecond, secondSkip), "Second-frame convert with verified prevDepth");
    Check(!secondSkip, "Verified depth history signals frameSkip=false");
    Check(IsSpaceWarpCompatibleMotion(mvSecond), "Verified converted descriptor is SpaceWarp-compatible");

    // Verify Unity immediate-context viewport was restored untouched!
    UINT vpCount = 1;
    D3D11_VIEWPORT restoredVp{};
    ctx->RSGetViewports(&vpCount, &restoredVp);
    Check(vpCount == 1 && restoredVp.TopLeftX == 3.0f && restoredVp.Width == 11.0f,
          "Unity immediate-context viewport restored after deferred conversion");

    // Readback slice 1 RGBA16F pixel on CPU -> must be (0.25, 0.50, 0.10, 0.0)!
    auto readCenterRgba = [&](UINT slice, float out[4]) {
        D3D11_TEXTURE2D_DESC stageDesc = swDesc;
        stageDesc.ArraySize = 1;
        stageDesc.Usage = D3D11_USAGE_STAGING;
        stageDesc.BindFlags = 0;
        stageDesc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
        ComPtr<ID3D11Texture2D> stage;
        Check(SUCCEEDED(device->CreateTexture2D(&stageDesc, nullptr, &stage)), "stage");
        ctx->CopySubresourceRegion(stage.Get(), 0, 0, 0, 0, swArray.Get(), slice, nullptr);
        D3D11_MAPPED_SUBRESOURCE map{};
        Check(SUCCEEDED(ctx->Map(stage.Get(), 0, D3D11_MAP_READ, 0, &map)), "Map stage");
        const auto* row = reinterpret_cast<const uint16_t*>(static_cast<const BYTE*>(map.pData) + (kH / 2) * map.RowPitch);
        for (int c = 0; c < 4; ++c) out[c] = HalfToFloat(row[(kW / 2) * 4 + c]);
        ctx->Unmap(stage.Get(), 0);
    };
    float rgba[4]{};
    readCenterRgba(1, rgba);
    Check(std::fabs(rgba[0] - 0.25f) < 1e-3f && std::fabs(rgba[1] - 0.50f) < 1e-3f &&
          std::fabs(rgba[2] - 0.10f) < 1e-3f && std::fabs(rgba[3] - 0.0f) < 1e-3f,
          "RGBA16F SpaceWarp NDC delta pixel equals (0.25, 0.50, 0.10, 0.0)");

    // 2b. Out-of-bounds previous UV regression: mv=(0.8, 0.0) -> prevUv.x = 0.5 - 0.8 = -0.3 (OOB).
    //     Must NOT clamp to border and invent a bogus dz! dz must be 0.0.
    const float oobMv[4] = {0.8f, 0.0f, 0.0f, 0.0f};
    ctx->ClearRenderTargetView(mvRtv.Get(), oobMv);
    MotionVectorCaptureDescriptor mvOob{};
    bool oobSkip = true;
    Check(converter.Convert(device.Get(), ctx.Get(), mvTex.Get(), currDepth.Get(), prevDepth.Get(),
                            swArray.Get(), 0, opts, mvOob, oobSkip), "OOB prevUv convert");
    readCenterRgba(0, rgba);
    Check(std::fabs(rgba[0] - 1.6f) < 1e-2f && std::fabs(rgba[2] - 0.0f) < 1e-3f,
          "Out-of-bounds prevUv zeroes dz instead of clamping to unrelated border pixel");

    // 2c. Disocclusion / former-occluder regression: mv=(0,0) in-bounds, currDepth=0.90 vs prevDepth=0.10
    //     (|rawDz| = 0.80 > maxDepthDelta 0.15) -> must reject bogus dz and output dz=0.0!
    const float zeroMv[4] = {0.0f, 0.0f, 0.0f, 0.0f};
    ctx->ClearRenderTargetView(mvRtv.Get(), zeroMv);
    ctx->ClearDepthStencilView(currDsv.Get(), D3D11_CLEAR_DEPTH, 0.90f, 0);
    ctx->ClearDepthStencilView(prevDsv.Get(), D3D11_CLEAR_DEPTH, 0.10f, 0);
    MotionVectorCaptureDescriptor mvDisocc{};
    bool disoccSkip = true;
    Check(converter.Convert(device.Get(), ctx.Get(), mvTex.Get(), currDepth.Get(), prevDepth.Get(),
                            swArray.Get(), 0, opts, mvDisocc, disoccSkip), "Disocclusion convert");
    readCenterRgba(0, rgba);
    Check(std::fabs(rgba[2] - 0.0f) < 1e-3f,
          "Disocclusion depth jump (> maxDepthDelta) zeroes dz instead of emitting bogus occluder delta");

    // 3. Wire into OpenXrProjectionExtensions with an unrelated third-party extension node already
    //    present on views[eye].next, then test repeated AttachToViews + disablement for cycle/stale freedom!
    XrBaseInStructure unrelatedExt[2]{};
    unrelatedExt[0] = {XR_TYPE_UNKNOWN, nullptr};
    unrelatedExt[1] = {XR_TYPE_UNKNOWN, nullptr};

    OpenXrProjectionExtensions ext;
    std::array<XrCompositionLayerProjectionView, 2> views{};
    views[0].type = XR_TYPE_COMPOSITION_LAYER_PROJECTION_VIEW;
    views[0].next = &unrelatedExt[0];
    views[1].type = XR_TYPE_COMPOSITION_LAYER_PROJECTION_VIEW;
    views[1].next = &unrelatedExt[1];

    OpenXrProjectionExtensions::AttachInput attach{};
    attach.depthSwapchain = reinterpret_cast<XrSwapchain>(uintptr_t{101});
    attach.motionSwapchain = reinterpret_cast<XrSwapchain>(uintptr_t{102});
    attach.depthRect = {{0, 0}, {static_cast<int32_t>(kW), static_cast<int32_t>(kH)}};
    attach.motionRect = attach.depthRect;
    attach.enableDepthLayer = true;
    attach.enableSpaceWarp = true;
    for (int eye = 0; eye < 2; ++eye) {
        attach.depth[eye].valid = 1;
        attach.depth[eye].calibration.nearMeters = 0.2f;
        attach.depth[eye].calibration.farMeters = 100.0f;
        attach.depth[eye].calibration.worldScale = 1.0f;
        attach.depth[eye].calibration.convention = DepthConvention::ReversedOneToZero;
        attach.motion[eye] = mvSecond;
    }
    attach.appSpaceDelta.qw = 1.0f;
    attach.appSpaceDelta.frameSkip = secondSkip ? 1u : 0u;

    // Call AttachToViews TWICE on the same reused views -> must NOT create a cycle and must preserve unrelatedExt!
    const auto res1 = ext.AttachToViews(views, attach);
    const auto res = ext.AttachToViews(views, attach);
    Check(res1.depthAttached && res1.spaceWarpAttached && res.depthAttached && res.spaceWarpAttached,
          "Repeated AttachToViews succeeds cleanly");
    for (uint32_t eye = 0; eye < 2; ++eye) {
        const auto* dInfo = static_cast<const XrCompositionLayerDepthInfoKHR*>(views[eye].next);
        Check(dInfo && dInfo->type == XR_TYPE_COMPOSITION_LAYER_DEPTH_INFO_KHR &&
              dInfo->subImage.imageArrayIndex == eye &&
              std::fabs(dInfo->nearZ - 100.0f) < 1e-4f && std::fabs(dInfo->farZ - 0.2f) < 1e-4f,
              "Depth info chained first with reversed-Z endpoints");
        const auto* swInfo = static_cast<const XrCompositionLayerSpaceWarpInfoFB*>(dInfo->next);
        Check(swInfo && swInfo->type == XR_TYPE_COMPOSITION_LAYER_SPACE_WARP_INFO_FB &&
              swInfo->next == &unrelatedExt[eye] &&
              swInfo->motionVectorSubImage.swapchain == attach.motionSwapchain &&
              swInfo->motionVectorSubImage.imageArrayIndex == eye &&
              swInfo->layerFlags == 0,
              "SpaceWarp info chained second without cycle and preserves unrelated extension tail");
    }

    // 4. Disable both extensions on the same reused views -> unlinks our nodes and restores unrelatedExt!
    auto disabledAttach = attach;
    disabledAttach.enableDepthLayer = false;
    disabledAttach.enableSpaceWarp = false;
    const auto disRes = ext.AttachToViews(views, disabledAttach);
    Check(!disRes.depthAttached && !disRes.spaceWarpAttached, "Disabled extensions report not attached");
    Check(views[0].next == &unrelatedExt[0] && views[1].next == &unrelatedExt[1],
          "Disabling extensions unlinks old depth/SpaceWarp nodes and preserves unrelated third-party tail");

    // 5. Verify raw unconverted RG16F descriptor is cleanly refused for SpaceWarp while depth still attaches!
    attach.motion[1].encoding = MotionVectorEncoding::ScreenUvDelta;
    attach.motion[1].target.dxgiFormat = static_cast<uint32_t>(DXGI_FORMAT_R16G16_FLOAT);
    const auto partial = ext.AttachToViews(views, attach);
    Check(partial.depthAttached && !partial.spaceWarpAttached,
          "Depth attaches while raw unconverted RG16F motion is refused for SpaceWarp");
    Check(static_cast<const XrCompositionLayerDepthInfoKHR*>(views[0].next)->next == &unrelatedExt[0],
          "Partial attach preserves unrelated tail without stale SpaceWarp node");

    // Zero COM ref leaks on Unity's source textures.
    converter.Reset();
    ctx->ClearState();
    ctx->Flush();
    Check(RefCount(mvTex.Get()) == mvRefsBefore, "Zero COM ref leaks on mvTex");
    Check(RefCount(currDepth.Get()) == depthRefsBefore, "Zero COM ref leaks on currDepth");
}

} // namespace

int main() {
    TestWarpSpaceWarpConversionAndOpenXrChaining();
    std::printf("OpenXrDepthSpaceWarpHandoffContract: ALL PASSED\n");
    return 0;
}
