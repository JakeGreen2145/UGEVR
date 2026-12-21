"""Offline integration test for gameplay queue flow with save-isolation gate."""
import json
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory
import unittest

ROOT = Path(__file__).resolve().parents[2]
CLI = ROOT / "tools" / "validation_queue" / "validation_queue.py"


class SmokeQueueIntegration(unittest.TestCase):
    def test_gameplay_submit_save_gate_claim_and_complete(self):
        with TemporaryDirectory() as tmp:
            directory = Path(tmp)
            registry = directory / "queue.json"
            repo = directory / "checkout"
            repo.mkdir()
            subprocess.check_call(["git", "-C", str(repo), "init", "-q"])
            subprocess.check_call([
                "git", "-C", str(repo),
                "-c", "user.name=Smoke Test", "-c", "user.email=smoke@example.invalid",
                "commit", "--allow-empty", "--no-gpg-sign", "-qm", "fixture",
            ])
            commit = subprocess.check_output(["git", "-C", str(repo), "rev-parse", "HEAD"], text=True).strip()

            def cli(*arguments, expected=0):
                process = subprocess.run(
                    [sys.executable, "-B", str(CLI), "--queue", str(registry), *map(str, arguments)],
                    capture_output=True, text=True, timeout=30,
                )
                self.assertEqual(process.returncode, expected, (process.stdout, process.stderr))
                return json.loads(process.stdout)

            evidence_file = directory / "smoke-report.json"
            evidence_file.write_text(json.dumps({"replayPassed": True, "saveIsolationVerified": True}), encoding="utf-8")
            req_file = directory / "request.json"
            req_file.write_text(json.dumps({
                "id": "firewatch-smoke",
                "title": "Firewatch M5 simulated smoke",
                "kind": "gameplay",
                "commit": commit,
                "priority": 10,
                "expected_runtime": {"target": "Firewatch", "estimated_seconds": 180},
                "prerequisites": [{
                    "type": "gate",
                    "id": "save-isolation",
                    "commit": commit,
                    "description": "disposable save profile verified",
                }],
                "acceptance_criteria": ["clean launch, stereo capture, and save restoration"],
            }), encoding="utf-8")

            self.assertTrue(cli("submit", req_file)["created"])
            self.assertFalse(cli("claim", "--repo", repo, "--worker", "validator", "--id", "firewatch-smoke")["claimed"])

            cli("verify-gate", "save-isolation", "--commit", commit, "--evidence", evidence_file)
            claimed = cli("claim", "--repo", repo, "--worker", "validator", "--id", "firewatch-smoke")
            self.assertTrue(claimed["claimed"])

            result_file = directory / "result.json"
            result_file.write_text(json.dumps({
                "summary": "Firewatch M5 smoke passed with verified save restoration",
                "evidence_paths": [str(evidence_file)],
                "profiles": {
                    "quest3": {"run_id": "smoke-01", "status": "passed", "save_isolation_verified": True},
                },
            }), encoding="utf-8")
            done = cli("complete", "firewatch-smoke", "--token", claimed["token"], "--result", result_file)
            self.assertEqual(done["item"]["status"], "passed")
            self.assertIsNone(cli("list")["lease"])


if __name__ == "__main__":
    unittest.main()
