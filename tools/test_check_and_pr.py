"""Unit tests for tools/check_and_pr.py."""

from __future__ import annotations

import io
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

from tools import check_and_pr as cap


class CheckAndPrTests(unittest.TestCase):
    def setUp(self):
        self._tmp = tempfile.TemporaryDirectory()
        self.repo = Path(self._tmp.name)
        (self.repo / "tools").mkdir()
        (self.repo / "docs").mkdir()
        (self.repo / "controller" / "Demo").mkdir(parents=True)

    def tearDown(self):
        self._tmp.cleanup()

    def test_plan_checks_selects_relevant_checks_by_path(self):
        (self.repo / "tools" / "foo.py").write_text("x = 1\n", encoding="utf-8")
        (self.repo / "tools" / "test_foo.py").write_text("import unittest\n", encoding="utf-8")
        (self.repo / "docs" / "guide.md").write_text("# Guide\n", encoding="utf-8")
        (self.repo / "tools" / "cfg.json").write_text("{}\n", encoding="utf-8")
        (self.repo / "controller" / "Demo" / "Demo.csproj").write_text("<Project />\n", encoding="utf-8")
        (self.repo / "controller" / "Demo" / "App.cs").write_text("class App {}\n", encoding="utf-8")

        plans = cap.plan_checks(
            [
                "tools/foo.py",
                "docs/guide.md",
                "tools/cfg.json",
                "controller/Demo/App.cs",
            ],
            self.repo,
            has_dotnet=True,
            use_pytest=False,
        )
        names = [p.name for p in plans]
        self.assertEqual(
            names,
            ["python-syntax", "json-syntax", "markdown-links", "python-tests", "dotnet-build:Demo"],
        )
        dotnet_plan = plans[-1]
        self.assertIn("-nr:false", dotnet_plan.argv)
        self.assertIn("-p:UseSharedCompilation=false", dotnet_plan.argv)
        py_test_plan = plans[3]
        self.assertEqual(py_test_plan.targets, ("tools/test_foo.py",))

    def test_syntax_json_and_markdown_checks_pass_and_fail(self):
        good_py = self.repo / "tools" / "good.py"
        bad_py = self.repo / "tools" / "bad.py"
        good_py.write_text("def ok():\n    return 42\n", encoding="utf-8")
        bad_py.write_text("def broken(:\n", encoding="utf-8")

        good_json = self.repo / "tools" / "good.json"
        bad_json = self.repo / "tools" / "bad.json"
        good_json.write_text('{"a": 1}\n', encoding="utf-8")
        bad_json.write_text("{not valid json}\n", encoding="utf-8")

        (self.repo / "docs" / "target.md").write_text("# Target\n", encoding="utf-8")
        good_md = self.repo / "docs" / "good.md"
        bad_md = self.repo / "docs" / "bad.md"
        good_md.write_text("See [target](target.md) and [web](https://example.com).\n", encoding="utf-8")
        bad_md.write_text("Broken [missing](nope.md).\n", encoding="utf-8")

        self.assertTrue(cap.run_plan(cap.CheckPlan("py", "py_compile", targets=("tools/good.py",)), self.repo).ok)
        self.assertFalse(cap.run_plan(cap.CheckPlan("py", "py_compile", targets=("tools/bad.py",)), self.repo).ok)

        self.assertTrue(cap.run_plan(cap.CheckPlan("js", "json", targets=("tools/good.json",)), self.repo).ok)
        self.assertFalse(cap.run_plan(cap.CheckPlan("js", "json", targets=("tools/bad.json",)), self.repo).ok)

        self.assertTrue(cap.run_plan(cap.CheckPlan("md", "md_links", targets=("docs/good.md",)), self.repo).ok)
        bad_md_res = cap.run_plan(cap.CheckPlan("md", "md_links", targets=("docs/bad.md",)), self.repo)
        self.assertFalse(bad_md_res.ok)
        self.assertIn("nope.md", bad_md_res.summary)

    def test_published_links_use_portable_case_sensitive_paths(self):
        guide = self.repo / "docs" / "guide.md"
        (self.repo / "An Example.md").touch()
        plan = cap.CheckPlan("links", "md_links", targets=("docs/guide.md",))
        guide.write_text("[valid](../An%20Example.md#heading)", encoding="utf-8")
        self.assertTrue(cap.run_plan(plan, self.repo).ok)
        for path in ("../an%20example.md", "file:///C:/private.txt", "../../outside", "C:/local"):
            with self.subTest(path=path):
                guide.write_text(f"[broken]({path})", encoding="utf-8")
                self.assertFalse(cap.run_plan(plan, self.repo).ok)

    def test_distribution_notice_carries_project_license(self):
        root = Path(__file__).resolve().parents[1]
        license_text = (root / "LICENSE").read_text(encoding="utf-8").strip()
        notices = (root / "THIRD_PARTY_NOTICES.md").read_text(encoding="utf-8")
        self.assertTrue(license_text)
        self.assertIn(license_text, notices)

    def test_format_markdown_and_main_open_pr_comment_flow(self):
        good_py = self.repo / "tools" / "ok.py"
        good_py.write_text("VALUE = 1\n", encoding="utf-8")

        stdout = io.StringIO()
        with (
            patch.object(cap, "_repo_root", return_value=self.repo),
            patch.object(cap, "_current_branch", return_value="feat/lean"),
            patch.object(cap, "_head_sha", return_value="a" * 40),
            patch.object(cap, "_ensure_pr", return_value="https://github.com/JakeGreen2145/UGEVR/pull/999") as ensure_pr,
            patch.object(cap, "_comment_pr") as comment_pr,
            patch.object(sys, "stdout", stdout),
        ):
            rc = cap.main(["--files", "tools/ok.py", "--open-pr", "--comment-pr", "--json"])

        self.assertEqual(rc, 0)
        payload = json.loads(stdout.getvalue())
        self.assertTrue(payload["ok"])
        self.assertEqual(payload["pr_url"], "https://github.com/JakeGreen2145/UGEVR/pull/999")
        ensure_pr.assert_called_once()
        comment_pr.assert_called_once()
        self.assertIn("Offline Checks: **PASS**", comment_pr.call_args.args[2])

    def test_open_pr_not_called_when_checks_fail(self):
        (self.repo / "tools" / "bad.py").write_text("def oops(:\n", encoding="utf-8")
        stdout = io.StringIO()
        with (
            patch.object(cap, "_repo_root", return_value=self.repo),
            patch.object(cap, "_current_branch", return_value="feat/broken"),
            patch.object(cap, "_head_sha", return_value="b" * 40),
            patch.object(cap, "_ensure_pr") as ensure_pr,
            patch.object(sys, "stdout", stdout),
        ):
            rc = cap.main(["--files", "tools/bad.py", "--open-pr"])

        self.assertEqual(rc, 1)
        ensure_pr.assert_not_called()
        self.assertIn("Offline Checks: **FAIL**", stdout.getvalue())


if __name__ == "__main__":
    unittest.main()
