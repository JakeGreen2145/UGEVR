"""Run the real frontend and controller on separate disposable console processes."""
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
from threading import Timer
import time
import unittest

import yaml

from test_inspect_cli import ROOT, WRAPPERS, build_managed, native, write


UI = ROOT / "frontend/UGEVR.Frontend/bin/Release/net10.0/UGEVR.Frontend.exe"
FIXTURE = ROOT / "tests/fixtures/FrontendProvider/bin/Release/net10.0"
NAME = "FrontendProvider"


class CooperativeProvider(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        temp = tempfile.TemporaryDirectory(prefix="UGEVR provider fixture ")
        cls.addClassCleanup(temp.cleanup)
        cls.core = build_managed(Path(temp.name) / "core", "UnityEngine.CoreModule", "2021.3.12.0",
                                 "2021.3.12f1", WRAPPERS).read_bytes()

    def setUp(self):
        temp = tempfile.TemporaryDirectory(prefix="UGEVR provider ")
        self.addCleanup(self.remove_fixture, temp)
        self.root = Path(temp.name)
        self.session = self.root / "session"
        self.env = dict(os.environ, UGEVR_FRONTEND_HOME=str(self.root / "preferences"))
        provider_dir = self.root / "provider"
        player_dir = self.root / "player"
        for location in (provider_dir, player_dir):
            location.mkdir()
            for suffix in (".exe", ".dll", ".runtimeconfig.json", ".deps.json"):
                shutil.copy2(FIXTURE / (NAME + suffix), location)
        self.provider = provider_dir / "CooperativeFixture.exe"
        (provider_dir / (NAME + ".exe")).rename(self.provider)
        self.player = player_dir / (NAME + ".exe")
        write(player_dir / f"{NAME}_Data/Managed/UnityEngine.CoreModule.dll", self.core)
        write(player_dir / "MonoBleedingEdge/EmbedRuntime/mono-2.0-bdwgc.dll",
              native(exports=["mono_get_root_domain", "mono_runtime_invoke"], dll=True))
        self.addCleanup(self.release_player, self.session)

    def remove_fixture(self, temp):
        # The last receipt can be published just before Windows unloads the apphost.
        def remove():
            temp.cleanup()
            return True
        self.wait(remove)

    def wait(self, check, duration=8):
        deadline = time.monotonic() + duration
        while time.monotonic() < deadline:
            try:
                if value := check():
                    return value
            except (FileNotFoundError, PermissionError):
                pass
            time.sleep(.05)
        self.fail("Timed out waiting for a disposable fixture result")

    def release_player(self, session):
        if (session / "fixture-provider.json").exists():
            (session / "fixture-release").touch()
            self.wait(lambda: (session / "fixture-exited").exists())
        if (session / "session.yaml").exists():
            self.wait(lambda: self.receipt(session)["cleanup_complete"] == "true")
        error = session / "fixture-error"
        if error.exists():
            self.fail(error.read_text())

    def receipt(self, session=None):
        return yaml.safe_load(((session or self.session) / "session.yaml").read_text(encoding="utf-8"))

    def launch(self, mode, *extra, timeout="6", session=None, retry=False):
        return [("retry-launch" if retry else "launch"), "--exe", self.player, "--provider-exe", self.provider,
                "--prepared", "true", "--session-dir", session or self.session, "--game-arg", mode,
                "--timeout-seconds", timeout, *extra]

    @property
    def confirmation(self):
        return f"LAUNCH VIA {self.provider.name} {self.player.name}\n"

    def call(self, *args, reply="", code=0):
        result = subprocess.run([UI, *args], input=reply, capture_output=True, text=True, env=self.env, timeout=30)
        self.assertEqual(result.returncode, code, result.stdout + result.stderr)
        return result.stdout

    def test_provider_cancel_and_changed_binary_refuse_before_launch(self):
        args = self.launch("valid")
        candidate = args.copy()
        candidate[candidate.index("--prepared") + 1] = "false"
        self.assertIn("requires --prepared true", self.call(*candidate, code=2))
        self.assertIn("Cancelled. No launch requested.", self.call(*args, code=2))
        with subprocess.Popen([UI, *args], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                              stderr=subprocess.STDOUT, text=True, env=self.env) as prompt:
            deadline = Timer(20, prompt.kill)
            deadline.start()
            try:
                for line in prompt.stdout:
                    if line.startswith("Type LAUNCH VIA"):
                        break
                else:
                    self.fail("Missing cooperative confirmation")
                with self.provider.open("ab") as file:
                    file.write(b"changed")
                output, _ = prompt.communicate(self.confirmation, timeout=20)
                self.assertEqual(prompt.returncode, 2, output)
                self.assertIn("Provider executable changed", output)
            finally:
                deadline.cancel()
                if prompt.poll() is None:
                    prompt.kill()
        self.assertFalse(self.session.exists())

    def test_verified_handoff_disable_stop_and_explicit_retry(self):
        preflight = self.call(*self.launch("valid"), reply=self.confirmation)
        receipt = self.receipt()
        provider = json.loads((self.session / "fixture-provider.json").read_text())
        player = json.loads((self.session / "fixture-player.json").read_text())
        self.assertEqual(provider["path"], str(self.provider))
        self.assertEqual(player["path"], str(self.player))
        self.assertEqual(receipt["run_id"], player["run"])
        self.assertEqual((receipt["provider_process_id"], receipt["provider_start_utc_ticks"]),
                         (str(provider["pid"]), str(provider["ticks"])))
        self.assertEqual((receipt["process_id"], receipt["process_start_utc_ticks"]),
                         (str(player["pid"]), str(player["ticks"])))
        self.assertNotEqual(player["pid"], provider["pid"])
        self.assertRegex(preflight, rf"Provider PID\s+{provider['pid']}")
        self.assertRegex(preflight, rf"Player PID\s+{player['pid']}")
        self.assertIn("verified player owned", preflight)
        run = receipt["run_id"]
        select = ("wait-session", "--session-dir", self.session, "--exe", self.player,
                  "--expected-run-id", run, "--wait-for-render", "true", "--timeout-seconds", "3")
        matched = self.call(*select, "--process-id", str(player["pid"]), "--process-start-utc-ticks", str(player["ticks"]))
        self.assertIn("Selected game session", matched)
        wrong = self.call(*select, "--process-id", str(provider["pid"]),
                          "--process-start-utc-ticks", str(provider["ticks"]), code=3)
        self.assertIn("process_mismatch", wrong)
        cancelled = self.call("disable", self.session, code=2)
        self.assertIn("Cancelled. No command sent.", cancelled)
        self.assertFalse((self.session / "command.txt").exists())
        disabled = self.call("disable", self.session, reply=f"DISABLE {run}\n")
        self.assertIn("Disable acknowledged", disabled)
        self.assertFalse((self.session / "fixture-exited").exists())
        self.assertIn("Game exited and controller cleanup completed.",
                      self.call("stop", self.session, reply=f"STOP {run}\n"))
        self.assertEqual(self.receipt()["cleanup_complete"], "true")
        previous = (self.session / "session.yaml").read_bytes()

        new = self.root / "retry"
        self.addCleanup(self.release_player, new)
        self.assertIn("verified player owned", self.call(
            *self.launch("valid", "--retry-session-dir", self.session, session=new, retry=True),
            reply=f"RETRY VIA {self.provider.name} {run}\n"))
        second = self.receipt(new)
        self.assertEqual(second["retry_of_run_id"], run)
        self.assertNotEqual(second["run_id"], run)
        self.assertEqual((self.session / "session.yaml").read_bytes(), previous)
        self.call("stop", new, reply=f"STOP {second['run_id']}\n")

    def test_verified_player_with_partial_readiness(self):
        result = self.call(*self.launch("partial", "--wait-for-render", "true", timeout="2"),
                           reply=self.confirmation, code=4)
        self.assertIn("verified player owned", result)
        self.assertRegex(result, r"Engine ready\s+true")
        self.assertRegex(result, r"Runtime ready\s+true")
        self.assertRegex(result, r"Rendering\s+false")
        self.assertIn("Requested readiness remains pending", result)
        self.call("stop", self.session, reply=f"STOP {self.receipt()['run_id']}\n")

    def assert_unowned(self):
        self.wait(lambda: self.receipt()["cleanup_complete"] == "true")
        receipt = self.receipt()
        self.assertEqual(receipt["owned_process"], "false")
        self.assertEqual(receipt["process_id"], "0")
        self.assertEqual(receipt["failure_kind"], "provider_handoff")
        self.assertFalse((self.session / "fixture-exited").exists())
        status = self.call("session", self.session)
        self.assertIn("refused; no player owned", status)
        self.assertIn("Player recovery is unavailable", status)
        forbidden = self.call("stop", self.session, reply=f"STOP {receipt['run_id']}\n", code=2)
        self.assertNotIn("Type STOP", forbidden)
        self.assertFalse((self.session / "command.txt").exists())
        self.assertFalse((self.session / "fixture-exited").exists())
        return status

    def test_wrong_player_path(self):
        result = self.call(*self.launch("wrong-player"), reply=self.confirmation, code=3)
        self.assertIn("executable_mismatch", result)
        self.assert_unowned()
        player = json.loads((self.session / "fixture-player.json").read_text())
        self.assertEqual(player["path"], str(self.provider))

    def test_stale_process_start_identity(self):
        result = self.call(*self.launch("stale-pid"), reply=self.confirmation, code=3)
        self.assertIn("creation_time_mismatch", result)
        self.assert_unowned()

    def test_stale_injector_heartbeat_does_not_adopt_player(self):
        result = self.call(*self.launch("stale-heartbeat", timeout="2"), reply=self.confirmation, code=4)
        self.assertIn("pending; no player owned", result)
        self.assertIn("timed out", self.assert_unowned())

    def test_cancel_wait_never_adopts_candidate(self):
        result = self.call(*self.launch("cancel", "--cancel-after-seconds", "2"),
                           reply=self.confirmation, code=130)
        self.assertIn("Provider launch cancelled", result)
        self.assert_unowned()
        self.assertEqual(yaml.safe_load((self.session / "stop-request.yaml").read_text())["force"], "false")


if __name__ == "__main__":
    unittest.main()
