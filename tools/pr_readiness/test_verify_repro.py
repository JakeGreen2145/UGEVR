"""Unit tests for tools.pr_readiness.verify_repro."""

from __future__ import annotations

import json
import sys
import tempfile
import unittest
from pathlib import Path

from tools.pr_readiness import verify_repro


class VerifyReproTests(unittest.TestCase):
    def _make_sample_project(self, root: Path) -> tuple[Path, str]:
        src = root / "src"
        src.mkdir()
        (src / "build.py").write_text(
            "from pathlib import Path\n"
            "Path('out').mkdir(exist_ok=True)\n"
            "Path('out/artifact.bin').write_bytes(b'deterministic-payload-v1')\n",
            encoding="utf-8",
        )
        (src / "selftest.py").write_text(
            "import sys\n"
            "from pathlib import Path\n"
            "assert Path('out/artifact.bin').read_bytes() == b'deterministic-payload-v1'\n"
            "print('selftest-ok')\n"
            "sys.exit(0)\n",
            encoding="utf-8",
        )
        expected = verify_repro.sha256_bytes(b"deterministic-payload-v1")
        return src, expected

    def test_clean_rebuild_hash_match_reference_and_selftest_pass(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            src, expected = self._make_sample_project(root)
            ref = root / "ref"
            (ref / "out").mkdir(parents=True)
            (ref / "out/artifact.bin").write_bytes(b"deterministic-payload-v1")

            manifest = {
                "source_dir": str(src),
                "reference_dir": str(ref),
                "copy_files": ["build.py", "selftest.py"],
                "build_commands": [
                    {"name": "build", "argv": [sys.executable, "build.py"]},
                ],
                "expected_hashes": {
                    "out/artifact.bin": expected.lower(),
                },
                "self_tests": [
                    {"name": "check-artifact", "argv": [sys.executable, "selftest.py"]},
                ],
            }
            report = verify_repro.verify_manifest(manifest, manifest_dir=root)
            self.assertTrue(report["ok"], report)
            self.assertEqual(report["errors"], [])
            self.assertTrue(report["artifacts"]["out/artifact.bin"]["matches_expected"])
            self.assertTrue(report["artifacts"]["out/artifact.bin"]["matches_reference"])
            self.assertEqual(report["self_tests"][0]["exit_code"], 0)
            self.assertEqual(len(report["report_sha256"]), 64)
            # Source directory must remain untouched (no out/ created there)
            self.assertFalse((src / "out").exists())

    def test_hash_mismatch_skips_selftest_and_fails_closed(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            src, _ = self._make_sample_project(root)
            manifest = {
                "source_dir": str(src),
                "copy_files": ["build.py", "selftest.py"],
                "build_commands": [
                    {"name": "build", "argv": [sys.executable, "build.py"]},
                ],
                "expected_hashes": {
                    "out/artifact.bin": "0" * 64,
                },
                "self_tests": [
                    {"name": "check-artifact", "argv": [sys.executable, "selftest.py"]},
                ],
            }
            report = verify_repro.verify_manifest(manifest, manifest_dir=root)
            self.assertFalse(report["ok"])
            self.assertFalse(report["artifacts"]["out/artifact.bin"]["matches_expected"])
            self.assertEqual(report["self_tests"], [])

    def test_reference_mismatch_fails_closed(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            src, expected = self._make_sample_project(root)
            ref = root / "ref"
            (ref / "out").mkdir(parents=True)
            (ref / "out/artifact.bin").write_bytes(b"tampered-payload")

            manifest = {
                "source_dir": str(src),
                "reference_dir": str(ref),
                "copy_files": ["build.py"],
                "build_commands": [
                    {"name": "build", "argv": [sys.executable, "build.py"]},
                ],
                "expected_hashes": {"out/artifact.bin": expected},
                "self_tests": [],
            }
            report = verify_repro.verify_manifest(manifest, manifest_dir=root)
            self.assertFalse(report["ok"])
            self.assertFalse(report["artifacts"]["out/artifact.bin"]["matches_reference"])

    def test_nonzero_selftest_exit_fails_with_exact_code(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            src, expected = self._make_sample_project(root)
            manifest = {
                "source_dir": str(src),
                "copy_files": ["build.py"],
                "build_commands": [
                    {"name": "build", "argv": [sys.executable, "build.py"]},
                ],
                "expected_hashes": {"out/artifact.bin": expected},
                "self_tests": [
                    {"name": "fail-37", "argv": [sys.executable, "-c", "import sys; sys.exit(37)"]},
                ],
            }
            report = verify_repro.verify_manifest(manifest, manifest_dir=root)
            self.assertFalse(report["ok"])
            self.assertEqual(report["self_tests"][0]["exit_code"], 37)

    def test_path_traversal_rejected(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            src, expected = self._make_sample_project(root)
            manifest = {
                "source_dir": str(src),
                "copy_files": ["../secret.txt"],
                "build_commands": [],
                "expected_hashes": {"out/artifact.bin": expected},
            }
            with self.assertRaises(ValueError):
                verify_repro.verify_manifest(manifest, manifest_dir=root)

    def test_populated_work_dir_rejected(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            src, expected = self._make_sample_project(root)
            dirty_work = root / "work"
            (dirty_work / "out").mkdir(parents=True)
            (dirty_work / "out" / "artifact.bin").write_bytes(b"deterministic-payload-v1")
            manifest = {
                "source_dir": str(src),
                "copy_files": ["build.py"],
                "build_commands": [{"name": "noop", "argv": [sys.executable, "-c", "pass"]}],
                "expected_hashes": {"out/artifact.bin": expected},
            }
            with self.assertRaises(ValueError):
                verify_repro.verify_manifest(manifest, manifest_dir=root, work_dir=dirty_work)

    def test_cli_writes_report_and_returns_exit_code(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            src, expected = self._make_sample_project(root)
            manifest_path = root / "manifest.json"
            report_path = root / "report.json"
            manifest_path.write_text(
                json.dumps(
                    {
                        "source_dir": str(src),
                        "copy_files": ["build.py", "selftest.py"],
                        "build_commands": [{"name": "build", "argv": [sys.executable, "build.py"]}],
                        "expected_hashes": {"out/artifact.bin": expected},
                        "self_tests": [{"name": "test", "argv": [sys.executable, "selftest.py"]}],
                    }
                ),
                encoding="utf-8",
            )
            rc = verify_repro.main(["--manifest", str(manifest_path), "--write-report", str(report_path)])
            self.assertEqual(rc, 0)
            saved = json.loads(report_path.read_text(encoding="utf-8"))
            self.assertTrue(saved["ok"])


if __name__ == "__main__":
    unittest.main()
