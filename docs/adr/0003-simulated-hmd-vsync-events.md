# ADR-0003: Emit Display-Rate `VsyncEvent` Ticks from the Diagnostic Simulated HMD

## Status
Accepted

## Context
During D3D12 legacy OpenVR qualification (`PR #737`, `D3D12OpenVRFixture`), SteamVR's compositor accepted `IVRCompositor::Submit()` with `VRCompositorError_None` on all 64 frames, yet `IVRCompositor::GetFrameTiming(&t, 0)` stalled on every pair of frames and jumped `+3` with `m_nNumFramePresents == 0` (even after an 8.37-second stall, and identically across explicit timing, implicit timing, `PIXEL_SHADER_RESOURCE` barriers, and single-pose pacing).

Binary analysis of SteamVR (`vrserver.exe`, `vrcompositor.exe`, `vrclient_x64.dll`) and live compositor/player logs established the exact root cause:

1. `diagnostics/test-hmd-driver/source/test_hmd.cpp` (`SimulatedHmd`) sets `Prop_DisplayDebugMode_Bool = true` and `IsDisplayRealDisplay() = false` without implementing `IVRVirtualDisplay` and without calling `vr::VRServerDriverHost()->VsyncEvent(...)`.
2. `vrcompositor.exe`'s `CGraphicsDevice::GetTimeSinceLastVsync` (`0x140061F30`) therefore falls back to `IVRSystem::GetTimeSinceLastVsync` (`vrclient_x64.dll` `0x1800B0C30`), which reads `m_nVsyncCounter` (`+0xC550`) and `m_bVsyncValid` (`+0xC55B`) from `vrserver.exe` shared state. Because `VsyncEvent` (`vrserver.exe` `0x1400B6150`) was never called, `m_nVsyncCount` (`[r15+0x34420]`) remained `0` permanently.
3. With `m_nVsyncCount == 0`, `CompSlotSelectFull` (`0x14006E648`) computed `m_nTargetVsync = 1` forever while `Comp4A8_1` (`0x140121AE2`) and `WaitGetPoses` (`0x180147F1B`) stamped every submitted slot with `predictedVsync >= 2`. Because unwritten slots initially had `predictedVsync == 0 <= 1` and `CompSlotSelectFull` uses `>=` tie-breaking, `m_nCpuSelectedSlot` initialized to `2` and never changed again.
4. Consequently, `activeSlot` locked permanently on `slot 2`, slots `0` and `1` were never presented (`m_nNumFramePresents == 0`), `CompMarkDone` (`0x140127F06`) counted 100% of presents as dropped (`vsyncDelta == 0`), and `GetFrameTiming(&t, 0)` always returned the last FIFO-flushed unpresented slot (`slot 1`) with `m_nNumFramePresents == 0`.
5. The same `slot 2` lock occurred on D3D11 OpenVR runs as well (visible in retained `Il2CppOpenVr` logs where mirror captures skipped `code=3` and `code=4` and only updated every 3rd frame on `slot 2`), but D3D11's warmup gate did not require `m_nNumFramePresents > 0` and its 66 ms yield triggered synthetic timeout frames.

## Decision
Add a lightweight, drift-free display-rate `VsyncClock` (`diagnostics/test-hmd-driver/source/vsync_clock.h`) driven by a high-resolution Windows waitable timer and wire it into `SimulatedHmd::Activate()` / `SimulatedHmd::Deactivate()` in `diagnostics/test-hmd-driver/source/test_hmd.cpp` to invoke `vr::VRServerDriverHost()->VsyncEvent(offsetSeconds)` at `display.hz`.

## Consequences
- `vrserver.exe`'s shared vsync counter and `vrcompositor.exe`'s `m_nVsyncCount` advance monotonically at the simulated HMD's configured refresh rate (72/90/120/144 Hz).
- `CompSlotSelectFull` cycles cleanly across all 3 scene texture slots (`0 -> 1 -> 2`), reporting `m_nNumFramePresents >= 1` on every submitted frame and eliminating the 100% synthetic dropped-frame distortion.
- `Deactivate()` wakes the timer thread via a dedicated stop event and joins immediately (<1 ms), preserving clean isolated SteamVR shutdown guarantees.
- No global system timer resolution (`timeBeginPeriod`), physical headset driver, or SteamVR installation files are modified.
