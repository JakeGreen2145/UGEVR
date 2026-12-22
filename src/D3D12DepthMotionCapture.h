#pragma once

#include <array>
#include <cstdint>
#include <d3d12.h>
#include <unordered_map>
#include <vector>
#include <wrl/client.h>

namespace ugevr::d3d12 {

struct DepthMotionCaptureConfig {
    uint32_t expectedWidth = 0;
    uint32_t expectedHeight = 0;
    uint32_t minSceneDimension = 16;
    uint32_t minSceneDrawCalls = 2;
    bool captureDepth = true;
    bool captureMotionVectors = true;
    bool allowHalfResMotionVectors = true;
};

struct SubresourceSlice {
    UINT mipSlice = 0;
    UINT firstArraySlice = 0;
    UINT arraySize = 1;
    UINT width = 0;
    UINT height = 0;

    bool operator==(const SubresourceSlice& other) const noexcept {
        return mipSlice == other.mipSlice &&
               firstArraySlice == other.firstArraySlice &&
               arraySize == other.arraySize;
    }
};

struct CapturedD3D12Snapshot {
    Microsoft::WRL::ComPtr<ID3D12Resource> depthResource;
    D3D12_RESOURCE_DESC depthDesc{};
    SubresourceSlice depthSubresource{};
    DXGI_FORMAT depthViewFormat = DXGI_FORMAT_UNKNOWN;
    bool depthReversedZ = false;
    uint32_t depthSceneDraws = 0;
    bool depthCapturedBeforeClear = false;

    Microsoft::WRL::ComPtr<ID3D12Resource> motionVectorResource;
    D3D12_RESOURCE_DESC motionDesc{};
    SubresourceSlice motionSubresource{};
    DXGI_FORMAT motionViewFormat = DXGI_FORMAT_UNKNOWN;
    uint32_t motionDraws = 0;

    bool HasDepth() const noexcept { return depthResource != nullptr; }
    bool HasMotionVectors() const noexcept { return motionVectorResource != nullptr; }
};

// D3D12 graphics-API boundary descriptor-table observer and barrier-safe
// snapshot capturer for scene depth-stencil and motion-vector targets.
// Pipeline-agnostic across Built-in, URP, HDRP, and Custom SRPs.
class D3D12DepthMotionCapture final {
public:
    static constexpr size_t kMaxCandidates = 32;
    static constexpr size_t kMaxBoundRtvs = 8;

    D3D12DepthMotionCapture(ID3D12Device* device, const DepthMotionCaptureConfig& config = {}) noexcept;
    ~D3D12DepthMotionCapture() = default;
    D3D12DepthMotionCapture(const D3D12DepthMotionCapture&) = delete;
    D3D12DepthMotionCapture& operator=(const D3D12DepthMotionCapture&) = delete;

    void Configure(const DepthMotionCaptureConfig& config) noexcept;
    void Reset() noexcept;

    // Device-level descriptor & initial-state registration hooks.
    void OnCreateResourceState(ID3D12Resource* resource, D3D12_RESOURCE_STATES initialState) noexcept;
    void OnCreateRenderTargetView(
        ID3D12Resource* resource,
        const D3D12_RENDER_TARGET_VIEW_DESC* desc,
        D3D12_CPU_DESCRIPTOR_HANDLE destDescriptor) noexcept;
    void OnCreateDepthStencilView(
        ID3D12Resource* resource,
        const D3D12_DEPTH_STENCIL_VIEW_DESC* desc,
        D3D12_CPU_DESCRIPTOR_HANDLE destDescriptor) noexcept;
    // Evicts descriptor-table and state-tracking entries when a resource is destroyed.
    void OnDestroyResource(ID3D12Resource* resource) noexcept;

    // Command-list boundary hooks.
    void BeginEye(uint64_t frameNumber, uint32_t eyeIndex = 0) noexcept;
    void OnResourceBarriers(UINT numBarriers, const D3D12_RESOURCE_BARRIER* barriers) noexcept;
    void OnOMSetRenderTargets(
        UINT numRtvDescriptors,
        const D3D12_CPU_DESCRIPTOR_HANDLE* rtvDescriptors,
        BOOL rtsSingleHandleToDescriptorRange,
        const D3D12_CPU_DESCRIPTOR_HANDLE* dsvDescriptor) noexcept;
    void OnClearDepthStencilView(
        ID3D12GraphicsCommandList* cmdList,
        D3D12_CPU_DESCRIPTOR_HANDLE dsv,
        D3D12_CLEAR_FLAGS clearFlags,
        FLOAT depth) noexcept;
    void OnDraw(UINT vertexOrIndexCount, UINT instanceCount = 1) noexcept;

    // Records final barrier-safe snapshot copies onto `cmdList` for the winning
    // depth (if not already snapshotted before a clear) and motion-vector targets.
    // `completionFenceValue` MUST be non-zero; passing 0 is rejected.
    // Both copied source AND destination resources are retained in the GPU in-flight
    // retirement queue tagged with `completionFenceValue` until RetireCompleted()
    // is called with a fence value >= `completionFenceValue` (or Reset() after GPU drain).
    [[nodiscard]] CapturedD3D12Snapshot EndEye(
        ID3D12GraphicsCommandList* cmdList,
        uint64_t completionFenceValue) noexcept;

    // Releases all copied source and destination resources whose GPU work completed
    // at or before `completedFenceValue`. Returns the count still retained.
    size_t RetireCompleted(uint64_t completedFenceValue) noexcept;
    [[nodiscard]] size_t InFlightResourceCount() const noexcept { return inFlightResources_.size(); }

private:
    struct DescriptorBinding {
        ID3D12Resource* resource = nullptr; // non-owning in descriptor table; retained via ComPtr in per-eye state
        D3D12_RESOURCE_DESC desc{};
        SubresourceSlice slice{};
        DXGI_FORMAT viewFormat = DXGI_FORMAT_UNKNOWN;
    };

    struct RetainedBinding {
        Microsoft::WRL::ComPtr<ID3D12Resource> resource;
        D3D12_RESOURCE_DESC desc{};
        SubresourceSlice slice{};
        DXGI_FORMAT viewFormat = DXGI_FORMAT_UNKNOWN;
    };

    struct DepthEntry {
        Microsoft::WRL::ComPtr<ID3D12Resource> resource; // Retained for current eye; released in EndEye/Reset.
        D3D12_RESOURCE_DESC desc{};
        SubresourceSlice slice{};
        DXGI_FORMAT viewFormat = DXGI_FORMAT_UNKNOWN;
        uint32_t sceneDraws = 0;
        uint32_t colorBoundDraws = 0;
        uint32_t clearCount = 0;
        uint32_t reverseVotes = 0;
        uint32_t forwardVotes = 0;
        bool snapshottedBeforeClear = false;
    };

    struct MotionEntry {
        Microsoft::WRL::ComPtr<ID3D12Resource> resource; // Retained for current eye; released in EndEye/Reset.
        D3D12_RESOURCE_DESC desc{};
        SubresourceSlice slice{};
        DXGI_FORMAT viewFormat = DXGI_FORMAT_UNKNOWN;
        uint32_t draws = 0;
        uint32_t fullscreenDraws = 0;
        uint32_t singleRtvDraws = 0;
        uint32_t mrtDraws = 0;
        uintptr_t pairedDepthCookie = 0;
        bool dedicatedTwoChannel = false;
    };

    static bool IsDepthFormat(DXGI_FORMAT fmt) noexcept;
    static bool IsMotionFormat(DXGI_FORMAT fmt) noexcept;
    static bool IsDedicatedTwoChannelMotion(DXGI_FORMAT fmt) noexcept;
    static bool IsSquarePowerOfTwo(uint64_t w, uint32_t h) noexcept;
    static uintptr_t EntryCookie(const ID3D12Resource* res, const SubresourceSlice& slice) noexcept;

    void ClearEyeState() noexcept;
    bool MatchesEyeResolution(uint64_t w, uint32_t h) const noexcept;
    bool MatchesHalfEyeResolution(uint64_t w, uint32_t h) const noexcept;
    bool IsLikelyShadowMap(const D3D12_RESOURCE_DESC& desc, const SubresourceSlice& slice, uint32_t rtvCount) const noexcept;

    static constexpr int32_t kUnresolvedCandidate = -2;
    static constexpr int32_t kNoCandidate = -1;

    int32_t FindOrAddDepthIndex(const DescriptorBinding& binding) noexcept;
    int32_t FindOrAddMotionIndex(const RetainedBinding& binding) noexcept;

    struct TrackedState {
        D3D12_RESOURCE_STATES state = D3D12_RESOURCE_STATE_COMMON;
        bool splitPending = false;
    };

    struct SubresourceStateOverride {
        uint32_t subresource = 0;
        TrackedState tracked{};
    };

    struct ResourceStateEntry {
        static constexpr uint32_t kInlineSubresourceCapacity = 4;

        bool hasDefault = false;
        TrackedState defaultState{};
        uint32_t inlineCount = 0;
        std::array<SubresourceStateOverride, kInlineSubresourceCapacity> inlineSubresources{};
        std::vector<SubresourceStateOverride> overflowSubresources;

        void ClearSubresources() noexcept {
            inlineCount = 0;
            overflowSubresources.clear();
        }

        void MarkAllSplitPending() noexcept {
            for (uint32_t i = 0; i < inlineCount; ++i) {
                inlineSubresources[i].tracked.splitPending = true;
            }
            for (auto& sub : overflowSubresources) {
                sub.tracked.splitPending = true;
            }
        }

        void SetSubresource(uint32_t subresource, TrackedState next) noexcept {
            for (uint32_t i = 0; i < inlineCount; ++i) {
                if (inlineSubresources[i].subresource == subresource) {
                    inlineSubresources[i].tracked = next;
                    return;
                }
            }
            for (auto& sub : overflowSubresources) {
                if (sub.subresource == subresource) {
                    sub.tracked = next;
                    return;
                }
            }
            if (inlineCount < kInlineSubresourceCapacity) {
                inlineSubresources[inlineCount++] = SubresourceStateOverride{subresource, next};
                return;
            }
            try {
                overflowSubresources.push_back(SubresourceStateOverride{subresource, next});
            } catch (...) {
                hasDefault = false;
            }
        }

        const SubresourceStateOverride* FindSubresource(uint32_t subresource) const noexcept {
            for (uint32_t i = 0; i < inlineCount; ++i) {
                if (inlineSubresources[i].subresource == subresource) {
                    return &inlineSubresources[i];
                }
            }
            for (const auto& sub : overflowSubresources) {
                if (sub.subresource == subresource) {
                    return &sub;
                }
            }
            return nullptr;
        }
    };

    bool TryGetSubresourceState(
        ID3D12Resource* resource,
        uint32_t subresource,
        D3D12_RESOURCE_STATES& outState) const noexcept;

    bool EnsureSnapshotResource(
        const D3D12_RESOURCE_DESC& sourceDesc,
        const SubresourceSlice& slice,
        Microsoft::WRL::ComPtr<ID3D12Resource>& cache,
        D3D12_RESOURCE_DESC& cacheDesc) noexcept;
    bool RecordSnapshotCopy(
        ID3D12GraphicsCommandList* cmdList,
        ID3D12Resource* source,
        const D3D12_RESOURCE_DESC& sourceDesc,
        const SubresourceSlice& slice,
        Microsoft::WRL::ComPtr<ID3D12Resource>& cache,
        D3D12_RESOURCE_DESC& cacheDesc) noexcept;

    uint32_t ScoreDepth(const DepthEntry& e) const noexcept;
    uint32_t ScoreMotion(const MotionEntry& e, uintptr_t winningDepthCookie) const noexcept;

    Microsoft::WRL::ComPtr<ID3D12Device> device_;
    DepthMotionCaptureConfig config_{};
    UINT rtvIncrement_ = 0;

    std::unordered_map<SIZE_T, DescriptorBinding> rtvTable_;
    std::unordered_map<SIZE_T, DescriptorBinding> dsvTable_;
    struct InFlightResource {
        uint64_t fenceValue = 0;
        Microsoft::WRL::ComPtr<ID3D12Resource> resource;
    };

    std::unordered_map<ID3D12Resource*, ResourceStateEntry> resourceStates_;
    std::vector<ID3D12Resource*> deferredStateEvictions_;
    std::vector<Microsoft::WRL::ComPtr<ID3D12Resource>> eyeCopiedResources_;
    std::vector<InFlightResource> inFlightResources_;

    bool inEye_ = false;
    uint64_t frameNumber_ = 0;
    uint32_t eyeIndex_ = 0;

    std::array<DepthEntry, kMaxCandidates> depthEntries_{};
    size_t depthCount_ = 0;
    std::array<MotionEntry, kMaxCandidates> motionEntries_{};
    size_t motionCount_ = 0;

    std::array<RetainedBinding, kMaxBoundRtvs> boundMotionRtvs_{};
    std::array<int32_t, kMaxBoundRtvs> boundMotionEntryIndices_{};
    uint32_t boundMotionRtvCount_ = 0;
    uint32_t boundRtvCount_ = 0;
    int32_t boundDepthIndex_ = kNoCandidate;
    uintptr_t boundDepthCookie_ = 0;
    SIZE_T lastBoundDsvPtr_ = 0;

    Microsoft::WRL::ComPtr<ID3D12Resource> depthSnapshot_[2];
    D3D12_RESOURCE_DESC depthSnapshotDesc_[2]{};
    Microsoft::WRL::ComPtr<ID3D12Resource> motionSnapshot_[2];
    D3D12_RESOURCE_DESC motionSnapshotDesc_[2]{};

    bool earlyDepthSnapshotted_ = false;
    uintptr_t earlyDepthCookie_ = 0;
    uintptr_t prevWinningDepth_[2]{0, 0};
    uintptr_t prevWinningMotion_[2]{0, 0};
};

} // namespace ugevr::d3d12
