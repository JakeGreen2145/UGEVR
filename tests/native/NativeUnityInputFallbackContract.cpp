#include "../../src/NativeUnityInputFallback.h"
#include <cmath>
#include <cstdio>
#include <cstdlib>

using namespace ugevr::input;

namespace {

void Check(bool cond, const char* msg) {
    if (!cond) {
        std::fprintf(stderr, "FAIL: %s\n", msg);
        std::exit(1);
    }
}

void TestUnityFrameEdgesAndSmoothedAxes() {
    UnityInputFallbackConfig cfg{};
    cfg.stickDeadzone = 0.0f;
    cfg.axisSensitivity = 5.0f;
    cfg.axisGravity = 5.0f;
    NativeUnityInputFallback unity(cfg);

    VrControllerPairState vr{};
    vr.left.connected = true;
    vr.left.thumbstickY = 1.0f;
    vr.right.connected = true;
    vr.right.primaryButton = true; // Jump / Space
    vr.right.trigger = 0.9f;       // Fire1 / Mouse0
    unity.UpdateVrState(vr);

    // Frame 1: Down edges fire for exactly 1 frame; smoothed axis ramps by sensitivity * dt (0.5).
    unity.BeginUnityFrame(0.1f);
    Check(std::fabs(unity.GetAxisRaw("Vertical") - 1.0f) < 1e-4f, "Raw Vertical == 1.0");
    Check(std::fabs(unity.GetAxis("Vertical") - 0.5f) < 1e-4f, "Smoothed Vertical ramped to 0.5");
    Check(unity.GetButton("Jump") && unity.GetButtonDown("Jump") && !unity.GetButtonUp("Jump"), "Jump Down on frame 1");
    Check(unity.GetKey(UnityKeyCode::Space) && unity.GetKeyDown(UnityKeyCode::Space), "Space KeyDown on frame 1");
    Check(unity.GetMouseButton(0) && unity.GetMouseButtonDown(0), "Mouse0 Down on frame 1");
    Check(unity.GetKey(UnityKeyCode::Mouse0) && unity.GetKeyDown(UnityKeyCode::Mouse0), "KeyCode.Mouse0 Down on frame 1");

    // Frame 2: Held steady -> Down must be FALSE, held remains TRUE, smoothed axis reaches 1.0.
    unity.BeginUnityFrame(0.1f);
    Check(std::fabs(unity.GetAxis("Vertical") - 1.0f) < 1e-4f, "Smoothed Vertical reached 1.0");
    Check(unity.GetButton("Jump") && !unity.GetButtonDown("Jump") && !unity.GetButtonUp("Jump"), "Jump held without Down on frame 2");
    Check(unity.GetMouseButton(0) && !unity.GetMouseButtonDown(0), "Mouse0 held without Down on frame 2");

    // Frame 3: Release Jump & Fire1 -> Up fires for exactly 1 frame.
    vr.right.primaryButton = false;
    vr.right.trigger = 0.0f;
    unity.UpdateVrState(vr);
    unity.BeginUnityFrame(0.1f);
    Check(!unity.GetButton("Jump") && !unity.GetButtonDown("Jump") && unity.GetButtonUp("Jump"), "Jump Up on frame 3");
    Check(!unity.GetMouseButton(0) && unity.GetMouseButtonUp(0), "Mouse0 Up on frame 3");

    // Frame 4: Steady released -> Up must be FALSE.
    unity.BeginUnityFrame(0.1f);
    Check(!unity.GetButtonUp("Jump") && !unity.GetMouseButtonUp(0), "Up edges clear after 1 frame");
}

void TestSixDofArbitrationAndXInputSync() {
    NativeUnityInputFallback unity;

    VrControllerPairState vr{};
    vr.left.connected = true;
    vr.left.thumbstickX = 0.8f;
    vr.right.connected = true;
    vr.right.trigger = 1.0f;
    vr.right.thumbstickX = 0.5f;
    unity.UpdateVrState(vr);
    unity.BeginUnityFrame(0.016f);
    Check(unity.GetButton("Fire1") && unity.GetMouseButton(0), "Fire1 active before 6DOF weapon ownership");

    // Managed 6DOF weapon claims right hand trigger -> suppresses Fire1/Mouse0 with clean 1-frame Up edge,
    // AND derives matching SuppressRightTrigger for NativeXInputFallback!
    SixDofAttachmentOwnership own{};
    own.rightHandAttached = true;
    own.managedRightTrigger = true;
    own.managedRightGrip = true;
    unity.SetSixDofOwnership(own);

    const uint32_t xinputMask = unity.CurrentXInputSuppressionMask();
    Check((xinputMask & (SuppressRightTrigger | SuppressRightGrip)) == (SuppressRightTrigger | SuppressRightGrip),
          "Derived XInput suppression matches 6DOF right-hand ownership");
    Check((xinputMask & SuppressLeftStick) == 0, "Left locomotion stick not suppressed");

    unity.BeginUnityFrame(0.016f);
    Check(!unity.GetButton("Fire1") && unity.GetButtonUp("Fire1"), "6DOF weapon ownership emits clean Fire1 Up edge");
    Check(!unity.GetMouseButton(0) && unity.GetMouseButtonUp(0), "6DOF weapon ownership emits clean Mouse0 Up edge");
    Check(unity.GetAxisRaw("Horizontal") > 0.5f, "Locomotion axis stays active alongside 6DOF weapon");
}

void TestDisconnectReleaseAndPhysicalMerging() {
    NativeUnityInputFallback unity;

    VrControllerPairState vr{};
    vr.left.connected = true;
    vr.left.thumbstickY = 1.0f;
    vr.left.primaryButton = true; // Interact / E
    unity.UpdateVrState(vr);
    unity.BeginUnityFrame(0.2f);
    Check(unity.GetButton("Interact") && unity.GetKey(UnityKeyCode::KeyE), "Interact/E held");

    // Physical merging combines physical input with VR fallback cleanly.
    auto physOnlyJump = unity.MergeButtonState(true, true, false, "Jump");
    Check(physOnlyJump.held && physOnlyJump.down && !physOnlyJump.up, "Physical Jump Down preserved when VR Jump not pressed");
    Check(std::fabs(unity.MergeAxis(-0.5f, "Vertical") - 0.5f) < 1e-3f, "Physical + VR axis merged cleanly");

    // Same-frame physical press-and-release tap (held=false, down=true, up=true) must pass
    // through untouched when VR is idle, for both mapped and unmapped controls!
    auto sameFrameMappedTap = unity.MergeButtonState(false, true, true, "Jump");
    Check(!sameFrameMappedTap.held && sameFrameMappedTap.down && sameFrameMappedTap.up,
          "Same-frame physical tap preserves Down+Up on mapped button when VR idle");
    auto sameFrameUnmappedKeyTap = unity.MergeKeyState(false, true, true, 122); // KeyCode.Z (unmapped)
    Check(!sameFrameUnmappedKeyTap.held && sameFrameUnmappedKeyTap.down && sameFrameUnmappedKeyTap.up,
          "Same-frame physical tap preserves Down+Up on unmapped key");
    auto sameFrameMouseTap = unity.MergeMouseButtonState(false, true, true, 2);
    Check(!sameFrameMouseTap.held && sameFrameMouseTap.down && sameFrameMouseTap.up,
          "Same-frame physical tap preserves Down+Up on mouse button when VR idle");

    // Overlap direction 1: Physical Jump is already held (held=true, down=false, up=false),
    // VR presses Jump -> merged MUST stay held without emitting a spurious extra Down!
    vr.right.connected = true;
    vr.right.primaryButton = true; // VR Jump pressed
    vr.right.trigger = 1.0f;       // VR Mouse0 pressed
    unity.UpdateVrState(vr);
    unity.BeginUnityFrame(0.016f);
    auto overlapPressBtn = unity.MergeButtonState(true, false, false, "Jump");
    Check(overlapPressBtn.held && !overlapPressBtn.down && !overlapPressBtn.up,
          "VR press while physical held does not emit spurious ButtonDown");
    auto overlapPressKey = unity.MergeKeyState(true, false, false, UnityKeyCode::Space);
    Check(overlapPressKey.held && !overlapPressKey.down && !overlapPressKey.up,
          "VR press while physical key held does not emit spurious KeyDown");
    auto overlapPressMouse = unity.MergeMouseButtonState(true, false, false, 0);
    Check(overlapPressMouse.held && !overlapPressMouse.down && !overlapPressMouse.up,
          "VR press while physical mouse held does not emit spurious MouseButtonDown");

    // Overlap direction 2: Physical stays held while VR releases Jump/Space/Mouse0 ->
    // merged MUST remain held=true and MUST NOT emit Up!
    vr.right.primaryButton = false;
    vr.right.trigger = 0.0f;
    unity.UpdateVrState(vr);
    unity.BeginUnityFrame(0.016f);
    auto overlapRelBtn = unity.MergeButtonState(true, false, false, "Jump");
    Check(overlapRelBtn.held && !overlapRelBtn.down && !overlapRelBtn.up,
          "VR release while physical held does not emit contradictory Held+Up");
    auto overlapRelKey = unity.MergeKeyState(true, false, false, UnityKeyCode::Space);
    Check(overlapRelKey.held && !overlapRelKey.down && !overlapRelKey.up,
          "VR key release while physical held does not emit contradictory Key+KeyUp");
    auto overlapRelMouse = unity.MergeMouseButtonState(true, false, false, 0);
    Check(overlapRelMouse.held && !overlapRelMouse.down && !overlapRelMouse.up,
          "VR mouse release while physical held does not emit contradictory Mouse+MouseUp");

    // Overlap direction 3: VR holds Jump, Physical presses and then releases Jump ->
    // neither physical press nor physical release emits spurious Down/Up while VR holds!
    vr.right.primaryButton = true;
    unity.UpdateVrState(vr);
    unity.BeginUnityFrame(0.016f); // VR pressed (prev=0, curr=1)
    unity.BeginUnityFrame(0.016f); // VR held steady (prev=1, curr=1)
    auto physPressWhileVrHeld = unity.MergeButtonState(true, true, false, "Jump");
    Check(physPressWhileVrHeld.held && !physPressWhileVrHeld.down && !physPressWhileVrHeld.up,
          "Physical press while VR held does not emit spurious ButtonDown");
    auto physRelWhileVrHeld = unity.MergeButtonState(false, false, true, "Jump");
    Check(physRelWhileVrHeld.held && !physRelWhileVrHeld.down && !physRelWhileVrHeld.up,
          "Physical release while VR held does not emit contradictory Held+Up");

    // VR disconnects -> next Unity frame emits clean Up edge and zeroes axes.
    VrControllerPairState disc{};
    unity.UpdateVrState(disc);
    unity.BeginUnityFrame(0.016f);
    Check(!unity.GetButton("Interact") && unity.GetButtonUp("Interact"), "VR disconnect emits clean Interact Up edge");
    Check(!unity.GetKey(UnityKeyCode::KeyE) && unity.GetKeyUp(UnityKeyCode::KeyE), "VR disconnect emits clean KeyE Up edge");
    Check(unity.GetAxis("Vertical") == 0.0f && unity.GetAxisRaw("Vertical") == 0.0f, "Axes zeroed on disconnect");
}

} // namespace

int main() {
    TestUnityFrameEdgesAndSmoothedAxes();
    TestSixDofArbitrationAndXInputSync();
    TestDisconnectReleaseAndPhysicalMerging();
    std::printf("NativeUnityInputFallbackContract: ALL PASSED\n");
    return 0;
}
