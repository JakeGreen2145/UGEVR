#include "../../src/D3D11NvapiVrs.h"
#include "../../src/D3D11NvapiVrsAbi.h"
#include <cassert>
#include <d3dcompiler.h>
#include <cstdio>
#include <cstring>
#include <vector>

using namespace ugevr::vrs;
using namespace ugevr::vrs::nv;
namespace {
int loads, unloads, creates, changes, failRestoreCount;
bool supported, bound, enabled, failRates, failView;
std::vector<uint8_t> pixels;
HMODULE WINAPI Missing(LPCWSTR path) {
    assert(wcsstr(path, L"\\nvapi64.dll"));
    return nullptr;
}
int Init() { ++loads; return 0; }
int Unload() { ++unloads; return 0; }
int Caps(IUnknown*, uint32_t version, GraphicsCapsV2* caps) {
    assert(version == 0x20040);
    caps->flags = supported ? 2 : 1;
    return 0;
}
int Create(ID3D11Device* device, ID3D11Resource* resource, ViewDescV1* desc, ID3D11View** out) {
    ++creates;
    assert(desc->version == 0x10018 && desc->format == DXGI_FORMAT_R8_UINT &&
        desc->dimension == 4 && !desc->mipSlice && !desc->firstArraySlice && !desc->arraySize);
    if (failView) return -1;
    ID3D11ShaderResourceView* mock{};
    assert(SUCCEEDED(device->CreateShaderResourceView(resource, nullptr, &mock)));
    *out = mock;
    return 0;
}
void ReadPixels(ID3D11View* view) {
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11Resource> resource;
    view->GetDevice(&device);
    view->GetResource(&resource);
    ComPtr<ID3D11Texture2D> texture, readback;
    assert(SUCCEEDED(resource->QueryInterface(IID_PPV_ARGS(&texture))));
    D3D11_TEXTURE2D_DESC d{};
    texture->GetDesc(&d);
    assert(d.Format == DXGI_FORMAT_R8_UINT && d.SampleDesc.Count == 1);
    d.Usage = D3D11_USAGE_STAGING;
    d.BindFlags = 0;
    d.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    assert(SUCCEEDED(device->CreateTexture2D(&d, nullptr, &readback)));
    ComPtr<ID3D11DeviceContext> context;
    device->GetImmediateContext(&context);
    context->CopyResource(readback.Get(), resource.Get());
    D3D11_MAPPED_SUBRESOURCE mapped{};
    assert(SUCCEEDED(context->Map(readback.Get(), 0, D3D11_MAP_READ, 0, &mapped)));
    pixels.resize(d.Width * d.Height);
    for (UINT y = 0; y < d.Height; ++y)
        memcpy(pixels.data() + y * d.Width, static_cast<uint8_t*>(mapped.pData) + y * mapped.RowPitch, d.Width);
    context->Unmap(readback.Get(), 0);
}
int View(IUnknown*, ID3D11View* view) {
    ++changes;
    bound = view != nullptr;
    if (view) ReadPixels(view);
    return 0;
}
int Rates(IUnknown*, ViewportsV1* rates) {
    ++changes;
    assert(rates->version == 0x10010);
    if (!rates->count) {
        assert(!rates->viewports);
        if (failRestoreCount > 0) { --failRestoreCount; return -1; }
        enabled = false;
        return 0;
    }
    assert(bound && rates->count == 1 && rates->viewports->enabled);
    for (int i = 0; i < 16; ++i)
        assert(int(rates->viewports->table[i]) == (i == 5 ? 8 : i == 10 ? 11 : 5));
    enabled = true;
    return failRates ? -1 : 0;
}
}
int32_t InitializeForContract(void*, uint32_t*, UgevrNvEvent*, const Dispatch&) noexcept;

void CheckEvents(ID3D11Device* device, const Dispatch& api) {
    ComPtr<ID3D11Texture2D> target;
    D3D11_TEXTURE2D_DESC desc{};
    desc.Width = desc.Height = 256;
    desc.SampleDesc.Count = desc.MipLevels = desc.ArraySize = 1;
    desc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
    assert(SUCCEEDED(device->CreateTexture2D(&desc, nullptr, &target)));
    uint32_t token{};
    UgevrNvEvent render{};
    assert(InitializeForContract(target.Get(), &token, &render, api) == 0 && token && render);
    UgevrNvEye input{60, 1, 0, 256, 256, 2, 0, -0.8f, 0.8f, 0.8f, -0.8f, 0, 0, 0, 1};
    int first{}, second{};
    assert(UgevrNv_QueueEye(token, &input, &first) == 0);
    input.eye = 1;
    input.width = 512;
    input.version = 2;
    input.gazeValid = 1;
    input.x = 0.75f;
    input.y = 0.25f;
    input.z = 0.01f;
    assert(UgevrNv_QueueEye(token, &input, &second) == 0 && second != first);
    render(first);
    assert(enabled && bound && pixels.size() == 256);
    render(first + 1);
    assert(!enabled && !bound);
    render(first + 2);
    render(first); // stale event cannot bind
    assert(!enabled && !bound);
    render(second);
    assert(enabled && pixels.size() == 512);
    assert(pixels[4 * 32 + 24] == kShadingRate1x1 && pixels[8 * 32 + 16] != kShadingRate1x1);
    render(second + 2); // skipped AfterForwardOpaque
    assert(!enabled && !bound);
    // Verify 5 repeated Built-in brackets (GBuffer, Lighting, ImageEffectsOpaque,
    // ForwardAlpha, ImageEffects) share one cached ticket cleanly before retirement.
    int multi{};
    assert(UgevrNv_QueueEye(token, &input, &multi) == 0);
    const int createsBeforeMulti = creates;
    for (int bracket = 0; bracket < 5; ++bracket) {
        render(multi);
        assert(enabled && bound);
        render(multi + 1);
        assert(!enabled && !bound);
    }
    assert(creates == createsBeforeMulti);
    render(multi);
    render(multi); // skipped intermediate end keeps active VRS without re-entering Begin
    assert(enabled && bound);
    render(multi + 1);
    render(multi + 1); // redundant end is a safe no-op
    assert(!enabled && !bound);
    render(multi);
    render(multi + 2); // final retirement restores 1x1 and clears slot
    assert(!enabled && !bound);
    render(multi); // stale ticket after retirement cannot re-bind
    assert(!enabled && !bound);
    // A throwing SRP draw retires before the overlay. Stale transparent or
    // deferred callbacks cannot affect the next eye's bracket.
    int interrupted{};
    assert(UgevrNv_QueueEye(token, &input, &interrupted) == 0);
    render(interrupted);
    render(interrupted + 2);
    render(interrupted);
    assert(!enabled && !bound);
    assert(UgevrNv_QueueEye(token, &input, &first) == 0);
    render(first);
    render(interrupted + 1);
    assert(enabled && bound);
    // Regression: consecutive restore failures through BOTH end (first + 1) AND final
    // retirement (first + 2) keep restorePending alive after managed shutdown without stranding
    // driver state; kUgevrNvCleanupEvent recovers cleanly without another eye submission.
    failRestoreCount = 2;
    UgevrNv_Shutdown(token);
    assert(UgevrNv_QueueEye(token, &input, &second) == int(Status::Unavailable));
    assert(UgevrNv_IsCleanupPending() == 1);
    render(first + 1);
    assert(enabled && loads != unloads && UgevrNv_IsCleanupPending() == 1);
    render(first + 2);
    assert(enabled && loads != unloads && UgevrNv_IsCleanupPending() == 1);
    uint32_t busyToken{};
    UgevrNvEvent recoveryRender{};
    assert(InitializeForContract(target.Get(), &busyToken, &recoveryRender, api) == int(Status::Busy) &&
        recoveryRender == render);
    recoveryRender(kUgevrNvCleanupEvent);
    assert(!enabled && !bound && loads == unloads && UgevrNv_IsCleanupPending() == 0);
    uint32_t next{};
    assert(InitializeForContract(target.Get(), &next, &render, api) == 0 && next != token);
    UgevrNv_Shutdown(token);
    render(first);
    assert(!bound && !enabled);
    int tickets[32]{};
    for (int& ticket : tickets) assert(UgevrNv_QueueEye(next, &input, &ticket) == 0);
    assert(UgevrNv_QueueEye(next, &input, &second) == int(Status::Busy));
    for (const int ticket : tickets) render(ticket + 2);
    UgevrNv_Shutdown(next);
    assert(loads == unloads);
}

// Optional standalone offscreen probe. Verify the shaded block pattern and
// restored full-rate shading on the default hardware adapter without Unity.
void CheckHardware() {
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> ctx;
    assert(SUCCEEDED(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, 0, nullptr, 0,
        D3D11_SDK_VERSION, &device, nullptr, &ctx)));
    constexpr UINT size = 1024;
    D3D11_TEXTURE2D_DESC desc{};
    desc.Width = desc.Height = size;
    desc.MipLevels = desc.ArraySize = desc.SampleDesc.Count = 1;
    desc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
    desc.BindFlags = D3D11_BIND_RENDER_TARGET;
    ComPtr<ID3D11Texture2D> target;
    ComPtr<ID3D11RenderTargetView> rtv;
    assert(SUCCEEDED(device->CreateTexture2D(&desc, nullptr, &target)));
    assert(SUCCEEDED(device->CreateRenderTargetView(target.Get(), nullptr, &rtv)));
    D3D11_TEXTURE2D_DESC depthDesc = desc;
    depthDesc.Format = DXGI_FORMAT_D32_FLOAT;
    depthDesc.BindFlags = D3D11_BIND_DEPTH_STENCIL;
    ComPtr<ID3D11Texture2D> depth;
    ComPtr<ID3D11DepthStencilView> dsv;
    assert(SUCCEEDED(device->CreateTexture2D(&depthDesc, nullptr, &depth)));
    assert(SUCCEEDED(device->CreateDepthStencilView(depth.Get(), nullptr, &dsv)));
    ctx->OMSetRenderTargets(1, rtv.GetAddressOf(), dsv.Get());
    D3D11_VIEWPORT viewport{0, 0, size, size, 0, 1};
    ctx->RSSetViewports(1, &viewport);
    const char source[] =
        "struct V {float4 pos:SV_Position; float2 uv:TEXCOORD;};"
        "V vs(uint id:SV_VertexID) { V o;"
        " o.pos=float4(id==1 ? 3:-1,id==2 ? -3:1,0,1);"
        " o.uv=float2(id==1?2:0,id==2?2:0); return o; }"
        "float4 ps(V input):SV_Target { return float4(frac(input.uv * (1024.0/127.0)),0,1); }";
    ComPtr<ID3DBlob> vs, ps;
    assert(SUCCEEDED(D3DCompile(source, sizeof(source), nullptr, nullptr, nullptr, "vs", "vs_5_0", 0, 0, &vs, nullptr)));
    assert(SUCCEEDED(D3DCompile(source, sizeof(source), nullptr, nullptr, nullptr, "ps", "ps_5_0", 0, 0, &ps, nullptr)));
    ComPtr<ID3D11VertexShader> vertex;
    ComPtr<ID3D11PixelShader> pixel;
    assert(SUCCEEDED(device->CreateVertexShader(vs->GetBufferPointer(), vs->GetBufferSize(), nullptr, &vertex)));
    assert(SUCCEEDED(device->CreatePixelShader(ps->GetBufferPointer(), ps->GetBufferSize(), nullptr, &pixel)));
    ctx->VSSetShader(vertex.Get(), nullptr, 0);
    ctx->PSSetShader(pixel.Get(), nullptr, 0);
    ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
    desc.BindFlags = 0;
    desc.Usage = D3D11_USAGE_STAGING;
    desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    ComPtr<ID3D11Texture2D> staging;
    assert(SUCCEEDED(device->CreateTexture2D(&desc, nullptr, &staging)));
    auto draw = [&]() {
        ctx->ClearDepthStencilView(dsv.Get(), D3D11_CLEAR_DEPTH, 1.0f, 0);
        ctx->Draw(3, 0);
        ctx->CopyResource(staging.Get(), target.Get());
        D3D11_MAPPED_SUBRESOURCE mapped{};
        assert(SUCCEEDED(ctx->Map(staging.Get(), 0, D3D11_MAP_READ, 0, &mapped)));
        // The shader encodes the sample position. Each coarse block starts
        // where both horizontal and vertical color components change.
        unsigned blocks = 0;
        for (UINT y = 0; y < size; ++y) {
            const auto row = static_cast<const uint8_t*>(mapped.pData) + y * mapped.RowPitch;
            for (UINT x = 0; x < size; ++x) {
                const auto pixelColor = row + 4 * x;
                if ((!x || pixelColor[0] != pixelColor[-4]) &&
                    (!y || pixelColor[1] != (pixelColor - mapped.RowPitch)[1])) ++blocks;
            }
        }
        ctx->Unmap(staging.Get(), 0);
        return blocks;
    };
    const auto baseline = draw();
    assert(baseline == size * size);
    D3D11NvapiVrs vrs;
    constexpr XrFovf fov{-0.8f, 0.8f, 0.8f, -0.8f};
    for (auto preset : {FoveationPreset::Conservative, FoveationPreset::Balanced, FoveationPreset::Performance}) {
        assert(vrs.Initialize(device.Get()) == Status::Ok);
        FoveationConfig config{};
        config.preset = preset;
        ShadingRateImagePlan plan;
        assert(GenerateShadingRateImage(size, size, fov, {}, config, plan));
        unsigned expected = 0;
        for (auto tile : plan.tiles)
            expected += tile == kShadingRate1x1 ? 256 : tile == kShadingRate2x2 ? 64 : 16;
        assert(vrs.Begin(0, size, size, preset, fov, {}) == Status::Ok);
        const auto foveated = draw();
        assert(vrs.End() == Status::Ok);
        const auto restored = draw();
        printf("NVAPI preset=%u baseline=%u expected=%u shadedBlocks=%u restored=%u\n",
            unsigned(preset), baseline, expected, foveated, restored);
        assert(foveated == expected && restored == baseline);
        assert(vrs.Begin(1, size, size, preset, fov, {}) == Status::Ok);
        assert(draw() == expected);
        vrs.Shutdown();
        assert(draw() == baseline);
    }
    uint32_t token{};
    UgevrNvEvent render{};
    UgevrNvEye eye{60, 1, 0, size, size, 2, 0, -0.8f, 0.8f, 0.8f, -0.8f, 0, 0, 0, 1};
    int ticket{};
    assert(UgevrNv_Initialize(target.Get(), &token, &render) == 0);
    assert(UgevrNv_QueueEye(token, &eye, &ticket) == 0);
    render(ticket);
    assert(draw() < baseline);
    UgevrNv_Shutdown(token);
    render(ticket + 2);
    assert(draw() == baseline);
    ctx->ClearState();
    ctx->Flush();
}

int main(int argc, char** argv) {
    setvbuf(stdout, nullptr, _IONBF, 0);
    if (argc == 2 && !strcmp(argv[1], "--hardware")) CheckHardware();
    puts("Starting WARP");
    ID3D11Device* device{};
    assert(SUCCEEDED(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_WARP, nullptr, 0, nullptr, 0,
        D3D11_SDK_VERSION, &device, nullptr, nullptr)));
    D3D11NvapiVrs renderer;
    Dispatch api{Init, Unload, Caps, Create, View, Rates};
    assert(renderer.Initialize(device) == Status::NonNvidia);
    assert(renderer.Initialize(device, nullptr, Missing) == Status::MissingDll);
    auto missing = api;
    missing.setRates = nullptr;
    assert(renderer.Initialize(device, &missing) == Status::MissingFunction);
    assert(renderer.Initialize(device, &api) == Status::Unsupported);
    assert(!changes && !creates && loads == 1 && unloads == 1);
    supported = true;
    assert(renderer.Initialize(device, &api) == Status::Ok);
    constexpr XrFovf fov{-0.9f, 0.8f, 0.8f, -0.9f};
    GazeSample gaze{};
    FoveationConfig cfg{};
    ShadingRateImagePlan expected;
    auto begin = [&](uint32_t eye, uint32_t width = 1001) {
        return renderer.Begin(eye, width, 897, cfg.preset, fov, gaze);
    };
    assert(begin(2) == Status::InvalidInput && !changes);
    assert(begin(0) == Status::Ok && enabled && bound);
    assert(GenerateShadingRateImage(1001, 897, fov, gaze, cfg, expected) && pixels == expected.tiles);
    const auto fixed = pixels;
    assert(renderer.End() == Status::Ok && !enabled && !bound);
    assert(begin(1) == Status::Ok && renderer.End() == Status::Ok);
    assert(begin(0) == Status::Ok && renderer.End() == Status::Ok && creates == 2);
    gaze.valid = true;
    gaze.pose.orientation = {0, 0.2f, 0, 0.98f};
    assert(begin(0) == Status::Ok && creates == 2);
    assert(GenerateShadingRateImage(1001, 897, fov, gaze, cfg, expected) && pixels == expected.tiles &&
        expected.center.usedEyeTracking && pixels != fixed);
    assert(renderer.End() == Status::Ok);
    gaze = GazeSample::FromCenter(0.65f, 0.3f, 0.04f, true);
    assert(begin(0) == Status::Ok && renderer.End() == Status::Ok);
    const auto shifted = pixels;
    assert(GenerateShadingRateImage(1001, 897, fov, gaze, cfg, expected) && pixels == expected.tiles);
    gaze.centerX += 0.03f;
    assert(begin(0) == Status::Ok && pixels == shifted && renderer.End() == Status::Ok);
    gaze.centerX += 0.03f;
    assert(begin(0) == Status::Ok && pixels != shifted && renderer.End() == Status::Ok && creates == 2);
    gaze = {};
    assert(begin(1) == Status::Ok && pixels == fixed && renderer.End() == Status::Ok);
    cfg.preset = FoveationPreset::Performance;
    assert(begin(0) == Status::Ok && creates == 3 && renderer.End() == Status::Ok);
    assert(begin(0, 800) == Status::Ok && creates == 4 && renderer.End() == Status::Ok);
    failView = true;
    assert(begin(0) == Status::ViewFailed && !enabled && !bound);
    failView = false;
    failRates = true;
    assert(begin(0) == Status::BindFailed && !enabled && !bound);
    failRates = false;
    failRestoreCount = 1;
    assert(begin(0) == Status::Ok && renderer.End() == Status::RestoreFailed && !bound);
    assert(renderer.End() == Status::Ok && !enabled);
    assert(begin(0) == Status::Ok);
    renderer.Shutdown();
    renderer.Shutdown();
    assert(!enabled && !bound && unloads == loads);
    assert(UgevrNv_GetAbiVersion() == 1 && UgevrNv_Initialize(nullptr, nullptr, nullptr) == int(Status::InvalidInput));
    CheckEvents(device, api);
    assert(device->Release() == 0);
    puts("D3D11 NVAPI VRS WARP contract passed (caps, upload, cache, ETFR, restoration, COM release)");
}
