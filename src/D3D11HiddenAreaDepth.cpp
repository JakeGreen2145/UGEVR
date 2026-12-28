#include "D3D11HiddenAreaDepth.h"
#include "HiddenAreaMesh.h"
#include <d3dcompiler.h>
#include <wrl/client.h>
#include <mutex>

namespace ugevr {
namespace {
using Microsoft::WRL::ComPtr;

struct Vertex { float x, y, z; };
struct Mask {
    ComPtr<ID3D11Buffer> vertices;
    uint64_t generation{};
    UINT count{};
};
struct Pipeline {
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11VertexShader> vs;
    ComPtr<ID3D11PixelShader> ps;
    ComPtr<ID3D11InputLayout> layout;
    ComPtr<ID3D11RasterizerState> rasterizer;
    ComPtr<ID3D11DepthStencilState> depth;
    ComPtr<ID3D11BlendState> blend;
    Mask masks[4];

    bool Initialize(ID3D11Device* owner) noexcept {
        struct Compiler {
            HMODULE module = LoadLibraryExW(L"d3dcompiler_47.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
            ~Compiler() { if (module) FreeLibrary(module); }
        } compiler;
        const auto compile = compiler.module ? reinterpret_cast<decltype(&D3DCompile)>(
            GetProcAddress(compiler.module, "D3DCompile")) : nullptr;
        if (!compile) return false;
        constexpr char source[] =
            "float4 Vert(float3 p : POSITION) : SV_Position { return float4(p, 1); }\n"
            "float4 Frag() : SV_Target { return 0; }\n";
        ComPtr<ID3DBlob> vertexCode, pixelCode;
        if (FAILED(compile(source, sizeof(source) - 1, nullptr, nullptr, nullptr, "Vert", "vs_4_0",
                           0, 0, &vertexCode, nullptr)) ||
            FAILED(compile(source, sizeof(source) - 1, nullptr, nullptr, nullptr, "Frag", "ps_4_0",
                           0, 0, &pixelCode, nullptr))) return false;

        const D3D11_INPUT_ELEMENT_DESC position{
            "POSITION", 0, DXGI_FORMAT_R32G32B32_FLOAT, 0, 0, D3D11_INPUT_PER_VERTEX_DATA, 0
        };
        D3D11_RASTERIZER_DESC rs{};
        rs.FillMode = D3D11_FILL_SOLID;
        rs.CullMode = D3D11_CULL_NONE;
        rs.DepthClipEnable = TRUE;
        rs.MultisampleEnable = TRUE;
        D3D11_DEPTH_STENCIL_DESC ds{};
        ds.DepthEnable = TRUE;
        ds.DepthWriteMask = D3D11_DEPTH_WRITE_MASK_ALL;
        ds.DepthFunc = D3D11_COMPARISON_ALWAYS;
        D3D11_BLEND_DESC bs{}; // Zero color write mask on every target.
        if (FAILED(owner->CreateVertexShader(vertexCode->GetBufferPointer(), vertexCode->GetBufferSize(), nullptr, &vs)) ||
            FAILED(owner->CreatePixelShader(pixelCode->GetBufferPointer(), pixelCode->GetBufferSize(), nullptr, &ps)) ||
            FAILED(owner->CreateInputLayout(&position, 1, vertexCode->GetBufferPointer(), vertexCode->GetBufferSize(), &layout)) ||
            FAILED(owner->CreateRasterizerState(&rs, &rasterizer)) ||
            FAILED(owner->CreateDepthStencilState(&ds, &depth)) ||
            FAILED(owner->CreateBlendState(&bs, &blend))) return false;
        device = owner;
        return true;
    }
};

std::mutex mutex;
Pipeline pipeline;

// Unity can leave class instances bound alongside a shader.
template<class Shader, auto Get, auto Set>
struct SavedShader {
    ID3D11DeviceContext& context;
    ComPtr<Shader> shader;
    ID3D11ClassInstance* instances[D3D11_SHADER_MAX_INTERFACES]{};
    UINT count = D3D11_SHADER_MAX_INTERFACES;

    SavedShader(ID3D11DeviceContext& ctx, Shader* replacement) : context(ctx) {
        (context.*Get)(&shader, instances, &count);
        (context.*Set)(replacement, nullptr, 0);
    }
    ~SavedShader() {
        (context.*Set)(shader.Get(), instances, count);
        for (UINT i = 0; i < count; ++i) instances[i]->Release();
    }
};
}

bool PrepareHiddenAreaDepth(ID3D11Device* device, const HiddenAreaMesh& mesh, int eventId) noexcept {
    if (!device || static_cast<unsigned>(eventId) >= 4) return false;
    std::lock_guard lock(mutex);
    if (pipeline.device.Get() != device) {
        pipeline = {};
        if (!pipeline.Initialize(device)) return false;
    }
    auto& mask = pipeline.masks[eventId];
    if (mesh.generation && mask.generation == mesh.generation) return true;
    mask = {};
    if (!mesh.generation || mesh.xy.empty() || mesh.xy.size() % 6 || mesh.xy.size() > HiddenAreaMesh::Limit * 2)
        return false;
    try {
        std::vector<Vertex> vertices(mesh.xy.size() / 2);
        const float z = (eventId & 2) ? 1.0f : 0.0f;
        for (size_t i = 0; i < vertices.size(); ++i)
            vertices[i] = {mesh.xy[i * 2], mesh.xy[i * 2 + 1], z};
        D3D11_BUFFER_DESC desc{};
        desc.ByteWidth = static_cast<UINT>(vertices.size() * sizeof(Vertex));
        desc.Usage = D3D11_USAGE_IMMUTABLE;
        desc.BindFlags = D3D11_BIND_VERTEX_BUFFER;
        const D3D11_SUBRESOURCE_DATA data{vertices.data(), 0, 0};
        if (FAILED(device->CreateBuffer(&desc, &data, &mask.vertices))) return false;
        mask.generation = mesh.generation;
        mask.count = static_cast<UINT>(vertices.size());
        return true;
    } catch (...) { return false; }
}

void __stdcall HiddenAreaDepthEvent(int eventId) noexcept {
    if (static_cast<unsigned>(eventId) >= 4) return;
    std::lock_guard lock(mutex);
    const auto& mask = pipeline.masks[eventId];
    if (!mask.vertices) return;
    ComPtr<ID3D11DeviceContext> context;
    pipeline.device->GetImmediateContext(&context);
    ComPtr<ID3D11DepthStencilView> view;
    context->OMGetRenderTargets(0, nullptr, &view);
    if (!view) return;
    D3D11_DEPTH_STENCIL_VIEW_DESC viewDesc{};
    view->GetDesc(&viewDesc);
    if (viewDesc.Flags & D3D11_DSV_READ_ONLY_DEPTH) return;

    ComPtr<ID3D11InputLayout> layout;
    D3D11_PRIMITIVE_TOPOLOGY topology{};
    ComPtr<ID3D11Buffer> vertexBuffer;
    UINT stride{}, offset{};
    ComPtr<ID3D11RasterizerState> rasterizer;
    ComPtr<ID3D11DepthStencilState> depth;
    UINT stencil{};
    ComPtr<ID3D11BlendState> blend;
    FLOAT factor[4]{};
    UINT sampleMask{};
    context->IAGetInputLayout(&layout);
    context->IAGetPrimitiveTopology(&topology);
    context->IAGetVertexBuffers(0, 1, &vertexBuffer, &stride, &offset);
    context->RSGetState(&rasterizer);
    context->OMGetDepthStencilState(&depth, &stencil);
    context->OMGetBlendState(&blend, factor, &sampleMask);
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

    const UINT vertexStride = sizeof(Vertex), vertexOffset = 0;
    context->IASetInputLayout(pipeline.layout.Get());
    context->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
    context->IASetVertexBuffers(0, 1, mask.vertices.GetAddressOf(), &vertexStride, &vertexOffset);
    context->RSSetState(pipeline.rasterizer.Get());
    context->OMSetDepthStencilState(pipeline.depth.Get(), 0);
    context->OMSetBlendState(pipeline.blend.Get(), nullptr, 0xffffffff);
    context->Draw(mask.count, 0);

    context->OMSetBlendState(blend.Get(), factor, sampleMask);
    context->OMSetDepthStencilState(depth.Get(), stencil);
    context->RSSetState(rasterizer.Get());
    context->IASetVertexBuffers(0, 1, vertexBuffer.GetAddressOf(), &stride, &offset);
    context->IASetPrimitiveTopology(topology);
    context->IASetInputLayout(layout.Get());
}

void ResetHiddenAreaDepth() noexcept {
    std::lock_guard lock(mutex);
    pipeline = {};
}
}
