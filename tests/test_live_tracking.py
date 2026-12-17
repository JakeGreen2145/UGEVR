"""Independent fixed-pose geometry and submission fixtures."""
import json
import math
from pathlib import Path
import tempfile
import unittest

import numpy as np
from PIL import Image

from diagnostics.measure_simulated_eyes import completed_captures, view_center
from diagnostics.verify_outer_menu import check_menu_admissions
from diagnostics.verify_live_tracking import (check_feed_states, check_pair, check_recenter_input,
                                              check_repeat_input, check_status_observations)


class LiveTrackingCapture(unittest.TestCase):
    def test_camera_observations_follow_shortcut_and_session(self):
        session = dict(run="one", pid=7, start="123", camera={"start": "2"})
        sample = dict(run_id="one", process_id="7", process_start_utc_ticks="123", injector_status="fresh",
                      injector_error="", submitted_pairs="10", camera_shortcut_count="0",
                      acknowledged_revision="0", camera_offset="2:40,0,-80")
        folder = self.folder / "status-observations"
        folder.mkdir()
        (folder / "0.yaml").write_text(json.dumps(sample))
        second = dict(sample, submitted_pairs="11", camera_shortcut_count="1", camera_offset="1:0,50,0")
        (folder / "1.yaml").write_text(json.dumps(second))
        self.assertEqual(check_status_observations(self.folder, session), 2)
        for field, value in (("process_id", "8"), ("submitted_pairs", "9"), ("injector_status", "missing"),
                             ("camera_offset", "2:40,0,-80"), ("camera_shortcut_count", "5")):
            (folder / "1.yaml").write_text(json.dumps({**second, field: value}))
            with self.subTest(field=field), self.assertRaises(ValueError):
                check_status_observations(self.folder, session)

    def test_feed_status_during_gamepad_replacement(self):
        states = {"disabled-1.txt": "releasing", "enabled-1.txt": "waiting",
                  "resumed-1.txt": "active", "gesture-1.yaml": "active", "locked-1.yaml": "active"}
        self.assertEqual(check_feed_states(states), states)
        self.assertEqual(check_feed_states(dict.fromkeys(states)), {})
        for name, invalid in zip(states, ["active", "stopped", "waiting", None, "expired"]):
            with self.subTest(name=name), self.assertRaises(ValueError):
                check_feed_states({**states, name: invalid})

    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.folder = Path(tmp.name)
        identity = [0, 0, 0, 1]
        self.data = dict(frame=7, gameCameraRestored=True, unitsPerMeter=1.5,
                         cameraSlot="1", cameraOffsetMm=[0, 50, 0], retainGameTilt=False,
                         headPosition=[0, 1.7, 0], originPosition=[0, 1.7, 0],
                         headRotation=identity, originRotation=identity,
                         basePosition=[1, 2, 3], baseRotation=[0, 0, math.sqrt(.5), math.sqrt(.5)],
                         eye0Position=[.952, 2.075, 3], eye1Position=[1.048, 2.075, 3],
                         eye0Rotation=identity, eye1Rotation=identity)
        (self.folder / "capture-diagnostics-7.json").write_text(json.dumps(dict(applicationFocused=True)))
        for index, side in enumerate(("left", "right")):
            image = Image.new("RGB", (2, 2))
            image.putpixel((index, 0), (128, 32, 64))
            image.save(self.folder / f"eye-{index}-7.png")
            image.transpose(Image.Transpose.FLIP_TOP_BOTTOM).save(
                self.folder / f"compositor-{side}-7.bmp-submitted.bmp")

    def check(self, **changes):
        captured = dict(self.data, **changes)
        (self.folder / "capture-7.json").write_text(json.dumps(captured))
        return check_pair(self.folder, 7, 1.5, False, "1", [0, 50, 0])

    def test_report_position_miss_still_checks_submission(self):
        with self.assertRaises(AssertionError):
            self.check(eye0Position=[.951, 2.075, 3])
        failures = []
        args = self.folder, 7, 1.5, False, "1", [0, 50, 0]
        check_pair(*args, position_failures=failures)
        self.assertEqual([(v["frame"], v["side"]) for v in failures], [(7, "left")])
        Image.new("RGB", (2, 2)).save(self.folder / "compositor-right-7.bmp-submitted.bmp")
        with self.assertRaisesRegex(ValueError, "Submission mismatch"):
            check_pair(*args, position_failures=[])

    def test_upright_basis_and_scaled_separation(self):
        self.assertLess(self.check(), 1e-10)
        for change in (dict(eye1Position=[1.032, 2.075, 3]),
                       dict(eye0Rotation=self.data["baseRotation"]), dict(originPosition=[0, 1.6, 0])):
            with self.subTest(change=change), self.assertRaises(AssertionError):
                self.check(**change)

    def test_render_matrix_recovers_center_and_rejects_bad_observations(self):
        basis = np.array([[0, 0, -1], [0, 1, 0], [1, 0, 0]])
        view = [[0, 0, 1, 5.5], [0, 1, 0, -502], [1, 0, 0, -16], [0, 0, 0, 1]]
        data = dict(eyeViewReads=[1, 1], eyeViews=[view, view])
        np.testing.assert_array_equal(view_center(data, 0, basis), [16, 502, -5.5])
        with self.assertRaises(AssertionError):
            view_center(data, 1, np.eye(3))
        for reads in ([0, 1], [1, 2]):
            with self.assertRaises(ValueError):
                view_center(dict(data, eyeViewReads=reads), 0, basis)
        view[3][2] = 1
        with self.assertRaises(ValueError):
            view_center(data, 0, basis)

    def test_session_requires_every_capture_receipt_and_both_submissions(self):
        self.check()
        self.assertEqual(completed_captures(self.folder), [self.folder / "capture-7.json"])
        for path in list(self.folder.iterdir()):
            with self.subTest(file=path.name):
                original = path.read_bytes()
                path.unlink()
                with self.assertRaisesRegex(ValueError, "Incomplete capture set.*7"):
                    completed_captures(self.folder)
                path.write_bytes(original)

    def test_live_receipt_alone_cannot_pass(self):
        for change in (dict(retainGameTilt=True), dict(gameCameraRestored=False), dict(cameraSlot="2")):
            with self.subTest(change=change), self.assertRaises(ValueError):
                self.check(**change)
        Image.new("RGB", (2, 2)).save(self.folder / "compositor-right-7.bmp-submitted.bmp")
        with self.assertRaisesRegex(ValueError, "Submission mismatch at right"):
            self.check()

    def test_recenter_input_requires_both_admissions_and_no_gamepad_events(self):
        log = ("INPUT_DIAGNOSTIC profile=example status=active resumed=False queues=0 cleanup=added\n"
               "CAMERA_SHORTCUT count=1 recenter=position_and_yaw\n"
               "CAMERA_SHORTCUT count=2 recenter=position_and_yaw\n"
               "INPUT_DIAGNOSTIC profile=example status=complete resumed=False queues=0 neutralObserved=True removeAttempts=1 cleanup=owned_device_and_layout_removed\n"
               "INPUT_DIAGNOSTIC profile=example status=active resumed=True queues=0 cleanup=added\n"
               "INPUT_DIAGNOSTIC profile=example status=complete resumed=True queues=0 neutralObserved=True removeAttempts=1 cleanup=owned_device_and_layout_removed\n")
        self.assertEqual(check_recenter_input(log)["queued_events"], 0)
        for broken in (log.replace("queues=0", "queues=1", 1), log.replace("resumed=True", "resumed=False"),
                       log.replace("count=2", "count=1"), log.replace("neutralObserved=True", "neutralObserved=False")):
            with self.assertRaises(ValueError):
                check_recenter_input(broken)
        recovery = log.replace("resumed=True queues=0 cleanup=added",
            "resumed=True addAttempts=2 queues=0 cleanup=added;firstAddCleanup=owned_device_and_layout_removed;"
            "current=not_required;addFailures=1;removeFailures=0;layoutRegisters=1;layoutRemoves=1;addFailureStage=add_device;")
        recovery = recovery.replace("resumed=True queues=0 neutralObserved=True removeAttempts=1",
                                    "resumed=True queues=0 neutralObserved=True removeAttempts=2")
        self.assertEqual(check_recenter_input(recovery)["recovered_adds"], ["resume"])
        with self.assertRaises(ValueError):
            check_recenter_input(recovery.replace("addAttempts=2", "addAttempts=3"))

    def test_menu_retry_requires_explicit_admission_and_cleanup(self):
        lines = []
        for i in range(4):
            header = ("INPUT_DIAGNOSTIC profile=outer-1.4.1-dual-hand-a-west-triggers-south-east-sticks-v1 "
                      f"sourceAxes=unavailable status=complete resumed={i > 0} resumeCount={i} ")
            attempts = 2 if i == 2 else 1
            if i == 2:
                lines.append(header.replace("status=complete", "status=active") +
                             "addAttempts=2 cleanup=owned_device_added;firstAddCleanup=owned_device_and_layout_removed;"
                             "current=not_required;addFailures=1;removeFailures=0;layoutRegisters=1;layoutRemoves=1;"
                             "addFailureStage=add_device;addFailureType=other")
            lines.append(header + "reason=session_disabled pairReason=not_read neutralReads=3 requiredNeutralReads=3 "
                         f"addAttempts={attempts} queues={10 if i == 3 else 0} releaseAttempts=1 "
                         f"neutralObserved=True removeAttempts={attempts} cleanup=owned_device_and_layout_removed")
        log = "\n".join(lines)
        self.assertEqual(check_menu_admissions(log, [2]), [2])
        with self.assertRaises(ValueError):
            check_menu_admissions(log)
        for field, replacement in (("removeFailures=0", "removeFailures=1"), ("queues=10", "queues=9"),
                                   ("removeAttempts=2", "removeAttempts=1"), ("neutralReads=3", "neutralReads=1"),
                                   ("addFailureStage=add_device", "addFailureStage=unknown")):
            with self.subTest(field=field), self.assertRaises(ValueError):
                check_menu_admissions(log.replace(field, replacement), [2])

    def test_every_device_requires_admission_and_release(self):
        lines = []
        for i, preset in enumerate(("1:0,50,0", "3:-30,25,50", "2:40,0,-80", "1:0,50,0")):
            device = f"INPUT_DIAGNOSTIC profile=test resumeCount={i} queues=0 "
            lines.extend([device + "status=active neutralReads=3 addAttempts=1",
                          f"CAMERA_SHORTCUT count={i+1} offset={preset}",
                          device + "status=complete reason=session_disabled neutralObserved=True "
                          "removeAttempts=1 cleanup=owned_device_and_layout_removed"])
        log = "\n".join(lines)
        self.assertEqual(check_repeat_input(log, False)["queued_events"], 0)
        for field, wrong in (("resumeCount=2", "resumeCount=1"), ("neutralReads=3", "neutralReads=2"),
                             ("count=4", "count=3"), ("neutralObserved=True", "neutralObserved=False"),
                             ("queues=0", "queues=1"), ("reason=session_disabled", "reason=focus_lost")):
            with self.subTest(field=field), self.assertRaises(ValueError):
                check_repeat_input(log.replace(field, wrong, 1), False)

    def test_moved_head_recenter_preserves_camera_slot(self):
        # Equal head and origin cancel in both position and orientation.
        moved = [.2, 1.88, .12]
        yaw = [0, -math.sin(math.pi/12), 0, math.cos(math.pi/12)]
        self.data.update(headPosition=moved, headRotation=yaw, originPosition=moved, originRotation=yaw)
        path = self.folder / "capture-7.json"
        path.write_text(json.dumps(self.data))
        self.assertLess(check_pair(self.folder, 7, 1.5, False, "1", [0, 50, 0],
                                   head_moved=True, origin_moved=True), 1e-10)
        with self.assertRaises(AssertionError):
            check_pair(self.folder, 7, 1.5, False, "1", [0, 50, 0], head_moved=True)
        path.write_text(json.dumps(dict(self.data, eye0Position=[1.152, 2.255, 3.12])))
        with self.assertRaises(AssertionError):
            check_pair(self.folder, 7, 1.5, False, "1", [0, 50, 0], head_moved=True, origin_moved=True)
