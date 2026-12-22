#pragma once

#include <d3d11.h>
#include <wrl/client.h>

namespace ugevr::openxr {

// Only a producer which knows the view encoding may opt into typeless storage.
// LinearRGBA8 describes the non-sRGB Unity view. Scene values can already be encoded.
enum class SceneColor { Exact, Linear, Gamma };
enum class EyeEncoding { Typed, LinearRGBA8 };

enum class TransferResult {
    CopiesIssued, MissingInput, AliasedTexture, WrongDevice, UnsupportedLayout,
    UnsupportedSamples, UnsupportedFormat, FormatMismatch, SizeMismatch, DeviceLost, ConversionFailed,
    DepthIndex, DepthLayout, DepthFormat, DepthConversion
};

// Per-generation resources only. No borrowed Unity or swapchain views survive Draw.
class FloatDepthTransfer {
public:
    bool Draw(ID3D11Device*, ID3D11DeviceContext*, ID3D11Texture2D*, ID3D11Texture2D*,
              ID3D11Texture2D*, const D3D11_TEXTURE2D_DESC&) noexcept;
private:
    Microsoft::WRL::ComPtr<ID3D11VertexShader> vertex;
    Microsoft::WRL::ComPtr<ID3D11PixelShader> pixel;
    Microsoft::WRL::ComPtr<ID3D11DeviceContext> deferred;
    Microsoft::WRL::ComPtr<ID3D11DepthStencilState> write;
    Microsoft::WRL::ComPtr<ID3D11Texture2D> scratch;
    Microsoft::WRL::ComPtr<ID3D11ShaderResourceView> sample;
    DXGI_FORMAT scratchFormat = DXGI_FORMAT_UNKNOWN;
    UINT scratchWidth = 0, scratchHeight = 0;
};

// One per running generation. Never cache a Unity eye or runtime image.
class SrgbTransfer {
public:
    using Finish = HRESULT (*)(ID3D11DeviceContext*, ID3D11CommandList**);
    explicit SrgbTransfer(Finish finishCommands = nullptr) noexcept : finish(finishCommands) {}
    bool Ready() const noexcept { return byteCopy || deferred != nullptr; }
    bool Initialize(ID3D11Device*, SceneColor, DXGI_FORMAT) noexcept;
    bool ByteCopy() const noexcept { return byteCopy; }
    bool Matches(DXGI_FORMAT format) const noexcept { return format == destination; }
    bool Draw(ID3D11Device*, ID3D11DeviceContext*, ID3D11Texture2D*, ID3D11Texture2D*,
              ID3D11Texture2D*, const D3D11_TEXTURE2D_DESC&) noexcept;
private:
    const Finish finish;
    DXGI_FORMAT destination = DXGI_FORMAT_UNKNOWN;
    bool byteCopy = false;
    bool repack = false;
    Microsoft::WRL::ComPtr<ID3D11Texture2D> packed;
    Microsoft::WRL::ComPtr<ID3D11RenderTargetView> packedRtvs[2];
    UINT packedWidth = 0, packedHeight = 0;
    Microsoft::WRL::ComPtr<ID3D11VertexShader> vertex;
    Microsoft::WRL::ComPtr<ID3D11PixelShader> pixel;
    Microsoft::WRL::ComPtr<ID3D11DeviceContext> deferred;
};

bool MatchesStorage(DXGI_FORMAT storage, DXGI_FORMAT negotiated) noexcept;

// Borrowed resources on the serialized immediate-context owner. The adapter
// selects the successfully waited image and handles release after this call.
// Optional `immediateContext` avoids a per-frame GetImmediateContext/Release pair,
// and optional `prevalidatedTargetDesc` (from an already device-verified swapchain
// image) avoids redundant GetDevice/GetDesc queries on `waitedImage`.
[[nodiscard]] TransferResult CopyStereoD3D11(ID3D11Device* sessionDevice,
    ID3D11Texture2D* left, ID3D11Texture2D* right, ID3D11Texture2D* waitedImage,
    EyeEncoding encoding = EyeEncoding::Typed, DXGI_FORMAT negotiated = DXGI_FORMAT_UNKNOWN,
    SrgbTransfer* conversion = nullptr, bool runtimeSharedColorCopy = false,
    ID3D11DeviceContext* immediateContext = nullptr,
    const D3D11_TEXTURE2D_DESC* prevalidatedTargetDesc = nullptr) noexcept;

}
