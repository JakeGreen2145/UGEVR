"""Offline counterpart conversion through the public release controller."""
import json
from pathlib import Path
import subprocess
import unittest
import zipfile

import test_profiles_cli as profiles


class Conversion(unittest.TestCase):
    setUp = profiles.Profiles.setUp
    tearDown = profiles.Profiles.tearDown
    cli = profiles.Profiles.cli
    save = profiles.Profiles.save
    build = "a" * 64
    profile_id = "f683aa26-63e1-42ee-bc27-d6c3b41bc61d"
    fixture = Path(__file__).parent / "fixtures/uevr/openxr-resolution-scale.txt"

    def conversion(self, source, archive=None, plan=None, identity=None, build=None, success=True):
        # Conversion deliberately has no destination store argument.
        args = ["dotnet", str(profiles.CONTROLLER), "profile", "inspect-uevr" if archive is None else "convert-uevr",
                "--game-id", self.game, "--build-sha256", build or self.build,
                "--profile-id", identity or self.profile_id, "--uevr-config", str(source)]
        if archive is not None:
            args += ["--archive", str(archive), "--expected-plan", plan]
        result = subprocess.run(args, capture_output=True, text=True, timeout=8)
        self.assertEqual(result.stderr, "")
        self.assertEqual(result.returncode, 0 if success else 2, result.stdout)
        return {key: json.loads(value) for key, value in (line.split(":", 1) for line in result.stdout.splitlines())}

    def convert(self, source, archive):
        review = self.conversion(source)
        receipt = self.conversion(source, archive, review["plan_sha256"])
        self.assertEqual(review["config_sha256"], receipt["config_sha256"])
        return review

    def test_round_trip_and_rollback(self):
        archive, replacement = self.root / "first.zip", self.root / "next.zip"
        original = self.fixture.read_bytes()
        review = self.convert(self.fixture, archive)
        self.assertEqual(review["target_setting"], "Rendering.RenderScale")
        self.assertEqual(review["target_value"], "1.25")
        self.assertEqual(self.fixture.read_bytes(), original)
        self.assertFalse(self.game_dir.exists())
        with zipfile.ZipFile(archive) as package:
            self.assertEqual(package.namelist(), ["manifest.yaml", "config.txt"])
            self.assertEqual(package.read("config.txt"), b"# UGEVR profile revision: 0\n[Rendering]\nRenderScale=1.25\n")

        def install(path, expected_value, change):
            args = ("--archive", path, "--build-sha256", self.build)
            plan = self.cli("inspect-package", *args)
            self.assertEqual(plan["change"], change)
            self.assertEqual(plan["incoming_Rendering_RenderScale"], expected_value)
            return self.cli("import", *args, "--expected-plan", plan["plan_sha256"])

        self.cli("inspect-package", "--archive", archive, "--build-sha256", "b" * 64, success=False)
        install(archive, "1.25", "install")
        first = (self.shared / "config.txt").read_bytes()
        self.save("personal", 0, "Tracking.UnitsPerMeter", "4")
        personal = self.personal.read_bytes()
        excerpt = self.root / "config.txt"
        excerpt.write_bytes(b"OpenXR_ResolutionScale=1.500000\r\n")
        self.convert(excerpt, replacement)
        receipt = install(replacement, "1.5", "replace")
        state = self.cli("resolve", "--build-sha256", self.build)
        self.assertEqual(state["Rendering_RenderScale"], "1.5")
        self.assertEqual(state["Rendering_RenderScale_source"], "shared")
        self.cli("rollback", "--build-sha256", self.build, "--rollback-id", receipt["rollback_id"])
        self.assertEqual((self.shared / "config.txt").read_bytes(), first)
        self.assertEqual(self.personal.read_bytes(), personal)

    def test_refusals(self):
        source = self.root / "config.txt"
        archive = self.root / "out.zip"
        valid = self.fixture.read_bytes()
        source.write_bytes(valid)
        plan = self.conversion(source)["plan_sha256"]
        for contents, diagnostic in (
            (valid + b"VR_WorldScale=2.0\n", "Unsupported UEVR setting"),
            (valid + valid, "Conflicting duplicate"),
            (b"OpenXR_ResolutionScale=2.500000\n", "Unsupported OpenXR"),
            (b"OpenXR_ResolutionScale=auto\n", "Invalid OpenXR"),
            (b"OpenXR_ResolutionScale=1.25suffix\n", "Invalid OpenXR"),
            (b"[Rendering]\n" + valid, "Unsupported UEVR config syntax"),
            (b"PK\x03\x04" + valid, "Unsupported UEVR config syntax"),
            (b"\xff", "Unable to translate"),
            (b"x" * 65537, "exceeds 64 KiB"),
            (b"", "must contain"),
            (b"OpenXR_ResolutionScale=1.25\r\n", "plan changed"),
        ):
            with self.subTest(diagnostic=diagnostic):
                source.write_bytes(contents)
                error = self.conversion(source, archive, plan, success=False)["error"]
                self.assertIn(diagnostic, error)
                self.assertFalse(archive.exists())
        source.write_bytes(valid)
        self.assertIn("plan changed", self.conversion(source, archive, plan, build="b" * 64, success=False)["error"])
        self.assertIn("Invalid profile ID", self.conversion(source, identity="invalid", success=False)["error"])
        archive.write_bytes(b"existing")
        self.conversion(source, archive, plan, success=False)
        self.assertEqual(archive.read_bytes(), b"existing")


if __name__ == "__main__":
    unittest.main()
