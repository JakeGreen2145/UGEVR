import hashlib
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch
from io import BytesIO
from types import SimpleNamespace

from diagnostics.Unity6OpenVRFixture.background_controller import BackgroundController, broker_settings, without_broker_nonce
from diagnostics.Unity6OpenVRFixture.verify_association import OBSERVER_REPLY
from diagnostics.Unity6OpenVRFixture.verify_geometry import MARKERS
from diagnostics.UnityIl2CppOpenVr.single_scene import drain_player_job


class BackgroundProtocol(unittest.TestCase):
    def test_closed_reply_pipe_preserves_exit_after_delayed_process_signal(self):
        class Win:
            signaled = False
            closed = False

            def WaitForSingleObject(self, handle, timeout):
                if handle != 7 or timeout not in (0, 15000):
                    raise AssertionError("expected bounded wait on the original worker")
                return 0 if self.signaled else 258

            def GetExitCodeProcess(self, handle, code):
                if handle != 7 or not self.signaled:
                    raise AssertionError("exit was queried before the original worker signaled")
                code._obj.value = 11
                return True

            def CloseHandle(self, handle):
                if handle != 7:
                    raise AssertionError("unexpected handle")
                self.closed = True

        with tempfile.TemporaryDirectory() as scratch:
            output = Path(scratch)
            win = Win()
            controller = BackgroundController(win, output, {}, "a" * 64)
            controller.child = 7
            controller.phase = "present"
            controller.processes = {"observer": dict(pid=124, processCreated=457)}
            controller.kernel = SimpleNamespace(PeekNamedPipe=lambda *_: False)
            controller.receive = SimpleNamespace(fileno=lambda: 9)
            controller.get_osfhandle = lambda fd: fd
            with self.assertRaisesRegex(ValueError, "^Background reply pipe closed$"):
                controller._reply()
            controller.cancel()
            controller.collect_pipe_failure(15000)
            self.assertFalse((output / "background-refusal.json").exists())
            self.assertFalse(win.closed)

            win.signaled = True
            controller.close()
            record = json.loads((output / "background-refusal.json").read_bytes())
            self.assertEqual(record, dict(pid=124, processCreated=457, phase="present", frame=65,
                                          exitCode=11, reason="poll-refused", failure="Background reply pipe closed"))
            self.assertTrue(win.closed)

    def test_scored_worker_exit_retains_original_status_and_phase(self):
        class Win:
            @staticmethod
            def WaitForSingleObject(handle, timeout):
                if (handle, timeout) != (7, 0):
                    raise AssertionError("must query the original worker handle")
                return 0

            @staticmethod
            def GetExitCodeProcess(handle, code):
                if handle != 7:
                    raise AssertionError("must query the original worker handle")
                code._obj.value = 15
                return True

        with tempfile.TemporaryDirectory() as scratch:
            output = Path(scratch)
            controller = BackgroundController(Win(), output, {}, "a" * 64)
            controller.child = 7
            controller.phase = "present"
            controller.processes = {"observer": dict(pid=124, processCreated=457)}
            with self.assertRaisesRegex(ValueError, "phase=present frame=65 exit=15 eye-write-failed"):
                controller.step()
            record = json.loads((output / "background-refusal.json").read_bytes())
            self.assertEqual(record, dict(pid=124, processCreated=457, phase="present", frame=65,
                                          exitCode=15, reason="eye-write-failed"))
            self.assertFalse((output / "present.json").exists())

    def test_private_settings_are_provisioned_without_auditing_the_nonce(self):
        original = {"driver_unityvrtest": {"enable": True, "privatePoseCommand": True, "simulateHands": False},
                    "steamvr": {"forcedDriver": "unityvrtest"}}
        private = broker_settings(original, "a" * 64)
        self.assertTrue(without_broker_nonce(private)["driver_unityvrtest"]["simulateHands"])
        self.assertFalse(original["driver_unityvrtest"]["simulateHands"])
        self.assertNotIn("brokerSessionNonce", original["driver_unityvrtest"])
        with self.assertRaisesRegex(ValueError, "fresh private"):
            broker_settings(private, "b" * 64)
        with self.assertRaisesRegex(ValueError, "private pose"):
            broker_settings({"driver_unityvrtest": {"simulateHands": False}}, "b" * 64)

    def test_scene_refusal_delivers_eof_before_waiting_for_observer_job(self):
        controller = BackgroundController(None, Path("."), {}, "a" * 64)
        controller.send = BytesIO()
        controller.phase = "arm"
        terminal = dict(active=0, total=4, terminated=0, pids=[])

        class Win:
            def accounting(self, job):
                if not controller.send.closed:
                    raise AssertionError("observer still waiting for pipe EOF")
                return terminal

        with patch("diagnostics.UnityIl2CppOpenVr.single_scene.check_active"):
            self.assertEqual(drain_player_job(Win(), 1, controller, 2), terminal)
        self.assertEqual(controller.phase, "cancelled")
        controller.cancel()
        controller.phase = "closed"
        with patch("diagnostics.UnityIl2CppOpenVr.single_scene.check_active"):
            self.assertEqual(drain_player_job(Win(), 1, controller, 0), terminal)
        self.assertEqual(controller.phase, "closed")

    def test_startup_leaves_scene_mirrors_empty_while_eye_handles_are_open(self):
        with tempfile.TemporaryDirectory() as scratch:
            output = Path(scratch)
            mirrors = output / "mirrors"
            mirrors.mkdir()
            controller = BackgroundController(None, output, {}, "a" * 64)
            handles = controller._stage_eye_handles()
            self.assertEqual(list(mirrors.iterdir()), [])
            self.assertTrue(all(not stream.closed for stream in handles))
            self.assertEqual({path.name for path in (output / "observer-staging").iterdir()},
                             {"left.rgba", "right.rgba"})
            controller.close()
            self.assertEqual(list(output.iterdir()), [mirrors])

    def test_original_submit_and_independent_reply_join_before_scene_release(self):
        class Win:
            @staticmethod
            def WaitForSingleObject(_handle, _timeout):
                return 258

        with tempfile.TemporaryDirectory() as scratch:
            output = Path(scratch)
            projection = dict(width=32, height=32, formats=dict(left=29, right=29),
                              projected=dict(left=dict(near=[19.5, 8.5], far=[13.5, 19.5]),
                                             right=dict(near=[12.5, 8.5], far=[10.5, 19.5])))
            controller = BackgroundController(Win(), output, {"adapterLuid": "0" * 15 + "1", "projection": projection}, "a" * 64)
            controller.processes = {name: dict(pid=pid, processCreated=created) for name, pid, created in
                                    (("scene", 123, 456), ("observer", 124, 457),
                                     ("broker", 125, 455), ("compositor", 126, 455))}
            sent = []
            controller._command = lambda action, digest=None: sent.append((action, digest))
            controller._reply = lambda: b"armed"
            controller.step()
            self.assertEqual(sent, [])
            (output / "observer-arm-65.txt").write_bytes(b"2 65 1\n")
            controller.step()
            controller.step()
            self.assertEqual(sent, [(1, None)])
            self.assertEqual((output / "observer-armed-65.txt").read_bytes(), b"ok\n")
            submit = dict(key=dict(generation=2, frame=65, revision=1), status="Submitted", left=0, right=0,
                          **controller.processes["scene"])
            raw = json.dumps(submit).encode()
            digest = hashlib.sha256(raw).digest()
            (output / "submit.json").write_bytes(raw)
            (output / "observer-ready-65.txt").write_bytes(b"ok\n")
            controller.step()
            self.assertEqual(sent[-1], (2, digest))
            tags = bytes(v for band in range(3) for v in (255, 2, 65 + band, 255))
            tags += bytes(v for band in range(3) for v in (2, 255, 67 - band, 255))
            mirror = output / "mirrors"
            mirror.mkdir()
            eye_streams = controller._stage_eye_handles()
            self.assertEqual(list(mirror.iterdir()), [])
            eye_hashes = b""
            for i, eye in enumerate(("left", "right")):
                pixels = bytearray(32 * 32 * 4)
                def pixel(x, y, rgba):
                    offset = (y * 32 + x) * 4
                    pixels[offset:offset + 4] = rgba
                for band in range(3):
                    offset = (i * 3 + band) * 4
                    pixel((2 * band + 1) * 32 // 6, 16, tags[offset:offset + 4])
                pixel(16, 27, bytes((0, 255, 0, 255)))
                for name, (x, y) in projection["projected"][eye].items():
                    for dx, dy in ((0, 0), (1, 0), (0, 1), (1, 1)):
                        pixel(int(x) + dx, int(y) + dy, MARKERS[name])
                eye_hashes += hashlib.sha256(pixels).digest()
                with eye_streams[i] as stream:
                    stream.write(pixels)
            native = OBSERVER_REPLY.pack(1, 124, 123, 1175, 1175, 1175, 1100, 457, 456,
                                         2, 65, 1, 1, 2, 3, 100, 101, 1000, 29, 29, digest, tags, 32, 32,
                                         eye_hashes)
            controller._reply = lambda: OBSERVER_REPLY.pack(
                1, 124, 123, 1198, 1198, 1199, 1100, 457, 456, 2, 65, 1, 1, 2, 3, 100, 101, 1000,
                29, 29, digest, tags, 32, 32, eye_hashes)
            with self.assertRaisesRegex(ValueError, "observer custody or timing"):
                controller.step()
            self.assertFalse((output / "observer-complete-65.txt").exists())
            controller._reply = lambda: native
            controller.step()
            self.assertEqual((output / "native-observer.bin").read_bytes(), native)
            handoff = (output / "association-handoff.json").read_text()
            self.assertNotIn("a" * 64, handoff)
            self.assertIn(hashlib.sha256(bytes.fromhex("a" * 64)).hexdigest(), handoff)
            self.assertEqual(json.loads((output / "capture.json").read_bytes())["key"]["present"], 1175)
            self.assertEqual(controller.frame, 69)
            self.assertEqual((output / "observer-complete-65.txt").read_bytes(), b"ok\n")
            self.assertEqual({path.name for path in mirror.iterdir()}, {"left.rgba", "right.rgba", "scene.json"})
            controller.close()
            self.assertFalse((output / "observer-staging").exists())
