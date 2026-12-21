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
    for (uint8_t rate : plan.tiles) {
        switch (rate) {
        case D3D12_SHADING_RATE_1X1:
        case D3D12_SHADING_RATE_1X2:
        case D3D12_SHADING_RATE_2X1:
        case D3D12_SHADING_RATE_2X2:
            break;
        case D3D12_SHADING_RATE_2X4:
        case D3D12_SHADING_RATE_4X2:
        case D3D12_SHADING_RATE_4X4:
            if (!caps.additionalShadingRatesSupported) return false;
            break;
        default:
            return false;
        }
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
    slot.texture = created;
    slot.width = width;
    slot.height = height;
    slot.state = D3D12_RESOURCE_STATE_COPY_DEST;
    return true;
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

    const auto texDesc = slot.texture->GetDesc();
    D3D12_PLACED_SUBRESOURCE_FOOTPRINT footprint{};
    UINT64 requiredBytes = 0;
    device_->GetCopyableFootprints(&texDesc, 0, 1, 0, &footprint, nullptr, nullptr, &requiredBytes);
    if (requiredBytes == 0 || footprint.Footprint.RowPitch < plan.tilesWidth) return false;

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
    if (FAILED(staging->Map(0, &readRange, &mapped)) || !mapped) return false;
    auto* dstBytes = static_cast<uint8_t*>(mapped);
    for (uint32_t y = 0; y < plan.tilesHeight; ++y) {
        std::memcpy(
            dstBytes + static_cast<size_t>(y) * footprint.Footprint.RowPitch,
            plan.tiles.data() + static_cast<size_t>(y) * plan.tilesWidth,
            plan.tilesWidth);
    }
    staging->Unmap(0, nullptr);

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
    srcLoc.pResource = staging.Get();
    srcLoc.Type = D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT;
    srcLoc.PlacedFootprint = footprint;
    cmdList->CopyTextureRegion(&dstLoc, 0, 0, 0, &srcLoc, nullptr);

    D3D12_RESOURCE_BARRIER toSri{};
    toSri.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
    toSri.Transition = {slot.texture.Get(), 0, D3D12_RESOURCE_STATE_COPY_DEST, D3D12_RESOURCE_STATE_SHADING_RATE_SOURCE};
    cmdList->ResourceBarrier(1, &toSri);
    slot.state = D3D12_RESOURCE_STATE_SHADING_RATE_SOURCE;

    if (FAILED(device_->GetDeviceRemovedReason())) return false;

    // Retain BOTH the upload staging buffer and destination SRI texture until GPU fence completion.
    inFlightResources_.push_back(InFlightResource{completionFenceValue, std::move(staging)});
    inFlightResources_.push_back(InFlightResource{completionFenceValue, slot.texture});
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
        inFlightResources_.push_back(InFlightResource{drawCompletionFenceValue, sri});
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

size_t D3D12ShadingRateImageUploader::RetireCompleted(uint64_t completedFenceValue) noexcept {
    inFlightResources_.erase(
        std::remove_if(inFlightResources_.begin(), inFlightResources_.end(),
            [completedFenceValue](const InFlightResource& entry) {
                return entry.fenceValue <= completedFenceValue;
            }),
        inFlightResources_.end());
    return inFlightResources_.size();
}

void D3D12ShadingRateImageUploader::Reset() noexcept {
    for (int i = 0; i < 2; ++i) {
        eyes_[i].texture.Reset();
        eyes_[i].width = 0;
        eyes_[i].height = 0;
        eyes_[i].state = D3D12_RESOURCE_STATE_COPY_DEST;
    }
    inFlightResources_.clear();
}

} // namespace ugevr::vrs
