"""Offline public CLI controls. Never starts Unity or a game."""
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest
import uuid

ROOT = Path(__file__).resolve().parents[2]
CLI = ROOT / "controller/UGEVR.Controller/bin/Release/net10.0/UGEVR.Controller.dll"
SOURCE = os.environ.get("UGEVR_TEST_CHART_SOURCE")
PAYLOAD = os.environ.get("UGEVR_TEST_CHART_PAYLOAD")
RECEIVER = os.environ.get("UGEVR_TEST_CHART_RECEIVER")


def inventory(root):
    return {p.relative_to(root): hashlib.sha256(p.read_bytes()).hexdigest() if p.is_file() else "-"
            for p in root.rglob("*")}


@unittest.skipUnless(os.name == "nt", "Windows chart")
class Chart(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory(dir=ROOT / "build")
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)
        self.session = self.root / "run"

    def cli(self, command, *args, code=2):
        result = subprocess.run(["dotnet", CLI, "hosted-chart", command, "--session-dir",
                                 self.session, *args], capture_output=True, text=True, timeout=30)
        self.assertEqual(result.returncode, code, result.stdout + result.stderr)
        return {k: json.loads(v) for k, v in (line.split(": ", 1) for line in result.stdout.splitlines())}

    def test_stale_process_and_run(self):
        self.session.mkdir()
        run = uuid.uuid4().hex
        record = dict(state="running", mode="early-stop", run_id=run, process_id=str(os.getpid()),
                      process_start_utc_ticks="1", executable=str(self.session / "Hosted/HostedCamera.exe"),
                      chart_sha256="f772309c7b11f2086f3ce32cb97f1e19c15f5664f8ff07de49f0bd6eaf62f35f")
        path = self.session / "chart.yaml"
        path.write_text("".join(f"{k}: {json.dumps(v)}\n" for k, v in record.items()))
        before = inventory(self.session)
        self.assertIn("Stale", self.cli("stop", "--expected-run-id", uuid.uuid4().hex)["error"])
        self.assertIn("creation_time_mismatch", self.cli("status")["error"])
        self.assertIn("creation_time_mismatch", self.cli("stop", "--expected-run-id", run)["error"])
        self.assertEqual(inventory(self.session), before)

    @unittest.skipUnless(SOURCE and RECEIVER, "Set chart source and receiver payload")
    def test_passive_opt_in_and_identity(self):
        source = Path(SOURCE)
        before = inventory(source)
        args = ["--source", source, "--payload", RECEIVER]
        self.assertIn("payload", self.cli("prepare", *args)["error"])
        record = self.cli("prepare", *args, "--receiver", "true", code=0)
        self.assertIn("receiver_sha256", record)
        subprocess.run([sys.executable, "-B", Path(__file__).with_name("test_capture_chart.py"),
                        CLI, self.session], check=True, timeout=35)
        self.assertIn("opt-in", self.cli("desktop", "--allow-attach", "false")["error"])
        self.assertIn("matching", self.cli("launch", "--mode", "complete", "--enable-stereo", "true")["error"])
        self.assertFalse((self.session / "chart-owner").exists())
        select = ["--expected-run-id", record["run_id"], "--process-id", str(os.getpid()),
                  "--process-start-utc-ticks", "1"]
        record.update(mode="desktop", state="running", process_id=str(os.getpid()),
                      process_start_utc_ticks="1", owned_process="false")
        path = self.session / "chart.yaml"

        def save():
            path.write_text("".join(f"{k}: {json.dumps(v)}\n" for k, v in record.items()))

        save()
        original = path.read_bytes()
        for verb in ("attach", "detach", "restart-attach"):
            self.assertIn("creation_time_mismatch", self.cli(verb, *select)["error"])
            for index in (1, 3, 5):
                wrong = select.copy()
                wrong[index] = "42"
                self.assertIn("Stale", self.cli(verb, *wrong)["error"])
            self.assertIn("Unknown option", self.cli(verb, *select, "--force", "true")["error"])
        self.assertEqual(original, path.read_bytes())
        record["owned_process"] = "true"
        save()
        self.assertIn("opted-in", self.cli("attach", *select)["error"])
        self.assertEqual(inventory(source), before)

    def test_unknown_payload(self):
        source = self.root / "project/Hosted"
        source.mkdir(parents=True)
        self.assertIn("payload", self.cli("prepare", "--source", source, "--payload", source)["error"])
        self.assertFalse(self.session.exists())

    @unittest.skipUnless(SOURCE and PAYLOAD, "Set accepted source and rebuilt payload paths")
    def test_exact_preparation_and_faults(self):
        source = Path(SOURCE)
        payload = Path(PAYLOAD)
        before = inventory(source)
        args = ["--source", source, "--payload", payload]
        prepared = self.cli("prepare", *args, code=0)
        self.assertEqual(prepared["state"], "prepared")
        self.assertEqual(self.cli("status", code=0)["run_id"], prepared["run_id"])
        self.assertIn("fresh", self.cli("prepare", *args)["error"])
        hosted = self.session / "Hosted"
        self.assertFalse((hosted / "BepInEx/LogOutput.log").exists())
        self.assertIn("opt-in", self.cli("launch", "--mode", "complete", "--enable-stereo", "false")["error"])
        self.assertFalse((self.session / "chart-owner").exists())

        # No valid executable is ever offered to the launch fault path.
        (hosted / "HostedCamera.exe").write_bytes(b"offline")
        result = self.cli("launch", "--mode", "complete", "--enable-stereo", "true", code=3)
        self.assertEqual(result["state"], "unavailable")
        self.assertEqual(result["process_id"], "0")
        self.assertIn("Unavailable chart", result["last_error"])
        self.assertEqual(self.cli("status", code=3)["cleanup_complete"], "false")

        bad = self.root / "bad"
        shutil.copytree(payload, bad)
        self.session = self.root / "other"
        (bad / "openxr_loader.dll").write_bytes(b"wrong")
        self.assertIn("openxr_loader.dll", self.cli("prepare", "--source", source, "--payload", bad)["error"])
        self.assertFalse(self.session.exists())
        self.assertEqual(inventory(source), before)


if __name__ == "__main__":
    (ROOT / "build").mkdir(exist_ok=True)
    unittest.main(verbosity=2)
