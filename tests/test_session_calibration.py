"""Public controller/console and real managed producer logic with synthetic poses."""
from pathlib import Path
import subprocess
import tempfile
import time
import unittest

import yaml


ROOT = Path(__file__).resolve().parents[1]
BIN = ROOT / "frontend/UGEVR.Frontend/bin/Release/net10.0"
CLI = BIN / "UGEVR.Controller.exe"
UI = BIN / "UGEVR.Frontend.exe"
PRODUCER = ROOT / "tests/ManagedBoundary/bin/Release/net10.0/ManagedBoundary.exe"
AXES = ("calibration_horizontal_m", "calibration_height_m", "calibration_yaw_deg", "calibration_horizon_xyzw")


class Calibration(unittest.TestCase):
    def call(self, *args, code=0, reply=""):
        result = subprocess.run(args, input=reply, capture_output=True, text=True, timeout=25)
        self.assertEqual(result.returncode, code, result.stdout + result.stderr)
        return result.stdout

    def test_independent_live_commands_and_camera_replacement(self):
        with tempfile.TemporaryDirectory(prefix="UGEVR calibration ") as directory:
            root = Path(directory)
            session = root / "session"
            store = root / "profiles"
            identity = ("--game-id", "steam:383870", "--storage-root", store)
            self.call(CLI, "profile", "save", *identity, "--scope", "personal", "--expected-revision", "0",
                      "--setting", "Tracking.UnitsPerMeter", "--value", "1.75")
            try:
                start = yaml.safe_load(self.call(
                    CLI, "launch", "--exe", PRODUCER, "--prepared", "true", "--game-arg", "--calibration-producer",
                    "--session-dir", session, "--render-scale", "1.25", "--timeout-seconds", "10", *identity))
                run = start["run_id"]
                self.assertEqual(start["calibration_state"], "calibrated")
                self.assertEqual(start["calibration_source"], "initial")
                self.assertEqual(start["calibration_revision"], "0")
                self.assertEqual(start["calibration_camera_selection"], "1")
                prior = tuple(start[key] for key in AXES)
                self.assertEqual(prior, ("1,3", "2", "0", "0,0,0,1"))

                def configure(operation, code=0):
                    return yaml.safe_load(self.call(
                        CLI, "configure", "--session-dir", session, "--expected-run-id", run,
                        "--enabled", "true", "--recenter", operation, "--timeout-seconds", "5", code=code))

                for revision, (operation, axis) in enumerate(
                        (("height", 1), ("horizontal", 0), ("yaw", 2), ("horizon", 3)), 1):
                    receipt = configure(operation)
                    self.assertEqual(receipt["operation_result"], "acknowledged")
                    self.assertEqual(receipt["calibration_source"], "session")
                    self.assertEqual(receipt["calibration_operation"], operation)
                    self.assertEqual(receipt["calibration_revision"], str(revision))
                    self.assertEqual(receipt["Tracking_UnitsPerMeter"], "1.75")
                    self.assertEqual(receipt["render_scale"], "1.25")
                    current = tuple(receipt[key] for key in AXES)
                    self.assertEqual([i for i, (before, after) in enumerate(zip(prior, current)) if before != after], [axis])
                    prior = current
                self.assertEqual(prior[:2], ("-2,7", "1.5"))
                self.assertAlmostEqual(float(prior[2]), 60)
                self.assertNotEqual(prior[3], "0,0,0,1")

                for action, token in (("replace-camera", "2"), ("destroy-camera", "0"),
                                      ("replace-camera", "3"), ("clear-camera", "0"), ("replace-camera", "4")):
                    (session / action).touch()
                    deadline = time.monotonic() + 8
                    while time.monotonic() < deadline:
                        after = yaml.safe_load(self.call(CLI, "status", "--session-dir", session))
                        if after.get("calibration_camera_selection") == token:
                            break
                        time.sleep(.1)
                    else:
                        self.fail(f"{action} did not report camera selection {token}")
                    self.assertEqual(tuple(after[key] for key in AXES), prior)
                    self.assertEqual(after["calibration_revision"], "4")
                shown = self.call(UI, "session", session)
                self.assertIn("Origin X/Z (m)", shown)
                self.assertIn("horizon (revision 4)", shown)

                disabled = yaml.safe_load(self.call(CLI, "disable", "--session-dir", session, "--expected-run-id", run))
                self.assertEqual(disabled["calibration_camera_selection"], "0")
                self.assertEqual(tuple(disabled[key] for key in AXES), prior)
                self.assertEqual(disabled["calibration_revision"], "4")
                (session / "wrong-calibration-ack").touch()
                self.assertIn("calibration does not match", configure("height", code=2)["error"])
            finally:
                if session.is_dir():
                    (session / "fixture-exit").touch()
                    self.call(CLI, "stop", "--session-dir", session, "--timeout-seconds", "10")


if __name__ == "__main__":
    unittest.main()
