"""Focused offline end-to-end tests for the durable GPU validation queue."""
import json
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory
import unittest

ROOT = Path(__file__).resolve().parent
CLI = ROOT / "validation_queue.py"


class QueueTests(unittest.TestCase):
    def setUp(self):
        temporary = TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        directory = Path(temporary.name)
        self.queue = directory / "shared" / "queue.json"
        self.repo = directory / "checkout"
        self.repo.mkdir()
        self.git("init", "-q")
        self.commit()
        self.head = self.git("rev-parse", "HEAD")
        self.payload = directory / "input.json"
        self.evidence = directory / "receipt.json"
        self.evidence.write_text("{}", encoding="utf-8")

    def git(self, *args):
        return subprocess.check_output(["git", "-C", str(self.repo), *args], text=True).strip()

    def commit(self):
        self.git("-c", "user.name=Queue Tests", "-c", "user.email=queue@example.invalid",
                 "commit", "--allow-empty", "--no-gpg-sign", "-qm", "fixture")

    def cli(self, *args, code=0):
        proc = subprocess.run(
            [sys.executable, "-B", str(CLI), "--queue", str(self.queue), *map(str, args)],
            capture_output=True, text=True, timeout=20,
        )
        self.assertEqual(proc.returncode, code, (proc.stdout, proc.stderr))
        return json.loads(proc.stdout)

    def save(self, payload):
        self.payload.write_text(json.dumps(payload), encoding="utf-8")
        return self.payload

    def spec(self, identifier, **updates):
        return {
            "id": identifier,
            "title": identifier,
            "commit": self.head,
            "kind": "controlled",
            "expected_runtime": {"target": "offline fixture", "estimated_seconds": None},
            "priority": 1,
            "prerequisites": [],
            "acceptance_criteria": ["check fixture"],
            **updates,
        }

    def submit(self, identifier, **updates):
        return self.cli("submit", self.save(self.spec(identifier, **updates)))

    def passed(self):
        return {"summary": "checked", "evidence_paths": [str(self.evidence)]}

    def test_submit_claim_complete_and_single_lease_enforcement(self):
        self.assertEqual(self.cli("init")["version"], 1)
        self.assertTrue(self.submit("low", priority=1)["created"])
        self.assertFalse(self.submit("low", priority=1)["created"])
        self.assertTrue(self.submit("high", priority=10)["created"])

        # Wrapped {"request": ...} submission is also accepted directly.
        self.assertTrue(self.cli("submit", self.save({"request": self.spec("wrapped", priority=5)}))["created"])

        nxt = self.cli("next", "--repo", self.repo)
        self.assertEqual(nxt["item"]["request"]["id"], "high")

        claim = self.cli("claim", "--repo", self.repo, "--worker", "gpu-worker")
        self.assertTrue(claim["claimed"])
        self.assertEqual(claim["item"]["request"]["id"], "high")
        token = claim["token"]

        # Lease token is omitted from list and inspect.
        listed = self.cli("list")
        self.assertEqual(listed["lease"]["id"], "high")
        self.assertNotIn("token", listed["lease"])
        self.assertNotIn(token, json.dumps(self.cli("inspect", "high")))

        # Second claim is blocked while lease is active.
        blocked = self.cli("claim", "--repo", self.repo, "--worker", "other", "--id", "low")
        self.assertFalse(blocked["claimed"])
        self.assertEqual(blocked["block_reasons"], [{"code": "runtime_leased", "id": "high"}])

        # Wrong token cannot complete; matching token completes and releases lease.
        self.cli("complete", "high", "--token", "wrong", "--result", self.save(self.passed()), code=1)
        done = self.cli("complete", "high", "--token", token, "--result", self.save(self.passed()))
        self.assertEqual(done["item"]["status"], "passed")
        self.assertIsNone(self.cli("list")["lease"])

    def test_fail_release_recover_retry_and_retire(self):
        self.submit("job-1")
        claim = self.cli("claim", "--repo", self.repo, "--worker", "w1", "--id", "job-1")
        self.cli("fail", "job-1", "--token", claim["token"], "--result", self.save(self.passed()))
        self.assertEqual(self.cli("inspect", "job-1")["item"]["status"], "failed")

        self.cli("retry", "job-1", "--reason", "fixed bug")
        claim2 = self.cli("claim", "--repo", self.repo, "--worker", "w1", "--id", "job-1")
        self.assertTrue(claim2["claimed"])

        # Release refuses missing/wrong token or --cleanup-receipt alone without explicit confirmation.
        self.cli("release", "job-1", "--token", "wrong-token", "--cleanup-verified", "--reason", "bad token", code=1)
        self.cli("release", "job-1", "--token", claim2["token"], "--reason", "missing cleanup", code=1)
        self.cli("release", "job-1", "--token", claim2["token"],
                 "--cleanup-receipt", self.evidence, "--reason", "receipt alone is not confirmation", code=1)
        self.assertEqual(self.cli("list")["lease"]["id"], "job-1")

        # Release succeeds with matching --token and explicit --cleanup-verified (optional receipt attached).
        rel = self.cli("release", "job-1", "--token", claim2["token"], "--cleanup-verified",
                       "--cleanup-receipt", self.evidence, "--reason", "aborted cleanly")
        self.assertIsNone(self.cli("list")["lease"])
        self.assertEqual(self.cli("inspect", "job-1")["item"]["status"], "interrupted")
        self.assertIn(str(self.evidence), rel["item"]["result"]["evidence_paths"])

        # Retry, re-claim, and recover with attempt-bound --cleanup-confirmed (no-token path).
        self.cli("retry", "job-1", "--reason", "rerun")
        claim3 = self.cli("claim", "--repo", self.repo, "--worker", "w1", "--id", "job-1")
        self.assertTrue(claim3["claimed"])
        self.cli("recover", "job-1", "--attempt", "2", "--cleanup-confirmed", "--reason", "stale attempt", code=1)
        self.cli("recover", "job-1", "--attempt", "3", "--cleanup-confirmed", "--reason", "worker exited")
        self.assertIsNone(self.cli("list")["lease"])

        # Retire a queued item.
        self.submit("job-2")
        self.cli("retire", "job-2", "--reason", "superseded")
        self.assertEqual(self.cli("inspect", "job-2")["item"]["status"], "retired")

    def test_stale_commit_and_dirty_checkout_are_refused(self):
        self.submit("pinned")
        tracked = self.repo / "file.txt"
        tracked.write_text("v1", encoding="utf-8")
        self.git("add", "file.txt")
        self.commit()
        # Repo HEAD moved past pinned commit.
        res = self.cli("claim", "--repo", self.repo, "--worker", "w1", "--id", "pinned")
        self.assertFalse(res["claimed"])
        self.assertEqual(res["block_reasons"][0]["code"], "stale_commit")

        # Dirty tracked file is refused.
        self.head = self.git("rev-parse", "HEAD")
        self.submit("clean-check")
        tracked.write_text("dirty", encoding="utf-8")
        self.cli("claim", "--repo", self.repo, "--worker", "w1", "--id", "clean-check", code=1)

    def test_gameplay_requires_save_isolation_gate_and_physical_is_deferred(self):
        # Gameplay without save-isolation gate is rejected on submit.
        self.cli("submit", self.save(self.spec("bad-gameplay", kind="gameplay")), code=1)

        gate = {"type": "gate", "id": "save-isolation", "commit": self.head, "description": "disposable saves"}
        self.submit("firewatch-m5", kind="gameplay", prerequisites=[gate])
        blocked = self.cli("claim", "--repo", self.repo, "--worker", "w1", "--id", "firewatch-m5")
        self.assertFalse(blocked["claimed"])
        self.assertEqual(blocked["block_reasons"][0]["code"], "gate_unverified")

        self.cli("verify-gate", "save-isolation", "--commit", self.head, "--evidence", self.evidence)
        claimed = self.cli("claim", "--repo", self.repo, "--worker", "w1", "--id", "firewatch-m5")
        self.assertTrue(claimed["claimed"])

        # Revoking gate blocks completion.
        self.cli("revoke-gate", "save-isolation", "--commit", self.head, "--reason", "recheck")
        self.cli("complete", "firewatch-m5", "--token", claimed["token"], "--result", self.save(self.passed()), code=1)

        # Physical requests remain deferred.
        self.submit("phys-1", kind="physical")
        self.assertEqual(self.cli("inspect", "phys-1")["item"]["block_reasons"][0]["code"], "physical_deferred")

    def test_import_history_and_request_dependencies(self):
        history = {"request": self.spec("dep-a"), "result": self.passed(), "outcome": "passed"}
        self.cli("import-history", self.save(history))
        dep = {"type": "request", "id": "dep-a", "commit": self.head, "description": "prior pass"}
        self.submit("dep-b", prerequisites=[dep])
        self.assertTrue(self.cli("inspect", "dep-b")["item"]["ready"])


if __name__ == "__main__":
    unittest.main()
