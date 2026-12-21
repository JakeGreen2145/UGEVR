#pragma once
#include "D3D12Transfer.h"
#include <utility>

namespace ugevr::d3d12 {

// Private fixture extent and typed format. Outputs start in the state required
// by the direct OpenVR copy; no Unity-owned resource is borrowed or transitioned.
inline D3D12_RESOURCE_DESC FixtureTextureDescription() noexcept {
    D3D12_RESOURCE_DESC desc{};
    desc.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D;
    desc.Width = desc.Height = 64;
    desc.DepthOrArraySize = desc.MipLevels = 1;
    desc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
    desc.SampleDesc.Count = 1;
    desc.Layout = D3D12_TEXTURE_LAYOUT_UNKNOWN;
    desc.Flags = D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
    return desc;
}

inline D3D12_RESOURCE_STATES FixtureTextureState(unsigned index) noexcept {
    return index < 2 ? D3D12_RESOURCE_STATE_RENDER_TARGET : D3D12_RESOURCE_STATE_COPY_SOURCE;
}

// The factory receives a temporary quartet, released on any partial failure.
template<class Resource, class Factory>
bool AllocateFixtureTextures(Resource (&published)[4], Factory create) noexcept {
    Resource fresh[4]{};
    for (unsigned i = 0; i < 4; ++i)
        if (!create(fresh[i], FixtureTextureDescription(), FixtureTextureState(i))) return false;
    for (unsigned i = 0; i < 4; ++i) published[i] = std::move(fresh[i]);
    return true;
}

}
