#include "OpenXRD3D11Transfer.h"
#include <d3d11.h>

namespace ugevr::openxr {

static bool SupportedColor(DXGI_FORMAT format) noexcept {
    return format == DXGI_FORMAT_R8G8B8A8_UNORM || format == DXGI_FORMAT_R8G8B8A8_UNORM_SRGB ||
           format == DXGI_FORMAT_B8G8R8A8_UNORM || format == DXGI_FORMAT_B8G8R8A8_UNORM_SRGB;
}

TransferResult CopyStereoD3D11(ID3D11Device* sessionDevice, ID3D11Texture2D* left,
    ID3D11Texture2D* right, ID3D11Texture2D* waitedImage, EyeEncoding encoding) noexcept {
    if (!sessionDevice || !left || !right || !waitedImage)
        return TransferResult::MissingInput;
    if (left == right || left == waitedImage || right == waitedImage)
        return TransferResult::AliasedTexture;

    // Validate the complete pair before queuing even the first slice.
    ID3D11Texture2D* textures[] = {waitedImage, left, right};
    D3D11_TEXTURE2D_DESC target{};
    DXGI_FORMAT leftFormat = DXGI_FORMAT_UNKNOWN;
    for (auto* texture : textures) {
        ID3D11Device* owner = nullptr;
        texture->GetDevice(&owner);
        const bool sameDevice = owner == sessionDevice;
        owner->Release();
        if (!sameDevice)
            return TransferResult::WrongDevice;

        D3D11_TEXTURE2D_DESC desc{};
        texture->GetDesc(&desc);
        if (desc.ArraySize != (texture == waitedImage ? 2u : 1u) || desc.MipLevels != 1 ||
            desc.Usage != D3D11_USAGE_DEFAULT || !(desc.BindFlags & D3D11_BIND_RENDER_TARGET) ||
            desc.CPUAccessFlags != 0 || desc.MiscFlags != 0)
            return TransferResult::UnsupportedLayout;
        if (desc.SampleDesc.Count != 1 || desc.SampleDesc.Quality != 0)
            return TransferResult::UnsupportedSamples;
        const bool linearSource = texture != waitedImage && encoding == EyeEncoding::LinearRGBA8;
        if (linearSource) {
            if (target.Format != DXGI_FORMAT_R8G8B8A8_UNORM ||
                (desc.Format != DXGI_FORMAT_R8G8B8A8_TYPELESS && desc.Format != target.Format))
                return TransferResult::FormatMismatch;
            if (texture == left) leftFormat = desc.Format;
            if (desc.Format != leftFormat) return TransferResult::FormatMismatch;
        } else if (!SupportedColor(desc.Format)) {
            return TransferResult::UnsupportedFormat;
        }
        if (texture == waitedImage) {
            target = desc;
            continue;
        }
        if (!linearSource && desc.Format != target.Format)
            return TransferResult::FormatMismatch;
        if (desc.Width != target.Width || desc.Height != target.Height)
            return TransferResult::SizeMismatch;
    }

    if (FAILED(sessionDevice->GetDeviceRemovedReason()))
        return TransferResult::DeviceLost;
    ID3D11DeviceContext* context = nullptr;
    sessionDevice->GetImmediateContext(&context);
    // One mip per slice, so the eye index is the destination subresource.
    context->CopySubresourceRegion(waitedImage, 0, 0, 0, 0, left, 0, nullptr);
    context->CopySubresourceRegion(waitedImage, 1, 0, 0, 0, right, 0, nullptr);
    context->Release();
    return FAILED(sessionDevice->GetDeviceRemovedReason())
        ? TransferResult::DeviceLost : TransferResult::CopiesIssued;
}

}
