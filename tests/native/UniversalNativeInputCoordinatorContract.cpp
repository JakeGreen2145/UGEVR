#include "../../src/UniversalNativeInputCoordinator.h"
#include <atomic>
#include <cstdio>
#include <cstdlib>
#include <thread>

using namespace ugevr::input;

namespace {

void Check(bool cond, const char* msg) {
    if (!cond) {
        std::fprintf(stderr, "FAIL: %s\n", msg);
        std::exit(1);
    }
}

DWORD WINAPI PhysicalPad(DWORD, XINPUT_STATE* state) {
    *state = {};
    state->Gamepad = {XINPUT_GAMEPAD_B | XINPUT_GAMEPAD_RIGHT_SHOULDER, 145, 61, -2500, 300, 16000, -900};
    return ERROR_SUCCESS;
}

void TestSimultaneousInput() {
    UniversalNativeInputCoordinator coord({}, RealXInputDispatch{PhysicalPad});
    VrControllerPairState vr{};
    vr.left.connected = vr.right.connected = true;
    vr.left.thumbstickX = vr.right.trigger = vr.right.grip = 1;
    vr.right.thumbstickX = .01f;
    vr.right.primaryButton = true;
    coord.UpdateVrControllers(vr, .016f);
    XINPUT_STATE state{};
    auto& pad = state.Gamepad;
    Check(coord.XInput().GetState(0, &state) == ERROR_SUCCESS &&
          pad.sThumbLX == 32767 && pad.sThumbLY == 0 && pad.sThumbRX == 16000 && pad.sThumbRY == -900 &&
          pad.bLeftTrigger == 145 && pad.bRightTrigger == 255 &&
          (pad.wButtons & (XINPUT_GAMEPAD_A | XINPUT_GAMEPAD_B)) == (XINPUT_GAMEPAD_A | XINPUT_GAMEPAD_B),
          "Default merge ignores idle drift on either device and combines buttons and triggers");
    SixDofAttachmentOwnership owned{};
    owned.rightHandAttached = owned.managedRightTrigger = owned.managedRightGrip = true;
    coord.SetSixDofOwnership(owned);
    Check(coord.XInput().GetState(0, &state) == ERROR_SUCCESS && pad.bRightTrigger == 61 &&
          (pad.wButtons & XINPUT_GAMEPAD_RIGHT_SHOULDER) && (pad.wButtons & XINPUT_GAMEPAD_A),
          "Hand ownership suppresses only synthesized controls");
    owned = {};
    owned.uiPointerActive = true;
    vr.right.thumbstickX = -1;
    coord.UpdateVrControllers(vr, .016f);
    coord.SetSixDofOwnership(owned);
    Check(coord.XInput().GetState(0, &state) == ERROR_SUCCESS && pad.bRightTrigger == 61 &&
          pad.sThumbRX == 16000 && pad.sThumbLX == 32767, "Pointer leaves physical look and trigger intact");
    coord.UpdateVrControllers({}, .016f);
    Check(coord.XInput().GetState(0, &state) == ERROR_SUCCESS && pad.sThumbLX == -2500 &&
          !(pad.wButtons & XINPUT_GAMEPAD_A), "Disconnect returns untouched physical state");
    Check(coord.XInput().ReadTarget(0, &state) == ERROR_SUCCESS &&
          coord.XInput().ReadTarget(1, &state) == ERROR_DEVICE_NOT_CONNECTED, "Adapter reads only the target slot");
    coord.Reset();
    Check(coord.XInput().ReadTarget(0, &state) == ERROR_DEVICE_NOT_CONNECTED &&
          coord.XInput().GetState(0, &state) == ERROR_SUCCESS, "Reset revokes adapter reads but leaves physical input intact");
}

void TestRoutingProfilesAndProfileSwitching() {
    UniversalInputConfig cfg{};
    cfg.profile = UniversalInputRoutingProfile::GamepadFirst;
    UniversalNativeInputCoordinator coord(cfg);

    VrControllerPairState vr{};
    vr.left.connected = true;
    vr.left.thumbstickY = 1.0f;
    vr.right.connected = true;
    vr.right.trigger = 1.0f;
    vr.right.primaryButton = true;
    coord.UpdateVrControllers(vr, 0.016f);
    coord.BeginUnityFrame(0.016f);

    // 1. GamepadFirst: XInput + Unity active, RawInput disabled (no double-input!).
    XINPUT_STATE xst{};
    Check(coord.XInput().GetState(0, &xst) == ERROR_SUCCESS && xst.Gamepad.bRightTrigger == 255,
          "GamepadFirst activates XInput");
    Check(!coord.RawInput().IsVirtualKeyHeld('W') && coord.RawInput().PendingEventCount() == 0,
          "GamepadFirst keeps RawInput disabled");
    Check(coord.UnityInput().GetButton("Fire1"), "GamepadFirst keeps Unity InputManager active");

    // Start XInput rumble, then switch to KeyboardMouseOnly -> XInput disables & clears haptics, RawInput activates!
    XINPUT_VIBRATION vib{50000, 50000};
    Check(coord.XInput().SetState(0, &vib) == ERROR_SUCCESS && coord.Diagnostics().latestHaptics.active,
          "XInput rumble active in GamepadFirst");

    coord.SetRoutingProfile(UniversalInputRoutingProfile::KeyboardMouseOnly);
    Check(!coord.Diagnostics().latestHaptics.active, "Switching to KeyboardMouseOnly clears XInput haptics");
    Check(coord.XInput().GetState(0, &xst) == ERROR_DEVICE_NOT_CONNECTED, "KeyboardMouseOnly disables XInput");

    coord.UpdateVrControllers(vr, 0.016f);
    Check(coord.RawInput().IsVirtualKeyHeld('W') && coord.RawInput().IsMouseButtonHeld(false),
          "KeyboardMouseOnly activates RawInput W and LMB");

    // Drain press events, then switch to Disabled -> must emit RawInput release events (zero stuck keys/buttons)!
    while (HRAWINPUT h = coord.RawInput().PopSyntheticHandle()) {
        RAWINPUT ri{};
        UINT sz = sizeof(ri);
        Check(coord.RawInput().GetRawInputData(h, RID_INPUT, &ri, &sz, sizeof(RAWINPUTHEADER)) == sizeof(ri), "Drain press");
    }

    coord.SetRoutingProfile(UniversalInputRoutingProfile::Disabled);
    Check(!coord.RawInput().IsVirtualKeyHeld('W') && !coord.RawInput().IsMouseButtonHeld(false),
          "Disabled profile releases held RawInput W and LMB");
    bool sawWUp = false, sawLmbUp = false;
    while (HRAWINPUT h = coord.RawInput().PopSyntheticHandle()) {
        RAWINPUT ri{};
        UINT sz = sizeof(ri);
        Check(coord.RawInput().GetRawInputData(h, RID_INPUT, &ri, &sz, sizeof(RAWINPUTHEADER)) == sizeof(ri), "Drain release");
        if (ri.header.dwType == RIM_TYPEKEYBOARD && ri.data.keyboard.VKey == 'W' && (ri.data.keyboard.Flags & RI_KEY_BREAK))
            sawWUp = true;
        if (ri.header.dwType == RIM_TYPEMOUSE && (ri.data.mouse.usButtonFlags & RI_MOUSE_LEFT_BUTTON_UP))
            sawLmbUp = true;
    }
    Check(sawWUp && sawLmbUp, "Switching to Disabled emits clean W and LMB release events");

    coord.BeginUnityFrame(0.016f);
    Check(!coord.UnityInput().GetButton("Fire1") && coord.UnityInput().GetButtonUp("Fire1"),
          "Switching to Disabled emits clean Unity Fire1 Up edge");
}

void TestSynchronizedSixDofArbitrationAcrossAllThreeBackends() {
    UniversalInputConfig cfg{};
    cfg.profile = UniversalInputRoutingProfile::HybridAll;
    UniversalNativeInputCoordinator coord(cfg);

    VrControllerPairState vr{};
    vr.left.connected = true;
    vr.left.thumbstickY = 1.0f;
    vr.right.connected = true;
    vr.right.trigger = 1.0f;
    vr.right.grip = 1.0f;
    coord.UpdateVrControllers(vr, 0.016f);
    coord.BeginUnityFrame(0.016f);

    XINPUT_STATE xst{};
    Check(coord.XInput().GetState(0, &xst) == ERROR_SUCCESS && xst.Gamepad.bRightTrigger == 255,
          "HybridAll XInput right trigger active");
    Check(coord.RawInput().IsMouseButtonHeld(false), "HybridAll RawInput LMB active");
    Check(coord.UnityInput().GetButton("Fire1"), "HybridAll Unity Fire1 active");

    // Managed 6DOF weapon takes ownership of right hand trigger + grip -> ALL 3 backends suppress cleanly!
    SixDofAttachmentOwnership own{};
    own.rightHandAttached = true;
    own.managedRightTrigger = true;
    own.managedRightGrip = true;
    coord.SetSixDofOwnership(own);

    const auto diag = coord.Diagnostics();
    Check((diag.activeXInputSuppressionMask & (SuppressRightTrigger | SuppressRightGrip)) ==
          (SuppressRightTrigger | SuppressRightGrip), "Diagnostics report XInput suppression");
    Check((diag.activeRawInputSuppressionMask & RawSuppressMouseButtons) != 0,
          "Diagnostics report RawInput mouse-button suppression");

    Check(coord.XInput().GetState(0, &xst) == ERROR_SUCCESS &&
          xst.Gamepad.bRightTrigger == 0 &&
          (xst.Gamepad.wButtons & XINPUT_GAMEPAD_RIGHT_SHOULDER) == 0 &&
          xst.Gamepad.sThumbLY > 20000,
          "XInput suppresses right trigger+grip while keeping locomotion");
    Check(!coord.RawInput().IsMouseButtonHeld(false) && coord.RawInput().IsVirtualKeyHeld('W'),
          "RawInput suppresses LMB while keeping W locomotion");

    coord.BeginUnityFrame(0.016f);
    Check(!coord.UnityInput().GetButton("Fire1") && coord.UnityInput().GetButtonUp("Fire1") &&
          coord.UnityInput().GetAxisRaw("Vertical") > 0.9f,
          "Unity suppresses Fire1 with clean Up edge while keeping Vertical locomotion");
}

void TestConcurrentRoutingOwnershipAndFrameLatchSerialization() {
    UniversalInputConfig cfg{};
    cfg.profile = UniversalInputRoutingProfile::Disabled;
    UniversalNativeInputCoordinator coord(cfg);

    VrControllerPairState vr{};
    vr.left.connected = true;
    vr.left.thumbstickY = 1.0f;
    vr.right.connected = true;
    vr.right.trigger = 1.0f;

    std::atomic<bool> stop{false};
    std::atomic<bool> sawInvariantViolation{false};

    // Thread A rapidly switches between (Disabled, no ownership) and
    // (GamepadFirst + managedRightTrigger). In BOTH configurations, Fire1 MUST
    // NEVER be true (Disabled turns Unity off; GamepadFirst+managedRightTrigger suppresses Fire1).
    // If BeginUnityFrame could run between ApplyEffectiveConfigsLocked's Configure()
    // and SetSixDofOwnership(), it would momentarily see enabled=true with managedRightTrigger=false
    // and latch Fire1=true!
    std::thread configThread([&]() {
        for (int i = 0; i < 4000; ++i) {
            UniversalInputConfig disabledCfg{};
            disabledCfg.profile = UniversalInputRoutingProfile::Disabled;
            coord.Configure(disabledCfg);
            coord.SetSixDofOwnership(SixDofAttachmentOwnership{});

            SixDofAttachmentOwnership armed{};
            armed.rightHandAttached = true;
            armed.managedRightTrigger = true;
            coord.SetSixDofOwnership(armed);
            coord.SetRoutingProfile(UniversalInputRoutingProfile::GamepadFirst);
        }
        stop.store(true, std::memory_order_release);
    });

    while (!stop.load(std::memory_order_acquire)) {
        coord.UpdateVrControllers(vr, 0.016f);
        coord.BeginUnityFrame(0.016f);
        if (coord.UnityInput().GetButton("Fire1")) {
            sawInvariantViolation.store(true, std::memory_order_relaxed);
            break;
        }
    }

    configThread.join();
    Check(!sawInvariantViolation.load(),
          "BeginUnityFrame never observed torn config/ownership state under concurrent switches");
}

void TestRawInputMidSessionReEnableSeedsHeldStateWithoutStaleLookMotion() {
    UniversalInputConfig cfg{};
    cfg.profile = UniversalInputRoutingProfile::GamepadFirst;
    cfg.rawInput.turnMode = RawInputTurnMode::Snap;
    cfg.rawInput.snapTurnDots = 120;
    UniversalNativeInputCoordinator coord(cfg);

    // Hold W (left stick Y), LMB (right trigger), and right-stick snap while RawInput is disabled.
    VrControllerPairState vr{};
    vr.left.connected = true;
    vr.left.thumbstickY = 1.0f;
    vr.right.connected = true;
    vr.right.trigger = 1.0f;
    vr.right.thumbstickX = 1.0f;
    coord.UpdateVrControllers(vr, 0.016f);
    Check(!coord.RawInput().IsVirtualKeyHeld('W') && !coord.RawInput().IsMouseButtonHeld(false),
          "RawInput remains neutral while disabled in GamepadFirst");

    // Switch to KeyboardMouseOnly BEFORE another UpdateVrControllers() call.
    coord.SetRoutingProfile(UniversalInputRoutingProfile::KeyboardMouseOnly);
    Check(coord.RawInput().IsVirtualKeyHeld('W') && coord.RawInput().IsMouseButtonHeld(false),
          "RawInput held keys and mouse buttons seed immediately on mid-session re-enable");

    // Verify seeded mouse event has LMB down and zero stale look delta.
    bool sawLmbDown = false;
    bool sawMouseDelta = false;
    while (HRAWINPUT h = coord.RawInput().PopSyntheticHandle()) {
        RAWINPUT ri{};
        UINT sz = sizeof(ri);
        Check(coord.RawInput().GetRawInputData(h, RID_INPUT, &ri, &sz, sizeof(RAWINPUTHEADER)) == sizeof(RAWINPUT),
              "Read seeded RawInput event");
        if (ri.header.dwType == RIM_TYPEMOUSE) {
            if ((ri.data.mouse.usButtonFlags & RI_MOUSE_LEFT_BUTTON_DOWN) != 0) sawLmbDown = true;
            if (ri.data.mouse.lLastX != 0 || ri.data.mouse.lLastY != 0) sawMouseDelta = true;
        }
    }
    Check(sawLmbDown && !sawMouseDelta,
          "Mid-session RawInput re-enable seeds LMB down without replaying stale mouse look motion");
}

} // namespace

int main() {
    TestSimultaneousInput();
    TestRoutingProfilesAndProfileSwitching();
    TestSynchronizedSixDofArbitrationAcrossAllThreeBackends();
    TestConcurrentRoutingOwnershipAndFrameLatchSerialization();
    TestRawInputMidSessionReEnableSeedsHeldStateWithoutStaleLookMotion();
    std::printf("UniversalNativeInputCoordinatorContract: ALL PASSED\n");
    return 0;
}
