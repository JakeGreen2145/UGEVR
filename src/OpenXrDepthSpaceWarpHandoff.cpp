#include "OpenXrDepthSpaceWarpHandoff.h"
#include <cstring>
#include <d3dcompiler.h>

namespace ugevr::openxr {

using Microsoft::WRL::ComPtr;

namespace {

struct alignas(16) ConvertParams {
    float scaleX;
    float scaleY;
    float signMul;
    float hasPrevDepth;
    float invWidth;
    float invHeight;
    float maxDepthDelta;
    float pad1;
};

static_assert(sizeof(ConvertParams) == 32, "ConvertParams constant buffer size");

constexpr char kSpaceWarpConvertHlsl[] = R"(
cbuffer Params : register(b0) {
    float scaleX;
    float scaleY;
    float signMul;
    float hasPrevDepth;
    float invWidth;
    float invHeight;
    float maxDepthDelta;
    float pad1;
};

Texture2D<float2> motionTex : register(t0);
Texture2D<float>  currDepthTex : register(t1);
Texture2D<float>  prevDepthTex : register(t2);
SamplerState pointClamp : register(s0);

float4 VS(uint id : SV_VertexID) : SV_Position {
    return float4(id == 1 ? 3.0 : -1.0, id == 2 ? -3.0 : 1.0, 0.0, 1.0);
}

float4 PS(float4 pos : SV_Position, out float currZ : SV_Depth) : SV_Target {
    float2 uv = pos.xy * float2(invWidth, invHeight);
    float2 mv = motionTex.SampleLevel(pointClamp, uv, 0) * signMul;
    float dx = mv.x * scaleX;
    float dy = mv.y * scaleY;
    currZ = currDepthTex.SampleLevel(pointClamp, uv, 0);
    float dz = 0.0;
    if (hasPrevDepth > 0.5) {
        float2 prevUv = uv - mv;
        // Reject out-of-bounds reprojection instead of clamping to an unrelated border pixel.
        bool inBounds = (prevUv.x >= 0.0 && prevUv.x <= 1.0 && prevUv.y >= 0.0 && prevUv.y <= 1.0);
        if (inBounds) {
            float prevZ = prevDepthTex.SampleLevel(pointClamp, prevUv, 0);
            float rawDz = currZ - prevZ;
            // Reject disocclusion / former-occluder depth discontinuities.
            if (abs(rawDz) <= maxDepthDelta) {
                dz = rawDz;
            }
        }
    }
    return float4(dx, dy, dz, 0.0);
}
)";

} // namespace

bool D3D11SpaceWarpMotionConverter::Initialize(ID3D11Device* device) noexcept {
    if (!device || device->GetFeatureLevel() < D3D_FEATURE_LEVEL_10_0) return false;
    Reset();

    HMODULE compilerMod = LoadLibraryExW(L"d3dcompiler_47.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (!compilerMod) return false;
    auto proc = GetProcAddress(compilerMod, "D3DCompile");
    decltype(&D3DCompile) compileFn = nullptr;
    std::memcpy(&compileFn, &proc, sizeof(compileFn));

    ComPtr<ID3DBlob> vsBlob, psBlob;
    bool ok = compileFn &&
        SUCCEEDED(compileFn(kSpaceWarpConvertHlsl, sizeof(kSpaceWarpConvertHlsl) - 1, nullptr, nullptr, nullptr,
                            "VS", "vs_4_0", 0, 0, &vsBlob, nullptr)) &&
        SUCCEEDED(compileFn(kSpaceWarpConvertHlsl, sizeof(kSpaceWarpConvertHlsl) - 1, nullptr, nullptr, nullptr,
                            "PS", "ps_4_0", 0, 0, &psBlob, nullptr)) &&
        SUCCEEDED(device->CreateVertexShader(vsBlob->GetBufferPointer(), vsBlob->GetBufferSize(), nullptr, &vs_)) &&
        SUCCEEDED(device->CreatePixelShader(psBlob->GetBufferPointer(), psBlob->GetBufferSize(), nullptr, &ps_));

    vsBlob.Reset();
    psBlob.Reset();
    FreeLibrary(compilerMod);
    if (!ok) {
        Reset();
        return false;
    }

    D3D11_BUFFER_DESC cbDesc{};
    cbDesc.ByteWidth = sizeof(ConvertParams);
    cbDesc.Usage = D3D11_USAGE_DYNAMIC;
    cbDesc.BindFlags = D3D11_BIND_CONSTANT_BUFFER;
    cbDesc.CPUAccessFlags = D3D11_CPU_ACCESS_WRITE;

    D3D11_SAMPLER_DESC sampDesc{};
    sampDesc.Filter = D3D11_FILTER_MIN_MAG_MIP_POINT;
    sampDesc.AddressU = D3D11_TEXTURE_ADDRESS_CLAMP;
    sampDesc.AddressV = D3D11_TEXTURE_ADDRESS_CLAMP;
    sampDesc.AddressW = D3D11_TEXTURE_ADDRESS_CLAMP;
    sampDesc.MaxLOD = D3D11_FLOAT32_MAX;

    D3D11_DEPTH_STENCIL_DESC depth{};
    depth.DepthEnable = TRUE;
    depth.DepthWriteMask = D3D11_DEPTH_WRITE_MASK_ALL;
    depth.DepthFunc = D3D11_COMPARISON_ALWAYS;
    if (FAILED(device->CreateDepthStencilState(&depth, &writeDepth_)) ||
        FAILED(device->CreateBuffer(&cbDesc, nullptr, &paramsCb_)) ||
        FAILED(device->CreateSamplerState(&sampDesc, &pointClamp_)) ||
        FAILED(device->CreateDeferredContext(0, &deferred_))) {
        Reset();
        return false;
    }
    return true;
}

void D3D11SpaceWarpMotionConverter::Reset() noexcept {
    vs_.Reset();
    ps_.Reset();
    paramsCb_.Reset();
    pointClamp_.Reset();
    writeDepth_.Reset();
    deferred_.Reset();
    currDepthScratch_.Reset();
    currDepthSrv_.Reset();
    currScratchFmt_ = DXGI_FORMAT_UNKNOWN;
    currScratchW_ = currScratchH_ = 0;
    prevDepthScratch_.Reset();
    prevDepthSrv_.Reset();
    prevScratchFmt_ = DXGI_FORMAT_UNKNOWN;
    prevScratchW_ = prevScratchH_ = 0;
}

bool D3D11SpaceWarpMotionConverter::EnsureScratchDepthSrv(
    ID3D11Device* device,
    const D3D11_TEXTURE2D_DESC& depthDesc,
    ComPtr<ID3D11Texture2D>& scratch,
    ComPtr<ID3D11ShaderResourceView>& srv,
    DXGI_FORMAT& cachedFormat,
    UINT& cachedW,
    UINT& cachedH) noexcept {
    const DXGI_FORMAT typeless = ugevr::depth::DepthTypelessStorageFormat(depthDesc.Format);
    const DXGI_FORMAT srvFmt = ugevr::depth::DepthSrvFormat(depthDesc.Format);
    if (typeless == DXGI_FORMAT_UNKNOWN || srvFmt == DXGI_FORMAT_UNKNOWN) return false;

    if (scratch && srv && cachedFormat == typeless && cachedW == depthDesc.Width && cachedH == depthDesc.Height) {
        return true;
    }

    scratch.Reset();
    srv.Reset();
    cachedFormat = DXGI_FORMAT_UNKNOWN;
    cachedW = cachedH = 0;

    D3D11_TEXTURE2D_DESC desc{};
    desc.Width = depthDesc.Width;
    desc.Height = depthDesc.Height;
    desc.MipLevels = 1;
    desc.ArraySize = 1;
    desc.Format = typeless;
    desc.SampleDesc = {1, 0};
    desc.Usage = D3D11_USAGE_DEFAULT;
    desc.BindFlags = D3D11_BIND_SHADER_RESOURCE;

    D3D11_SHADER_RESOURCE_VIEW_DESC srvDesc{};
    srvDesc.Format = srvFmt;
    srvDesc.ViewDimension = D3D11_SRV_DIMENSION_TEXTURE2D;
    srvDesc.Texture2D.MipLevels = 1;

    if (FAILED(device->CreateTexture2D(&desc, nullptr, &scratch)) ||
        FAILED(device->CreateShaderResourceView(scratch.Get(), &srvDesc, &srv))) {
        scratch.Reset();
        srv.Reset();
        return false;
    }
    cachedFormat = typeless;
    cachedW = depthDesc.Width;
    cachedH = depthDesc.Height;
    return true;
}

bool D3D11SpaceWarpMotionConverter::Convert(
    ID3D11Device* device,
    ID3D11DeviceContext* immediateContext,
    ID3D11Texture2D* motionSrc,
    ID3D11Texture2D* currDepth,
    ID3D11Texture2D* prevDepth,
    ID3D11Texture2D* destRgba16f,
    UINT destArraySlice,
    const SpaceWarpConvertOptions& options,
    ugevr::depth::MotionVectorCaptureDescriptor& outDescriptor,
    bool& outFrameSkip,
    ID3D11Texture2D* destDepth,
    DXGI_FORMAT depthFormat) noexcept {
    outDescriptor = {};
    outFrameSkip = true;
    if (!device || !immediateContext || !motionSrc || !currDepth || !destRgba16f) return false;
    if (!std::isfinite(options.scaleX) || !std::isfinite(options.scaleY) ||
        !std::isfinite(options.maxDepthDelta) || options.maxDepthDelta < 0.0f) return false;
    if (!deferred_ && !Initialize(device)) return false;
    if (FAILED(device->GetDeviceRemovedReason())) return false;

    auto sameDevice = [device](ID3D11Texture2D* tex) noexcept {
        ComPtr<ID3D11Device> owner;
        tex->GetDevice(&owner);
        return owner.Get() == device;
    };
    if (!sameDevice(motionSrc) || !sameDevice(currDepth) || !sameDevice(destRgba16f) ||
        (prevDepth && !sameDevice(prevDepth))) {
        return false;
    }

    D3D11_TEXTURE2D_DESC mvDesc{}, currDesc{}, dstDesc{};
    motionSrc->GetDesc(&mvDesc);
    currDepth->GetDesc(&currDesc);
    destRgba16f->GetDesc(&dstDesc);

    if (!ugevr::depth::IsDedicatedTwoChannelMotionFormat(mvDesc.Format)) return false;
    if (!ugevr::depth::IsDepthFormat(currDesc.Format)) return false;
    if (ugevr::depth::DepthTypelessStorageFormat(currDesc.Format) == DXGI_FORMAT_UNKNOWN ||
        ugevr::depth::DepthSrvFormat(currDesc.Format) == DXGI_FORMAT_UNKNOWN) return false;
    if (mvDesc.ArraySize != 1 || currDesc.ArraySize != 1) return false;
    if (mvDesc.Width != currDesc.Width || mvDesc.Height != currDesc.Height ||
        mvDesc.MipLevels != 1 || currDesc.MipLevels != 1 || dstDesc.MipLevels != 1) return false;
    if ((dstDesc.Format != DXGI_FORMAT_R16G16B16A16_FLOAT && dstDesc.Format != DXGI_FORMAT_R16G16B16A16_TYPELESS) ||
        destArraySlice >= dstDesc.ArraySize) return false;
    if (mvDesc.SampleDesc.Count != 1 || currDesc.SampleDesc.Count != 1 || dstDesc.SampleDesc.Count != 1) return false;
    if (!(mvDesc.BindFlags & D3D11_BIND_SHADER_RESOURCE) || !(dstDesc.BindFlags & D3D11_BIND_RENDER_TARGET))
        return false;

    bool verifiedHistory = false;
    if (options.hasVerifiedSameSurfaceDepthHistory && prevDepth) {
        D3D11_TEXTURE2D_DESC prevDesc{};
        prevDepth->GetDesc(&prevDesc);
        if (prevDepth != currDepth && prevDesc.ArraySize == 1 && prevDesc.MipLevels == 1 &&
            prevDesc.Format == currDesc.Format && prevDesc.Width == currDesc.Width &&
            prevDesc.Height == currDesc.Height && prevDesc.SampleDesc.Count == 1) {
            if (EnsureScratchDepthSrv(device, currDesc, currDepthScratch_, currDepthSrv_,
                                      currScratchFmt_, currScratchW_, currScratchH_) &&
                EnsureScratchDepthSrv(device, prevDesc, prevDepthScratch_, prevDepthSrv_,
                                      prevScratchFmt_, prevScratchW_, prevScratchH_)) {
                verifiedHistory = true;
            }
        }
    }

    ComPtr<ID3D11DepthStencilView> dsv;
    if (destDepth) {
        if (!verifiedHistory || !sameDevice(destDepth)) return false;
        D3D11_TEXTURE2D_DESC z{};
        destDepth->GetDesc(&z);
        if (z.Width != dstDesc.Width || z.Height != dstDesc.Height || z.ArraySize != 2 ||
            z.SampleDesc.Count != 1 || z.MipLevels != 1 || depthFormat == DXGI_FORMAT_UNKNOWN ||
            ugevr::depth::DepthDsvFormat(z.Format) != depthFormat) return false;
        D3D11_DEPTH_STENCIL_VIEW_DESC view{};
        view.Format = depthFormat;
        view.ViewDimension = D3D11_DSV_DIMENSION_TEXTURE2DARRAY;
        view.Texture2DArray = {0, destArraySlice, 1};
        if (FAILED(device->CreateDepthStencilView(destDepth, &view, &dsv))) return false;
    }

    ComPtr<ID3D11ShaderResourceView> mvSrv;
    D3D11_SHADER_RESOURCE_VIEW_DESC mvSrvDesc{};
    mvSrvDesc.Format = mvDesc.Format;
    mvSrvDesc.ViewDimension = D3D11_SRV_DIMENSION_TEXTURE2D;
    mvSrvDesc.Texture2D.MipLevels = 1;
    if (FAILED(device->CreateShaderResourceView(motionSrc, &mvSrvDesc, &mvSrv))) return false;

    ComPtr<ID3D11RenderTargetView> dstRtv;
    D3D11_RENDER_TARGET_VIEW_DESC rtvDesc{};
    rtvDesc.Format = DXGI_FORMAT_R16G16B16A16_FLOAT;
    if (dstDesc.ArraySize > 1) {
        rtvDesc.ViewDimension = D3D11_RTV_DIMENSION_TEXTURE2DARRAY;
        rtvDesc.Texture2DArray = {0, destArraySlice, 1};
    } else {
        rtvDesc.ViewDimension = D3D11_RTV_DIMENSION_TEXTURE2D;
        rtvDesc.Texture2D.MipSlice = 0;
    }
    if (FAILED(device->CreateRenderTargetView(destRgba16f, &rtvDesc, &dstRtv))) return false;

    D3D11_MAPPED_SUBRESOURCE mapped{};
    if (FAILED(deferred_->Map(paramsCb_.Get(), 0, D3D11_MAP_WRITE_DISCARD, 0, &mapped))) return false;
    ConvertParams params{};
    params.scaleX = options.scaleX;
    params.scaleY = options.flipY ? -options.scaleY : options.scaleY;
    params.signMul = options.invertMotionSign ? -1.0f : 1.0f;
    params.hasPrevDepth = verifiedHistory ? 1.0f : 0.0f;
    params.invWidth = 1.0f / static_cast<float>(dstDesc.Width);
    params.invHeight = 1.0f / static_cast<float>(dstDesc.Height);
    params.maxDepthDelta = options.maxDepthDelta;
    std::memcpy(mapped.pData, &params, sizeof(params));
    deferred_->Unmap(paramsCb_.Get(), 0);

    if (verifiedHistory) {
        deferred_->CopySubresourceRegion(currDepthScratch_.Get(), 0, 0, 0, 0, currDepth, 0, nullptr);
        deferred_->CopySubresourceRegion(prevDepthScratch_.Get(), 0, 0, 0, 0, prevDepth, 0, nullptr);
    }

    D3D11_VIEWPORT vp{0.0f, 0.0f, static_cast<float>(dstDesc.Width), static_cast<float>(dstDesc.Height), 0.0f, 1.0f};
    deferred_->RSSetViewports(1, &vp);
    deferred_->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
    deferred_->VSSetShader(vs_.Get(), nullptr, 0);
    deferred_->PSSetShader(ps_.Get(), nullptr, 0);
    deferred_->PSSetConstantBuffers(0, 1, paramsCb_.GetAddressOf());
    deferred_->PSSetSamplers(0, 1, pointClamp_.GetAddressOf());

    ID3D11ShaderResourceView* srvs[3] = {
        mvSrv.Get(),
        verifiedHistory ? currDepthSrv_.Get() : nullptr,
        verifiedHistory ? prevDepthSrv_.Get() : nullptr,
    };
    deferred_->PSSetShaderResources(0, 3, srvs);
    deferred_->OMSetDepthStencilState(writeDepth_.Get(), 0);
    deferred_->OMSetRenderTargets(1, dstRtv.GetAddressOf(), dsv.Get());
    deferred_->Draw(3, 0);

    ID3D11ShaderResourceView* nullSrvs[3] = {nullptr, nullptr, nullptr};
    deferred_->PSSetShaderResources(0, 3, nullSrvs);
    deferred_->OMSetRenderTargets(0, nullptr, nullptr);

    ComPtr<ID3D11CommandList> cmdList;
    const auto result = finish_ ? finish_(deferred_.Get(), &cmdList) : deferred_->FinishCommandList(FALSE, &cmdList);
    if (FAILED(result) || !cmdList) {
        deferred_.Reset();
        return false;
    }
    immediateContext->ExecuteCommandList(cmdList.Get(), TRUE); // Restore Unity immediate state.
    if (FAILED(device->GetDeviceRemovedReason())) return false;

    outDescriptor.target.resourceId = reinterpret_cast<uint64_t>(destRgba16f);
    outDescriptor.target.width = dstDesc.Width;
    outDescriptor.target.height = dstDesc.Height;
    outDescriptor.target.arraySize = dstDesc.ArraySize;
    outDescriptor.target.mipLevels = 1;
    outDescriptor.target.sampleCount = 1;
    outDescriptor.target.dxgiFormat = static_cast<uint32_t>(DXGI_FORMAT_R16G16B16A16_FLOAT);
    outDescriptor.target.bindFlags = ugevr::depth::BindRenderTarget | ugevr::depth::BindShaderResource;
    // Only mark as verified SpaceWarpRgba16F when same-surface depth history is
    // explicitly verified; otherwise fail-closed (Unknown + outFrameSkip = true).
    outDescriptor.encoding = verifiedHistory
        ? ugevr::depth::MotionVectorEncoding::SpaceWarpRgba16F
        : ugevr::depth::MotionVectorEncoding::Unknown;
    outDescriptor.scaleX = options.scaleX;
    outDescriptor.scaleY = options.scaleY;
    outDescriptor.valid = 1;
    outFrameSkip = !verifiedHistory;
    return true;
}

OpenXrProjectionExtensions::AttachResult OpenXrProjectionExtensions::AttachToViews(
    std::array<XrCompositionLayerProjectionView, 2>& views,
    const AttachInput& input) noexcept {
    AttachResult result{};

    // First unlink any nodes previously prepended by THIS helper from each view's
    // pNext chain, preserving any unrelated third-party extension structs and
    // preventing cycles or stale extensions when views are reused across frames.
    for (uint32_t eye = 0; eye < 2; ++eye) {
        const void* ownedDepth = &depthInfos_[eye];
        const void* ownedSw = &spaceWarpInfos_[eye];
        for (int guard = 0; guard < 8 &&
             (views[eye].next == ownedDepth || views[eye].next == ownedSw); ++guard) {
            const auto* header = static_cast<const XrBaseInStructure*>(views[eye].next);
            views[eye].next = header->next;
        }
        depthInfos_[eye].next = nullptr;
        spaceWarpInfos_[eye].next = nullptr;
    }

    const auto matchesColor = [&](const XrCompositionLayerProjectionView& view) {
        const auto& sub = view.subImage;
        return sub.swapchain != XR_NULL_HANDLE && sub.swapchain != input.depthSwapchain &&
               sub.imageRect.extent.width == input.depthRect.extent.width &&
               sub.imageRect.extent.height == input.depthRect.extent.height;
    };
    const bool matched = ugevr::depth::MatchedDepthPair(input.depth[0], input.depth[1], input.depthRect) &&
                         matchesColor(views[0]) && matchesColor(views[1]);
    bool allDepthOk = matched && input.enableDepthLayer;
    if (allDepthOk) {
        for (uint32_t eye = 0; eye < 2; ++eye) {
            if (!ugevr::depth::BuildDepthLayerInfo(
                    input.depth[eye], input.depthSwapchain, eye, input.depthRect, depthInfos_[eye])) {
                allDepthOk = false;
                break;
            }
        }
    }

    bool allSpaceWarpOk = matched && input.enableSpaceWarp && input.motionSwapchain != input.depthSwapchain &&
                          input.motionSwapchain != views[0].subImage.swapchain &&
                          input.motionSwapchain != views[1].subImage.swapchain;
    if (allSpaceWarpOk) {
        for (uint32_t eye = 0; eye < 2; ++eye) {
            if (!ugevr::depth::BuildSpaceWarpLayerInfo(
                    input.depth[eye], input.motion[eye], input.appSpaceDelta,
                    input.depthSwapchain, input.motionSwapchain, eye,
                    input.depthRect, input.motionRect, spaceWarpInfos_[eye])) {
                allSpaceWarpOk = false;
                break;
            }
        }
    }

    // Chain cleanly onto each view's pNext without clobbering any unrelated tail.
    for (uint32_t eye = 0; eye < 2; ++eye) {
        const void* tail = views[eye].next;
        if (allSpaceWarpOk) {
            spaceWarpInfos_[eye].next = tail;
            tail = &spaceWarpInfos_[eye];
        }
        if (allDepthOk) {
            depthInfos_[eye].next = tail;
            tail = &depthInfos_[eye];
        }
        views[eye].next = tail;
    }

    result.depthAttached = allDepthOk;
    result.spaceWarpAttached = allSpaceWarpOk;
    return result;
}

} // namespace ugevr::openxr
