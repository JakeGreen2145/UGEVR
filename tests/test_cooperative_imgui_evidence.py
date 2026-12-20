from pathlib import Path
import tempfile
import unittest

from diagnostics.replay_cooperative_imgui_evidence import (
    CONFIRM_TRACE, RECOVERY_TRACE, TRACE,
    replay_managed, replay_presented_input, replay_recovery, replay_retained,
)
from tests import test_world_canvas_evidence as world_checks


class ManagedDrawFixture(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)
        ordinary = bytes((13, 37, 71, 255)) + bytes((16 * 12 - 1) * 4)
        (self.root / "ordinary-before.rgba").write_bytes(ordinary)
        (self.root / "ordinary-after.rgba").write_bytes(ordinary)
        private = bytearray(16 * 12 * 4)
        for row in range(4, 8):
            start = (row * 16 + 5) * 4
            private[start:start + 24] = bytes((0, 0, 255, 255)) * 6
        (self.root / "private.rgba").write_bytes(private)
        (self.root / "trace.txt").write_text(TRACE, encoding="utf-8")


class CooperativeImguiReplayChecks(ManagedDrawFixture):
    def test_exact_ordinary_and_private_frames(self):
        result = replay_managed(self.root)
        self.assertEqual(result["scope"], "managed stand-in")
        self.assertEqual(result["private_pixels"], 24)

    def test_ordinary_marker_leak_is_refused(self):
        path = self.root / "ordinary-after.rgba"
        image = path.read_bytes()
        path.write_bytes(image[:-4] + bytes((0, 0, 255, 255)))
        with self.assertRaisesRegex(ValueError, "ordinary pass"):
            replay_managed(self.root)

    def test_transparent_outside_and_actual_marker_are_required(self):
        path = self.root / "private.rgba"
        image = path.read_bytes()
        interior = (5 * 16 + 6) * 4
        for case, changed in (("outside", bytes((255, 0, 0, 255)) + image[4:]),
                              ("interior", image[:interior] + bytes(4) + image[interior + 4:])):
            with self.subTest(case=case), self.assertRaisesRegex(ValueError, "private target"):
                path.write_bytes(changed)
                replay_managed(self.root)

    def test_failure_restoration_trace_is_required(self):
        path = self.root / "trace.txt"
        path.write_text(TRACE.replace("draw-fault-restored\n", ""), encoding="utf-8")
        with self.assertRaisesRegex(ValueError, "restoration trace"):
            replay_managed(self.root)

    def test_retained_overlay_eye_with_desktop_repaint_leak_is_refused(self):
        evidence = world_checks.WorldCanvasEvidenceChecks()
        evidence.setUp()
        self.addCleanup(evidence.doCleanups)
        self.assertEqual(replay_retained(evidence.root)["frames"], 16)
        path = evidence.root / "follow-half-0.rgb"
        data = path.read_bytes()
        path.write_bytes(bytes((0, 0, 255)) + data[3:])
        with self.assertRaisesRegex(ValueError, "desktop IMGUI marker"):
            replay_retained(evidence.root)


class CooperativeHudRecoveryReplayChecks(ManagedDrawFixture):
    def setUp(self):
        super().setUp()
        path = self.root / "private.rgba"
        blue = path.read_bytes()
        path.rename(self.root / "first.rgba")
        (self.root / "after-failure.rgba").write_bytes(blue)
        green = bytearray(16 * 12 * 4)
        for row in range(4, 8):
            start = (row * 16 + 5) * 4
            green[start:start + 24] = bytes((0, 255, 0, 255)) * 6
        (self.root / "recovered.rgba").write_bytes(green)
        (self.root / "trace.txt").write_text(RECOVERY_TRACE, encoding="utf-8")

    def test_recovery_publishes_only_complete_replacement(self):
        frames = replay_recovery(self.root)["frames"]
        self.assertEqual(frames["first.rgba"], frames["after-failure.rgba"])
        self.assertNotEqual(frames["first.rgba"], frames["recovered.rgba"])

    def test_partial_failed_target_never_qualifies_as_published(self):
        path = self.root / "after-failure.rgba"
        image = path.read_bytes()
        (self.root / "after-failure.rgba").write_bytes(image[:16*6*4] + bytes(16*6*4))
        with self.assertRaisesRegex(ValueError, "failed back-buffer"):
            replay_recovery(self.root)

    def test_recovery_requires_new_pixels_and_revocation_trace(self):
        (self.root / "recovered.rgba").write_bytes((self.root / "first.rgba").read_bytes())
        with self.assertRaisesRegex(ValueError, "private target marker"):
            replay_recovery(self.root)
        (self.root / "trace.txt").write_text(RECOVERY_TRACE.replace("source-revoked\n", ""), encoding="utf-8")
        with self.assertRaisesRegex(ValueError, "restoration trace"):
            replay_recovery(self.root)


class CooperativeHudPresentedInputReplayChecks(unittest.TestCase):
    def setUp(self):
        self.evidence = CooperativeHudRecoveryReplayChecks()
        self.evidence.setUp()
        self.addCleanup(self.evidence.doCleanups)
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)
        self.trace = self.root / "confirm-trace.txt"
        self.trace.write_text(CONFIRM_TRACE, encoding="utf-8")
        recovery = self.root / "recovery"
        recovery.mkdir()
        for path in self.evidence.root.iterdir():
            (recovery / path.name).write_bytes(path.read_bytes())

    def test_exact_receipts_and_six_intended_edges(self):
        result = replay_presented_input(self.root)
        self.assertEqual(result["accepted"], [
            "first-press", "retained-press", "continuous-route-press",
            "focus-press", "source-press", "resource-press",
        ])

    def test_stale_receipt_and_held_rearm_refused(self):
        for denied in ("reused-stale", "focus-return-held", "reset-same-route-held", "resource-return-held"):
            with self.subTest(denied=denied):
                self.trace.write_text(CONFIRM_TRACE.replace(denied + " 0", denied + " 1"), encoding="utf-8")
                with self.assertRaisesRegex(ValueError, "confirm trace"):
                    replay_presented_input(self.root)

    def test_input_trace_does_not_replace_frame_evidence(self):
        path = self.root / "recovery" / "after-failure.rgba"
        path.write_bytes(bytes(16 * 12 * 4))
        with self.assertRaisesRegex(ValueError, "failed back-buffer"):
            replay_presented_input(self.root)
