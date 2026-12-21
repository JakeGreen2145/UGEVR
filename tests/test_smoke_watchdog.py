"""Offline worker deadline tests. No game, runtime, or real controller."""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

from diagnostics.run_smoke import FILES, Smoke
from diagnostics.smoke_watchdog import recover, supervise


class WorkerDeadlineTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory(prefix="smoke worker ")
        self.addCleanup(temp.cleanup)
        self.base = Path(temp.name)
        self.game = "Firewatch"
        self.worker = Smoke(self.game, self.base, self.base, self.base)
        self.save = self.base/"save"
        self.save.write_bytes(b"original")

    def invoke(self, code, timeout=1, grace=.25):
        command = [sys.executable, "-c", code, str(self.base)]
        return supervise(command, self.base, self.game, self.base, timeout,
                         grace=grace, active_grace=grace)

    def report(self):
        self.assertEqual(self.save.read_bytes(), b"original")
        return json.loads((self.base/"timeout.json").read_bytes())

    def test_hung_worker_only_is_terminated(self):
        self.worker.stage("submission audit")
        sibling = subprocess.Popen([sys.executable, "-c", "import time; time.sleep(30)"])
        try:
            with patch("diagnostics.smoke_watchdog.recover") as cleanup:
                self.assertEqual(self.invoke("import time; time.sleep(30)"), 124)
                cleanup.assert_not_called()
            self.assertIsNone(sibling.poll())
            result = self.report()
            self.assertTrue(result["forcedWorkerExit"])
            self.assertFalse(result["passed"] or result["restored"])
            self.assertEqual(result["stage"], "submission audit")
            self.assertIn("submission audit", result["failure"])
            self.assertLess(result["elapsedMs"], 8000)
        finally:
            sibling.kill()
            sibling.wait(timeout=5)

    def test_graceful_timeout_preserves_restoration_but_fails_run(self):
        self.worker.stage("focus")
        (self.base/"worker-active").touch()
        code = """
import json, sys, time
from pathlib import Path
base = Path(sys.argv[1])
while not (base/'cancel-worker').exists():
    time.sleep(.01)
(base/'worker-stage.txt').write_text('controller stop')
(base/'result.json').write_text(json.dumps(dict(restored=True, passed=True)))
"""
        self.assertEqual(self.invoke(code, grace=3), 124)
        result = self.report()
        self.assertTrue(result["restored"] and result["timedOut"])
        self.assertFalse(result["passed"] or result["forcedWorkerExit"])
        self.assertEqual(result["stage"], "focus")

    def test_cancel_blocks_new_work_but_allows_stop(self):
        (self.base/"cancel-worker").touch()
        with patch("diagnostics.run_smoke.subprocess.run") as call:
            with self.assertRaises(TimeoutError):
                self.worker.command("launch")
            call.assert_not_called()
            self.worker.cleaning = True
            self.worker.stage("controller stop")
            call.return_value = subprocess.CompletedProcess([], 0, b"stopped")
            self.assertEqual(self.worker.command("stop"), "stopped")

    def test_mid_route_cancel_runs_normal_stop_and_hash_check(self):
        folder = self.base/"evidence/smoke-offline"
        case = Smoke(self.game, folder, self.base, self.base)
        for name in FILES:
            path = case.root/name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(b"fixture")
        settings = dict(steamvr=dict(forcedDriver="unityvrtest"), driver_unityvrtest=dict(simulateHands=True, observedLayout=True, cantedEyes=True))
        (self.base/"steamvr.vrsettings").write_text(json.dumps(settings))

        def route(payload):
            case.folder.mkdir()
            (case.folder/"session.yaml").touch()
            case.stage("focus")
            (folder/"cancel-worker").touch()
            case.script("MustNotStart")

        receipt = dict(state="stopped", process_alive="false", deployment_restored="true",
                       cleanup_complete="true")
        with (patch.dict(os.environ, VR_CONFIG_PATH=str(self.base)),
              patch("diagnostics.run_smoke.ROOT", self.base),
              patch("diagnostics.run_smoke.package_identity", return_value=({}, {})),
              patch.object(case, "launch", side_effect=route),
              patch("diagnostics.run_smoke.subprocess.run") as call):
            call.return_value = subprocess.CompletedProcess([], 0, json.dumps(receipt).encode())
            self.assertFalse(case.run())
            call.assert_called_once()
            self.assertEqual(call.call_args.args[0][:4], [str(case.controller), "stop", "--session-dir",
                                                         str(case.folder)])
        self.assertTrue(case.details["restored"])
        self.assertEqual(case.details["stage"], "focus")
        self.assertFalse((folder/"worker-active").exists())

    def test_recovery_refuses_borrowed_or_other_fixture(self):
        self.worker.folder.mkdir()
        session = self.worker.folder/"session.yaml"
        exe = self.worker.root/"Firewatch.exe"
        with patch("diagnostics.smoke_watchdog.subprocess.run") as call:
            for owned, path in (("false", exe), ("true", self.base/"other.exe")):
                session.write_text(json.dumps(dict(owned_process=owned, run_id="a", executable=str(path))))
                self.assertEqual(recover(self.base, self.game, self.base), "refused unowned session")
            call.assert_not_called()

    def test_hung_active_worker_requests_only_owned_controller_stop(self):
        self.worker.stage("focus")
        (self.base/"worker-active").touch()
        self.worker.folder.mkdir()
        session = dict(owned_process="true", run_id="a", executable=str(self.worker.root/"Firewatch.exe"))
        (self.worker.folder/"session.yaml").write_text(json.dumps(session))
        receipt = dict(run_id="a", state="stopped", process_alive="false",
                       cleanup_complete="true", deployment_restored="true")
        with patch("diagnostics.smoke_watchdog.subprocess.run") as call:
            call.return_value = subprocess.CompletedProcess([], 0, json.dumps(receipt).encode(), b"")
            self.assertEqual(self.invoke("import time; time.sleep(30)"), 124)
            call.assert_called_once_with([self.worker.controller, "stop", "--session-dir",
                                          self.worker.folder, "--timeout-seconds", "80"],
                                         capture_output=True, timeout=100)
        result = self.report()
        self.assertEqual(result["recovery"], "controller stopped")
        self.assertEqual(json.loads((self.base/"timeout-stop.yaml").read_bytes()), receipt)
        self.assertFalse(result["restored"])

    def test_normal_exit_and_invalid_timeout(self):
        self.assertEqual(self.invoke("raise SystemExit(3)", timeout=5), 3)
        self.assertFalse((self.base/"cancel-worker").exists())
        with self.assertRaises(ValueError):
            self.invoke("raise SystemExit(0)", timeout=0)
