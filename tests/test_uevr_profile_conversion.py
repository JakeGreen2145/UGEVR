"""Offline counterpart conversion through the public release controller."""
import json
from pathlib import Path
import subprocess
from threading import Timer
import unittest
import zipfile

import test_profiles_cli as profiles

FRONTEND = Path(__file__).resolve().parents[1] / "frontend/UGEVR.Frontend/bin/Release/net10.0/UGEVR.Frontend.dll"


class Conversion(unittest.TestCase):
    setUp = profiles.Profiles.setUp
    tearDown = profiles.Profiles.tearDown
    cli = profiles.Profiles.cli
    save = profiles.Profiles.save
    build = "a" * 64
    profile_id = "f683aa26-63e1-42ee-bc27-d6c3b41bc61d"
    fixture = Path(__file__).parent / "fixtures/uevr/openxr-resolution-scale.txt"

    def conversion(self, source, archive=None, plan=None, identity=None, build=None, success=True, selected=None):
        # Conversion deliberately has no destination store argument.
        args = ["dotnet", str(profiles.CONTROLLER), "profile", "inspect-uevr" if plan is None else "convert-uevr",
                "--game-id", self.game, "--build-sha256", build or self.build,
                "--profile-id", identity or self.profile_id, "--uevr-config", str(source)]
        if archive is not None:
            args += ["--archive", str(archive)]
        if plan is not None:
            args += ["--expected-plan", plan]
        if selected is not None:
            args += ["--select-setting", selected]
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

    def test_selected_review_binds_destination_and_mode(self):
        source = self.root / "config.txt"
        source.write_bytes(self.fixture.read_bytes())
        archive = self.root / "reviewed.zip"
        selected = "OpenXR_ResolutionScale"
        plan = self.conversion(source, archive, selected=selected)["plan_sha256"]
        other = self.root / "other.zip"
        for path, setting in ((other, selected), (archive, None)):
            self.assertIn("plan changed", self.conversion(source, path, plan, selected=setting, success=False)["error"])
            self.assertFalse(path.exists())
        self.assertIn("Unsupported UEVR selection",
                      self.conversion(source, archive, selected="VR_WorldScale", success=False)["error"])

    def test_frontend_selection_cancellation_and_import(self):
        source = self.root / "config.txt"
        original = self.fixture.read_bytes() + b"VR_WorldScale=2.000000\nVR_UserPath=private-value=x\n"
        source.write_bytes(original)
        archive = self.root / "selected.zip"
        ui = ["dotnet", str(FRONTEND)]
        selection = ["--game-id", self.game, "--build-sha256", self.build, "--archive", str(archive)]
        convert = [*ui, "convert-uevr-profile", *selection, "--uevr-config", str(source), "--profile-id", self.profile_id]
        confirm = "CONVERT OpenXR_ResolutionScale\n"

        def call(command, reply="", expected=0):
            result = subprocess.run(command, input=reply, capture_output=True, text=True, timeout=20)
            self.assertEqual(result.returncode, expected, result.stdout + result.stderr)
            self.assertNotIn("private-value", result.stdout + result.stderr)
            return result.stdout + result.stderr

        view = call(convert, "CONVERT VR_WorldScale\n")
        self.assertIn("OpenXR_ResolutionScale -> Rendering.RenderScale = 1.25", view)
        self.assertIn("Unsupported settings", view)
        self.assertIn("VR_UserPath, VR_WorldScale", view)
        self.assertIn("Conversion cancelled", view)
        self.assertFalse(archive.exists())

        source.write_bytes(original + b"VR_UserPath=another-private-value\n")
        self.assertIn("Conflicting duplicate", call(convert, confirm, expected=2))
        self.assertFalse(archive.exists())
        source.write_bytes(original)
        with subprocess.Popen(convert, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                              text=True) as prompt:
            deadline = Timer(20, prompt.kill)
            deadline.start()
            try:
                for line in prompt.stdout:
                    if line.startswith("Type " + confirm.strip()):
                        break
                else:
                    self.fail("Missing conversion confirmation")
                source.write_bytes(original.replace(b"private-value", b"changed-private-value"))
                output, _ = prompt.communicate(confirm, timeout=10)
                self.assertEqual(prompt.returncode, 2, output)
                self.assertIn("plan changed", output)
                self.assertFalse(archive.exists())
            finally:
                deadline.cancel()
        source.write_bytes(original)
        self.assertIn("Settings ZIP created", call(convert, confirm))
        self.assertEqual(source.read_bytes(), original)
        self.assertFalse(self.game_dir.exists())
        with zipfile.ZipFile(archive) as package:
            self.assertEqual(package.read("config.txt"), b"# UGEVR profile revision: 0\n[Rendering]\nRenderScale=1.25\n")
        before = archive.read_bytes()
        call(convert, confirm, expected=2)
        self.assertEqual(archive.read_bytes(), before)

        import_profile = [*ui, "import-profile", *selection, "--storage-root", str(self.root)]
        self.assertIn("Import cancelled", call(import_profile))
        self.assertFalse(self.game_dir.exists())
        self.assertIn("Shared settings imported", call(import_profile, "IMPORT " + self.game + "\n"))
        state = self.cli("resolve", "--build-sha256", self.build)
        self.assertEqual(state["Rendering_RenderScale"], "1.25")


if __name__ == "__main__":
    unittest.main()
