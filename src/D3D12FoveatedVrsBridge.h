#pragma once

#include "D3D12ShadingRateImageUploader.h"
#include <cstdint>
#include <wrl/client.h>

namespace ugevr::vrs {

// One concrete DIRECT list implementation per process. The render callback
// owns the ticket and retains the image through Unity's draw fence.
class D3D12VrsCommandHook final {
public:
    enum class Result { Ready, Unsupported, NoList5, InstallFailed };
    static Result Install(ID3D12Device* device, const VrsCommandSink* sink = nullptr) noexcept;
    static bool Arm(uintptr_t ticket, uint32_t width, uint32_t height, ID3D12Resource* image) noexcept;
    static bool Restore(uintptr_t ticket) noexcept;
    static bool Uninstall() noexcept;
};

struct EyeGazeNegotiationResult {
    bool extensionAdvertised = false;
    bool systemSupported = false;
    bool active = false;
};

struct D3D12FoveatedVrsBridgeStatus {
    FoveationPreset preset = FoveationPreset::Off;
    D3D12VrsCapabilities capabilities{};
    EyeGazeNegotiationResult eyeGaze{};
    bool active = false;
    bool eyePrepared[2]{false, false};
    bool eyeUsedEtfr[2]{false, false};
    float estimatedShadingCostRatio[2]{1.0f, 1.0f};
    size_t inFlightResources = 0;
};

// Parses UGEVR_D3D12_VRS_MODE (off|conservative|balanced|performance).
// Defaults to FoveationPreset::Off (fail-closed) when unset or unrecognized.
[[nodiscard]] FoveationPreset ParseVrsModeString(const wchar_t* text) noexcept;
[[nodiscard]] FoveationPreset ReadVrsModeFromEnvironment() noexcept;

// Checks whether an OpenXR runtime advertises XR_EXT_eye_gaze_interaction
// and supports eye gaze on the active XrSystemId. Never requests eye gaze when
// `preset == FoveationPreset::Off`.
[[nodiscard]] EyeGazeNegotiationResult NegotiateOpenXrEyeGaze(
    FoveationPreset preset,
    PFN_xrEnumerateInstanceExtensionProperties enumerateExtensions,
    PFN_xrGetSystemProperties getSystemProperties,
    XrInstance instance,
    XrSystemId systemId) noexcept;

// Opt-in live D3D12 Tier-2 VRS + OpenXR Eye-Gaze/FFR bridge (Issue #786).
// Fail-closed by default (UGEVR_D3D12_VRS_MODE unset or "off", or when device
// lacks Tier-2 VRS). Enforces 1x1 full-rate shading on all UI/overlay passes
// and tracks SRI GPU lifetime through both upload and draw completion fences.
class D3D12FoveatedVrsBridge final {
public:
    D3D12FoveatedVrsBridge(
        ID3D12Device* device,
        FoveationPreset preset = ReadVrsModeFromEnvironment(),
        const D3D12VrsCapabilities* capabilitiesOverride = nullptr) noexcept;
    ~D3D12FoveatedVrsBridge() = default;
    D3D12FoveatedVrsBridge(const D3D12FoveatedVrsBridge&) = delete;
    D3D12FoveatedVrsBridge& operator=(const D3D12FoveatedVrsBridge&) = delete;

    void SetPreset(FoveationPreset preset) noexcept;
    void SetEyeGazeNegotiation(const EyeGazeNegotiationResult& negotiation) noexcept;
    [[nodiscard]] bool IsActive() const noexcept;

    // Generates and uploads the eye's Shading Rate Image (ETFR when eye gaze is
    // active & valid, otherwise centered FFR).
    // Reuses the already-uploaded eye SRI with zero CPU tile work or GPU barriers
    // when render dimensions, preset, capabilities, and resolved foveation center
    // are unchanged from the previous prepared frame.
    // Returns false (no-op) when disabled, unsupported, or fenceValue == 0.
    [[nodiscard]] bool PrepareEye(
        ID3D12GraphicsCommandList* cmdList,
        uint32_t eyeIndex,
        uint32_t renderWidth,
        uint32_t renderHeight,
        const XrFovf& eyeFov,
        const GazeSample& gaze,
        uint64_t uploadCompletionFenceValue) noexcept;

    // Binds the prepared eye SRI for SceneOpaque passes (retaining it through
    // drawCompletionFenceValue) and ALWAYS forces 1x1 (null SRI) on UI/overlay,
    // post-process, motion-vector, and shadow passes.
    // Returns false without issuing any VRS commands when disabled or unsupported.
    [[nodiscard]] bool ApplyForPass(
        ID3D12GraphicsCommandList5* cmdList5,
        uint32_t eyeIndex,
        ugevr::depth::CapturePassKind passKind,
        uint64_t drawCompletionFenceValue,
        const VrsCommandSink* sinkOverride = nullptr) noexcept;

    // Invalidates the eye's cached SRI and uploader texture state when a recorded
    // upload command list is reset or discarded without submission, ensuring the
    // next PrepareEye() allocates a fresh COPY_DEST texture with valid barriers.
    void DiscardPendingEyeUpload(uint32_t eyeIndex) noexcept;

    // Returns the last uploaded SRI texture for diagnostics/testing.
    [[nodiscard]] ID3D12Resource* PreparedSri(uint32_t eyeIndex) const noexcept;

    size_t RetireCompleted(uint64_t completedFenceValue) noexcept;
    void Reset() noexcept;
    [[nodiscard]] size_t InFlightResourceCount() const noexcept { return uploader_.InFlightResourceCount(); }
    [[nodiscard]] D3D12FoveatedVrsBridgeStatus Status() const noexcept;

private:
    struct PreparedEyeKey {
        bool valid = false;
        uint32_t renderWidth = 0;
        uint32_t renderHeight = 0;
        uint32_t tileSize = 0;
        FoveationPreset preset = FoveationPreset::Off;
        bool allow4x4Outer = false;
        EyeFoveationCenter center{};

        bool Matches(const PreparedEyeKey& other, float threshold) const noexcept {
            return valid && other.valid &&
                   renderWidth == other.renderWidth &&
                   renderHeight == other.renderHeight &&
                   tileSize == other.tileSize &&
                   preset == other.preset &&
                   allow4x4Outer == other.allow4x4Outer &&
                   ReuseCenter(center, other.center, threshold);
        }
    };

    void InvalidateEye(uint32_t eye) noexcept;

    FoveationPreset preset_ = FoveationPreset::Off;
    D3D12ShadingRateImageUploader uploader_;
    EyeGazeNegotiationResult eyeGaze_{};

    Microsoft::WRL::ComPtr<ID3D12Resource> eyeSri_[2];
    PreparedEyeKey eyeKey_[2]{};
    uint64_t eyeUploadFence_[2]{0, 0};
    uint64_t lastCompletedFence_ = 0;
    bool eyeUsedEtfr_[2]{false, false};
    float estimatedCost_[2]{1.0f, 1.0f};
    ShadingRateImagePlan scratchPlan_{};
};

// Render-thread event state. The host owns one instance per Unity device
// and frame fence. A ticket identifies one immutable eye across multiple draws.
class D3D12VrsScene final {
public:
    explicit D3D12VrsScene(ID3D12Device* device, const D3D12VrsCapabilities* caps = nullptr) noexcept
        : bridge_(device, FoveationPreset::Off, caps) {}

    bool Begin(ID3D12GraphicsCommandList5* list, uintptr_t ticket, uint32_t eye,
               uint32_t width, uint32_t height, FoveationPreset preset, const XrFovf& fov,
               uint64_t completed, uint64_t next, const VrsCommandSink* sink = nullptr,
               const GazeSample& gaze = {}, bool eyeGazeActive = false) noexcept;
    bool Restore(ID3D12GraphicsCommandList5* list, uintptr_t ticket,
                 const VrsCommandSink* sink = nullptr) noexcept;
    bool Drained(uint64_t completed) noexcept;
    uintptr_t BoundTicket() const noexcept { return bound_; }
    bool EyeUsedEtfr(uint32_t eye) const noexcept { return bridge_.Status().eyeUsedEtfr[eye & 1u]; }
    [[nodiscard]] D3D12FoveatedVrsBridgeStatus Status() const noexcept { return bridge_.Status(); }

private:
    D3D12FoveatedVrsBridge bridge_;
    uintptr_t prepared_[2]{};
    uintptr_t bound_{};
    uint64_t lastFence_{};
};

} // namespace ugevr::vrs
