#pragma once

#include <atomic>
#include <cstdint>
#include <mutex>
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#include <xinput.h>

namespace ugevr::input {

// Undocumented XInput ordinal 100 (XInputGetStateEx) Guide button bit.
constexpr WORD kXInputGuideButton = 0x0400u;

enum class XInputFallbackMode : uint32_t {
    Disabled = 0,
    // Synthesize VR gamepad only when the underlying physical XInput slot is disconnected.
    FallbackWhenUnplugged = 1,
    // Merge VR controller inputs with any connected physical gamepad on the target slot.
    MergeWithPhysical = 2,
    // Always override the target slot with VR controller state while VR controllers are active.
    OverrideSlot = 3,
};

// Bitmask allowing managed 6DOF weapon/hand attachment layers to suppress
// specific synthesized XInput channels without disabling the rest of the fallback.
enum SixDofSuppressionFlags : uint32_t {
    SuppressNone = 0u,
    SuppressLeftStick = 1u << 0,
    SuppressRightStick = 1u << 1,
    SuppressLeftTrigger = 1u << 2,
    SuppressRightTrigger = 1u << 3,
    SuppressLeftGrip = 1u << 4,
    SuppressRightGrip = 1u << 5,
    SuppressFaceButtons = 1u << 6,
    SuppressDpadChord = 1u << 7,
};

struct VrHandInputState {
    bool connected = false;
    float thumbstickX = 0.0f; // [-1, 1]
    float thumbstickY = 0.0f; // [-1, 1]
    float trigger = 0.0f;     // [0, 1]
    float grip = 0.0f;        // [0, 1]
    bool primaryButton = false;   // Right: A, Left: X
    bool secondaryButton = false; // Right: B, Left: Y
    bool thumbstickClick = false;
    bool menuButton = false;      // Left: Back/View or Start, Right: System/Start
};

struct VrControllerPairState {
    VrHandInputState left{};
    VrHandInputState right{};
    uint64_t timestampNs = 0;
};

struct XInputFallbackConfig {
    DWORD targetUserIndex = 0;
    XInputFallbackMode mode = XInputFallbackMode::MergeWithPhysical;
    uint32_t sixDofSuppressionMask = SuppressNone;
    float stickDeadzone = 0.08f;
    float gripDigitalThreshold = 0.55f;
    float dpadChordThreshold = 0.55f;
    bool enableLeftGripDpadChord = true;
    bool swapSticks = false;
    bool invertRightY = false;
};

struct HapticVibrationState {
    float leftAmplitude = 0.0f;  // [0, 1]
    float rightAmplitude = 0.0f; // [0, 1]
    uint64_t sequence = 0;
    bool active = false;
};

// Hook-compatible native XInput passthrough function pointers (injected in tests
// or populated from the real xinput1_4.dll / xinput1_3.dll / xinput9_1_0.dll).
struct RealXInputDispatch {
    DWORD(WINAPI* getState)(DWORD dwUserIndex, XINPUT_STATE* pState) = nullptr;
    DWORD(WINAPI* getStateEx)(DWORD dwUserIndex, XINPUT_STATE* pState) = nullptr;
    DWORD(WINAPI* setState)(DWORD dwUserIndex, XINPUT_VIBRATION* pVibration) = nullptr;
    DWORD(WINAPI* getCapabilities)(DWORD dwUserIndex, DWORD dwFlags, XINPUT_CAPABILITIES* pCapabilities) = nullptr;
};

// Universal OS-boundary XInput VR-controller-to-gamepad fallback engine.
// Thread-safe across the OpenXR/OpenVR input thread (UpdateVrState / ConsumeHaptics)
// and Unity game/input polling threads (GetState / GetStateEx / SetState / GetCapabilities).
class NativeXInputFallback final {
public:
    explicit NativeXInputFallback(
        const XInputFallbackConfig& config = {},
        const RealXInputDispatch& realDispatch = {}) noexcept;

    void Configure(const XInputFallbackConfig& config) noexcept;
    void SetRealDispatch(const RealXInputDispatch& realDispatch) noexcept;
    void SetSixDofSuppression(uint32_t suppressionMask) noexcept;

    // Called from VR pose/action polling thread.
    void UpdateVrState(const VrControllerPairState& state) noexcept;

    // Cooperative readers have access only to an enabled target slot.
    [[nodiscard]] DWORD ReadTarget(DWORD slot, XINPUT_STATE* state) noexcept;

    // Called from hooked XInput entry points on Unity's main or input threads.
    [[nodiscard]] DWORD GetState(DWORD dwUserIndex, XINPUT_STATE* pState) noexcept;
    [[nodiscard]] DWORD GetStateEx(DWORD dwUserIndex, XINPUT_STATE* pState) noexcept;
    [[nodiscard]] DWORD SetState(DWORD dwUserIndex, XINPUT_VIBRATION* pVibration) noexcept;
    [[nodiscard]] DWORD GetCapabilities(DWORD dwUserIndex, DWORD dwFlags, XINPUT_CAPABILITIES* pCapabilities) noexcept;

    // Called by the VR runtime to forward game rumble to OpenXR/OpenVR haptics.
    [[nodiscard]] HapticVibrationState LatestHaptics() const noexcept;

    // Pure deterministic helper for unit testing and diagnostics.
    [[nodiscard]] static XINPUT_GAMEPAD SynthesizeGamepad(
        const VrControllerPairState& vr,
        const XInputFallbackConfig& cfg,
        bool includeGuideButton) noexcept;

private:
    DWORD GetStateInternal(DWORD dwUserIndex, XINPUT_STATE* pState, bool includeGuide, bool targetOnly = false) noexcept;
    void ClearHapticsLocked() noexcept;
    void RefreshCachedVrPadLocked() noexcept;
    static SHORT FloatAxisToShort(float value, float deadzone) noexcept;
    static BYTE FloatTriggerToByte(float value) noexcept;
    static XINPUT_GAMEPAD MergeGamepads(const XINPUT_GAMEPAD& physical, const XINPUT_GAMEPAD& vr) noexcept;

    mutable std::mutex mutex_;
    XInputFallbackConfig config_{};
    RealXInputDispatch real_{};
    VrControllerPairState vrState_{};
    XINPUT_GAMEPAD cachedCanonicalVrPad_{};

    XINPUT_GAMEPAD lastSynthesized_{};
    bool hasLastSynthesized_ = false;
    DWORD packetNumber_ = 1;

    HapticVibrationState haptics_{};
    std::atomic<bool> hapticsActive_{false};
};

} // namespace ugevr::input
