#pragma once

#include "NativeXInputFallback.h"
#include <array>
#include <cstdint>
#include <mutex>

namespace ugevr::input {

// Managed 6DOF hand/weapon attachment ownership state.
// Coordinates suppression across both Unity InputManager and NativeXInputFallback.
struct SixDofAttachmentOwnership {
    bool leftHandAttached = false;
    bool rightHandAttached = false;
    bool managedLeftTrigger = false;
    bool managedRightTrigger = false;
    bool managedLeftGrip = false;
    bool managedRightGrip = false;
    bool uiPointerActive = false;
};

struct UnityInputFallbackConfig {
    bool enabled = true;
    float stickDeadzone = 0.10f;
    float triggerDigitalThreshold = 0.55f;
    float axisGravity = 6.0f;
    float axisSensitivity = 10.0f;
    float mouseLookScale = 2.5f;
    bool enablePitchLook = false;
    bool invertPitch = false;
};

struct MergedDigitalState {
    bool held = false;
    bool down = false;
    bool up = false;
};

// Standard UnityEngine.KeyCode numeric values (subset used for universal fallback).
namespace UnityKeyCode {
constexpr int32_t None = 0;
constexpr int32_t Escape = 27;
constexpr int32_t Space = 32;
constexpr int32_t KeyA = 97;
constexpr int32_t KeyD = 100;
constexpr int32_t KeyE = 101;
constexpr int32_t KeyR = 114;
constexpr int32_t KeyS = 115;
constexpr int32_t KeyW = 119;
constexpr int32_t LeftShift = 304;
constexpr int32_t LeftControl = 306;
constexpr int32_t Mouse0 = 323;
constexpr int32_t Mouse1 = 324;
constexpr int32_t Mouse2 = 325;
} // namespace UnityKeyCode

// Universal Unity InputManager native fallback & 6DOF attachment arbiter.
// Thread-safe between VR action polling (UpdateVrState / SetSixDofOwnership)
// and Unity main-thread frame queries (BeginUnityFrame / GetAxis / GetButton / GetKey).
class NativeUnityInputFallback final {
public:
    explicit NativeUnityInputFallback(const UnityInputFallbackConfig& config = {}) noexcept;

    void Configure(const UnityInputFallbackConfig& config) noexcept;
    void UpdateVrState(const VrControllerPairState& state) noexcept;
    void SetSixDofOwnership(const SixDofAttachmentOwnership& ownership) noexcept;

    // Derives the matching NativeXInputFallback suppression mask from current
    // 6DOF attachment ownership so XInput and Unity InputManager never conflict.
    [[nodiscard]] static uint32_t DeriveXInputSuppressionMask(const SixDofAttachmentOwnership& ownership) noexcept;
    [[nodiscard]] uint32_t CurrentXInputSuppressionMask() const noexcept;

    // Called once per Unity frame on the Unity main thread to latch edge states
    // (Down / Up valid for exactly one Unity frame) and advance smoothed axes.
    void BeginUnityFrame(float deltaSeconds) noexcept;

    // Unity InputManager query surface.
    [[nodiscard]] float GetAxis(const char* axisName) const noexcept;
    [[nodiscard]] float GetAxisRaw(const char* axisName) const noexcept;
    [[nodiscard]] bool GetButton(const char* buttonName) const noexcept;
    [[nodiscard]] bool GetButtonDown(const char* buttonName) const noexcept;
    [[nodiscard]] bool GetButtonUp(const char* buttonName) const noexcept;

    [[nodiscard]] bool GetMouseButton(int32_t button) const noexcept;
    [[nodiscard]] bool GetMouseButtonDown(int32_t button) const noexcept;
    [[nodiscard]] bool GetMouseButtonUp(int32_t button) const noexcept;

    [[nodiscard]] bool GetKey(int32_t unityKeyCode) const noexcept;
    [[nodiscard]] bool GetKeyDown(int32_t unityKeyCode) const noexcept;
    [[nodiscard]] bool GetKeyUp(int32_t unityKeyCode) const noexcept;

    // Physical-input merging helpers (preserves keyboard/mouse/gamepad alongside VR).
    // Down/Up edges are derived strictly from transitions in the combined held state
    // so overlapping physical + VR presses/releases never emit spurious Down or Held+Up.
    [[nodiscard]] float MergeAxis(float physicalValue, const char* axisName) const noexcept;
    [[nodiscard]] float MergeAxisRaw(float physicalValue, const char* axisName) const noexcept;
    [[nodiscard]] MergedDigitalState MergeButtonState(
        bool physicalHeld, bool physicalDown, bool physicalUp, const char* buttonName) const noexcept;
    [[nodiscard]] MergedDigitalState MergeMouseButtonState(
        bool physicalHeld, bool physicalDown, bool physicalUp, int32_t button) const noexcept;
    [[nodiscard]] MergedDigitalState MergeKeyState(
        bool physicalHeld, bool physicalDown, bool physicalUp, int32_t unityKeyCode) const noexcept;

private:
    enum AxisSlot : size_t {
        AxisHorizontal = 0,
        AxisVertical,
        AxisMouseX,
        AxisMouseY,
        AxisRightStickX,
        AxisRightStickY,
        AxisCount,
    };

    enum ButtonSlot : size_t {
        BtnFire1 = 0,
        BtnFire2,
        BtnJump,
        BtnSubmit,
        BtnCancel,
        BtnCrouch,
        BtnSprint,
        BtnInteract,
        BtnReload,
        BtnCount,
    };

    enum KeySlot : size_t {
        KSlotW = 0,
        KSlotS,
        KSlotA,
        KSlotD,
        KSlotSpace,
        KSlotCtrl,
        KSlotShift,
        KSlotE,
        KSlotR,
        KSlotEsc,
        KSlotCount,
    };

    static int ResolveAxisSlot(const char* name) noexcept;
    static int ResolveButtonSlot(const char* name) noexcept;
    static int ResolveKeySlot(int32_t keyCode) noexcept;
    static float ApplyDeadzone(float value, float deadzone) noexcept;
    static float StepSmoothedAxis(float current, float target, float dt, float sensitivity, float gravity) noexcept;

    mutable std::mutex mutex_;
    UnityInputFallbackConfig config_{};
    VrControllerPairState vrState_{};
    SixDofAttachmentOwnership ownership_{};

    // Frame-latched state (read on Unity main thread between BeginUnityFrame calls).
    std::array<float, AxisCount> rawAxes_{};
    std::array<float, AxisCount> smoothAxes_{};

    std::array<bool, ButtonSlot::BtnCount> btnPrev_{};
    std::array<bool, ButtonSlot::BtnCount> btnCurr_{};

    std::array<bool, 3> mousePrev_{};
    std::array<bool, 3> mouseCurr_{};

    std::array<bool, KeySlot::KSlotCount> keyPrev_{};
    std::array<bool, KeySlot::KSlotCount> keyCurr_{};
};

} // namespace ugevr::input
