"""Exercise shutdown decisions in a disposable tree without running SteamVR."""
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest


@unittest.skipUnless(shutil.which("pwsh"), "PowerShell 7 required")
class SimulatorShutdown(unittest.TestCase):
    def test_watchdog_override_is_opt_in_and_child_only(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            scripts = root / "scripts"
            scripts.mkdir()
            source = Path(__file__).resolve().parents[1] / "scripts/Use-IsolatedTestHeadset.ps1"
            for file in ("runtime/bin/win64/vrmonitor.exe",
                         "diagnostics/test-hmd-driver/driver/bin/win64/driver_unityvrtest.dll",
                         "diagnostics/test-hmd-driver/chaperone_info.vrchap"):
                path = root / file
                path.parent.mkdir(parents=True, exist_ok=True)
                path.touch()
            script = source.read_text()
            self.assertIn("[Diagnostics.Process]::Start($info)", script)
            (scripts / source.name).write_text(script.replace(
                "[Diagnostics.Process]::Start($info)", "Start-TestMonitor $info"))
            result = subprocess.run(["pwsh", "-NoProfile", "-File",
                                     str(Path(__file__).with_name("simulator_start.ps1")), str(root)],
                                    capture_output=True, text=True, timeout=25)
            self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
            self.assertIn("Startup checks passed", result.stdout)

    def test_shutdown_guards_and_recovery(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            scripts = root / "scripts"
            scripts.mkdir()
            source = Path(__file__).resolve().parents[1] / "scripts/Stop-IsolatedTestHeadset.ps1"
            # A script substitutes for the probe executable. Process operations
            # are doubles and cannot resolve real processes from the fixture.
            (scripts / source.name).write_text(source.read_text().replace(
                '"$repo/diagnostics/VRProbe/bin/Release/net10.0/VRProbe.exe"', 'Get-TestProbe'))
            harness = Path(__file__).with_name("simulator_shutdown.ps1")
            result = subprocess.run(["pwsh", "-NoProfile", "-File", str(harness), str(root)],
                                    capture_output=True, text=True, timeout=25)
            self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
            self.assertIn("Shutdown checks passed", result.stdout)
