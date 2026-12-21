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
    bool additionalShadingRatesSupported = false; // 4x4, 2x4, 4x2 support
    bool tier2Supported = false;
};

// Optional command sink for deterministic offline verification of ApplyForPass
// without requiring hardware Tier-2 VRS on the test runner.
struct VrsCommandSink {
    void* context = nullptr;
    void (*setShadingRate)(void* ctx, D3D12_SHADING_RATE baseRate, const D3D12_SHADING_RATE_COMBINER* combiners) = nullptr;
    void (*setShadingRateImage)(void* ctx, ID3D12Resource* sri) = nullptr;
};

// Uploads CPU-generated ShadingRateImagePlan bytes into D3D12 R8_UINT textures
// in D3D12_RESOURCE_STATE_SHADING_RATE_SOURCE with fence-tagged lifetime
// retirement for staging upload buffers, replaced destination textures, and
// draw-bound SRIs.
class D3D12ShadingRateImageUploader final {
public:
    explicit D3D12ShadingRateImageUploader(
        ID3D12Device* device,
        const D3D12VrsCapabilities* capabilitiesOverride = nullptr) noexcept;
    // Precondition: caller MUST drain all submitted GPU work referencing
    // uploaded/bound SRIs and staging buffers before destroying the uploader.
    // Destroying unmaps and releases all pooled and in-flight resources immediately.
    ~D3D12ShadingRateImageUploader() noexcept;
    D3D12ShadingRateImageUploader(const D3D12ShadingRateImageUploader&) = delete;
    D3D12ShadingRateImageUploader& operator=(const D3D12ShadingRateImageUploader&) = delete;

    [[nodiscard]] static D3D12VrsCapabilities QueryCapabilities(ID3D12Device* device) noexcept;
    [[nodiscard]] const D3D12VrsCapabilities& Capabilities() const noexcept { return caps_; }

    // Records upload of `plan` into the eye's R8_UINT Shading Rate Image texture
    // and transitions it to D3D12_RESOURCE_STATE_SHADING_RATE_SOURCE.
    // `completionFenceValue` MUST be non-zero; passing 0 is rejected.
    // Rejects additional shading rates (4x4, 2x4, 4x2) when the device does not
    // advertise AdditionalShadingRatesSupported.
    [[nodiscard]] bool Upload(
        ID3D12GraphicsCommandList* cmdList,
        const ShadingRateImagePlan& plan,
        uint32_t eyeIndex,
        uint64_t completionFenceValue,
        Microsoft::WRL::ComPtr<ID3D12Resource>& outSri) noexcept;

    // Binds the foveated Shading Rate Image for 3D SceneOpaque passes and
    // explicitly resets VRS to 1x1 (null SRI) for UI/HUD/PostProcess passes.
    // Gated on queried Tier-2 VRS capability: returns false without issuing any
    // VRS commands (including UI reset) when Tier-2 VRS is unsupported.
    // When binding a non-null `sri`, `drawCompletionFenceValue` MUST be non-zero
    // so the SRI stays alive in the retirement queue through GPU draw completion.
    [[nodiscard]] bool ApplyForPass(
        ID3D12GraphicsCommandList5* cmdList5,
        ID3D12Resource* sri,
        ugevr::depth::CapturePassKind passKind,
        FoveationPreset preset,
        uint64_t drawCompletionFenceValue,
        const VrsCommandSink* sinkOverride = nullptr) noexcept;

    // Drops the cached eye SRI texture so the next Upload() allocates a fresh
    // texture in D3D12_RESOURCE_STATE_COPY_DEST (safe when an earlier upload
    // command list was discarded/abandoned without submission). Any already
    // recorded upload remains safely pinned in inFlightResources_ until retired.
    void InvalidateEye(uint32_t eyeIndex) noexcept;

    // Releases staging buffers and destination/bound SRIs whose GPU fence completed.
    size_t RetireCompleted(uint64_t completedFenceValue) noexcept;
    [[nodiscard]] size_t InFlightResourceCount() const noexcept { return inFlightResources_.size(); }
    [[nodiscard]] size_t PendingRetirementCount() const noexcept { return inFlightResources_.size(); }
    [[nodiscard]] size_t PooledStagingBufferCount() const noexcept { return freeStagingBuffers_.size(); }
    // Precondition: caller MUST drain all submitted GPU work referencing
    // uploaded/bound SRIs and staging buffers before calling Reset().
    // Unmaps and releases all pooled and in-flight resources immediately.
    void Reset() noexcept;

private:
    static constexpr size_t kMaxPooledStagingBuffers = 8;

    struct EyeSriSlot {
        Microsoft::WRL::ComPtr<ID3D12Resource> texture;
        uint32_t width = 0;
        uint32_t height = 0;
        D3D12_RESOURCE_STATES state = D3D12_RESOURCE_STATE_COPY_DEST;
        D3D12_PLACED_SUBRESOURCE_FOOTPRINT footprint{};
        UINT64 requiredBytes = 0;
    };

    struct PooledStagingBuffer {
        Microsoft::WRL::ComPtr<ID3D12Resource> resource;
        UINT64 byteWidth = 0;
        void* mapped = nullptr;
    };

    struct InFlightResource {
        uint64_t fenceValue = 0;
        Microsoft::WRL::ComPtr<ID3D12Resource> resource;
        UINT64 stagingBytes = 0;
        void* stagingMapped = nullptr;
    };

    static bool ValidatePlanRates(const ShadingRateImagePlan& plan, const D3D12VrsCapabilities& caps) noexcept;
    bool EnsureEyeTexture(EyeSriSlot& slot, uint32_t width, uint32_t height) noexcept;
    bool AcquireStagingBuffer(UINT64 requiredBytes, PooledStagingBuffer& outStaging) noexcept;
    void ReleaseStagingPool() noexcept;

    Microsoft::WRL::ComPtr<ID3D12Device> device_;
    D3D12VrsCapabilities caps_{};
    EyeSriSlot eyes_[2]{};
    std::vector<InFlightResource> inFlightResources_;
    std::vector<PooledStagingBuffer> freeStagingBuffers_;
};

} // namespace ugevr::vrs
