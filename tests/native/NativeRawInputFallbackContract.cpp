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
std::vector<RAWINPUT> gFakePhysicalBuffer;

UINT WINAPI FakeGetRawInputData(HRAWINPUT, UINT, LPVOID, PUINT pcbSize, UINT) {
    gRealDataCalls++;
    if (pcbSize) *pcbSize = 0;
    return 0;
}

UINT WINAPI FakeGetRawInputBuffer(PRAWINPUT pData, PUINT pcbSize, UINT cbSizeHeader) {
    gRealBufferCalls++;
    if (!pcbSize || cbSizeHeader != sizeof(RAWINPUTHEADER)) return static_cast<UINT>(-1);
    constexpr size_t align = sizeof(void*);
    constexpr size_t stride = (sizeof(RAWINPUT) + align - 1u) & ~(align - 1u);
    if (!pData) {
        *pcbSize = static_cast<UINT>(gFakePhysicalBuffer.size() * stride);
        return 0;
    }
    if (gFakePhysicalBuffer.empty()) return 0;
    UINT count = 0;
    size_t offset = 0;
    auto* dst = reinterpret_cast<BYTE*>(pData);
    while (!gFakePhysicalBuffer.empty() && offset + stride <= *pcbSize) {
        std::memset(dst + offset, 0, stride);
        std::memcpy(dst + offset, &gFakePhysicalBuffer.front(), sizeof(RAWINPUT));
        gFakePhysicalBuffer.erase(gFakePhysicalBuffer.begin());
        offset += stride;
        count++;
    }
    return count;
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

void TestQueueOverflowPreservesReleaseEvents() {
    gFakePhysicalBuffer.clear();
    RawInputFallbackConfig cfg{};
    cfg.turnMode = RawInputTurnMode::Smooth;
    cfg.stickDeadzone = 0.0f;
    cfg.smoothYawDotsPerSec = 100.0f;
    NativeRawInputFallback raw(cfg, MakeFakeDispatch());

    // 1. Press W and LMB, then consume those press events (simulating game already saw them).
    RawInputVrSnapshot snap{};
    snap.left.connected = true;
    snap.left.thumbstickY = 1.0f; // W down
    snap.right.connected = true;
    snap.right.trigger = 1.0f;    // LMB down
    raw.UpdateVrState(snap);
    while (HRAWINPUT h = raw.PopSyntheticHandle()) {
        RAWINPUT ri{};
        UINT sz = sizeof(ri);
        Check(raw.GetRawInputData(h, RID_INPUT, &ri, &sz, sizeof(RAWINPUTHEADER)) == sizeof(ri), "Consume initial press");
    }

    // 2. Release W and LMB -> queues W key-up and LMB button-up.
    snap.left.thumbstickY = 0.0f;
    snap.right.trigger = 0.0f;
    raw.UpdateVrState(snap);

    // 3. Flood queue past kMaxQueuedEvents with alternating non-release press/move traffic.
    for (size_t i = 0; i < NativeRawInputFallback::kMaxQueuedEvents + 32; ++i) {
        snap.right.thumbstickX = 1.0f;
        snap.deltaSeconds = 0.1f;
        snap.left.primaryButton = (i % 2 == 0); // alternates E press/release to force non-coalesced events
        raw.UpdateVrState(snap);
    }

    // 4. Drain queue and prove BOTH the original W key-up and LMB button-up survived overflow!
    bool sawWRelease = false;
    bool sawLmbRelease = false;
    while (HRAWINPUT h = raw.PopSyntheticHandle()) {
        RAWINPUT ri{};
        UINT sz = sizeof(ri);
        Check(raw.GetRawInputData(h, RID_INPUT, &ri, &sz, sizeof(RAWINPUTHEADER)) == sizeof(ri), "Drain overflow queue");
        if (ri.header.dwType == RIM_TYPEKEYBOARD && ri.data.keyboard.VKey == 'W' &&
            (ri.data.keyboard.Flags & RI_KEY_BREAK)) {
            sawWRelease = true;
        }
        if (ri.header.dwType == RIM_TYPEMOUSE &&
            (ri.data.mouse.usButtonFlags & RI_MOUSE_LEFT_BUTTON_UP)) {
            sawLmbRelease = true;
        }
    }
    Check(sawWRelease && sawLmbRelease, "Queue overflow preserved W key-up and LMB button-up release events");

    // 5. Saturation test: repeated press/release cycles across keys & mouse buttons
    //    without draining must NEVER exceed kMaxQueuedEvents and must deliver final
    //    released state for every control when drained.
    bool consumerKeyHeld[256]{};
    bool consumerLmb = false;
    bool consumerRmb = false;

    // Initial presses consumed by the game before saturation begins.
    snap = {};
    snap.left.connected = true;
    snap.right.connected = true;
    snap.left.thumbstickY = 1.0f;   // W
    snap.left.primaryButton = true; // E
    snap.right.trigger = 1.0f;      // LMB
    snap.left.trigger = 1.0f;       // RMB
    raw.UpdateVrState(snap);
    while (HRAWINPUT h = raw.PopSyntheticHandle()) {
        RAWINPUT ri{};
        UINT sz = sizeof(ri);
        Check(raw.GetRawInputData(h, RID_INPUT, &ri, &sz, sizeof(RAWINPUTHEADER)) == sizeof(ri), "Seed consumer state");
        if (ri.header.dwType == RIM_TYPEKEYBOARD && ri.data.keyboard.VKey < 256) {
            consumerKeyHeld[ri.data.keyboard.VKey] = (ri.data.keyboard.Flags & RI_KEY_BREAK) == 0;
        } else if (ri.header.dwType == RIM_TYPEMOUSE) {
            if (ri.data.mouse.usButtonFlags & RI_MOUSE_LEFT_BUTTON_DOWN) consumerLmb = true;
            if (ri.data.mouse.usButtonFlags & RI_MOUSE_LEFT_BUTTON_UP) consumerLmb = false;
            if (ri.data.mouse.usButtonFlags & RI_MOUSE_RIGHT_BUTTON_DOWN) consumerRmb = true;
            if (ri.data.mouse.usButtonFlags & RI_MOUSE_RIGHT_BUTTON_UP) consumerRmb = false;
        }
    }
    Check(consumerKeyHeld['W'] && consumerKeyHeld['E'] && consumerLmb && consumerRmb, "Consumer sees all 4 controls held");

    // Saturate with 4x kMaxQueuedEvents press/release cycles ending in all-released.
    for (size_t i = 0; i < NativeRawInputFallback::kMaxQueuedEvents * 4; ++i) {
        const bool pressed = (i % 2 == 0) && (i + 1 < NativeRawInputFallback::kMaxQueuedEvents * 4);
        snap.left.thumbstickY = pressed ? 1.0f : 0.0f;
        snap.left.primaryButton = pressed;
        snap.right.trigger = pressed ? 1.0f : 0.0f;
        snap.left.trigger = pressed ? 1.0f : 0.0f;
        snap.right.thumbstickX = 1.0f;
        snap.deltaSeconds = 0.05f;
        raw.UpdateVrState(snap);
        Check(raw.PendingEventCount() <= NativeRawInputFallback::kMaxQueuedEvents,
              "Queue length strictly bounded by kMaxQueuedEvents under release saturation");
    }

    // Drain and verify final delivered state has zero stuck keys/buttons!
    while (HRAWINPUT h = raw.PopSyntheticHandle()) {
        RAWINPUT ri{};
        UINT sz = sizeof(ri);
        Check(raw.GetRawInputData(h, RID_INPUT, &ri, &sz, sizeof(RAWINPUTHEADER)) == sizeof(ri), "Drain saturated queue");
        if (ri.header.dwType == RIM_TYPEKEYBOARD && ri.data.keyboard.VKey < 256) {
            consumerKeyHeld[ri.data.keyboard.VKey] = (ri.data.keyboard.Flags & RI_KEY_BREAK) == 0;
        } else if (ri.header.dwType == RIM_TYPEMOUSE) {
            if (ri.data.mouse.usButtonFlags & RI_MOUSE_LEFT_BUTTON_DOWN) consumerLmb = true;
            if (ri.data.mouse.usButtonFlags & RI_MOUSE_LEFT_BUTTON_UP) consumerLmb = false;
            if (ri.data.mouse.usButtonFlags & RI_MOUSE_RIGHT_BUTTON_DOWN) consumerRmb = true;
            if (ri.data.mouse.usButtonFlags & RI_MOUSE_RIGHT_BUTTON_UP) consumerRmb = false;
        }
    }
    Check(!consumerKeyHeld['W'] && !consumerKeyHeld['E'] && !consumerLmb && !consumerRmb,
          "Final delivered consumer state has zero stuck keys or mouse buttons after saturation");
}

void TestGetRawInputBufferFairPhysicalInterleaving() {
    gFakePhysicalBuffer.clear();
    RawInputFallbackConfig cfg{};
    cfg.turnMode = RawInputTurnMode::Snap;
    cfg.snapTurnDots = 50;
    NativeRawInputFallback raw(cfg, MakeFakeDispatch());

    // Queue synthetic VR events (W down, E down, snap right) AND physical mouse events.
    RawInputVrSnapshot snap{};
    snap.left.connected = true;
    snap.left.thumbstickY = 1.0f;   // W down
    snap.left.primaryButton = true; // E down
    snap.right.connected = true;
    snap.right.thumbstickX = 0.9f;  // snap +50
    raw.UpdateVrState(snap);

    RAWINPUT physEv{};
    physEv.header.dwType = RIM_TYPEMOUSE;
    physEv.header.dwSize = static_cast<DWORD>(sizeof(RAWINPUT));
    physEv.header.hDevice = reinterpret_cast<HANDLE>(uintptr_t{0x9999u});
    physEv.data.mouse.usFlags = MOUSE_MOVE_RELATIVE;
    physEv.data.mouse.lLastX = 777; // physical sentinel
    gFakePhysicalBuffer.push_back(physEv);
    gFakePhysicalBuffer.push_back(physEv);

    // 1. Even with a 1-record buffer while synthetic queue is non-empty, round-robin
    //    must deliver physical input without starvation!
    constexpr size_t align = sizeof(void*);
    constexpr size_t stride = (sizeof(RAWINPUT) + align - 1u) & ~(align - 1u);
    std::vector<BYTE> oneSlot(stride);
    bool sawPhysInSingleSlot = false;
    bool sawSynthInSingleSlot = false;
    for (int i = 0; i < 4; ++i) {
        UINT sz = static_cast<UINT>(oneSlot.size());
        const UINT n = raw.GetRawInputBuffer(reinterpret_cast<PRAWINPUT>(oneSlot.data()), &sz, sizeof(RAWINPUTHEADER));
        Check(n == 1, "Single-slot GetRawInputBuffer returns 1 record");
        const auto* ri = reinterpret_cast<const RAWINPUT*>(oneSlot.data());
        if (ri->header.hDevice == reinterpret_cast<HANDLE>(uintptr_t{0x9999u}) && ri->data.mouse.lLastX == 777) {
            sawPhysInSingleSlot = true;
        } else {
            sawSynthInSingleSlot = true;
        }
    }
    Check(sawPhysInSingleSlot && sawSynthInSingleSlot,
          "Single-slot GetRawInputBuffer interleaved physical and synthetic events fairly without starvation");

    // 2. Multi-record buffer drains both physical and synthetic events in a single call.
    snap.left.thumbstickY = 0.0f; // W up
    raw.UpdateVrState(snap);
    gFakePhysicalBuffer.push_back(physEv);

    std::vector<BYTE> multiBuf(stride * 8);
    UINT multiSz = static_cast<UINT>(multiBuf.size());
    const UINT multiCount = raw.GetRawInputBuffer(reinterpret_cast<PRAWINPUT>(multiBuf.data()), &multiSz, sizeof(RAWINPUTHEADER));
    Check(multiCount >= 2, "Multi-slot GetRawInputBuffer returned both physical and synthetic records");
    bool sawPhysMulti = false, sawSynthMulti = false;
    PRAWINPUT cur = reinterpret_cast<PRAWINPUT>(multiBuf.data());
    for (UINT i = 0; i < multiCount; ++i) {
        if (cur->header.hDevice == reinterpret_cast<HANDLE>(uintptr_t{0x9999u})) sawPhysMulti = true;
        else sawSynthMulti = true;
        const auto nextAddr = (reinterpret_cast<uintptr_t>(cur) + cur->header.dwSize + align - 1u) & ~(align - 1u);
        cur = reinterpret_cast<PRAWINPUT>(nextAddr);
    }
    Check(sawPhysMulti && sawSynthMulti, "Multi-slot GetRawInputBuffer delivered both physical and synthetic inputs");
}

void TestPoppedHandleBackpressurePreservesDelayedReleaseReads() {
    RawInputFallbackConfig cfg{};
    NativeRawInputFallback raw(cfg, MakeFakeDispatch());

    // 1. Pop W-down and W-up handles, then saturate poppedTable_ to kMaxQueuedEvents
    //    without calling GetRawInputData yet.
    RawInputVrSnapshot snap{};
    snap.left.connected = true;
    snap.left.thumbstickY = 1.0f;
    raw.UpdateVrState(snap);
    const HRAWINPUT wDownHandle = raw.PopSyntheticHandle();
    Check(wDownHandle != nullptr, "Popped W-down handle");

    snap.left.thumbstickY = 0.0f;
    raw.UpdateVrState(snap);
    const HRAWINPUT wUpHandle = raw.PopSyntheticHandle();
    Check(wUpHandle != nullptr, "Popped W-up release handle");

    std::vector<HRAWINPUT> fillerHandles;
    fillerHandles.reserve(NativeRawInputFallback::kMaxQueuedEvents);
    bool toggleE = true;
    while (fillerHandles.size() + 2u < NativeRawInputFallback::kMaxQueuedEvents) {
        snap.left.primaryButton = toggleE;
        toggleE = !toggleE;
        raw.UpdateVrState(snap);
        HRAWINPUT h = raw.PopSyntheticHandle();
        Check(h != nullptr, "Popped filler handle before capacity");
        fillerHandles.push_back(h);
    }

    // 2. Queue one more event while poppedTable_ is at capacity.
    snap.left.primaryButton = toggleE;
    raw.UpdateVrState(snap);
    Check(raw.PendingEventCount() == 1u, "Extra event remains queued at poppedTable_ capacity");
    Check(raw.PopSyntheticHandle() == nullptr,
          "PopSyntheticHandle applies backpressure instead of wiping outstanding handles");
    Check(raw.PendingEventCount() == 1u, "Queued event preserved after backpressure refusal");

    // 3. Delayed GetRawInputData read on the earlier W-up release handle still succeeds!
    RAWINPUT ri{};
    UINT sz = sizeof(ri);
    const UINT got = raw.GetRawInputData(wUpHandle, RID_INPUT, &ri, &sz, sizeof(RAWINPUTHEADER));
    Check(got == sizeof(RAWINPUT) && ri.header.dwType == RIM_TYPEKEYBOARD &&
          ri.data.keyboard.VKey == 'W' && (ri.data.keyboard.Flags & RI_KEY_BREAK) != 0,
          "Delayed GetRawInputData read preserved W-up release event at capacity");

    // 4. Freeing one popped slot immediately unblocks PopSyntheticHandle for the queued event.
    const HRAWINPUT unblocked = raw.PopSyntheticHandle();
    Check(unblocked != nullptr && raw.PendingEventCount() == 0u,
          "Reading a popped handle unblocks backpressure for pending queue");
}

} // namespace

int main() {
    TestSmoothAimSubPixelAccumulatorAndGetRawInputData();
    TestSnapTurnAndGetRawInputBuffer();
    TestKeyboardMouseButtonsAndStuckReleaseOnDisconnectAnd6Dof();
    TestQueueOverflowPreservesReleaseEvents();
    TestGetRawInputBufferFairPhysicalInterleaving();
    TestPoppedHandleBackpressurePreservesDelayedReleaseReads();
    std::printf("NativeRawInputFallbackContract: ALL PASSED\n");
    return 0;
}
