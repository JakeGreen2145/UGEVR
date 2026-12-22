#include "OpenXRD3D11Transfer.h"
#include <d3dcompiler.h>
#include <cstring>

namespace ugevr::openxr {
using Microsoft::WRL::ComPtr;

static bool CreatePass(ID3D11Device* device, ComPtr<ID3D11VertexShader>& vertex,
    ComPtr<ID3D11PixelShader>& pixel, ComPtr<ID3D11DeviceContext>& deferred, bool depth) noexcept {
    // Compile only on the fallback path. Keep the exact-copy host independent
    // of the system shader compiler and release blobs before unloading it.
    static constexpr char shader[] = R"(
        float4 VS(uint id : SV_VertexID) : SV_Position {
            return float4(id == 1 ? 3 : -1, id == 2 ? -3 : 1, 0, 1);
        }
#ifdef FLOAT_DEPTH
        Texture2D<float> eye : register(t0);
        float PS(float4 position : SV_Position) : SV_Depth {
            return eye.Load(int3(position.xy, 0));
        }
#else
        Texture2D<float4> eye : register(t0);
        float4 PS(float4 position : SV_Position) : SV_Target {
            return eye.Load(int3(position.xy, 0));
        }
#endif
    )";
    if (device->GetFeatureLevel() < D3D_FEATURE_LEVEL_10_0) return false;
    auto module = LoadLibraryExW(L"d3dcompiler_47.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (!module) return false;
    auto proc = GetProcAddress(module, "D3DCompile");
    decltype(&D3DCompile) compile{};
    std::memcpy(&compile, &proc, sizeof(compile));
    ComPtr<ID3DBlob> vs, ps;
    const D3D_SHADER_MACRO macros[] = {{"FLOAT_DEPTH","1"}, {nullptr,nullptr}};
    bool ready = compile &&
        SUCCEEDED(compile(shader, sizeof(shader)-1, nullptr, nullptr, nullptr, "VS", "vs_4_0", 0, 0, &vs, nullptr)) &&
        SUCCEEDED(compile(shader, sizeof(shader)-1, nullptr, depth ? macros : nullptr, nullptr, "PS", "ps_4_0", 0, 0, &ps, nullptr)) &&
        SUCCEEDED(device->CreateVertexShader(vs->GetBufferPointer(), vs->GetBufferSize(), nullptr, &vertex)) &&
        SUCCEEDED(device->CreatePixelShader(ps->GetBufferPointer(), ps->GetBufferSize(), nullptr, &pixel)) &&
        SUCCEEDED(device->CreateDeferredContext(0, &deferred));
    vs.Reset();
    ps.Reset();
    FreeLibrary(module);
    return ready;
}

bool SrgbTransfer::Initialize(ID3D11Device* device, SceneColor scene, DXGI_FORMAT format) noexcept {
    if (!device || destination != DXGI_FORMAT_UNKNOWN ||
        (format != DXGI_FORMAT_R8G8B8A8_UNORM_SRGB && format != DXGI_FORMAT_B8G8R8A8_UNORM_SRGB) ||
        (scene != SceneColor::Linear && scene != SceneColor::Gamma)) return false;
    // Gamma codes already have the desired encoding. BGRA needs only a channel repack.
    byteCopy = scene == SceneColor::Gamma && format == DXGI_FORMAT_R8G8B8A8_UNORM_SRGB;
    repack = scene == SceneColor::Gamma && !byteCopy;
    if (!byteCopy && !CreatePass(device, vertex, pixel, deferred, false)) return false;
    destination = format;
    return true;
}

bool FloatDepthTransfer::Draw(ID3D11Device* device, ID3D11DeviceContext* context,
    ID3D11Texture2D* left, ID3D11Texture2D* right, ID3D11Texture2D* target,
    const D3D11_TEXTURE2D_DESC& source) noexcept {
    // A 24-bit request can have wider backing. Preserve raw device Z (including
    // reversed Z) and let the D24 view perform the sole UNORM quantization.
    const bool stencil = source.Format == DXGI_FORMAT_R32G8X24_TYPELESS ||
                         source.Format == DXGI_FORMAT_D32_FLOAT_S8X24_UINT;
    const auto storage = stencil ? DXGI_FORMAT_R32G8X24_TYPELESS : DXGI_FORMAT_R32_TYPELESS;
    if (!deferred && !CreatePass(device, vertex, pixel, deferred, true)) return false;
    if (!write) {
        D3D11_DEPTH_STENCIL_DESC state{};
        state.DepthEnable = TRUE;
        state.DepthWriteMask = D3D11_DEPTH_WRITE_MASK_ALL;
        state.DepthFunc = D3D11_COMPARISON_ALWAYS;
        if (FAILED(device->CreateDepthStencilState(&state, &write))) return false;
    }
    if (!sample || scratchFormat != storage || scratchWidth != source.Width || scratchHeight != source.Height) {
        // A Unity DSV resource need not expose shader-resource binding.
        D3D11_TEXTURE2D_DESC desc = {source.Width, source.Height, 1, 1, storage, {1,0}, D3D11_USAGE_DEFAULT,
            D3D11_BIND_SHADER_RESOURCE, 0, 0};
        D3D11_SHADER_RESOURCE_VIEW_DESC srv{};
        srv.Format = stencil ? DXGI_FORMAT_R32_FLOAT_X8X24_TYPELESS : DXGI_FORMAT_R32_FLOAT;
        srv.ViewDimension = D3D11_SRV_DIMENSION_TEXTURE2D;
        srv.Texture2D.MipLevels = 1;
        sample.Reset();
        scratch.Reset();
        scratchFormat = DXGI_FORMAT_UNKNOWN;
        scratchWidth = scratchHeight = 0;
        if (FAILED(device->CreateTexture2D(&desc, nullptr, &scratch)) ||
            FAILED(device->CreateShaderResourceView(scratch.Get(), &srv, &sample))) return false;
        scratchFormat = storage;
        scratchWidth = source.Width;
        scratchHeight = source.Height;
    }
    ComPtr<ID3D11DepthStencilView> outputs[2];
    for (UINT i = 0; i < 2; ++i) {
        D3D11_DEPTH_STENCIL_VIEW_DESC view{};
        view.Format = DXGI_FORMAT_D24_UNORM_S8_UINT;
        view.ViewDimension = D3D11_DSV_DIMENSION_TEXTURE2DARRAY;
        view.Texture2DArray = {0, i, 1};
        if (FAILED(device->CreateDepthStencilView(target, &view, &outputs[i]))) return false;
    }
    D3D11_VIEWPORT viewport{0, 0, static_cast<float>(source.Width), static_cast<float>(source.Height), 0, 1};
    deferred->RSSetViewports(1, &viewport);
    deferred->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
    deferred->VSSetShader(vertex.Get(), nullptr, 0);
    deferred->PSSetShader(pixel.Get(), nullptr, 0);
    deferred->OMSetDepthStencilState(write.Get(), 0);
    for (UINT i = 0; i < 2; ++i) {
        deferred->CopyResource(scratch.Get(), i ? right : left);
        deferred->PSSetShaderResources(0, 1, sample.GetAddressOf());
        deferred->OMSetRenderTargets(0, nullptr, outputs[i].Get());
        deferred->Draw(3, 0);
        ID3D11ShaderResourceView* empty = nullptr;
        deferred->PSSetShaderResources(0, 1, &empty);
    }
    ComPtr<ID3D11CommandList> list;
    if (FAILED(deferred->FinishCommandList(FALSE, &list)) || !list) {
        deferred.Reset();
        return false;
    }
    context->ExecuteCommandList(list.Get(), TRUE);
    return true;
}

bool SrgbTransfer::Draw(ID3D11Device* device, ID3D11DeviceContext* context,
    ID3D11Texture2D* left, ID3D11Texture2D* right, ID3D11Texture2D* target,
    const D3D11_TEXTURE2D_DESC& desc) noexcept {
    if (!deferred) return false;
    ComPtr<ID3D11ShaderResourceView> inputs[2];
    ComPtr<ID3D11RenderTargetView> outputs[2];
    D3D11_SHADER_RESOURCE_VIEW_DESC srv{};
    srv.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
    srv.ViewDimension = D3D11_SRV_DIMENSION_TEXTURE2D;
    srv.Texture2D.MipLevels = 1;
    D3D11_RENDER_TARGET_VIEW_DESC rtv{};
    // Never alias a typed runtime sRGB image as UNORM. Pack Gamma into a
    // private same-family array, then copy its bytes without another encode.
    if (repack) {
        if (!packed || !packedRtvs[0] || !packedRtvs[1] || packedWidth != desc.Width || packedHeight != desc.Height) {
            packedRtvs[0].Reset();
            packedRtvs[1].Reset();
            packed.Reset();
            packedWidth = packedHeight = 0;
            auto scratch = desc;
            scratch.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
            scratch.BindFlags = D3D11_BIND_RENDER_TARGET;
            if (FAILED(device->CreateTexture2D(&scratch, nullptr, &packed))) return false;
            rtv.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
            rtv.ViewDimension = D3D11_RTV_DIMENSION_TEXTURE2DARRAY;
            for (UINT i = 0; i < 2; ++i) {
                rtv.Texture2DArray = {0, i, 1};
                if (FAILED(device->CreateRenderTargetView(packed.Get(), &rtv, &packedRtvs[i]))) {
                    packedRtvs[0].Reset();
                    packedRtvs[1].Reset();
                    packed.Reset();
                    return false;
                }
            }
            packedWidth = desc.Width;
            packedHeight = desc.Height;
        }
    }
    rtv.Format = desc.Format;
    rtv.ViewDimension = D3D11_RTV_DIMENSION_TEXTURE2DARRAY;
    for (UINT i = 0; i < 2; ++i) {
        if (FAILED(device->CreateShaderResourceView(i ? right : left, &srv, &inputs[i]))) return false;
        if (repack) {
            outputs[i] = packedRtvs[i];
        } else {
            rtv.Texture2DArray = {0, i, 1};
            if (FAILED(device->CreateRenderTargetView(target, &rtv, &outputs[i]))) return false;
        }
    }
    // Only Linear uses sRGB RTV encoding. Both preserve alpha.
    D3D11_VIEWPORT viewport{0, 0, static_cast<float>(desc.Width), static_cast<float>(desc.Height), 0, 1};
    deferred->RSSetViewports(1, &viewport);
    deferred->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
    deferred->VSSetShader(vertex.Get(), nullptr, 0);
    deferred->PSSetShader(pixel.Get(), nullptr, 0);
    for (UINT i = 0; i < 2; ++i) {
        deferred->PSSetShaderResources(0, 1, inputs[i].GetAddressOf());
        deferred->OMSetRenderTargets(1, outputs[i].GetAddressOf(), nullptr);
        deferred->Draw(3, 0);
    }
    if (repack) {
        deferred->OMSetRenderTargets(0, nullptr, nullptr);
        deferred->CopyResource(target, packed.Get());
    }
    ComPtr<ID3D11CommandList> commands;
    const auto result = finish ? finish(deferred.Get(), &commands) : deferred->FinishCommandList(FALSE, &commands);
    if (FAILED(result)) {
        // Discard the entire recording. Only a fresh context can record the
        // next pair. If replacement fails the frame owner retires after end.
        deferred.Reset();
        if (SUCCEEDED(device->GetDeviceRemovedReason()) && FAILED(device->CreateDeferredContext(0, &deferred)))
            deferred.Reset();
        return false;
    }
    context->ExecuteCommandList(commands.Get(), TRUE); // Restore Unity's immediate state.
    return true;
}

static bool SupportedColor(DXGI_FORMAT format) noexcept {
    return format == DXGI_FORMAT_R8G8B8A8_UNORM || format == DXGI_FORMAT_R8G8B8A8_UNORM_SRGB ||
           format == DXGI_FORMAT_B8G8R8A8_UNORM || format == DXGI_FORMAT_B8G8R8A8_UNORM_SRGB;
}

bool MatchesStorage(DXGI_FORMAT storage, DXGI_FORMAT negotiated) noexcept {
    if (!SupportedColor(negotiated)) return false;
    const bool rgba = negotiated == DXGI_FORMAT_R8G8B8A8_UNORM || negotiated == DXGI_FORMAT_R8G8B8A8_UNORM_SRGB;
    return storage == negotiated || storage == (rgba ? DXGI_FORMAT_R8G8B8A8_TYPELESS : DXGI_FORMAT_B8G8R8A8_TYPELESS);
}

namespace {
constexpr bool CopyLayout(const D3D11_TEXTURE2D_DESC& desc, bool target, bool runtimeSharedColorCopy) noexcept {
    if (desc.ArraySize != (target ? 2u : 1u) || desc.MipLevels != 1 ||
        desc.Usage != D3D11_USAGE_DEFAULT || desc.CPUAccessFlags != 0)
        return false;
    if (!target || !runtimeSharedColorCopy)
        return (desc.BindFlags & D3D11_BIND_RENDER_TARGET) && desc.MiscFlags == 0;
    // The waited runtime image is already on the session device. This copy
    // creates no views and imports no handles; XR wait/release bracket access.
    constexpr UINT sharedStorage = D3D11_RESOURCE_MISC_SHARED |
        D3D11_RESOURCE_MISC_SHARED_KEYEDMUTEX | D3D11_RESOURCE_MISC_SHARED_NTHANDLE;
    return (desc.MiscFlags & ~sharedStorage) == 0;
}

constexpr D3D11_TEXTURE2D_DESC sharedTarget{32, 32, 1, 2, DXGI_FORMAT_R8G8B8A8_TYPELESS,
    {1, 0}, D3D11_USAGE_DEFAULT, D3D11_BIND_SHADER_RESOURCE, 0,
    D3D11_RESOURCE_MISC_SHARED_KEYEDMUTEX | D3D11_RESOURCE_MISC_SHARED_NTHANDLE};
static_assert(CopyLayout(sharedTarget, true, true));
static_assert(!CopyLayout(sharedTarget, true, false));
static_assert(!CopyLayout(sharedTarget, false, true));
static_assert([] {
    auto invalid = sharedTarget;
    invalid.MiscFlags |= D3D11_RESOURCE_MISC_TEXTURECUBE;
    return !CopyLayout(invalid, true, true);
}());
}

bool VerifiedD3D11Context::TryVerify(ID3D11Device* device) noexcept {
    Reset();
    if (!device) return false;
    ComPtr<ID3D11DeviceContext> ctx;
    device->GetImmediateContext(&ctx);
    if (!ctx) return false;
    device_ = device;
    context_.Swap(ctx);
    return true;
}

bool VerifiedD3D11Target::TryVerify(ID3D11Device* device, ID3D11Texture2D* texture) noexcept {
    device_ = nullptr;
    texture_ = nullptr;
    desc_ = {};
    if (!device || !texture) return false;
    ID3D11Device* owner = nullptr;
    texture->GetDevice(&owner);
    const bool same = owner == device;
    if (owner) owner->Release();
    if (!same) return false;
    texture->GetDesc(&desc_);
    device_ = device;
    texture_ = texture;
    return true;
}

namespace {
TransferResult CopyStereoD3D11Impl(ID3D11Device* sessionDevice, ID3D11Texture2D* left,
    ID3D11Texture2D* right, ID3D11Texture2D* waitedImage, EyeEncoding encoding,
    DXGI_FORMAT negotiated, SrgbTransfer* conversion, bool runtimeSharedColorCopy,
    ID3D11DeviceContext* immediateContext,
    const D3D11_TEXTURE2D_DESC* prevalidatedTargetDesc) noexcept {
    if (!sessionDevice || !left || !right || !waitedImage)
        return TransferResult::MissingInput;
    if (left == right || left == waitedImage || right == waitedImage)
        return TransferResult::AliasedTexture;
    if (conversion && (encoding != EyeEncoding::LinearRGBA8 || !conversion->Matches(negotiated) ||
        negotiated == DXGI_FORMAT_UNKNOWN))
        return TransferResult::FormatMismatch;

    const bool allowRuntimeShared = runtimeSharedColorCopy && !conversion &&
        encoding == EyeEncoding::Typed && negotiated != DXGI_FORMAT_UNKNOWN;

    D3D11_TEXTURE2D_DESC target{};
    if (prevalidatedTargetDesc) {
        target = *prevalidatedTargetDesc;
    } else {
        ID3D11Device* owner = nullptr;
        waitedImage->GetDevice(&owner);
        const bool sameDevice = owner == sessionDevice;
        owner->Release();
        if (!sameDevice)
            return TransferResult::WrongDevice;
        waitedImage->GetDesc(&target);
    }
    if (!CopyLayout(target, true, allowRuntimeShared))
        return TransferResult::UnsupportedLayout;
    if (target.SampleDesc.Count != 1 || target.SampleDesc.Quality != 0)
        return TransferResult::UnsupportedSamples;
    if (negotiated != DXGI_FORMAT_UNKNOWN) {
        if (!MatchesStorage(target.Format, negotiated)) return TransferResult::FormatMismatch;
        target.Format = negotiated;
    } else if (!SupportedColor(target.Format)) {
        return TransferResult::UnsupportedFormat;
    }

    // Validate both eye inputs before queuing even the first slice.
    ID3D11Texture2D* eyes[] = {left, right};
    DXGI_FORMAT leftFormat = DXGI_FORMAT_UNKNOWN;
    const bool linearSource = encoding == EyeEncoding::LinearRGBA8;
    const bool needSrv = conversion && !conversion->ByteCopy();
    if (linearSource && !conversion && target.Format != DXGI_FORMAT_R8G8B8A8_UNORM)
        return TransferResult::FormatMismatch;
    for (unsigned i = 0; i < 2; ++i) {
        auto* texture = eyes[i];
        ID3D11Device* owner = nullptr;
        texture->GetDevice(&owner);
        const bool sameDevice = owner == sessionDevice;
        owner->Release();
        if (!sameDevice)
            return TransferResult::WrongDevice;

        D3D11_TEXTURE2D_DESC desc{};
        texture->GetDesc(&desc);
        if (!CopyLayout(desc, false, allowRuntimeShared))
            return TransferResult::UnsupportedLayout;
        if (desc.SampleDesc.Count != 1 || desc.SampleDesc.Quality != 0)
            return TransferResult::UnsupportedSamples;
        if (linearSource) {
            if (!MatchesStorage(desc.Format, DXGI_FORMAT_R8G8B8A8_UNORM))
                return TransferResult::FormatMismatch;
            if (needSrv && !(desc.BindFlags & D3D11_BIND_SHADER_RESOURCE))
                return TransferResult::UnsupportedLayout;
            if (i == 0) leftFormat = desc.Format;
            else if (desc.Format != leftFormat) return TransferResult::FormatMismatch;
        } else if (runtimeSharedColorCopy && negotiated != DXGI_FORMAT_UNKNOWN &&
                   MatchesStorage(desc.Format, negotiated)) {
            // SteamXR SRP validates the actual typed Unity view before putting
            // its texture into custody; the allocation may be typeless.
            desc.Format = negotiated;
        } else if (!SupportedColor(desc.Format)) {
            return TransferResult::UnsupportedFormat;
        }
        if (!linearSource && desc.Format != target.Format)
            return TransferResult::FormatMismatch;
        if (desc.Width != target.Width || desc.Height != target.Height)
            return TransferResult::SizeMismatch;
    }

    if (FAILED(sessionDevice->GetDeviceRemovedReason()))
        return TransferResult::DeviceLost;
    ID3D11DeviceContext* context = immediateContext;
    if (!context) sessionDevice->GetImmediateContext(&context);
    bool issued = true;
    if (conversion && !conversion->ByteCopy()) issued = conversion->Draw(sessionDevice, context, left, right, waitedImage, target);
    else {
        // One mip per slice, so the eye index is the destination subresource.
        context->CopySubresourceRegion(waitedImage, 0, 0, 0, 0, left, 0, nullptr);
        context->CopySubresourceRegion(waitedImage, 1, 0, 0, 0, right, 0, nullptr);
    }
    if (!immediateContext) context->Release();
    if (FAILED(sessionDevice->GetDeviceRemovedReason())) return TransferResult::DeviceLost;
    return issued ? TransferResult::CopiesIssued : TransferResult::ConversionFailed;
}
} // namespace

TransferResult CopyStereoD3D11(ID3D11Device* sessionDevice, ID3D11Texture2D* left,
    ID3D11Texture2D* right, ID3D11Texture2D* waitedImage, EyeEncoding encoding,
    DXGI_FORMAT negotiated, SrgbTransfer* conversion, bool runtimeSharedColorCopy) noexcept {
    return CopyStereoD3D11Impl(sessionDevice, left, right, waitedImage, encoding,
        negotiated, conversion, runtimeSharedColorCopy, nullptr, nullptr);
}

TransferResult CopyStereoD3D11Verified(ID3D11Device* sessionDevice,
    const VerifiedD3D11Context& verifiedContext, const VerifiedD3D11Target& verifiedTarget,
    ID3D11Texture2D* left, ID3D11Texture2D* right, ID3D11Texture2D* waitedImage,
    EyeEncoding encoding, DXGI_FORMAT negotiated, SrgbTransfer* conversion,
    bool runtimeSharedColorCopy) noexcept {
    if (!sessionDevice || !left || !right || !waitedImage || !verifiedContext || !verifiedTarget)
        return TransferResult::MissingInput;
    if (verifiedContext.Device() != sessionDevice || verifiedTarget.Device() != sessionDevice)
        return TransferResult::WrongDevice;
    if (verifiedTarget.Texture() != waitedImage)
        return TransferResult::MissingInput;
    return CopyStereoD3D11Impl(sessionDevice, left, right, waitedImage, encoding,
        negotiated, conversion, runtimeSharedColorCopy,
        verifiedContext.Context(), &verifiedTarget.Desc());
}

}
