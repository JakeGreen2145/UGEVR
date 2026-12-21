#include "NativeUnityInputFallback.h"
#include <algorithm>
#include <cmath>
#include <cstring>

namespace ugevr::input {

namespace {

float Clamp(float v, float lo, float hi) noexcept {
    if (!std::isfinite(v)) return 0.0f;
    return (std::max)(lo, (std::min)(hi, v));
}

} // namespace

NativeUnityInputFallback::NativeUnityInputFallback(const UnityInputFallbackConfig& config) noexcept
    : config_(config) {}

void NativeUnityInputFallback::Configure(const UnityInputFallbackConfig& config) noexcept {
    std::lock_guard<std::mutex> lock(mutex_);
    config_ = config;
}

void NativeUnityInputFallback::UpdateVrState(const VrControllerPairState& state) noexcept {
    std::lock_guard<std::mutex> lock(mutex_);
    vrState_ = state;
}

void NativeUnityInputFallback::SetSixDofOwnership(const SixDofAttachmentOwnership& ownership) noexcept {
    std::lock_guard<std::mutex> lock(mutex_);
    ownership_ = ownership;
}

uint32_t NativeUnityInputFallback::DeriveXInputSuppressionMask(const SixDofAttachmentOwnership& o) noexcept {
    uint32_t mask = SuppressNone;
    if (o.uiPointerActive) {
        mask |= SuppressRightTrigger | SuppressRightStick;
    }
    if (o.leftHandAttached && o.managedLeftTrigger) mask |= SuppressLeftTrigger;
    if (o.leftHandAttached && o.managedLeftGrip) mask |= SuppressLeftGrip | SuppressDpadChord;
    if (o.rightHandAttached && o.managedRightTrigger) mask |= SuppressRightTrigger;
    if (o.rightHandAttached && o.managedRightGrip) mask |= SuppressRightGrip;
    return mask;
}

uint32_t NativeUnityInputFallback::CurrentXInputSuppressionMask() const noexcept {
    std::lock_guard<std::mutex> lock(mutex_);
    return DeriveXInputSuppressionMask(ownership_);
}

float NativeUnityInputFallback::ApplyDeadzone(float value, float deadzone) noexcept {
    const float v = Clamp(value, -1.0f, 1.0f);
    const float dz = Clamp(deadzone, 0.0f, 0.95f);
    const float mag = std::fabs(v);
    if (mag <= dz) return 0.0f;
    const float scaled = (mag - dz) / (1.0f - dz);
    return (v < 0.0f) ? -scaled : scaled;
}

float NativeUnityInputFallback::StepSmoothedAxis(
    float current,
    float target,
    float dt,
    float sensitivity,
    float gravity) noexcept {
    if (dt <= 0.0f) return target;
    const float rate = (std::fabs(target) > 1e-4f) ? sensitivity : gravity;
    const float maxStep = (std::max)(0.0f, rate * dt);
    const float delta = target - current;
    if (std::fabs(delta) <= maxStep) return target;
    return current + ((delta > 0.0f) ? maxStep : -maxStep);
}

int NativeUnityInputFallback::ResolveAxisSlot(const char* name) noexcept {
    if (!name) return -1;
    switch (name[0]) {
    case 'H':
        return std::strcmp(name, "Horizontal") == 0 ? AxisHorizontal : -1;
    case 'V':
        return std::strcmp(name, "Vertical") == 0 ? AxisVertical : -1;
    case 'M':
        if (std::strcmp(name, "Mouse X") == 0) return AxisMouseX;
        if (std::strcmp(name, "Mouse Y") == 0) return AxisMouseY;
        return -1;
    case 'R':
        if (std::strcmp(name, "RightStickX") == 0) return AxisRightStickX;
        if (std::strcmp(name, "RightStickY") == 0) return AxisRightStickY;
        return -1;
    case 'L':
        if (std::strcmp(name, "LookX") == 0) return AxisRightStickX;
        if (std::strcmp(name, "LookY") == 0) return AxisRightStickY;
        return -1;
    default:
        return -1;
    }
}

int NativeUnityInputFallback::ResolveButtonSlot(const char* name) noexcept {
    if (!name) return -1;
    switch (name[0]) {
    case 'F':
        if (std::strcmp(name, "Fire1") == 0) return BtnFire1;
        if (std::strcmp(name, "Fire2") == 0) return BtnFire2;
        return -1;
    case 'J':
        return std::strcmp(name, "Jump") == 0 ? BtnJump : -1;
    case 'S':
        if (std::strcmp(name, "Submit") == 0) return BtnSubmit;
        if (std::strcmp(name, "Sprint") == 0) return BtnSprint;
        return -1;
    case 'C':
        if (std::strcmp(name, "Cancel") == 0) return BtnCancel;
        if (std::strcmp(name, "Crouch") == 0) return BtnCrouch;
        return -1;
    case 'I':
        return std::strcmp(name, "Interact") == 0 ? BtnInteract : -1;
    case 'U':
        return std::strcmp(name, "Use") == 0 ? BtnInteract : -1;
    case 'R':
        return std::strcmp(name, "Reload") == 0 ? BtnReload : -1;
    default:
        return -1;
    }
}

int NativeUnityInputFallback::ResolveKeySlot(int32_t keyCode) noexcept {
    switch (keyCode) {
    case UnityKeyCode::KeyW: return KSlotW;
    case UnityKeyCode::KeyS: return KSlotS;
    case UnityKeyCode::KeyA: return KSlotA;
    case UnityKeyCode::KeyD: return KSlotD;
    case UnityKeyCode::Space: return KSlotSpace;
    case UnityKeyCode::LeftControl: return KSlotCtrl;
    case UnityKeyCode::LeftShift: return KSlotShift;
    case UnityKeyCode::KeyE: return KSlotE;
    case UnityKeyCode::KeyR: return KSlotR;
    case UnityKeyCode::Escape: return KSlotEsc;
    default: return -1;
    }
}

void NativeUnityInputFallback::BeginUnityFrame(float deltaSeconds) noexcept {
    UnityInputFallbackConfig cfg{};
    VrControllerPairState vr{};
    SixDofAttachmentOwnership own{};
    {
        std::lock_guard<std::mutex> lock(mutex_);
        cfg = config_;
        vr = vrState_;
        own = ownership_;
    }

    const float dt = (std::isfinite(deltaSeconds) && deltaSeconds > 0.0f)
        ? (std::min)(deltaSeconds, 0.25f)
        : 0.0f;

    btnPrev_ = btnCurr_;
    mousePrev_ = mouseCurr_;
    keyPrev_ = keyCurr_;

    const bool vrActive = cfg.enabled && (vr.left.connected || vr.right.connected);
    if (!vrActive) {
        rawAxes_.fill(0.0f);
        smoothAxes_.fill(0.0f);
        btnCurr_.fill(false);
        mouseCurr_.fill(false);
        keyCurr_.fill(false);
        return;
    }

    const float lx = vr.left.connected ? ApplyDeadzone(vr.left.thumbstickX, cfg.stickDeadzone) : 0.0f;
    const float ly = vr.left.connected ? ApplyDeadzone(vr.left.thumbstickY, cfg.stickDeadzone) : 0.0f;
    const bool suppressLook = own.uiPointerActive;
    const float rx = (vr.right.connected && !suppressLook)
        ? ApplyDeadzone(vr.right.thumbstickX, cfg.stickDeadzone)
        : 0.0f;
    const float ry = (vr.right.connected && !suppressLook)
        ? ApplyDeadzone(cfg.invertPitch ? -vr.right.thumbstickY : vr.right.thumbstickY, cfg.stickDeadzone)
        : 0.0f;

    rawAxes_[AxisHorizontal] = lx;
    rawAxes_[AxisVertical] = ly;
    rawAxes_[AxisRightStickX] = rx;
    rawAxes_[AxisRightStickY] = ry;
    rawAxes_[AxisMouseX] = rx * cfg.mouseLookScale;
    rawAxes_[AxisMouseY] = cfg.enablePitchLook ? (ry * cfg.mouseLookScale) : 0.0f;

    smoothAxes_[AxisHorizontal] = StepSmoothedAxis(smoothAxes_[AxisHorizontal], lx, dt, cfg.axisSensitivity, cfg.axisGravity);
    smoothAxes_[AxisVertical] = StepSmoothedAxis(smoothAxes_[AxisVertical], ly, dt, cfg.axisSensitivity, cfg.axisGravity);
    smoothAxes_[AxisRightStickX] = StepSmoothedAxis(smoothAxes_[AxisRightStickX], rx, dt, cfg.axisSensitivity, cfg.axisGravity);
    smoothAxes_[AxisRightStickY] = StepSmoothedAxis(smoothAxes_[AxisRightStickY], ry, dt, cfg.axisSensitivity, cfg.axisGravity);
    smoothAxes_[AxisMouseX] = rawAxes_[AxisMouseX];
    smoothAxes_[AxisMouseY] = rawAxes_[AxisMouseY];

    const bool suppressFire1 = own.uiPointerActive || (own.rightHandAttached && own.managedRightTrigger);
    const bool suppressFire2 = own.leftHandAttached && own.managedLeftTrigger;

    const bool fire1 = !suppressFire1 && vr.right.connected && vr.right.trigger >= cfg.triggerDigitalThreshold;
    const bool fire2 = !suppressFire2 && vr.left.connected && vr.left.trigger >= cfg.triggerDigitalThreshold;

    btnCurr_[BtnFire1] = fire1;
    btnCurr_[BtnFire2] = fire2;
    btnCurr_[BtnJump] = vr.right.connected && vr.right.primaryButton;
    btnCurr_[BtnSubmit] = (vr.right.connected && vr.right.primaryButton) || fire1;
    btnCurr_[BtnCancel] = (vr.right.connected && vr.right.secondaryButton) || (vr.left.connected && vr.left.menuButton);
    btnCurr_[BtnCrouch] = vr.right.connected && vr.right.secondaryButton;
    btnCurr_[BtnSprint] = vr.left.connected && vr.left.thumbstickClick;
    btnCurr_[BtnInteract] = vr.left.connected && vr.left.primaryButton;
    btnCurr_[BtnReload] = vr.left.connected && vr.left.secondaryButton;

    mouseCurr_[0] = fire1;
    mouseCurr_[1] = fire2;
    mouseCurr_[2] = vr.right.connected && vr.right.thumbstickClick;

    keyCurr_[KSlotW] = ly >= 0.35f;
    keyCurr_[KSlotS] = ly <= -0.35f;
    keyCurr_[KSlotA] = lx <= -0.35f;
    keyCurr_[KSlotD] = lx >= 0.35f;
    keyCurr_[KSlotSpace] = btnCurr_[BtnJump];
    keyCurr_[KSlotCtrl] = btnCurr_[BtnCrouch];
    keyCurr_[KSlotShift] = btnCurr_[BtnSprint];
    keyCurr_[KSlotE] = btnCurr_[BtnInteract];
    keyCurr_[KSlotR] = btnCurr_[BtnReload];
    keyCurr_[KSlotEsc] = vr.left.connected && vr.left.menuButton;
}

float NativeUnityInputFallback::GetAxis(const char* axisName) const noexcept {
    const int slot = ResolveAxisSlot(axisName);
    return slot >= 0 ? smoothAxes_[static_cast<size_t>(slot)] : 0.0f;
}

float NativeUnityInputFallback::GetAxisRaw(const char* axisName) const noexcept {
    const int slot = ResolveAxisSlot(axisName);
    return slot >= 0 ? rawAxes_[static_cast<size_t>(slot)] : 0.0f;
}

bool NativeUnityInputFallback::GetButton(const char* buttonName) const noexcept {
    const int slot = ResolveButtonSlot(buttonName);
    return slot >= 0 ? btnCurr_[static_cast<size_t>(slot)] : false;
}

bool NativeUnityInputFallback::GetButtonDown(const char* buttonName) const noexcept {
    const int slot = ResolveButtonSlot(buttonName);
    if (slot < 0) return false;
    const auto i = static_cast<size_t>(slot);
    return btnCurr_[i] && !btnPrev_[i];
}

bool NativeUnityInputFallback::GetButtonUp(const char* buttonName) const noexcept {
    const int slot = ResolveButtonSlot(buttonName);
    if (slot < 0) return false;
    const auto i = static_cast<size_t>(slot);
    return !btnCurr_[i] && btnPrev_[i];
}

bool NativeUnityInputFallback::GetMouseButton(int32_t button) const noexcept {
    if (button < 0 || button >= 3) return false;
    return mouseCurr_[static_cast<size_t>(button)];
}

bool NativeUnityInputFallback::GetMouseButtonDown(int32_t button) const noexcept {
    if (button < 0 || button >= 3) return false;
    const auto i = static_cast<size_t>(button);
    return mouseCurr_[i] && !mousePrev_[i];
}

bool NativeUnityInputFallback::GetMouseButtonUp(int32_t button) const noexcept {
    if (button < 0 || button >= 3) return false;
    const auto i = static_cast<size_t>(button);
    return !mouseCurr_[i] && mousePrev_[i];
}

bool NativeUnityInputFallback::GetKey(int32_t unityKeyCode) const noexcept {
    if (unityKeyCode >= UnityKeyCode::Mouse0 && unityKeyCode <= UnityKeyCode::Mouse2) {
        return GetMouseButton(unityKeyCode - UnityKeyCode::Mouse0);
    }
    const int slot = ResolveKeySlot(unityKeyCode);
    return slot >= 0 ? keyCurr_[static_cast<size_t>(slot)] : false;
}

bool NativeUnityInputFallback::GetKeyDown(int32_t unityKeyCode) const noexcept {
    if (unityKeyCode >= UnityKeyCode::Mouse0 && unityKeyCode <= UnityKeyCode::Mouse2) {
        return GetMouseButtonDown(unityKeyCode - UnityKeyCode::Mouse0);
    }
    const int slot = ResolveKeySlot(unityKeyCode);
    if (slot < 0) return false;
    const auto i = static_cast<size_t>(slot);
    return keyCurr_[i] && !keyPrev_[i];
}

bool NativeUnityInputFallback::GetKeyUp(int32_t unityKeyCode) const noexcept {
    if (unityKeyCode >= UnityKeyCode::Mouse0 && unityKeyCode <= UnityKeyCode::Mouse2) {
        return GetMouseButtonUp(unityKeyCode - UnityKeyCode::Mouse0);
    }
    const int slot = ResolveKeySlot(unityKeyCode);
    if (slot < 0) return false;
    const auto i = static_cast<size_t>(slot);
    return !keyCurr_[i] && keyPrev_[i];
}

float NativeUnityInputFallback::MergeAxis(float physicalValue, const char* axisName) const noexcept {
    const int slot = ResolveAxisSlot(axisName);
    const float vrVal = slot >= 0 ? smoothAxes_[static_cast<size_t>(slot)] : 0.0f;
    if (slot == AxisMouseX || slot == AxisMouseY) {
        return physicalValue + vrVal;
    }
    return Clamp(physicalValue + vrVal, -1.0f, 1.0f);
}

float NativeUnityInputFallback::MergeAxisRaw(float physicalValue, const char* axisName) const noexcept {
    const int slot = ResolveAxisSlot(axisName);
    const float vrVal = slot >= 0 ? rawAxes_[static_cast<size_t>(slot)] : 0.0f;
    if (slot == AxisMouseX || slot == AxisMouseY) {
        return physicalValue + vrVal;
    }
    return Clamp(physicalValue + vrVal, -1.0f, 1.0f);
}

namespace {

MergedDigitalState CombineDigitalStates(
    bool physicalHeld,
    bool physicalDown,
    bool physicalUp,
    bool vrHeld,
    bool vrPrevHeld) noexcept {
    // When VR contributes neither current nor previous held state (including all
    // unmapped controls), pass physical flags through unchanged so same-frame
    // physical press-and-release taps preserve both Down and Up.
    if (!vrHeld && !vrPrevHeld) {
        return MergedDigitalState{physicalHeld, physicalDown, physicalUp};
    }
    // Reconstruct previous physical held state from Unity's current frame edge flags.
    const bool physicalPrevHeld = (physicalHeld && !physicalDown) || (!physicalHeld && physicalUp);
    const bool combinedHeld = physicalHeld || vrHeld;
    const bool combinedPrevHeld = physicalPrevHeld || vrPrevHeld;
    return MergedDigitalState{
        combinedHeld,
        combinedHeld && !combinedPrevHeld,
        !combinedHeld && combinedPrevHeld,
    };
}

} // namespace

MergedDigitalState NativeUnityInputFallback::MergeButtonState(
    bool physicalHeld,
    bool physicalDown,
    bool physicalUp,
    const char* buttonName) const noexcept {
    const int slot = ResolveButtonSlot(buttonName);
    if (slot < 0) {
        return CombineDigitalStates(physicalHeld, physicalDown, physicalUp, false, false);
    }
    const auto i = static_cast<size_t>(slot);
    return CombineDigitalStates(physicalHeld, physicalDown, physicalUp, btnCurr_[i], btnPrev_[i]);
}

MergedDigitalState NativeUnityInputFallback::MergeMouseButtonState(
    bool physicalHeld,
    bool physicalDown,
    bool physicalUp,
    int32_t button) const noexcept {
    if (button < 0 || button >= 3) {
        return CombineDigitalStates(physicalHeld, physicalDown, physicalUp, false, false);
    }
    const auto i = static_cast<size_t>(button);
    return CombineDigitalStates(physicalHeld, physicalDown, physicalUp, mouseCurr_[i], mousePrev_[i]);
}

MergedDigitalState NativeUnityInputFallback::MergeKeyState(
    bool physicalHeld,
    bool physicalDown,
    bool physicalUp,
    int32_t unityKeyCode) const noexcept {
    if (unityKeyCode >= UnityKeyCode::Mouse0 && unityKeyCode <= UnityKeyCode::Mouse2) {
        return MergeMouseButtonState(physicalHeld, physicalDown, physicalUp, unityKeyCode - UnityKeyCode::Mouse0);
    }
    const int slot = ResolveKeySlot(unityKeyCode);
    if (slot < 0) {
        return CombineDigitalStates(physicalHeld, physicalDown, physicalUp, false, false);
    }
    const auto i = static_cast<size_t>(slot);
    return CombineDigitalStates(physicalHeld, physicalDown, physicalUp, keyCurr_[i], keyPrev_[i]);
}

} // namespace ugevr::input
