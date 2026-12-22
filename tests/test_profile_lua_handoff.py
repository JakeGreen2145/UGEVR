"""Public package CLI plus a managed byte receiver. No runtime or Lua loading."""
import base64
import hashlib
import os
from pathlib import Path
import re
import subprocess
from threading import Timer
import unittest

import test_profile_components as packages
import test_profiles_cli as profiles

RECEIVER = Path(__file__).resolve().parent / "ProfileLuaHandoff/bin/Release/net10.0/ProfileLuaHandoff.dll"


class LuaHandoff(unittest.TestCase):
    setUp = profiles.Profiles.setUp
    tearDown = profiles.Profiles.tearDown
    cli = profiles.Profiles.cli
    save = profiles.Profiles.save
    shared_fixture = profiles.Profiles.shared_fixture
    fixture = packages.Components.fixture
    export = packages.Components.export
    select = packages.Components.select
    revoke = packages.Components.revoke
    build = "a" * 64
    profile = "f683aa26-63e1-42ee-bc27-d6c3b41bc61d"
    host = "b" * 64

    def inspect(self, host=None, archive=None, success=True):
        return self.cli("inspect-lua-request", "--archive", archive or self.archive,
                        "--build-sha256", self.build, "--profile-id", self.profile,
                        "--host-id", host or self.host, success=success)

    def issue(self, plan=None, success=True):
        plan = plan or self.inspect()["plan_sha256"]
        return self.cli("issue-lua-request", *self.args, "--profile-id", self.profile,
                        "--host-id", self.host, "--expected-plan", plan, success=success)

    def select_current(self):
        review = self.cli("inspect-components", *self.args)
        self.select(review["lua_plan_sha256"])

    def receiver(self, request, host=None, archive=None, build=None, profile=None, mode="normal"):
        return list(map(str, ["dotnet", RECEIVER, self.root, archive or self.archive, self.game,
                              build or self.build, profile or self.profile, host or self.host, request, mode]))

    def consume(self, request, success=True, **kwargs):
        result = subprocess.run(self.receiver(request, **kwargs), capture_output=True, text=True, timeout=15)
        self.assertEqual(result.returncode, 0 if success else 2, result.stdout + result.stderr)
        if not success and kwargs.get("mode") != "fail":
            self.assertNotIn("received ", result.stdout)
        return result.stdout

    def test_manual_issue_and_one_use_exact_bytes(self):
        self.fixture()
        self.assertIn("selection is absent", self.inspect(success=False)["error"])
        self.select_current()
        self.assertIn("absent", self.consume("c" * 64, success=False))
        plan = self.inspect()
        self.assertFalse((self.game_dir / "lua-requests").exists())
        self.assertIn("review changed", self.issue("c" * 64, success=False)["error"])
        first = self.issue(plan["plan_sha256"])["request_id"]
        second = self.issue(plan["plan_sha256"])["request_id"]
        self.assertNotEqual(first, second)
        self.consume(first, success=False)
        self.consume(second, host="d" * 64, success=False)
        raw = self.script.read_bytes()
        self.assertEqual(plan["lua_sha256"], hashlib.sha256(raw).hexdigest())
        self.assertEqual(self.consume(second).strip(),
                         "received " + plan["lua_sha256"] + " " + base64.b64encode(raw).decode())
        self.consume(second, success=False)
        failed = self.issue()["request_id"]
        self.assertIn("Synthetic callback refused", self.consume(failed, success=False, mode="fail"))
        self.consume(failed, success=False)

    def frontend_request(self):
        return list(map(str, ["dotnet", packages.FRONTEND, "request-lua-component",
                              "--storage-root", self.root, "--game-id", self.game, *self.args,
                              "--profile-id", self.profile, "--host-id", self.host]))

    def test_frontend_issues_only_after_exact_confirmation_and_receiver_spends_request(self):
        self.fixture()
        command = self.frontend_request()
        def request(reply):
            return subprocess.run(command, input=reply, capture_output=True, text=True, timeout=20)

        unselected = request("ISSUE LUA REQUEST\n")
        self.assertEqual(unselected.returncode, 2, unselected.stdout + unselected.stderr)
        self.assertIn("selection is absent", unselected.stdout + unselected.stderr)
        self.select_current()
        cancelled = request("")
        self.assertEqual(cancelled.returncode, 0, cancelled.stdout + cancelled.stderr)
        self.assertIn("Lua request cancelled.", cancelled.stdout)
        raw = self.script.read_bytes()
        digest = hashlib.sha256(raw).hexdigest()
        for value in (self.host, self.build, self.profile, str(self.archive), digest,
                      hashlib.sha256(self.archive.read_bytes()).hexdigest()):
            self.assertIn(value, cancelled.stdout)
        self.assertFalse((self.game_dir / "lua-requests").exists())

        issued = request("ISSUE LUA REQUEST\n")
        self.assertEqual(issued.returncode, 0, issued.stdout + issued.stderr)
        match = re.search(r"^Request ID: ([a-f0-9]{64})$", issued.stdout, re.MULTILINE)
        self.assertIsNotNone(match, issued.stdout)
        request_id = match[1]
        self.assertEqual(self.consume(request_id).strip(),
                         "received " + digest + " " + base64.b64encode(raw).decode())
        self.consume(request_id, success=False)

    def test_frontend_refuses_revocation_between_display_and_confirmation(self):
        self.fixture()
        self.select_current()
        with subprocess.Popen(self.frontend_request(), stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                              stderr=subprocess.STDOUT, text=True) as pending:
            deadline = Timer(20, pending.kill)
            deadline.start()
            try:
                displayed = []
                for row in pending.stdout:
                    displayed.append(row)
                    if row.startswith("Type ISSUE LUA REQUEST"):
                        break
                self.assertTrue(displayed and displayed[-1].startswith("Type ISSUE LUA REQUEST"), displayed)
                self.revoke()
                remainder, _ = pending.communicate("ISSUE LUA REQUEST\n", timeout=15)
                self.assertEqual(pending.returncode, 2, remainder)
                self.assertIn("revoked", remainder)
                self.assertNotIn("Request ID:", remainder)
            finally:
                deadline.cancel()
        self.assertFalse((self.game_dir / "lua-requests").exists())

    def test_requests_fail_closed_on_scope_and_revision_changes(self):
        self.fixture()
        self.select_current()
        profile = "2c51b386-726e-40a5-948b-d0069a4613a1"
        self.consume(self.issue()["request_id"], profile=profile, success=False)
        self.consume(self.issue()["request_id"], build="e" * 64, success=False)
        alias = self.root / "alias.zip"
        os.link(self.archive, alias)
        self.consume(self.issue()["request_id"], archive=alias, success=False)

        first = self.issue()
        original = self.archive.read_bytes()
        self.managed.write_bytes(b"a different component version alongside the same Lua")
        replacement = self.root / "replacement.zip"
        self.export(replacement)
        replacement.replace(self.archive)
        self.consume(first["request_id"], success=False)
        self.archive.write_bytes(original)
        self.consume(first["request_id"], success=False)

        # Switching A -> B -> A cannot revive the request, even though byte
        # identity and revocation generation return to their original values.
        before_switch = self.issue()
        self.export(replacement)
        replacement.replace(self.archive)
        self.select_current()
        self.archive.write_bytes(original)
        self.select_current()
        self.assertIn("scope or selected version changed", self.consume(before_switch["request_id"], success=False))
        self.assertIn("review changed", self.issue(before_switch["plan_sha256"], success=False)["error"])

        revoked = self.issue()
        self.revoke()
        self.assertIn("revoked", self.inspect(success=False)["error"])
        self.select_current()
        self.consume(revoked["request_id"], success=False)

    def test_callback_holds_selection_lease(self):
        self.fixture()
        self.select_current()
        request = self.issue()["request_id"]
        with subprocess.Popen(self.receiver(request, mode="hold"), stdin=subprocess.PIPE,
                              stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True) as active:
            deadline = Timer(20, active.kill)
            deadline.start()
            try:
                self.assertTrue(active.stdout.readline().startswith("received "))
                self.consume(request, success=False)
                self.cli("revoke-component", "--archive", self.archive, "--component", "lua", success=False)
                self.assertEqual(active.communicate("\n", timeout=10)[0], "")
                self.assertEqual(active.returncode, 0)
            finally:
                deadline.cancel()
        self.revoke()
        self.consume(request, success=False)

    def test_host_limit_does_not_change_package_disclosure(self):
        self.fixture()
        self.script.write_bytes(b" " * 16385)
        replacement = self.root / "large.zip"
        self.export(replacement)
        replacement.replace(self.archive)
        self.select_current()
        self.assertIn("16 KiB", self.inspect(success=False)["error"])


if __name__ == "__main__":
    unittest.main()
