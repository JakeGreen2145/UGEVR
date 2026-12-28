#pragma once

#include "D3D12DepthMotionCapture.h"
#include "NativeDepthMotionContract.h"
#include "OpenXRD3D12Frame.h"
#include <array>
#include <cstdint>
#include <d3d12.h>
#include <vector>
#include <wrl/client.h>

namespace ugevr::d3d12 {

struct DepthMotionSubmitConfig {
    // Opt-in only; OFF by default so default behavior is 100% unchanged and color-only.
    bool enabled = false;
    bool enableSpaceWarp = false;
    DepthMotionCaptureConfig capture{};
};

// Reads UGEVR_D3D12_DEPTH_CAPTURE_SUBMIT ("1" enables; unset/anything else is false).
[[nodiscard]] bool ResolveDepthMotionSubmitEnabledFromEnv() noexcept;

struct OpenXrSwapchainBinding {
    XrSession ownerSession = XR_NULL_HANDLE;
    XrSwapchain swapchain = XR_NULL_HANDLE;
    PFN_xrAcquireSwapchainImage acquire = nullptr;
    PFN_xrWaitSwapchainImage waitImage = nullptr;
    PFN_xrReleaseSwapchainImage release = nullptr;
    const XrSwapchainImageD3D12KHR* images = nullptr;
    uint32_t imageCount = 0;
    // OpenXR D3D12 swapchain image state on acquire/release
    // (DEPTH_WRITE for depth swapchains, RENDER_TARGET for motion swapchains).
    D3D12_RESOURCE_STATES swapchainState = D3D12_RESOURCE_STATE_DEPTH_WRITE;
};

struct DepthMotionSubmitDiagnostics {
    bool enabled = false;
    bool preparedForCurrentFrame = false;
    bool depthReady = false;
    bool spaceWarpReady = false;
    uint64_t framesPrepared = 0;
    uint64_t depthSubmissions = 0;
    uint64_t spaceWarpSubmissions = 0;
    uint64_t failClosedCount = 0;
    size_t inFlightCopyResources = 0;
};

// Opt-in, fail-closed native bridge connecting per-eye D3D12DepthMotionCapture
// snapshots to OpenXR D3D12Frame::FillProjectionExtensions (XR_KHR_composition_layer_depth
// and optional verified XR_FB_space_warp).
class D3D12DepthMotionSubmitBridge final {
public:
    static constexpr size_t kAllocatorRingSize = 3;

    D3D12DepthMotionSubmitBridge(
        ID3D12Device* device,
        const DepthMotionSubmitConfig& config = {}) noexcept;
    // Safe destructor: if GPU completion of copied/quarantined resources has NOT
    // been proven via RetireCompleted() or DrainForShutdown(), unproven GPU
    // objects are detached rather than released while the GPU may still access them.
    ~D3D12DepthMotionSubmitBridge();
    D3D12DepthMotionSubmitBridge(const D3D12DepthMotionSubmitBridge&) = delete;
    D3D12DepthMotionSubmitBridge& operator=(const D3D12DepthMotionSubmitBridge&) = delete;

    [[nodiscard]] bool Enabled() const noexcept { return config_.enabled; }
    [[nodiscard]] bool Ready() const noexcept { return initialized_; }

    // Access per-eye D3D12DepthMotionCapture instance (eyeIndex 0 = Left, 1 = Right)
    // for command-list / descriptor-table hook forwarding.
    [[nodiscard]] D3D12DepthMotionCapture* EyeCapture(uint32_t eyeIndex) noexcept {
        return eyeIndex < 2 ? &captures_[eyeIndex] : nullptr;
    }

    // Records final per-eye depth/motion snapshot copy via D3D12DepthMotionCapture::EndEye
    // and validates clip planes. Passing captureFenceValue == 0 or invalid clip planes
    // fails closed and clears that eye's slot.
    [[nodiscard]] bool FinishEyeCapture(
        uint32_t eyeIndex,
        uint64_t frameNumber,
        ID3D12GraphicsCommandList* cmdList,
        uint64_t captureFenceValue,
        float nearZ,
        float farZ) noexcept;

    // Private, single-slice snapshots already produced on the session queue.
    // Depth remains in COPY_DEST, motion in RENDER_TARGET. The producer owns
    // encoding/history verification and gives up reuse through fence retirement.
    [[nodiscard]] bool SetEyeSnapshots(uint32_t eyeIndex, uint64_t frameNumber,
        ID3D12Resource* depth, ID3D12Resource* motion, float nearZ, float farZ,
        bool reversed, uint32_t sceneDraws, uint32_t width, uint32_t height) noexcept;

    // Supplies an explicitly verified SpaceWarp RGBA16F motion resource for one eye.
    // Raw 2-channel ScreenUvDelta or unverified descriptors are strictly rejected.
    [[nodiscard]] bool SetVerifiedSpaceWarpMotion(
        uint32_t eyeIndex,
        uint64_t frameNumber,
        ID3D12Resource* resource,
        D3D12_RESOURCE_STATES resourceState,
        const ugevr::depth::MotionVectorCaptureDescriptor& descriptor) noexcept;

    // Acquires OpenXR depth (and optional verified SpaceWarp) swapchain images,
    // GPU-copies both eyes on `sessionQueue`, signals the internal copy fence,
    // retains copied resources through fence completion, releases the swapchain
    // images, and stages `D3D12ProjectionExtensions` for `FillProjectionExtensions()`.
    // Release only after a successful wait. An unbalanced acquisition or
    // session loss prevents further submissions on that session.
    [[nodiscard]] bool PrepareFrameForSubmit(
        const openxr::Frame& frame,
        XrSession activeSession,
        ID3D12CommandQueue* sessionQueue,
        const OpenXrSwapchainBinding& depthBinding,
        const OpenXrSwapchainBinding* motionBinding = nullptr,
        const ugevr::depth::SpaceWarpPoseDelta* appSpaceDelta = nullptr,
        ID3D12Fence* producerFence = nullptr,
        uint64_t producerFenceValue = 0) noexcept;

    // D3D12StereoSource::FillProjectionExtensions delegation target.
    // Returns true ONLY when `frame` matches the staged, verified, released handoff.
    [[nodiscard]] bool FillProjectionExtensions(
        const openxr::Frame& frame,
        openxr::D3D12ProjectionExtensions& out) const noexcept;

    // Retires completed producer capture resources and internal copy-queue resources.
    size_t RetireCompleted(uint64_t producerCompletedFenceValue) noexcept;

    // Proves queue completion (including after a prior Signal() failure) by
    // signaling a fresh drain fence on the submitting `queue` and waiting up to
    // `timeoutMs`. Refuses any unrelated queue (checked by canonical IUnknown
    // identity). Returns true ONLY when the submitting queue drain is proven
    // complete and all quarantined allocators and resources are safely released.
    [[nodiscard]] bool DrainForShutdown(
        ID3D12CommandQueue* queue,
        uint32_t timeoutMs = 5000) noexcept;

    [[nodiscard]] bool HasPendingOrQuarantinedWork() const noexcept;

    void Reset() noexcept;
    [[nodiscard]] DepthMotionSubmitDiagnostics Diagnostics() const noexcept;

private:
    struct EyeCaptureSlot {
        uint64_t frameNumber = 0;
        CapturedD3D12Snapshot snapshot{};
        float nearZ = 0.0f;
        float farZ = 0.0f;
        bool depthValid = false;

        uint64_t motionFrameNumber = 0;
        Microsoft::WRL::ComPtr<ID3D12Resource> verifiedMotionResource;
        D3D12_RESOURCE_STATES verifiedMotionState = D3D12_RESOURCE_STATE_COMMON;
        ugevr::depth::MotionVectorCaptureDescriptor verifiedMotionDesc{};
        bool verifiedMotionValid = false;
    };

    struct AllocatorSlot {
        Microsoft::WRL::ComPtr<ID3D12CommandAllocator> allocator;
        uint64_t fenceValue = 0;
    };

    struct InFlightResource {
        uint64_t fenceValue = 0;
        Microsoft::WRL::ComPtr<ID3D12Resource> resource;
    };

    struct StereoCopySpec {
        ID3D12Resource* leftSrc = nullptr;
        D3D12_RESOURCE_STATES leftSrcState = D3D12_RESOURCE_STATE_COMMON;
        D3D12_RESOURCE_DESC leftDesc{};
        ID3D12Resource* rightSrc = nullptr;
        D3D12_RESOURCE_STATES rightSrcState = D3D12_RESOURCE_STATE_COMMON;
        D3D12_RESOURCE_DESC rightDesc{};
        ID3D12Resource* dstSwapchainTex = nullptr;
        D3D12_RESOURCE_STATES dstSwapchainState = D3D12_RESOURCE_STATE_COMMON;
        D3D12_RESOURCE_DESC dstDesc{};
        uint32_t width = 0;
        uint32_t height = 0;
    };

    bool EnsureCopyPipeline() noexcept;
    AllocatorSlot* AcquireFreeAllocator() noexcept;
    static bool ValidateStereoCopySpec(const StereoCopySpec& spec) noexcept;
    bool CopyStereoPairsToSwapchains(
        ID3D12CommandQueue* queue,
        const StereoCopySpec* specs,
        size_t specCount,
        ID3D12Fence* producerFence,
        uint64_t producerFenceValue) noexcept;
    void RetireInternalCompleted() noexcept;
    void ClearPrepared() noexcept;

    Microsoft::WRL::ComPtr<ID3D12Device> device_;
    DepthMotionSubmitConfig config_{};
    std::array<D3D12DepthMotionCapture, 2> captures_;
    std::array<EyeCaptureSlot, 2> slots_{};

    bool initialized_ = false;
    std::array<AllocatorSlot, kAllocatorRingSize> allocators_{};
    Microsoft::WRL::ComPtr<ID3D12GraphicsCommandList> cmdList_;
    Microsoft::WRL::ComPtr<ID3D12Fence> copyFence_;
    Microsoft::WRL::ComPtr<IUnknown> submitQueueIdentity_;
    uint64_t copyFenceValue_ = 0;
    bool hasQuarantinedGpuWork_ = false;
    std::vector<InFlightResource> inFlight_;

    bool preparedValid_ = false;
    XrSession blockedSession_ = XR_NULL_HANDLE;
    openxr::Frame preparedFrame_{};
    openxr::D3D12ProjectionExtensions preparedExt_{};

    uint64_t framesPrepared_ = 0;
    uint64_t depthSubmissions_ = 0;
    uint64_t spaceWarpSubmissions_ = 0;
    uint64_t failClosedCount_ = 0;
};

} // namespace ugevr::d3d12
