#pragma once

#include "NativeDepthMotionPolicy.h"

namespace ugevr::depth {

struct DepthMotionCaptureConfig {
    uint32_t expectedWidth = 0;
    uint32_t expectedHeight = 0;
    uint32_t minSceneDimension = 16;
    uint32_t minSceneDrawCalls = 2;
    bool captureDepth = true;
    bool captureMotionVectors = true;
    bool allowHalfResMotionVectors = true;
};

struct DepthMotionSubmitConfig {
    bool enabled = false;
    bool enableSpaceWarp = false;
    DepthMotionCaptureConfig capture{};
};

struct SubresourceSlice {
    uint32_t mipSlice = 0;
    uint32_t firstArraySlice = 0;
    uint32_t arraySize = 1;
    uint32_t width = 0;
    uint32_t height = 0;

    bool operator==(const SubresourceSlice& other) const noexcept {
        return mipSlice == other.mipSlice &&
               firstArraySlice == other.firstArraySlice &&
               arraySize == other.arraySize;
    }
};

// The classifier can recognize depth SRV aliases, but they cannot serve as DSVs.
inline constexpr bool IsCaptureDepthFormat(DXGI_FORMAT format) noexcept {
    return IsDepthFormat(format) && format != DXGI_FORMAT_R24_UNORM_X8_TYPELESS &&
           format != DXGI_FORMAT_R32_FLOAT_X8X24_TYPELESS;
}

inline uintptr_t EntryCookie(const void* resource, const SubresourceSlice& slice) noexcept {
    const uintptr_t mix = (static_cast<uintptr_t>(slice.mipSlice) << 16) ^
                          (static_cast<uintptr_t>(slice.firstArraySlice) << 4) ^ slice.arraySize;
    return reinterpret_cast<uintptr_t>(resource) ^ (mix * 0x9E3779B9u);
}

// A descriptor can be rebound. Keep evidence per resource and slice, retain
// the GPU resource once per entry, and never evict an active eye's candidates.
template<class Entry, size_t N, class Resource, class Desc>
int32_t TrackTarget(std::array<Entry, N>& entries, size_t& count, Resource* resource,
                    const Desc& desc, const SubresourceSlice& slice) noexcept {
    if (!resource || !slice.arraySize || slice.arraySize > 2) return -1;
    for (size_t i = 0; i < count; ++i) {
        if (entries[i].resource.Get() == resource && entries[i].slice == slice) {
            entries[i].desc = desc;
            return static_cast<int32_t>(i);
        }
    }
    if (count >= N) return -1;
    auto& slot = entries[count];
    slot = {};
    slot.resource = resource;
    slot.desc = desc;
    slot.slice = slice;
    return static_cast<int32_t>(count++);
}

inline bool ShouldCopyBeforeClear(const DepthMotionCaptureConfig& cfg, const SubresourceSlice& slice,
                                  const DepthEvidence& entry, bool alreadyCopied) noexcept {
    return cfg.captureDepth && !alreadyCopied && entry.sceneDraws >= cfg.minSceneDrawCalls &&
           entry.colorBoundDraws && MatchesEye(cfg, slice);
}

} // namespace ugevr::depth
