"""Offline unit tests for tools.validation_queue.job_runner."""

from __future__ import annotations

import hashlib
import json
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

from tools.validation_queue import job_runner

QUEUE_CLI = Path(__file__).resolve().parent / "validation_queue.py"


class JobRunnerTests(unittest.TestCase):
    def setUp(self) -> None:
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        self.queue = self.root / "queue.json"
        self.repo = self.root / "checkout"
        self.repo.mkdir()
        self._git("init", "-q")
        self._git(
            "-c",
            "user.name=Runner Tests",
            "-c",
            "user.email=runner@example.invalid",
            "commit",
            "--allow-empty",
            "--no-gpg-sign",
            "-qm",
            "fixture",
        )
        self.head = self._git("rev-parse", "HEAD")

        self.fixture_dir = self.root / "fixture_src"
        self.fixture_dir.mkdir()
        self.pin_file = self.fixture_dir / "payload.txt"
        self.pin_file.write_bytes(b"pinned-fixture-bytes")
        self.pin_sha = hashlib.sha256(b"pinned-fixture-bytes").hexdigest().upper()

    def _git(self, *args: str) -> str:
        return subprocess.check_output(["git", "-C", str(self.repo), *args], text=True).strip()

    def _queue_cmd(self, *args: str) -> dict:
        out = subprocess.check_output(
            [sys.executable, "-B", str(QUEUE_CLI), "--queue", str(self.queue), *args],
            text=True,
        )
        return json.loads(out)

    def _enqueue(self, request_id: str) -> None:
        req_file = self.root / f"{request_id}.json"
        req_file.write_text(
            json.dumps(
                {
                    "id": request_id,
                    "title": request_id,
                    "commit": self.head,
                    "kind": "controlled",
                    "expected_runtime": {"target": "offline fixture", "estimated_seconds": None},
                    "priority": 1,
                    "prerequisites": [],
                    "acceptance_criteria": ["synthetic check"],
                }
            ),
            encoding="utf-8",
        )
        self._queue_cmd("enqueue", str(req_file))

    def test_happy_path_claims_runs_verifies_writes_sanitized_receipt_and_completes(self) -> None:
        self._enqueue("job-pass")
        receipt_path = self.root / "out" / "queue-receipt.json"
        stage_dest = self.root / "staged"
        spec = {
            "request_id": "job-pass",
            "repo": str(self.repo),
            "worker": "validator-test",
            "pin_files": {str(self.pin_file): self.pin_sha},
            "stage": {
                "source_dir": str(self.fixture_dir),
                "dest_dir": str(stage_dest),
                "files": ["payload.txt"],
            },
            "command": {"argv": [sys.executable, "-c", "print('ok')"]},
            "replay_command": {"argv": [sys.executable, "-c", "print('replay-ok')"]},
            "cleanup_check_command": {"argv": [sys.executable, "-c", "print('clean')"]},
            "receipt_path": str(receipt_path),
        }
        outcome = job_runner.run_job(spec, spec_dir=self.root, queue_cli=QUEUE_CLI, queue_path=self.queue)
        self.assertTrue(outcome["ok"], outcome)
        self.assertEqual(outcome["status"], "passed")
        self.assertEqual(outcome["queue_action"], "complete")
        self.assertTrue(outcome["queue_finalized"])
        self.assertEqual(outcome["command"]["exit_code"], 0)
        self.assertTrue((stage_dest / "payload.txt").is_file())
        self.assertTrue(receipt_path.is_file())

        # Verify lease released and status recorded as passed in queue
        state = self._queue_cmd("list")
        self.assertIsNone(state["lease"])
        self.assertEqual(state["items"][0]["status"], "passed")

        # Verify no lease token leaked into receipt or outcome
        receipt_text = receipt_path.read_text(encoding="utf-8")
        self.assertNotIn("token", receipt_text.lower())
        self.assertNotIn("token", json.dumps(outcome).lower())

    def test_pin_mismatch_fails_before_claiming_lease(self) -> None:
        self._enqueue("job-bad-pin")
        spec = {
            "request_id": "job-bad-pin",
            "repo": str(self.repo),
            "worker": "validator-test",
            "pin_files": {str(self.pin_file): "0" * 64},
            "command": {"argv": [sys.executable, "-c", "print('should-not-run')"]},
            "receipt_path": str(self.root / "out" / "receipt.json"),
        }
        outcome = job_runner.run_job(spec, spec_dir=self.root, queue_cli=QUEUE_CLI, queue_path=self.queue)
        self.assertFalse(outcome["ok"])
        self.assertFalse(outcome["claimed"])
        self.assertEqual(outcome["status"], "preflight_failed")
        state = self._queue_cmd("list")
        self.assertEqual(state["items"][0]["status"], "queued")
        self.assertIsNone(state["lease"])

    def test_nonzero_command_exit_is_captured_and_marks_failed(self) -> None:
        self._enqueue("job-fail-37")
        receipt_path = self.root / "out" / "receipt-fail.json"
        spec = {
            "request_id": "job-fail-37",
            "repo": str(self.repo),
            "worker": "validator-test",
            "pin_files": {str(self.pin_file): self.pin_sha},
            "command": {"argv": [sys.executable, "-c", "import sys; sys.exit(37)"]},
            "cleanup_check_command": {"argv": [sys.executable, "-c", "print('clean')"]},
            "receipt_path": str(receipt_path),
        }
        outcome = job_runner.run_job(spec, spec_dir=self.root, queue_cli=QUEUE_CLI, queue_path=self.queue)
        self.assertFalse(outcome["ok"])
        self.assertTrue(outcome["claimed"])
        self.assertEqual(outcome["status"], "failed")
        self.assertEqual(outcome["command"]["exit_code"], 37)
        self.assertEqual(outcome["queue_action"], "fail")
        self.assertTrue(outcome["queue_finalized"])
        state = self._queue_cmd("list")
        self.assertEqual(state["items"][0]["status"], "failed")
        self.assertIsNone(state["lease"])

    def test_cleanup_failure_holds_lease_by_default(self) -> None:
        self._enqueue("job-cleanup-fail")
        receipt_path = self.root / "out" / "receipt-cleanup.json"
        spec = {
            "request_id": "job-cleanup-fail",
            "repo": str(self.repo),
            "worker": "validator-test",
            "pin_files": {str(self.pin_file): self.pin_sha},
            "command": {"argv": [sys.executable, "-c", "print('ok')"]},
            "cleanup_check_command": {"argv": [sys.executable, "-c", "import sys; sys.exit(2)"]},
            "receipt_path": str(receipt_path),
        }
        outcome = job_runner.run_job(
            spec,
            spec_dir=self.root,
            queue_cli=QUEUE_CLI,
            queue_path=self.queue,
        )
        self.assertFalse(outcome["ok"])
        self.assertFalse(outcome["cleanup_ok"])
        self.assertTrue(outcome["lease_held"])
        self.assertEqual(outcome["queue_action"], "held_for_recovery")
        state = self._queue_cmd("list")
        self.assertEqual(state["items"][0]["status"], "running")
        self.assertIsNotNone(state["lease"])


    def test_exception_before_cleanup_holds_lease_by_default(self) -> None:
        self._enqueue("job-cleanup-exc")
        receipt_path = self.root / "out" / "receipt-exc.json"
        spec = {
            "request_id": "job-cleanup-exc",
            "repo": str(self.repo),
            "worker": "validator-test",
            "pin_files": {str(self.pin_file): self.pin_sha},
            "command": {"argv": [sys.executable, "-c", "print('ok')"]},
            "cleanup_check_command": {"argv": []},
            "receipt_path": str(receipt_path),
        }
        outcome = job_runner.run_job(
            spec,
            spec_dir=self.root,
            queue_cli=QUEUE_CLI,
            queue_path=self.queue,
        )
        self.assertFalse(outcome["ok"])
        self.assertFalse(outcome["cleanup_ok"])
        self.assertTrue(outcome["lease_held"])
        self.assertEqual(outcome["queue_action"], "held_for_recovery")
        state = self._queue_cmd("list")
        self.assertEqual(state["items"][0]["status"], "running")
        self.assertIsNotNone(state["lease"])


    def test_rejected_finalization_reports_lease_held(self) -> None:
        self._enqueue("job-stale-complete")
        receipt_path = self.root / "out" / "receipt-stale.json"
        # Advance repo HEAD during the job so `validation_queue.py complete` rejects it and keeps the lease.
        advance_cmd = [
            sys.executable,
            "-c",
            (
                "import subprocess, sys; "
                "subprocess.check_call(['git', '-C', sys.argv[1], '-c', 'user.name=T', "
                "'-c', 'user.email=t@e.invalid', 'commit', '--allow-empty', '--no-gpg-sign', '-qm', 'move'])"
            ),
            str(self.repo),
        ]
        spec = {
            "request_id": "job-stale-complete",
            "repo": str(self.repo),
            "worker": "validator-test",
            "pin_files": {str(self.pin_file): self.pin_sha},
            "command": {"argv": advance_cmd},
            "cleanup_check_command": {"argv": [sys.executable, "-c", "print('clean')"]},
            "receipt_path": str(receipt_path),
        }
        outcome = job_runner.run_job(
            spec,
            spec_dir=self.root,
            queue_cli=QUEUE_CLI,
            queue_path=self.queue,
        )
        self.assertFalse(outcome["ok"])
        self.assertTrue(outcome["claimed"])
        self.assertFalse(outcome["queue_finalized"])
        self.assertTrue(outcome["lease_held"])
        state = self._queue_cmd("list")
        self.assertIsNotNone(state["lease"])


if __name__ == "__main__":
    unittest.main()
