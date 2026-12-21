#include "D3D12ShadingRateImageUploader.h"
#include <algorithm>
#include <cstring>

namespace ugevr::vrs {

using Microsoft::WRL::ComPtr;

D3D12ShadingRateImageUploader::D3D12ShadingRateImageUploader(
    ID3D12Device* device,
    const D3D12VrsCapabilities* capabilitiesOverride) noexcept
    : device_(device),
      caps_(capabilitiesOverride ? *capabilitiesOverride : QueryCapabilities(device)) {}

D3D12ShadingRateImageUploader::~D3D12ShadingRateImageUploader() noexcept {
    Reset();
}

D3D12VrsCapabilities D3D12ShadingRateImageUploader::QueryCapabilities(ID3D12Device* device) noexcept {
    D3D12VrsCapabilities caps{};
    if (!device) return caps;
    D3D12_FEATURE_DATA_D3D12_OPTIONS6 opts6{};
    if (FAILED(device->CheckFeatureSupport(D3D12_FEATURE_D3D12_OPTIONS6, &opts6, sizeof(opts6)))) {
        return caps;
    }
    caps.tier = opts6.VariableShadingRateTier;
    caps.tileSize = opts6.ShadingRateImageTileSize;
    caps.additionalShadingRatesSupported = opts6.AdditionalShadingRatesSupported != FALSE;
    caps.tier2Supported = (opts6.VariableShadingRateTier >= D3D12_VARIABLE_SHADING_RATE_TIER_2) &&
                          (opts6.ShadingRateImageTileSize >= 4);
    return caps;
}

bool D3D12ShadingRateImageUploader::ValidatePlanRates(
    const ShadingRateImagePlan& plan,
    const D3D12VrsCapabilities& caps) noexcept {
    constexpr uint16_t kBaseAllowedMask =
        (1u << D3D12_SHADING_RATE_1X1) |
        (1u << D3D12_SHADING_RATE_1X2) |
        (1u << D3D12_SHADING_RATE_2X1) |
        (1u << D3D12_SHADING_RATE_2X2);
    constexpr uint16_t kAdditionalAllowedMask =
        kBaseAllowedMask |
        (1u << D3D12_SHADING_RATE_2X4) |
        (1u << D3D12_SHADING_RATE_4X2) |
        (1u << D3D12_SHADING_RATE_4X4);
    const uint16_t allowedMask = caps.additionalShadingRatesSupported ? kAdditionalAllowedMask : kBaseAllowedMask;
    for (uint8_t rate : plan.tiles) {
        if (rate > 15u || ((allowedMask >> rate) & 1u) == 0u) return false;
    }
    return true;
}

bool D3D12ShadingRateImageUploader::EnsureEyeTexture(
    EyeSriSlot& slot,
    uint32_t width,
    uint32_t height) noexcept {
    if (!device_) return false;
    if (slot.texture && slot.width == width && slot.height == height) {
        return true;
    }

    D3D12_HEAP_PROPERTIES heap{};
    heap.Type = D3D12_HEAP_TYPE_DEFAULT;

    D3D12_RESOURCE_DESC desc{};
    desc.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D;
    desc.Width = width;
    desc.Height = height;
    desc.DepthOrArraySize = 1;
    desc.MipLevels = 1;
    desc.Format = DXGI_FORMAT_R8_UINT;
    desc.SampleDesc.Count = 1;
    desc.Layout = D3D12_TEXTURE_LAYOUT_UNKNOWN;
    desc.Flags = D3D12_RESOURCE_FLAG_NONE;

    ComPtr<ID3D12Resource> created;
    if (FAILED(device_->CreateCommittedResource(
            &heap, D3D12_HEAP_FLAG_NONE, &desc, D3D12_RESOURCE_STATE_COPY_DEST,
            nullptr, IID_PPV_ARGS(&created))) || !created) {
        return false;
    }

    D3D12_PLACED_SUBRESOURCE_FOOTPRINT footprint{};
    UINT64 requiredBytes = 0;
    device_->GetCopyableFootprints(&desc, 0, 1, 0, &footprint, nullptr, nullptr, &requiredBytes);
    if (requiredBytes == 0 || footprint.Footprint.RowPitch < width) {
        return false;
    }

    slot.texture = std::move(created);
    slot.width = width;
    slot.height = height;
    slot.state = D3D12_RESOURCE_STATE_COPY_DEST;
    slot.footprint = footprint;
    slot.requiredBytes = requiredBytes;
    return true;
}

bool D3D12ShadingRateImageUploader::AcquireStagingBuffer(
    UINT64 requiredBytes,
    PooledStagingBuffer& outStaging) noexcept {
    outStaging = {};
    const UINT64 maxReuseBytes = (std::max)(requiredBytes * 2ull, UINT64{65536});
    for (size_t i = 0; i < freeStagingBuffers_.size(); ++i) {
        auto& candidate = freeStagingBuffers_[i];
        if (candidate.resource && candidate.mapped &&
            candidate.byteWidth >= requiredBytes && candidate.byteWidth <= maxReuseBytes) {
            outStaging = std::move(candidate);
            freeStagingBuffers_.erase(freeStagingBuffers_.begin() + static_cast<ptrdiff_t>(i));
            return true;
        }
    }

    D3D12_HEAP_PROPERTIES uploadHeap{};
    uploadHeap.Type = D3D12_HEAP_TYPE_UPLOAD;
    D3D12_RESOURCE_DESC bufDesc{};
    bufDesc.Dimension = D3D12_RESOURCE_DIMENSION_BUFFER;
    bufDesc.Width = requiredBytes;
    bufDesc.Height = 1;
    bufDesc.DepthOrArraySize = 1;
    bufDesc.MipLevels = 1;
    bufDesc.SampleDesc.Count = 1;
    bufDesc.Layout = D3D12_TEXTURE_LAYOUT_ROW_MAJOR;

    ComPtr<ID3D12Resource> staging;
    if (FAILED(device_->CreateCommittedResource(
            &uploadHeap, D3D12_HEAP_FLAG_NONE, &bufDesc, D3D12_RESOURCE_STATE_GENERIC_READ,
            nullptr, IID_PPV_ARGS(&staging))) || !staging) {
        return false;
    }

    void* mapped = nullptr;
    const D3D12_RANGE readRange{0, 0};
    if (FAILED(staging->Map(0, &readRange, &mapped)) || !mapped) {
        return false;
    }

    outStaging.resource = std::move(staging);
    outStaging.byteWidth = requiredBytes;
    outStaging.mapped = mapped;
    return true;
}

void D3D12ShadingRateImageUploader::ReleaseStagingPool() noexcept {
    for (auto& buf : freeStagingBuffers_) {
        if (buf.resource && buf.mapped) {
            buf.resource->Unmap(0, nullptr);
        }
    }
    freeStagingBuffers_.clear();
}

bool D3D12ShadingRateImageUploader::Upload(
    ID3D12GraphicsCommandList* cmdList,
    const ShadingRateImagePlan& plan,
    uint32_t eyeIndex,
    uint64_t completionFenceValue,
    ComPtr<ID3D12Resource>& outSri) noexcept {
    outSri.Reset();
    if (!device_ || !cmdList || completionFenceValue == 0) return false;
    if (!caps_.tier2Supported || plan.tileSize == 0 || plan.tileSize != caps_.tileSize) return false;
    if (plan.tilesWidth == 0 || plan.tilesHeight == 0) return false;
    if (static_cast<uint64_t>(plan.tilesWidth) * static_cast<uint64_t>(plan.tilesHeight) != plan.tiles.size()) {
        return false;
    }
    if (!ValidatePlanRates(plan, caps_)) return false;
    if (FAILED(device_->GetDeviceRemovedReason())) return false;

    auto& slot = eyes_[eyeIndex & 1u];
    if (!EnsureEyeTexture(slot, plan.tilesWidth, plan.tilesHeight)) return false;

    PooledStagingBuffer staging{};
    if (!AcquireStagingBuffer(slot.requiredBytes, staging)) return false;

    auto* dstBytes = static_cast<uint8_t*>(staging.mapped);
    if (slot.footprint.Footprint.RowPitch == plan.tilesWidth) {
        std::memcpy(dstBytes, plan.tiles.data(), plan.tiles.size());
    } else {
        for (uint32_t y = 0; y < plan.tilesHeight; ++y) {
            std::memcpy(
                dstBytes + static_cast<size_t>(y) * slot.footprint.Footprint.RowPitch,
                plan.tiles.data() + static_cast<size_t>(y) * plan.tilesWidth,
                plan.tilesWidth);
        }
    }

    if (slot.state != D3D12_RESOURCE_STATE_COPY_DEST) {
        D3D12_RESOURCE_BARRIER toCopy{};
        toCopy.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
        toCopy.Transition = {slot.texture.Get(), 0, slot.state, D3D12_RESOURCE_STATE_COPY_DEST};
        cmdList->ResourceBarrier(1, &toCopy);
        slot.state = D3D12_RESOURCE_STATE_COPY_DEST;
    }

    D3D12_TEXTURE_COPY_LOCATION dstLoc{};
    dstLoc.pResource = slot.texture.Get();
    dstLoc.Type = D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;
    dstLoc.SubresourceIndex = 0;

    D3D12_TEXTURE_COPY_LOCATION srcLoc{};
    srcLoc.pResource = staging.resource.Get();
    srcLoc.Type = D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT;
    srcLoc.PlacedFootprint = slot.footprint;
    cmdList->CopyTextureRegion(&dstLoc, 0, 0, 0, &srcLoc, nullptr);

    D3D12_RESOURCE_BARRIER toSri{};
    toSri.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
    toSri.Transition = {slot.texture.Get(), 0, D3D12_RESOURCE_STATE_COPY_DEST, D3D12_RESOURCE_STATE_SHADING_RATE_SOURCE};
    cmdList->ResourceBarrier(1, &toSri);
    slot.state = D3D12_RESOURCE_STATE_SHADING_RATE_SOURCE;

    if (FAILED(device_->GetDeviceRemovedReason())) {
        if (staging.resource && staging.mapped) staging.resource->Unmap(0, nullptr);
        return false;
    }

    // Retain BOTH the upload staging buffer and destination SRI texture until GPU fence completion.
    inFlightResources_.push_back(InFlightResource{
        completionFenceValue, std::move(staging.resource), staging.byteWidth, staging.mapped});
    inFlightResources_.push_back(InFlightResource{completionFenceValue, slot.texture, 0, nullptr});
    outSri = slot.texture;
    return true;
}

bool D3D12ShadingRateImageUploader::ApplyForPass(
    ID3D12GraphicsCommandList5* cmdList5,
    ID3D12Resource* sri,
    ugevr::depth::CapturePassKind passKind,
    FoveationPreset preset,
    uint64_t drawCompletionFenceValue,
    const VrsCommandSink* sinkOverride) noexcept {
    // Gate ALL shading-rate commands (including UI reset) on queried Tier-2 VRS support.
    if (!caps_.tier2Supported) return false;
    const bool useSink = sinkOverride && sinkOverride->setShadingRate && sinkOverride->setShadingRateImage;
    if (!useSink && !cmdList5) return false;

    if (sri && ShouldApplyFoveatedVrs(passKind, preset)) {
        if (drawCompletionFenceValue == 0) return false;
        const D3D12_SHADING_RATE_COMBINER combiners[2] = {
            D3D12_SHADING_RATE_COMBINER_PASSTHROUGH,
            D3D12_SHADING_RATE_COMBINER_OVERRIDE,
        };
        if (useSink) {
            sinkOverride->setShadingRate(sinkOverride->context, D3D12_SHADING_RATE_1X1, combiners);
            sinkOverride->setShadingRateImage(sinkOverride->context, sri);
        } else {
            cmdList5->RSSetShadingRate(D3D12_SHADING_RATE_1X1, combiners);
            cmdList5->RSSetShadingRateImage(sri);
        }
        // Keep the bound SRI alive through drawCompletionFenceValue even if the
        // cached eye texture is replaced by a resize after uploadFenceValue completes.
        // Deduplicate identical (fence, sri) pairs across multi-pass scene draws.
        bool alreadyRetained = false;
        for (auto it = inFlightResources_.rbegin(); it != inFlightResources_.rend(); ++it) {
            if (it->stagingMapped == nullptr &&
                it->resource.Get() == sri &&
                it->fenceValue >= drawCompletionFenceValue) {
                alreadyRetained = true;
                break;
            }
        }
        if (!alreadyRetained) {
            inFlightResources_.push_back(InFlightResource{drawCompletionFenceValue, sri, 0, nullptr});
        }
        return true;
    }

    if (useSink) {
        sinkOverride->setShadingRateImage(sinkOverride->context, nullptr);
        sinkOverride->setShadingRate(sinkOverride->context, D3D12_SHADING_RATE_1X1, nullptr);
    } else {
        cmdList5->RSSetShadingRateImage(nullptr);
        cmdList5->RSSetShadingRate(D3D12_SHADING_RATE_1X1, nullptr);
    }
    return true;
}

void D3D12ShadingRateImageUploader::InvalidateEye(uint32_t eyeIndex) noexcept {
    auto& slot = eyes_[eyeIndex & 1u];
    slot.texture.Reset();
    slot.width = 0;
    slot.height = 0;
    slot.state = D3D12_RESOURCE_STATE_COPY_DEST;
    slot.footprint = {};
    slot.requiredBytes = 0;
}

size_t D3D12ShadingRateImageUploader::RetireCompleted(uint64_t completedFenceValue) noexcept {
    size_t write = 0;
    for (size_t read = 0; read < inFlightResources_.size(); ++read) {
        auto& entry = inFlightResources_[read];
        if (entry.fenceValue <= completedFenceValue) {
            if (entry.stagingMapped != nullptr && entry.resource) {
                if (freeStagingBuffers_.size() < kMaxPooledStagingBuffers) {
                    freeStagingBuffers_.push_back(PooledStagingBuffer{
                        std::move(entry.resource), entry.stagingBytes, entry.stagingMapped});
                } else {
                    entry.resource->Unmap(0, nullptr);
                }
            }
        } else {
            if (write != read) {
                inFlightResources_[write] = std::move(entry);
            }
            ++write;
        }
    }
    inFlightResources_.resize(write);
    return inFlightResources_.size();
}

void D3D12ShadingRateImageUploader::Reset() noexcept {
    for (auto& entry : inFlightResources_) {
        if (entry.stagingMapped != nullptr && entry.resource) {
            entry.resource->Unmap(0, nullptr);
        }
    }
    inFlightResources_.clear();
    ReleaseStagingPool();
    for (int i = 0; i < 2; ++i) {
        eyes_[i].texture.Reset();
        eyes_[i].width = 0;
        eyes_[i].height = 0;
        eyes_[i].state = D3D12_RESOURCE_STATE_COPY_DEST;
        eyes_[i].footprint = {};
        eyes_[i].requiredBytes = 0;
    }
}

} // namespace ugevr::vrs
