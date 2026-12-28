"""Inspection of monolithic Unity 5 and modular players uses generated PE fixtures."""
import json
import hashlib
import os
import subprocess
import tempfile
import time
import unittest
import zipfile
from pathlib import Path

from tests.test_inspect_cli import CLI, POWERSHELL, ROOT, WRAPPERS, WRONG_SIGNATURES, build_managed, native, write

ARCHIVE = ROOT / "downloads/BepInEx_win_x64_5.4.23.5.zip"


class RuntimeInspection(unittest.TestCase):
    @unittest.skipUnless(os.name == "nt", "Windows controller supervisor")
    def test_prepared_openxr_heartbeat(self):
        with tempfile.TemporaryDirectory() as name:
            root = Path(name)
            project = root / "FakePlayer.csproj"
            project.write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework>'
                               '<OutputType>Exe</OutputType></PropertyGroup></Project>')
            (root / "Program.cs").write_text(r'''
using System;
using System.IO;
using System.Threading;
var dir = Environment.GetEnvironmentVariable("UGEVR_SESSION_DIRECTORY");
var id = Environment.GetEnvironmentVariable("UGEVR_FRAME_OPENXR_ID");
if (Environment.GetEnvironmentVariable("UGEVR_SESSION_ID") != null || !Guid.TryParse(id, out _) ||
    Environment.GetEnvironmentVariable("UGEVR_RUNTIME") != "openxr") return 1;
File.WriteAllText(Path.Combine(dir, "injector-status.yaml"),
    $"schema_version: 1\nrun_id: {id}\nprocess_id: {Environment.ProcessId}\nengine_ready: true\n" +
    "runtime: openxr\nruntime_ready: true\nrendering_active: true\nsubmitted_pairs: 2\nacknowledged_revision: 0\n" +
    "render_scale: 1\nrecommended_width: 100\nrecommended_height: 100\neye_width: 100\neye_height: 100\n");
for (int i = 0; i < 100 && !File.Exists(Path.Combine(dir, "finish")); i++) Thread.Sleep(100);
return 0;
''')
            subprocess.run(["dotnet", "build", str(project), "-c", "Release"], capture_output=True, check=True, timeout=40)
            output = root / "bin/Release/net10.0"
            for file in ("UGEVR.OpenXR.dll", "openxr_loader.dll"):
                (output / file).touch()
            manifest = root / "active.json"
            manifest.write_text('{"file_format_version":"1.0.0","runtime":{"library_path":"fixture.dll"}}')
            session = root / "session"
            try:
                result = subprocess.run(
                    ["dotnet", str(CLI), "launch", "--exe", str(output / "FakePlayer.exe"), "--prepared", "true",
                     "--runtime", "auto", "--session-dir", str(session), "--wait-for-render", "true", "--timeout-seconds", "5"],
                    env=dict(os.environ, XR_RUNTIME_JSON=str(manifest)), capture_output=True, text=True, timeout=15)
                self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
                self.assertIn("openxr", result.stdout)
            finally:
                if session.exists():
                    (session / "finish").touch()
                    self.wait_cleanup(session)

    def wait_cleanup(self, session):
        for _ in range(150):
            if 'cleanup_complete: "true"' in (session / "session.yaml").read_text():
                return
            time.sleep(0.1)
        self.fail("Supervisor cleanup timed out")

    @unittest.skipUnless(os.name == "nt" and ARCHIVE.is_file(), "Pinned Windows loader required")
    def test_transient_deployment_selects_one_injector_and_restores(self):
        with tempfile.TemporaryDirectory() as name:
            root = Path(name)
            game, payload, session = root / "game", root / "payload", root / "session"
            player = game / "Fixture.exe"
            write(player, native())
            write(game / "Fixture_Data/Mono/mono.dll", native(dll=True, exports=["mono_get_root_domain", "mono_runtime_invoke"]))
            engine = build_managed(root / "engine", "UnityEngine", "5.6.7.0", "5.6.7f1", WRAPPERS)
            write(game / "Fixture_Data/Managed/UnityEngine.dll", engine.read_bytes())
            with zipfile.ZipFile(ARCHIVE) as archive:
                archive.extractall(payload)
            plugin = payload / "BepInEx/plugins/UnityVRInjector"
            legacy = build_managed(root / "legacy", "UnityVRInjector.V5", "1.0.0.0", "1.0.0", "public class Legacy {}")
            write(plugin / "UnityVRInjector.V5.dll", legacy.read_bytes())
            write(plugin / "UnityVRInjector.dll", b"unselected")
            write(payload / "UgevrUnityD3D12.dll", b"plugin")
            # Refuse before starting the synthetic executable, after the deployer records the selected files.
            write(payload / player.name, b"changed executable")
            result = subprocess.run(
                ["dotnet", str(CLI), "launch", "--exe", str(player), "--game-root", str(game),
                 "--distribution-root", str(payload), "--session-dir", str(session), "--replace-path", player.name,
                 "--deployment-script", str(ROOT / "scripts/Deploy-Session.ps1"), "--timeout-seconds", "20"],
                env=dict(os.environ, PATH=str(POWERSHELL.parent) + os.pathsep + os.environ["PATH"]),
                text=True, capture_output=True, timeout=35)
            self.assertIn("Executable changed after preflight", result.stdout)
            self.wait_cleanup(session)
            receipt = (session / "deployment-receipt.yaml").read_text()
            self.assertIn(hashlib.sha256(legacy.read_bytes()).hexdigest(), receipt)
            self.assertNotIn("UnityVRInjector.V5.dll", receipt)
            self.assertIn("UgevrUnityD3D12.dll", receipt)
            self.assertFalse((game / "BepInEx").exists())
            self.assertEqual(player.read_bytes(), native())

    def test_monolithic_mono_selection_keeps_signature_checks(self):
        with tempfile.TemporaryDirectory() as name:
            root = Path(name)
            player = root / "Fixture.exe"
            write(player, native())
            data = root / "Fixture_Data"
            write(data / "Mono/mono.dll", native(dll=True, exports=["mono_get_root_domain", "mono_runtime_invoke"]))
            for code, route in ((WRAPPERS, "mono_candidate"), (WRONG_SIGNATURES, "mono_wrapper_gap")):
                fixture = build_managed(root / route, "UnityEngine", "5.6.7.0", "5.6.7f1", code)
                write(data / "Managed/UnityEngine.dll", fixture.read_bytes())
                result = subprocess.run(
                    ["dotnet", str(CLI), "inspect", "--game-exe", str(player), "--format", "json",
                     "--runtime", "openvr", "--game-arg", "-force-d3d12"],
                    text=True, capture_output=True, timeout=15, check=True)
                report = json.loads(result.stdout)
                self.assertEqual(report["engine_adapter"]["route"], route)
                self.assertEqual(report["runtime_selection"], {
                    "injector": "UnityVRInjector.V5.dll", "native_plugin": "UgevrUnityD3D12.dll", "runtime": "openvr"})
                self.assertEqual(report["active_graphics_api"], "unknown")
                self.assertFalse(report["runtime_support_established"])
