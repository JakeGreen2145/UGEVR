#include "D3D11SpatialUpscaler.h"
#include <d3dcompiler.h>
#include <wrl/client.h>
#include <atomic>
#include <cmath>
#include <cstdint>
#include <cstring>
#include <mutex>

namespace ugevr {
namespace {
using Microsoft::WRL::ComPtr;

constexpr unsigned kSlotCount = 2;
constexpr float kDefaultSharpness = 0.6f;

struct StagedUpscale {
    ID3D11Texture2D* source = nullptr;      // Non-owning identity; caller owns texture lifetime across event.
    ID3D11Texture2D* destination = nullptr; // Non-owning identity; caller owns texture lifetime across event.
    float sharpness = kDefaultSharpness;
    int flags = SpatialUpscaleFlagNone;
    bool armed = false;
};

struct alignas(16) UpscaleConstants {
    float srcSizeX;
    float srcSizeY;
    float invDstSizeX;
    float invDstSizeY;
    float peak;
    float sharpness;
    int32_t maxSrcX;
    int32_t maxSrcY;
};
static_assert(sizeof(UpscaleConstants) == 32, "UpscaleConstants must be 16-byte aligned");

float ClampSharpness(float value) noexcept {
    if (!std::isfinite(value)) return kDefaultSharpness;
    if (value < 0.0f) return 0.0f;
    if (value > 1.0f) return 1.0f;
    return value;
}

DXGI_FORMAT ResolveViewFormat(DXGI_FORMAT format, bool srgb) noexcept {
    switch (format) {
    case DXGI_FORMAT_R8G8B8A8_TYPELESS:
        return srgb ? DXGI_FORMAT_R8G8B8A8_UNORM_SRGB : DXGI_FORMAT_R8G8B8A8_UNORM;
    case DXGI_FORMAT_B8G8R8A8_TYPELESS:
        return srgb ? DXGI_FORMAT_B8G8R8A8_UNORM_SRGB : DXGI_FORMAT_B8G8R8A8_UNORM;
    case DXGI_FORMAT_R16G16B16A16_TYPELESS:
        return DXGI_FORMAT_R16G16B16A16_FLOAT;
    case DXGI_FORMAT_R10G10B10A2_TYPELESS:
        return DXGI_FORMAT_R10G10B10A2_UNORM;
    case DXGI_FORMAT_R8G8B8A8_UNORM:
    case DXGI_FORMAT_R8G8B8A8_UNORM_SRGB:
    case DXGI_FORMAT_B8G8R8A8_UNORM:
    case DXGI_FORMAT_B8G8R8A8_UNORM_SRGB:
    case DXGI_FORMAT_R16G16B16A16_FLOAT:
    case DXGI_FORMAT_R16G16B16A16_UNORM:
    case DXGI_FORMAT_R11G11B10_FLOAT:
    case DXGI_FORMAT_R10G10B10A2_UNORM:
    case DXGI_FORMAT_R32G32B32A32_FLOAT:
        return format;
    default:
        return DXGI_FORMAT_UNKNOWN;
    }
}

struct CompilerModule {
    HMODULE module = LoadLibraryExW(L"d3dcompiler_47.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
    ~CompilerModule() { if (module) FreeLibrary(module); }

    decltype(&D3DCompile) Resolve() const noexcept {
        if (!module) return nullptr;
        auto proc = GetProcAddress(module, "D3DCompile");
        decltype(&D3DCompile) fn{};
        std::memcpy(&fn, &proc, sizeof(fn));
        return fn;
    }
};

struct Pipeline {
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11VertexShader> vs;
    ComPtr<ID3D11PixelShader> ps;
    ComPtr<ID3D11RasterizerState> rasterizer;
    ComPtr<ID3D11DepthStencilState> depth;
    ComPtr<ID3D11BlendState> blend;
    ComPtr<ID3D11Buffer> constants;
    bool singleThreaded = false;

    // Must run strictly on the graphics/render thread (Unity D3D11 devices
    // may be created with D3D11_CREATE_DEVICE_SINGLETHREADED).
    bool Initialize(ID3D11Device* owner) noexcept {
        if (!owner || owner->GetFeatureLevel() < D3D_FEATURE_LEVEL_10_0) return false;
        singleThreaded = (owner->GetCreationFlags() & D3D11_CREATE_DEVICE_SINGLETHREADED) != 0;

        static constexpr char kShaderSource[] = R"(
cbuffer UpscaleParams : register(b0) {
    float2 srcSize;
    float2 invDstSize;
    float peak;
    float sharpness;
    int2 maxSrc;
};

Texture2D<float4> srcTex : register(t0);

float4 VS(uint id : SV_VertexID) : SV_Position {
    return float4(id == 1 ? 3.0 : -1.0, id == 2 ? -3.0 : 1.0, 0.0, 1.0);
}

float4 LoadClamped(int2 p) {
    int2 c = clamp(p, int2(0, 0), maxSrc);
    return srcTex.Load(int3(c, 0));
}

float3 CasCross(float3 m, float3 n, float3 s, float3 w, float3 e, float p) {
    float3 mn = min(min(n, s), min(w, e));
    mn = min(mn, m);
    float3 mx = max(max(n, s), max(w, e));
    mx = max(mx, m);
    float3 denom = max(mx, float3(1e-5, 1e-5, 1e-5));
    float3 headroom = max(float3(1.0, 1.0, 1.0), mx) - mx;
    float3 amp = sqrt(saturate(min(mn, headroom) / denom));
    float3 wt = amp * p;
    float3 num = m + wt * (n + s + w + e);
    float3 rcpDen = 1.0 / (1.0 + 4.0 * wt);
    return max(float3(0.0, 0.0, 0.0), num * rcpDen);
}

float4 PS(float4 svPos : SV_Position) : SV_Target {
    float2 pp = svPos.xy * (srcSize * invDstSize) - 0.5;
    float2 fl = floor(pp);
    int2 sp = int2(fl);
    float2 f = pp - fl;

    // 12-tap AMD CAS spatial scaling footprint around the 2x2 texel quad (f0, g, j, k):
    //   .  b  c  .
    //   e  f0 g  h
    //   i  j  k  l
    //   .  n  o  .
    float4 f0 = LoadClamped(sp + int2(0, 0));
    float4 g  = LoadClamped(sp + int2(1, 0));
    float4 j  = LoadClamped(sp + int2(0, 1));
    float4 k  = LoadClamped(sp + int2(1, 1));

    float alpha = lerp(lerp(f0.a, g.a, f.x), lerp(j.a, k.a, f.x), f.y);
    if (sharpness <= 0.0) {
        float3 smoothRgb = lerp(lerp(f0.rgb, g.rgb, f.x), lerp(j.rgb, k.rgb, f.x), f.y);
        return float4(smoothRgb, alpha);
    }

    float3 b = LoadClamped(sp + int2(0, -1)).rgb;
    float3 c = LoadClamped(sp + int2(1, -1)).rgb;
    float3 e = LoadClamped(sp + int2(-1, 0)).rgb;
    float3 h = LoadClamped(sp + int2(2, 0)).rgb;
    float3 i = LoadClamped(sp + int2(-1, 1)).rgb;
    float3 l = LoadClamped(sp + int2(2, 1)).rgb;
    float3 n = LoadClamped(sp + int2(0, 2)).rgb;
    float3 o = LoadClamped(sp + int2(1, 2)).rgb;

    float3 cf = CasCross(f0.rgb, b, j.rgb, e, g.rgb, peak);
    float3 cg = CasCross(g.rgb,  c, k.rgb, f0.rgb, h, peak);
    float3 cj = CasCross(j.rgb,  f0.rgb, n, i, k.rgb, peak);
    float3 ck = CasCross(k.rgb,  g.rgb,  o, j.rgb, l, peak);

    float3 rgb = lerp(lerp(cf, cg, f.x), lerp(cj, ck, f.x), f.y);
    return float4(rgb, alpha);
}
)";

        ComPtr<ID3D11VertexShader> newVs;
        ComPtr<ID3D11PixelShader> newPs;
        {
            CompilerModule compiler;
            const auto compile = compiler.Resolve();
            if (!compile) return false;
            ComPtr<ID3DBlob> vsBlob, psBlob;
            const bool compiled =
                SUCCEEDED(compile(kShaderSource, sizeof(kShaderSource) - 1, nullptr, nullptr, nullptr,
                                  "VS", "vs_4_0", 0, 0, &vsBlob, nullptr)) &&
                SUCCEEDED(compile(kShaderSource, sizeof(kShaderSource) - 1, nullptr, nullptr, nullptr,
                                  "PS", "ps_4_0", 0, 0, &psBlob, nullptr)) &&
                vsBlob && psBlob &&
                SUCCEEDED(owner->CreateVertexShader(vsBlob->GetBufferPointer(), vsBlob->GetBufferSize(), nullptr, &newVs)) &&
                SUCCEEDED(owner->CreatePixelShader(psBlob->GetBufferPointer(), psBlob->GetBufferSize(), nullptr, &newPs));
            // Release shader blobs before FreeLibrary unloads d3dcompiler_47.dll.
            vsBlob.Reset();
            psBlob.Reset();
            if (!compiled) return false;
        }

        D3D11_RASTERIZER_DESC rs{};
        rs.FillMode = D3D11_FILL_SOLID;
        rs.CullMode = D3D11_CULL_NONE;
        rs.DepthClipEnable = FALSE;
        rs.ScissorEnable = FALSE;
        rs.MultisampleEnable = FALSE;

        D3D11_DEPTH_STENCIL_DESC ds{};
        ds.DepthEnable = FALSE;
        ds.DepthWriteMask = D3D11_DEPTH_WRITE_MASK_ZERO;
        ds.DepthFunc = D3D11_COMPARISON_ALWAYS;
        ds.StencilEnable = FALSE;

        D3D11_BLEND_DESC bs{};
        bs.RenderTarget[0].BlendEnable = FALSE;
        bs.RenderTarget[0].RenderTargetWriteMask = D3D11_COLOR_WRITE_ENABLE_ALL;

        D3D11_BUFFER_DESC cbDesc{};
        cbDesc.ByteWidth = sizeof(UpscaleConstants);
        cbDesc.Usage = D3D11_USAGE_DEFAULT;
        cbDesc.BindFlags = D3D11_BIND_CONSTANT_BUFFER;

        ComPtr<ID3D11RasterizerState> newRs;
        ComPtr<ID3D11DepthStencilState> newDs;
        ComPtr<ID3D11BlendState> newBs;
        ComPtr<ID3D11Buffer> newCb;
        if (FAILED(owner->CreateRasterizerState(&rs, &newRs)) ||
            FAILED(owner->CreateDepthStencilState(&ds, &newDs)) ||
            FAILED(owner->CreateBlendState(&bs, &newBs)) ||
            FAILED(owner->CreateBuffer(&cbDesc, nullptr, &newCb))) {
            return false;
        }

        vs = std::move(newVs);
        ps = std::move(newPs);
        rasterizer = std::move(newRs);
        depth = std::move(newDs);
        blend = std::move(newBs);
        constants = std::move(newCb);
        device = owner;
        return true;
    }
};

template<class Shader, auto Get, auto Set>
struct SavedShader {
    ID3D11DeviceContext& context;
    ComPtr<Shader> shader;
    ID3D11ClassInstance* instances[D3D11_SHADER_MAX_INTERFACES]{};
    UINT count = D3D11_SHADER_MAX_INTERFACES;

    SavedShader(ID3D11DeviceContext& ctx, Shader* replacement) noexcept : context(ctx) {
        (context.*Get)(&shader, instances, &count);
        (context.*Set)(replacement, nullptr, 0);
    }
    ~SavedShader() {
        (context.*Set)(shader.Get(), instances, count);
        for (UINT i = 0; i < count; ++i) {
            if (instances[i]) instances[i]->Release();
        }
    }
};

std::mutex mutex;
StagedUpscale staged[kSlotCount];
Pipeline pipeline;
std::atomic<int> lastStatus{SpatialUpscalerIdle};
std::atomic<int> compilerAvailable{-1};
} // namespace

bool IsSpatialUpscalerCompilerAvailable() noexcept {
    int cached = compilerAvailable.load(std::memory_order_acquire);
    if (cached >= 0) return cached != 0;
    CompilerModule compiler;
    const bool ok = compiler.Resolve() != nullptr;
    compilerAvailable.store(ok ? 1 : 0, std::memory_order_release);
    return ok;
}

bool StageSpatialUpscale(int slot, ID3D11Texture2D* source, ID3D11Texture2D* destination,
                         float sharpness, int flags) noexcept {
    if (static_cast<unsigned>(slot) >= kSlotCount || !source || !destination || source == destination) {
        return false;
    }
    std::lock_guard lock(mutex);
    auto& entry = staged[slot];
    entry.source = source;
    entry.destination = destination;
    entry.sharpness = ClampSharpness(sharpness);
    entry.flags = flags;
    entry.armed = true;
    return true;
}

void __stdcall SpatialUpscaleEvent(int eventId) noexcept {
    if (static_cast<unsigned>(eventId) >= kSlotCount) return;

    StagedUpscale job{};
    {
        std::lock_guard lock(mutex);
        auto& entry = staged[eventId];
        if (!entry.armed) return;
        job = entry;
        entry = {};
    }

    if (!job.source || !job.destination || job.source == job.destination) {
        lastStatus.store(SpatialUpscalerInvalidInput, std::memory_order_release);
        return;
    }

    ComPtr<ID3D11Device> srcDevice;
    ComPtr<ID3D11Device> dstDevice;
    job.source->GetDevice(&srcDevice);
    job.destination->GetDevice(&dstDevice);
    if (!srcDevice || !dstDevice || srcDevice.Get() != dstDevice.Get()) {
        lastStatus.store(SpatialUpscalerInvalidInput, std::memory_order_release);
        return;
    }
    if (FAILED(srcDevice->GetDeviceRemovedReason())) {
        lastStatus.store(SpatialUpscalerDeviceLost, std::memory_order_release);
        return;
    }

    D3D11_TEXTURE2D_DESC srcDesc{};
    D3D11_TEXTURE2D_DESC dstDesc{};
    job.source->GetDesc(&srcDesc);
    job.destination->GetDesc(&dstDesc);
    if (srcDesc.Width == 0 || srcDesc.Height == 0 || dstDesc.Width == 0 || dstDesc.Height == 0 ||
        srcDesc.ArraySize != 1 || dstDesc.ArraySize != 1 ||
        srcDesc.SampleDesc.Count != 1 || dstDesc.SampleDesc.Count != 1 ||
        (srcDesc.BindFlags & D3D11_BIND_SHADER_RESOURCE) == 0 ||
        (dstDesc.BindFlags & D3D11_BIND_RENDER_TARGET) == 0) {
        lastStatus.store(SpatialUpscalerInvalidInput, std::memory_order_release);
        return;
    }

    const DXGI_FORMAT srvFormat = ResolveViewFormat(srcDesc.Format, (job.flags & SpatialUpscaleFlagSrcSrgb) != 0);
    const DXGI_FORMAT rtvFormat = ResolveViewFormat(dstDesc.Format, (job.flags & SpatialUpscaleFlagDstSrgb) != 0);
    if (srvFormat == DXGI_FORMAT_UNKNOWN || rtvFormat == DXGI_FORMAT_UNKNOWN) {
        lastStatus.store(SpatialUpscalerInvalidInput, std::memory_order_release);
        return;
    }

    std::lock_guard lock(mutex);
    if (pipeline.device.Get() != srcDevice.Get()) {
        pipeline = {};
        if (!pipeline.Initialize(srcDevice.Get())) {
            pipeline = {};
            lastStatus.store(SpatialUpscalerCompileFailed, std::memory_order_release);
            return;
        }
    }

    ComPtr<ID3D11DeviceContext> context;
    pipeline.device->GetImmediateContext(&context);
    if (!context) {
        lastStatus.store(SpatialUpscalerDrawFailed, std::memory_order_release);
        return;
    }

    D3D11_SHADER_RESOURCE_VIEW_DESC srvDesc{};
    srvDesc.Format = srvFormat;
    srvDesc.ViewDimension = D3D11_SRV_DIMENSION_TEXTURE2D;
    srvDesc.Texture2D.MostDetailedMip = 0;
    srvDesc.Texture2D.MipLevels = 1;

    D3D11_RENDER_TARGET_VIEW_DESC rtvDesc{};
    rtvDesc.Format = rtvFormat;
    rtvDesc.ViewDimension = D3D11_RTV_DIMENSION_TEXTURE2D;
    rtvDesc.Texture2D.MipSlice = 0;

    ComPtr<ID3D11ShaderResourceView> srv;
    ComPtr<ID3D11RenderTargetView> rtv;
    if (FAILED(pipeline.device->CreateShaderResourceView(job.source, &srvDesc, &srv)) ||
        FAILED(pipeline.device->CreateRenderTargetView(job.destination, &rtvDesc, &rtv))) {
        lastStatus.store(SpatialUpscalerDrawFailed, std::memory_order_release);
        return;
    }

    // Save every D3D11 immediate-context state we mutate.
    ID3D11RenderTargetView* savedRtvs[D3D11_SIMULTANEOUS_RENDER_TARGET_COUNT]{};
    ComPtr<ID3D11DepthStencilView> savedDsv;
    context->OMGetRenderTargets(D3D11_SIMULTANEOUS_RENDER_TARGET_COUNT, savedRtvs, &savedDsv);

    ComPtr<ID3D11BlendState> savedBlend;
    FLOAT savedBlendFactor[4]{};
    UINT savedSampleMask{};
    context->OMGetBlendState(&savedBlend, savedBlendFactor, &savedSampleMask);

    ComPtr<ID3D11DepthStencilState> savedDepth;
    UINT savedStencilRef{};
    context->OMGetDepthStencilState(&savedDepth, &savedStencilRef);

    ComPtr<ID3D11RasterizerState> savedRasterizer;
    context->RSGetState(&savedRasterizer);

    UINT savedViewportCount = D3D11_VIEWPORT_AND_SCISSORRECT_OBJECT_COUNT_PER_PIPELINE;
    D3D11_VIEWPORT savedViewports[D3D11_VIEWPORT_AND_SCISSORRECT_OBJECT_COUNT_PER_PIPELINE]{};
    context->RSGetViewports(&savedViewportCount, savedViewports);

    ComPtr<ID3D11InputLayout> savedInputLayout;
    D3D11_PRIMITIVE_TOPOLOGY savedTopology{};
    context->IAGetInputLayout(&savedInputLayout);
    context->IAGetPrimitiveTopology(&savedTopology);

    ComPtr<ID3D11ShaderResourceView> savedPsSrv;
    ComPtr<ID3D11Buffer> savedPsCb;
    context->PSGetShaderResources(0, 1, &savedPsSrv);
    context->PSGetConstantBuffers(0, 1, &savedPsCb);

    {
        SavedShader<ID3D11VertexShader, &ID3D11DeviceContext::VSGetShader, &ID3D11DeviceContext::VSSetShader>
            vs(*context.Get(), pipeline.vs.Get());
        SavedShader<ID3D11PixelShader, &ID3D11DeviceContext::PSGetShader, &ID3D11DeviceContext::PSSetShader>
            ps(*context.Get(), pipeline.ps.Get());
        SavedShader<ID3D11GeometryShader, &ID3D11DeviceContext::GSGetShader, &ID3D11DeviceContext::GSSetShader>
            gs(*context.Get(), nullptr);
        SavedShader<ID3D11HullShader, &ID3D11DeviceContext::HSGetShader, &ID3D11DeviceContext::HSSetShader>
            hs(*context.Get(), nullptr);
        SavedShader<ID3D11DomainShader, &ID3D11DeviceContext::DSGetShader, &ID3D11DeviceContext::DSSetShader>
            ds(*context.Get(), nullptr);

        // Bind destination RTV across slot 0 and clear slots 1..7 + DSV first so
        // binding job.source as an SRV cannot trigger a D3D11 RTV/SRV hazard.
        ID3D11RenderTargetView* drawRtvs[D3D11_SIMULTANEOUS_RENDER_TARGET_COUNT]{};
        drawRtvs[0] = rtv.Get();
        context->OMSetRenderTargets(D3D11_SIMULTANEOUS_RENDER_TARGET_COUNT, drawRtvs, nullptr);

        const float sharpness = ClampSharpness(job.sharpness);
        const float peakDenom = 8.0f + (5.0f - 8.0f) * sharpness;
        const UpscaleConstants cb{
            static_cast<float>(srcDesc.Width),
            static_cast<float>(srcDesc.Height),
            1.0f / static_cast<float>(dstDesc.Width),
            1.0f / static_cast<float>(dstDesc.Height),
            sharpness > 0.0f ? (-sharpness / peakDenom) : 0.0f,
            sharpness,
            static_cast<int32_t>(srcDesc.Width - 1),
            static_cast<int32_t>(srcDesc.Height - 1)
        };
        context->UpdateSubresource(pipeline.constants.Get(), 0, nullptr, &cb, 0, 0);

        const D3D11_VIEWPORT vp{
            0.0f, 0.0f,
            static_cast<float>(dstDesc.Width),
            static_cast<float>(dstDesc.Height),
            0.0f, 1.0f
        };
        context->RSSetViewports(1, &vp);
        context->RSSetState(pipeline.rasterizer.Get());
        context->OMSetDepthStencilState(pipeline.depth.Get(), 0);
        context->OMSetBlendState(pipeline.blend.Get(), nullptr, 0xffffffffu);
        context->IASetInputLayout(nullptr);
        context->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        context->PSSetShaderResources(0, 1, srv.GetAddressOf());
        context->PSSetConstantBuffers(0, 1, pipeline.constants.GetAddressOf());

        context->Draw(3, 0);

        // Unbind our SRV before restoring original RTVs to avoid any RTV/SRV hazard.
        ID3D11ShaderResourceView* nullSrv = nullptr;
        context->PSSetShaderResources(0, 1, &nullSrv);
    }

    // Restore all saved states in reverse dependency order.
    context->OMSetRenderTargets(D3D11_SIMULTANEOUS_RENDER_TARGET_COUNT, savedRtvs, savedDsv.Get());
    for (auto* savedRtv : savedRtvs) {
        if (savedRtv) savedRtv->Release();
    }
    context->PSSetShaderResources(0, 1, savedPsSrv.GetAddressOf());
    context->PSSetConstantBuffers(0, 1, savedPsCb.GetAddressOf());
    context->OMSetBlendState(savedBlend.Get(), savedBlendFactor, savedSampleMask);
    context->OMSetDepthStencilState(savedDepth.Get(), savedStencilRef);
    context->RSSetState(savedRasterizer.Get());
    context->RSSetViewports(savedViewportCount, savedViewports);
    context->IASetPrimitiveTopology(savedTopology);
    context->IASetInputLayout(savedInputLayout.Get());

    lastStatus.store(SpatialUpscalerOk, std::memory_order_release);
}

int GetSpatialUpscalerStatus() noexcept {
    return lastStatus.load(std::memory_order_acquire);
}

void ClearStagedSpatialUpscale() noexcept {
    std::lock_guard lock(mutex);
    for (auto& entry : staged) entry = {};
}

void ResetSpatialUpscaler() noexcept {
    std::lock_guard lock(mutex);
    for (auto& entry : staged) entry = {};
    lastStatus.store(SpatialUpscalerIdle, std::memory_order_release);
    // Never release COM resources on the owner thread when the actual cached
    // device was created with D3D11_CREATE_DEVICE_SINGLETHREADED.
    if (!pipeline.singleThreaded) {
        pipeline = {};
    }
}

}
