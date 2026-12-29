#include "D3D12HiddenAreaDepth.h"

namespace ugevr::d3d12 {

static DXGI_FORMAT DepthFormat(DXGI_FORMAT storage) noexcept {
    switch (storage) {
    case DXGI_FORMAT_D16_UNORM:
    case DXGI_FORMAT_R16_TYPELESS: return DXGI_FORMAT_D16_UNORM;
    case DXGI_FORMAT_D24_UNORM_S8_UINT:
    case DXGI_FORMAT_R24G8_TYPELESS: return DXGI_FORMAT_D24_UNORM_S8_UINT;
    case DXGI_FORMAT_D32_FLOAT:
    case DXGI_FORMAT_R32_TYPELESS: return DXGI_FORMAT_D32_FLOAT;
    case DXGI_FORMAT_D32_FLOAT_S8X24_UINT:
    case DXGI_FORMAT_R32G8X24_TYPELESS: return DXGI_FORMAT_D32_FLOAT_S8X24_UINT;
    default: return DXGI_FORMAT_UNKNOWN;
    }
}

bool D3D12HiddenAreaDepth::Upload(UINT eye, const HiddenAreaMesh& mesh) noexcept {
    if (mesh.xy.size() % 2 || mesh.xy.size() > HiddenAreaMesh::Limit * 2) return false;
    return Upload(eye, mesh.xy.data(), static_cast<UINT>(mesh.xy.size() / 2), mesh.generation);
}

bool D3D12HiddenAreaDepth::Upload(UINT eye, const float* xy, UINT count, uint64_t generation) noexcept {
    if (eye > 1 || !fence || !generation || !xy || !count || count % 3 ||
        count > HiddenAreaMesh::Limit || FAILED(device->GetDeviceRemovedReason())) return false;
    for (UINT i = 0; i < count * 2; ++i) if (!std::isfinite(xy[i])) return false;
    auto& mask = masks[eye];
    if (mask.generation == generation) return mask.count == count;
    Collect();
    D3D12_HEAP_PROPERTIES upload{};
    upload.Type = D3D12_HEAP_TYPE_UPLOAD;
    D3D12_RESOURCE_DESC desc{};
    desc.Dimension = D3D12_RESOURCE_DIMENSION_BUFFER;
    desc.Layout = D3D12_TEXTURE_LAYOUT_ROW_MAJOR;
    const size_t bytes = 2 * count * sizeof(float);
    desc.Width = bytes;
    desc.Height = desc.DepthOrArraySize = desc.MipLevels = 1;
    desc.SampleDesc.Count = 1;
    Ptr<ID3D12Resource> vertices;
    if (FAILED(device->CreateCommittedResource(&upload, D3D12_HEAP_FLAG_NONE, &desc,
        D3D12_RESOURCE_STATE_GENERIC_READ, nullptr, IID_PPV_ARGS(&vertices)))) return false;
    const D3D12_RANGE noRead{};
    void* mapped{};
    if (FAILED(vertices->Map(0, &noRead, &mapped))) return false;
    std::memcpy(mapped, xy, bytes);
    vertices->Unmap(0, nullptr);
    // Never overwrite an upload. Each recorded draw owns its old immutable
    // buffer and attachment until the original frame fence retires.
    mask = {vertices, count, generation};
    return true;
}

void D3D12HiddenAreaDepth::Clear() noexcept {
    for (auto& mask : masks) mask = {};
    Collect();
}

ID3D12PipelineState* D3D12HiddenAreaDepth::Prepare(UINT eye, ID3D12Resource* depth, bool reversed) noexcept {
    if (eye > 1 || !masks[eye].vertices || !Owns(depth)) return nullptr;
    const auto desc = depth->GetDesc();
    const auto format = DepthFormat(desc.Format);
    if (!format || desc.Dimension != D3D12_RESOURCE_DIMENSION_TEXTURE2D || desc.DepthOrArraySize != 1 ||
        !(desc.Flags & D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL) || desc.SampleDesc.Quality) return nullptr;
    const UINT samples = desc.SampleDesc.Count;
    for (auto& p : pipelines) {
        if (p.format == format && p.samples == samples && p.reversed == reversed) return p.state.Get();
        if (p.state) continue;
        const D3D12_DESCRIPTOR_HEAP_DESC views{D3D12_DESCRIPTOR_HEAP_TYPE_DSV, 1, D3D12_DESCRIPTOR_HEAP_FLAG_NONE, 0};
        if (!heap && FAILED(device->CreateDescriptorHeap(&views, IID_PPV_ARGS(&heap)))) return nullptr;
        if (!root && !CreateRoot({0, nullptr, 0, nullptr,
            D3D12_ROOT_SIGNATURE_FLAG_ALLOW_INPUT_ASSEMBLER_INPUT_LAYOUT})) return nullptr;
        auto& shader = vs[reversed ? 1 : 0];
        const char* source = reversed ?
            "float4 VS(float2 p:POSITION):SV_Position{return float4(p,1,1);}" :
            "float4 VS(float2 p:POSITION):SV_Position{return float4(p,0,1);}";
        if (!shader && !Compile(source, "VS", "vs_5_0", &shader)) return nullptr;
        const D3D12_INPUT_ELEMENT_DESC position{"POSITION", 0, DXGI_FORMAT_R32G32_FLOAT, 0, 0,
                                                D3D12_INPUT_CLASSIFICATION_PER_VERTEX_DATA, 0};
        D3D12_GRAPHICS_PIPELINE_STATE_DESC d{};
        d.pRootSignature = root.Get();
        d.VS = {shader->GetBufferPointer(), shader->GetBufferSize()};
        d.InputLayout = {&position, 1};
        d.PrimitiveTopologyType = D3D12_PRIMITIVE_TOPOLOGY_TYPE_TRIANGLE;
        d.SampleMask = UINT_MAX;
        d.SampleDesc = desc.SampleDesc;
        d.DSVFormat = format;
        d.RasterizerState.FillMode = D3D12_FILL_MODE_SOLID;
        d.RasterizerState.CullMode = D3D12_CULL_MODE_NONE;
        d.RasterizerState.DepthClipEnable = TRUE;
        d.RasterizerState.MultisampleEnable = samples > 1;
        d.DepthStencilState.DepthEnable = TRUE;
        d.DepthStencilState.DepthFunc = D3D12_COMPARISON_FUNC_ALWAYS;
        d.DepthStencilState.DepthWriteMask = D3D12_DEPTH_WRITE_MASK_ALL;
        d.BlendState.RenderTarget[0].RenderTargetWriteMask = 0;
        if (FAILED(device->CreateGraphicsPipelineState(&d, IID_PPV_ARGS(&p.state)))) return nullptr;
        p.format = format;
        p.samples = samples;
        p.reversed = reversed;
        return p.state.Get();
    }
    return nullptr;
}

bool D3D12HiddenAreaDepth::Ready(UINT eye, ID3D12Resource* depth, bool reversed, UINT queued) noexcept {
    return Collect() > queued && Prepare(eye, depth, reversed);
}

bool D3D12HiddenAreaDepth::Record(ID3D12GraphicsCommandList* list, UINT eye, ID3D12Resource* depth,
                                 bool reversed, uint64_t next) noexcept {
    if (!CanRecord(list, next) || !Collect()) return false;
    auto* state = Prepare(eye, depth, reversed);
    if (!state) return false;
    const auto& mask = masks[eye];
    Hold(mask.vertices.Get(), depth, next);
    const auto desc = depth->GetDesc();
    const auto handle = heap->GetCPUDescriptorHandleForHeapStart();
    D3D12_DEPTH_STENCIL_VIEW_DESC view{};
    view.Format = DepthFormat(desc.Format);
    view.ViewDimension = desc.SampleDesc.Count > 1 ? D3D12_DSV_DIMENSION_TEXTURE2DMS : D3D12_DSV_DIMENSION_TEXTURE2D;
    device->CreateDepthStencilView(depth, &view, handle);
    Bind(list, state, desc);
    constexpr UINT stride = 2 * sizeof(float);
    const D3D12_VERTEX_BUFFER_VIEW buffer{mask.vertices->GetGPUVirtualAddress(), mask.count * stride, stride};
    list->IASetVertexBuffers(0, 1, &buffer);
    list->OMSetRenderTargets(0, nullptr, FALSE, &handle);
    list->DrawInstanced(mask.count, 1, 0, 0);
    list->OMSetRenderTargets(0, nullptr, FALSE, nullptr);
    return true;
}

}
