import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

import numpy as np

from diagnostics.run_smoke import Smoke, hashes
from diagnostics.smoke_scenarios import check_placement, check_title, selected, verify_submissions
from diagnostics.verify_live_tracking import fixture_rotation


class SmokeChecks(unittest.TestCase):
    def setUp(self):
        temp = TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        base = Path(temp.name)
        self.run_case = Smoke("OuterWilds", base, base, base)
        self.run_case.folder.mkdir()
        self.run_case.pid = 123

    def test_unknown_title_refuses_confirm(self):
        for fire, size in [(False, 783), (True, 1565)]:
            for eye in [0, 1]:
                with self.assertRaises(ValueError):
                    selected(np.zeros((size, size, 3), dtype=np.uint8), eye, fire)
                with self.assertRaises(ValueError):
                    selected(np.zeros((1, 1, 3), dtype=np.uint8), eye, fire)

    def test_outer_title_requires_arrows_and_text_in_the_selected_row(self):
        # Synthetic white pixel counts from the rejected right eye. No game assets.
        title = np.zeros((783, 783, 3), dtype=np.uint8)
        for x, count in [(30, 96), (56, 43), (67, 43), (76, 57), (98, 38), (107, 43),
                         (118, 38), (127, 37), (136, 38), (148, 20), (152, 36), (161, 16),
                         (167, 42), (181, 37), (197, 96)]:
            title[395:406, x:x+count//11] = 255
            title[395:395+count%11, x+count//11] = 255
        selected(title, 1, False)
        merged = title.copy()
        merged[395, 104:108] = 255
        with self.assertRaisesRegex(ValueError, "outline"):
            selected(merged, 1, False)
        for shifted in (np.roll(title, 16, axis=0), np.roll(title, 10, axis=1)):
            with self.assertRaises(ValueError):
                selected(shifted, 1, False)
        # Moving an arrow inside the same broad screen bin preserves its count.
        title[:, 10:27] = title[:, 30:47]
        title[:, 30:47] = 0
        with self.assertRaises(ValueError):
            selected(title, 1, False)

    def test_camera_and_focus_before_reading_menu(self):
        folder = self.run_case.folder
        (folder / "expedition.frame").write_text("12")
        images = folder / "UnityVR-evidence"
        images.mkdir()
        for camera, focus in [("PlayerCamera", True), ("Camera", False)]:
            (images / "capture-diagnostics-12.json").write_text(json.dumps(
                dict(selectedCamera=camera, applicationFocused=focus)))
            with self.assertRaisesRegex(ValueError, "focused title"):
                check_title(folder, False)

    def test_missing_ownership_never_stops(self):
        with patch.object(self.run_case, "command") as call:
            with self.assertRaises(RuntimeError):
                self.run_case.stop({})
            call.assert_not_called()

    def test_canted_placement_rejects_independent_pose_view_and_ui_errors(self):
        identity, zero = [0, 0, 0, 1], [0, 0, 0]
        data = dict(evidenceVersion=2, retainGameTilt=True, unitsPerMeter=1, baseRotation=identity,
                    headRotation=identity, originRotation=identity, basePosition=zero,
                    originPosition=zero, headPosition=zero, cameraOffsetMm=zero,
                    eyeViewReads=[1, 1], sliceViewReads=[1, 1], eyeViews=[], sliceBefore=[],
                    sliceViews=[], sliceProjections=[])
        details = dict(applicationFocused=True, overlayCapture=dict(depthSlice=True, planeDistance=2),
                       projectionRaw=[])
        eyes = []
        flip = np.diag([1, 1, -1])
        for i, sign in enumerate((-1, 1)):
            basis = fixture_rotation(i, True)
            pos = np.array([sign*.032, 0, 0])
            eyes.append(np.column_stack((flip @ basis @ flip, pos)).ravel().tolist())
            angle = np.deg2rad(sign*2.5)
            data[f"eye{i}Rotation"] = [0, np.sin(angle), 0, np.cos(angle)]
            data[f"eye{i}Position"] = pos.tolist()
            for key, center in (("eyeViews", pos), ("sliceBefore", pos/8+[0, 0, -8]),
                                ("sliceViews", pos/8+[0, 0, -8])):
                view = np.eye(4)
                view[:3, :3] = flip @ basis.T
                view[:3, 3] = -view[:3, :3] @ center
                data[key].append(view.tolist())
            projection = np.eye(4)
            projection[3] = [0, 0, -1, 0]
            details["projectionRaw"].append(dict(beforeRenderCallback=projection.tolist()))
            projection[2] = np.array([basis[2, 0], 0, -basis[2, 2], -.25]) * 120
            data["sliceProjections"].append(projection.tolist())
        self.assertEqual(check_placement(data, details, eyes)[0], 0)
        data["eye1Position"][0] += .001
        with self.assertRaisesRegex(ValueError, "eye transform"):
            check_placement(data, details, eyes)
        data["eye1Position"][0] = .032
        data["eyeViews"][0][0][3] += .001
        with self.assertRaisesRegex(ValueError, "pre-render view"):
            check_placement(data, details, eyes)
        data["eyeViews"][0][0][3] -= .001
        data["sliceViews"][1][0][3] += .001
        with self.assertRaisesRegex(ValueError, "UI alignment"):
            check_placement(data, details, eyes)

    @patch("diagnostics.smoke_scenarios.check_placement", return_value=(.01, .02, .3))
    @patch("diagnostics.smoke_scenarios.completed_captures")
    @patch("diagnostics.smoke_scenarios.compare")
    def test_submission_audit(self, compare, completed, placement):
        folder = self.run_case.folder
        images = folder / "UnityVR-evidence"
        images.mkdir()
        (folder/"receipt.yaml").write_text("process_id: 123")
        probe = dict(valid=True, serial="unityvr-diagnostic-simulated-hmd-001",
                     focusProcess=123, lastRenderer=123, eyeToHead=[[1], [2]])
        for i in range(2):
            (folder/f"probe-smoke-{i}.json").write_text(json.dumps(probe))
        completed.return_value = []
        for frame, label in enumerate(("expedition", "walk", "roast", "partialBefore", "fullBefore"), 1):
            (folder / (label+".frame")).write_text(str(frame))
            completed.return_value.append(images / f"capture-{frame}.json")
            completed.return_value[-1].write_text("{}")
            (images / f"capture-diagnostics-{frame}.json").write_text(json.dumps({
                "overlayCapture": {"rectCount": frame, "unexpectedGeometryChanges": 0}
            }))
        compare.return_value = {"eyes": {"left": {"changed_pixels": 1}, "right": {"changed_pixels": 2}}}
        self.assertEqual(verify_submissions(folder, "OuterWilds"), dict(submittedPairs=5, rectRange=[1, 5],
                         maxEyeAxisErrorMm=.01, maxViewAxisErrorMm=.02, maxSliceResidualUm=.3))
        self.assertEqual(placement.call_count, 5)
        for changed in [dict(lastRenderer=124), dict(eyeToHead=[[2], [1]])]:
            (folder/"probe-smoke-1.json").write_text(json.dumps(probe | changed))
            with self.assertRaisesRegex(ValueError, "matching simulator probes"):
                verify_submissions(folder, "OuterWilds")
        (folder/"probe-smoke-1.json").write_text(json.dumps(probe))
        compare.return_value["eyes"]["right"]["changed_pixels"] = 0
        with self.assertRaisesRegex(ValueError, "No visible UI"):
            verify_submissions(folder, "OuterWilds")
        completed.return_value.pop()
        with self.assertRaisesRegex(ValueError, "capture sequence"):
            verify_submissions(folder, "OuterWilds")

    @patch("diagnostics.run_smoke.subprocess.run")
    def test_probe_without_arguments(self, call):
        call.return_value.returncode = 0
        call.return_value.stdout = b'{"valid":true}'
        self.assertEqual(json.loads(self.run_case.command("VRProbe.exe")), {"valid": True})

    def test_stop_requires_hashes_and_receipt(self):
        case = self.run_case
        (case.folder / "session.yaml").touch()
        target = case.base / "file"
        target.write_bytes(b"original")
        expected = hashes([target])
        receipt = dict(state="stopped", process_alive="false", deployment_restored="true",
                       cleanup_complete="false")
        with patch.object(case, "command", side_effect=lambda *a, **k: json.dumps(receipt)):
            with self.assertRaises(ValueError):
                case.stop(expected)
            receipt["cleanup_complete"] = "true"
            target.write_bytes(b"changed")
            with self.assertRaises(ValueError):
                case.stop(expected)
            self.assertFalse(case.details["restored"])
            target.write_bytes(b"original")
            case.stop(expected)
            self.assertTrue(case.details["restored"])

    @patch("diagnostics.run_smoke.time.sleep")
    def test_focus_and_progress_required(self, sleep):
        case = self.run_case
        status = case.folder / "injector-status.yaml"
        probe = dict(valid=True, serial="unityvr-diagnostic-simulated-hmd-001",
                     focusProcess=124, lastRenderer=123)
        def tick(_):
            status.write_text(json.dumps(dict(process_id=123, submitted_pairs=sleep.call_count,
                                              rendering_active=True)))
        sleep.side_effect = tick
        with patch.object(case, "command", side_effect=lambda *a, **k: json.dumps(probe)):
            with patch("diagnostics.run_smoke.time.monotonic", side_effect=[0, 1, 2, 50]):
                with self.assertRaises(TimeoutError):
                    case.ready()
            probe["focusProcess"] = 123
            case.ready()
        self.assertEqual(sleep.call_count, 4)
        self.assertEqual(len(list(case.folder.glob("probe-smoke-*.json"))), 2)
