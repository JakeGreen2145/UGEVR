#include "../../src/NativeRawInputFallback.h"
#include <cstdio>
#include <cstdlib>
#include <vector>

using namespace ugevr::input;

namespace {

void Check(bool cond, const char* msg) {
    if (!cond) {
        std::fprintf(stderr, "FAIL: %s\n", msg);
        std::exit(1);
    }
}

int gRealDataCalls = 0;
int gRealBufferCalls = 0;

UINT WINAPI FakeGetRawInputData(HRAWINPUT, UINT, LPVOID, PUINT pcbSize, UINT) {
    gRealDataCalls++;
    if (pcbSize) *pcbSize = 0;
    return 0;
}

UINT WINAPI FakeGetRawInputBuffer(PRAWINPUT, PUINT pcbSize, UINT) {
    gRealBufferCalls++;
    if (pcbSize) *pcbSize = 0;
    return 0;
}

RealRawInputDispatch MakeFakeDispatch() {
    return {FakeGetRawInputData, FakeGetRawInputBuffer};
}

void TestSmoothAimSubPixelAccumulatorAndGetRawInputData() {
    gRealDataCalls = 0;
    RawInputFallbackConfig cfg{};
    cfg.turnMode = RawInputTurnMode::Smooth;
    cfg.stickDeadzone = 0.0f;
    cfg.smoothYawDotsPerSec = 16.0f;
    NativeRawInputFallback raw(cfg, MakeFakeDispatch());

    // Non-synthetic handle passes straight through to OS dispatch.
    UINT sz = 0;
    Check(raw.GetRawInputData(reinterpret_cast<HRAWINPUT>(uintptr_t{0x1234}), RID_INPUT, nullptr, &sz, sizeof(RAWINPUTHEADER)) == 0 &&
          gRealDataCalls == 1, "Non-synthetic handle passes through to real GetRawInputData");

    // Feed 8 small frames of exact 0.25 dots each -> accumulates to 2 full dots without losing sub-pixel motion!
    RawInputVrSnapshot snap{};
    snap.right.connected = true;
    snap.right.thumbstickX = 0.25f; // 4 dots/sec * 0.0625s = 0.25 dots/frame (exact binary float)
    snap.deltaSeconds = 0.0625f;

    LONG totalDx = 0;
    for (int f = 0; f < 8; ++f) {
        raw.UpdateVrState(snap);
        while (HRAWINPUT h = raw.PopSyntheticHandle()) {
            UINT req = 0;
            Check(raw.GetRawInputData(h, RID_INPUT, nullptr, &req, sizeof(RAWINPUTHEADER)) == 0 &&
                  req == sizeof(RAWINPUT), "Size query returns sizeof(RAWINPUT) without consuming");
            RAWINPUT ri{};
            Check(raw.GetRawInputData(h, RID_INPUT, &ri, &req, sizeof(RAWINPUTHEADER)) == sizeof(RAWINPUT),
                  "Data query copies RAWINPUT");
            Check(ri.header.dwType == RIM_TYPEMOUSE && ri.data.mouse.usFlags == MOUSE_MOVE_RELATIVE, "Relative mouse event");
            totalDx += ri.data.mouse.lLastX;
            // Second read after consume must fail.
            Check(raw.GetRawInputData(h, RID_INPUT, &ri, &req, sizeof(RAWINPUTHEADER)) == static_cast<UINT>(-1),
                  "Consumed synthetic handle rejected on second read");
        }
    }
    Check(totalDx == 2, "Sub-pixel accumulator preserved exact 8 * 0.25 = 2 dots");
}

void TestSnapTurnAndGetRawInputBuffer() {
    RawInputFallbackConfig cfg{};
    cfg.turnMode = RawInputTurnMode::Snap;
    cfg.snapTurnDots = 150;
    NativeRawInputFallback raw(cfg, MakeFakeDispatch());

    RawInputVrSnapshot snap{};
    snap.right.connected = true;
    snap.right.thumbstickX = 0.8f; // triggers snap right once
    raw.UpdateVrState(snap);
    // Holding stick right must NOT re-trigger snap until released below threshold.
    raw.UpdateVrState(snap);

    UINT bufSize = 0;
    Check(raw.GetRawInputBuffer(nullptr, &bufSize, sizeof(RAWINPUTHEADER)) == 0 && bufSize >= sizeof(RAWINPUT),
          "GetRawInputBuffer size query");
    std::vector<BYTE> buf(bufSize);
    const UINT count = raw.GetRawInputBuffer(reinterpret_cast<PRAWINPUT>(buf.data()), &bufSize, sizeof(RAWINPUTHEADER));
    Check(count == 1, "Snap turn emitted exactly one mouse event while held");
    const auto* ri = reinterpret_cast<const RAWINPUT*>(buf.data());
    Check(ri->header.dwType == RIM_TYPEMOUSE && ri->data.mouse.lLastX == 150, "Snap turn delta == 150");

    // Center stick to re-arm, then snap left.
    snap.right.thumbstickX = 0.0f;
    raw.UpdateVrState(snap);
    snap.right.thumbstickX = -0.8f;
    raw.UpdateVrState(snap);
    bufSize = static_cast<UINT>(buf.size());
    Check(raw.GetRawInputBuffer(reinterpret_cast<PRAWINPUT>(buf.data()), &bufSize, sizeof(RAWINPUTHEADER)) == 1 &&
          ri->data.mouse.lLastX == -150, "Re-armed snap turn left == -150");
}

void TestKeyboardMouseButtonsAndStuckReleaseOnDisconnectAnd6Dof() {
    RawInputFallbackConfig cfg{};
    NativeRawInputFallback raw(cfg, MakeFakeDispatch());

    RawInputVrSnapshot snap{};
    snap.left.connected = true;
    snap.left.thumbstickY = 0.9f;  // W down
    snap.left.primaryButton = true; // E down
    snap.right.connected = true;
    snap.right.trigger = 0.9f;     // LMB down
    raw.UpdateVrState(snap);

    Check(raw.IsVirtualKeyHeld('W') && raw.IsVirtualKeyHeld('E') && raw.IsMouseButtonHeld(false),
          "W, E, and LMB held");

    // Drain initial press events.
    while (HRAWINPUT h = raw.PopSyntheticHandle()) {
        RAWINPUT ri{};
        UINT sz = sizeof(ri);
        Check(raw.GetRawInputData(h, RID_INPUT, &ri, &sz, sizeof(RAWINPUTHEADER)) == sizeof(ri), "Drain press");
    }

    // 1. Managed 6DOF weapon suppresses mouse buttons -> must immediately emit LMB UP (never stuck firing!),
    //    while W and E remain held!
    raw.SetSixDofSuppression(RawSuppressMouseButtons);
    Check(!raw.IsMouseButtonHeld(false) && raw.IsVirtualKeyHeld('W') && raw.IsVirtualKeyHeld('E'),
          "6DOF suppression released LMB while keeping W and E held");
    HRAWINPUT lmbUpHandle = raw.PopSyntheticHandle();
    Check(lmbUpHandle != nullptr, "LMB UP event queued on 6DOF suppression");
    RAWINPUT lmbUp{};
    UINT sz = sizeof(lmbUp);
    Check(raw.GetRawInputData(lmbUpHandle, RID_INPUT, &lmbUp, &sz, sizeof(RAWINPUTHEADER)) == sizeof(lmbUp) &&
          lmbUp.header.dwType == RIM_TYPEMOUSE &&
          (lmbUp.data.mouse.usButtonFlags & RI_MOUSE_LEFT_BUTTON_UP) != 0,
          "Synthetic RI_MOUSE_LEFT_BUTTON_UP emitted");

    // 2. VR disconnect -> must immediately emit RI_KEY_BREAK for both W and E (never stuck walking!).
    RawInputVrSnapshot disconnected{};
    raw.UpdateVrState(disconnected);
    Check(!raw.IsVirtualKeyHeld('W') && !raw.IsVirtualKeyHeld('E'), "All keys released on VR disconnect");

    bool sawWUp = false, sawEUp = false;
    while (HRAWINPUT h = raw.PopSyntheticHandle()) {
        RAWINPUT ri{};
        sz = sizeof(ri);
        Check(raw.GetRawInputData(h, RID_INPUT, &ri, &sz, sizeof(RAWINPUTHEADER)) == sizeof(ri), "Drain release");
        if (ri.header.dwType == RIM_TYPEKEYBOARD && (ri.data.keyboard.Flags & RI_KEY_BREAK)) {
            if (ri.data.keyboard.VKey == 'W') sawWUp = true;
            if (ri.data.keyboard.VKey == 'E') sawEUp = true;
        }
    }
    Check(sawWUp && sawEUp, "Synthetic RI_KEY_BREAK emitted for W and E on disconnect");
}

} // namespace

int main() {
    TestSmoothAimSubPixelAccumulatorAndGetRawInputData();
    TestSnapTurnAndGetRawInputBuffer();
    TestKeyboardMouseButtonsAndStuckReleaseOnDisconnectAnd6Dof();
    std::printf("NativeRawInputFallbackContract: ALL PASSED\n");
    return 0;
}
