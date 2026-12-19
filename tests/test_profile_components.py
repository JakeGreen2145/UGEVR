"""Offline component disclosure and selection using the release controller."""
import hashlib
from pathlib import Path
import subprocess
import unittest
import warnings
import zipfile

import test_profiles_cli as profiles

FRONTEND = Path(__file__).resolve().parents[1] / "frontend/UGEVR.Frontend/bin/Release/net10.0/UGEVR.Frontend.dll"


class Components(unittest.TestCase):
    setUp = profiles.Profiles.setUp
    tearDown = profiles.Profiles.tearDown
    cli = profiles.Profiles.cli
    save = profiles.Profiles.save
    shared_fixture = profiles.Profiles.shared_fixture
    build = "a" * 64

    def fixture(self):
        self.shared_fixture()
        self.save("personal", 0, "Tracking.UnitsPerMeter", "4")
        self.script = self.root / "input.lua"
        self.script.write_bytes(b"\xef\xbb\xbf-- opaque review fixture\r\n")
        self.native = self.root / "native.dll"
        self.native.write_bytes(b"opaque native fixture")
        self.managed = self.root / "managed.dll"
        self.managed.write_bytes(b"opaque managed fixture")
        self.archive = self.root / "package.zip"
        self.args = ["--archive", self.archive, "--build-sha256", self.build]
        return self.export(self.archive)

    def export(self, path):
        return self.cli("export", "--archive", path, "--build-sha256", self.build,
                        "--native-component", self.native, "--managed-component", self.managed,
                        "--lua-component", self.script)

    def select(self, token, kind="lua", args=None, success=True):
        return self.cli("select-component", *(self.args if args is None else args), "--component", kind,
                        "--expected-plan", token, success=success)

    def revoke(self):
        return self.cli("revoke-component", "--archive", self.archive, "--component", "lua")

    def test_import_is_settings_only_and_does_not_select(self):
        exported = self.fixture()
        original = self.archive.read_bytes()
        self.assertEqual(exported["package_schema_version"], "2")
        self.assertEqual(exported["package_sha256"], hashlib.sha256(original).hexdigest())
        with zipfile.ZipFile(self.archive) as package:
            self.assertEqual(package.namelist(),
                             ["manifest.yaml", "config.txt", "components/native.dll",
                              "components/managed.dll", "components/script.lua"])
            self.assertEqual(package.read("components/script.lua"), self.script.read_bytes())
        self.shared.rename(self.root / "author")
        personal = self.personal.read_bytes()
        plan = self.cli("inspect-package", *self.args)
        self.assertEqual(plan["executable_components"], "native,managed,lua")
        self.assertEqual(plan["lua_sha256"], hashlib.sha256(self.script.read_bytes()).hexdigest())
        self.assertEqual(plan["publisher_trust"], "unverified")
        self.cli("import", *self.args, success=False)
        self.assertFalse(self.shared.exists())

        command = ["dotnet", str(FRONTEND), "import-profile", "--storage-root", str(self.root),
                   "--game-id", self.game, *map(str, self.args)]
        cancelled = subprocess.run(command, input="", capture_output=True, text=True, timeout=20)
        self.assertEqual(cancelled.returncode, 0, cancelled.stdout + cancelled.stderr)
        self.assertIn(plan["lua_sha256"], cancelled.stdout)
        self.assertIn("Publisher trust is unverified", cancelled.stdout)
        self.assertIn("Import cancelled.", cancelled.stdout)
        imported = subprocess.run(command, input=f"IMPORT {self.game}\n", capture_output=True, text=True, timeout=20)
        self.assertEqual(imported.returncode, 0, imported.stdout + imported.stderr)
        self.assertEqual(sorted(p.name for p in self.shared.iterdir()), ["config.txt", "profile.yaml"])
        self.assertEqual(self.personal.read_bytes(), personal)
        review = self.cli("inspect-components", *self.args)
        self.assertEqual(review["lua_selection"], "unselected")
        self.assertFalse((self.game_dir / "component-selections").exists())
        self.assertEqual(self.archive.read_bytes(), original)

    def test_selection_exact_version_independent_of_import_and_revocable(self):
        self.fixture()
        initial = self.cli("inspect-components", *self.args)
        token = initial["lua_plan_sha256"]
        self.select(token, kind="native", success=False)
        copy = self.root / "copy.zip"
        copy.write_bytes(self.archive.read_bytes())
        self.select(token, args=["--archive", copy, "--build-sha256", self.build], success=False)
        selected = self.select(token)
        self.assertEqual(selected["selection"], "selected")
        self.assertEqual(selected["execution_authorized"], "false")
        self.assertEqual(self.cli("inspect-components", *self.args)["native_selection"], "unselected")
        plan = self.cli("inspect-package", *self.args)

        # Alter only a different component. Settings and the selected Lua bytes
        # stay identical, but both reviewed plans are tied to the exact ZIP.
        self.managed.write_bytes(b"replacement bytes")
        replacement = self.root / "replacement.zip"
        self.export(replacement)
        replacement.replace(self.archive)
        review = self.cli("inspect-components", *self.args)
        self.assertEqual(review["lua_selection"], "stale")
        self.assertEqual(review["lua_sha256"], initial["lua_sha256"])
        self.select(token, success=False)
        self.cli("import", *self.args, "--expected-plan", plan["plan_sha256"], success=False)
        fresh = self.cli("inspect-package", *self.args)
        self.cli("import", *self.args, "--expected-plan", fresh["plan_sha256"])
        self.assertEqual(self.cli("inspect-components", *self.args)["lua_selection"], "stale")
        self.select(review["lua_plan_sha256"])
        self.assertEqual(self.cli("inspect-components", *self.args)["lua_selection"], "selected")
        self.archive.rename(replacement)
        self.assertEqual(self.revoke()["selection"], "unselected")
        replacement.rename(self.archive)
        self.assertEqual(self.cli("inspect-components", *self.args)["lua_selection"], "unselected")
        self.select(review["lua_plan_sha256"], success=False)
        refreshed = self.cli("inspect-components", *self.args)
        self.select(refreshed["lua_plan_sha256"])
        self.script.write_bytes(self.script.read_bytes().replace(b"\r\n", b"\n"))
        self.export(replacement)
        replacement.replace(self.archive)
        changed_script = self.cli("inspect-components", *self.args)
        self.assertNotEqual(changed_script["lua_sha256"], refreshed["lua_sha256"])
        self.assertEqual(changed_script["lua_selection"], "stale")
        self.revoke()

    def test_reject_component_tampering_and_unlisted_paths(self):
        self.fixture()
        before = (self.shared / "config.txt").read_bytes()
        original = self.archive.read_bytes()
        with zipfile.ZipFile(self.archive) as package:
            entries = [(name, package.read(name)) for name in package.namelist()]
        for name in ("../escape.dll", "components/nested/archive.zip", "components/script.lua"):
            with self.subTest(name=name), warnings.catch_warnings():
                warnings.simplefilter("ignore", UserWarning)
                with zipfile.ZipFile(self.archive, "w") as bad:
                    for entry, content in [*entries[:-1], (name, b"different bytes")]:
                        bad.writestr(entry, content)
                self.cli("inspect-components", *self.args, success=False)
                self.cli("import", *self.args, "--expected-plan", "a" * 64, success=False)
        with zipfile.ZipFile(self.archive, "w") as bad:
            for entry, content in [*entries[:-1], entries[-2]]:
                with warnings.catch_warnings():
                    warnings.simplefilter("ignore", UserWarning)
                    bad.writestr(entry, content)
        self.cli("inspect-components", *self.args, success=False)
        self.archive.write_bytes(original + b"hidden trailer")
        self.cli("inspect-components", *self.args, success=False)
        self.assertEqual((self.shared / "config.txt").read_bytes(), before)
        self.assertFalse((self.game_dir / "component-selections").exists())


if __name__ == "__main__":
    unittest.main()
