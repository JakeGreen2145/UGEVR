"""Regression test modeling SteamVR vrcompositor's 3-slot texture selector.

Verifies the binary-proven root cause of the OpenVR D3D12 (and D3D11)
post-frame-1 stall on the diagnostic simulated HMD driver (`test_hmd.cpp`):

- In `vrcompositor.exe`:
  * `CompSlotSelectFull` (`0x14006E648`) sets `m_nTargetVsync = m_nVsyncCount + 1`
    and scans slots `0, 1, 2` with `>=` tie-breaking, choosing the highest-vsync
    slot with `slot[s].predictedVsync <= m_nTargetVsync`.
  * `Comp32DF0_B` (`0x14006CD75`) picks `activeSlot = gpuSlot` if
    `slot[gpuSlot].predictedVsync == m_nTargetVsync`, else `m_nCpuSelectedSlot`.
  * `Comp4A8_1` (`0x140121AE2`) writes `sharedMem[+0x490] = m_nVsyncCount + 2`.
  * `vrclient_x64.dll` `WaitGetPoses` (`0x180147F1B`) stamps every submitted
    slot with `predictedVsync = sharedMem[+0x490] + sharedMem[+0x4A8] >= m_nVsyncCount + 2`.
  * `CompMarkDone` (`0x140127EF4..0x1401281A8`) increments `m_nNumFramePresents`
    on `slot[activeSlot].appFrameId`, adds `max(vsyncDelta - 1, 1)` dropped
    frames whenever `vsyncDelta != 1`, and marks every pending entry with
    `appFrameId < slot[activeSlot].appFrameId` as done (flushing in FIFO order).

When `test_hmd.cpp` fails to emit `IVRServerDriverHost::VsyncEvent`,
`m_nVsyncCount` stays `0`, `m_nTargetVsync` stays `1`, all submitted slots carry
`predictedVsync >= 2`, `activeSlot` locks permanently on `slot 2`, 100% of
presents are marked dropped, and `GetFrameTiming(&t, 0)` freezes for 2 frames
then jumps `+3` with `m_nNumFramePresents == 0`.
"""

from __future__ import annotations

from dataclasses import dataclass
import unittest


@dataclass
class SlotMeta:
    app_frame_id: int = 0
    submit_vsync: int = 0
    predicted_vsync: int = 0


@dataclass
class PendingEntry:
    app_frame_id: int
    presents: int = 0
    dropped: int = 0
    done: bool = False


class SteamVrCompositorModel:
    """Exact state machine for vrcompositor.exe slot selection & frame timing."""

    def __init__(self, *, vsync_enabled: bool, initial_frame_id: int = 1712) -> None:
        self.vsync_enabled = vsync_enabled
        self.vsync_count = 0
        self.next_app_frame_id = initial_frame_id
        self.current_slot = 0xFFFFFFFF
        self.slots = [SlotMeta(), SlotMeta(), SlotMeta()]
        self.cpu_selected_slot = 0
        self.active_slot = 0
        self.pending: dict[int, PendingEntry] = {}
        self.completed: list[PendingEntry] = []
        self.last_flushed_id = 0
        self.total_presents = 0
        self.total_dropped = 0
        self.app_slot_cursor = -1

    def app_wait_get_poses(self) -> tuple[int, int, int, int]:
        self.app_slot_cursor = (self.app_slot_cursor + 1) % 3
        submit_vsync = self.vsync_count + 2
        predicted_vsync = submit_vsync  # + sharedMem[+0x4A8] (>= 0)
        app_frame_id = self.next_app_frame_id
        self.next_app_frame_id += 1
        return self.app_slot_cursor, app_frame_id, submit_vsync, predicted_vsync

    def app_submit(self, slot: int, app_frame_id: int, submit_vsync: int, predicted_vsync: int) -> None:
        self.current_slot = slot
        self.slots[slot] = SlotMeta(app_frame_id, submit_vsync, predicted_vsync)

    def compositor_tick(self) -> None:
        old_vsync = self.vsync_count
        if self.vsync_enabled:
            self.vsync_count += 1
        vsync_delta = self.vsync_count - old_vsync

        # CompSlotSelectFull (0x14006E648)
        target_vsync = self.vsync_count + 1
        if self.current_slot != 0xFFFFFFFF:
            best = 0
            if self.slots[0].predicted_vsync <= target_vsync:
                self.cpu_selected_slot = 0
                best = self.slots[0].predicted_vsync
            if best <= self.slots[1].predicted_vsync <= target_vsync:
                self.cpu_selected_slot = 1
                best = self.slots[1].predicted_vsync
            if best <= self.slots[2].predicted_vsync <= target_vsync:
                self.cpu_selected_slot = 2

        # Comp32DF0_B (0x14006CD75)
        if self.current_slot != 0xFFFFFFFF:
            gpu_slot = self.current_slot
            if self.slots[gpu_slot].predicted_vsync == target_vsync:
                self.active_slot = gpu_slot
            else:
                self.active_slot = self.cpu_selected_slot

        # CompMarkDone (0x140127D2F..0x1401281A8): only track appFrameId > m_nLastFlushedAppFrameId ([rsi+0x4B4C])
        for s in self.slots:
            if s.app_frame_id > self.last_flushed_id and s.app_frame_id not in self.pending:
                self.pending[s.app_frame_id] = PendingEntry(s.app_frame_id)

        active_id = self.slots[self.active_slot].app_frame_id
        if active_id > self.last_flushed_id and active_id in self.pending:
            entry = self.pending[active_id]
            entry.presents += 1
            self.total_presents += 1
            dropped_inc = 0 if vsync_delta == 1 else max(vsync_delta - 1, 1)
            entry.dropped += dropped_inc
            self.total_dropped += dropped_inc

            for fid in sorted(self.pending):
                if fid < active_id:
                    self.pending[fid].done = True

            for fid in sorted(list(self.pending)):
                if self.pending[fid].done:
                    popped = self.pending.pop(fid)
                    self.last_flushed_id = max(self.last_flushed_id, popped.app_frame_id)
                    self.completed.append(popped)

    def get_frame_timing_latest(self) -> tuple[int, int]:
        if not self.completed:
            return (0, 0)
        latest = self.completed[-1]
        return (latest.app_frame_id, latest.presents)


class OpenVrVsyncSlotSelectionTests(unittest.TestCase):
    def _run_cadence(self, *, vsync_enabled: bool, app_frames: int = 30, ticks_per_frame: int = 5) -> tuple[SteamVrCompositorModel, list[tuple[int, int, int]]]:
        comp = SteamVrCompositorModel(vsync_enabled=vsync_enabled)
        samples: list[tuple[int, int, int]] = []
        for frame in range(1, app_frames + 1):
            slot, fid, sub_v, pred_v = comp.app_wait_get_poses()
            # Simulate D3D12OpenVRFixture ~58ms cadence (~5 vsyncs/frame)
            for _ in range(ticks_per_frame - 2):
                comp.compositor_tick()
            comp.app_submit(slot, fid, sub_v, pred_v)
            for _ in range(2):
                comp.compositor_tick()
            idx, presents = comp.get_frame_timing_latest()
            samples.append((frame, idx, presents))
        return comp, samples

    def test_zero_vsync_locks_slot2_with_modulo3_jumps_and_zero_presents(self) -> None:
        comp, samples = self._run_cadence(vsync_enabled=False, app_frames=30)
        # Every single present is counted dropped when m_nVsyncCount stays 0.
        self.assertGreater(comp.total_presents, 0)
        self.assertEqual(comp.total_dropped, comp.total_presents)
        # Active slot permanently locks onto slot 2.
        self.assertEqual(comp.active_slot, 2)
        # From frame 6 onward, GetFrameTiming(&t, 0) freezes for 2 frames then jumps +3 with presents == 0.
        steady = samples[5:]
        deltas = [steady[i][1] - steady[i - 1][1] for i in range(1, len(steady))]
        self.assertIn(0, deltas)
        self.assertIn(3, deltas)
        self.assertTrue(all(d in (0, 3) for d in deltas), f"Unexpected deltas: {deltas}")
        self.assertTrue(all(pres == 0 for _, _, pres in steady), f"Expected 0 presents, got: {steady}")

    def test_live_vsync_advances_every_frame_with_nonzero_presents_and_zero_drops(self) -> None:
        comp, samples = self._run_cadence(vsync_enabled=True, app_frames=30)
        self.assertGreater(comp.total_presents, 0)
        self.assertEqual(comp.total_dropped, 0)
        # After initial 2-frame startup latency, every single app frame advances +1 with presents >= 1.
        steady = samples[4:]
        deltas = [steady[i][1] - steady[i - 1][1] for i in range(1, len(steady))]
        self.assertTrue(all(d == 1 for d in deltas), f"Expected +1 every frame, got: {deltas}")
        self.assertTrue(all(pres >= 1 for _, _, pres in steady), f"Expected presents >= 1, got: {steady}")


if __name__ == "__main__":
    unittest.main()
