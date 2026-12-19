"""Public session replay against the offline producer or authorized Unity fixture."""
import argparse
from contextlib import contextmanager, nullcontext
from pathlib import Path
import subprocess
import sys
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
PLAYER = None
EVIDENCE = None


class Calibration(unittest.TestCase):
    transcript = 0

    def call(self, *args, code=0, reply=""):
        result = subprocess.run(args, input=reply, capture_output=True, text=True, timeout=25)
        if EVIDENCE:
            self.transcript += 1
            with (EVIDENCE / "commands.txt").open("a", encoding="utf-8") as log:
                print(subprocess.list2cmdline(list(map(str, args))), file=log)
                print(f"exit={result.returncode}", file=log)
            if result.stdout:
                (EVIDENCE / f"cli-{self.transcript:02}.txt").write_text(result.stdout, encoding="utf-8")
            if result.stderr:
                (EVIDENCE / f"cli-{self.transcript:02}.stderr.txt").write_text(result.stderr, encoding="utf-8")
        self.assertIn(result.returncode, (code,) if isinstance(code, int) else code, result.stdout + result.stderr)
        return result.stdout

    @contextmanager
    def fixture_run(self, root, identity):
        session = root / "session"
        start = None
        player_args = ("--game-arg", "--calibration-producer") if not PLAYER else (
            "--game-arg", "-batchmode", "--game-arg", "-nographics",
            "--game-arg", "-logFile", "--game-arg", str(root / "player.log"))
        try:
            start = yaml.safe_load(self.call(
                CLI, "launch", "--exe", PLAYER or PRODUCER, "--prepared", "true", *player_args,
                "--session-dir", session, "--timeout-seconds", "15", *identity))
            yield start
        finally:
            first_failure = sys.exc_info()[1]
            if (session / "session.yaml").is_file():
                try:
                    self.finish_fixture(session, start)
                except Exception as cleanup_error:
                    if first_failure is None:
                        raise
                    first_failure.add_note("Fixture cleanup also failed: " + str(cleanup_error))

    def finish_fixture(self, session, start):
        (session / "fixture-exit").touch()
        # Give the fixture its requested quit before stop can close a live window.
        terminal = False
        try:
            if start is not None:
                deadline = time.monotonic() + 8
                while time.monotonic() < deadline:
                    status = yaml.safe_load(self.call(CLI, "status", "--session-dir", session))
                    if status.get("process_alive") == "false" and status.get("cleanup_complete") == "true":
                        terminal = True
                        break
                    time.sleep(.1)
        finally:
            expected_run = ("--expected-run-id", start["run_id"]) if start else ()
            stopped = yaml.safe_load(self.call(CLI, "stop", "--session-dir", session, *expected_run,
                                               "--timeout-seconds", "10", code=(0, 3, 4)))

        self.assertEqual(stopped.get("cleanup_complete"), "true", f"Terminal cleanup incomplete: {stopped}")
        self.assertEqual(stopped.get("process_alive"), "false", f"Owned player still alive: {stopped}")
        if start is None:
            return
        self.assertTrue(terminal, "Fixture did not exit with terminal cleanup before the graceful stop fallback")
        identity = {key: start[key] for key in ("run_id", "process_id", "process_start_utc_ticks")}
        self.assertEqual({key: stopped.get(key) for key in identity}, identity, "Terminal receipt identity differs")
        self.assertEqual(stopped.get("state"), "stopped", f"Supervisor did not record a normal stop: {stopped}")
        self.assertEqual(stopped.get("exit_code"), "0", "Player exit code was not zero")
        completion = session / "fixture-completion.yaml"
        self.assertTrue(completion.is_file(), "Clean fixture completion record is missing")
        self.assertEqual(yaml.safe_load(completion.read_text(encoding="utf-8")),
                         dict(identity, schema_version="1", result="clean"), "Clean fixture completion identity differs")

    def verify_presets(self, session):
        rows = [line.split("\t") for line in (session / "calibration-views.tsv").read_text().splitlines()]
        samples = [row for row in rows if row[0] in ("startup", "preset")]
        self.assertEqual(len(samples), 4)
        for index, slot in enumerate((2, 1, 3, 2)):
            phase, pair, rev, camera, offset, units, tilt, scale, width, height, left, right, left_q, right_q = samples[index]
            self.assertEqual((phase, pair, rev, camera), ("startup" if index == 0 else "preset", str(index + 1), str(index), "1"))
            offsets = {1: (200, 0, 0), 2: (0, 60, -80), 3: (-120, -40, 30)}
            x, y, z = offsets[slot]
            self.assertEqual(offset, f"{slot}:{x},{y},{z}")
            self.assertEqual((units, tilt, scale, width, height), ("1.75", "true", "1.25", "1500", "1250"))
            # Known +90 degree X anchor: (x,y,z) -> (x,-z,y).
            for eye, side in ((left, -.03), (right, .03)):
                expected = (1 + (x / 1000 + side) * 1.75, 2 - z * .00175, 3 + y * .00175)
                for actual, target in zip(map(float, eye.split(",")), expected):
                    self.assertAlmostEqual(actual, target, places=6)
            for q in (left_q, right_q):
                for actual, target in zip(map(float, q.split(",")), (2 ** -.5, 0, 0, 2 ** -.5)):
                    self.assertAlmostEqual(actual, target, places=6)

    def verify_replacement(self, session):
        rows = [line.split("\t") for line in (session / "calibration-views.tsv").read_text().splitlines()]
        transitions = [(a, b) for a, b in zip(rows, rows[1:]) if a[0] == "before-loss" and b[0] == "replacement"]
        self.assertEqual(len(transitions), 2)
        for (prior, replacement), delta in zip(transitions, ((10, -4, 2), (0, 0, 0))):
            self.assertEqual(int(replacement[1]), int(prior[1]) + 1)
            self.assertEqual(prior[2], replacement[2])
            self.assertGreater(int(replacement[3]), int(prior[3]))
            self.assertEqual(prior[4:10], replacement[4:10])
            self.assertEqual(prior[12:], replacement[12:])
            for before, after in zip(prior[10:12], replacement[10:12]):
                for a, b, shift in zip(map(float, before.split(",")), map(float, after.split(",")), delta):
                    self.assertAlmostEqual(b - a, shift, places=6)
        # World reference X90 * Y-60 * X-60, evaluated as scalar rotations
        # independently of the injector's quaternion and eye composition.
        first_prior = transitions[0][0]
        sine = 3 ** .5 / 2
        for observed, eye in zip(first_prior[10:12], (-.03, .03)):
            x, y, z = 3 + eye, .5, -4  # head - calibrated origin, plus IPD
            y, z = .5 * y + sine * z, -sine * y + .5 * z
            x, z = .5 * x - sine * z, sine * x + .5 * z
            expected = (1 + 1.75 * x, 2 + 1.75 * (.08 - z), 3 + 1.75 * (.06 + y))
            for actual, target in zip(map(float, observed.split(",")), expected):
                self.assertAlmostEqual(actual, target, places=6)

    def test_independent_live_commands_and_camera_replacement(self):
        with (nullcontext(EVIDENCE) if EVIDENCE else tempfile.TemporaryDirectory(prefix="UGEVR calibration ")) as directory:
            root = Path(directory)
            session = root / "session"
            store = root / "profiles"
            identity = ("--game-id", "assigned:98230d9d-acfd-4ce9-945f-a987f4d1fb4d", "--storage-root", store)
            personal_revision = 0

            def save(key, value, scope="personal"):
                nonlocal personal_revision
                self.call(CLI, "profile", "save", *identity, "--scope", scope, "--expected-revision",
                          str(personal_revision if scope == "personal" else 0), "--setting", key, "--value", value)
                if scope == "personal":
                    personal_revision += 1

            save("Tracking.UnitsPerMeter", "3", "global")
            for key, value in (
                ("Tracking.UnitsPerMeter", "1.75"), ("Tracking.RetainGamePitchAndRoll", "true"),
                ("Tracking.CameraPreset1", "200,0,0"), ("Tracking.CameraPreset2", "0,60,-80"),
                ("Tracking.CameraPreset3", "-120,-40,30"), ("Tracking.CameraSlot", "2"),
                ("Rendering.RenderScale", "1.25"), ("Rendering.PoseCompletionWaitMs", "12"),
            ):
                save(key, value)
            with self.fixture_run(root, identity) as start:
                run = start["run_id"]
                self.assertEqual(start["calibration_state"], "calibrated")
                self.assertEqual(start["calibration_source"], "initial")
                self.assertEqual(start["calibration_revision"], "0")
                self.assertEqual(start["calibration_camera_selection"], "1")
                prior = tuple(start[key] for key in AXES)
                self.assertEqual(prior, ("1,3", "2", "0", "0,0,0,1"))
                self.assertEqual(start["Tracking_UnitsPerMeter"], "1.75")
                self.assertEqual(start["Tracking_RetainGamePitchAndRoll"], "true")
                resolved = yaml.safe_load(self.call(CLI, "profile", "resolve", *identity))
                self.assertEqual(resolved["Tracking_UnitsPerMeter_source"], "personal")
                self.assertEqual(start["pose_completion_wait_ms"], "12")
                self.assertEqual(start["camera_offset"], "2:0,60,-80")

                def configure(operation, code=0):
                    return yaml.safe_load(self.call(
                        CLI, "configure", "--session-dir", session, "--expected-run-id", run,
                        "--enabled", "true", "--recenter", operation, "--timeout-seconds", "5", code=code))

                for slot in (1, 3, 2):
                    receipt = yaml.safe_load(self.call(
                        CLI, "configure", "--session-dir", session, "--expected-run-id", run,
                        "--enabled", "true", "--camera-preset", str(slot), "--timeout-seconds", "5"))
                    self.assertEqual(receipt["operation_result"], "acknowledged")
                    self.assertEqual(tuple(receipt[key] for key in AXES), prior)
                self.verify_presets(session)

                for revision, (operation, axis) in enumerate(
                        (("height", 1), ("horizontal", 0), ("yaw", 2), ("horizon", 3)), 4):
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
                for actual, expected in zip(map(float, prior[3].split(",")), (.5, 0, 0, 3 ** .5 / 2)):
                    self.assertAlmostEqual(actual, expected)

                for action, token in (("destroy-camera", "0"), ("replace-camera", "2"), ("destroy-camera", "0"),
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
                    self.assertEqual(after["calibration_revision"], "7")
                self.verify_replacement(session)
                shown = self.call(UI, "session", session)
                self.assertIn("Origin X/Z (m)", shown)
                self.assertIn("horizon (revision 7)", shown)

                command_path = session / "command.txt"
                before = command_path.read_bytes()
                wrong_run = self.call(CLI, "configure", "--session-dir", session,
                                      "--expected-run-id", "f6cd3f79-7217-4ee5-8739-b26580ce0de0", "--enabled", "true",
                                      "--recenter", "height", code=2)
                self.assertIn("Session run changed", wrong_run)
                self.assertEqual(command_path.read_bytes(), before)
                save("Rendering.RenderScale", "1.5")
                save("Tracking.UnitsPerMeter", "2")
                profile_session = ("--session-dir", session, *identity)
                preview = yaml.safe_load(self.call(CLI, "profile", "preview", *profile_session))
                self.assertEqual(preview["operation_result"], "restart_required")
                self.assertEqual((preview["current_render_scale"], preview["desired_render_scale"]), ("1.25", "1.5"))
                self.assertEqual((preview["current_Tracking_UnitsPerMeter"], preview["desired_Tracking_UnitsPerMeter"]), ("1.75", "2"))
                blocked = yaml.safe_load(self.call(CLI, "profile", "apply", *profile_session,
                                                   "--expected-plan", preview["plan_sha256"], code=4))
                self.assertEqual(blocked["operation_result"], "restart_required")
                self.assertEqual(command_path.read_bytes(), before)
                active = yaml.safe_load(self.call(CLI, "status", "--session-dir", session))
                self.assertEqual((active["render_scale"], active["Tracking_UnitsPerMeter"]), ("1.25", "1.75"))
                self.assertEqual(active["calibration_revision"], "7")

                disabled = yaml.safe_load(self.call(CLI, "disable", "--session-dir", session, "--expected-run-id", run))
                self.assertEqual(disabled["calibration_camera_selection"], "0")
                self.assertEqual(tuple(disabled[key] for key in AXES), prior)
                self.assertEqual(disabled["calibration_revision"], "7")
                (session / "wrong-calibration-ack").touch()
                self.assertIn("calibration does not match", configure("height", code=2)["error"])

    def test_refuse_late_failure_and_missing_completion(self):
        if PLAYER:
            self.skipTest("Fault injection uses the offline producer only")
        for marker, message in (("late-failure", "Player exit code was not zero"),
                                ("missing-completion", "Clean fixture completion record is missing")):
            with self.subTest(marker=marker), tempfile.TemporaryDirectory(prefix="UGEVR calibration failure ") as directory:
                root = Path(directory)
                identity = ("--game-id", "assigned:98230d9d-acfd-4ce9-945f-a987f4d1fb4d", "--storage-root", root / "profiles")
                self.call(CLI, "profile", "save", *identity, "--scope", "personal", "--expected-revision", "0",
                          "--setting", "Rendering.RenderScale", "--value", "1.25")
                with self.assertRaisesRegex(AssertionError, message):
                    with self.fixture_run(root, identity):
                        (root / "session" / marker).touch()
                terminal = yaml.safe_load((root / "session" / "session.yaml").read_text(encoding="utf-8"))
                self.assertEqual(terminal["exit_code"], "17" if marker == "late-failure" else "0")
                self.assertEqual(terminal["cleanup_complete"], "true")
                if marker == "missing-completion":
                    with self.assertRaisesRegex(AssertionError, "First verification failure") as failure:
                        with self.fixture_run(root / "retry", identity):
                            (root / "retry" / "session" / marker).touch()
                            self.fail("First verification failure")
                    self.assertIn(message, failure.exception.__notes__[0])


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--unity-player", type=Path)
    parser.add_argument("--evidence", type=Path)
    options, remaining = parser.parse_known_args()
    if bool(options.unity_player) != bool(options.evidence):
        parser.error("--unity-player requires a new --evidence directory")
    if options.unity_player:
        PLAYER = options.unity_player.resolve(strict=True)
        if PLAYER.name != "ProfileCalibration.exe":
            parser.error("Expected the staged ProfileCalibration.exe")
        EVIDENCE = options.evidence.resolve()
        EVIDENCE.mkdir()
    unittest.main(argv=[__file__, *remaining])
