"""Exercise the public console and controller on a disposable offline fixture."""
from pathlib import Path
import subprocess
import tempfile
import unittest

import yaml


ROOT = Path(__file__).resolve().parents[1]
BIN = ROOT / "frontend/UGEVR.Frontend/bin/Release/net10.0"
UI = BIN / "UGEVR.Frontend.exe"
CLI = BIN / "UGEVR.Controller.exe"
CHILD = ROOT / "controller/checks/UGEVR.Controller.Checks/bin/Release/net10.0/UGEVR.Controller.Checks.exe"


class CommandConsole(unittest.TestCase):
    def call(self, *args, reply="", code=0):
        result = subprocess.run(args, input=reply, capture_output=True, timeout=25, text=True)
        self.assertEqual(result.returncode, code, result.stdout + result.stderr)
        return result

    def catalog(self, ui, run):
        text = self.call(*ui, "--metadata", "all").stdout
        self.assertLess(len(text), 4096)
        self.assertNotIn(run, text)
        self.assertNotIn(str(ui[-1]), text)
        fields = yaml.safe_load(text)
        self.assertEqual(fields.pop("provider"), "ugevr-session")
        self.assertEqual(fields.pop("schema_version"), "1")
        self.assertEqual(fields.pop("command_count"), "7")
        help_lines = self.call(*ui, reply="help\nquit\n").stdout.splitlines()
        commands = {}
        for i in range(7):
            prefix = f"command_{i}_"
            row = {key[len(prefix):]: fields.pop(key) for key in list(fields) if key.startswith(prefix)}
            syntax = row["syntax"]
            self.assertNotIn(syntax, commands)
            self.assertIn(f"{syntax}   {row['help']}", help_lines)
            commands[syntax] = row
            verb = syntax.split()[0]
            phases = ("none" if verb in ("help", "quit") else
                      "rendering-ready" if verb == "set" else "session-selected,rendering-ready")
            self.assertEqual(row["startup_phases"], phases)
            expected = {"syntax", "help", "type", "available", "startup_phases"}
            if verb in ("get", "set"):
                expected.update(("setting", "current_value"))
                self.assertEqual(row["setting"], syntax.split()[1])
                self.assertEqual(row["type"], "boolean" if "tilt" in syntax else "enum")
            else:
                self.assertEqual((row["type"], row["available"]), ("command", "true"))
            self.assertEqual(set(row), expected)
        self.assertFalse(fields)
        self.assertEqual(set(commands), {"help", "quit", "status", "get retain-game-tilt",
                         "set retain-game-tilt true|false", "get panel-placement",
                         "set panel-placement fixed|head-follow"})
        return commands

    def test_catalog_across_sessions(self):
        with tempfile.TemporaryDirectory(prefix="UGEVR catalog ") as directory:
            root = Path(directory)
            profiles = root / "profiles"
            profiles.mkdir()
            runs, catalogs = [], []
            for name, options in (("profile", ["--storage-root", profiles, "--game-id", "steam:123"]),
                                  ("plain", [])):
                session = root / name
                ui = (UI, "command-console", session)
                try:
                    self.call(CLI, "launch", "--exe", CHILD, "--game-arg", "child", "--game-arg",
                              "frontend-profile", "--prepared", "true", "--session-dir", session,
                              "--timeout-seconds", "10", *options)
                    status = yaml.safe_load(self.call(CLI, "status", "--session-dir", session).stdout)
                    runs.append(status["run_id"])
                    rows = self.catalog(ui, runs[-1])
                    catalogs.append(rows)
                    for flag in ([], ["panel-placement"]):
                        old = yaml.safe_load(self.call(*ui, "--metadata", *flag).stdout)
                        for key, available in (("query_command", "read_available"), ("set_command", "set_available")):
                            row = rows[old[key]]
                            self.assertEqual(row["current_value"], old["current_value"])
                            self.assertEqual(row["available"], old[available])
                    self.assertFalse((session / "command.txt").exists())
                finally:
                    if session.is_dir():
                        (session / "fixture-exit").touch()
                        self.call(CLI, "stop", "--session-dir", session, "--timeout-seconds", "10")
            self.assertNotEqual(*runs)
            for syntax, first in catalogs[0].items():
                if first.get("setting") == "retain-game-tilt":
                    self.assertEqual(first["available"], "true")
                    first = dict(first, available="false", current_value="unavailable")
                self.assertEqual(first, catalogs[1][syntax])

    def test_panel_placement_without_profile(self):
        with tempfile.TemporaryDirectory(prefix="UGEVR placement ") as directory:
            session = Path(directory) / "session"
            script = Path(directory) / "startup.yaml"
            command = session / "command.txt"
            ui = (UI, "command-console", session)
            status = (CLI, "status", "--session-dir", session)
            try:
                self.call(CLI, "launch", "--exe", CHILD, "--game-arg", "child", "--game-arg",
                          "frontend-profile", "--prepared", "true", "--session-dir", session,
                          "--timeout-seconds", "10")
                baseline = yaml.safe_load(self.call(*status).stdout)
                self.assertNotIn("profile_game_id", baseline)
                self.assertEqual(baseline["panel_placement"], "fixed")
                run = baseline["run_id"]
                metadata = self.call(*ui, "--metadata", "panel-placement").stdout
                fields = yaml.safe_load(metadata)
                self.assertEqual((fields["type"], fields["current_value"], fields["set_available"]),
                                 ("enum", "fixed", "true"))
                self.assertNotIn(run, metadata)
                self.assertIn("panel-placement = fixed", self.call(*ui, reply="get panel-placement\nquit\n").stdout)
                self.assertIn("fixed or head-follow", self.call(*ui, reply="set panel-placement wrist\n", code=2).stderr)
                self.assertIn("Change cancelled", self.call(
                    *ui, reply="set panel-placement head-follow\n\n", code=2).stderr)
                script.write_text("session-selected:\n  - set panel-placement head-follow\n", encoding="utf-8")
                self.assertIn("unavailable in this startup phase", self.call(*ui, "--startup", script, code=2).stderr)
                self.assertFalse(command.exists())

                applied = self.call(*ui, reply=f"set panel-placement head-follow\nSET {run} 0 head-follow\nquit\n")
                self.assertIn("Panel placement change acknowledged at revision 1", applied.stdout)
                self.assertEqual(dict(line.split("=", 1) for line in command.read_text().splitlines()),
                                 {"run_id": run, "revision": "1", "enabled": "true", "panel_placement": "head-follow"})
                self.assertEqual(yaml.safe_load(self.call(*status).stdout)["panel_placement"], "head-follow")
                self.assertEqual(self.catalog(ui, run)["get panel-placement"]["current_value"], "head-follow")
                configure = (CLI, "configure", "--session-dir", session, "--enabled", "true",
                             "--panel-placement", "fixed", "--expected-run-id", run)
                self.assertIn("Command changed", self.call(
                    *configure, "--expected-command-revision", "0", code=2).stdout)
                self.call(*configure, "--expected-command-revision", "1", "--retain-game-tilt", "true", code=2)
                self.assertIn("already has", self.call(*ui, reply="set panel-placement head-follow\nquit\n").stdout)
                self.assertIn("revision=1", command.read_text())

                script.write_text("rendering-ready:\n  - set panel-placement fixed\n  - get panel-placement\n", encoding="utf-8")
                restored = self.call(*ui, "--startup", script).stdout
                self.assertIn("Panel placement change acknowledged at revision 2", restored)
                self.assertEqual(yaml.safe_load(self.call(*status).stdout)["panel_placement"], "fixed")
                self.call(CLI, "disable", "--session-dir", session, "--expected-run-id", run)
                self.assertIn("rendering ready", self.call(
                    *ui, reply="set panel-placement head-follow\n", code=2).stderr)
                self.assertIn("enabled=false", command.read_text())
            finally:
                if session.is_dir():
                    (session / "fixture-exit").touch()
                    self.call(CLI, "stop", "--session-dir", session, "--timeout-seconds", "10")

    def test_public_console(self):
        with tempfile.TemporaryDirectory(prefix="UGEVR console ") as directory:
            root = Path(directory)
            session = root / "session"
            script = root / "startup.yaml"
            profiles = root / "profiles"
            profiles.mkdir()
            command = session / "command.txt"
            ui = (UI, "command-console", session)
            status = (CLI, "status", "--session-dir", session)
            try:
                self.call(CLI, "launch", "--exe", CHILD, "--game-arg", "child", "--game-arg",
                          "frontend-profile", "--prepared", "true", "--session-dir", session,
                          "--storage-root", profiles, "--game-id", "steam:123",
                          "--timeout-seconds", "10")
                baseline = yaml.safe_load(self.call(*status).stdout)
                run = baseline["run_id"]
                key = "Tracking_RetainGamePitchAndRoll"
                initial = baseline[key]
                changed = "false" if initial == "true" else "true"
                borrowed = root / "borrowed"
                borrowed.mkdir()
                guarded = (CLI, "configure", "--session-dir", borrowed, "--enabled", "true",
                           "--retain-game-tilt", changed, "--expected-run-id", run,
                           "--expected-command-revision", "0")
                owned = (session / "session.yaml").read_bytes()
                unowned = owned.replace(b'owned_process: "true"', b'owned_process: "false"')
                self.assertNotEqual(owned, unowned)
                (borrowed / "session.yaml").write_bytes(unowned)
                (borrowed / "injector-status.yaml").write_bytes((session / "injector-status.yaml").read_bytes())
                view = yaml.safe_load(self.call(CLI, "status", "--session-dir", borrowed).stdout)
                self.assertEqual(view["owned_process"], "false")
                self.assertEqual(view["process_identity"], "matched")
                self.assertEqual(view["injector_status"], "fresh")
                metadata_args = (UI, "command-console", borrowed, "--metadata")
                observed = yaml.safe_load(self.call(*metadata_args).stdout)
                self.assertEqual((observed["current_value"], observed["set_available"]), (initial, "false"))
                self.assertIn("owned session", self.call(*guarded, code=2).stdout)
                # Even an owned session requires a complete cooperative handoff.
                (borrowed / "session.yaml").write_bytes(owned.rstrip() + b'\nprovider_executable: "pending.exe"\n')
                pending = yaml.safe_load(self.call(*metadata_args).stdout)
                self.assertEqual((pending["read_available"], pending["set_available"]), ("false", "false"))
                self.assertIn("owned session", self.call(*guarded, code=2).stdout)
                self.assertFalse((borrowed / "command.txt").exists())
                metadata = self.call(*ui, "--metadata").stdout
                self.assertLess(len(metadata), 1024)
                fields = yaml.safe_load(metadata)
                self.assertEqual(fields["type"], "boolean")
                self.assertIn("previous value", fields["help"])
                self.assertEqual(fields["current_value"], initial)
                self.assertEqual(fields["set_available"], "true")
                self.assertNotIn(run, metadata)
                self.assertNotIn(str(root), metadata)
                view = self.call(*ui, reply="help\nstatus\nget retain-game-tilt\nquit\n").stdout
                self.assertIn("set retain-game-tilt true|false", view)
                self.assertIn("read available, set available", view)
                self.assertIn(f"retain-game-tilt = {initial}", view)
                self.assertIn("Unsupported command", self.call(*ui, reply="launch child\n", code=2).stderr)
                self.assertIn("Change cancelled", self.call(
                    *ui, reply=f"set retain-game-tilt {changed}\n\n", code=2).stderr)
                self.assertFalse(command.exists())

                script.write_text(f"rendering-ready:\n  - set retain-game-tilt {changed}\n  - set unknown false\n",
                                  encoding="utf-8")
                self.assertIn("Startup line 3", self.call(*ui, "--startup", script, code=2).stderr)
                self.assertFalse(command.exists())

                self.assertIn("acknowledged at revision 1", self.call(
                    *ui, reply=f"set retain-game-tilt {changed}\nSET {run} 0 {changed}\nquit\n").stdout)
                self.assertEqual(dict(line.split("=", 1) for line in command.read_text().splitlines()),
                                 {"run_id": run, "revision": "1", "enabled": "true", "retain_game_tilt": changed})
                self.assertEqual(yaml.safe_load(self.call(*status).stdout)["live_" + key], changed)
                self.assertEqual(self.catalog(ui, run)["get retain-game-tilt"]["current_value"], changed)

                configure = (CLI, "configure", "--session-dir", session, "--enabled", "true",
                             "--retain-game-tilt", initial, "--expected-run-id", run)
                stale = self.call(*configure, "--expected-command-revision", "0", code=2)
                self.assertIn("Command changed", stale.stdout)
                self.call(*configure, "--expected-command-revision", "1", "--recenter", "yaw", code=2)
                self.assertIn("revision=1", command.read_text())

                script.write_text("session-selected:\n  - get retain-game-tilt\n"
                                  f"rendering-ready:\n  - set retain-game-tilt {initial}\n"
                                  "  - get retain-game-tilt\n", encoding="utf-8")
                scripted = self.call(*ui, "--startup", script).stdout
                checkpoints = ["session-selected, line 2", f"retain-game-tilt = {changed}",
                               "rendering-ready, line 4", "acknowledged at revision 2",
                               "rendering-ready, line 5", f"retain-game-tilt = {initial}"]
                offset = 0
                for checkpoint in checkpoints:
                    offset = scripted.index(checkpoint, offset) + len(checkpoint)
                fresh = yaml.safe_load(self.call(*status).stdout)
                self.assertEqual(fresh["live_" + key], initial)
                self.assertEqual(fresh["acknowledged_revision"], "2")

                self.call(CLI, "disable", "--session-dir", session, "--expected-run-id", run)
                fields = yaml.safe_load(self.call(*ui, "--metadata").stdout)
                self.assertEqual(fields["set_available"], "false")
                for syntax, row in self.catalog(ui, run).items():
                    if syntax.startswith("set "):
                        self.assertEqual(row["available"], "false")
                self.assertIn("active owned session", self.call(
                    *ui, reply=f"set retain-game-tilt {changed}\n", code=2).stderr)
                self.call(*configure, "--expected-command-revision", "3", code=2)
                self.assertIn("enabled=false", command.read_text())
            finally:
                if session.is_dir():
                    (session / "fixture-exit").touch()
                    self.call(CLI, "stop", "--session-dir", session, "--timeout-seconds", "10")


if __name__ == "__main__":
    unittest.main()
