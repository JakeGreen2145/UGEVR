"""Inspection of monolithic Unity 5 and modular players uses generated PE fixtures."""
import json
import hashlib
import os
import struct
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
            digest = hashlib.sha256(engine.read_bytes()).hexdigest().upper()
            legacy = build_managed(root / "legacy", "UnityVRInjector.V5", "1.0.0.0", "1.0.0",
                                   f'[assembly: System.Reflection.AssemblyDescription("UGEVR.UnityEngine.SHA256={digest}")]')
            write(plugin / "UnityVRInjector.V5.dll", legacy.read_bytes())
            write(plugin / "UnityVRInjector.dll", b"unselected")
            for library in ("UnityVRRenderBridge.dll", "openvr_api.dll"):
                write(payload / library, native(dll=True))
            write(payload / "UgevrUnityD3D12.dll", b"plugin")
            # Refuse before starting the synthetic executable, after the deployer records the selected files.
            write(payload / player.name, b"changed executable")
            def launch():
                return subprocess.run(
                    ["dotnet", str(CLI), "launch", "--exe", str(player), "--game-root", str(game),
                     "--distribution-root", str(payload), "--session-dir", str(session), "--replace-path", player.name,
                     "--deployment-script", str(ROOT / "scripts/Deploy-Session.ps1"), "--timeout-seconds", "20"],
                    env=dict(os.environ, PATH=str(POWERSHELL.parent) + os.pathsep + os.environ["PATH"]),
                    text=True, capture_output=True, timeout=35)

            # A different engine can expose the same wrappers but lack APIs the injector references.
            write(game / "Fixture_Data/Managed/UnityEngine.dll", engine.read_bytes() + b"changed")
            refused = launch()
            self.assertIn("built against the selected UnityEngine.dll", refused.stdout)
            self.assertFalse(session.exists())
            write(game / "Fixture_Data/Managed/UnityEngine.dll", engine.read_bytes())
            result = launch()
            self.assertIn("Executable changed after preflight", result.stdout)
            self.wait_cleanup(session)
            receipt = (session / "deployment-receipt.yaml").read_text()
            self.assertIn(hashlib.sha256(legacy.read_bytes()).hexdigest(), receipt)
            self.assertNotIn("UnityVRInjector.V5.dll", receipt)
            self.assertIn("UgevrUnityD3D12.dll", receipt)
            self.assertFalse((game / "BepInEx").exists())
            self.assertEqual(player.read_bytes(), native())

            # Frame copies a complete payload instead of using the Windows deployer.
            (payload / player.name).unlink()
            for library in ("UnityVRRenderBridge.dll", "openvr_api.dll"):
                write(payload / library, native(dll=True))
            workspace = root / "prepared"
            result = subprocess.run(
                ["dotnet", str(CLI), "frame", "prepare", "--exe", str(player), "--workspace", str(workspace),
                 "--steam-app-id", "1234", "--distribution-root", str(payload)], text=True, capture_output=True, timeout=20)
            self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
            staged = workspace / "game/BepInEx/plugins/UnityVRInjector"
            self.assertEqual((staged / "UnityVRInjector.dll").read_bytes(), legacy.read_bytes())
            self.assertFalse((staged / "UnityVRInjector.V5.dll").exists())

    @unittest.skipUnless(ARCHIVE.is_file(), "Pinned Windows loader required")
    def test_proton_desktop_selects_and_rechecks_installed_injector(self):
        with tempfile.TemporaryDirectory() as name:
            root = Path(name)
            game, payload = root / "game", root / "payload"
            write(game / "Fixture.exe", native())
            data = game / "Fixture_Data"
            write(data / "Mono/mono.dll", native(dll=True, exports=["mono_get_root_domain", "mono_runtime_invoke"]))
            engine = build_managed(root / "legacy", "UnityEngine", "5.6.7.0", "5.6.7f1", WRAPPERS)
            write(data / "Managed/UnityEngine.dll", engine.read_bytes())
            with zipfile.ZipFile(ARCHIVE) as archive:
                archive.extractall(payload)
            for library in ("UnityVRRenderBridge.dll", "openvr_api.dll", "UgevrUnityD3D12.dll"):
                write(payload / library, native(dll=True))
            plugin = payload / "BepInEx/plugins/UnityVRInjector"
            standard = build_managed(root / "standard", "UnityVRInjector", "1.0.0.0", "1.0.0", "public class Standard {}")
            write(plugin / "UnityVRInjector.dll", standard.read_bytes())
            digest = hashlib.sha256(engine.read_bytes()).hexdigest()
            legacy = build_managed(root / "variant", "UnityVRInjector.V5", "1.0.0.0", "1.0.0",
                                   f'[assembly: System.Reflection.AssemblyDescription("UGEVR.UnityEngine.SHA256={digest}")]')
            core = build_managed(root / "modular", "UnityEngine.CoreModule", "2021.3.0.0", "2021.3.0f1", WRAPPERS)
            harness = root / "bridge"
            harness.mkdir()
            (harness / "Bridge.csproj").write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
                <PropertyGroup><TargetFramework>net10.0</TargetFramework><OutputType>Exe</OutputType></PropertyGroup>
                <ItemGroup><Reference Include="UGEVR.Controller"><HintPath>{CLI}</HintPath></Reference></ItemGroup>
                </Project>""")
            (harness / "Program.cs").write_text(r"""
using System;
using System.IO;
using System.Linq;
using UGEVR.Controller;
static void Refuse(Action action) {
    try { action(); } catch (InvalidOperationException) { return; }
    throw new Exception("Desktop deployment should have refused the incompatible payload.");
}
string game = args[0], payload = args[1], root = Path.GetDirectoryName(game);
string player = Path.Join(game, "Fixture.exe"), engine = Path.Join(game, "Fixture_Data/Managed/UnityEngine.dll");
const string plugins = "BepInEx/plugins/UnityVRInjector";
string canonical = Path.Join(game, plugins, "UnityVRInjector.dll");
string legacy = Path.Join(payload, plugins, "UnityVRInjector.V5.dll");
void Deploy(string id, string api = "d3d11") =>
    SteamOsBridge.DeployPayload(SteamOsBridge.InspectPlayer(player), Path.Join(root, id), payload, "openvr", api);
void Validate() => SteamOsBridge.ValidatePayload(SteamOsBridge.InspectPlayer(player), null, "openvr", "d3d11");
void Review() => DesktopPayload.ValidateMono(player,
    Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(player))),
    SteamOsBridge.InspectPlayer(player).InputsSha256, payload);
void Check(string id, string expected) {
    Deploy(id);
    if (!File.ReadAllBytes(canonical).SequenceEqual(File.ReadAllBytes(expected)) ||
        File.Exists(Path.Join(game, plugins, "UnityVRInjector.V5.dll")) ||
        !File.Exists(Path.Join(game, "Fixture_Data/Plugins/x86_64/UgevrUnityD3D12.dll")))
        throw new Exception("Expected one matching injector and the relocated graphics plugin.");
    Validate();
}
Refuse(Review);
Refuse(() => Deploy("stock-only"));
File.Copy(args[2], legacy);
Review();
string api = Path.Join(payload, "openvr_api.dll");
File.Move(api, api + ".saved");
Refuse(() => Deploy("missing-native"));
File.Move(api + ".saved", api);
Refuse(() => Deploy("wrong-api", "d3d12"));
byte[] original = File.ReadAllBytes(engine);
File.AppendAllText(engine, "changed");
Refuse(Review);
Refuse(() => Deploy("wrong-engine"));
if (Directory.Exists(Path.Join(game, "BepInEx"))) throw new Exception("Refusal changed game files.");
File.WriteAllBytes(engine, original);
Check("legacy-session", legacy);
string bridge = Path.Join(game, "UnityVRRenderBridge.dll");
File.Move(bridge, bridge + ".saved");
Refuse(Validate);
Refuse(() => DesktopPayload.ValidateMono(player,
    Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(player))),
    SteamOsBridge.InspectPlayer(player).InputsSha256, null));
File.Move(bridge + ".saved", bridge);
File.AppendAllText(engine, "updated");
Refuse(Validate);
File.WriteAllBytes(engine, original);
SteamOsBridge.RestorePayload(game, Path.Join(root, "legacy-session"));
File.Delete(engine);
File.Copy(args[3], Path.Join(game, "Fixture_Data/Managed/UnityEngine.CoreModule.dll"));
Check("modular-session", Path.Join(payload, plugins, "UnityVRInjector.dll"));
Refuse(() => SteamOsBridge.ValidatePayload(SteamOsBridge.InspectPlayer(player), null, "openxr", "d3d11"));
SteamOsBridge.RestorePayload(game, Path.Join(root, "modular-session"));
""")
            result = subprocess.run(["dotnet", "run", "--project", str(harness), "-c", "Release", "--",
                                     str(game), str(payload), str(legacy), str(core)], text=True, capture_output=True, timeout=60)
            self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
            self.assertFalse((game / "BepInEx").exists())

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
                self.assertEqual(report["engine_adapter"]["launch_supported"], route == "mono_candidate")
                selection = report["runtime_selection"]
                self.assertEqual(selection["injector"], "UnityVRInjector.V5.dll")
                self.assertEqual(selection["native_plugin"], "unavailable")
                self.assertIn("requires D3D11", selection["refusal"])
                for flag in ("-force-vulkan", "-force-glcore45", "-force-d3d9"):
                    other = subprocess.run(
                        ["dotnet", str(CLI), "inspect", "--game-exe", str(player), "--format", "json",
                         "--runtime", "openvr", "--game-arg", flag],
                        text=True, capture_output=True, timeout=15, check=True)
                    self.assertIn("requires D3D11", json.loads(other.stdout)["runtime_selection"]["refusal"])
                self.assertEqual(report["active_graphics_api"], "unknown")
                self.assertFalse(report["runtime_support_established"])

    def test_embedded_engine_and_sibling_module(self):
        with tempfile.TemporaryDirectory() as name:
            root = Path(name)
            player = root / "Game.exe"
            data = root / "Game_Data"
            engine = build_managed(root / "engine", "UnityEngine", "0.0.0.0", "0.0.0", WRAPPERS)
            write(data / "Managed/UnityEngine.dll", engine.read_bytes())
            exports = ["mono_get_root_domain", "mono_runtime_invoke"]

            def inspect(expected=0):
                result = subprocess.run(["dotnet", str(CLI), "inspect", "--game-exe", str(player),
                                         "--format", "json"], text=True, capture_output=True, timeout=15)
                self.assertEqual(result.returncode, expected, result.stdout)
                return json.loads(result.stdout)

            # The selected EXE exports pointers in BSS. It cannot establish Mono alone.
            image = bytearray(native(machine=0x14c, exports=exports + ["?" + "X" * 281], version=(5, 6, 5, 1)))
            struct.pack_into("<I", image, 0x98 + 224 + 8, 0x3000)
            struct.pack_into("<II", image, 0x380, 0x3500, 0x3510)
            write(player, image)
            self.assertFalse(inspect()["backend"]["mono_export_evidence"])
            write(data / "Mono/mono.dll", native(machine=0x14c, dll=True, exports=exports))
            result = inspect()
            self.assertEqual(result["unity"]["version_family"], "5.6.5")
            self.assertTrue(result["engine_adapter"]["launch_supported"])
            self.assertEqual(result["engine_adapter"]["mono_wrappers"]["sources"], ["Game_Data/Managed/UnityEngine.dll"])

            # A same-architecture module in the root cannot upgrade an older embedded player.
            write(player, native(machine=0x14c, version=(5, 3, 2, 1)))
            write(root / "UnityPlayer.dll", native(machine=0x14c, dll=True, exports=["UnityMain"], version=(5, 6, 5, 1)))
            result = inspect()
            self.assertEqual(result["engine_adapter"]["route"], "version_conflict")
            self.assertFalse(result["engine_adapter"]["launch_supported"])
            self.assertIsNone(result["runtime_selection"]["injector"])
            write(player, image)

            # A second executable alone cannot override a module architecture mismatch.
            version = (2017, 4, 30, 7)
            write(root / "UnityPlayer.dll", native(dll=True, exports=["UnityMain"], version=version))
            write(root / "Other.exe", native(version=version))
            (root / "Other_Data").mkdir()
            self.assertEqual(inspect()["engine_adapter"]["route"], "architecture_conflict")
            core = build_managed(root / "core", "UnityEngine.CoreModule", "0.0.0.0", "0.0.0", WRAPPERS)
            write(root / "Other_Data/Managed/UnityEngine.CoreModule.dll", core.read_bytes())
            result = inspect()
            self.assertIn("unity_player_module_belongs_to_sibling", result["issues"])
            self.assertEqual(result["unity"]["version_family"], "5.6.5")
            self.assertTrue(result["engine_adapter"]["launch_supported"])
            write(root / "Other.exe", native(version=(2017, 4, 29, 7)))
            self.assertEqual(inspect()["engine_adapter"]["route"], "architecture_conflict")
            (root / "UnityPlayer.dll").unlink()
            for version in [(4, 6, 5, 1)] + [(5, minor, 0, 1) for minor in range(2)]:
                write(player, native(machine=0x14c, version=version))
                result = inspect()
                self.assertEqual(result["engine_adapter"]["route"], "mono_legacy_api_gap")
                self.assertFalse(result["engine_adapter"]["launch_supported"])
                self.assertEqual(result["engine_adapter"]["mono_wrappers"]["missing"], [])
                self.assertIsNone(result["runtime_selection"]["injector"])
            write(player, native(machine=0x14c, version=(5, 2, 0, 1)))
            result = inspect()
            self.assertEqual(result["engine_adapter"]["route"], "mono_legacy_api_gap")
            self.assertFalse(result["engine_adapter"]["launch_supported"])
            self.assertCountEqual(result["engine_adapter"]["legacy_render_bridge"]["missing"],
                                  ["gl_issue_plugin_event", "texture_get_native_texture_ptr"])
            write(player, native(machine=0x14c, version=(5, 3, 0, 1)))
            result = inspect()
            self.assertEqual(result["engine_adapter"]["route"], "mono_candidate")
            self.assertTrue(result["engine_adapter"]["launch_supported"])
            self.assertIn("UnityLegacyMono=true and Unity53=true", result["engine_adapter"]["next_step"])
            self.assertNotIn("legacy_render_bridge", result["engine_adapter"])
            self.assertEqual(result["runtime_selection"]["injector"], "UnityVRInjector.V5.dll")
            write(player, native(machine=0x14c, version=(5, 4, 6, 1)))
            result = inspect()
            self.assertEqual(result["engine_adapter"]["route"], "mono_candidate")
            self.assertTrue(result["engine_adapter"]["launch_supported"])
            self.assertIn("UnityLegacyMono=true and Unity54=true", result["engine_adapter"]["next_step"])
            self.assertEqual(result["runtime_selection"]["injector"], "UnityVRInjector.V5.dll")
            write(player, native(machine=0x14c, version=(5, 5, 0, 1)))
            result = inspect()
            self.assertTrue(result["engine_adapter"]["launch_supported"])
            self.assertIn("Unity55=true", result["engine_adapter"]["next_step"])
            self.assertEqual(result["runtime_selection"]["injector"], "UnityVRInjector.V5.dll")
            write(player, native(machine=0x14c, version=(2017, 1, 0, 7)))
            self.assertEqual(inspect()["runtime_selection"]["injector"], "UnityVRInjector.V5.dll")
            write(data / "Managed/Duplicate.dll", engine.read_bytes())
            self.assertEqual(inspect()["engine_adapter"]["route"], "ambiguous_core")
            write(player, native(machine=0x14c, exports=["X" * 512]))
            self.assertEqual(inspect(2)["selected_executable"]["reason_code"], "export_name_bound_or_encoding")
