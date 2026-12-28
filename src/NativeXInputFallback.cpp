#include "NativeXInputFallback.h"
#include <algorithm>
#include <cmath>
#include <cstring>

namespace ugevr::input {

namespace {

float Clamp(float v, float lo, float hi) noexcept {
    if (!std::isfinite(v)) return 0.0f;
    return (std::max)(lo, (std::min)(hi, v));
}

SHORT ClampAxisSum(int32_t sum) noexcept {
    if (sum > 32767) return 32767;
    if (sum < -32768) return -32768;
    return static_cast<SHORT>(sum);
}

// Ignore physical center noise only while the other stick contributes.
// An idle VR stick must preserve even small deliberate physical movements.
void MergeStick(SHORT px, SHORT py, SHORT vx, SHORT vy, int deadzone, SHORT& x, SHORT& y) noexcept {
    if ((vx || vy) && int64_t{px} * px + int64_t{py} * py <= deadzone * deadzone) {
        px = py = 0;
    }
    x = ClampAxisSum(px + vx);
    y = ClampAxisSum(py + vy);
}

bool GamepadEqual(const XINPUT_GAMEPAD& a, const XINPUT_GAMEPAD& b) noexcept {
    return a.wButtons == b.wButtons &&
           a.bLeftTrigger == b.bLeftTrigger &&
           a.bRightTrigger == b.bRightTrigger &&
           a.sThumbLX == b.sThumbLX &&
           a.sThumbLY == b.sThumbLY &&
           a.sThumbRX == b.sThumbRX &&
           a.sThumbRY == b.sThumbRY;
}

} // namespace

NativeXInputFallback::NativeXInputFallback(
    const XInputFallbackConfig& config,
    const RealXInputDispatch& realDispatch) noexcept
    : config_(config), real_(realDispatch) {
    RefreshCachedVrPadLocked();
}

void NativeXInputFallback::RefreshCachedVrPadLocked() noexcept {
    cachedCanonicalVrPad_ = SynthesizeGamepad(vrState_, config_, true);
}

void NativeXInputFallback::ClearHapticsLocked() noexcept {
    if (haptics_.active || haptics_.leftAmplitude != 0.0f || haptics_.rightAmplitude != 0.0f) {
        haptics_.leftAmplitude = 0.0f;
        haptics_.rightAmplitude = 0.0f;
        haptics_.active = false;
        haptics_.sequence++;
    }
    hapticsActive_.store(false, std::memory_order_release);
}

void NativeXInputFallback::Configure(const XInputFallbackConfig& config) noexcept {
    std::lock_guard<std::mutex> lock(mutex_);
    if (config.mode == XInputFallbackMode::Disabled ||
        config.targetUserIndex != config_.targetUserIndex) {
        ClearHapticsLocked();
    }
    config_ = config;
    RefreshCachedVrPadLocked();
}

void NativeXInputFallback::SetRealDispatch(const RealXInputDispatch& realDispatch) noexcept {
    std::lock_guard<std::mutex> lock(mutex_);
    real_ = realDispatch;
}

void NativeXInputFallback::SetSixDofSuppression(uint32_t suppressionMask) noexcept {
    std::lock_guard<std::mutex> lock(mutex_);
    if (config_.sixDofSuppressionMask != suppressionMask) {
        config_.sixDofSuppressionMask = suppressionMask;
        RefreshCachedVrPadLocked();
    }
}

void NativeXInputFallback::UpdateVrState(const VrControllerPairState& state) noexcept {
    std::lock_guard<std::mutex> lock(mutex_);
    vrState_ = state;
    if (!state.left.connected && !state.right.connected) {
        ClearHapticsLocked();
    }
    RefreshCachedVrPadLocked();
}

SHORT NativeXInputFallback::FloatAxisToShort(float value, float deadzone) noexcept {
    const float v = Clamp(value, -1.0f, 1.0f);
    const float dz = Clamp(deadzone, 0.0f, 0.95f);
    const float mag = std::fabs(v);
    if (mag <= dz) return 0;
    const float rescaled = (mag - dz) / (1.0f - dz);
    const float signedVal = (v < 0.0f) ? -rescaled : rescaled;
    const long scaled = std::lround(signedVal * 32767.0f);
    return ClampAxisSum(static_cast<int32_t>(scaled));
}

BYTE NativeXInputFallback::FloatTriggerToByte(float value) noexcept {
    const float v = Clamp(value, 0.0f, 1.0f);
    const long scaled = std::lround(v * 255.0f);
    return static_cast<BYTE>((std::max)(0L, (std::min)(255L, scaled)));
}

XINPUT_GAMEPAD NativeXInputFallback::SynthesizeGamepad(
    const VrControllerPairState& vr,
    const XInputFallbackConfig& cfg,
    bool includeGuideButton) noexcept {
    XINPUT_GAMEPAD gp{};
    const uint32_t sup = cfg.sixDofSuppressionMask;

    const auto& left = vr.left;
    const auto& right = vr.right;

    // Optional D-Pad chord: holding Left Grip redirects Left Thumbstick into D-Pad directions
    // (unless D-Pad chord or Left Grip is suppressed by 6DOF attachment).
    const bool dpadChordActive =
        cfg.enableLeftGripDpadChord &&
        !(sup & SuppressDpadChord) &&
        !(sup & SuppressLeftGrip) &&
        left.connected &&
        left.grip >= cfg.gripDigitalThreshold;

    if (dpadChordActive) {
        if (left.thumbstickY >= cfg.dpadChordThreshold) gp.wButtons |= XINPUT_GAMEPAD_DPAD_UP;
        if (left.thumbstickY <= -cfg.dpadChordThreshold) gp.wButtons |= XINPUT_GAMEPAD_DPAD_DOWN;
        if (left.thumbstickX <= -cfg.dpadChordThreshold) gp.wButtons |= XINPUT_GAMEPAD_DPAD_LEFT;
        if (left.thumbstickX >= cfg.dpadChordThreshold) gp.wButtons |= XINPUT_GAMEPAD_DPAD_RIGHT;
    }

    // Thumbsticks
    float lx = (left.connected && !dpadChordActive) ? left.thumbstickX : 0.0f;
    float ly = (left.connected && !dpadChordActive) ? left.thumbstickY : 0.0f;
    float rx = right.connected ? right.thumbstickX : 0.0f;
    float ry = right.connected ? (cfg.invertRightY ? -right.thumbstickY : right.thumbstickY) : 0.0f;
    if (cfg.swapSticks) {
        std::swap(lx, rx);
        std::swap(ly, ry);
    }
    if (!(sup & SuppressLeftStick)) {
        gp.sThumbLX = FloatAxisToShort(lx, cfg.stickDeadzone);
        gp.sThumbLY = FloatAxisToShort(ly, cfg.stickDeadzone);
    }
    if (!(sup & SuppressRightStick)) {
        gp.sThumbRX = FloatAxisToShort(rx, cfg.stickDeadzone);
        gp.sThumbRY = FloatAxisToShort(ry, cfg.stickDeadzone);
    }

    // Analog triggers
    if (left.connected && !(sup & SuppressLeftTrigger)) {
        gp.bLeftTrigger = FloatTriggerToByte(left.trigger);
    }
    if (right.connected && !(sup & SuppressRightTrigger)) {
        gp.bRightTrigger = FloatTriggerToByte(right.trigger);
    }

    // Shoulders (LB/RB from Grips)
    if (left.connected && !(sup & SuppressLeftGrip) && !dpadChordActive &&
        left.grip >= cfg.gripDigitalThreshold) {
        gp.wButtons |= XINPUT_GAMEPAD_LEFT_SHOULDER;
    }
    if (right.connected && !(sup & SuppressRightGrip) &&
        right.grip >= cfg.gripDigitalThreshold) {
        gp.wButtons |= XINPUT_GAMEPAD_RIGHT_SHOULDER;
    }

    // Face buttons (Right primary/secondary -> A/B, Left primary/secondary -> X/Y)
    if (!(sup & SuppressFaceButtons)) {
        if (right.connected && right.primaryButton) gp.wButtons |= XINPUT_GAMEPAD_A;
        if (right.connected && right.secondaryButton) gp.wButtons |= XINPUT_GAMEPAD_B;
        if (left.connected && left.primaryButton) gp.wButtons |= XINPUT_GAMEPAD_X;
        if (left.connected && left.secondaryButton) gp.wButtons |= XINPUT_GAMEPAD_Y;
    }

    // Thumbstick clicks
    if (left.connected && left.thumbstickClick && !(sup & SuppressLeftStick)) {
        gp.wButtons |= XINPUT_GAMEPAD_LEFT_THUMB;
    }
    if (right.connected && right.thumbstickClick && !(sup & SuppressRightStick)) {
        gp.wButtons |= XINPUT_GAMEPAD_RIGHT_THUMB;
    }

    // Menu buttons: Left menu -> Start (universal pause), Right menu -> Back (or Guide in Ex if chorded)
    if (left.connected && left.menuButton) {
        gp.wButtons |= XINPUT_GAMEPAD_START;
    }
    if (right.connected && right.menuButton) {
        gp.wButtons |= includeGuideButton ? kXInputGuideButton : XINPUT_GAMEPAD_BACK;
    }

    return gp;
}

XINPUT_GAMEPAD NativeXInputFallback::MergeGamepads(
    const XINPUT_GAMEPAD& physical,
    const XINPUT_GAMEPAD& vr) noexcept {
    XINPUT_GAMEPAD out{};
    out.wButtons = static_cast<WORD>(physical.wButtons | vr.wButtons);
    out.bLeftTrigger = (std::max)(physical.bLeftTrigger, vr.bLeftTrigger);
    out.bRightTrigger = (std::max)(physical.bRightTrigger, vr.bRightTrigger);
    MergeStick(physical.sThumbLX, physical.sThumbLY, vr.sThumbLX, vr.sThumbLY,
               XINPUT_GAMEPAD_LEFT_THUMB_DEADZONE, out.sThumbLX, out.sThumbLY);
    MergeStick(physical.sThumbRX, physical.sThumbRY, vr.sThumbRX, vr.sThumbRY,
               XINPUT_GAMEPAD_RIGHT_THUMB_DEADZONE, out.sThumbRX, out.sThumbRY);
    return out;
}

DWORD NativeXInputFallback::GetState(DWORD dwUserIndex, XINPUT_STATE* pState) noexcept {
    return GetStateInternal(dwUserIndex, pState, false);
}

DWORD NativeXInputFallback::GetStateEx(DWORD dwUserIndex, XINPUT_STATE* pState) noexcept {
    return GetStateInternal(dwUserIndex, pState, true);
}

DWORD NativeXInputFallback::ReadTarget(DWORD slot, XINPUT_STATE* state) noexcept {
    return GetStateInternal(slot, state, false, true);
}

DWORD NativeXInputFallback::GetStateInternal(
    DWORD dwUserIndex, XINPUT_STATE* pState, bool includeGuide, bool targetOnly) noexcept {
    if (!pState) return ERROR_BAD_ARGUMENTS;
    if (dwUserIndex >= XUSER_MAX_COUNT) return ERROR_DEVICE_NOT_CONNECTED;

    XInputFallbackConfig cfg{};
    RealXInputDispatch real{};
    XINPUT_GAMEPAD canonicalVrPad{};
    bool rightMenuActive = false;
    bool vrActive = false;
    {
        std::lock_guard<std::mutex> lock(mutex_);
        cfg = config_;
        if (targetOnly && (cfg.mode == XInputFallbackMode::Disabled || dwUserIndex != cfg.targetUserIndex))
            return ERROR_DEVICE_NOT_CONNECTED;
        real = real_;
        vrActive = vrState_.left.connected || vrState_.right.connected;
        if (cfg.mode == XInputFallbackMode::Disabled || dwUserIndex != cfg.targetUserIndex || !vrActive) {
            if (dwUserIndex == cfg.targetUserIndex && (cfg.mode == XInputFallbackMode::Disabled || !vrActive)) {
                ClearHapticsLocked();
            }
        } else if (cfg.mode == XInputFallbackMode::OverrideSlot) {
            canonicalVrPad = cachedCanonicalVrPad_;
            XINPUT_GAMEPAD returnedPad = canonicalVrPad;
            if (!includeGuide && (returnedPad.wButtons & kXInputGuideButton)) {
                returnedPad.wButtons = static_cast<WORD>(returnedPad.wButtons & ~kXInputGuideButton);
                if (vrState_.right.connected && vrState_.right.menuButton) {
                    returnedPad.wButtons |= XINPUT_GAMEPAD_BACK;
                }
            }
            if (!hasLastSynthesized_ || !GamepadEqual(lastSynthesized_, canonicalVrPad)) {
                packetNumber_++;
                lastSynthesized_ = canonicalVrPad;
                hasLastSynthesized_ = true;
            }
            pState->dwPacketNumber = packetNumber_;
            pState->Gamepad = returnedPad;
            return ERROR_SUCCESS;
        } else {
            canonicalVrPad = cachedCanonicalVrPad_;
            rightMenuActive = vrState_.right.connected && vrState_.right.menuButton;
        }
    }

    const auto callReal = [&](XINPUT_STATE* out, bool preferEx) -> DWORD {
        if (preferEx && real.getStateEx) return real.getStateEx(dwUserIndex, out);
        if (real.getState) return real.getState(dwUserIndex, out);
        if (real.getStateEx) return real.getStateEx(dwUserIndex, out);
        return ERROR_DEVICE_NOT_CONNECTED;
    };

    if (cfg.mode == XInputFallbackMode::Disabled || dwUserIndex != cfg.targetUserIndex || !vrActive) {
        return callReal(pState, includeGuide);
    }

    XINPUT_STATE phys{};
    // In MergeWithPhysical mode, always poll the same canonical physical source
    // (preferring getStateEx when available) so alternating GetState / GetStateEx
    // compares identical physical inputs against the shared packet cache.
    const bool preferEx = (cfg.mode == XInputFallbackMode::MergeWithPhysical) ? true : includeGuide;
    const DWORD physResult = callReal(&phys, preferEx);
    if (cfg.mode == XInputFallbackMode::FallbackWhenUnplugged && physResult == ERROR_SUCCESS) {
        if (hapticsActive_.load(std::memory_order_acquire)) {
            std::lock_guard<std::mutex> lock(mutex_);
            ClearHapticsLocked();
        }
        *pState = phys;
        return ERROR_SUCCESS;
    }

    // Track packet changes against the canonical unmasked state (including Guide)
    // so alternating GetState / GetStateEx calls while Guide is held do not churn dwPacketNumber.
    const XINPUT_GAMEPAD canonicalPad =
        (cfg.mode == XInputFallbackMode::MergeWithPhysical && physResult == ERROR_SUCCESS)
            ? MergeGamepads(phys.Gamepad, canonicalVrPad)
            : canonicalVrPad;

    XINPUT_GAMEPAD returnedPad = canonicalPad;
    if (!includeGuide && (returnedPad.wButtons & kXInputGuideButton)) {
        returnedPad.wButtons = static_cast<WORD>(returnedPad.wButtons & ~kXInputGuideButton);
        if (rightMenuActive) {
            returnedPad.wButtons |= XINPUT_GAMEPAD_BACK;
        }
    }

    std::lock_guard<std::mutex> lock(mutex_);
    if (!hasLastSynthesized_ || !GamepadEqual(lastSynthesized_, canonicalPad)) {
        packetNumber_++;
        lastSynthesized_ = canonicalPad;
        hasLastSynthesized_ = true;
    }
    pState->dwPacketNumber = packetNumber_;
    pState->Gamepad = returnedPad;
    return ERROR_SUCCESS;
}

DWORD NativeXInputFallback::SetState(DWORD dwUserIndex, XINPUT_VIBRATION* pVibration) noexcept {
    if (!pVibration) return ERROR_BAD_ARGUMENTS;
    if (dwUserIndex >= XUSER_MAX_COUNT) return ERROR_DEVICE_NOT_CONNECTED;

    XInputFallbackConfig cfg{};
    RealXInputDispatch real{};
    bool vrActive = false;
    {
        std::lock_guard<std::mutex> lock(mutex_);
        cfg = config_;
        real = real_;
        vrActive = vrState_.left.connected || vrState_.right.connected;
        if (dwUserIndex == cfg.targetUserIndex && (cfg.mode == XInputFallbackMode::Disabled || !vrActive)) {
            ClearHapticsLocked();
        }
    }

    if (cfg.mode == XInputFallbackMode::Disabled || dwUserIndex != cfg.targetUserIndex || !vrActive) {
        return real.setState ? real.setState(dwUserIndex, pVibration) : ERROR_DEVICE_NOT_CONNECTED;
    }

    DWORD physResult = ERROR_DEVICE_NOT_CONNECTED;
    if (cfg.mode != XInputFallbackMode::OverrideSlot && real.setState) {
        physResult = real.setState(dwUserIndex, pVibration);
        if (cfg.mode == XInputFallbackMode::FallbackWhenUnplugged && physResult == ERROR_SUCCESS) {
            if (hapticsActive_.load(std::memory_order_acquire)) {
                std::lock_guard<std::mutex> lock(mutex_);
                ClearHapticsLocked();
            }
            return ERROR_SUCCESS;
        }
    }

    {
        std::lock_guard<std::mutex> lock(mutex_);
        // Re-check VR ownership under lock after any unlocked physical dispatch to
        // avoid publishing stale haptics if VR disconnected or mode changed concurrently.
        const bool stillOwns =
            config_.mode != XInputFallbackMode::Disabled &&
            dwUserIndex == config_.targetUserIndex &&
            (vrState_.left.connected || vrState_.right.connected) &&
            !(config_.mode == XInputFallbackMode::FallbackWhenUnplugged && physResult == ERROR_SUCCESS);
        if (!stillOwns) {
            ClearHapticsLocked();
            return physResult == ERROR_SUCCESS ? ERROR_SUCCESS : ERROR_DEVICE_NOT_CONNECTED;
        }
        haptics_.leftAmplitude = static_cast<float>(pVibration->wLeftMotorSpeed) / 65535.0f;
        haptics_.rightAmplitude = static_cast<float>(pVibration->wRightMotorSpeed) / 65535.0f;
        haptics_.active = (pVibration->wLeftMotorSpeed > 0 || pVibration->wRightMotorSpeed > 0);
        haptics_.sequence++;
        hapticsActive_.store(haptics_.active, std::memory_order_release);
    }
    return ERROR_SUCCESS;
}

DWORD NativeXInputFallback::GetCapabilities(
    DWORD dwUserIndex,
    DWORD dwFlags,
    XINPUT_CAPABILITIES* pCapabilities) noexcept {
    if (!pCapabilities) return ERROR_BAD_ARGUMENTS;
    if (dwUserIndex >= XUSER_MAX_COUNT) return ERROR_DEVICE_NOT_CONNECTED;

    XInputFallbackConfig cfg{};
    RealXInputDispatch real{};
    bool vrActive = false;
    {
        std::lock_guard<std::mutex> lock(mutex_);
        cfg = config_;
        real = real_;
        vrActive = vrState_.left.connected || vrState_.right.connected;
    }

    if (cfg.mode == XInputFallbackMode::Disabled || dwUserIndex != cfg.targetUserIndex || !vrActive) {
        return real.getCapabilities
            ? real.getCapabilities(dwUserIndex, dwFlags, pCapabilities)
            : ERROR_DEVICE_NOT_CONNECTED;
    }

    if (cfg.mode == XInputFallbackMode::FallbackWhenUnplugged && real.getCapabilities) {
        const DWORD phys = real.getCapabilities(dwUserIndex, dwFlags, pCapabilities);
        if (phys == ERROR_SUCCESS) return ERROR_SUCCESS;
    }

    std::memset(pCapabilities, 0, sizeof(*pCapabilities));
    pCapabilities->Type = XINPUT_DEVTYPE_GAMEPAD;
    pCapabilities->SubType = XINPUT_DEVSUBTYPE_GAMEPAD;
    pCapabilities->Flags = 0;
    pCapabilities->Gamepad.wButtons =
        XINPUT_GAMEPAD_DPAD_UP | XINPUT_GAMEPAD_DPAD_DOWN | XINPUT_GAMEPAD_DPAD_LEFT | XINPUT_GAMEPAD_DPAD_RIGHT |
        XINPUT_GAMEPAD_START | XINPUT_GAMEPAD_BACK | XINPUT_GAMEPAD_LEFT_THUMB | XINPUT_GAMEPAD_RIGHT_THUMB |
        XINPUT_GAMEPAD_LEFT_SHOULDER | XINPUT_GAMEPAD_RIGHT_SHOULDER |
        XINPUT_GAMEPAD_A | XINPUT_GAMEPAD_B | XINPUT_GAMEPAD_X | XINPUT_GAMEPAD_Y;
    pCapabilities->Gamepad.bLeftTrigger = 0xFF;
    pCapabilities->Gamepad.bRightTrigger = 0xFF;
    pCapabilities->Gamepad.sThumbLX = -32768;
    pCapabilities->Gamepad.sThumbLY = -32768;
    pCapabilities->Gamepad.sThumbRX = -32768;
    pCapabilities->Gamepad.sThumbRY = -32768;
    pCapabilities->Vibration.wLeftMotorSpeed = 0xFFFF;
    pCapabilities->Vibration.wRightMotorSpeed = 0xFFFF;
    return ERROR_SUCCESS;
}

HapticVibrationState NativeXInputFallback::LatestHaptics() const noexcept {
    std::lock_guard<std::mutex> lock(mutex_);
    return haptics_;
}

} // namespace ugevr::input
