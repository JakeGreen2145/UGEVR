#include "../../src/OpenXRD3D11Transfer.h"
#include "OpenXRWarp.h"
#include <algorithm>
#include <chrono>
#include <cmath>

using namespace ugevr::openxr;
namespace {
constexpr auto rgba = DXGI_FORMAT_R8G8B8A8_UNORM;
constexpr auto srgb = DXGI_FORMAT_R8G8B8A8_UNORM_SRGB;
constexpr auto bgra = DXGI_FORMAT_B8G8R8A8_UNORM_SRGB;
constexpr auto typeless = DXGI_FORMAT_R8G8B8A8_TYPELESS;
constexpr auto copied = TransferResult::CopiesIssued;
unsigned recordings;
HRESULT Finish(ID3D11DeviceContext* context, ID3D11CommandList** list) {
    ++recordings;
    return context->FinishCommandList(FALSE, list);
}

void Direct(Warp& gpu, DXGI_FORMAT storage, DXGI_FORMAT view, EyeEncoding encoding,
            SceneColor scene, bool shared = false) {
    auto l = gpu.Make(Color(1, storage), 5), r = gpu.Make(Color(1, storage), 97);
    auto array = Color(2, view == bgra ? DXGI_FORMAT_B8G8R8A8_TYPELESS : typeless);
    if (shared) array.BindFlags = D3D11_BIND_SHADER_RESOURCE;
    auto dst = gpu.Make(array, 0), other = gpu.Make(array, 0);
    VerifiedD3D11Context ctx;
    VerifiedD3D11Target target;
    auto* device = gpu.device.Get();
    Check(ctx.TryVerify(device) && target.TryVerify(device, dst.Get()), "verify context and target");
    SrgbTransfer pass(Finish);
    if (scene != SceneColor::Exact) Check(pass.Initialize(device, scene, view), "configure fallback");
    const auto refs = References(l.Get());
    auto submit = [&](Texture* right, Texture* waited) {
        return CopyStereoD3D11Verified(device, ctx, target, l.Get(), right, waited, encoding, view, &pass, shared);
    };
    auto bad = Color(1, storage);
    ++bad.Width;
    auto wrong = gpu.Make(bad, 13);
    Check(submit(wrong.Get(), dst.Get()) == TransferResult::SizeMismatch, "inconsistent pair rejected");
    Check(submit(r.Get(), other.Get()) == TransferResult::MissingInput, "waited identity required");
    gpu.Verify(dst.Get(), 0, 0, "no partial left write");
    gpu.Verify(dst.Get(), 1, 1, "no partial right write");
    Check(submit(r.Get(), dst.Get()) == copied && !pass.HasScratch() && !recordings, "direct pair");
    gpu.Verify(dst.Get(), 0, 5, "exact left slice");
    gpu.Verify(dst.Get(), 1, 97, "exact right slice");
    Check(References(l.Get()) == refs, "no retained eye");
}

template<class Verify>
void Read(Warp& gpu, Texture* dst, Verify verify) {
    D3D11_TEXTURE2D_DESC desc{};
    dst->GetDesc(&desc);
    desc.Usage = D3D11_USAGE_STAGING;
    desc.BindFlags = 0;
    desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    ComPtr<Texture> staging;
    Check(SUCCEEDED(gpu.device->CreateTexture2D(&desc, nullptr, &staging)), "readback texture");
    gpu.context->CopyResource(staging.Get(), dst);
    for (UINT i = 0; i < 2; ++i) {
        D3D11_MAPPED_SUBRESOURCE map{};
        Check(SUCCEEDED(gpu.context->Map(staging.Get(), i, D3D11_MAP_READ, 0, &map)), "readback");
        for (UINT y = 0; y < desc.Height; ++y)
            for (UINT x = 0; x < desc.Width; ++x)
                verify(i, x, y, static_cast<const BYTE*>(map.pData) + y * map.RowPitch + x * 4);
        gpu.context->Unmap(staging.Get(), i);
    }
}

void Convert(Warp& gpu, SceneColor scene, DXGI_FORMAT view, bool flip, bool scale) {
    auto src = Color(1);
    if (!flip) src.BindFlags |= D3D11_BIND_SHADER_RESOURCE;
    auto l = gpu.Make(src, 5), r = gpu.Make(src, 97);
    auto desc = Color(2, view);
    if (scale) { desc.Width *= 2; desc.Height *= 2; }
    auto dst = gpu.Make(desc, 0);
    SrgbTransfer pass(Finish);
    if (scene != SceneColor::Exact) Check(pass.Initialize(gpu.device.Get(), scene, view), "configure conversion");
    const auto before = recordings;
    gpu.context->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_LINELIST);
    Check(CopyStereoD3D11(gpu.device.Get(), l.Get(), r.Get(), dst.Get(), EyeEncoding::LinearRGBA8,
        view, &pass, false, flip ? EyeOrientation::BottomUp : EyeOrientation::TopDown) == copied &&
        recordings == before + 1, "shader fallback");
    Check(pass.HasScratch() == (flip || scene == SceneColor::Gamma), "only needed scratch allocated");
    D3D11_PRIMITIVE_TOPOLOGY topology{};
    gpu.context->IAGetPrimitiveTopology(&topology);
    Check(topology == D3D11_PRIMITIVE_TOPOLOGY_LINELIST, "Unity topology restored");
    auto left = Pattern(src.Width, src.Height, 5), right = Pattern(src.Width, src.Height, 97);
    Read(gpu, dst.Get(), [&](UINT i, UINT x, UINT y, const BYTE* pixel) {
        if (scale) { x /= 2; y /= 2; }
        if (flip) y = src.Height - 1 - y;
        auto* expected = (i ? right : left).data() + (y * src.Width + x) * 4;
        for (UINT c = 0; c < 4; ++c) {
            int code = expected[view == bgra && c < 3 ? 2 - c : c];
            if (scene == SceneColor::Linear && c < 3) {
                double v = code / 255.;
                double encoded = v <= .0031308 ? 12.92 * v : 1.055 * std::pow(v, 1. / 2.4) - .055;
                Check(std::abs(int(pixel[c]) - std::lround(255 * encoded)) <= 1, "linear RGB encoded once");
            } else if (pixel[c] != code) {
                std::fprintf(stderr, "format %u flip %d scale %d, eye %u src %u,%u channel %u expected %d got %u\n",
                    unsigned(view), flip, scale, i, x, y, c, code, unsigned(pixel[c]));
                Check(false, "row, channel and alpha preservation");
            }
        }
    });
}

void Resolve(Warp& gpu) {
    auto src = Color(1);
    src.SampleDesc.Count = 4;
    auto l = gpu.Make(src, 0), r = gpu.Make(src, 0);
    for (UINT i = 0; i < 2; ++i) {
        ComPtr<ID3D11RenderTargetView> view;
        Check(SUCCEEDED(gpu.device->CreateRenderTargetView(i ? r.Get() : l.Get(), nullptr, &view)), "MSAA view");
        const float v = i ? 1.f : 0.f, clear[] = {v,v,v,v};
        gpu.context->ClearRenderTargetView(view.Get(), clear);
    }
    for (auto orientation : {EyeOrientation::TopDown, EyeOrientation::BottomUp}) {
        auto dst = gpu.Make(Color(2), 7);
        SrgbTransfer pass(Finish);
        Check(CopyStereoD3D11(gpu.device.Get(), l.Get(), r.Get(), dst.Get(), EyeEncoding::Typed, rgba,
            &pass, false, orientation) == copied, "resolve MSAA");
        Check(pass.HasScratch() == (orientation == EyeOrientation::BottomUp), "resolve directly unless flipped");
        gpu.Verify(dst.Get(), 0, 0, "resolved left", true);
        gpu.Verify(dst.Get(), 1, 255, "resolved right", true);
    }
}

// Optional CPU WARP comparison. Fence each batch so this measures completed
// work rather than command recording. Keep setup and warmup out of the median.
void Benchmark(Warp& gpu) {
    auto src = Color(1);
    src.Width = 2528;
    src.Height = 2704;
    src.BindFlags |= D3D11_BIND_SHADER_RESOURCE;
    auto l = gpu.Make(src, 5), r = gpu.Make(src, 97);
    D3D11_QUERY_DESC event{D3D11_QUERY_EVENT, 0};
    ComPtr<ID3D11Query> fence;
    Check(SUCCEEDED(gpu.device->CreateQuery(&event, &fence)), "benchmark fence");
    for (auto view : {bgra, srgb}) {
        auto desc = src;
        desc.ArraySize = 2;
        desc.Format = view;
        auto dst = gpu.Make(desc, 0);
        SrgbTransfer pass;
        Check(pass.Initialize(gpu.device.Get(), SceneColor::Gamma, view), "benchmark setup");
        std::vector<double> times;
        for (int i = -2; i < 9; ++i) {
            using Clock = std::chrono::steady_clock;
            const auto start = Clock::now();
            constexpr int pairs = 5;
            for (int pair = 0; pair < pairs; ++pair)
                Check(CopyStereoD3D11(gpu.device.Get(), l.Get(), r.Get(), dst.Get(), EyeEncoding::LinearRGBA8,
                    view, &pass) == copied, "benchmark transfer");
            gpu.context->End(fence.Get());
            gpu.context->Flush();
            HRESULT hr;
            while ((hr = gpu.context->GetData(fence.Get(), nullptr, 0, D3D11_ASYNC_GETDATA_DONOTFLUSH)) == S_FALSE) {
                Check(Clock::now() - start < std::chrono::seconds(10), "benchmark timeout");
                YieldProcessor();
            }
            Check(hr == S_OK, "benchmark completion");
            if (i >= 0) times.push_back(std::chrono::duration<double, std::milli>(Clock::now() - start).count() / pairs);
        }
        std::sort(times.begin(), times.end());
        std::printf("WARP Gamma DXGI %u median %.2f ms/pair, scratch %d\n", unsigned(view), times[4], pass.HasScratch());
    }
}

void Depth(Warp& gpu, bool sampleable) {
    auto src = Color(1, DXGI_FORMAT_R32_TYPELESS);
    src.BindFlags = D3D11_BIND_DEPTH_STENCIL;
    if (sampleable) src.BindFlags |= D3D11_BIND_SHADER_RESOURCE;
    auto target = Color(2, DXGI_FORMAT_R24G8_TYPELESS);
    target.BindFlags = D3D11_BIND_DEPTH_STENCIL;
    ComPtr<Texture> eyes[2], dst;
    Check(SUCCEEDED(gpu.device->CreateTexture2D(&target, nullptr, &dst)), "depth target");
    for (UINT i = 0; i < 2; ++i) {
        std::vector<float> values(src.Width * src.Height, i ? .75f : .25f);
        D3D11_SUBRESOURCE_DATA data{values.data(), src.Width * 4, 0};
        Check(SUCCEEDED(gpu.device->CreateTexture2D(&src, &data, &eyes[i])), "depth source");
    }
    FloatDepthTransfer pass;
    Check(pass.Draw(gpu.device.Get(), gpu.context.Get(), eyes[0].Get(), eyes[1].Get(), dst.Get(), src)
        && pass.HasScratch() == !sampleable, "depth scratch only for DSV-only sources");
    Read(gpu, dst.Get(), [](UINT i, UINT, UINT, const BYTE* p) {
        const int z = p[0] | (p[1] << 8) | (p[2] << 16);
        Check(std::abs(z - (i ? 0xbfffff : 0x400000)) <= 1, "D24 depth per slice");
    });
}
}

int main() {
    Warp gpu;
    Direct(gpu, rgba, rgba, EyeEncoding::Typed, SceneColor::Exact);
    Direct(gpu, typeless, srgb, EyeEncoding::Typed, SceneColor::Exact, true);
    Direct(gpu, typeless, srgb, EyeEncoding::LinearRGBA8, SceneColor::Gamma);
    Direct(gpu, bgra, bgra, EyeEncoding::Typed, SceneColor::Gamma);
    Convert(gpu, SceneColor::Gamma, bgra, false, false);
    Convert(gpu, SceneColor::Linear, srgb, false, false);
    Convert(gpu, SceneColor::Exact, rgba, true, false);
    Convert(gpu, SceneColor::Exact, rgba, false, true);
    Convert(gpu, SceneColor::Gamma, srgb, true, true);
    Resolve(gpu);
    Depth(gpu, true);
    Depth(gpu, false);
    if (GetEnvironmentVariableA("UGEVR_BENCH_TRANSFER", nullptr, 0)) Benchmark(gpu);
    std::puts("D3D11 WARP direct stereo, fallback, MSAA and depth scratch checks passed.");
}
