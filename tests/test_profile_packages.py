"""Desktop checks through the release controller, with disposable stores only."""
import hashlib
import io
import os
import unittest
import warnings
import zipfile

import test_profiles_cli as profiles


class Packages(unittest.TestCase):
    cli = profiles.Profiles.cli
    save = profiles.Profiles.save
    shared_fixture = profiles.Profiles.shared_fixture
    tearDown = profiles.Profiles.tearDown

    def setUp(self):
        profiles.Profiles.setUp(self)
        self.archive = self.root / "portable.zip"
        self.build = "a" * 64
        self.shared_fixture()
        self.config = self.shared / "config.txt"
        self.config.write_text("# private-note\n[Tracking]\nUnitsPerMeter=3\nRetainGamePitchAndRoll=true\n")
        (self.shared / "activation.yaml").write_text("private-note")
        self.save("personal", 0, "Tracking.UnitsPerMeter", "4")
        self.save("personal", 1, "Tracking.CameraPreset1", "1,2,3")
        self.save("global", 0, "Rendering.RenderScale", "auto")
        self.receipt = self.package("export")
        self.original = self.archive.read_bytes()

    def package(self, action="import", **kwargs):
        return self.cli(action, "--archive", self.archive, "--build-sha256", self.build, **kwargs)

    def test_export_and_first_install_then_update(self):
        self.assertIn("personal", self.receipt["omitted"])
        self.assertNotIn(b"private-note", self.original)
        with zipfile.ZipFile(self.archive) as z:
            self.assertEqual(z.namelist(), ["manifest.yaml", "config.txt"])
            config = z.read("config.txt")
            self.assertEqual(config, b"# UGEVR profile revision: 0\n[Tracking]\nRetainGamePitchAndRoll=true\nUnitsPerMeter=3\n")
            self.assertEqual(self.receipt["config_sha256"], hashlib.sha256(config).hexdigest())
        self.shared.rename(self.root / "author")
        local = [self.personal, self.root / "global/config.txt", self.game_dir / "calibration.yaml"]
        local[-1].write_bytes(b"private calibration")
        before = [p.read_bytes() for p in local]
        for first in (True, False):
            if not first:
                self.config.write_text("[Tracking]\nUnitsPerMeter=2\n")
            receipt = self.package()
            self.assertEqual(receipt["runtime_applied"], "false")
            self.assertEqual(receipt["executable_components"], "none")
            self.assertEqual(self.config.read_bytes(), config)
            self.assertEqual([p.read_bytes() for p in local], before)
            state = self.cli("resolve", "--build-sha256", self.build)
            self.assertEqual(state["Tracking_UnitsPerMeter"], "4")
            self.assertEqual(state["Tracking_CameraPreset1"], "1,2,3")
            self.assertEqual(state["Tracking_RetainGamePitchAndRoll_source"], "shared")
            self.assertEqual(state["Rendering_RenderScale_source"], "global")

    def test_wrong_destination_and_export_no_clobber(self):
        self.package("export", success=False)
        self.assertEqual(self.archive.read_bytes(), self.original)
        self.assertFalse(list(self.root.glob("*.tmp")))
        self.package(game="steam:1", success=False)
        self.assertEqual(list(self.game_dir.parent.iterdir()), [self.game_dir])
        self.cli("import", "--archive", self.archive, success=False)
        self.cli("import", "--archive", self.archive, "--build-sha256", "b" * 64, success=False)
        self.shared_fixture(profile_id="f683aa26-63e1-42ee-bc27-d6c3b41bc61e")
        before = self.config.read_bytes()
        self.package(success=False)
        self.assertEqual(before, self.config.read_bytes())

    def test_unpinned_shared_profile_refuses_both_operations(self):
        metadata = self.shared / "profile.yaml"
        metadata.write_text("".join(line for line in metadata.read_text().splitlines(True)
                                    if not line.startswith("build_sha256:")))
        before = self.config.read_bytes()
        self.package(success=False)
        self.assertEqual(before, self.config.read_bytes())
        self.archive.unlink()
        self.package("export", success=False)
        self.assertFalse(self.archive.exists())

    def test_invalid_archives_preserve_store(self):
        with zipfile.ZipFile(self.archive) as z:
            manifest, config = z.read("manifest.yaml"), z.read("config.txt")

        def bundle(meta=manifest, data=config, name="config.txt", extra=None):
            buf = io.BytesIO()
            with zipfile.ZipFile(buf, "w") as z:
                z.writestr("manifest.yaml", meta)
                with warnings.catch_warnings():
                    warnings.filterwarnings("ignore", message="Duplicate name:")
                    z.writestr(name, data)
                if extra:
                    z.writestr(extra, b"MZ")
            return buf.getvalue()

        cases = [b"bad", self.original[:-10], self.original + b"MZ", bytes(131073),
                 self.original.replace(b"config.txt", b"plugin.dll", 1),
                 bundle(extra="plugins/evil.dll"), bundle(extra="run.lua"),
                 bundle(manifest.replace(b'build_sha256: "' + self.build.encode() + b'"\n', b'')),
                 bundle(data=b"MZ\x00"), bundle(data=self.original),
                 bundle(data=b"X" * 65537), bundle(meta=b"x" * 4097),
                 bundle(data=config.replace(b"=3", b"=2")), bundle(data=b"[Tracking]\nUnknown=1"),
                 bundle(manifest + b"future: 1\n"), bundle(manifest.replace(b'"none"', b'"plugin"')),
                 bundle(manifest.replace(b'schema_version: "1"', b'schema_version: "2"', 1)),
                 bundle(manifest.replace(b'package_schema_version: "1"', b'package_schema_version: "2"'))]
        cases.extend(bundle(name=n) for n in ("manifest.yaml", "../escaped", "/config.txt", "a\\b.lua", "x.zip", "C:cfg", "CONFIG.TXT"))
        paths = [self.config, self.shared / "profile.yaml", self.personal]
        before = [p.read_bytes() for p in paths]
        for i, data in enumerate(cases):
            with self.subTest(case=i):
                self.archive.write_bytes(data)
                self.assertIn("error", self.package(success=False))
                self.assertEqual([p.read_bytes() for p in paths], before)
        self.assertFalse((self.game_dir / "shared.lock").exists())
        self.assertFalse(list(self.root.rglob("escaped")))

    @unittest.skipUnless(os.name == "nt", "Windows file sharing")
    def test_replacement_denied_then_retry(self):
        self.config.write_text("[Tracking]\nRetainGamePitchAndRoll=false\n")
        with self.config.open("rb") as reader:
            before = reader.read()
            self.package(success=False)
            self.assertEqual(self.config.read_bytes(), before)
            self.assertFalse(list(self.shared.glob("*.tmp")))
        self.assertEqual(self.cli("resolve")["Tracking_RetainGamePitchAndRoll"], "false")
        self.package()
        self.assertEqual(self.cli("resolve")["Tracking_RetainGamePitchAndRoll"], "true")


if __name__ == "__main__":
    unittest.main(verbosity=2)
