#pragma once
#include <d3dcompiler.h>
#pragma comment(lib, "d3dcompiler.lib")
#pragma comment(lib, "d3d12.lib")

namespace ugevr::d3d12 {
inline bool MonoTexture(ID3D12Device* device, Microsoft::WRL::ComPtr<ID3D12Resource>& resource,
                        UINT width, UINT height, DXGI_FORMAT format, D3D12_RESOURCE_FLAGS flags,
                        D3D12_RESOURCE_STATES state) noexcept {
    if (resource && resource->GetDesc().Width == width && resource->GetDesc().Height == height &&
        resource->GetDesc().Format == format) return true;
    resource.Reset();
    const D3D12_HEAP_PROPERTIES heap{D3D12_HEAP_TYPE_DEFAULT};
    const D3D12_RESOURCE_DESC desc{D3D12_RESOURCE_DIMENSION_TEXTURE2D, 0, width, height, 1, 1,
        format, {1, 0}, D3D12_TEXTURE_LAYOUT_UNKNOWN, flags};
    return SUCCEEDED(device->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &desc,
                                                      state, nullptr, IID_PPV_ARGS(&resource)));
}

inline void MonoBarrier(ID3D12GraphicsCommandList* list, ID3D12Resource* resource,
                        D3D12_RESOURCE_STATES before, D3D12_RESOURCE_STATES after) noexcept {
    D3D12_RESOURCE_BARRIER b{};
    b.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
    b.Transition = {resource, D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES, before, after};
    list->ResourceBarrier(1, &b);
}

// Match the D3D11 converter's Unity UV -> NDC convention. Keep depth history
// per eye. A discontinuity seeds history but never produces a warp layer.
struct MonoWarp {
    template<class T> using Ptr = Microsoft::WRL::ComPtr<T>;
    Ptr<ID3D12RootSignature> root;
    Ptr<ID3D12PipelineState> pipeline;
    Ptr<ID3D12DescriptorHeap> heap;
    Ptr<ID3D12Resource> depth[2][2], motion[2];
    unsigned slot{};
    bool seeded{};

    bool Initialize(ID3D12Device* device) noexcept {
        static constexpr char shader[] = R"(
Texture2D<float> z : register(t0);
Texture2D<float2> mv : register(t1);
Texture2D<float> history : register(t2);
RWTexture2D<float> snapshot : register(u0);
RWTexture2D<float4> vectors : register(u1);
[numthreads(8,8,1)]
void main(uint3 p : SV_DispatchThreadID) {
    uint w,h; z.GetDimensions(w,h);
    if (p.x >= w || p.y >= h) return;
    float2 v = mv[p.xy];
    float d = z[p.xy];
    int2 old = floor(float2(p.xy) + 0.5 - v * float2(w,h));
    float dz = d - history.Load(int3(old,0));
    if (any(old < 0) || any(old >= int2(w,h)) || abs(dz) > 0.15) dz = 0;
    snapshot[p.xy] = d;
    vectors[p.xy] = float4(v * float2(2,-2),dz,0);
})";
        Ptr<ID3DBlob> code, signature;
        D3D12_DESCRIPTOR_RANGE ranges[]{{D3D12_DESCRIPTOR_RANGE_TYPE_SRV, 3, 0, 0, 0},
                                        {D3D12_DESCRIPTOR_RANGE_TYPE_UAV, 2, 0, 0, 3}};
        D3D12_ROOT_PARAMETER param{};
        param.ParameterType = D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE;
        param.DescriptorTable = {2, ranges};
        D3D12_ROOT_SIGNATURE_DESC desc{1, &param};
        D3D12_DESCRIPTOR_HEAP_DESC hd{D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV, 10,
            D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE};
        if (FAILED(D3DCompile(shader, sizeof(shader)-1, nullptr, nullptr, nullptr, "main", "cs_5_0",
                0, 0, &code, nullptr)) ||
            FAILED(D3D12SerializeRootSignature(&desc, D3D_ROOT_SIGNATURE_VERSION_1, &signature, nullptr)) ||
            FAILED(device->CreateRootSignature(0, signature->GetBufferPointer(), signature->GetBufferSize(),
                IID_PPV_ARGS(&root))) || FAILED(device->CreateDescriptorHeap(&hd, IID_PPV_ARGS(&heap)))) return false;
        D3D12_COMPUTE_PIPELINE_STATE_DESC ps{};
        ps.pRootSignature = root.Get();
        ps.CS = {code->GetBufferPointer(), code->GetBufferSize()};
        return SUCCEEDED(device->CreateComputePipelineState(&ps, IID_PPV_ARGS(&pipeline)));
    }

    template<class Input, class Output>
    bool Record(ID3D12Device* device, ID3D12GraphicsCommandList* list,
                const Input& in, Output& out) noexcept {
        if (!pipeline && !Initialize(device)) return false;
        const auto w = in.width, h = in.height;
        if (!depth[0][0] || depth[0][0]->GetDesc().Width != w || depth[0][0]->GetDesc().Height != h)
            seeded = false;
        auto* descriptors = heap.Get();
        list->SetDescriptorHeaps(1, &descriptors);
        list->SetComputeRootSignature(root.Get());
        list->SetPipelineState(pipeline.Get());
        auto cpu = heap->GetCPUDescriptorHandleForHeapStart();
        auto gpu = heap->GetGPUDescriptorHandleForHeapStart();
        const auto stride = device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        for (unsigned i = 0; i < 2; ++i) {
            constexpr auto read = D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE;
            constexpr auto write = D3D12_RESOURCE_STATE_UNORDERED_ACCESS;
            constexpr auto copy = D3D12_RESOURCE_STATE_COPY_DEST;
            constexpr auto rt = D3D12_RESOURCE_STATE_RENDER_TARGET;
            constexpr auto ua = D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS;
            for (auto& d : depth[i])
                if (!MonoTexture(device, d, w, h, DXGI_FORMAT_R32_TYPELESS, ua, copy)) return false;
            if (!MonoTexture(device, motion[i], w, h, DXGI_FORMAT_R16G16B16A16_FLOAT,
                ua | D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET, rt)) return false;
            auto* previous = depth[i][1-slot].Get();
            auto* current = depth[i][slot].Get();
            auto* vectors = motion[i].Get();
            auto z = in.depth[i]->GetDesc();
            auto m = in.motion[i]->GetDesc();
            if ((z.Flags | m.Flags) & D3D12_RESOURCE_FLAG_DENY_SHADER_RESOURCE) return false;
            auto format = z.Format == DXGI_FORMAT_R24G8_TYPELESS ? DXGI_FORMAT_R24_UNORM_X8_TYPELESS :
                z.Format == DXGI_FORMAT_R32G8X24_TYPELESS ? DXGI_FORMAT_R32_FLOAT_X8X24_TYPELESS :
                z.Format == DXGI_FORMAT_R32_TYPELESS ? DXGI_FORMAT_R32_FLOAT : DXGI_FORMAT_UNKNOWN;
            if (format == DXGI_FORMAT_UNKNOWN || (m.Format != DXGI_FORMAT_R16G16_FLOAT &&
                m.Format != DXGI_FORMAT_R16G16_TYPELESS)) return false;
            auto srv = [&](ID3D12Resource* resource, DXGI_FORMAT f) {
                D3D12_SHADER_RESOURCE_VIEW_DESC v{};
                v.Format = f;
                v.ViewDimension = D3D12_SRV_DIMENSION_TEXTURE2D;
                v.Shader4ComponentMapping = D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING;
                v.Texture2D.MipLevels = 1;
                device->CreateShaderResourceView(resource, &v, cpu);
                cpu.ptr += stride;
            };
            srv(in.depth[i], format);
            srv(in.motion[i], DXGI_FORMAT_R16G16_FLOAT);
            srv(previous, DXGI_FORMAT_R32_FLOAT);
            D3D12_UNORDERED_ACCESS_VIEW_DESC u{};
            u.ViewDimension = D3D12_UAV_DIMENSION_TEXTURE2D;
            u.Format = DXGI_FORMAT_R32_FLOAT;
            device->CreateUnorderedAccessView(current, nullptr, &u, cpu);
            cpu.ptr += stride;
            u.Format = DXGI_FORMAT_R16G16B16A16_FLOAT;
            device->CreateUnorderedAccessView(vectors, nullptr, &u, cpu);
            cpu.ptr += stride;
            MonoBarrier(list, previous, copy, read);
            MonoBarrier(list, current, copy, write);
            MonoBarrier(list, vectors, rt, write);
            list->SetComputeRootDescriptorTable(0, gpu);
            gpu.ptr += 5 * stride;
            list->Dispatch((w+7)/8, (h+7)/8, 1);
            MonoBarrier(list, previous, read, copy);
            MonoBarrier(list, current, write, copy);
            MonoBarrier(list, vectors, write, rt);
            if (seeded && in.history) {
                out.depth[i] = current;
                out.motion[i] = vectors;
            }
        }
        seeded = true;
        slot = 1-slot;
        return true;
    }
};
}
