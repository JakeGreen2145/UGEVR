"""Run the real console frontend against a disposable controller test child."""
from pathlib import Path
import subprocess
import tempfile
import time
from threading import Timer
import unittest

import yaml


ROOT = Path(__file__).resolve().parents[1]
BIN = ROOT / "frontend/UGEVR.Frontend/bin/Release/net10.0"
UI = BIN / "UGEVR.Frontend.exe"
CLI = BIN / "UGEVR.Controller.exe"
CHILD = ROOT / "controller/checks/UGEVR.Controller.Checks/bin/Release/net10.0/UGEVR.Controller.Checks.exe"


class ProfileReview(unittest.TestCase):
    def call(self, *args, reply="", expected=0):
        result = subprocess.run(args, input=reply, capture_output=True, text=True, timeout=20)
        self.assertEqual(result.returncode, expected, result.stdout + result.stderr)
        return result.stdout

    def test_review(self):
        with tempfile.TemporaryDirectory(prefix="UGEVR profile ") as root:
            session = Path(root) / "session"
            command = session / "command.txt"
            selection = ["--storage-root", Path(root) / "store", "--game-id", "steam:123"]
            review = [UI, "review-profile", "--session-dir", session, *selection]

            def save(revision, key, value):
                self.call(CLI, "profile", "save", *selection, "--scope", "personal", "--setting", key,
                          "--value", value, "--expected-revision", str(revision))

            save(0, "Rendering.RenderScale", "1")
            try:
                receipt = self.call(CLI, "launch", "--exe", CHILD, "--game-arg", "child", "--game-arg",
                                    "frontend-profile", "--prepared", "true", "--session-dir", session,
                                    *selection, "--timeout-seconds", "10")
                confirm = "APPLY " + yaml.safe_load(receipt)["run_id"] + "\n"
                self.assertIn("already match", self.call(*review))
                save(1, "Tracking.UnitsPerMeter", "2")
                cancelled = self.call(*review, expected=2)
                self.assertIn("saved 2 (personal, live)", cancelled)
                self.assertIn("Cancelled", cancelled)
                with subprocess.Popen(review, stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True) as prompt:
                    deadline = Timer(20, prompt.kill)
                    deadline.start()
                    try:
                        for line in prompt.stdout:
                            if line.startswith("Type " + confirm.strip()):
                                break
                        else:
                            self.fail("Missing apply prompt")
                        save(2, "Tracking.UnitsPerMeter", "3")
                        output, _ = prompt.communicate(confirm, timeout=15)
                        self.assertEqual(prompt.returncode, 2, output)
                        self.assertIn("preview is stale", output)
                        self.assertFalse(command.exists())
                    finally:
                        deadline.cancel()
                        if prompt.poll() is None:
                            prompt.stdin.close()
                self.assertIn("Settings acknowledged at revision 1.", self.call(*review, reply=confirm))
                before = command.read_bytes()
                save(3, "Tracking.CameraPreset1", "50,0,0")
                save(4, "Tracking.UnitsPerMeter", "4")
                restart = self.call(*review, reply=confirm, expected=4)
                self.assertIn("Restart required", restart)
                self.assertIn("current 3, saved 4", restart)
                self.assertEqual(command.read_bytes(), before)
            finally:
                if session.exists():
                    (session / "fixture-exit").touch()
                    deadline = time.monotonic() + 10
                    while time.monotonic() < deadline:
                        status = yaml.safe_load((session / "session.yaml").read_bytes())
                        if status.get("cleanup_complete") == "true":
                            break
                        time.sleep(.1)
                    else:
                        self.fail("Fixture did not complete cleanup")


if __name__ == "__main__":
    unittest.main()
