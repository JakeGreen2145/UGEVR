#pragma once
#include <dxgiformat.h>

namespace ugevr {

// Negotiation, producer validation and copy must agree on typed views.
// Typeless storage is legal only within the negotiated channel family.
inline constexpr DXGI_FORMAT StereoFormats[] = {
    DXGI_FORMAT_R8G8B8A8_UNORM_SRGB, DXGI_FORMAT_R8G8B8A8_UNORM,
    DXGI_FORMAT_B8G8R8A8_UNORM_SRGB, DXGI_FORMAT_B8G8R8A8_UNORM,
};

constexpr bool SupportedColor(DXGI_FORMAT format) noexcept {
    for (auto candidate : StereoFormats) if (format == candidate) return true;
    return false;
}

constexpr bool MatchesStorage(DXGI_FORMAT storage, DXGI_FORMAT negotiated) noexcept {
    if (!SupportedColor(negotiated)) return false;
    const bool rgba = negotiated == DXGI_FORMAT_R8G8B8A8_UNORM || negotiated == DXGI_FORMAT_R8G8B8A8_UNORM_SRGB;
    return storage == negotiated || storage == (rgba ? DXGI_FORMAT_R8G8B8A8_TYPELESS : DXGI_FORMAT_B8G8R8A8_TYPELESS);
}

}
