#include "D3D11HiddenAreaDepth.h"
#include "HiddenAreaMesh.h"
#include <d3dcompiler.h>
#include <wrl/client.h>
#include <mutex>

namespace ugevr {
namespace {
using Microsoft::WRL::ComPtr;

struct Vertex { float x, y, z; };
struct StagedMask {
    ComPtr<ID3D11Device> device;
    ID3D11Resource* expectedColor = nullptr; // Identity only. The eye lease owns the resource.
    std::vector<Vertex> vertices;
    uint64_t generation{};
    bool deferredDevice = false;
};
struct GpuMask {
    ComPtr<ID3D11Buffer> vertices;
    uint64_t generation{};
    UINT count{};
};
struct Pipeline {
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11VertexShader> vs;
    ComPtr<ID3D11InputLayout> layout;
    ComPtr<ID3D11RasterizerState> rasterizer;
    ComPtr<ID3D11DepthStencilState> depth;
    ComPtr<ID3D11BlendState> blend;
    GpuMask masks[4];
    bool singleThreaded = false;

    // Must run strictly on the graphics/render thread (Unity 2017 D3D11 devices
    // may be created with D3D11_CREATE_DEVICE_SINGLETHREADED).
    bool Initialize(ID3D11Device* owner) noexcept {
        singleThreaded = (owner->GetCreationFlags() & D3D11_CREATE_DEVICE_SINGLETHREADED) != 0;
        struct Compiler {
            HMODULE module = LoadLibraryExW(L"d3dcompiler_47.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
            ~Compiler() { if (module) FreeLibrary(module); }
        } compiler;
        const auto compile = compiler.module ? reinterpret_cast<decltype(&D3DCompile)>(
            GetProcAddress(compiler.module, "D3DCompile")) : nullptr;
        if (!compile) return false;
        constexpr char source[] =
            "float4 Vert(float3 p : POSITION) : SV_Position { return float4(p, 1); }\n";
        ComPtr<ID3DBlob> vertexCode;
        if (FAILED(compile(source, sizeof(source) - 1, nullptr, nullptr, nullptr, "Vert", "vs_4_0",
                           0, 0, &vertexCode, nullptr))) return false;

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
            FAILED(owner->CreateInputLayout(&position, 1, vertexCode->GetBufferPointer(), vertexCode->GetBufferSize(), &layout)) ||
            FAILED(owner->CreateRasterizerState(&rs, &rasterizer)) ||
            FAILED(owner->CreateDepthStencilState(&ds, &depth)) ||
            FAILED(owner->CreateBlendState(&bs, &blend))) return false;
        device = owner;
        return true;
    }
};

std::mutex mutex;
StagedMask staged[4];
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

// CPU-only staging callable safely from Unity's main thread; all ID3D11Device
// resource creation is deferred to HiddenAreaDepthEvent on the render thread.
bool PrepareHiddenAreaDepth(ID3D11Device* device, const HiddenAreaMesh& mesh, int eventId,
                            ID3D11Resource* expectedColor) noexcept {
    if (!device || static_cast<unsigned>(eventId) >= 4) return false;
    if (!mesh.generation || mesh.xy.empty() || mesh.xy.size() % 6 || mesh.xy.size() > HiddenAreaMesh::Limit * 2)
        return false;
    std::lock_guard lock(mutex);
    auto& slot = staged[eventId];
    if (slot.device.Get() == device && slot.generation == mesh.generation && !slot.vertices.empty()) {
        slot.expectedColor = expectedColor;
        return true;
    }
    try {
        std::vector<Vertex> vertices(mesh.xy.size() / 2);
        const float z = (eventId & 2) ? 1.0f : 0.0f;
        for (size_t i = 0; i < vertices.size(); ++i)
            vertices[i] = {mesh.xy[i * 2], mesh.xy[i * 2 + 1], z};
        slot.device = device;
        slot.expectedColor = expectedColor;
        slot.vertices = std::move(vertices);
        slot.generation = mesh.generation;
        slot.deferredDevice = false;
        return true;
    } catch (...) {
        slot = {};
        return false;
    }
}

bool PrepareHiddenAreaDepthDeferred(ID3D11Resource* expectedColor, const HiddenAreaMesh& mesh,
                                    int eventId) noexcept {
    if (!expectedColor || static_cast<unsigned>(eventId) >= 4) return false;
    if (!mesh.generation || mesh.xy.empty() || mesh.xy.size() % 6 || mesh.xy.size() > HiddenAreaMesh::Limit * 2)
        return false;
    std::lock_guard lock(mutex);
    auto& slot = staged[eventId];
    if (slot.deferredDevice && slot.generation == mesh.generation && !slot.vertices.empty()) {
        slot.expectedColor = expectedColor;
        return true;
    }
    try {
        std::vector<Vertex> vertices(mesh.xy.size() / 2);
        const float z = (eventId & 2) ? 1.0f : 0.0f;
        for (size_t i = 0; i < vertices.size(); ++i)
            vertices[i] = {mesh.xy[i * 2], mesh.xy[i * 2 + 1], z};
        // Never release any prior COM device pointer on the caller thread; deferred
        // slots own only CPU vertices and raw resource identity.
        slot.expectedColor = expectedColor;
        slot.vertices = std::move(vertices);
        slot.generation = mesh.generation;
        slot.deferredDevice = true;
        return true;
    } catch (...) {
        slot.vertices.clear();
        slot.expectedColor = nullptr;
        slot.generation = 0;
        return false;
    }
}

void __stdcall HiddenAreaDepthEvent(int eventId) noexcept {
    if (static_cast<unsigned>(eventId) >= 4) return;
    std::lock_guard lock(mutex);
    const auto& src = staged[eventId];
    if (!src.generation || src.vertices.empty()) return;
    ComPtr<ID3D11Device> deferredDev;
    ID3D11Device* activeDevice = nullptr;
    if (src.deferredDevice) {
        if (!src.expectedColor) return;
        src.expectedColor->GetDevice(&deferredDev);
        activeDevice = deferredDev.Get();
    } else {
        activeDevice = src.device.Get();
    }
    if (!activeDevice) return;

    if (pipeline.device.Get() != activeDevice) {
        pipeline = {};
        if (!pipeline.Initialize(activeDevice)) return;
    }
    auto& mask = pipeline.masks[eventId];
    if (mask.generation != src.generation || !mask.vertices) {
        mask = {};
        D3D11_BUFFER_DESC desc{};
        desc.ByteWidth = static_cast<UINT>(src.vertices.size() * sizeof(Vertex));
        desc.Usage = D3D11_USAGE_IMMUTABLE;
        desc.BindFlags = D3D11_BIND_VERTEX_BUFFER;
        const D3D11_SUBRESOURCE_DATA data{src.vertices.data(), 0, 0};
        if (FAILED(pipeline.device->CreateBuffer(&desc, &data, &mask.vertices))) return;
        mask.generation = src.generation;
        mask.count = static_cast<UINT>(src.vertices.size());
    }

    ComPtr<ID3D11DeviceContext> context;
    pipeline.device->GetImmediateContext(&context);
    if (!context) return;
    ComPtr<ID3D11DepthStencilView> view;
    ComPtr<ID3D11RenderTargetView> color;
    context->OMGetRenderTargets(src.expectedColor ? 1 : 0, src.expectedColor ? color.GetAddressOf() : nullptr, &view);
    if (!view) return;
    if (src.expectedColor) {
        if (!color) return;
        ComPtr<ID3D11Resource> resource;
        color->GetResource(&resource);
        if (resource.Get() != src.expectedColor) return;
    }
    D3D11_DEPTH_STENCIL_VIEW_DESC viewDesc{};
    view->GetDesc(&viewDesc);
    if (viewDesc.Flags & D3D11_DSV_READ_ONLY_DEPTH) return;
    UINT numViewports = 1;
    D3D11_VIEWPORT vp{};
    context->RSGetViewports(&numViewports, &vp);
    if (numViewports == 0 || vp.Width <= 0.0f || vp.Height <= 0.0f) return;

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
    // NULL pixel shader disables color output natively for depth-only draws across any RTV layout.
    SavedShader<ID3D11PixelShader, &ID3D11DeviceContext::PSGetShader, &ID3D11DeviceContext::PSSetShader>
        ps(*context.Get(), nullptr);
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

void ClearStagedHiddenAreaDepth() noexcept {
    std::lock_guard lock(mutex);
    for (auto& slot : staged) {
        if (slot.deferredDevice) {
            slot.vertices.clear();
            slot.expectedColor = nullptr;
            slot.generation = 0;
        }
    }
}

void ResetHiddenAreaDepth() noexcept {
    std::lock_guard lock(mutex);
    for (auto& slot : staged) {
        if (slot.deferredDevice) {
            slot.vertices.clear();
            slot.expectedColor = nullptr;
            slot.generation = 0;
        } else {
            slot = {};
        }
    }
    // Never release COM resources on the owner thread when the actual cached
    // device was created with D3D11_CREATE_DEVICE_SINGLETHREADED.
    if (!pipeline.singleThreaded) {
        pipeline = {};
    }
}
}
