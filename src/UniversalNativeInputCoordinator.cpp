#include "UniversalNativeInputCoordinator.h"

namespace ugevr::input {

namespace {

RawInputVrHand ToRawHand(const VrHandInputState& h) noexcept {
    RawInputVrHand out{};
    out.connected = h.connected;
    out.thumbstickX = h.thumbstickX;
    out.thumbstickY = h.thumbstickY;
    out.trigger = h.trigger;
    out.grip = h.grip;
    out.primaryButton = h.primaryButton;
    out.secondaryButton = h.secondaryButton;
    out.thumbstickClick = h.thumbstickClick;
    out.menuButton = h.menuButton;
    return out;
}

} // namespace

UniversalNativeInputCoordinator::UniversalNativeInputCoordinator(
    const UniversalInputConfig& config,
    const RealXInputDispatch& realXInput,
    const RealRawInputDispatch& realRawInput) noexcept
    : config_(config),
      xinput_(config.xinput, realXInput),
      rawInput_(config.rawInput, realRawInput),
      unityInput_(config.unityInput) {
    ApplyEffectiveConfigsLocked();
}

uint32_t UniversalNativeInputCoordinator::DeriveRawInputSuppressionMask(
    const SixDofAttachmentOwnership& o) noexcept {
    uint32_t mask = RawSuppressNone;
    if (o.uiPointerActive) {
        mask |= RawSuppressMouseLook | RawSuppressMouseButtons;
    }
    if ((o.rightHandAttached && o.managedRightTrigger) ||
        (o.leftHandAttached && o.managedLeftTrigger)) {
        mask |= RawSuppressMouseButtons;
    }
    return mask;
}

void UniversalNativeInputCoordinator::ApplyEffectiveConfigsLocked() noexcept {
    const uint32_t derivedX = NativeUnityInputFallback::DeriveXInputSuppressionMask(ownership_);
    const uint32_t derivedRaw = DeriveRawInputSuppressionMask(ownership_);
    effectiveXInputSuppression_ = config_.xinput.sixDofSuppressionMask | derivedX;
    effectiveRawInputSuppression_ = config_.rawInput.sixDofSuppressionMask | derivedRaw;

    XInputFallbackConfig xCfg = config_.xinput;
    RawInputFallbackConfig rCfg = config_.rawInput;
    UnityInputFallbackConfig uCfg = config_.unityInput;

    xCfg.sixDofSuppressionMask = effectiveXInputSuppression_;
    rCfg.sixDofSuppressionMask = effectiveRawInputSuppression_;

    switch (config_.profile) {
    case UniversalInputRoutingProfile::Disabled:
        xCfg.mode = XInputFallbackMode::Disabled;
        rCfg.enabled = false;
        uCfg.enabled = false;
        break;
    case UniversalInputRoutingProfile::GamepadFirst:
        if (xCfg.mode == XInputFallbackMode::Disabled) {
            xCfg.mode = XInputFallbackMode::FallbackWhenUnplugged;
        }
        rCfg.enabled = false;
        uCfg.enabled = config_.unityInput.enabled;
        break;
    case UniversalInputRoutingProfile::KeyboardMouseOnly:
        xCfg.mode = XInputFallbackMode::Disabled;
        rCfg.enabled = true;
        uCfg.enabled = config_.unityInput.enabled;
        break;
    case UniversalInputRoutingProfile::HybridAll:
        if (xCfg.mode == XInputFallbackMode::Disabled) {
            xCfg.mode = XInputFallbackMode::FallbackWhenUnplugged;
        }
        rCfg.enabled = true;
        uCfg.enabled = config_.unityInput.enabled;
        break;
    }

    const bool wasXInputEnabled = xinputEnabled_;
    const bool wasRawEnabled = rawInputEnabled_;
    const bool wasUnityEnabled = unityInputEnabled_;
    xinputEnabled_ = (xCfg.mode != XInputFallbackMode::Disabled);
    rawInputEnabled_ = rCfg.enabled;
    unityInputEnabled_ = uCfg.enabled;
    if (!unityInputEnabled_ && wasUnityEnabled) {
        unityInputDrainFrames_ = 2;
    }
    unityFrameNeeded_.store(unityInputEnabled_ || unityInputDrainFrames_ > 0, std::memory_order_release);

    xinput_.Configure(xCfg);
    rawInput_.Configure(rCfg);
    unityInput_.Configure(uCfg);
    unityInput_.SetSixDofOwnership(ownership_);

    if (hasVrState_) {
        if (xinputEnabled_ && !wasXInputEnabled) {
            xinput_.UpdateVrState(lastVrState_);
        }
        if (rawInputEnabled_ && !wasRawEnabled) {
            RawInputVrSnapshot rawSnap{};
            rawSnap.left = ToRawHand(lastVrState_.left);
            rawSnap.right = ToRawHand(lastVrState_.right);
            // Zero look stick & deltaSeconds so held keys/buttons seed immediately
            // without replaying stale smooth or snap mouse-look motion.
            rawSnap.right.thumbstickX = 0.0f;
            rawSnap.right.thumbstickY = 0.0f;
            rawSnap.deltaSeconds = 0.0f;
            rawInput_.UpdateVrState(rawSnap);
        }
        if (unityInputEnabled_ && !wasUnityEnabled) {
            unityInput_.UpdateVrState(lastVrState_);
        }
    }
}

void UniversalNativeInputCoordinator::Configure(const UniversalInputConfig& config) noexcept {
    std::lock_guard<std::mutex> lock(mutex_);
    config_ = config;
    ApplyEffectiveConfigsLocked();
}

void UniversalNativeInputCoordinator::SetRoutingProfile(UniversalInputRoutingProfile profile) noexcept {
    std::lock_guard<std::mutex> lock(mutex_);
    if (config_.profile == profile) return;
    config_.profile = profile;
    ApplyEffectiveConfigsLocked();
}

void UniversalNativeInputCoordinator::SetSixDofOwnership(const SixDofAttachmentOwnership& ownership) noexcept {
    std::lock_guard<std::mutex> lock(mutex_);
    if (ownership_.leftHandAttached == ownership.leftHandAttached &&
        ownership_.rightHandAttached == ownership.rightHandAttached &&
        ownership_.managedLeftTrigger == ownership.managedLeftTrigger &&
        ownership_.managedRightTrigger == ownership.managedRightTrigger &&
        ownership_.managedLeftGrip == ownership.managedLeftGrip &&
        ownership_.managedRightGrip == ownership.managedRightGrip &&
        ownership_.uiPointerActive == ownership.uiPointerActive) {
        return;
    }
    ownership_ = ownership;
    ApplyEffectiveConfigsLocked();
}

void UniversalNativeInputCoordinator::Reset() noexcept {
    std::lock_guard<std::mutex> lock(mutex_);
    config_ = UniversalInputConfig{};
    config_.profile = UniversalInputRoutingProfile::Disabled;
    ownership_ = SixDofAttachmentOwnership{};
    lastVrState_ = VrControllerPairState{};
    hasVrState_ = false;
    unityInputDrainFrames_ = 0;

    xinput_.UpdateVrState(VrControllerPairState{});
    rawInput_.UpdateVrState(RawInputVrSnapshot{});
    unityInput_.UpdateVrState(VrControllerPairState{});
    unityInput_.BeginUnityFrame(0.0f);
    unityInput_.BeginUnityFrame(0.0f);

    ApplyEffectiveConfigsLocked();
}

void UniversalNativeInputCoordinator::UpdateVrControllers(
    const VrControllerPairState& state,
    float deltaSeconds) noexcept {
    std::lock_guard<std::mutex> lock(mutex_);
    lastVrState_ = state;
    hasVrState_ = true;

    if (xinputEnabled_) {
        xinput_.UpdateVrState(state);
    }

    if (rawInputEnabled_) {
        RawInputVrSnapshot rawSnap{};
        rawSnap.left = ToRawHand(state.left);
        rawSnap.right = ToRawHand(state.right);
        rawSnap.deltaSeconds = deltaSeconds;
        rawInput_.UpdateVrState(rawSnap);
    }

    if (unityInputEnabled_) {
        unityInput_.UpdateVrState(state);
    }
}

void UniversalNativeInputCoordinator::BeginUnityFrame(float deltaSeconds) noexcept {
    if (!unityFrameNeeded_.load(std::memory_order_acquire)) {
        return;
    }
    std::lock_guard<std::mutex> lock(mutex_);
    if (!unityInputEnabled_) {
        if (unityInputDrainFrames_ == 0) {
            unityFrameNeeded_.store(false, std::memory_order_release);
            return;
        }
        unityInputDrainFrames_--;
        if (unityInputDrainFrames_ == 0) {
            unityFrameNeeded_.store(false, std::memory_order_release);
        }
    }
    unityInput_.BeginUnityFrame(deltaSeconds);
}

UniversalInputDiagnostics UniversalNativeInputCoordinator::Diagnostics() const noexcept {
    std::lock_guard<std::mutex> lock(mutex_);
    UniversalInputDiagnostics diag{};
    diag.profile = config_.profile;
    diag.activeXInputSuppressionMask = effectiveXInputSuppression_;
    diag.activeRawInputSuppressionMask = effectiveRawInputSuppression_;
    diag.pendingRawInputEvents = rawInput_.PendingEventCount();
    diag.latestHaptics = xinput_.LatestHaptics();
    return diag;
}

} // namespace ugevr::input
