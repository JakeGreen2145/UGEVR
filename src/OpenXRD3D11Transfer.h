#pragma once

#include "StereoColor.h"
#include <d3d11.h>
#include <wrl/client.h>

namespace ugevr::openxr {

// Only a producer which knows the view encoding may opt into typeless storage.
// LinearRGBA8 describes the non-sRGB Unity view. Scene values can already be encoded.
enum class SceneColor { Exact, Linear, Gamma };
enum class EyeEncoding { Typed, LinearRGBA8 };
enum class EyeOrientation { TopDown, BottomUp };

enum class TransferResult {
    CopiesIssued, MissingInput, AliasedTexture, WrongDevice, UnsupportedLayout,
    UnsupportedSamples, UnsupportedFormat, FormatMismatch, SizeMismatch, DeviceLost, ConversionFailed,
    DepthIndex, DepthLayout, DepthFormat, DepthConversion, DepthUnverified
};

// Per-generation resources only. No borrowed Unity or swapchain views survive Draw.
class FloatDepthTransfer {
public:
    bool HasScratch() const noexcept { return scratch != nullptr; }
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
    bool Configured() const noexcept { return destination != DXGI_FORMAT_UNKNOWN; }
    bool ByteCopy() const noexcept { return byteCopy; }
    bool HasScratch() const noexcept { return packed || scratch; }
    bool Matches(DXGI_FORMAT format) const noexcept { return format == destination; }
    bool Draw(ID3D11Device*, ID3D11DeviceContext*, ID3D11Texture2D*, ID3D11Texture2D*,
              ID3D11Texture2D*, const D3D11_TEXTURE2D_DESC& target,
              const D3D11_TEXTURE2D_DESC& source, EyeOrientation, EyeEncoding) noexcept;
private:
    const Finish finish;
    DXGI_FORMAT destination = DXGI_FORMAT_UNKNOWN;
    bool byteCopy = false;
    bool gamma = false;
    Microsoft::WRL::ComPtr<ID3D11Texture2D> scratch;
    Microsoft::WRL::ComPtr<ID3D11Texture2D> packed;
    Microsoft::WRL::ComPtr<ID3D11RenderTargetView> packedRtvs[2];
    UINT packedWidth = 0, packedHeight = 0;
    Microsoft::WRL::ComPtr<ID3D11VertexShader> vertex, flippedVertex;
    Microsoft::WRL::ComPtr<ID3D11PixelShader> pixel;
    Microsoft::WRL::ComPtr<ID3D11DeviceContext> deferred;
};

using ugevr::MatchesStorage;

// Device-verified immediate context handle (non-owning device pointer + ComPtr context).
// Can only be populated via TryVerify(), which obtains the immediate context directly
// from `device` so a caller cannot supply a context from another device.
class VerifiedD3D11Context {
public:
    bool TryVerify(ID3D11Device* device) noexcept;
    void Reset() noexcept { device_ = nullptr; context_.Reset(); }
    ID3D11Device* Device() const noexcept { return device_; }
    ID3D11DeviceContext* Context() const noexcept { return context_.Get(); }
    explicit operator bool() const noexcept { return device_ != nullptr && context_ != nullptr; }
private:
    ID3D11Device* device_ = nullptr;
    Microsoft::WRL::ComPtr<ID3D11DeviceContext> context_;
};

// Device-verified swapchain target descriptor bound to an exact (device, texture) identity.
// Non-owning: never retains a COM reference to the borrowed swapchain image.
// Can only be populated via TryVerify(), which verifies GetDevice() == device and caches GetDesc().
class VerifiedD3D11Target {
public:
    bool TryVerify(ID3D11Device* device, ID3D11Texture2D* texture) noexcept;
    ID3D11Device* Device() const noexcept { return device_; }
    ID3D11Texture2D* Texture() const noexcept { return texture_; }
    const D3D11_TEXTURE2D_DESC& Desc() const noexcept { return desc_; }
    explicit operator bool() const noexcept { return device_ != nullptr && texture_ != nullptr; }
private:
    ID3D11Device* device_ = nullptr;
    ID3D11Texture2D* texture_ = nullptr;
    D3D11_TEXTURE2D_DESC desc_{};
};

// Borrowed resources on the serialized immediate-context owner. The adapter
// selects the successfully waited image and handles release after this call.
// Fully self-validating on every call.
[[nodiscard]] TransferResult CopyStereoD3D11(ID3D11Device* sessionDevice,
    ID3D11Texture2D* left, ID3D11Texture2D* right, ID3D11Texture2D* waitedImage,
    EyeEncoding encoding = EyeEncoding::Typed, DXGI_FORMAT negotiated = DXGI_FORMAT_UNKNOWN,
    SrgbTransfer* conversion = nullptr, bool runtimeSharedColorCopy = false,
    EyeOrientation orientation = EyeOrientation::TopDown) noexcept;

// Verified fast path for D3D11Frame: checks that `verifiedContext` and `verifiedTarget`
// match `sessionDevice` and `waitedImage` before reusing the cached context/descriptor.
// Refuses any mismatched context or target before issuing any copy.
[[nodiscard]] TransferResult CopyStereoD3D11Verified(ID3D11Device* sessionDevice,
    const VerifiedD3D11Context& verifiedContext, const VerifiedD3D11Target& verifiedTarget,
    ID3D11Texture2D* left, ID3D11Texture2D* right, ID3D11Texture2D* waitedImage,
    EyeEncoding encoding = EyeEncoding::Typed, DXGI_FORMAT negotiated = DXGI_FORMAT_UNKNOWN,
    SrgbTransfer* conversion = nullptr, bool runtimeSharedColorCopy = false,
    EyeOrientation orientation = EyeOrientation::TopDown) noexcept;

}
