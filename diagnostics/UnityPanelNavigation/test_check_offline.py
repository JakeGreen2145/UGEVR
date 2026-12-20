import json
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch

import check_offline


class OfflineChecks(unittest.TestCase):
    def test_new_fixture_source_must_be_in_a_compile_project(self):
        with tempfile.TemporaryDirectory() as directory:
            fixture = Path(directory).resolve()
            known = fixture / "Known.cs"
            known.touch()
            check_offline.check_fixture_sources(fixture, [known])

            added = fixture / "NewHost.cs"
            added.touch()
            with self.assertRaisesRegex(RuntimeError, "omitted from both compile projects: NewHost.cs"):
                check_offline.check_fixture_sources(fixture, [known])

            check_offline.check_fixture_sources(fixture, [known, added])

    def test_staged_imgui_ui_and_vr_modules_match_reference_compile(self):
        with tempfile.TemporaryDirectory() as directory:
            stage = Path(directory)
            packages = stage / "Project/Packages"
            packages.mkdir(parents=True)
            manifest = packages / "manifest.json"
            project = check_offline.ROOT / check_offline.RUNTIME_PROJECT
            expected = {"com.unity.modules.imgui": "1.0.0", "com.unity.modules.ui": "1.0.0", "com.unity.modules.vr": "1.0.0"}
            for dependencies in ({}, {"com.unity.modules.vr": "1.0.0"},
                                 {name: version for name, version in expected.items() if name != "com.unity.modules.imgui"},
                                 dict(expected, **{"com.unity.modules.vr": "2.0.0"}),
                                 dict(expected, **{"com.unity.xr.management": "4.0.0"})):
                with self.subTest(dependencies=dependencies):
                    manifest.write_text(json.dumps({"dependencies": dependencies}), encoding="utf-8")
                    with self.assertRaisesRegex(RuntimeError, "staged manifest"):
                        check_offline.check_unity_modules(stage, project)

            manifest.write_text(json.dumps({"dependencies": expected}), encoding="utf-8")
            check_offline.check_unity_modules(stage, project)
            missing_reference = stage / "missing_reference.csproj"
            missing_reference.write_text("<Project><ItemGroup /></Project>", encoding="utf-8")
            with self.assertRaisesRegex(RuntimeError, "Reference compile"):
                check_offline.check_unity_modules(stage, missing_reference)

    def test_staged_shader_requires_exact_inventory_and_bytes(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory).resolve()
            assets = root / "Assets"
            assets.mkdir()
            source = root / "ScreenCameraCoverage.shader"
            source.write_bytes(b"authored shader")
            staged = assets / source.name
            manifest = root / "source-hashes.json"
            digest = check_offline.file_hash(source)
            manifest.write_text(json.dumps([{
                "Source": str(source), "Staged": str(staged), "SHA256": digest,
            }]), encoding="utf-8")
            expected = {staged: (source, digest)}
            with self.assertRaisesRegex(RuntimeError, "inventory differs"):
                check_offline.check_staged_assets(assets, expected, manifest)
            staged.write_bytes(b"modified shader")
            with self.assertRaisesRegex(RuntimeError, "hash mismatch"):
                check_offline.check_staged_assets(assets, expected, manifest)
            staged.write_bytes(source.read_bytes())
            check_offline.check_staged_assets(assets, expected, manifest)
            (assets / "Unexpected.shader").touch()
            with self.assertRaisesRegex(RuntimeError, "inventory differs"):
                check_offline.check_staged_assets(assets, expected, manifest)

    def test_empty_replay_suite_is_rejected(self):
        with patch.object(check_offline.unittest.defaultTestLoader, "discover",
                          return_value=unittest.TestSuite()) as discover:
            with self.assertRaisesRegex(RuntimeError, "test_verify.py"):
                check_offline.check_suite("test_verify.py")
        discover.assert_called_once_with(str(check_offline.HERE), pattern="test_verify.py")

    def test_empty_zero_exit_build_is_rejected(self):
        empty_build = subprocess.CompletedProcess(["dotnet", "build"], 0, stdout="")
        with patch.object(check_offline.subprocess, "run", return_value=empty_build):
            with patch.object(Path, "glob", return_value=iter(())):
                with self.assertRaisesRegex(RuntimeError, "Missing fresh compiled output"):
                    check_offline.compile_references("dotnet", Path("empty-build"))
