"""Exercise the controller's pre-session retry boundary with inert PE files."""
import json
from pathlib import Path
import subprocess
import tempfile
import unittest

from tests.test_inspect_cli import CLI, SCHEDULER, WRAPPERS, build_managed, native, write


class DesktopPreflightRetry(unittest.TestCase):
    def test_retry_requires_fresh_adapter_inspection(self):
        with tempfile.TemporaryDirectory(prefix="ugevr-desktop-preflight-") as directory:
            root = Path(directory)
            exe = root / "Game.exe"
            write(exe, native())
            write(root / "MonoBleedingEdge/EmbedRuntime/mono-2.0-bdwgc.dll",
                  native(exports=["mono_get_root_domain", "mono_runtime_invoke"], dll=True))
            core = root / "Game_Data/Managed/UnityEngine.CoreModule.dll"

            def replace_core(variant, code):
                assembly = build_managed(root / variant, "UnityEngine.CoreModule",
                                         "2021.3.12.0", "2021.3.12f1", code)
                write(core, assembly.read_bytes())

            def controller(*args):
                return subprocess.run(["dotnet", str(CLI), *map(str, args)],
                                      capture_output=True, text=True, timeout=15)

            def inspect(route):
                result = controller("inspect", "--game-exe", exe, "--format", "json")
                self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
                adapter = json.loads(result.stdout)["engine_adapter"]
                self.assertEqual(adapter["route"], route)
                return adapter["inputs_sha256"]

            def launch(session, *options):
                return controller("launch", "--exe", exe, "--prepared", "true",
                                  "--session-dir", session, *options)

            replace_core("incomplete", "public class EngineMarker {}")
            old_pin = inspect("mono_wrapper_gap")
            first_path = root / "first"
            first = launch(first_path)
            self.assertEqual(first.returncode, 2, first.stdout + first.stderr)
            self.assertIn("mono_wrapper_gap", first.stdout)
            self.assertFalse(first_path.exists())

            replace_core("repaired", WRAPPERS + SCHEDULER)
            self.assertNotEqual(old_pin, inspect("mono_candidate"))
            retry_path = root / "retry"
            retry = launch(retry_path, "--expected-adapter-sha256", old_pin)
            self.assertEqual(retry.returncode, 2, retry.stdout + retry.stderr)
            self.assertIn("Adapter inputs changed", retry.stdout)
            self.assertFalse(retry_path.exists())
