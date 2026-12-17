import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

import numpy as np

from diagnostics.run_smoke import Smoke, hashes
from diagnostics.smoke_scenarios import check_title, selected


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
