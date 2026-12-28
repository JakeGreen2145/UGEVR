#include "D3D12FoveatedVrsBridge.h"
#include <cmath>
#include <cstring>
#include <cwchar>
#include <vector>
#include <windows.h>

namespace ugevr::vrs {

namespace {

constexpr float kMaxBridgeFovAngle = 1.55f;

bool IsValidBridgeFov(const XrFovf& fov) noexcept {
    if (!std::isfinite(fov.angleLeft) || !std::isfinite(fov.angleRight) ||
        !std::isfinite(fov.angleUp) || !std::isfinite(fov.angleDown)) {
        return false;
    }
    if (std::fabs(fov.angleLeft) >= kMaxBridgeFovAngle || std::fabs(fov.angleRight) >= kMaxBridgeFovAngle ||
        std::fabs(fov.angleUp) >= kMaxBridgeFovAngle || std::fabs(fov.angleDown) >= kMaxBridgeFovAngle) {
        return false;
    }
    return fov.angleRight > fov.angleLeft && fov.angleUp > fov.angleDown;
}

bool EqualsIgnoreCaseAscii(const wchar_t* a, const wchar_t* b) noexcept {
    if (!a || !b) return false;
    return _wcsicmp(a, b) == 0;
}

} // namespace

FoveationPreset ParseVrsModeString(const wchar_t* text) noexcept {
    if (!text || !text[0]) return FoveationPreset::Off;
    if (EqualsIgnoreCaseAscii(text, L"conservative")) return FoveationPreset::Conservative;
    if (EqualsIgnoreCaseAscii(text, L"balanced")) return FoveationPreset::Balanced;
    if (EqualsIgnoreCaseAscii(text, L"performance")) return FoveationPreset::Performance;
    return FoveationPreset::Off;
}

FoveationPreset ReadVrsModeFromEnvironment() noexcept {
    wchar_t value[32]{};
    const DWORD len = GetEnvironmentVariableW(
        L"UGEVR_D3D12_VRS_MODE", value, static_cast<DWORD>(std::size(value)));
    if (len == 0 || len >= std::size(value)) return FoveationPreset::Off;
    return ParseVrsModeString(value);
}

EyeGazeNegotiationResult NegotiateOpenXrEyeGaze(
    FoveationPreset preset,
    PFN_xrEnumerateInstanceExtensionProperties enumerateExtensions,
    PFN_xrGetSystemProperties getSystemProperties,
    XrInstance instance,
    XrSystemId systemId) noexcept {
    EyeGazeNegotiationResult result{};
    if (preset == FoveationPreset::Off || !enumerateExtensions) return result;

    uint32_t count = 0;
    if (enumerateExtensions(nullptr, 0, &count, nullptr) != XR_SUCCESS || count == 0 || count > 65536) {
        return result;
    }

    std::vector<XrExtensionProperties> props;
    try {
        props.assign(count, XrExtensionProperties{XR_TYPE_EXTENSION_PROPERTIES});
    } catch (...) {
        return result;
    }

    uint32_t written = 0;
    if (enumerateExtensions(nullptr, count, &written, props.data()) != XR_SUCCESS || written > count) {
        return result;
    }
    for (uint32_t i = 0; i < written; ++i) {
        if (std::strncmp(props[i].extensionName, XR_EXT_EYE_GAZE_INTERACTION_EXTENSION_NAME,
                         XR_MAX_EXTENSION_NAME_SIZE) == 0) {
            result.extensionAdvertised = true;
            break;
        }
    }
    if (!result.extensionAdvertised) return result;

    if (!getSystemProperties || instance == XR_NULL_HANDLE || systemId == XR_NULL_SYSTEM_ID) {
        return result;
    }

    XrSystemEyeGazeInteractionPropertiesEXT gazeProps{XR_TYPE_SYSTEM_EYE_GAZE_INTERACTION_PROPERTIES_EXT};
    XrSystemProperties sysProps{XR_TYPE_SYSTEM_PROPERTIES};
    sysProps.next = &gazeProps;
    if (getSystemProperties(instance, systemId, &sysProps) == XR_SUCCESS &&
        gazeProps.supportsEyeGazeInteraction == XR_TRUE) {
        result.systemSupported = true;
        result.active = true;
    }
    return result;
}

D3D12FoveatedVrsBridge::D3D12FoveatedVrsBridge(
    ID3D12Device* device,
    FoveationPreset preset,
    const D3D12VrsCapabilities* capabilitiesOverride) noexcept
    : preset_(preset),
      uploader_(device, capabilitiesOverride) {}

void D3D12FoveatedVrsBridge::InvalidateEye(uint32_t eye) noexcept {
    if (eyeUploadFence_[eye] != 0 && lastCompletedFence_ < eyeUploadFence_[eye]) {
        uploader_.InvalidateEye(eye);
    }
    eyeSri_[eye].Reset();
    eyeKey_[eye] = {};
    eyeUploadFence_[eye] = 0;
    eyeUsedEtfr_[eye] = false;
    estimatedCost_[eye] = 1.0f;
}

void D3D12FoveatedVrsBridge::SetPreset(FoveationPreset preset) noexcept {
    preset_ = preset;
    if (preset_ == FoveationPreset::Off) {
        InvalidateEye(0);
        InvalidateEye(1);
    }
}

void D3D12FoveatedVrsBridge::SetEyeGazeNegotiation(const EyeGazeNegotiationResult& negotiation) noexcept {
    eyeGaze_ = negotiation;
}

bool D3D12FoveatedVrsBridge::IsActive() const noexcept {
    const auto& caps = uploader_.Capabilities();
    return preset_ != FoveationPreset::Off && caps.tier2Supported && caps.tileSize >= 4;
}

bool D3D12FoveatedVrsBridge::PrepareEye(
    ID3D12GraphicsCommandList* cmdList,
    uint32_t eyeIndex,
    uint32_t renderWidth,
    uint32_t renderHeight,
    const XrFovf& eyeFov,
    const GazeSample& gaze,
    uint64_t uploadCompletionFenceValue) noexcept {
    const uint32_t eye = eyeIndex & 1u;

    if (!IsActive() || !cmdList || uploadCompletionFenceValue == 0 ||
        renderWidth == 0 || renderHeight == 0 ||
        renderWidth > kMaxRenderTargetDimension || renderHeight > kMaxRenderTargetDimension ||
        !IsValidBridgeFov(eyeFov)) {
        InvalidateEye(eye);
        return false;
    }

    const auto& caps = uploader_.Capabilities();
    const FoveationMode mode = eyeGaze_.active
        ? FoveationMode::EyeTrackedWithFfrFallback
        : FoveationMode::FixedFoveated;
    const EyeFoveationCenter center = ResolveEyeFoveationCenter(gaze, eyeFov, mode);

    PreparedEyeKey nextKey{};
    nextKey.valid = true;
    nextKey.renderWidth = renderWidth;
    nextKey.renderHeight = renderHeight;
    nextKey.tileSize = caps.tileSize;
    nextKey.preset = preset_;
    nextKey.allow4x4Outer = caps.additionalShadingRatesSupported;
    nextKey.center = center;

    // Steady-state fast path: only reuse a previously uploaded eye SRI once its
    // upload fence has actually completed (RetireCompleted >= eyeUploadFence_[eye]),
    // so a discarded/unsubmitted command list can never poison subsequent PrepareEye calls.
    if (eyeSri_[eye] &&
        eyeUploadFence_[eye] != 0 &&
        lastCompletedFence_ >= eyeUploadFence_[eye] &&
        eyeKey_[eye].Matches(nextKey, gaze.dirtyThreshold)) {
        eyeUsedEtfr_[eye] = center.usedEyeTracking;
        return true;
    }

    // Invalidate before attempting a new upload so any failure never leaves a stale SRI bound
    // and any unretired prior upload drops the uploader's cached texture state.
    InvalidateEye(eye);

    FoveationConfig cfg{};
    cfg.preset = preset_;
    cfg.mode = mode;
    cfg.tileSize = caps.tileSize;
    cfg.allow4x4Outer = caps.additionalShadingRatesSupported;

    if (!GenerateShadingRateImage(renderWidth, renderHeight, eyeFov, gaze, cfg, scratchPlan_)) {
        return false;
    }

    Microsoft::WRL::ComPtr<ID3D12Resource> uploaded;
    if (!uploader_.Upload(cmdList, scratchPlan_, eye, uploadCompletionFenceValue, uploaded) || !uploaded) {
        return false;
    }

    eyeSri_[eye] = std::move(uploaded);
    eyeKey_[eye] = nextKey;
    eyeUploadFence_[eye] = uploadCompletionFenceValue;
    eyeUsedEtfr_[eye] = scratchPlan_.center.usedEyeTracking;
    estimatedCost_[eye] = scratchPlan_.estimatedShadingCostRatio;
    return true;
}

bool D3D12FoveatedVrsBridge::ApplyForPass(
    ID3D12GraphicsCommandList5* cmdList5,
    uint32_t eyeIndex,
    ugevr::depth::CapturePassKind passKind,
    uint64_t drawCompletionFenceValue,
    const VrsCommandSink* sinkOverride) noexcept {
    // Fail-closed: when preset is Off or Tier-2 VRS is unsupported, issue zero commands.
    if (!IsActive()) return false;

    const uint32_t eye = eyeIndex & 1u;
    ID3D12Resource* sri = eyeSri_[eye].Get();
    if (ShouldApplyFoveatedVrs(passKind, preset_)) {
        if (!sri || drawCompletionFenceValue == 0) return false;
        return uploader_.ApplyForPass(cmdList5, sri, passKind, preset_, drawCompletionFenceValue, sinkOverride);
    }

    // UI/overlay, post-process, motion-vector, and shadow passes ALWAYS force 1x1 full rate.
    return uploader_.ApplyForPass(cmdList5, nullptr, passKind, preset_, 0, sinkOverride);
}

void D3D12FoveatedVrsBridge::DiscardPendingEyeUpload(uint32_t eyeIndex) noexcept {
    const uint32_t eye = eyeIndex & 1u;
    InvalidateEye(eye);
    uploader_.InvalidateEye(eye);
}

ID3D12Resource* D3D12FoveatedVrsBridge::PreparedSri(uint32_t eyeIndex) const noexcept {
    return eyeSri_[eyeIndex & 1u].Get();
}

size_t D3D12FoveatedVrsBridge::RetireCompleted(uint64_t completedFenceValue) noexcept {
    if (completedFenceValue > lastCompletedFence_) {
        lastCompletedFence_ = completedFenceValue;
    }
    return uploader_.RetireCompleted(completedFenceValue);
}

void D3D12FoveatedVrsBridge::Reset() noexcept {
    InvalidateEye(0);
    InvalidateEye(1);
    lastCompletedFence_ = 0;
    uploader_.Reset();
}

D3D12FoveatedVrsBridgeStatus D3D12FoveatedVrsBridge::Status() const noexcept {
    D3D12FoveatedVrsBridgeStatus s{};
    s.preset = preset_;
    s.capabilities = uploader_.Capabilities();
    s.eyeGaze = eyeGaze_;
    s.active = IsActive();
    for (int i = 0; i < 2; ++i) {
        s.eyePrepared[i] = eyeSri_[i] != nullptr;
        s.eyeUsedEtfr[i] = eyeUsedEtfr_[i];
        s.estimatedShadingCostRatio[i] = estimatedCost_[i];
    }
    s.inFlightResources = uploader_.InFlightResourceCount();
    return s;
}

bool D3D12VrsScene::Begin(ID3D12GraphicsCommandList5* list, uintptr_t ticket, uint32_t eye,
                          uint32_t width, uint32_t height, FoveationPreset preset, const XrFovf& fov,
                          uint64_t completed, uint64_t next, const VrsCommandSink* sink,
                          const GazeSample& gaze, bool eyeGazeActive) noexcept {
    if (!list || !ticket || bound_ || eye > 1 || preset == FoveationPreset::Off ||
        preset > FoveationPreset::Performance || next <= completed || next == UINT64_MAX ||
        next < lastFence_) return false;
    // A stalled frame fence must not accumulate unbounded staging resources.
    if (bridge_.RetireCompleted(completed) >= 64) return false;
    bridge_.SetPreset(preset);
    bridge_.SetEyeGazeNegotiation(eyeGazeActive
        ? EyeGazeNegotiationResult{true, true, true}
        : EyeGazeNegotiationResult{});
    if (prepared_[eye] != ticket) {
        prepared_[eye] = 0;
        if (!bridge_.PrepareEye(list, eye, width, height, fov, gaze, next)) return false;
        prepared_[eye] = ticket;
    }
    if (!bridge_.ApplyForPass(list, eye, depth::CapturePassKind::SceneOpaque, next, sink)) return false;
    lastFence_ = next;
    bound_ = ticket;
    return true;
}

bool D3D12VrsScene::Restore(ID3D12GraphicsCommandList5* list, uintptr_t ticket,
                            const VrsCommandSink* sink) noexcept {
    if (!bound_ || bound_ != ticket) return false;
    // Restoring needs neither a new fence nor another upload.
    if (!bridge_.ApplyForPass(list, 0, depth::CapturePassKind::UiOverlay, 0, sink)) return false;
    bound_ = 0;
    return true;
}

bool D3D12VrsScene::Drained(uint64_t completed) noexcept {
    return completed != UINT64_MAX && bridge_.RetireCompleted(completed) == 0;
}

} // namespace ugevr::vrs
