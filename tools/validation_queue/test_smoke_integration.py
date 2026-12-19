"""Offline integration with the retained smoke producer and the real server-log auditor."""
import importlib.util
import json
import os
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory
import unittest

ROOT = Path(__file__).resolve().parents[2]
FIXTURES = ROOT / "tests" / "test_smoke_inventory.py"


@unittest.skipUnless(os.name == "nt" and FIXTURES.is_file(), "Windows smoke inventory fixtures required")
class SmokeQueueIntegration(unittest.TestCase):
    def test_relabelled_server_then_genuine_five_session_import(self):
        sys.path.insert(0, str(ROOT))
        self.addCleanup(sys.path.pop, 0)
        module = importlib.util.spec_from_file_location("smoke_fixtures", FIXTURES)
        fixtures = importlib.util.module_from_spec(module)
        module.loader.exec_module(fixtures)
        temp = TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        directory = Path(temp.name)
        registry = directory / "queue.json"
        request_file = directory / "request.json"
        result_file = directory / "result.json"
        matrix_file = directory / "matrix.json"

        def cli(*arguments, expected=0):
            process = subprocess.run(
                [sys.executable, "-B", str(ROOT / "tools/validation_queue/validation_queue.py"),
                 "--queue", str(registry), *arguments],
                capture_output=True, text=True, timeout=120)
            self.assertEqual(process.returncode, expected, (process.stdout, process.stderr))
            return json.loads(process.stdout)

        commit = "a" * 40
        request = dict(id="paired", title="paired", kind="gameplay", commit=commit, priority=1,
                       expected_runtime=dict(target="synthetic Firewatch", estimated_seconds=None),
                       prerequisites=[dict(type="gate", id="save-isolation", commit=commit,
                                           description="save isolation")], acceptance_criteria=["five runs"])
        request_file.write_text(json.dumps(request))
        profiles = {}
        for index, name in enumerate(("quest3", "quest2", "quest3s", "index", "frame"), 1):
            fixture = fixtures.InventoryFixture(directory, profile=name, index=index)
            binding = fixture.complete()
            replay = fixture.folder / "replay.json"
            replay.write_text(json.dumps(dict(replayPassed=True, saveIsolationVerified=True,
                                              driverIsolation=binding)))
            profiles[name] = dict(run_id=fixture.run, status="passed", save_isolation_verified=True,
                                  replay_receipt=str(replay), driver_isolation=binding)
        matrix_file.write_text(json.dumps(dict(scope="simulated_gameplay_matrix", replayPassed=True,
                                               runs={key: item["run_id"] for key, item in profiles.items()},
                                               saveIsolationVerified=dict.fromkeys(profiles, True))))
        result = dict(summary="fixture", evidence_paths=[str(matrix_file)], profiles=profiles)
        attest = ("attest-gameplay", request_file, "--result", result_file, "--matrix", matrix_file,
                  "--historical", "--smoke-evidence-root", directory / "evidence")
        # A complete, clean sixth server session belongs to a different game process.
        other = fixtures.InventoryFixture(directory, profile="quest3", index=6)
        profile = profiles["quest3"]
        genuine = profile["driver_isolation"]
        relabelled = {**other.complete(), "run_id": profile["run_id"]}
        replay = Path(profile["replay_receipt"])
        for binding, expected in ((relabelled, 1), (genuine, 0)):
            profile["driver_isolation"] = binding
            replay.write_text(json.dumps(dict(replayPassed=True, saveIsolationVerified=True,
                                              driverIsolation=binding)))
            result_file.write_text(json.dumps(result))
            response = cli(*attest, expected=expected)
            if expected:
                self.assertIn("independent smoke inventory does not match", response["error"])
        history = directory / "history.json"
        history.write_text(json.dumps(dict(request=request, result=result, outcome="passed")))
        self.assertEqual(cli("import-history", history)["item"]["status"], "passed")
        (directory / "evidence" / profile["run_id"] / "session" / "stop.txt").write_text("{}")
        cli("import-history", history, expected=1)
