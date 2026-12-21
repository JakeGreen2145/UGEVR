#include "../../src/NativeXInputFallback.h"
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

struct FakePhysicalPad {
    bool connected = false;
    XINPUT_STATE state{};
    XINPUT_VIBRATION lastVibration{};
    int setStateCalls = 0;
    void (*onSetStateHook)() = nullptr;
};

FakePhysicalPad gPhys;

DWORD WINAPI FakeGetState(DWORD idx, XINPUT_STATE* out) {
    if (idx != 0 || !gPhys.connected) return ERROR_DEVICE_NOT_CONNECTED;
    *out = gPhys.state;
    out->Gamepad.wButtons = static_cast<WORD>(out->Gamepad.wButtons & ~kXInputGuideButton);
    return ERROR_SUCCESS;
}

DWORD WINAPI FakeGetStateEx(DWORD idx, XINPUT_STATE* out) {
    if (idx != 0 || !gPhys.connected) return ERROR_DEVICE_NOT_CONNECTED;
    *out = gPhys.state;
    return ERROR_SUCCESS;
}

DWORD WINAPI FakeSetState(DWORD idx, XINPUT_VIBRATION* vib) {
    if (gPhys.onSetStateHook) gPhys.onSetStateHook();
    if (idx != 0 || !gPhys.connected) return ERROR_DEVICE_NOT_CONNECTED;
    gPhys.lastVibration = *vib;
    gPhys.setStateCalls++;
    return ERROR_SUCCESS;
}

DWORD WINAPI FakeGetCapabilities(DWORD idx, DWORD /*flags*/, XINPUT_CAPABILITIES* caps) {
    if (idx != 0 || !gPhys.connected) return ERROR_DEVICE_NOT_CONNECTED;
    *caps = {};
    caps->Type = XINPUT_DEVTYPE_GAMEPAD;
    caps->SubType = XINPUT_DEVSUBTYPE_ARCADE_STICK; // distinct sentinel from VR fallback
    return ERROR_SUCCESS;
}

RealXInputDispatch MakeFakeDispatch() {
    return {FakeGetState, FakeGetStateEx, FakeSetState, FakeGetCapabilities};
}

void TestFallbackWhenUnpluggedAndPacketMonotonicity() {
    gPhys = {};
    XInputFallbackConfig cfg{};
    cfg.mode = XInputFallbackMode::FallbackWhenUnplugged;
    NativeXInputFallback xinput(cfg, MakeFakeDispatch());

    // Neither physical nor VR connected -> ERROR_DEVICE_NOT_CONNECTED.
    XINPUT_STATE st{};
    Check(xinput.GetState(0, &st) == ERROR_DEVICE_NOT_CONNECTED, "Disconnected when both physical and VR absent");
    Check(xinput.GetState(4, &st) == ERROR_DEVICE_NOT_CONNECTED, "Out-of-range user index rejected");
    Check(xinput.GetState(0, nullptr) == ERROR_BAD_ARGUMENTS, "Null state pointer rejected");

    // Connect VR controllers with movement, triggers, face buttons.
    VrControllerPairState vr{};
    vr.left.connected = true;
    vr.left.thumbstickX = -0.5f;
    vr.left.thumbstickY = 1.0f;
    vr.left.trigger = 0.5f;
    vr.left.primaryButton = true; // X
    vr.left.menuButton = true;    // Start
    vr.right.connected = true;
    vr.right.thumbstickX = 1.0f;
    vr.right.trigger = 1.0f;
    vr.right.grip = 0.8f;         // RB
    vr.right.primaryButton = true; // A
    vr.right.menuButton = true;    // Back (GetState) / Guide (GetStateEx)
    xinput.UpdateVrState(vr);

    Check(xinput.GetState(0, &st) == ERROR_SUCCESS, "Fallback active when physical unplugged");
    const DWORD firstPacket = st.dwPacketNumber;
    Check(st.Gamepad.sThumbLY == 32767, "Left stick Y mapped");
    Check(st.Gamepad.sThumbRX == 32767, "Right stick X mapped");
    Check(st.Gamepad.bRightTrigger == 255, "Right trigger mapped");
    Check(st.Gamepad.bLeftTrigger >= 127 && st.Gamepad.bLeftTrigger <= 128, "Left trigger mapped");
    Check((st.Gamepad.wButtons & XINPUT_GAMEPAD_A) != 0, "Right primary -> A");
    Check((st.Gamepad.wButtons & XINPUT_GAMEPAD_X) != 0, "Left primary -> X");
    Check((st.Gamepad.wButtons & XINPUT_GAMEPAD_RIGHT_SHOULDER) != 0, "Right grip -> RB");
    Check((st.Gamepad.wButtons & XINPUT_GAMEPAD_START) != 0, "Left menu -> Start");
    Check((st.Gamepad.wButtons & XINPUT_GAMEPAD_BACK) != 0, "Right menu -> Back in GetState");

    // Identical poll must keep dwPacketNumber stable.
    XINPUT_STATE st2{};
    Check(xinput.GetState(0, &st2) == ERROR_SUCCESS && st2.dwPacketNumber == firstPacket, "Packet number stable when unchanged");

    // GetStateEx exposes Guide button bit WITHOUT churning dwPacketNumber when input is unchanged.
    XINPUT_STATE stEx{};
    Check(xinput.GetStateEx(0, &stEx) == ERROR_SUCCESS, "GetStateEx succeeds");
    Check((stEx.Gamepad.wButtons & kXInputGuideButton) != 0, "Right menu -> Guide in GetStateEx");
    Check(stEx.dwPacketNumber == firstPacket, "Alternating GetState/GetStateEx does not churn dwPacketNumber");

    // Alternating back to GetState and GetStateEx again keeps dwPacketNumber completely stable.
    XINPUT_STATE st3{}, stEx2{};
    Check(xinput.GetState(0, &st3) == ERROR_SUCCESS && st3.dwPacketNumber == firstPacket, "Back to GetState keeps packet stable");
    Check((st3.Gamepad.wButtons & kXInputGuideButton) == 0 && (st3.Gamepad.wButtons & XINPUT_GAMEPAD_BACK) != 0,
          "GetState masks Guide and exposes Back");
    Check(xinput.GetStateEx(0, &stEx2) == ERROR_SUCCESS && stEx2.dwPacketNumber == firstPacket, "Back to GetStateEx keeps packet stable");

    // Changing actual input MUST increment dwPacketNumber.
    vr.right.primaryButton = false;
    xinput.UpdateVrState(vr);
    XINPUT_STATE stChanged{};
    Check(xinput.GetState(0, &stChanged) == ERROR_SUCCESS && stChanged.dwPacketNumber > firstPacket,
          "Actual input change increments dwPacketNumber");

    // Capabilities reports standard gamepad with vibration.
    XINPUT_CAPABILITIES caps{};
    Check(xinput.GetCapabilities(0, XINPUT_FLAG_GAMEPAD, &caps) == ERROR_SUCCESS, "Capabilities succeeds");
    Check(caps.SubType == XINPUT_DEVSUBTYPE_GAMEPAD && caps.Vibration.wLeftMotorSpeed == 0xFFFF, "Standard VR gamepad caps");

    // SetState routes rumble to VR haptics.
    XINPUT_VIBRATION vib{32768, 65535};
    Check(xinput.SetState(0, &vib) == ERROR_SUCCESS, "SetState routes to VR haptics");
    const auto hap = xinput.LatestHaptics();
    Check(hap.active && hap.sequence == 1 &&
          std::fabs(hap.leftAmplitude - 0.5f) < 0.01f &&
          std::fabs(hap.rightAmplitude - 1.0f) < 0.01f, "Haptics amplitude normalized");
}

void TestPhysicalPassthroughAndMergeModes() {
    gPhys = {};
    gPhys.connected = true;
    gPhys.state.dwPacketNumber = 99;
    gPhys.state.Gamepad.wButtons = XINPUT_GAMEPAD_B;
    gPhys.state.Gamepad.sThumbLX = 10000;

    VrControllerPairState vr{};
    vr.left.connected = true;
    vr.right.connected = true;
    vr.right.primaryButton = true; // A
    vr.left.thumbstickX = 0.5f;

    XInputFallbackConfig cfg{};
    cfg.mode = XInputFallbackMode::FallbackWhenUnplugged;
    NativeXInputFallback xinput(cfg, MakeFakeDispatch());
    xinput.UpdateVrState(vr);

    // Physical plugged in -> FallbackWhenUnplugged passes through physical untouched.
    XINPUT_STATE st{};
    Check(xinput.GetState(0, &st) == ERROR_SUCCESS && st.dwPacketNumber == 99 &&
          st.Gamepad.wButtons == XINPUT_GAMEPAD_B, "Physical gamepad takes precedence in FallbackWhenUnplugged");

    XINPUT_CAPABILITIES caps{};
    Check(xinput.GetCapabilities(0, 0, &caps) == ERROR_SUCCESS &&
          caps.SubType == XINPUT_DEVSUBTYPE_ARCADE_STICK, "Physical caps passed through");

    // Switch to MergeWithPhysical -> combines B (physical) | A (VR) and sums stick axes.
    // Even if the physical gamepad holds the Guide button (only exposed by GetStateEx),
    // alternating GetState and GetStateEx must NOT churn dwPacketNumber!
    gPhys.state.Gamepad.wButtons = static_cast<WORD>(XINPUT_GAMEPAD_B | kXInputGuideButton);
    cfg.mode = XInputFallbackMode::MergeWithPhysical;
    xinput.Configure(cfg);
    Check(xinput.GetState(0, &st) == ERROR_SUCCESS, "MergeWithPhysical GetState succeeds");
    Check((st.Gamepad.wButtons & (XINPUT_GAMEPAD_A | XINPUT_GAMEPAD_B)) == (XINPUT_GAMEPAD_A | XINPUT_GAMEPAD_B),
          "Merged buttons include both physical and VR");
    Check((st.Gamepad.wButtons & kXInputGuideButton) == 0, "MergeWithPhysical GetState masks Guide bit");
    Check(st.Gamepad.sThumbLX > 20000, "Merged stick axis sums physical + VR");
    const DWORD mergePacket = st.dwPacketNumber;

    XINPUT_STATE stEx{};
    Check(xinput.GetStateEx(0, &stEx) == ERROR_SUCCESS, "MergeWithPhysical GetStateEx succeeds");
    Check((stEx.Gamepad.wButtons & kXInputGuideButton) != 0, "MergeWithPhysical GetStateEx exposes physical Guide");
    Check(stEx.dwPacketNumber == mergePacket, "MergeWithPhysical alternating GetState/GetStateEx does not churn packet");
    Check(xinput.GetState(0, &st) == ERROR_SUCCESS && st.dwPacketNumber == mergePacket,
          "MergeWithPhysical back to GetState keeps packet stable");
}

void TestSixDofArbitrationAndDpadChord() {
    gPhys = {};
    XInputFallbackConfig cfg{};
    cfg.mode = XInputFallbackMode::OverrideSlot;
    cfg.enableLeftGripDpadChord = true;
    NativeXInputFallback xinput(cfg, MakeFakeDispatch());

    VrControllerPairState vr{};
    vr.left.connected = true;
    vr.left.grip = 0.9f;          // activates D-pad chord
    vr.left.thumbstickY = 0.9f;   // -> DPAD_UP (and suppresses left stick analog)
    vr.right.connected = true;
    vr.right.trigger = 1.0f;
    vr.right.grip = 0.9f;
    vr.right.thumbstickX = 0.8f;
    xinput.UpdateVrState(vr);

    XINPUT_STATE st{};
    Check(xinput.GetState(0, &st) == ERROR_SUCCESS, "D-pad chord poll");
    Check((st.Gamepad.wButtons & XINPUT_GAMEPAD_DPAD_UP) != 0, "Left grip + stick up -> DPAD_UP");
    Check(st.Gamepad.sThumbLY == 0, "Left stick suppressed while D-pad chord active");
    Check(st.Gamepad.bRightTrigger == 255 && (st.Gamepad.wButtons & XINPUT_GAMEPAD_RIGHT_SHOULDER) != 0,
          "Right weapon controls active before 6DOF suppression");

    // Managed 6DOF weapon attachment claims right trigger + right grip -> suppressed in XInput,
    // while left D-pad chord & right stick turn remain functional!
    xinput.SetSixDofSuppression(SuppressRightTrigger | SuppressRightGrip);
    Check(xinput.GetState(0, &st) == ERROR_SUCCESS, "6DOF suppression poll");
    Check(st.Gamepad.bRightTrigger == 0, "6DOF weapon suppresses XInput right trigger");
    Check((st.Gamepad.wButtons & XINPUT_GAMEPAD_RIGHT_SHOULDER) == 0, "6DOF weapon suppresses XInput right grip");
    Check((st.Gamepad.wButtons & XINPUT_GAMEPAD_DPAD_UP) != 0 && st.Gamepad.sThumbRX > 20000,
          "Non-suppressed channels keep working alongside 6DOF attachment");
}

void TestHapticsClearedOnDisconnectAndPhysicalSwitch() {
    gPhys = {};
    XInputFallbackConfig cfg{};
    cfg.mode = XInputFallbackMode::FallbackWhenUnplugged;
    NativeXInputFallback xinput(cfg, MakeFakeDispatch());

    VrControllerPairState vr{};
    vr.left.connected = true;
    vr.right.connected = true;
    xinput.UpdateVrState(vr);

    // 1. Start rumble on VR fallback, then disconnect VR -> haptics must clear to zero!
    XINPUT_VIBRATION vib{40000, 65535};
    Check(xinput.SetState(0, &vib) == ERROR_SUCCESS, "VR rumble set");
    Check(xinput.LatestHaptics().active && xinput.LatestHaptics().rightAmplitude > 0.99f, "VR rumble active");

    VrControllerPairState disconnected{};
    xinput.UpdateVrState(disconnected);
    auto hap = xinput.LatestHaptics();
    Check(!hap.active && hap.leftAmplitude == 0.0f && hap.rightAmplitude == 0.0f,
          "Haptics cleared on VR disconnect");

    // 2. Reconnect VR, start rumble, then plug in physical gamepad -> physical takes over & VR haptics clear!
    xinput.UpdateVrState(vr);
    Check(xinput.SetState(0, &vib) == ERROR_SUCCESS && xinput.LatestHaptics().active, "VR rumble active again");
    gPhys.connected = true;
    Check(xinput.SetState(0, &vib) == ERROR_SUCCESS && gPhys.setStateCalls == 1, "Physical SetState delegated");
    hap = xinput.LatestHaptics();
    Check(!hap.active && hap.leftAmplitude == 0.0f && hap.rightAmplitude == 0.0f,
          "VR haptics cleared when switching to physical-only ownership");

    // 3. OverrideSlot rumble -> switching mode to Disabled clears VR haptics!
    cfg.mode = XInputFallbackMode::OverrideSlot;
    xinput.Configure(cfg);
    Check(xinput.SetState(0, &vib) == ERROR_SUCCESS && xinput.LatestHaptics().active, "OverrideSlot rumble active");
    cfg.mode = XInputFallbackMode::Disabled;
    xinput.Configure(cfg);
    hap = xinput.LatestHaptics();
    Check(!hap.active && hap.leftAmplitude == 0.0f && hap.rightAmplitude == 0.0f,
          "VR haptics cleared when fallback is disabled");

    // 4. Race test: VR disconnects concurrently while SetState is inside unlocked physical dispatch ->
    //    SetState must re-check VR ownership under lock and NOT publish stale haptics!
    static NativeXInputFallback* gRaceTarget = nullptr;
    gRaceTarget = &xinput;
    cfg.mode = XInputFallbackMode::MergeWithPhysical;
    xinput.Configure(cfg);
    xinput.UpdateVrState(vr);
    gPhys.connected = true;
    gPhys.onSetStateHook = []() {
        VrControllerPairState disc{};
        gRaceTarget->UpdateVrState(disc);
    };
    Check(xinput.SetState(0, &vib) == ERROR_SUCCESS, "SetState during concurrent VR disconnect completes");
    gPhys.onSetStateHook = nullptr;
    hap = xinput.LatestHaptics();
    Check(!hap.active && hap.leftAmplitude == 0.0f && hap.rightAmplitude == 0.0f,
          "SetState re-checked VR ownership under lock and did not publish stale haptics");
}

} // namespace

int main() {
    TestFallbackWhenUnpluggedAndPacketMonotonicity();
    TestPhysicalPassthroughAndMergeModes();
    TestSixDofArbitrationAndDpadChord();
    TestHapticsClearedOnDisconnectAndPhysicalSwitch();
    std::printf("NativeXInputFallbackContract: ALL PASSED\n");
    return 0;
}
