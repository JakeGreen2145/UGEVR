"""Desktop checks through the release controller, with disposable stores only."""
import hashlib
import io
import json
import os
import subprocess
import time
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

    def test_reviewed_same_game_alternate_selection_persists_and_is_build_bound(self):
        other_game = "steam:999"
        other = self.root / "games" / hashlib.sha256(other_game.encode()).hexdigest() / "shared"
        other.mkdir(parents=True)
        (other / "profile.yaml").write_text((self.shared / "profile.yaml").read_text().replace(self.game, other_game))
        (other / "config.txt").write_text("[Tracking]\nCameraSlot=3\n")
        def other_state():
            return self.cli("resolve", "--build-sha256", self.build, game=other_game)

        original_other = other_state()
        alternate_id = "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa"
        default = self.shared.rename(self.root / "original-shared")
        self.archive = self.root / "alternate.zip"
        self.shared_fixture(profile_id=alternate_id)
        self.config.write_text("[Tracking]\nCameraSlot=2\nUnitsPerMeter=6\n")
        self.package("export")
        self.shared.rename(self.root / "authored-alternate")
        default.rename(self.shared)
        original_config = self.config.read_bytes()
        original_personal = self.personal.read_bytes()
        original_global = (self.root / "global/config.txt").read_bytes()

        def resolve():
            return self.cli("resolve", "--build-sha256", self.build)

        def selection(action, profile_id, *extra, **kwargs):
            return self.cli(action, "--build-sha256", self.build, "--profile-id", profile_id, *extra, **kwargs)

        before = resolve()
        self.package("import", success=False)
        reviewed = self.package("inspect-alternate")
        self.assertEqual(reviewed["current_target"], "default")
        self.cli("store-alternate", "--archive", self.archive, "--build-sha256", self.build,
                 "--expected-plan", "0" * 64, success=False)
        self.cli("store-alternate", "--archive", self.archive, "--build-sha256", self.build,
                 "--expected-plan", reviewed["plan_sha256"])
        self.assertEqual(resolve(), before)
        self.package("inspect-alternate", success=False)
        for bad in ("../shared", "bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb"):
            selection("inspect-shared-selection", bad, success=False)

        old_default_review = selection("inspect-shared-selection", "default")
        change = selection("inspect-shared-selection", alternate_id)
        selection("select-shared", alternate_id, "--expected-plan", change["plan_sha256"])
        selected = resolve()
        self.assertEqual((selected["shared_profile"], selected["Tracking_CameraSlot"]), (alternate_id, "2"))
        self.assertNotEqual(selected["launch_profile_sha256"], before["launch_profile_sha256"])
        self.assertEqual(selected["Tracking_UnitsPerMeter_source"], "personal")
        self.assertEqual(selected["Rendering_RenderScale_source"], "global")
        self.assertEqual(other_state(), original_other)
        self.cli("resolve", "--build-sha256", "b" * 64, success=False)
        selection("select-shared", "default", "--expected-plan", old_default_review["plan_sha256"], success=False)
        self.assertEqual(resolve(), selected)
        back = selection("inspect-shared-selection", "default")
        selection("select-shared", "default", "--expected-plan", back["plan_sha256"])
        self.assertEqual(resolve(), before)
        selection("select-shared", alternate_id, "--expected-plan", change["plan_sha256"], success=False)
        self.assertEqual(other_state(), original_other)

        reviewed_again = selection("inspect-shared-selection", alternate_id)
        self.config.write_bytes(original_config + b"# changed since review\n")
        selection("select-shared", alternate_id, "--expected-plan", reviewed_again["plan_sha256"], success=False)
        self.config.write_bytes(original_config)
        selection("select-shared", alternate_id, "--expected-plan", reviewed_again["plan_sha256"])
        (self.game_dir / "shared-alternates" / (alternate_id + ".zip")).write_bytes(b"invalid ZIP")
        self.cli("resolve", "--build-sha256", self.build, success=False)
        recovery = selection("inspect-shared-selection", "default")
        selection("select-shared", "default", "--expected-plan", recovery["plan_sha256"])
        self.assertEqual(resolve(), before)
        self.assertEqual(self.config.read_bytes(), original_config)
        self.assertEqual(self.personal.read_bytes(), original_personal)
        self.assertEqual((self.root / "global/config.txt").read_bytes(), original_global)

    def repack(self, root="", *, folder=False, extra=(), config_name="config.txt"):
        result = io.BytesIO()
        with zipfile.ZipFile(io.BytesIO(self.original)) as source, zipfile.ZipFile(
            result, "w", compression=zipfile.ZIP_DEFLATED
        ) as target:
            if folder:
                target.mkdir(root.rstrip("/"))
            target.writestr(root + config_name, source.read("config.txt"))
            target.writestr(root + "manifest.yaml", source.read("manifest.yaml"))
            for name, data in extra:
                target.writestr(name, data)
        return result.getvalue()

    def test_conversion_preserves_reviewed_authoring_and_lua_without_activation(self):
        selector = self.root / "selector.yaml"
        selector.write_text("".join(f"{key}: {json.dumps(value)}\n" for key, value in dict(
            schema_version="1", game_id=self.game, build_sha256=self.build, revision="4",
            scene_name="Room", path_count="1", path_0="Visual", component_type="",
            selector_role="attachment").items()), encoding="utf-8")
        script = self.root / "selected.lua"
        script.write_bytes(b"return function() return 0 end\n")
        source = self.root / "uevr.txt"
        source.write_text("OpenXR_ResolutionScale=1.25\n")
        output = self.root / "converted.zip"
        args = ("--uevr-config", source, "--profile-id", self.receipt["shared_profile"],
                "--build-sha256", self.build, "--archive", output, "--authoring-selector", selector,
                "--lua-component", script)
        def convert(action, *extra, success=True):
            child = subprocess.run(["dotnet", str(profiles.CONTROLLER), "profile", action, "--game-id", self.game,
                                    *map(str, (*args, *extra))], capture_output=True, text=True, timeout=8)
            self.assertEqual(child.returncode, 0 if success else 2, child.stdout + child.stderr)
            return {key: json.loads(value) for key, value in (line.split(":", 1) for line in child.stdout.splitlines())}

        review = convert("inspect-uevr")
        self.assertEqual(review["execution_authorized"], "false")
        self.assertFalse(output.exists())
        approved = script.read_bytes()
        script.write_bytes(approved + b"-- changed\n")
        convert("convert-uevr", "--expected-plan", review["plan_sha256"], success=False)
        self.assertFalse(output.exists())
        script.write_bytes(approved)
        convert("convert-uevr", "--expected-plan", review["plan_sha256"])
        self.archive = output
        plan = self.package("inspect-package")
        self.assertEqual(plan["authoring_selector_sha256"], review["authoring_selector_sha256"])
        self.assertEqual(plan["lua_sha256"], hashlib.sha256(approved).hexdigest())
        installed = self.cli(
            "import", "--archive", output, "--build-sha256", self.build, "--expected-plan", plan["plan_sha256"])
        self.assertEqual(installed["execution_authorized"], "false")
        self.assertFalse((self.game_dir / "component-selections").exists())
        copy = self.root / "copied.zip"
        exported = self.cli("export", "--archive", copy, "--build-sha256", self.build, "--lua-component", script)
        self.assertEqual(exported["authoring_selector_sha256"], installed["authoring_selector_sha256"])
        self.assertEqual(copy.read_bytes(), output.read_bytes())
        self.cli("rollback", "--build-sha256", self.build, "--rollback-id", installed["rollback_id"])
        self.assertNotIn("authoring selector", self.config.read_text())

    def test_flat_and_rooted_repack_review_install_and_rollback(self):
        self.shared.rename(self.root / "author")
        flat = self.repack()
        self.archive.write_bytes(flat)
        plan = self.package("inspect-package")
        self.assertEqual((plan["archive_layout"], plan["change"]), ("flat", "install"))
        self.assertEqual(plan["package_sha256"], hashlib.sha256(flat).hexdigest())
        self.package(success=False)
        self.assertFalse(self.shared.exists())
        rooted = self.repack("Portable profile/", folder=True)
        self.archive.write_bytes(rooted)
        apply = ("--archive", self.archive, "--build-sha256", self.build, "--expected-plan")
        self.cli("import", *apply, plan["plan_sha256"], success=False)
        fresh = self.package("inspect-package")
        self.assertEqual(fresh["archive_layout"], "single-root")
        self.assertEqual(fresh["shared_profile"], self.receipt["shared_profile"])
        self.assertEqual(fresh["config_sha256"], self.receipt["config_sha256"])
        self.assertNotIn("rollback_id", self.cli("import", *apply, fresh["plan_sha256"]))
        previous = b"# local comment\r\n[Tracking]\r\nUnitsPerMeter=8\r\n"
        self.config.write_bytes(previous)
        personal = self.personal.read_bytes()
        self.archive.write_bytes(flat)
        update = self.package("inspect-package")
        receipt = self.cli("import", *apply, update["plan_sha256"])
        self.assertEqual(receipt["runtime_applied"], "false")
        self.assertEqual(receipt["executable_components"], "none")
        self.assertEqual(self.cli("resolve", "--build-sha256", self.build)["Tracking_UnitsPerMeter"], "4")
        self.rollback(receipt["rollback_id"])
        self.assertEqual(self.config.read_bytes(), previous)
        self.assertEqual(self.personal.read_bytes(), personal)

    def test_repack_refuses_ambiguous_roots_headers_and_file_types(self):
        symlink = zipfile.ZipInfo("root/config.txt")
        symlink.create_system = 3
        symlink.external_attr = 0o120777 << 16
        with zipfile.ZipFile(io.BytesIO(self.original)) as source:
            config = source.read("config.txt")
        special = io.BytesIO()
        with zipfile.ZipFile(io.BytesIO(self.original)) as source, zipfile.ZipFile(special, "w") as target:
            target.writestr("root/manifest.yaml", source.read("manifest.yaml"))
            target.writestr(symlink, config)
        valid = self.repack("root/")
        cases = [
            self.repack("root/sub/"), self.repack("../"), self.repack("CON/"),
            self.repack("root/", config_name="sub/config.txt"),
            self.repack("root/", extra=(("other/config.txt", config),)),
            self.repack("root/", extra=(("root/CONFIG.TXT", config),)),
            self.repack("root/", extra=(("root/nested.zip", self.original),)),
            self.repack("root/", extra=(("other/", b""),)),
            valid.replace(b"root/config.txt", b"fake/config.txt", 1),
            valid + b"trailer", special.getvalue(),
        ]
        prior = self.config.read_bytes()
        for index, candidate in enumerate(cases):
            with self.subTest(case=index):
                self.archive.write_bytes(candidate)
                self.package("inspect-package", success=False)
                self.package(success=False)
                self.assertEqual(self.config.read_bytes(), prior)
        self.assertFalse((self.game_dir / "shared.lock").exists())
        self.archive.write_bytes(valid)
        self.cli("inspect-package", "--archive", self.archive, "--build-sha256", "b" * 64, success=False)
        self.cli("inspect-package", "--archive", self.archive, "--build-sha256", self.build,
                 game="steam:999", success=False)
        self.assertEqual(self.config.read_bytes(), prior)

    def test_repack_refuses_bytes_hidden_after_an_entry_deflate_end(self):
        archive = bytearray(self.repack())

        def word(offset, size):
            return int.from_bytes(archive[offset:offset + size], "little")

        def update(offset, size, delta):
            archive[offset:offset + size] = (word(offset, size) + delta).to_bytes(size, "little")

        extra = b"hidden ZIP bytes"
        central = word(len(archive) - 6, 4)
        next_header = 30 + word(26, 2) + word(28, 2) + word(18, 4)
        next_central = central + 46 + word(central + 28, 2)
        update(18, 4, len(extra))
        update(central + 20, 4, len(extra))
        update(next_central + 42, 4, len(extra))
        update(len(archive) - 6, 4, len(extra))
        archive[next_header:next_header] = extra
        with zipfile.ZipFile(io.BytesIO(archive)) as permissive:
            self.assertEqual(permissive.testzip(), None)
        self.archive.write_bytes(archive)
        before = self.config.read_bytes()
        self.package("inspect-package", success=False)
        self.package(success=False)
        self.assertEqual(self.config.read_bytes(), before)
        self.assertFalse((self.game_dir / "shared.lock").exists())

    def test_review_binds_snapshot_and_incoming_settings(self):
        def apply(plan, success=False):
            return self.cli("import", "--archive", self.archive, "--build-sha256", self.build,
                            "--expected-plan", plan["plan_sha256"], success=success)

        self.config.write_text("[Tracking]\nCameraSlot=1\n")
        plan = self.package("inspect-package")
        self.assertEqual(plan["incoming_Tracking_CameraSlot"], "unset")
        self.assertEqual(plan["incoming_Tracking_UnitsPerMeter"], "3")
        self.config.write_bytes(self.config.read_bytes() + b"# comment")
        before = self.config.read_bytes()
        apply(plan)
        fresh = self.package("inspect-package")
        self.archive.unlink()
        self.package("export")
        apply(fresh)
        self.assertEqual(self.config.read_bytes(), before)
        self.assertFalse((self.game_dir / "rollback").exists())
        self.archive.write_bytes(self.original)
        self.assertIn("rollback_id", apply(fresh, True))
        self.assertEqual(self.package("inspect-package")["change"], "unchanged")

    def test_inspection_creates_nothing(self):
        self.game_dir.rename(self.root / "author")
        plan = self.package("inspect-package")
        self.assertEqual(plan["change"], "install")
        self.assertFalse(self.game_dir.exists())

    def test_reviewed_replacement_keeps_selected_conflicts_and_rolls_back(self):
        previous = (b"# UGEVR profile revision: 7\r\n# local comment\r\n[Tracking]\r\n"
                    b"CameraSlot=1\r\nUnitsPerMeter=2\r\n")
        self.config.write_bytes(previous)
        personal = self.personal.read_bytes()
        keep = ("--keep-shared", "Tracking.UnitsPerMeter,Tracking.CameraSlot")
        args = ("--archive", self.archive, "--build-sha256", self.build)
        self.cli("import", *args, *keep, success=False)
        plan = self.cli("inspect-package", *args, *keep)
        self.assertEqual(plan["change"], "replace")
        self.assertEqual(plan["keep_shared"], "Tracking.CameraSlot,Tracking.UnitsPerMeter")
        self.assertEqual(plan["incoming_Tracking_CameraSlot"], "unset")
        self.assertEqual(plan["result_Tracking_CameraSlot"], "1")
        self.assertEqual(plan["incoming_Tracking_UnitsPerMeter"], "3")
        self.assertEqual(plan["result_Tracking_UnitsPerMeter"], "2")
        self.assertEqual(plan["result_Tracking_RetainGamePitchAndRoll"], "true")
        self.assertEqual(self.config.read_bytes(), previous)

        expected = ("--expected-plan", plan["plan_sha256"])
        self.cli("import", *args, *expected, success=False)
        self.cli("import", *args, *expected, "--keep-shared", "Tracking.CameraSlot", success=False)
        self.config.write_bytes(previous + b"# changed after review\r\n")
        self.cli("import", *args, *expected, *keep, success=False)
        self.config.write_bytes(previous)
        self.assertFalse((self.game_dir / "rollback").exists())

        # Change only the archived value that is being kept locally. The
        # mixed result would be identical, but reviewing the source still matters.
        alternate = self.root / "alternate.zip"
        self.config.write_text("[Tracking]\nUnitsPerMeter=5\nRetainGamePitchAndRoll=true\n")
        self.cli("export", "--build-sha256", self.build, "--archive", alternate)
        self.config.write_bytes(previous)
        self.cli("import", "--archive", alternate, "--build-sha256", self.build, *keep, *expected, success=False)
        self.assertEqual(self.config.read_bytes(), previous)

        receipt = self.cli("import", *args, *keep, *expected)
        installed = (b"# UGEVR profile revision: 8\n[Tracking]\nCameraSlot=1\n"
                     b"RetainGamePitchAndRoll=true\nUnitsPerMeter=2\n")
        self.assertEqual(installed, self.config.read_bytes())
        self.assertEqual(receipt["config_sha256"], plan["config_sha256"])
        self.assertEqual(receipt["config_sha256"], hashlib.sha256(installed).hexdigest())
        self.assertEqual(self.personal.read_bytes(), personal)
        self.assertEqual(self.archive.read_bytes(), self.original)
        self.rollback(receipt["rollback_id"])
        self.assertEqual(self.config.read_bytes(), previous)

    def test_keep_all_conflicts_preserves_exact_bytes(self):
        previous = b"# keep this comment\r\n[Tracking]\r\nUnitsPerMeter=2\r\nRetainGamePitchAndRoll=true\r\n"
        self.config.write_bytes(previous)
        args = ("--archive", self.archive, "--build-sha256", self.build)
        for invalid in ("Tracking.CameraSlot", "Tracking.RetainGamePitchAndRoll", "Tracking.UnitsPerMeter,Tracking.UnitsPerMeter"):
            self.cli("inspect-package", *args, "--keep-shared", invalid, success=False)
        keep = ("--keep-shared", "Tracking.UnitsPerMeter")
        plan = self.cli("inspect-package", *args, *keep)
        self.assertEqual(plan["change"], "unchanged")
        receipt = self.cli("import", *args, *keep, "--expected-plan", plan["plan_sha256"])
        self.assertNotIn("rollback_id", receipt)
        self.assertEqual(self.config.read_bytes(), previous)
        self.shared.rename(self.root / "author")
        self.cli("inspect-package", *args, *keep, success=False)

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
            self.assertEqual("rollback_id" in receipt, not first)
            self.assertEqual(receipt["runtime_applied"], "false")
            self.assertEqual(receipt["executable_components"], "none")
            self.assertEqual(self.config.read_bytes(), config)
            self.assertEqual([p.read_bytes() for p in local], before)
            state = self.cli("resolve", "--build-sha256", self.build)
            self.assertEqual(state["Tracking_UnitsPerMeter"], "4")
            self.assertEqual(state["Tracking_CameraPreset1"], "1,2,3")
            self.assertEqual(state["Tracking_RetainGamePitchAndRoll_source"], "shared")
            self.assertEqual(state["Rendering_RenderScale_source"], "global")

    def rollback(self, token, build=None, **kwargs):
        return self.cli("rollback", "--rollback-id", token, "--build-sha256", build or self.build, **kwargs)

    def test_rollback_restores_exact_shared_file_only(self):
        prior = (b"\xef\xbb\xbf# UGEVR profile revision: 7\r\n# local note\r\n"
                 b"[Tracking]\r\nUnitsPerMeter=2\r\nRetainGamePitchAndRoll=false\r\n")
        self.config.write_bytes(prior)
        calibration = self.game_dir / "calibration.yaml"
        calibration.write_bytes(b"private calibration")
        local = [self.personal, self.root / "global/config.txt", calibration,
                 self.shared / "activation.yaml", self.shared / "profile.yaml"]
        before = [p.read_bytes() for p in local]
        token = self.package()["rollback_id"]
        self.assertNotIn("rollback_id", self.package())
        self.assertEqual(self.cli("resolve")["Tracking_RetainGamePitchAndRoll"], "true")
        self.archive.unlink()
        receipt = self.rollback(token)
        self.assertEqual(receipt["runtime_applied"], "false")
        self.assertEqual(receipt["config_sha256"], hashlib.sha256(prior).hexdigest())
        self.assertEqual(self.config.read_bytes(), prior)
        self.assertEqual([p.read_bytes() for p in local], before)
        state = self.cli("resolve", "--build-sha256", self.build)
        self.assertEqual(state["Tracking_RetainGamePitchAndRoll"], "false")
        self.assertEqual(state["Tracking_UnitsPerMeter"], "4")
        self.assertEqual(state["Tracking_CameraPreset1"], "1,2,3")
        self.rollback(token, success=False)
        self.assertEqual(self.config.read_bytes(), prior)
        self.package("export")
        self.assertNotIn(b"local note", self.archive.read_bytes())
        self.assertNotIn(token.encode(), self.archive.read_bytes())

    def test_intervening_import_requires_its_own_rollback_first(self):
        prior = self.config.read_bytes()
        self.config.write_bytes(b"[Tracking]\nUnitsPerMeter=8\n")
        second = self.root / "second.zip"
        self.cli("export", "--archive", second, "--build-sha256", self.build)
        self.config.write_bytes(prior)
        first_id = self.package()["rollback_id"]
        first_bytes = self.config.read_bytes()
        second_id = self.cli("import", "--archive", second, "--build-sha256", self.build)["rollback_id"]
        second_bytes = self.config.read_bytes()
        self.rollback(first_id, success=False)
        self.assertEqual(self.config.read_bytes(), second_bytes)
        self.rollback(second_id)
        self.assertEqual(self.config.read_bytes(), first_bytes)
        self.rollback(first_id)
        self.assertEqual(self.config.read_bytes(), prior)

    def test_refuse_changed_install_identity_and_invalid_backups(self):
        prior = self.config.read_bytes()
        token = self.package()["rollback_id"]
        backup = self.game_dir / "rollback" / (token + ".txt")
        installed = self.config.read_bytes()
        self.assertEqual(backup.read_bytes(), prior)
        self.rollback("../shared/config", success=False)
        self.rollback(token, build="b" * 64, success=False)
        self.rollback(token, game="steam:1", success=False)
        self.cli("rollback", "--rollback-id", token, success=False)
        self.cli("rollback", "--build-sha256", self.build, success=False)
        self.assertEqual(self.config.read_bytes(), installed)
        metadata = self.shared / "profile.yaml"
        original = metadata.read_bytes()
        for changed in (original.replace(b"bc27-d6c3b41bc61d", b"bc27-d6c3b41bc61e"),
                        original.replace(self.game.encode(), b"steam:1"),
                        original.replace(self.build.encode(), b"b" * 64)):
            metadata.write_bytes(changed)
            self.rollback(token, build="b" * 64 if b"b" * 64 in changed else self.build, success=False)
            self.assertEqual(self.config.read_bytes(), installed)
        metadata.write_bytes(original)
        for change in (installed + b"# later edit\n", b"[Tracking]\nUnitsPerMeter=8\n"):
            self.config.write_bytes(change)
            self.rollback(token, success=False)
            self.assertEqual(self.config.read_bytes(), change)
        self.config.write_bytes(installed)
        backup.unlink()
        self.rollback(token, success=False)
        for damaged in (b"\xff", b"[Tracking]\nUnknown=1", b"#" * 65537, prior + b"# changed"):
            backup.write_bytes(damaged)
            self.rollback(token, success=False)
            self.assertEqual(self.config.read_bytes(), installed)
        self.config.write_bytes(prior)
        self.package(success=False)
        self.assertEqual(self.config.read_bytes(), prior)
        self.config.unlink()
        self.package(success=False)
        self.assertFalse(self.config.exists())

    @unittest.skipUnless(os.name == "nt", "Windows file sharing")
    def test_kill_staged_import_then_retry_and_rollback(self):
        # Deny delete sharing so the real controller must retry the final rename.
        self.config.write_bytes(b"[Tracking]\nRetainGamePitchAndRoll=false\n")
        with self.config.open("rb") as reader:
            prior = reader.read()
            cmd = ["dotnet", str(profiles.CONTROLLER), "profile", "import", "--storage-root",
                   str(self.root), "--game-id", self.game, "--archive", str(self.archive),
                   "--build-sha256", self.build]
            with subprocess.Popen(cmd, stdout=subprocess.PIPE, stderr=subprocess.PIPE) as child:
                try:
                    deadline = time.monotonic() + 8
                    while not list(self.shared.glob("config.txt.*.tmp")):
                        self.assertIsNone(child.poll())
                        self.assertLess(time.monotonic(), deadline)
                        time.sleep(.002)
                finally:
                    child.kill()
                    child.communicate(timeout=5)
                self.assertNotEqual(child.returncode, 0)
        self.assertEqual(self.config.read_bytes(), prior)
        self.assertEqual(self.cli("resolve")["Tracking_RetainGamePitchAndRoll"], "false")
        token = self.package()["rollback_id"]
        self.assertEqual(self.cli("resolve")["Tracking_RetainGamePitchAndRoll"], "true")
        with self.config.open("rb") as reader:
            installed = reader.read()
            self.rollback(token, success=False)
            self.assertEqual(self.config.read_bytes(), installed)
        self.rollback(token)
        self.assertEqual(self.config.read_bytes(), prior)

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


    def test_disguised_executable_entries_refuse_before_profile_or_selection_changes(self):
        inert = b"opaque inert fixture bytes"
        source = self.root / "declared.lua"
        source.write_bytes(inert)
        self.archive.unlink()
        args = ("--archive", self.archive, "--build-sha256", self.build)
        self.cli("export", *args, "--lua-component", source)
        canonical = self.archive.read_bytes()
        package = self.package("inspect-package")
        self.assertEqual(package["executable_components"], "lua")
        self.assertEqual(package["lua_sha256"], hashlib.sha256(inert).hexdigest())
        self.assertEqual(package["publisher_trust"], "unverified")
        self.assertEqual(package["execution_authorized"], "false")
        components = self.cli("inspect-components", *args)
        self.cli("select-component", *args, "--component", "lua", "--expected-plan", components["lua_plan_sha256"])
        self.assertEqual(self.cli("inspect-components", *args)["lua_selection"], "selected")

        def files():
            return {path.relative_to(self.game_dir): path.read_bytes()
                    for path in self.game_dir.rglob("*") if path.is_file()}

        before = files()
        self.assertTrue(any(path.parts[0] == "component-selections" for path in before))

        def add_to_component_zip(name):
            result = io.BytesIO()
            with zipfile.ZipFile(io.BytesIO(canonical)) as original, zipfile.ZipFile(result, "w") as changed:
                for entry in original.infolist():
                    changed.writestr(entry, original.read(entry))
                changed.writestr(name, inert)
            return result.getvalue()

        def replace_name(archive, old, new):
            self.assertEqual(len(old), len(new))
            self.assertEqual(archive.count(old), 2)
            return archive.replace(old, new)

        # Change both headers of a canonical entry without changing field widths.
        declared = b"components/script.lua"
        disguised = b"components/script.lu "
        candidates = {
            "canonical renamed entry": replace_name(canonical, declared, disguised),
            "component nested native": add_to_component_zip("components/plugins/native.dll"),
            "component nested script": add_to_component_zip("components/script.lua/payload.lua"),
            "component case alias": add_to_component_zip("components/SCRIPT.LUA"),
            # zipfile normalizes the host separator, so inject literal bytes afterward.
            "component backslash alias": replace_name(add_to_component_zip("components!script.lua"),
                                                      b"components!script.lua", b"components\\script.lua"),
            "component alternate stream": add_to_component_zip("components/script.lua:payload.dll"),
            "flat nested script": self.repack(extra=(("components/script.lua", inert),)),
            "flat executable masquerading as config": self.repack(extra=(("config.txt:payload.dll", inert),)),
            "rooted nested native": self.repack("root/", extra=(("root/plugins/native.dll", inert),)),
            "rooted executable masquerading as config": self.repack("root/", extra=(("root/config.txt .lua", inert),)),
            "rooted backslash traversal": replace_name(self.repack("root/", extra=(("root!..!script.lua", inert),)),
                                                       b"root!..!script.lua", b"root\\..\\script.lua"),
        }
        for name, candidate in candidates.items():
            with self.subTest(name=name):
                self.archive.write_bytes(candidate)
                self.package("inspect-package", success=False)
                self.cli("inspect-components", *args, success=False)
                self.cli("import", *args, "--expected-plan", package["plan_sha256"], success=False)
                self.cli("select-component", *args, "--component", "lua",
                         "--expected-plan", components["lua_plan_sha256"], success=False)
                self.assertEqual(files(), before)
                self.assertEqual(self.archive.read_bytes(), candidate)

        self.archive.write_bytes(canonical)
        self.assertEqual(self.cli("inspect-components", *args)["lua_selection"], "selected")


class AdaptationRoundTrip(unittest.TestCase):
    def test_all_supported_shared_settings_and_declared_components(self):
        author = profiles.Profiles()
        author.setUp()
        self.addCleanup(author.tearDown)
        author.shared_fixture()
        build = "a" * 64
        settings = {
            "Rendering": {
                "Runtime": "openvr",
                "PerformancePreset": "balanced",
                "DynamicResolution": "true",
                "DynamicResolutionUpscaler": "cas",
                "DynamicResolutionMinScale": "0.75",
                "DynamicResolutionSharpness": "0.6",
                "VrQualityPreset": "quality",
                "OpenXrSpaceWarp": "false",
                "BuiltInShadowReuse": "true",
                "HiddenAreaMesh": "false",
                "RenderScale": "0.75",
                "OverlayPlaneDistanceMeters": "2",
                "OverlayPanelWidthMeters": "1.8",
                "OverlayFollow": "head",
                "EyeNearClipLimitMeters": "0.05",
                "Spectator": "right-flipped",
                "SuppressRedundantDesktopRender": "false",
                "PoseCompletionWaitMs": "8",
                "PortalMode": "true",
                "PortalWidthMeters": "2.4",
                "PortalHeightMeters": "1.35",
                "PortalDistanceMeters": "3",
                "PortalLockMode": "recenter-on-command",
            },
            "FoveatedRendering": {
                "Mode": "conservative",
                "EyeTracked": "false",
                "PassScope": "safe",
            },
            "Tracking": {
                "BaseXHalfLifeMs": "15",
                "BaseYHalfLifeMs": "25",
                "BaseZHalfLifeMs": "35",
                "BaseYawHalfLifeMs": "45",
                "CameraPreset1": "1,2,3",
                "CameraPreset2": "-4,5,6",
                "CameraPreset3": "7,8,-9",
                "CameraSlot": "2",
                "UnitsPerMeter": "1.25",
                "RetainGamePitchAndRoll": "true",
            },
            "Motion": {
                "Aim": "right",
                "AimTarget": "WeaponRoot/Rifle",
                "AutoHeldAttachment": "false",
                "VisibleSurfaceSnapping": "true",
                "HandBumpInteraction": "true",
                "HandBumpHaptics": "false",
                "HandBumpAction": "grip",
                "Movement": "left",
                "MoveSpeed": "3.5",
                "Turn": "snap",
                "SnapDegrees": "45",
                "SmoothDegreesPerSecond": "150",
                "Haptics": "true",
                "Roomscale": "true",
                "BlockingLayers": "3",
            },
        }
        expected = {f"{section}_{key}": value for section, rows in settings.items() for key, value in rows.items()}
        metadata = author.cli("resolve", "--build-sha256", build)
        self.assertEqual(set(expected), {field.removesuffix("_type") for field in metadata if field.endswith("_type")})
        text = "# UGEVR profile revision: 7\n# private-comment-marker\n"
        for section, rows in settings.items():
            text += f"[{section}]\n" + "".join(f"{key}={value}\n" for key, value in rows.items())
        (author.shared / "config.txt").write_text(text, encoding="utf-8")
        author.save("personal", 0, "Tracking.UnitsPerMeter", "17.5")
        author.save("global", 0, "Rendering.RenderScale", "1.75")

        private = {
            "calibration.yaml": b"private-calibration-marker",
            "activation.yaml": b"private-activation-marker",
            "display-preferences.yaml": b"private-ui-marker",
            "bindings.yaml": b"private-controls-marker",
            "attachment.yaml": b"private-attachment-marker",
            "session.txt": b"[Tracking]\nUnitsPerMeter=19.5\n",
            "unselected.lua": b"-- private-unselected-script-marker",
            "cache.bin": b"private-cache-marker",
        }
        for name, data in private.items():
            (author.shared / name).write_bytes(data)

        sources = {
            "native": ("components/native.dll", b"opaque native fixture"),
            "managed": ("components/managed.dll", b"opaque managed fixture"),
            "lua": ("components/script.lua", b"\xef\xbb\xbf-- selected Lua fixture\r\n"),
        }
        flags = []
        for kind, (entry, data) in sources.items():
            source = author.root / entry.rsplit("/", 1)[1]
            source.write_bytes(data)
            flags.extend((f"--{kind}-component", source))

        v1 = author.root / "settings.zip"
        for version, declared in (("1", []), ("2", flags)):
            with self.subTest(version=version):
                archive = v1 if version == "1" else author.root / "declared.zip"
                args = ("--archive", archive, "--build-sha256", build)
                exported = author.cli("export", *args, *declared)
                self.assertEqual(exported["package_schema_version"], version)
                omitted = set(exported["omitted"].split(","))
                self.assertTrue({"global", "personal", "session", "local calibration", "comments", "paths",
                                 "secrets", "evidence", "activation", "caches", "all other files"} <= omitted)
                self.assertIn("unselected code" if declared else "code", omitted)
                original = archive.read_bytes()
                with zipfile.ZipFile(archive) as bundle:
                    components = [entry for entry, _ in sources.values()] if declared else []
                    self.assertEqual(bundle.namelist(), ["manifest.yaml", "config.txt", *components])
                    config = bundle.read("config.txt")
                    self.assertTrue(config.startswith(b"# UGEVR profile revision: 7\n"))
                    for marker in (*private.values(), b"private-comment-marker", b"17.5", b"1.75"):
                        self.assertNotIn(marker, config)
                    if declared:
                        for entry, data in sources.values():
                            self.assertEqual(bundle.read(entry), data)

                receiver = profiles.Profiles()
                receiver.setUp()
                self.addCleanup(receiver.tearDown)
                plan = receiver.cli("inspect-package", *args)
                self.assertEqual(plan["change"], "install")
                self.assertEqual(plan["shared_profile"], exported["shared_profile"])
                self.assertFalse(receiver.game_dir.exists())
                if declared:
                    self.assertEqual(plan["publisher_trust"], "unverified")
                    self.assertEqual(plan["execution_authorized"], "false")
                    for kind, (_, data) in sources.items():
                        self.assertEqual(plan[f"{kind}_sha256"], hashlib.sha256(data).hexdigest())
                installed = receiver.cli("import", *args, "--expected-plan", plan["plan_sha256"])
                self.assertEqual(installed["runtime_applied"], "false")
                self.assertEqual(installed["config_sha256"], hashlib.sha256(config).hexdigest())
                self.assertEqual(sorted(path.name for path in receiver.shared.iterdir()), ["config.txt", "profile.yaml"])
                self.assertFalse((receiver.game_dir / "component-selections").exists())
                resolved = receiver.cli("resolve", "--build-sha256", build)
                for field, value in expected.items():
                    self.assertEqual((resolved[field], resolved[field + "_source"]), (value, "shared"))
                copy = receiver.root / "settings.zip"
                receiver.cli("export", "--archive", copy, "--build-sha256", build)
                self.assertEqual(copy.read_bytes(), v1.read_bytes())
                self.assertEqual(archive.read_bytes(), original)


if __name__ == "__main__":
    unittest.main(verbosity=2)
