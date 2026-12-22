import hashlib
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch
from io import BytesIO

from diagnostics.Unity6OpenVRFixture.background_controller import BackgroundController, broker_settings, without_broker_nonce
from diagnostics.Unity6OpenVRFixture.verify_association import OBSERVER_REPLY
from diagnostics.UnityIl2CppOpenVr.single_scene import drain_player_job


class BackgroundProtocol(unittest.TestCase):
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

    def test_original_submit_and_independent_reply_join_before_scene_release(self):
        class Win:
            @staticmethod
            def WaitForSingleObject(_handle, _timeout):
                return 258

        with tempfile.TemporaryDirectory() as scratch:
            output = Path(scratch)
            controller = BackgroundController(Win(), output, {"adapterLuid": "0" * 15 + "1", "projection": {}}, "a" * 64)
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
            native = OBSERVER_REPLY.pack(1, 124, 123, 1175, 1175, 1175, 1100, 457, 456,
                                         2, 65, 1, 1, 2, 3, 100, 101, 1000, 29, 29, digest, tags)
            controller._reply = lambda: native
            controller.step()
            self.assertEqual((output / "native-observer.bin").read_bytes(), native)
            handoff = (output / "association-handoff.json").read_text()
            self.assertNotIn("a" * 64, handoff)
            self.assertIn(hashlib.sha256(bytes.fromhex("a" * 64)).hexdigest(), handoff)
            capture = output / "capture.json"
            capture.write_text('{"key":{"generation":2,"frame":65,"revision":1,"present":1174}}')
            with self.assertRaisesRegex(ValueError, "different presents"):
                controller.step()
            self.assertFalse((output / "observer-complete-65.txt").exists())
            capture.write_text('{"key":{"generation":2,"frame":65,"revision":1,"present":1175}}')
            controller.step()
            self.assertEqual(controller.frame, 69)
            self.assertEqual((output / "observer-complete-65.txt").read_bytes(), b"ok\n")
            controller.close()
