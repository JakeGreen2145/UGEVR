#pragma once

#include "D3D12ShadingRateImageUploader.h"
#include <cstdint>
#include <wrl/client.h>

namespace ugevr::vrs {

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
    // active & valid, otherwise asymmetric optical-axis FFR).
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

    // Returns the last uploaded SRI texture for diagnostics/testing.
    [[nodiscard]] ID3D12Resource* PreparedSri(uint32_t eyeIndex) const noexcept;

    size_t RetireCompleted(uint64_t completedFenceValue) noexcept;
    void Reset() noexcept;
    [[nodiscard]] D3D12FoveatedVrsBridgeStatus Status() const noexcept;

private:
    FoveationPreset preset_ = FoveationPreset::Off;
    D3D12ShadingRateImageUploader uploader_;
    EyeGazeNegotiationResult eyeGaze_{};

    Microsoft::WRL::ComPtr<ID3D12Resource> eyeSri_[2];
    bool eyeUsedEtfr_[2]{false, false};
    float estimatedCost_[2]{1.0f, 1.0f};
};

} // namespace ugevr::vrs
