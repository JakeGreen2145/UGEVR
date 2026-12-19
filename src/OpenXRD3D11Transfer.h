#pragma once

struct ID3D11Device;
struct ID3D11Texture2D;

namespace ugevr::openxr {

// Only a producer which knows the view encoding may opt into typeless storage.
enum class EyeEncoding { Typed, LinearRGBA8 };

enum class TransferResult {
    CopiesIssued, MissingInput, AliasedTexture, WrongDevice, UnsupportedLayout,
    UnsupportedSamples, UnsupportedFormat, FormatMismatch, SizeMismatch, DeviceLost
};

// Borrowed resources on the serialized immediate-context owner. The adapter
// selects the successfully waited image and handles release after this call.
[[nodiscard]] TransferResult CopyStereoD3D11(ID3D11Device* sessionDevice,
    ID3D11Texture2D* left, ID3D11Texture2D* right, ID3D11Texture2D* waitedImage,
    EyeEncoding encoding = EyeEncoding::Typed) noexcept;

}
