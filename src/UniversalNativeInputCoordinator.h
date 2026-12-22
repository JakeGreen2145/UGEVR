#pragma once

#include "NativeRawInputFallback.h"
#include "NativeUnityInputFallback.h"
#include "NativeXInputFallback.h"
#include <atomic>
#include <cstdint>
#include <mutex>

namespace ugevr::input {

enum class UniversalInputRoutingProfile : uint32_t {
    Disabled = 0,
    // XInput gamepad + Unity InputManager active; RawInput keyboard/mouse disabled
    // to prevent double-input in games that listen to both XInput and KBM.
    GamepadFirst = 1,
    // RawInput keyboard/mouse + Unity InputManager active; XInput disabled
    // for PC-first Unity games without gamepad support.
    KeyboardMouseOnly = 2,
    // All three native fallback layers active simultaneously (explicit opt-in).
    HybridAll = 3,
};

struct UniversalInputConfig {
    UniversalInputRoutingProfile profile = UniversalInputRoutingProfile::GamepadFirst;
    XInputFallbackConfig xinput{};
    RawInputFallbackConfig rawInput{};
    UnityInputFallbackConfig unityInput{};
};

struct UniversalInputDiagnostics {
    UniversalInputRoutingProfile profile = UniversalInputRoutingProfile::Disabled;
    uint32_t activeXInputSuppressionMask = SuppressNone;
    uint32_t activeRawInputSuppressionMask = RawSuppressNone;
    size_t pendingRawInputEvents = 0;
    HapticVibrationState latestHaptics{};
};

// Single-source-of-truth coordinator unifying NativeXInputFallback,
// NativeRawInputFallback, and NativeUnityInputFallback under one VR controller
// feed, one routing profile, and one synchronized 6DOF attachment arbiter.
class UniversalNativeInputCoordinator final {
public:
    explicit UniversalNativeInputCoordinator(
        const UniversalInputConfig& config = {},
        const RealXInputDispatch& realXInput = {},
        const RealRawInputDispatch& realRawInput = {}) noexcept;

    void Configure(const UniversalInputConfig& config) noexcept;
    void SetRoutingProfile(UniversalInputRoutingProfile profile) noexcept;
    void SetSixDofOwnership(const SixDofAttachmentOwnership& ownership) noexcept;
    void Reset() noexcept;

    // Single VR polling entry point: feeds all enabled native fallback layers.
    void UpdateVrControllers(const VrControllerPairState& state, float deltaSeconds) noexcept;
    // Unity main-thread frame latch for NativeUnityInputFallback.
    void BeginUnityFrame(float deltaSeconds) noexcept;

    [[nodiscard]] static uint32_t DeriveRawInputSuppressionMask(const SixDofAttachmentOwnership& ownership) noexcept;
    [[nodiscard]] UniversalInputDiagnostics Diagnostics() const noexcept;

    // Direct accessors for OS hook dispatchers.
    NativeXInputFallback& XInput() noexcept { return xinput_; }
    NativeRawInputFallback& RawInput() noexcept { return rawInput_; }
    NativeUnityInputFallback& UnityInput() noexcept { return unityInput_; }

private:
    void ApplyEffectiveConfigsLocked() noexcept;

    mutable std::mutex mutex_;
    UniversalInputConfig config_{};
    SixDofAttachmentOwnership ownership_{};
    VrControllerPairState lastVrState_{};
    bool hasVrState_ = false;
    bool xinputEnabled_ = false;
    bool rawInputEnabled_ = false;
    bool unityInputEnabled_ = false;
    uint8_t unityInputDrainFrames_ = 0;
    std::atomic<bool> unityFrameNeeded_{false};
    uint32_t effectiveXInputSuppression_ = SuppressNone;
    uint32_t effectiveRawInputSuppression_ = RawSuppressNone;

    NativeXInputFallback xinput_;
    NativeRawInputFallback rawInput_;
    NativeUnityInputFallback unityInput_;
};

} // namespace ugevr::input
