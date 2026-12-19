"""Unit tests for tools.pr_readiness.supervisor_snapshot."""

from __future__ import annotations

import json
import tempfile
import unittest
from pathlib import Path

from tools.pr_readiness import supervisor_snapshot


class SupervisorSnapshotTests(unittest.TestCase):
    def test_sanitize_text_strips_local_paths_and_long_hex_tokens(self) -> None:
        raw = r"Lease token " + ("ab" * 32) + r" at C:\Users\jakeg\secret\file.json and /home/alice/x"
        cleaned = supervisor_snapshot.sanitize_text(raw)
        self.assertNotIn("C:\\Users", cleaned)
        self.assertNotIn("/home/alice", cleaned)
        self.assertNotIn("ab" * 32, cleaned)
        self.assertIn("[local-path]", cleaned)
        self.assertIn("[redacted-hex]", cleaned)

    def test_summarize_queue_payload_counts_and_omits_tokens(self) -> None:
        payload = {
            "lease": {"request_id": "openxr-depth-v2", "token": "f" * 64},
            "items": [
                {"status": "running", "ready": False, "request": {"id": "openxr-depth-v2", "kind": "gpu"}, "block_reasons": []},
                {"status": "queued", "ready": True, "request": {"id": "v5-mono", "kind": "gpu"}, "block_reasons": []},
                {
                    "status": "queued",
                    "ready": False,
                    "request": {"id": "isolated-boot", "kind": "singleton"},
                    "block_reasons": [r"held at C:\Users\jakeg\private\stage.json"],
                },
                {"status": "passed", "ready": False, "request": {"id": "old-pass", "kind": "gpu"}, "block_reasons": []},
                {"status": "failed", "ready": False, "request": {"id": "old-fail", "kind": "gpu"}, "block_reasons": []},
            ],
        }
        summary = supervisor_snapshot.summarize_queue_payload(payload)
        self.assertEqual(summary["counts"]["running"], 1)
        self.assertEqual(summary["counts"]["runnable"], 1)
        self.assertEqual(summary["counts"]["blocked"], 1)
        self.assertEqual(summary["counts"]["passed"], 1)
        self.assertEqual(summary["counts"]["failed"], 1)
        self.assertTrue(summary["lease"]["active"])
        self.assertEqual(summary["lease"]["request_id"], "openxr-depth-v2")
        serialized = json.dumps(summary)
        self.assertNotIn("f" * 64, serialized)
        self.assertNotIn("C:\\Users", serialized)

    def test_classify_pull_requests_separates_trials_from_production(self) -> None:
        prs = [
            {"number": 319, "title": "DO NOT MERGE - canary", "headRefName": "trial/v3", "baseRefName": "coord", "isDraft": False},
            {"number": 324, "title": "Fix replay markers", "headRefName": "worker/replay", "baseRefName": "main", "isDraft": False},
            {"number": 322, "title": "Inbox admission", "headRefName": "worker/inbox", "baseRefName": "main", "isDraft": True},
        ]
        classified = supervisor_snapshot.classify_pull_requests(prs)
        self.assertEqual(classified["open_trial_count"], 1)
        self.assertEqual(classified["open_production_count"], 2)
        self.assertEqual([p["number"] for p in classified["trial_prs"]], [319])
        self.assertEqual([p["number"] for p in classified["production_prs"]], [324, 322])

    def test_offline_snapshot_runs_against_repo_and_temp_queue(self) -> None:
        repo = Path(__file__).resolve().parents[2]
        with tempfile.TemporaryDirectory() as tmp:
            qpath = Path(tmp) / "queue.json"
            snap = supervisor_snapshot.build_snapshot(repo=repo, queue_path=qpath, offline=True)
            self.assertEqual(snap["version"], 1)
            self.assertTrue(snap["git"]["head_sha"])
            self.assertTrue(snap["queue"]["available"])
            self.assertEqual(snap["github"]["skipped"], "offline")


if __name__ == "__main__":
    unittest.main()
