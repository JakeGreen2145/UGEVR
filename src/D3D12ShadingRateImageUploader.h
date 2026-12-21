#pragma once

#include "FoveatedShadingRateImage.h"
#include <cstdint>
#include <d3d12.h>
#include <vector>
#include <wrl/client.h>

namespace ugevr::vrs {

struct D3D12VrsCapabilities {
    D3D12_VARIABLE_SHADING_RATE_TIER tier = D3D12_VARIABLE_SHADING_RATE_TIER_NOT_SUPPORTED;
    uint32_t tileSize = 0;
    bool additionalShadingRatesSupported = false; // 4x4 support
    bool tier2Supported = false;
};

// Uploads CPU-generated ShadingRateImagePlan bytes into D3D12 R8_UINT textures
// in D3D12_RESOURCE_STATE_SHADING_RATE_SOURCE with fence-tagged lifetime
// retirement for both staging upload buffers and replaced destination textures.
class D3D12ShadingRateImageUploader final {
public:
    explicit D3D12ShadingRateImageUploader(ID3D12Device* device) noexcept;
    ~D3D12ShadingRateImageUploader() = default;
    D3D12ShadingRateImageUploader(const D3D12ShadingRateImageUploader&) = delete;
    D3D12ShadingRateImageUploader& operator=(const D3D12ShadingRateImageUploader&) = delete;

    [[nodiscard]] static D3D12VrsCapabilities QueryCapabilities(ID3D12Device* device) noexcept;

    // Records upload of `plan` into the eye's R8_UINT Shading Rate Image texture
    // and transitions it to D3D12_RESOURCE_STATE_SHADING_RATE_SOURCE.
    // `completionFenceValue` MUST be non-zero; passing 0 is rejected.
    [[nodiscard]] bool Upload(
        ID3D12GraphicsCommandList* cmdList,
        const ShadingRateImagePlan& plan,
        uint32_t eyeIndex,
        uint64_t completionFenceValue,
        Microsoft::WRL::ComPtr<ID3D12Resource>& outSri) noexcept;

    // Binds the foveated Shading Rate Image for 3D SceneOpaque passes and
    // explicitly resets VRS to 1x1 (null SRI) for UI/HUD/PostProcess passes.
    static void ApplyForPass(
        ID3D12GraphicsCommandList5* cmdList5,
        ID3D12Resource* sri,
        ugevr::depth::CapturePassKind passKind,
        FoveationPreset preset) noexcept;

    // Releases staging buffers and destination textures whose GPU fence completed.
    size_t RetireCompleted(uint64_t completedFenceValue) noexcept;
    [[nodiscard]] size_t InFlightResourceCount() const noexcept { return inFlightResources_.size(); }
    void Reset() noexcept;

private:
    struct EyeSriSlot {
        Microsoft::WRL::ComPtr<ID3D12Resource> texture;
        uint32_t width = 0;
        uint32_t height = 0;
        D3D12_RESOURCE_STATES state = D3D12_RESOURCE_STATE_COPY_DEST;
    };

    struct InFlightResource {
        uint64_t fenceValue = 0;
        Microsoft::WRL::ComPtr<ID3D12Resource> resource;
    };

    bool EnsureEyeTexture(EyeSriSlot& slot, uint32_t width, uint32_t height) noexcept;

    Microsoft::WRL::ComPtr<ID3D12Device> device_;
    EyeSriSlot eyes_[2]{};
    std::vector<InFlightResource> inFlightResources_;
};

} // namespace ugevr::vrs
