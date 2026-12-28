#pragma once

#include "HiddenAreaMesh.h"
#include "D3D12FoveatedVrsAbi.h"
#include "Il2CppDepthTextureDiscovery.h"
#include "Il2CppEyeTexturePool.h"
#include "Il2CppIcallBridge.h"
#include "Il2CppRenderTextureBridge.h"
#include "Il2CppRuntimeApi.h"
#include "Il2CppStereoCoordinator.h"
#include "Il2CppStereoRuntimeAbi.h"
#include <d3d11.h>
#include <wrl/client.h>

#include <atomic>
#include <cstddef>
#include <cstdint>
#include <iterator>
#include <memory>

namespace ugevr::il2cpp {

enum class Il2CppStereoHostStatus : int32_t {
    Ok = 0,
    NotInitialized = 1,
    ShuttingDown = 2,
    InvalidArgument = 3,
    InvalidValue = 4,
    MissingCapabilities = 5,
    PoolError = 6,
    QuarantineFull = 7,
    LeaseCapacityReached = 8,
    InFlightLeaseActive = 9,
    NoPrimaryCamera = 10,
    DestroyedObject = 11,
    ReadFault = 12,
    RenderFailed = 13,
    RollbackFailed = 14,
};

struct Il2CppStereoHostFrameDesc {
    Il2CppEyeTextureDesc eyeTextureDesc{};
    Il2CppMat4 leftWorldToCameraMatrix{};
    Il2CppMat4 leftProjectionMatrix{};
    Il2CppMat4 rightWorldToCameraMatrix{};
    Il2CppMat4 rightProjectionMatrix{};
    Il2CppMatrixRestoreMode viewMatrixRestoreMode = Il2CppMatrixRestoreMode::Unspecified;
    Il2CppMatrixRestoreMode projectionMatrixRestoreMode = Il2CppMatrixRestoreMode::Unspecified;
    Il2CppObject* overrideCamera = nullptr;
    bool lookupRigRoot = false;
    const char* rigRootName = nullptr;
    bool rigRootCaseInsensitive = true;
    uint32_t maxRigRootAscent = 16u;
    bool forceRediscover = false;
};

struct Il2CppStereoSubmission {
    Il2CppStereoHostStatus status = Il2CppStereoHostStatus::NotInitialized;
    Il2CppEyeTexturePoolStatus poolStatus = Il2CppEyeTexturePoolStatus::Ok;
    uint64_t leaseToken = 0ull;
    uint32_t textureGeneration = 0u;
    bool hasValidLease = false;
    bool leaseRetained = false;
    bool reallocatedTextures = false;
    void* leftNativeTexturePtr = nullptr;
    void* rightNativeTexturePtr = nullptr;
    void* leftNativeDepthBufferPtr = nullptr;
    void* rightNativeDepthBufferPtr = nullptr;
    void* leftMotionTexturePtr = nullptr;
    void* rightMotionTexturePtr = nullptr;
    bool spaceWarpEnabled = false;
    bool spaceWarpActive = false;
    bool reversedZ = false;
    int32_t width = 0;
    int32_t height = 0;
    int32_t graphicsFormat = 0;
    int32_t antiAliasing = 1;
    bool srgb = false;
    Il2CppStereoFrameReport coordinatorReport{};

    bool HasWarpInputs() const noexcept {
        void* surfaces[]{leftNativeTexturePtr, rightNativeTexturePtr, leftNativeDepthBufferPtr,
            rightNativeDepthBufferPtr, leftMotionTexturePtr, rightMotionTexturePtr};
        for (size_t i = 0; i < std::size(surfaces); ++i) {
            if (!surfaces[i]) return false;
            for (size_t j = 0; j < i; ++j) if (surfaces[j] == surfaces[i]) return false;
        }
        return antiAliasing == 1 && coordinatorReport.nearClip > 0 &&
            coordinatorReport.farClip > coordinatorReport.nearClip && std::isfinite(coordinatorReport.farClip);
    }
};

// Snapshot each eye separately while it is current. A recycled global
// texture cannot stand in for two independently retained motion surfaces.
inline void SetMotionSnapshots(UgevrIl2CppPerformanceExtensionC& options,
    const Il2CppGlobalDepthMotionSnapshot& left, const Il2CppGlobalDepthMotionSnapshot& right) noexcept {
    const auto& l = left.motionVectorsTexture;
    const auto& r = right.motionVectorsTexture;
    options.leftMotionTexturePtr = options.rightMotionTexturePtr = nullptr;
    options.motionWidth = options.motionHeight = 0;
    if (!l.available || !r.available || l.width <= 0 || l.height <= 0 ||
        l.width != r.width || l.height != r.height) return;
    options.leftMotionTexturePtr = l.nativeGpuTexturePtr;
    options.rightMotionTexturePtr = r.nativeGpuTexturePtr;
    options.motionWidth = l.width;
    options.motionHeight = l.height;
}

struct Il2CppStereoRuntimeHostDiagnostics {
    bool initialized = false;
    bool shuttingDown = false;
    bool hasRenderTextureBridge = false;
    bool hasEyeTexturePool = false;
    bool hasStereoCoordinator = false;
    Il2CppRenderTextureAbiMode renderTextureAbi = Il2CppRenderTextureAbiMode::Unknown;
    uint32_t activeLeaseCount = 0u;
    uint32_t quarantinedPairCount = 0u;
    uint64_t framesAttempted = 0ull;
    uint64_t framesSucceeded = 0ull;
    uint64_t framesFailed = 0ull;
    uint64_t autoReleasedFailedLeases = 0ull;
    uint64_t retainedPartialFailureLeases = 0ull;
    uint64_t rejectedWhilePairLeased = 0ull;
    uint64_t retiredLeases = 0ull;
    uint64_t rejectedWhileShuttingDown = 0ull;
    float currentScale = 1.0f;
    uint64_t stepDowns = 0, stepUps = 0;
    bool casActive = false, casBypassed = false;
    bool spaceWarpActive = false, d3d12VrsTier2 = false;
    int32_t d3d12VrsStatus = UGEVR_VRS_NOT_ACTIVE;
};

// Cohesive native stereo session host for stripped IL2CPP Unity builds.
// Composes Il2CppRuntimeApi, Il2CppRenderTextureBridge, Il2CppEyeTexturePool,
// and Il2CppStereoCoordinator into a single zero-allocation frame-to-retire
// lifecycle with explicit GPU lease custody and quiescing shutdown protection.
//
// Lease & Shutdown Contract:
//   - Every successful `RenderStereoFrame()` returns raw Left/Right GPU texture
//     pointers paired with a unique non-zero `leaseToken` (`hasValidLease = true`,
//     `leaseRetained = true`). Callers MUST invoke `RetireFrameLease(leaseToken)`
//     once downstream GPU submission finishes using those textures.
//   - Same-size `RenderStereoFrame()` calls are refused with `InFlightLeaseActive`
//     whenever the current eye pair still has an outstanding lease so a subsequent
//     frame can never overwrite textures that a downstream GPU consumer is still reading.
//     (Resizing to a different `eyeTextureDesc` quarantines the old leased pair and
//     allocates a distinct non-leased pair.)
//   - On coordinator failure BEFORE either eye attempts `Camera::Render()`
//     (`!leftEye.renderAttempted && !rightEye.renderAttempted`), the host automatically
//     releases the acquired lease (`leaseToken = 0`, `leaseRetained = false`).
//     If EITHER eye attempted `Camera::Render()` (even if that first `Camera::Render()`
//     failed after queuing GPU work), the host RETAINS the lease (`leaseRetained = true`,
//     non-zero `leaseToken`) so the caller MUST invoke `RetireFrameLease(leaseToken)`
//     after GPU work completes.
//   - `Shutdown()` immediately quiesces new `RenderStereoFrame()` calls
//     (returning `ShuttingDown`), releases any unleased active eye pair, and
//     returns `InFlightLeaseActive` while any GPU lease remains unretired.
class Il2CppStereoRuntimeHost final {
public:
    Il2CppStereoRuntimeHost() = default;
    ~Il2CppStereoRuntimeHost() noexcept;
    Il2CppStereoRuntimeHost(const Il2CppStereoRuntimeHost&) = delete;
    Il2CppStereoRuntimeHost& operator=(const Il2CppStereoRuntimeHost&) = delete;

    Il2CppStereoHostStatus Initialize(
        Il2CppRuntimeApi& runtimeApi,
        ugevr::Il2CppIcallBridge& icallBridge,
        size_t cameraArrayDataOffset = Il2CppCameraDiscovery::kDefaultArrayDataOffset) noexcept;

    // Acquires/reuses leased L/R eye RenderTextures, executes transactional stereo
    // rendering via Il2CppStereoCoordinator, and outputs GPU texture pointers +
    // unique `leaseToken` for downstream submission. Automatically releases the
    // lease if rendering fails. Zero steady-state heap allocations.
    Il2CppStereoHostStatus RenderStereoFrame(
        const Il2CppStereoHostFrameDesc& frameDesc,
        Il2CppStereoSubmission* outSubmission,
        const UgevrIl2CppPerformanceOptionsC* performance = nullptr) noexcept;

    // Retires a previously returned `leaseToken` after downstream GPU work completes.
    // Valid both while active and during quiesced shutdown.
    Il2CppStereoHostStatus RetireFrameLease(uint64_t leaseToken) noexcept;

    // Quiesces new frames, releases any unleased active eye pair, and tears down
    // all subcomponents once no GPU leases remain outstanding. Returns
    // `InFlightLeaseActive` if leases are still active (never prematurely releases
    // leased GPU textures).
    Il2CppStereoHostStatus Shutdown() noexcept;

    bool IsInitialized() const noexcept { return initialized_; }
    bool IsShuttingDown() const noexcept { return shuttingDown_; }
    bool HasOutstandingLeases() const noexcept { return eyePool_.HasOutstandingLeases(); }
    const Il2CppStereoRuntimeHostDiagnostics& Diagnostics() const noexcept { return diagnostics_; }
    const Il2CppRenderTextureBridge& RenderTextureBridge() const noexcept { return rtBridge_; }
    const Il2CppEyeTexturePool& EyeTexturePool() const noexcept { return eyePool_; }
    const Il2CppStereoCoordinator& StereoCoordinator() const noexcept { return coordinator_; }

    static const char* StatusName(Il2CppStereoHostStatus status) noexcept;

private:
    static Il2CppStereoHostStatus MapPoolStatus(Il2CppEyeTexturePoolStatus st) noexcept;
    static Il2CppStereoHostStatus MapCoordinatorStatus(Il2CppStereoCoordinatorStatus st) noexcept;
    void RefreshPoolDiagnostics() noexcept;
    void StopVrs() noexcept;
    bool StopVrs12() noexcept;
    void PrepareVrs12(const UgevrIl2CppPerformanceExtensionC& options, uint32_t preset) noexcept;
    uintptr_t QueueVrs12(uint32_t eye, const Il2CppEyeTextureDesc& desc, const Il2CppMat4& projection) noexcept;
    bool Upscale(const Il2CppEyeTextureDesc& native, Il2CppStereoSubmission& submission, float sharpness) noexcept;
    void ResetUpscaler() noexcept;
    void PrepareEyeEvents(const UgevrIl2CppPerformanceOptionsC& options, const Il2CppEyeTextureTarget& target,
        uint32_t generation, const Il2CppMat4& projection, uint32_t eye, UgevrIl2CppEyeEventsC& events) noexcept;

    // Member declaration order preserves destructor dependency safety:
    // coordinator_ -> eyePool_ -> rtBridge_ (rtBridge_ outlives eyePool_).
    Il2CppRenderTextureBridge rtBridge_{};
    Il2CppEyeTexturePool eyePool_{};
    Il2CppStereoCoordinator coordinator_{};
    Microsoft::WRL::ComPtr<ID3D11Device> vrsDevice_;
    uint32_t vrsOwner_ = 0;
    void* vrsCallback_ = nullptr;
    void* probedResource_[2]{};
    uint32_t probedGeneration_[2]{};
    uint64_t probeToken_[2]{};
    std::shared_ptr<std::atomic<uint64_t>> d3d11ThreadSafety_[2]; // packed (token << 2) | safety (0=Unknown,1=ST,2=MT)
    HiddenAreaMesh hiddenArea_[2];

    struct Adaptive {
        int scale = 20, pressure = 0, recovery = 0;
        int warpPressure = 0, warpRecovery = 0;
        bool dynamic = false, autoEngaged = false;
        float Update(const UgevrIl2CppPerformanceExtensionC&, float requested) noexcept;
    } adaptive_;
    struct SubmissionTargets {
        Microsoft::WRL::ComPtr<ID3D11Texture2D> eyes[2];
        uint64_t lease = 0;
    } targets_[Il2CppEyeTexturePool::kMaxQuarantinedPairs + 1];
    SubmissionTargets* currentTargets_ = nullptr;
    Microsoft::WRL::ComPtr<ID3D11Device> casDevice_;
    void* vrs12Device_ = nullptr;
    UgevrVrsUnityBinding vrs12Binding_{};
    UgevrVrsEvent vrs12Callback_ = nullptr;
    uint32_t vrs12Preset_ = 0;
    bool vrs12Stopping_ = false;

    bool initialized_ = false;
    bool shuttingDown_ = false;
    Il2CppStereoRuntimeHostDiagnostics diagnostics_{};
};

} // namespace ugevr::il2cpp
