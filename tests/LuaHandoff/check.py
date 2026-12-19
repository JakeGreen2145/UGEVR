"""Exercise the installed controller contract and shipping bridge in separate processes."""
from contextlib import contextmanager
from copy import copy
import hashlib
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import threading
import unittest

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
BIN = HERE / "bin/Release/net10.0"
sys.path.insert(0, str(ROOT / "tests"))
import test_profiles_cli as profiles

PROFILE = "f683aa26-63e1-42ee-bc27-d6c3b41bc61d"
BUILD = "a" * 64
HEIGHT = ROOT / "sdk/lua/height.lua"


class Handoff(unittest.TestCase):
    cli = profiles.Profiles.cli

    def setUp(self):
        profiles.Profiles.setUp(self)
        self.addCleanup(self.temp.cleanup)
        profiles.Profiles.shared_fixture(self)
        self.assertEqual(profiles.CONTROLLER.read_bytes(), (BIN / profiles.CONTROLLER.name).read_bytes())
        self.archive = self.root / "demo.zip"
        self.script = self.root / "height.lua"
        self.script.write_bytes(HEIGHT.read_bytes())
        self.digest = hashlib.sha256(self.script.read_bytes()).hexdigest()
        self.build = BUILD
        self.export()

    @property
    def args(self):
        return ["--archive", self.archive, "--build-sha256", self.build]

    def export(self):
        self.cli("export", *self.args, "--lua-component", self.script)

    def select(self, archive=None):
        args = ["--archive", archive or self.archive, "--build-sha256", self.build]
        review = self.cli("inspect-components", *args)
        selection = self.cli("select-component", *args, "--component", "lua",
                             "--expected-plan", review["lua_plan_sha256"])
        self.assertEqual(selection["execution_authorized"], "false")
        return selection["plan_sha256"]

    def issue(self, profile=PROFILE):
        args = [*self.args, "--profile-id", profile, "--host-id", self.host]
        plan = self.cli("inspect-lua-request", *args)
        self.assertEqual(plan["host_id"], self.host)
        self.assertEqual(plan["lua_path"], "components/script.lua")
        self.assertEqual(plan["lua_sha256"], hashlib.sha256(self.script.read_bytes()).hexdigest())
        self.assertEqual(plan["package_sha256"], hashlib.sha256(self.archive.read_bytes()).hexdigest())
        request = self.cli("issue-lua-request", *args, "--expected-plan", plan["plan_sha256"])
        self.assertRegex(request["request_id"], "^[0-9a-f]{64}$")
        return request["request_id"]

    def challenge(self):
        line = self.process.stdout.readline().strip()
        self.assertRegex(line, "^host [0-9a-f]{64}$")
        self.assertNotEqual(getattr(self, "host", None), line[5:])
        self.host = line[5:]

    def send(self, command, expected):
        print(command, file=self.process.stdin, flush=True)
        self.assertEqual(self.process.stdout.readline().strip(), expected)
        if expected == "retired" or command.split()[0] not in ("sample", "save", "hold", "resume", "quit"):
            self.challenge()

    @contextmanager
    def consumer(self, archive=None):
        archive = archive or self.archive
        key = hashlib.sha256(str(archive).encode()).hexdigest().upper()
        (self.root / "lua-settings" / key).mkdir(parents=True, exist_ok=True)
        with subprocess.Popen([BIN / "LuaHandoff.exe", self.root, archive],
                              cwd=BIN, text=True, stdin=subprocess.PIPE, stdout=subprocess.PIPE) as process:
            self.process = process
            timeout = threading.Timer(60, process.kill)
            timeout.start()
            try:
                self.challenge()
                yield
                self.send("quit", "closed")
                self.assertEqual(process.wait(timeout=5), 0)
            finally:
                timeout.cancel()
                if process.poll() is None:
                    process.kill()

    def test_explicit_start_and_reload(self):
        selection = self.select()
        with self.consumer():
            self.send("sample", "disabled")
            self.send("approve " + selection, "refused request")
            declined = self.issue()
            self.send("stop", "stopped")
            self.send("approve " + declined, "refused request")
            request = self.issue()
            self.send("sample", "disabled")
            self.script.unlink()  # No activation from the loose export input.
            self.send("approve " + request, "activated " + self.digest)
            self.send("sample", "sample 1 1 0")
            self.send("sample", "sample 1 2 0.25")
            self.script.write_bytes(HEIGHT.read_bytes())
            fresh = self.issue()
            self.send("reload " + fresh, "activated " + self.digest)
            self.send("sample", "sample 1 3 0")
            self.send("sample", "sample 1 4 0.25")
            self.send("reload " + fresh, "refused request")
            self.send("sample", "disabled")
            self.send("approve " + request, "refused request")
            self.send("approve " + self.issue(), "activated " + self.digest)
            self.send("stop", "stopped")
            self.send("sample", "disabled")

    def test_revocation_and_changed_zip(self):
        self.select()
        with self.consumer():
            revoked = self.issue()
            self.cli("revoke-component", "--archive", self.archive, "--component", "lua")
            self.select()  # Even the same bytes require a new review after revocation.
            self.send("approve " + revoked, "refused request")
            stale = self.issue()
            original = self.archive.read_bytes()
            self.archive.unlink()
            (self.shared / "config.txt").write_text("[Tracking]\nUnitsPerMeter=4\n")
            self.export()
            self.assertNotEqual(original, self.archive.read_bytes())
            self.send("approve " + stale, "refused request")
            self.send("sample", "disabled")
            self.select()
            self.send("approve " + self.issue(), "activated " + self.digest)
            revoked = self.issue()
            self.cli("revoke-component", "--archive", self.archive, "--component", "lua")
            self.send("reload " + revoked, "refused request")
            self.send("sample", "disabled")

    def activate(self, frame=1):
        self.select()
        self.send("approve " + self.issue(), "activated " + self.digest)
        self.send("sample", f"sample 1 {frame} 0")

    def revoke(self, archive=None, **kwargs):
        self.cli("revoke-component", "--archive", archive or self.archive, "--component", "lua", **kwargs)

    def test_delivery_order_and_revoked_settings(self):
        with self.consumer():
            self.activate()
            self.send("hold", "admitted")
            self.revoke(success=False)  # The admitted sample owns the selection lease.
            self.send("resume", "sample 1 2 0.25")
            self.send("save", "saved")
            settings, = (self.root / "lua-settings").glob("*/*.yaml")
            snapshot = settings.read_bytes()
            self.revoke()
            self.send("save", "retired")
            self.assertEqual(settings.read_bytes(), snapshot)
            self.send("sample", "disabled")
            self.select()
            self.send("sample", "disabled")
            self.send("approve " + self.issue(), "activated " + self.digest)
            self.send("sample", "sample 1 3 0")

    def test_selection_revision_and_reapproval(self):
        with self.consumer():
            self.activate()
            self.select()  # Idempotent review preserves the same revision.
            self.send("sample", "sample 1 2 0.25")
            original = self.archive.read_bytes()
            self.archive.unlink()
            (self.shared / "config.txt").write_text("[Tracking]\nUnitsPerMeter=4\n")
            self.export()
            self.select()
            self.archive.write_bytes(original)
            self.select()
            pending = self.issue()
            self.send("sample", "retired")  # A -> B -> A with identical Lua.
            self.send("approve " + pending, "refused request")
            self.send("approve " + self.issue(), "activated " + self.digest)
            self.revoke()
            self.select()
            self.send("sample", "retired")
            self.send("sample", "disabled")

    def test_stale_settings_on_reload(self):
        with self.consumer():
            self.activate()
            self.send("save", "saved")
            settings, = (self.root / "lua-settings").glob("*/*.yaml")
            saved = settings.read_bytes()
            settings.write_bytes(saved.replace(self.digest.upper().encode(), b"0" * 64))
            self.send("reload " + self.issue(), "refused activation")
            settings.write_bytes(saved)
            self.send("sample", "disabled")
            self.activate(frame=2)

    def test_failed_revalidation_is_terminal(self):
        for reason in ("missing", "invalid", "profile", "script"):
            with self.subTest(reason=reason), self.consumer():
                self.activate()
                original = self.archive.read_bytes()
                self.archive.unlink()
                if reason == "invalid":
                    self.archive.write_bytes(b"broken")
                elif reason == "profile":
                    profiles.Profiles.shared_fixture(self, profile_id="adbad52d-06c9-42e2-bcaf-2574d266078b")
                    self.export()
                    profiles.Profiles.shared_fixture(self)
                elif reason == "script":
                    self.script.write_bytes(HEIGHT.read_bytes() + b"\n-- changed\n")
                    self.export()
                    self.script.write_bytes(HEIGHT.read_bytes())
                self.send("sample", "retired")
                self.archive.write_bytes(original)
                self.send("sample", "disabled")

    def test_independent_hardlink_and_game(self):
        alias = self.root / "alias.zip"
        os.link(self.archive, alias)
        with self.consumer():
            self.activate()
            self.revoke(game="steam:123")
            self.send("sample", "sample 1 2 0.25")
            other = copy(self)
            other.archive = alias
            with other.consumer():
                other.activate()
                self.revoke()
                other.send("sample", "sample 1 2 0.25")
                self.send("sample", "retired")
                other.send("sample", "sample 1 3 0.5")
                self.activate(frame=3)
                other.send("hold", "admitted")
                self.send("sample", "retired")  # Contended store fails closed.
                other.send("resume", "sample 1 4 0.75")
                self.send("sample", "disabled")

    def test_process_path_and_replacement(self):
        self.select()
        with self.consumer():
            outstanding = self.issue()
        with self.consumer():
            self.send("approve " + outstanding, "refused request")
            replaced = self.issue()
            latest = self.issue()
            self.send("approve " + replaced, "refused request")
            self.send("approve " + latest, "refused request")
            self.send("approve " + self.issue(), "activated " + self.digest)
        copy = self.root / "other.zip"
        copy.write_bytes(self.archive.read_bytes())
        self.select(copy)
        with self.consumer(copy):
            self.send("approve " + self.issue(), "refused request")

    def test_independent_expected_identity(self):
        for profile, build in [("adbad52d-06c9-42e2-bcaf-2574d266078b", BUILD), (PROFILE, "b" * 64)]:
            with self.subTest(profile=profile, build=build):
                self.archive.unlink()
                profiles.Profiles.shared_fixture(self, profile_id=profile, build_sha256=build)
                self.build = build
                self.export()
                self.select()
                with self.consumer():
                    request = self.issue(profile)
                    self.send("approve " + request, "refused request")
                    self.send("sample", "disabled")

    def test_controller_approval_cannot_extend_host_allowlist(self):
        self.archive.unlink()
        self.script.write_bytes(HEIGHT.read_bytes() + b"\n-- different source\n")
        self.export()
        self.select()
        with self.consumer():
            request = self.issue()
            self.send("approve " + request, "refused script")
            self.send("sample", "disabled")
            self.send("approve " + request, "refused request")


if __name__ == "__main__":
    tempfile.tempdir = str(ROOT / "build")
    unittest.main()
