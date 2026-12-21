"""Focused offline tests for path-based PR routing and worker execution."""
from copy import deepcopy
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

from . import inspection_offline, openxr_offline, routing as r, worker
from .routing import digest

GPU = "diagnostics/UnityV5Mono/Loader.inl"
CODE = "src/SpectatorOutput.cs"


def subject(*paths):
    return dict(repo=r.policy.REPO, pr=999990, head="a" * 40, base="b" * 40, head_ref="worker/demo",
                dependencies={"gate": "c" * 40}, paths=sorted(paths))


def decisions(s, canary=False):
    route = r.canary_plan(s, digest(s)) if canary else r.plan(s)
    key = digest(route)
    author, reviewer = (r.CANARY_AUTHOR, r.CANARY_REVIEWER) if canary else ("author", "reviewer")
    review = dict(plan_sha256=key, actor=reviewer, decision="approved")
    results = {name: dict(argv_sha256=digest(r.CATALOG["tests"][name]["argv"]), exit_code=0,
                          output_sha256=digest(name)) for name in route["tests"]}
    outcomes = dict(actor=author, plan_sha256=key, results=results)
    exclusive = {name: dict(plan_sha256=key, request_sha256=digest(["request", name]),
                            attempt=2, scope=name, validator="validator",
                            evidence_sha256=digest(["proof", name]), verdict="passed")
                 for name in route["exclusive"]}
    pins = dict(review=digest(review), outcomes=digest(outcomes), hosted={},
                exclusive={name: digest(row) for name, row in exclusive.items()})
    return dict(author=author, reviewer=reviewer, review=review, outcomes=outcomes,
                hosted={}, exclusive=exclusive, pins=pins)


class Routing(unittest.TestCase):
    def test_path_based_classification_repo_mixed_and_exclusive(self):
        catalog = deepcopy(r.CATALOG)
        catalog["tests"]["v5-mono-offline"]["paths"].remove(GPU)
        with patch.object(r, "CATALOG", catalog), patch.object(r, "CATALOG_SHA256", digest(catalog)):
            for paths, expected in [([CODE], "repo"), ([GPU], "exclusive"), ([CODE, GPU], "mixed")]:
                s = subject(*paths)
                route = r.plan(s)
                self.assertEqual(route["route"], expected)
                self.assertTrue(r.evaluate(s, **decisions(s))["ready"])
                self.assertEqual(bool(route["exclusive"]), GPU in paths)
                self.assertEqual(bool(route["tests"]), CODE in paths)

    def test_new_valid_repo_files_route_cleanly_without_routing_pr(self):
        for path in (
            "docs/example.md",
            "diagnostics/NewFeature/Check.py",
            "diagnostics/NewFeature/Fixture.cs",
            "scripts/New-Helper.ps1",
            "tests/test_new_feature.py",
            "tools/check_and_pr.py",
            ".github/workflows/ci.yml",
        ):
            with self.subTest(path=path):
                s = subject(path)
                route = r.plan(s)
                self.assertEqual(route["route"], "repo")
                self.assertTrue(route["tests"])
                self.assertEqual(route["exclusive"], [])
                self.assertTrue(r.evaluate(s, **decisions(s))["ready"])

    def test_unsafe_trial_and_live_workflow_paths_require_triage(self):
        for path in (
            "docs/../escape.md",
            "unknown/unrecognized.bin",
            "docs/agents/review-trial-v3.md",
        ):
            with self.subTest(path=path):
                s = subject(CODE, path)
                route = r.plan(s)
                self.assertEqual(route["route"], "triage")
                self.assertFalse(r.evaluate(s, **decisions(s))["ready"])

    def test_catalog_has_no_per_commit_historical_routing(self):
        self.assertEqual(r.CATALOG["historical"], {})
        self.assertFalse(hasattr(r, "FEATURES"))
        self.assertFalse(hasattr(r, "STORED_REPLAY_DELTA"))

    def test_known_gpu_fixtures_route_by_path_without_pr_or_sha_pins(self):
        for path in ("diagnostics/UguiPointer/BuildPointerGame.cs", "diagnostics/UguiPointer/PointerGame.cs"):
            with self.subTest(path=path):
                s = dict(subject(path), pr=12345, head="1" * 40)
                route = r.plan(s)
                self.assertEqual(route["route"], "mixed")
                self.assertEqual(route["exclusive"], ["ugui-pointer-visible-d3d11"])
                self.assertIn("pointer", route["tests"])
                self.assertIsNotNone(r.exclusive_test(s, digest(route), "ugui-pointer-visible-d3d11"))
        for path in (
            "adapters/UguiPointer/SyntheticUguiPointer.cs",
            "tests/UguiPointer/Program.cs",
            "diagnostics/UguiPointer/verify.py",
        ):
            with self.subTest(path=path):
                route = r.plan(subject(path))
                self.assertEqual(route["route"], "repo")
                self.assertEqual(route["exclusive"], [])
                self.assertIn("pointer", route["tests"])
        for path in ("diagnostics/UnityOpenXR/OpenXRScaleProbe.cs", "src/OpenXRD3D11Depth.cs"):
            with self.subTest(path=path):
                route = r.plan(subject(path))
                self.assertEqual(route["route"], "mixed")
                self.assertEqual(route["exclusive"], ["openxr-depth"])

    def test_exclusive_test_honors_holds_and_plan_digest(self):
        gpu_s = subject(GPU)
        gpu_plan = r.plan(gpu_s)
        task = r.exclusive_test(gpu_s, digest(gpu_plan), "v5-mono")
        self.assertEqual(task["resource"], "gpu")
        self.assertEqual(task["argv"], [])
        self.assertIsNone(r.exclusive_test(gpu_s, "0" * 64, "v5-mono"))
        self.assertIsNone(r.exclusive_test(gpu_s, digest(gpu_plan), "links"))

        held_s = subject("scripts/Invoke-IsolatedBootCheck.ps1")
        held_plan = r.plan(held_s)
        self.assertEqual(held_plan["exclusive"], ["isolated-boot"])
        self.assertIsNone(r.exclusive_test(held_s, digest(held_plan), "isolated-boot"))
        self.assertIn("HOLD", r.evaluate(held_s, **decisions(held_s))["reasons"])

    def test_saves_and_policy_and_queue_paths_select_expected_suites(self):
        self.assertIn("saves", r.plan(subject("scripts/SmokeSaveIsolation.ps1"))["tests"])
        self.assertIn("policy", r.plan(subject("tools/pr_readiness/routing.py"))["tests"])
        self.assertIn("queue", r.plan(subject("tools/validation_queue/validation_queue.py"))["tests"])
        self.assertIn("firewatch-continue-offline", r.plan(subject("tests/test_firewatch_continue.py"))["tests"])

    def test_evaluate_requires_independent_review_and_passing_outcomes(self):
        s = subject(CODE)
        good = decisions(s)
        self.assertTrue(r.evaluate(s, **good)["ready"])

        # Author cannot review their own PR.
        self_review = deepcopy(good)
        self_review["review"]["actor"] = self_review["reviewer"] = self_review["author"]
        self_review["pins"]["review"] = digest(self_review["review"])
        self.assertIn("REVIEW_REQUIRED", r.evaluate(s, **self_review)["reasons"])

        # Failed exit code blocks readiness.
        failed = deepcopy(good)
        failed["outcomes"]["results"]["controller"]["exit_code"] = 1
        failed["pins"]["outcomes"] = digest(failed["outcomes"])
        self.assertIn("TESTS_REQUIRED", r.evaluate(s, **failed)["reasons"])

        # Missing exclusive proof blocks mixed PRs.
        mixed = subject(CODE, GPU)
        mixed_args = decisions(mixed)
        mixed_args["exclusive"] = mixed_args["pins"]["exclusive"] = {}
        self.assertEqual(r.evaluate(mixed, **mixed_args)["reasons"], ["EXCLUSIVE_REQUIRED"])

    @patch.object(r, "CANARY_PATH", "docs/agents/review-trial-synthetic.md")
    def test_canary_stays_isolated_from_production(self):
        s = dict(subject(r.CANARY_PATH), head_ref=r.CANARY_REF, dependencies={})
        args = decisions(s, True)
        self.assertTrue(r.evaluate_canary(s, digest(s), **args)["ready"])
        self.assertFalse(r.evaluate(s, **args)["ready"])


class Worker(unittest.TestCase):
    def test_reject_skips_failures_and_empty_runs(self):
        for raw, code in [(b"Ran 0 tests in 1s\nOK", 0), (b"Ran 1 test in 1s\nOK (skipped=1)", 0),
                          (b"Ran 1 test in 1s\nOK", 1), (b"success", 0)]:
            with patch.object(subprocess, "run", return_value=subprocess.CompletedProcess([], code, raw)):
                with self.assertRaises(ValueError):
                    worker.command_output(["python", "-B", "-m", "unittest", "tests"])

    def test_offline_probe_commands_never_pass_run_player(self):
        for name, (script, markers) in openxr_offline.CHECKS.items():
            with patch.object(openxr_offline.shutil, "which", return_value=sys.executable), \
                    patch.object(Path, "is_file", return_value=False), \
                    patch.object(subprocess, "check_output", return_value=b"\n".join(markers)) as run:
                openxr_offline.run(name)
                self.assertEqual(run.call_args.args[0][1:],
                                 ["-NoProfile", "-NonInteractive", "-File", f"scripts/{script}.ps1"])

    def test_inspection_no_skip_requires_all_cases_successful(self):
        bad = unittest.TestResult()
        bad.testsRun = 2
        bad.skipped.append(("case", "missing zip"))
        with self.assertRaises(ValueError):
            inspection_offline.require_full_result(bad, 2)
        ok = unittest.TestResult()
        ok.testsRun = 2
        inspection_offline.require_full_result(ok, 2)

    def test_worker_from_separate_base_recomputes_diff_and_rejects_broken_links_or_bad_catalog(self):
        with tempfile.TemporaryDirectory() as tmp:
            directory = Path(tmp)
            def git(*args):
                return subprocess.check_output(["git", *args], cwd=directory).decode().strip()
            git("init", "-q")
            git("config", "user.name", "Fixture")
            git("config", "user.email", "fixture@example.invalid")
            for name in ("worker.py", "policy.py", "replay.py", "routing.py", "single_app.py",
                         "openxr_offline.py", "inspection_offline.py", "catalog.json", "trial_exclusions.json"):
                target = directory / "tools/pr_readiness" / name
                target.parent.mkdir(parents=True, exist_ok=True)
                target.write_bytes((Path(__file__).parent / name).read_bytes())
            for name in ("tools/validation_queue/publisher/__init__.py", "docs/validation.json"):
                target = directory / name
                target.parent.mkdir(parents=True, exist_ok=True)
                target.write_bytes((worker.ROOT / name).read_bytes())
            git("add", ".")
            git("commit", "-qm", "trusted base")
            base = git("rev-parse", "HEAD")

            def run():
                head = git("rev-parse", "HEAD")
                return subprocess.run([sys.executable, "-I", "-S", "-B", str(worker.ROOT / "tools/pr_readiness/worker.py"),
                                       "--author", "fixture", "--head", head, "--pr", "999990", "--base", base,
                                       "--head-ref", "worker/fixture"], capture_output=True, cwd=directory)

            (directory / "docs/test.md").write_text("[result](validation.json)")
            git("add", ".")
            git("commit", "-qm", "documentation")
            result = run()
            self.assertEqual(result.returncode, 0, result.stderr)
            data = json.loads(result.stdout)
            self.assertEqual(data["subject"]["paths"], ["docs/test.md"])
            self.assertEqual(set(data["outcomes"]["results"]), {"links", "integrity"})

            (directory / "docs/test.md").write_text("[broken](missing.md)")
            git("commit", "-qam", "broken link")
            self.assertNotEqual(run().returncode, 0)

            git("checkout", "-q", "--detach", base)
            (directory / "tools/pr_readiness/catalog.json").write_text("{}")
            git("commit", "-qam", "invalid catalog")
            rejected = run()
            self.assertNotEqual(rejected.returncode, 0)
            self.assertFalse(rejected.stdout)


if __name__ == "__main__":
    unittest.main()
