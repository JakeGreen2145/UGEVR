#include "D3D12SpatialUpscaler.h"
#include <d3dcompiler.h>
#include <algorithm>
#include <cmath>
#include <cstring>

namespace ugevr::d3d12 {

RasterPass::RasterPass(ID3D12Device* owner, ID3D12Fence* completion) noexcept : device(owner) {
    if (Owns(completion)) fence = completion;
}

bool RasterPass::Owns(ID3D12DeviceChild* object) const noexcept {
    Ptr<ID3D12Device> owner;
    return device && object && SUCCEEDED(object->GetDevice(IID_PPV_ARGS(&owner))) && owner.Get() == device.Get();
}

bool RasterPass::CanRecord(ID3D12GraphicsCommandList* list, uint64_t next) const noexcept {
    return fence && next && next != UINT64_MAX && next > fence->GetCompletedValue() &&
        Owns(list) && list->GetType() == D3D12_COMMAND_LIST_TYPE_DIRECT &&
        SUCCEEDED(device->GetDeviceRemovedReason());
}

UINT RasterPass::Collect() noexcept {
    const auto done = fence ? fence->GetCompletedValue() : 0;
    UINT free = 0;
    for (auto& slot : flights) {
        if (slot.retire && done != UINT64_MAX && done >= slot.retire) slot = {};
        if (!slot.retire) ++free;
    }
    return free;
}

// Call only after checking capacity for the whole draw or stereo pair.
UINT RasterPass::Hold(ID3D12Resource* a, ID3D12Resource* b, uint64_t next) noexcept {
    UINT i = 0;
    while (flights[i].retire) ++i;
    flights[i] = {a, b, next, ++lastTag};
    return i;
}

bool RasterPass::Compile(const char* source, const char* entry, const char* profile, ID3DBlob** output) noexcept {
    // Keep the module loaded through the last shader blob release.
    if (!compiler) compiler = LoadLibraryExW(L"d3dcompiler_47.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (!compiler) return false;
    const auto address = GetProcAddress(compiler, "D3DCompile");
    decltype(&D3DCompile) compile{};
    std::memcpy(&compile, &address, sizeof(compile));
    return compile && SUCCEEDED(compile(source, std::strlen(source), nullptr, nullptr, nullptr,
                                        entry, profile, 0, 0, output, nullptr));
}

bool RasterPass::CreateRoot(const D3D12_ROOT_SIGNATURE_DESC& desc) noexcept {
    Ptr<ID3DBlob> bytes;
    return SUCCEEDED(D3D12SerializeRootSignature(&desc, D3D_ROOT_SIGNATURE_VERSION_1, &bytes, nullptr)) &&
        SUCCEEDED(device->CreateRootSignature(0, bytes->GetBufferPointer(), bytes->GetBufferSize(),
                                              IID_PPV_ARGS(&root)));
}

void RasterPass::Bind(ID3D12GraphicsCommandList* list, ID3D12PipelineState* state,
                      const D3D12_RESOURCE_DESC& d) const noexcept {
    const D3D12_VIEWPORT viewport{0, 0, static_cast<float>(d.Width), static_cast<float>(d.Height), 0, 1};
    const D3D12_RECT scissor{0, 0, static_cast<LONG>(d.Width), static_cast<LONG>(d.Height)};
    list->RSSetViewports(1, &viewport);
    list->RSSetScissorRects(1, &scissor);
    list->SetGraphicsRootSignature(root.Get());
    list->SetPipelineState(state);
    list->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
}

namespace {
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

// Keep the footprint, peak and alpha interpolation in sync with D3D11SpatialUpscaler.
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

bool DistinctEyes(const Stereo& p) noexcept {
    return p.left.resource != p.right.resource && p.target.resource != p.secondTarget.resource &&
        p.left.resource != p.secondTarget.resource && p.right.resource != p.target.resource;
}

bool ValidTexture(Texture texture, bool target) noexcept {
    const auto d = texture.resource->GetDesc();
    if (d.Dimension != D3D12_RESOURCE_DIMENSION_TEXTURE2D || d.DepthOrArraySize != 1 ||
        d.SampleDesc.Count != 1 || d.SampleDesc.Quality ||
        (target ? !(d.Flags & D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET) :
                  (d.Flags & D3D12_RESOURCE_FLAG_DENY_SHADER_RESOURCE) != 0)) return false;
    switch (texture.state) {
    case D3D12_RESOURCE_STATE_COMMON:
    case D3D12_RESOURCE_STATE_COPY_SOURCE:
    case D3D12_RESOURCE_STATE_COPY_DEST: return true;
    case D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE:
        return !(d.Flags & D3D12_RESOURCE_FLAG_DENY_SHADER_RESOURCE);
    case D3D12_RESOURCE_STATE_RENDER_TARGET:
        return (d.Flags & D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET) != 0;
    default: return false;
    }
}

void Transition(ID3D12GraphicsCommandList* list, Texture texture, D3D12_RESOURCE_STATES use, bool restore) noexcept {
    if (texture.state == use) return;
    D3D12_RESOURCE_BARRIER barrier{};
    barrier.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
    barrier.Transition = {texture.resource, 0, restore ? use : texture.state, restore ? texture.state : use};
    list->ResourceBarrier(1, &barrier);
}
}

bool D3D12SpatialUpscaler::Initialize() noexcept {
    if (!fence || FAILED(device->GetDeviceRemovedReason())) return false;
    if (root) return true;
    if (!Compile(kShaderSource, "VS", "vs_5_0", &vs) || !Compile(kShaderSource, "PS", "ps_5_0", &ps)) return false;
    D3D12_DESCRIPTOR_HEAP_DESC heap{D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV, Capacity,
                                   D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE, 0};
    if (FAILED(device->CreateDescriptorHeap(&heap, IID_PPV_ARGS(&srv)))) return false;
    stride = device->GetDescriptorHandleIncrementSize(heap.Type);
    // CPU-only RTV descriptors are consumed immediately by OMSetRenderTargets.
    heap = {D3D12_DESCRIPTOR_HEAP_TYPE_RTV, 1, D3D12_DESCRIPTOR_HEAP_FLAG_NONE, 0};
    if (FAILED(device->CreateDescriptorHeap(&heap, IID_PPV_ARGS(&rtv)))) return false;
    const D3D12_DESCRIPTOR_RANGE range{D3D12_DESCRIPTOR_RANGE_TYPE_SRV, 1, 0, 0, 0};
    D3D12_ROOT_PARAMETER params[2]{};
    params[0].ParameterType = D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE;
    params[0].DescriptorTable = {1, &range};
    params[0].ShaderVisibility = D3D12_SHADER_VISIBILITY_PIXEL;
    params[1].ParameterType = D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS;
    params[1].Constants = {0, 0, 8};
    params[1].ShaderVisibility = D3D12_SHADER_VISIBILITY_PIXEL;
    return CreateRoot({2, params, 0, nullptr, D3D12_ROOT_SIGNATURE_FLAG_NONE});
}

ID3D12PipelineState* D3D12SpatialUpscaler::Prepare(Texture source, Texture destination, UINT flags) noexcept {
    if (flags > 3 || source.resource == destination.resource || !Owns(source.resource) ||
        !Owns(destination.resource) || !ValidTexture(source, false) || !ValidTexture(destination, true)) return nullptr;
    const auto input = ResolveViewFormat(source.resource->GetDesc().Format, (flags & 1) != 0);
    const auto output = ResolveViewFormat(destination.resource->GetDesc().Format, (flags & 2) != 0);
    if (!input || !output || !Initialize()) return nullptr;
    for (auto& p : pipelines) {
        if (p.format == output) return p.state.Get();
        if (p.state) continue;
        D3D12_GRAPHICS_PIPELINE_STATE_DESC d{};
        d.pRootSignature = root.Get();
        d.VS = {vs->GetBufferPointer(), vs->GetBufferSize()};
        d.PS = {ps->GetBufferPointer(), ps->GetBufferSize()};
        d.RasterizerState.FillMode = D3D12_FILL_MODE_SOLID;
        d.RasterizerState.CullMode = D3D12_CULL_MODE_NONE;
        d.RasterizerState.DepthClipEnable = TRUE;
        d.BlendState.RenderTarget[0].RenderTargetWriteMask = D3D12_COLOR_WRITE_ENABLE_ALL;
        d.SampleMask = UINT_MAX;
        d.SampleDesc.Count = 1;
        d.PrimitiveTopologyType = D3D12_PRIMITIVE_TOPOLOGY_TYPE_TRIANGLE;
        d.NumRenderTargets = 1;
        d.RTVFormats[0] = output;
        if (FAILED(device->CreateGraphicsPipelineState(&d, IID_PPV_ARGS(&p.state)))) return nullptr;
        p.format = output;
        return p.state.Get();
    }
    return nullptr;
}

void D3D12SpatialUpscaler::Draw(ID3D12GraphicsCommandList* list, Texture source, Texture destination,
                               float sharpness, UINT flags, uint64_t next, ID3D12PipelineState* pso) noexcept {
    const auto offset = Hold(source.resource, destination.resource, next) * stride;
    auto cpu = srv->GetCPUDescriptorHandleForHeapStart();
    auto gpu = srv->GetGPUDescriptorHandleForHeapStart();
    cpu.ptr += offset;
    gpu.ptr += offset;
    const auto src = source.resource->GetDesc(), dst = destination.resource->GetDesc();
    D3D12_SHADER_RESOURCE_VIEW_DESC view{};
    view.Format = ResolveViewFormat(src.Format, (flags & 1) != 0);
    view.ViewDimension = D3D12_SRV_DIMENSION_TEXTURE2D;
    view.Shader4ComponentMapping = D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING;
    view.Texture2D.MipLevels = 1;
    device->CreateShaderResourceView(source.resource, &view, cpu);
    const auto target = rtv->GetCPUDescriptorHandleForHeapStart();
    D3D12_RENDER_TARGET_VIEW_DESC color{};
    color.Format = ResolveViewFormat(dst.Format, (flags & 2) != 0);
    color.ViewDimension = D3D12_RTV_DIMENSION_TEXTURE2D;
    device->CreateRenderTargetView(destination.resource, &color, target);

    const float s = std::isfinite(sharpness) ? std::clamp(sharpness, 0.f, 1.f) : 0.6f;
    const struct { float w, h, invW, invH, peak, amount; int maxX, maxY; } constants{
        static_cast<float>(src.Width), static_cast<float>(src.Height),
        1.f / static_cast<float>(dst.Width), 1.f / static_cast<float>(dst.Height),
        -s / (8.f - 3.f * s), s, static_cast<int>(src.Width - 1), static_cast<int>(src.Height - 1)};
    Transition(list, source, D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE, false);
    Transition(list, destination, D3D12_RESOURCE_STATE_RENDER_TARGET, false);
    Bind(list, pso, dst);
    list->SetDescriptorHeaps(1, srv.GetAddressOf());
    list->SetGraphicsRootDescriptorTable(0, gpu);
    list->SetGraphicsRoot32BitConstants(1, 8, &constants, 0);
    list->OMSetRenderTargets(1, &target, FALSE, nullptr);
    list->DrawInstanced(3, 1, 0, 0);
    list->OMSetRenderTargets(0, nullptr, FALSE, nullptr);
    Transition(list, destination, D3D12_RESOURCE_STATE_RENDER_TARGET, true);
    Transition(list, source, D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE, true);
}

bool D3D12SpatialUpscaler::RecordUpscale(ID3D12GraphicsCommandList* list, Texture source, Texture destination,
                                        float sharpness, UINT flags, uint64_t next) noexcept {
    if (!CanRecord(list, next) || !Collect()) return false;
    auto* pso = Prepare(source, destination, flags);
    if (!pso) return false;
    Draw(list, source, destination, sharpness, flags, next, pso);
    return true;
}

bool D3D12SpatialUpscaler::PreparePair(const Stereo& p, UINT left, UINT right, UINT queuedPairs) noexcept {
    return Collect() / 2 > queuedPairs && DistinctEyes(p) &&
        Prepare(p.left, p.target, left) && Prepare(p.right, p.secondTarget, right);
}

bool D3D12SpatialUpscaler::RecordPair(ID3D12GraphicsCommandList* list, const Stereo& p, float sharpness,
                                     UINT left, UINT right, uint64_t next) noexcept {
    if (!CanRecord(list, next) || Collect() < 2 || !DistinctEyes(p)) return false;
    auto* a = Prepare(p.left, p.target, left);
    auto* b = Prepare(p.right, p.secondTarget, right);
    if (!a || !b) return false;
    Draw(list, p.left, p.target, sharpness, left, next, a);
    Draw(list, p.right, p.secondTarget, sharpness, right, next, b);
    return true;
}

}
