"""Offline end-to-end tests using disposable Git repositories and queue files."""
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
        return subprocess.check_output(
            ["git", "-C", str(self.repo), *args], text=True).strip()

    def commit(self):
        self.git("-c", "user.name=Queue Tests", "-c", "user.email=queue@example.invalid",
                 "commit", "--allow-empty", "--no-gpg-sign", "-qm", "fixture")

    def launch(self, *args):
        return subprocess.Popen([sys.executable, str(CLI), "--queue", str(self.queue),
                                 *map(str, args)], stdout=subprocess.PIPE,
                                stderr=subprocess.PIPE, text=True)

    def collect(self, process, code):
        out, err = process.communicate(timeout=20)
        self.assertEqual(process.returncode, code, (out, err))
        return json.loads(out)

    def cli(self, *args, code=0):
        return self.collect(self.launch(*args), code)

    def save(self, payload):
        self.payload.write_text(json.dumps(payload), encoding="utf-8")
        return self.payload

    def spec(self, identifier, **updates):
        return {"id": identifier, "title": identifier, "commit": self.head,
                "kind": "controlled", "expected_runtime": {
                    "target": "offline fixture", "estimated_seconds": None},
                "priority": 1, "prerequisites": [], "acceptance_criteria": ["check fixture"],
                **updates}

    def enqueue(self, identifier, **updates):
        return self.cli("enqueue", self.save(self.spec(identifier, **updates)))

    def claim(self, identifier):
        return self.cli("claim", "--repo", self.repo, "--worker", "test", "--id", identifier)

    def passed(self):
        return {"summary": "checked", "evidence_paths": [str(self.evidence)]}

    def test_historical_and_blocked_seeds(self):
        self.cli("init")
        self.cli("init")
        seed = ROOT / "seeds" / "hosted-il2cpp-history.json"
        recorded = self.cli("import-history", seed)
        self.assertTrue(recorded["created"])
        self.assertEqual(recorded["item"]["attempts"], [])
        self.assertEqual(recorded["item"]["result"]["source"], "historical_import")
        self.assertFalse(self.cli("import-history", seed)["created"])
        item = self.cli("enqueue", ROOT / "seeds" / "d3d12-v5-blocked.json")["item"]
        self.assertEqual([reason["code"] for reason in item["block_reasons"]],
                         ["gate_unverified", "gate_unverified"])
        self.assertIsNone(self.cli("next")["item"])
        self.cli("retire", item["request"]["id"], "--reason", "Review moved to a new SHA")
        self.assertEqual(self.cli("inspect", item["request"]["id"])["item"]["status"], "retired")

    def test_priority_identity_and_exact_prerequisites(self):
        gate = {"type": "gate", "id": "review", "commit": self.head, "description": "SHA review"}
        self.enqueue("first")
        self.enqueue("second")
        self.enqueue("gated", prerequisites=[gate], priority=20)
        self.assertFalse(self.enqueue("first")["created"])
        self.cli("enqueue", self.save(self.spec("first", priority=2)), code=1)
        self.cli("enqueue", self.save(self.spec("short", commit="1234567")), code=1)
        self.assertEqual(self.cli("next")["item"]["request"]["id"], "first")
        self.cli("verify-gate", "review", "--commit", "a" * 40, "--evidence", self.evidence)
        self.assertEqual(self.cli("next")["item"]["request"]["id"], "first")
        self.cli("verify-gate", "review", "--commit", self.head, "--evidence", self.evidence)
        self.assertEqual(self.cli("next")["item"]["request"]["id"], "gated")
        dependent = {**gate, "type": "request", "id": "gated"}
        self.enqueue("dependent", prerequisites=[dependent], priority=30)
        claim = self.claim("gated")
        self.cli("revoke-gate", "review", "--commit", self.head, "--reason", "Approval revoked")
        receipt = self.save(self.passed())
        self.cli("complete", "gated", "--token", claim["token"], "--result", receipt, code=1)
        self.cli("verify-gate", "review", "--commit", self.head, "--evidence", self.evidence)
        self.cli("complete", "gated", "--token", claim["token"], "--result", receipt)
        self.assertEqual(self.cli("next")["item"]["request"]["id"], "dependent")

    def test_concurrent_workers_and_interrupted_recovery(self):
        self.enqueue("alpha")
        self.enqueue("beta")
        workers = [self.launch("claim", "--repo", self.repo, "--worker", name)
                   for name in ("one", "two")]
        results = [self.collect(process, 0) for process in workers]
        self.assertEqual(sum(entry["claimed"] for entry in results), 1)
        active = self.cli("list")["lease"]
        self.assertNotIn("token", active)
        self.assertEqual(active["id"], "alpha")
        receipt = self.save(self.passed())
        self.cli("fail", "alpha", "--token", "wrong", "--result", receipt, code=1)
        self.cli("recover", "alpha", "--attempt", 1, "--reason", "worker crash", code=1)
        self.cli("recover", "alpha", "--attempt", 1, "--reason", "worker crash", "--cleanup-confirmed")
        self.assertEqual(self.cli("next")["item"]["request"]["id"], "beta")
        self.cli("retry", "alpha", "--reason", "Coordinator approved another attempt")
        new = self.claim("alpha")
        self.cli("recover", "alpha", "--attempt", 1, "--reason", "stale", "--cleanup-confirmed", code=1)
        entry = self.cli("fail", "alpha", "--token", new["token"], "--result", receipt)["item"]
        self.assertEqual([attempt["status"] for attempt in entry["attempts"]],
                         ["interrupted", "failed"])

    def test_parallel_enqueues_do_not_drop_records(self):
        payloads = []
        for i in range(8):
            identifier = f"job-{i}"
            payload = self.payload.with_name(f"{identifier}.json")
            payload.write_text(json.dumps(self.spec(identifier)), encoding="utf-8")
            payloads.append(payload)
        writers = [self.launch("enqueue", payload) for payload in payloads]
        for process in writers:
            self.assertTrue(self.collect(process, 0)["created"])
        self.assertEqual(len(json.loads(self.queue.read_text())["requests"]), len(payloads))

    def test_stale_checkout_and_physical_deferral(self):
        self.enqueue("physical", kind="physical", priority=900)
        self.enqueue("pending")
        self.enqueue("running", priority=2)
        self.assertFalse(self.claim("physical")["claimed"])
        running = self.claim("running")
        self.commit()
        receipt = self.save(self.passed())
        self.cli("complete", "running", "--token", running["token"], "--result", receipt, code=1)
        self.cli("fail", "running", "--token", running["token"], "--result", receipt)
        stale = self.claim("pending")
        self.assertFalse(stale["claimed"])
        self.assertEqual(stale["block_reasons"][0]["code"], "stale_commit")

    def test_gameplay_requires_five_distinct_isolated_replays(self):
        self.cli("enqueue", self.save(self.spec("gameplay", kind="gameplay")), code=1)
        gate = {"type": "gate", "id": "save-isolation", "commit": self.head, "description": "Isolated saves"}
        self.enqueue("gameplay", kind="gameplay", prerequisites=[gate])
        self.cli("verify-gate", "save-isolation", "--commit", self.head, "--evidence", self.evidence)
        token = self.claim("gameplay")["token"]
        payload = self.passed()
        self.cli("complete", "gameplay", "--token", token, "--result", self.save(payload), code=1)
        profiles = {}
        for name in ("quest3", "quest2", "quest3s", "index", "frame"):
            receipt = self.evidence.with_name(f"{name}.json")
            receipt.touch()
            profiles[name] = {"run_id": name, "status": "passed", "save_isolation_verified": True,
                              "replay_receipt": str(receipt)}
        payload["profiles"] = profiles
        profiles["index"]["save_isolation_verified"] = False
        self.cli("complete", "gameplay", "--token", token, "--result", self.save(payload), code=1)
        profiles["index"]["save_isolation_verified"] = True
        profiles["index"]["run_id"] = "frame"
        self.cli("complete", "gameplay", "--token", token, "--result", self.save(payload), code=1)
        profiles["index"]["run_id"] = "index"
        profiles["index"]["replay_receipt"] = profiles["frame"]["replay_receipt"]
        self.cli("complete", "gameplay", "--token", token, "--result", self.save(payload), code=1)
        profiles["index"]["replay_receipt"] = str(self.evidence.with_name("index.json"))
        item = self.cli("complete", "gameplay", "--token", token, "--result", self.save(payload))["item"]
        self.assertEqual(item["status"], "passed")


if __name__ == "__main__":
    unittest.main()
