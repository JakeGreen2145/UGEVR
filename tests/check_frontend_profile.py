"""Run the real console frontend against a disposable controller test child."""
from pathlib import Path
import os
import subprocess
import tempfile
import time
from threading import Timer
import unittest

import yaml


ROOT = Path(__file__).resolve().parents[1]
BIN = ROOT / "frontend/UGEVR.Frontend/bin/Release/net10.0"
SUFFIX = ".exe" if os.name == "nt" else ""
UI = BIN / ("UGEVR.Frontend" + SUFFIX)
CLI = BIN / ("UGEVR.Controller" + SUFFIX)
CHILD = ROOT / "controller/checks/UGEVR.Controller.Checks/bin/Release/net10.0/UGEVR.Controller.Checks.exe"


class ProfileReview(unittest.TestCase):
    def call(self, *args, reply="", expected=0):
        result = subprocess.run(args, input=reply, capture_output=True, text=True, timeout=20)
        self.assertEqual(result.returncode, expected, result.stdout + result.stderr)
        return result.stdout

    def test_review_import(self):
        import hashlib
        import json
        with tempfile.TemporaryDirectory(prefix="UGEVR import ") as root:
            game = "steam:123"
            shared = Path(root) / "games" / hashlib.sha256(game.encode()).hexdigest() / "shared"
            shared.mkdir(parents=True)
            identity = dict(schema_version="1", profile_id="f683aa26-63e1-42ee-bc27-d6c3b41bc61d",
                            game_id=game, build_sha256="a" * 64)
            (shared / "profile.yaml").write_text("".join(k + ": " + json.dumps(v) + "\n" for k, v in identity.items()))
            config = shared / "config.txt"
            config.write_text("[Tracking]\nUnitsPerMeter=3\n")
            selection = ["--storage-root", root, "--game-id", game, "--build-sha256", "a" * 64,
                         "--archive", Path(root) / "settings.zip"]
            self.call(CLI, "profile", "export", *selection)
            config.write_text("[Tracking]\nUnitsPerMeter=2\n")
            view = self.call(UI, "import-profile", *selection, reply="IMPORT steam:999\n")
            self.assertIn("2 -> 3", view)
            self.assertIn("UnitsPerMeter=2", config.read_text())
            imported = self.call(UI, "import-profile", *selection, reply="IMPORT steam:123\n")
            rollback_id = next(line.split()[-1] for line in imported.splitlines() if "Rollback ID" in line)
            self.assertIn("UnitsPerMeter=3", config.read_text())
            self.assertIn("unchanged", self.call(UI, "import-profile", *selection))

            rolled = yaml.safe_load(self.call(CLI, "profile", "rollback", *selection[:-2],
                                              "--rollback-id", rollback_id))
            self.assertEqual(rollback_id, rolled["rollback_id"])
            self.assertIn("UnitsPerMeter=2", config.read_text())
    def test_review_import_keep_shared(self):
        import hashlib
        import json
        with tempfile.TemporaryDirectory(prefix="UGEVR keep shared ") as root:
            game = "steam:123"
            shared = Path(root) / "games" / hashlib.sha256(game.encode()).hexdigest() / "shared"
            shared.mkdir(parents=True)
            identity = dict(schema_version="1", profile_id="f683aa26-63e1-42ee-bc27-d6c3b41bc61d",
                            game_id=game, build_sha256="a" * 64)
            (shared / "profile.yaml").write_text("".join(k + ": " + json.dumps(v) + "\n" for k, v in identity.items()))
            config = shared / "config.txt"
            config.write_text("[Tracking]\nUnitsPerMeter=3\nRetainGamePitchAndRoll=true\n")
            selection = ["--storage-root", root, "--game-id", game, "--build-sha256", "a" * 64,
                         "--archive", Path(root) / "settings.zip"]
            self.call(CLI, "profile", "export", *selection)
            config.write_text("[Tracking]\nUnitsPerMeter=2\n")
            before = config.read_bytes()
            review = [UI, "import-profile", *selection, "--keep-shared", "Tracking.UnitsPerMeter"]
            cancelled = self.call(*review)
            self.assertIn("current 2, package 3, result 2", cancelled)
            self.assertIn("current unset, package true, result true", cancelled)
            self.assertIn("Import cancelled", cancelled)
            self.assertEqual(config.read_bytes(), before)
            self.assertIn("Rollback ID", self.call(*review, reply="IMPORT steam:123\n"))
            self.assertIn("UnitsPerMeter=2", config.read_text())
            self.assertIn("RetainGamePitchAndRoll=true", config.read_text())

    def test_offline_edit(self):
        with tempfile.TemporaryDirectory(prefix="UGEVR edit ") as root:
            store = Path(root) / "profiles"
            selection = ["--storage-root", store, "--game-id", "steam:123"]
            edit = [UI, "edit-profile", *selection, "--scope"]
            key = ["--setting", "Tracking.BaseYHalfLifeMs"]
            personal = [*edit, "personal", *key]
            self.assertIn(key[1], self.call(*edit, "personal"))
            self.assertIn("Cancelled", self.call(*personal, "--value", "-1", expected=2))
            self.call(*personal, "--value", "-2", expected=2)
            self.assertIn("Nothing written", self.call(*edit, "personal", "--reset", "true"))
            self.assertFalse(store.exists())
            self.assertIn("Restart required", self.call(*personal, "--value", "-1", reply="SAVE personal 0\n"))
            self.assertIn("Nothing written", self.call(*personal, "--value", "-1"))
            masked = self.call(*edit, "global", *key, "--value", "150", reply="SAVE global 0\n")
            self.assertIn("-1 (personal) to -1 (personal)", masked)
            reset = self.call(*personal, "--reset", "true", reply="RESET personal 1\n")
            self.assertIn("-1 (personal) to 150 (global)", reset)
            state = yaml.safe_load(self.call(CLI, "profile", "resolve", *selection))
            self.assertEqual((state["personal_revision"], state["Tracking_BaseYHalfLifeMs"]), ("2", "150"))
            with subprocess.Popen([*personal, "--value", "80"], stdin=subprocess.PIPE,
                                  stdout=subprocess.PIPE, text=True) as prompt:
                deadline = Timer(15, prompt.kill)
                deadline.start()
                try:
                    for line in prompt.stdout:
                        if line.startswith("Type SAVE personal 2"):
                            break
                    else:
                        self.fail("Missing edit prompt")
                    self.call(CLI, "profile", "save", *selection, "--scope", "global", *key,
                              "--value", "120", "--expected-revision", "1")
                    output, _ = prompt.communicate("SAVE personal 2\n", timeout=10)
                    self.assertEqual(prompt.returncode, 2, output)
                    self.assertIn("changed during review", output)
                finally:
                    deadline.cancel()
            state = yaml.safe_load(self.call(CLI, "profile", "resolve", *selection))
            self.assertEqual((state["personal_revision"], state["Tracking_BaseYHalfLifeMs"]), ("2", "120"))

    @unittest.skipUnless(os.name == "nt", "Requires the Windows desktop session supervisor")
    def test_launch_profile_digest(self):
        import hashlib
        with tempfile.TemporaryDirectory(prefix="UGEVR launch review ") as root:
            session = Path(root) / "session"
            store = Path(root) / "profiles"
            store.mkdir()
            selection = ["--storage-root", store, "--game-id", "steam:123"]
            build = hashlib.sha256(CHILD.read_bytes()).hexdigest()

            def digest():
                return yaml.safe_load(self.call(CLI, "profile", "resolve", *selection,
                                                "--build-sha256", build))["launch_profile_sha256"]

            args = [CLI, "launch", "--exe", CHILD, "--prepared", "true", "--game-arg", "child",
                    "--game-arg", "frontend-profile", "--session-dir", session, *selection,
                    "--timeout-seconds", "10", "--expected-profile-sha256"]
            stale = digest()
            self.call(CLI, "profile", "save", *selection, "--scope", "personal",
                      "--setting", "Tracking.UnitsPerMeter", "--value", "2", "--expected-revision", "0")
            self.assertIn("launch profile changed", self.call(*args, stale, expected=2))
            self.assertFalse(session.exists())
            fresh = digest()
            try:
                result = yaml.safe_load(self.call(*args, fresh))
                self.assertEqual(fresh, result["launch_profile_sha256"])
                self.assertEqual("2", result["Tracking_UnitsPerMeter"])
            finally:
                if (session / "session.yaml").exists():
                    self.call(CLI, "stop", "--session-dir", session, "--force", "true", "--timeout-seconds", "5")
    @unittest.skipUnless(os.name == "nt", "Requires the Windows desktop session supervisor")
    def test_live_acknowledgment_failure(self):
        with tempfile.TemporaryDirectory(prefix="UGEVR pending ") as root:
            session = Path(root) / "session"
            selection = ["--storage-root", Path(root) / "store", "--game-id", "steam:123"]
            selection[1].mkdir()
            try:
                receipt = self.call(CLI, "launch", "--exe", CHILD, "--game-arg", "child",
                                    "--game-arg", "noack", "--prepared", "true", "--session-dir", session,
                                    "--render-scale", "auto", *selection, "--timeout-seconds", "10")
                run = yaml.safe_load(receipt)["run_id"]
                self.call(CLI, "profile", "save", *selection, "--scope", "personal",
                          "--setting", "Tracking.UnitsPerMeter", "--value", "2", "--expected-revision", "0")
                output = self.call(UI, "review-profile", "--session-dir", session, *selection,
                                   reply=f"APPLY {run}\n", expected=4)
                self.assertIn("Command pending", output)
                self.assertNotIn("Settings acknowledged", output)
                view = yaml.safe_load(self.call(CLI, "status", "--session-dir", session))
                self.assertEqual("0", view["acknowledged_revision"])
                self.assertEqual("1", view["last_command_revision"])
                self.assertEqual(run, view["tracking_command_run_id"])
                self.assertEqual("1", view["tracking_command_revision"])
                self.assertEqual("2", view["tracking_command_units"])
            finally:
                if (session / "session.yaml").exists():
                    self.call(CLI, "stop", "--session-dir", session, "--force", "true", "--timeout-seconds", "5")
    @unittest.skipUnless(os.name == "nt", "Requires the Windows desktop session supervisor")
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
                heartbeat = session / "injector-status.yaml"
                baseline = heartbeat.stat().st_mtime_ns
                deadline = time.monotonic() + 3
                while time.monotonic() < deadline:
                    try:
                        sample = heartbeat.stat().st_mtime_ns
                    except FileNotFoundError:
                        # Treat a missing publication during replacement as no change.
                        sample = baseline
                    if sample != baseline:
                        break
                    time.sleep(.01)
                else:
                    self.fail("The idle profile fixture stopped publishing")
                # The producer publishes on its one-second idle cadence. Allow for
                # scheduling and write completion around the two file observations.
                self.assertGreaterEqual(sample - baseline, 750_000_000, "fixture forced an idle heartbeat")
                self.assertIn("already match", self.call(*review))
                save(1, "Tracking.UnitsPerMeter", "2")
                cancelled = self.call(*review, expected=2)
                self.assertIn("Saved, awaiting live apply 2 (personal)", cancelled)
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
                self.assertIn("Requires game restart", restart)
                self.assertIn("Current session 3 | Saved for next launch 4", restart)
                self.assertNotIn("Type APPLY", restart)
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


            resumed = Path(root) / "next-session"
            try:
                view = yaml.safe_load(self.call(CLI, "launch", "--exe", CHILD, "--game-arg", "child",
                                                "--game-arg", "frontend-profile", "--prepared", "true",
                                                "--session-dir", resumed, *selection, "--timeout-seconds", "10"))
                self.assertEqual("50,0,0", view["requested_Tracking_CameraPreset1"])
                self.assertEqual("4", view["Tracking_UnitsPerMeter"])
                self.assertNotEqual(yaml.safe_load((session / "session.yaml").read_bytes())["run_id"], view["run_id"])
            finally:
                if (resumed / "session.yaml").exists():
                    self.call(CLI, "stop", "--session-dir", resumed, "--force", "true", "--timeout-seconds", "5")

if __name__ == "__main__":
    unittest.main()
