"""Offline checks for the Linux packages and Steam Launch Options CLI."""

import hashlib
import json
import os
from pathlib import Path
import re
import shlex
import shutil
import struct
import subprocess
import tarfile
import tempfile
import unittest
from unittest.mock import patch

from scripts import package_linux_proton as packager


def fixture_file(path, data=b""):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(data)
    return path


def pe_loader():
    image = bytearray(512)
    image[:2] = b"MZ"
    struct.pack_into("<I", image, 60, 0x80)
    struct.pack_into("<4sHH12xHH", image, 0x80, b"PE\0\0", 0x8664, 1, 240, 0x2002)
    optional = 0x98
    struct.pack_into("<H", image, optional, 0x20B)
    struct.pack_into("<II", image, optional + 32, 0x1000, 0x200)
    struct.pack_into("<II", image, optional + 56, 0x2000, 0x200)
    struct.pack_into("<I", image, optional + 108, 16)
    struct.pack_into("<8sIIII", image, optional + 240, b".text", 0x200, 0x1000, 0x200, 0)
    return bytes(image)


class LinuxProtonPackage(unittest.TestCase):
    def test_il2cpp_mingw_eye_transform_abi(self):
        # The C++ header exposes virtual methods, while the generated C#
        # bindings describe the flat table used by MinGW for struct returns.
        root = Path(__file__).resolve().parents[1]
        binding = root / "vendor/openvr_api.cs"
        if not binding.is_file():
            self.skipTest("Restore the pinned OpenVR SDK for ABI checks")
        sdk = binding.read_text(encoding="utf-8-sig")
        version = re.search(r'IVRSystem_Version\s*=\s*"(IVRSystem_\d+)"', sdk)[1]
        table = sdk.split("public struct IVRSystem\n", 1)[1].split("\n}", 1)[0]
        slots = re.findall(r'internal _\w+ (\w+);', table)
        index = slots.index("GetEyeToHeadTransform")
        self.assertRegex(table, r'delegate HmdMatrix34_t _GetEyeToHeadTransform\(EVREye \w+\)')
        player = (root / "src/Il2CppTransport.cpp").read_text(encoding="utf-8")
        self.assertIn(f'"FnTable:{version}"', player)
        self.assertIn(f'table + {index} * sizeof(s.eyeToHead)', player)
        self.assertIn("s.eyeToHead(eye)", player)

    def test_frame_gamepad_package(self):
        def publish(project, rid, self_contained, output):
            fixture_file(output / f"{project}.dll", b"fixture")

        with tempfile.TemporaryDirectory() as temp, patch.object(packager, "publish", side_effect=publish):
            root = Path(temp)
            helper = fixture_file(root / "gamepad", b"\x7fELF\x02\x01" + bytes(12) + struct.pack("<H", 62))
            bundle = root / "linux.tar.gz"
            with self.assertRaises(ValueError):
                packager.package("linux-arm64", bundle, frame_gamepad=helper)
            packager.package("linux-x64", bundle, frame_gamepad=helper)
            prefix = "ugevr/bin/steam-frame-gamepad/"
            with tarfile.open(bundle) as archive:
                self.assertEqual(archive.getmember(prefix + "ugevr-frame-gamepad").mode, 0o755)
                actions = json.load(archive.extractfile(prefix + "actions.json"))
                binding = actions["default_bindings"][0]
                self.assertEqual(binding["controller_type"], "frame_controller")
                frame = json.load(archive.extractfile(prefix + binding["binding_url"]))
                sources = frame["bindings"]["/actions/game"]["sources"]
                outputs = {item["output"] for source in sources for item in source["inputs"].values()}
                self.assertEqual(outputs, {action["name"] for action in actions["actions"]})
                for direction in ("up", "down", "left", "right"):
                    path = "/user/hand/left/input/dpad_" + direction
                    pad = next(source for source in sources if source["path"] == path)
                    self.assertEqual(pad["inputs"]["click"]["output"], "/actions/game/in/dpad_" + direction)

    def test_archive_layout_integrity_and_determinism(self):
        def fixture_publish(project, rid, self_contained, output):
            fixture_file(output / f"{project}.dll", f"{project} {rid}".encode())
            if self_contained:
                fixture_file(output / project, f"native host {rid}".encode())
                fixture_file(output / "libcoreclr.so", rid.encode())

        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            payload = root / "windows payload"
            for name in packager.WINDOWS_FILES:
                fixture_file(payload / name, name.encode())
            notice = fixture_file(root / "dotnet-notice", b"Runtime notices")
            with patch.object(packager, "publish", side_effect=fixture_publish) as publish, \
                    patch.object(packager, "runtime_notices", return_value={"vendor/dotnet-LICENSE.TXT": notice}):
                for rid in packager.ELF_MACHINES:
                    for self_contained in (False, True):
                        with self.subTest(rid=rid, self_contained=self_contained):
                            first, second = (root / name for name in ("first.tar.gz", "second.tar.gz"))
                            packager.package(rid, first, self_contained, payload)
                            for path in payload.rglob("*.dll"):
                                os.utime(path, (100, 100))
                            packager.package(rid, second, self_contained, payload)
                            self.assertEqual(first.read_bytes(), second.read_bytes())
                            self.assertEqual(first.read_bytes()[4:8], b"\0" * 4)
                            for call, project in zip(publish.call_args_list[-2:], packager.PROJECTS, strict=True):
                                self.assertEqual(call.args[:3], (project, rid, self_contained))
                            with tarfile.open(first) as archive:
                                self.check_archive(archive, rid, self_contained)

    def check_archive(self, archive, rid, self_contained):
        def read(name):
            with archive.extractfile("ugevr/" + name) as source:
                return source.read()

        names = [
            *packager.DOCUMENTS, packager.LAUNCHER, packager.STEAMOS_APP_LAUNCHER,
            packager.STEAMOS_INSTALLER, packager.STEAMOS_ICON, "manifest.json",
            "UGEVR.Controller", "UGEVR.Frontend", "UGEVR.Controller.dll", "UGEVR.Frontend.dll",
            *("payload/" + name for name in packager.WINDOWS_FILES),
        ]
        if self_contained:
            names += ["libcoreclr.so", "vendor/dotnet-LICENSE.TXT", packager.NATIVE_FRONTEND, "bin/dotnet"]
        self.assertEqual(archive.getnames(), sorted("ugevr/" + name for name in names))
        for script_name in (packager.LAUNCHER, packager.STEAMOS_APP_LAUNCHER, packager.STEAMOS_INSTALLER):
            member = archive.getmember("ugevr/" + script_name)
            self.assertEqual(member.mode, 0o755)
            body = read(script_name)
            self.assertTrue(body.startswith(b"#!/bin/sh\n"))
            self.assertNotIn(b"\r", body)
        self.assertEqual(archive.getmember("ugevr/" + packager.STEAMOS_ICON).mode, 0o644)
        self.assertEqual(archive.getmember("ugevr/UGEVR.Frontend").mode, 0o755)
        if self_contained:
            for name in (packager.NATIVE_FRONTEND, "bin/dotnet"):
                self.assertEqual(archive.getmember("ugevr/" + name).mode, 0o755)
        for member in archive:
            self.assertTrue(member.isfile())
            self.assertEqual((member.uid, member.gid, member.mtime), (0, 0, 946684800))
        manifest = json.loads(read("manifest.json"))
        self.assertEqual(manifest["rid"], rid)
        self.assertEqual(manifest["self_contained"], self_contained)
        self.assertEqual(manifest["files"], {
            name: hashlib.sha256(read(name)).hexdigest() for name in names if name != "manifest.json"
        })

    def test_posix_launchers_forward_arguments_and_exit_status(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp) / "install with a ' quote"
            wrapper = fixture_file(root / packager.LAUNCHER, packager.STEAM_LAUNCHER)
            frontend = fixture_file(root / "UGEVR.Frontend", packager.SELF_CONTAINED_FRONTEND)
            native = fixture_file(root / packager.NATIVE_FRONTEND, (
                packager.SHELL_HEADER + 'exec dotnet "$script_dir/UGEVR.Controller.dll" "$@"\n'
            ).encode())
            dotnet = fixture_file(root / "bin/dotnet", packager.CONTROLLER_DOTNET)
            controller = fixture_file(root / "UGEVR.Controller", b'#!/bin/sh\nprintf "%s\\n" "$@"\nexit 43\n')
            for executable in (controller, native, dotnet):
                executable.chmod(0o755)
            arguments = ["--compat-data", "$prefix; 'quoted'", "--", "Game With Spaces", "", "literal *"]
            shells = [shutil.which(name) for name in ("sh", "bash")]
            if os.name == "nt" and not shells[0]:
                git_dir = Path(subprocess.check_output(["git", "--exec-path"], text=True).strip()).parents[2]
                shells = [git_dir / f"usr/bin/{name}.exe" for name in ("sh", "bash")]
                shells = [shell if shell.is_file() else None for shell in shells]
            if not any(shells):
                self.skipTest("No POSIX shell is installed")
            for shell in filter(None, shells):
                with self.subTest(shell=shell):
                    env = dict(os.environ, PATH=str(Path(shell).parent) + os.pathsep + os.environ["PATH"])
                    result = subprocess.run(
                        [shell, wrapper.as_posix(), *arguments], capture_output=True, text=True, env=env,
                    )
                    self.assertEqual(result.returncode, 43, result.stderr)
                    self.assertEqual(result.stdout.splitlines(), ["linux-proton", "steam-launch", *arguments])
                    result = subprocess.run(
                        [shell, frontend.as_posix(), *arguments], capture_output=True, text=True, env=env,
                    )
                    self.assertEqual(result.returncode, 43, result.stderr)
                    self.assertEqual(result.stdout.splitlines(), arguments)


class LaunchOptionsCli(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.controller_dir = tempfile.TemporaryDirectory()
        cls.addClassCleanup(cls.controller_dir.cleanup)
        cls.output = Path(cls.controller_dir.name)
        subprocess.run(
            ["dotnet", "build", "controller/UGEVR.Controller", "-c", "Release", "-o", str(cls.output)],
            cwd=packager.REPO, check=True, capture_output=True,
        )

    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name) / "Steam spaces ' and $(literal)"
        self.env = dict(os.environ, XDG_CONFIG_HOME=str(self.root / "xdg"))
        self.env.pop("XR_RUNTIME_JSON", None)
        self.env.pop("STEAM_COMPAT_MOUNTS", None)
        self.env.pop("PRESSURE_VESSEL_FILESYSTEMS_RO", None)
        self.env["WINEDLLOVERRIDES"] = "unrelated=b"
        self.env["VK_DRIVER_FILES"] = str(fixture_file(self.root / "icd.json"))
        common = self.root / "steamapps/common"
        for architecture, proton_name, runtime_name in (
            ("x64", "Proton 9.0", "SteamLinuxRuntime_sniper"),
            ("arm64", "Proton 11.0 (ARM64)", "SteamLinuxRuntime_4-arm64"),
        ):
            proton = common / proton_name
            for name in (
                "proton", "files/lib64/wine/dxvk/d3d11.dll", "files/lib64/wine/dxvk/dxgi.dll",
                "files/lib/wine/dxvk/d3d11.dll", "files/lib/wine/dxvk/dxgi.dll",
                "files/lib64/wine/x86_64-windows/vrclient_x64.dll",
                "files/lib/wine/i386-windows/vrclient.dll",
            ):
                fixture_file(proton / name)
            if architecture == "arm64":
                (proton / "files/bin-arm64").mkdir()
            else:
                for name in (
                    "files/bin/wine64", "files/lib64/wine/vkd3d-proton/d3d12.dll",
                    "files/lib64/wine/vkd3d-proton/d3d12core.dll", "files/lib64/wine/x86_64-windows/wineopenxr.dll",
                    "files/lib/wine/vkd3d-proton/d3d12.dll", "files/lib/wine/vkd3d-proton/d3d12core.dll",
                ):
                    fixture_file(proton / name)
            fixture_file(common / runtime_name / "_v2-entry-point")
        self.compositor = fixture_file(common / "SteamVR/bin/linux64/vrcompositor")
        self.prefix_registry = fixture_file(self.root / "steamapps/compatdata/383870/pfx/system.reg", b"#arch=win64\n")
        self.loader = fixture_file(self.root / "loader/openxr_loader.dll", pe_loader())
        fixture_file(self.root / "xr/libopenxr_monado.so")
        self.manifest = fixture_file(
            self.root / "xr/monado.json", b'{"runtime":{"library_path":"./libopenxr_monado.so"}}',
        )

    def cli(self, *args, arch="x64"):
        return subprocess.run(
            ["dotnet", str(self.output / "UGEVR.Controller.dll"), "linux-proton", "launch-options",
             "--steam-root", str(self.root), "--steam-app-id", "383870", "--host-arch", arch, *args],
            capture_output=True, text=True, env=self.env,
        )

    def options(self, *args, arch="x64"):
        text = self.cli(*args, arch=arch)
        self.assertEqual(text.returncode, 0, text.stderr)
        json_result = self.cli(*args, "--format", "json", arch=arch)
        self.assertEqual(json_result.returncode, 0, json_result.stderr)
        report = json.loads(json_result.stdout)
        line = text.stdout.strip()
        self.assertTrue(report["ready"])
        self.assertEqual(report["launch_options"], line)
        self.assertEqual(line.count("%command%"), 1)
        self.assertEqual(report["preflight"]["prefix"]["architecture"], "win64")
        return shlex.split(line), report["preflight"]

    def test_dxvk_openvr_on_x64(self):
        words, report = self.options()
        self.assertIn("WINEDLLOVERRIDES=unrelated=b;dxgi=n;d3d11=n;winhttp=n,b", words)
        self.assertIn(f"STEAM_COMPAT_DATA_PATH={self.prefix_registry.parents[1]}", words)
        self.assertEqual(words[-2:], ["%command%", "-force-d3d11"])
        self.assertEqual(report["steam_linux_runtime"]["kind"], "sniper")

    def test_vkd3d_openxr_on_x64(self):
        words, report = self.options(
            "--graphics-api", "d3d12", "--vr-runtime", "openxr", "--openxr-loader", str(self.loader),
            "--openxr-runtime-json", str(self.manifest), "--vkd3d-config", "dxr",
        )
        self.assertIn("WINEDLLOVERRIDES=unrelated=b;dxgi=n;d3d12=n;d3d12core=n;winhttp=n,b", words)
        self.assertIn(f"XR_RUNTIME_JSON={self.manifest}", words)
        self.assertIn(f"STEAM_COMPAT_MOUNTS={self.loader.parent}", words)
        self.assertIn(f"PRESSURE_VESSEL_FILESYSTEMS_RO={self.manifest.parent}", words)
        self.assertIn("VKD3D_CONFIG=dxr", words)
        self.assertEqual(words[-4:-1], ["%command%", "-force-d3d12", "-ugevrOpenXR"])
        self.assertTrue(words[-1].endswith(r"\loader\openxr_loader.dll"))
        self.assertEqual(report["vr_runtime"]["openxr"]["vendor"], "monado")

    def test_openvr_on_arm64_and_packaged_wrapper(self):
        words, report = self.options("--fex-tso-enabled", "false", arch="arm64")
        self.assertIn("STEAM_FEX_TSOENABLED=0", words)
        self.assertTrue(report["steam_linux_runtime"]["is_arm64"])
        self.assertTrue(report["proton"]["has_arm64_binaries"])

        wrapper = fixture_file(self.output / packager.LAUNCHER)
        try:
            words, _ = self.options("--fex-tso-enabled", "false", arch="arm64")
            self.assertEqual(words[0], str(wrapper))
            self.assertEqual(words[words.index("--compat-data") + 1], str(self.prefix_registry.parents[1]))
            self.assertEqual(words[words.index("--proton") + 1], report["proton"]["selected"])
            self.assertEqual(words[words.index("--fex-tso-enabled") + 1], "false")
            self.assertEqual(words[-2:], ["--", "%command%"])
        finally:
            wrapper.unlink()

    def test_refuses_unsafe_overrides_win32_prefix_and_missing_vr_runtime(self):
        self.env["WINEDLLOVERRIDES"] = "d3d11=b"
        self.prefix_registry.write_bytes(b"#arch=win32\n")
        self.compositor.unlink()
        text = self.cli()
        self.assertEqual(text.returncode, 2)
        self.assertEqual(text.stdout, "")
        self.assertIn("WINEDLLOVERRIDES", text.stderr)
        self.assertIn("64-bit", text.stderr)
        self.assertIn("SteamVR", text.stderr)
        result = self.cli("--format", "json")
        self.assertEqual(result.returncode, 2, result.stderr)
        report = json.loads(result.stdout)
        self.assertFalse(report["ready"])
        self.assertIsNone(report["launch_options"])
        self.assertEqual(set(report["preflight"]["blocking_issues"]), {
            "unsafe_winedlloverrides", "incompatible_32bit_prefix", "openvr_linux_compositor_missing",
        })

    def test_mono_x86_uses_doorstop_and_requires_openvr_d3d11(self):
        args = ("--backend", "mono", "--player-arch", "x86")
        words, report = self.options(*args)
        self.assertIn("WINEDLLOVERRIDES=unrelated=b;dxgi=n;d3d11=n;winhttp=n,b", words)
        self.assertNotIn("UGEVR_IL2CPP_STEREO=1", words)
        self.assertIn("UGEVR_HIDDEN_AREA_MESH=0", words)
        self.assertEqual(report["player"]["backend"], "mono")
        self.assertEqual(report["player"]["architecture"], "x86")
        for option, value in (("--graphics-api", "d3d12"), ("--vr-runtime", "openxr")):
            refusal = self.cli(*args, option, value, "--format", "json")
            self.assertEqual(refusal.returncode, 2, refusal.stderr)
            self.assertIn("mono_x86_requires_openvr_d3d11", json.loads(refusal.stdout)["preflight"]["blocking_issues"])
        self.env["WINEDLLOVERRIDES"] = "vrclient="
        self.assertEqual(self.cli(*args).returncode, 2)

    def test_il2cpp_x86_and_x64_launch_options(self):
        words, report = self.options("--backend", "il2cpp", "--player-arch", "x86")
        self.assertIn("WINEDLLOVERRIDES=unrelated=b;dxgi=n;d3d11=n;version=n,b", words)
        self.assertIn("UGEVR_IL2CPP_STEREO=1", words)
        self.assertIn("UGEVR_FRAME_STANDALONE=1", words)
        self.assertIn("UGEVR_VR_RUNTIME=openvr", words)
        self.assertEqual(words[-2:], ["%command%", "-force-d3d11"])
        self.assertEqual(report["player"]["backend"], "il2cpp")
        self.assertEqual(report["player"]["architecture"], "x86")

        xr_words, xr_report = self.options(
            "--backend", "il2cpp", "--graphics-api", "d3d12", "--vr-runtime", "openxr",
            "--openxr-loader", str(self.loader), "--openxr-runtime-json", str(self.manifest),
        )
        self.assertIn("WINEDLLOVERRIDES=unrelated=b;dxgi=n;d3d12=n;d3d12core=n;version=n,b", xr_words)
        self.assertIn("UGEVR_IL2CPP_STEREO=1", xr_words)
        self.assertIn("UGEVR_VR_RUNTIME=openxr", xr_words)
        self.assertTrue(any(w.startswith("UGEVR_OPENXR_LOADER=") and w.endswith(r"\loader\openxr_loader.dll") for w in xr_words))
        self.assertEqual(xr_words[-2:], ["%command%", "-force-d3d12"])
        self.assertEqual(xr_report["player"]["backend"], "il2cpp")

    def test_package_bundles_optional_player_payloads(self):
        def fixture_publish(project, rid, self_contained, output):
            fixture_file(output / f"{project}.dll", f"{project} {rid}".encode())

        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            release = root / "release"
            for name in packager.WINDOWS_FILES:
                fixture_file(release / "payload" / name, name.encode())
                fixture_file(release / "payload-x86" / name, name.encode())
            for folder in ("payload-il2cpp", "payload-il2cpp-x86"):
                for name in packager.IL2CPP_FILES:
                    fixture_file(release / folder / name, f"{folder}/{name}".encode())
            archive_path = root / "bundle.tar.gz"
            with patch.object(packager, "publish", side_effect=fixture_publish):
                packager.package("linux-x64", archive_path, False, release)
            with tarfile.open(archive_path) as archive:
                names = set(archive.getnames())
                for name in packager.WINDOWS_FILES:
                    self.assertIn(f"ugevr/payload-x86/{name}", names)
                for folder in ("payload-il2cpp", "payload-il2cpp-x86"):
                    for name in packager.IL2CPP_FILES:
                        self.assertIn(f"ugevr/{folder}/{name}", names)


def pe_with_exports(x64, is_dll, exports):
    image = bytearray(0x1000)
    image[:2] = b"MZ"
    pe_off = 0x80
    struct.pack_into("<I", image, 60, pe_off)
    machine = 0x8664 if x64 else 0x014C
    opt_size = 240 if x64 else 224
    chars = 0x2002 if is_dll else 0x0002
    struct.pack_into("<4sHH12xHH", image, pe_off, b"PE\0\0", machine, 1, opt_size, chars)
    opt = pe_off + 24
    struct.pack_into("<H", image, opt, 0x20B if x64 else 0x10B)
    struct.pack_into("<II", image, opt + 32, 0x1000, 0x200)
    struct.pack_into("<II", image, opt + 56, 0x2000, 0x200)
    struct.pack_into("<I", image, opt + (108 if x64 else 92), 16)
    sec = opt + opt_size
    struct.pack_into("<8sIIII", image, sec, b".text", 0x0E00, 0x1000, 0x0E00, 0x200)
    if exports:
        file_base, rva_base = 0x200, 0x1000
        data_dir = opt + (112 if x64 else 96)
        struct.pack_into("<II", image, data_dir, rva_base, 0x0C00)
        funcs_rva = rva_base + 40
        names_rva = funcs_rva + 4 * len(exports)
        ords_rva = names_rva + 4 * len(exports)
        strings_rva = ords_rva + 2 * len(exports)
        code_rva = rva_base + 0xD00
        struct.pack_into("<IIIIII", image, file_base + 16, 1, len(exports), len(exports), funcs_rva, names_rva, ords_rva)
        cursor = strings_rva
        for idx, name in enumerate(exports):
            struct.pack_into("<I", image, file_base + (funcs_rva - rva_base) + idx * 4, code_rva + idx)
            struct.pack_into("<I", image, file_base + (names_rva - rva_base) + idx * 4, cursor)
            struct.pack_into("<H", image, file_base + (ords_rva - rva_base) + idx * 2, idx)
            raw = name.encode("ascii") + b"\0"
            image[file_base + (cursor - rva_base):file_base + (cursor - rva_base) + len(raw)] = raw
            cursor += len(raw)
    return bytes(image)


class DesktopAppTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.build_dir = tempfile.TemporaryDirectory()
        cls.addClassCleanup(cls.build_dir.cleanup)
        cls.output = Path(cls.build_dir.name)
        subprocess.run(
            ["dotnet", "build", "frontend/UGEVR.Frontend", "-c", "Release", "-o", str(cls.output)],
            cwd=packager.REPO, check=True, capture_output=True,
        )

    def test_steamos_app_end_to_end_library_steam_vr_profiles_and_shortcuts(self):
        import re
        import urllib.error
        import urllib.request

        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            steam = root / "steam"
            common = steam / "steamapps/common"
            proton = common / "Proton 9.0"
            for rel in (
                "proton", "files/bin/wine64",
                "files/lib64/wine/dxvk/d3d11.dll", "files/lib64/wine/dxvk/dxgi.dll",
                "files/lib/wine/dxvk/d3d11.dll", "files/lib/wine/dxvk/dxgi.dll",
                "files/lib64/wine/x86_64-windows/vrclient_x64.dll",
                "files/lib/wine/i386-windows/vrclient.dll",
            ):
                fixture_file(proton / rel)
            fixture_file(common / "SteamLinuxRuntime_sniper/_v2-entry-point")
            fixture_file(common / "SteamVR/bin/linux64/vrcompositor")
            fixture_file(steam / "steamapps/compatdata/420001/pfx/system.reg", b"#arch=win64\n")
            fixture_file(steam / "appcache/librarycache/420001_library_600x900.jpg", b"\xff\xd8\xff\xc0\x00\x08\x08\x00\x5a\x00\x3c\x01\xff\xda")

            game_dir = common / "SampleIl2Cpp32"
            fixture_file(game_dir / "SampleIl2Cpp32.exe", pe_with_exports(False, False, []))
            fixture_file(game_dir / "UnityPlayer.dll", pe_with_exports(False, True, []))
            fixture_file(game_dir / "GameAssembly.dll", pe_with_exports(False, True, [
                "il2cpp_domain_get", "il2cpp_runtime_invoke", "il2cpp_resolve_icall",
                "il2cpp_object_new", "il2cpp_gchandle_new", "il2cpp_gchandle_free",
            ]))
            fixture_file(
                game_dir / "SampleIl2Cpp32_Data/il2cpp_data/Metadata/global-metadata.dat",
                struct.pack("<II8x", 0xFAB11BAF, 31),
            )
            fixture_file(steam / "steamapps/appmanifest_420001.acf", (
                '"AppState"\n{\n\t"appid"\t\t"420001"\n\t"name"\t\t"Sample IL2CPP 32"\n'
                '\t"StateFlags"\t\t"4"\n\t"installdir"\t\t"SampleIl2Cpp32"\n}\n'
            ).encode())
            localconfig = fixture_file(steam / "userdata/12345/config/localconfig.vdf", (
                '"UserLocalConfigStore"\n{\n\t"Software"\n\t{\n\t\t"Valve"\n\t\t{\n\t\t\t"Steam"\n\t\t\t{\n'
                '\t\t\t\t"apps"\n\t\t\t\t{\n\t\t\t\t\t"420001"\n\t\t\t\t\t{\n'
                '\t\t\t\t\t\t"LaunchOptions"\t\t"MANGOHUD=1 %command%"\n\t\t\t\t\t}\n'
                '\t\t\t\t}\n\t\t\t}\n\t\t}\n\t}\n}\n'
            ).encode())

            payload_root = root / "bundle"
            x86_payload = payload_root / "payload-il2cpp-x86"
            fixture_file(x86_payload / "version.dll", pe_with_exports(False, True, ["UgevrIl2CppProxy"]))
            fixture_file(x86_payload / "UGEVR/UgevrIl2CppPlayer.dll", pe_with_exports(False, True, ["UgevrIl2CppTick"]))
            fixture_file(x86_payload / "UGEVR/UgevrIl2CppStereoRuntime.dll", pe_with_exports(False, True, ["UgevrIl2Cpp_RenderStereoFrame"]))
            fixture_file(x86_payload / "UGEVR/openvr_api.dll", pe_with_exports(False, True, ["VR_InitInternal"]))
            fixture_file(x86_payload / "UgevrUnityD3D12.dll", pe_with_exports(False, True, ["UnityPluginLoad", "UgevrD3D12Status"]))

            icd = fixture_file(root / "icd.json", b"{}")
            data_root = root / "data"
            env = dict(os.environ, VK_DRIVER_FILES=str(icd), UGEVR_FRONTEND_HOME=str(data_root / "Frontend"))
            env.pop("WINEDLLOVERRIDES", None)

            proc = subprocess.Popen(
                ["dotnet", str(self.output / "UGEVR.Frontend.dll"), "steamos-app",
                 "--no-open", "--port", "0", "--steam-root", str(steam),
                 "--data-root", str(data_root), "--payload-root", str(payload_root), "--host-arch", "x64"],
                stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True, env=env,
            )
            try:
                line = proc.stdout.readline().strip()
                match = re.search(r"(http://127\.0\.0\.1:\d+)/\?token=([0-9a-f]+)", line)
                self.assertIsNotNone(match, f"Unexpected startup output: {line}")
                base_url, token = match.group(1), match.group(2)

                def call(method, path, payload=None, tok=token, extra_headers=None):
                    headers = {}
                    if tok is not None:
                        headers["X-UGEVR-Token"] = tok
                    data = None
                    if payload is not None:
                        headers["Content-Type"] = "application/json"
                        data = json.dumps(payload).encode()
                    if extra_headers:
                        headers.update(extra_headers)
                    req = urllib.request.Request(base_url + path, data=data, headers=headers, method=method)
                    with urllib.request.urlopen(req, timeout=10) as resp:
                        return resp.status, resp.read()

                # Auth & origin checks
                with self.assertRaises(urllib.error.HTTPError) as ctx:
                    call("GET", "/api/library", tok=None)
                self.assertEqual(ctx.exception.code, 403)
                with self.assertRaises(urllib.error.HTTPError) as ctx:
                    call("POST", "/api/steam/enable", {"game_id": "steam:420001"}, extra_headers={"Origin": "https://evil.example"})
                self.assertEqual(ctx.exception.code, 403)

                # UI HTML, SVG icon, library discovery, and Steam artwork
                code, html = call("GET", f"/?token={token}", tok=None)
                self.assertEqual(code, 200)
                self.assertIn(b"UGEVR", html)
                code, svg = call("GET", "/icon.svg", tok=None)
                self.assertEqual(code, 200)
                self.assertIn(b"<svg", svg)

                _, raw_lib = call("GET", "/api/library")
                lib = json.loads(raw_lib)
                self.assertEqual(len(lib["games"]), 1)
                self.assertEqual(lib["games"][0]["game_id"], "steam:420001")
                self.assertTrue(lib["games"][0]["has_artwork"])
                self.assertTrue(lib["available_payloads"]["il2cpp_x86"])

                _, art = call("GET", "/api/artwork/420001")
                self.assertEqual(art, b"\xff\xd8\xff\xc0\x00\x08\x08\x00\x5a\x00\x3c\x01\xff\xda")

                # Inspect x86 IL2CPP game
                _, raw_insp = call("GET", "/api/game/steam:420001/inspect?vr_runtime=openvr&graphics_api=d3d11")
                insp = json.loads(raw_insp)
                self.assertTrue(insp["preflight_ready"])
                self.assertEqual(insp["player"]["backend"], "il2cpp")
                self.assertEqual(insp["player"]["architecture"], "x86")
                self.assertEqual(insp["payload_folder"], "payload-il2cpp-x86")
                self.assertIn("version=n,b", insp["launch_options_preview"])

                # One-click Enable VR in Steam (deploys x86 payload + updates localconfig.vdf + boot.config)
                _, raw_en = call("POST", "/api/steam/enable", {
                    "game_id": "steam:420001", "vr_runtime": "openvr", "graphics_api": "d3d11",
                })
                en = json.loads(raw_en)
                self.assertTrue(en["enabled"])
                self.assertTrue(en["wrote_steam_config"])
                self.assertTrue((game_dir / "version.dll").is_file())
                self.assertTrue((game_dir / "UGEVR/UgevrIl2CppPlayer.dll").is_file())
                self.assertTrue((game_dir / "SampleIl2Cpp32_Data/Plugins/x86/UgevrUnityD3D12.dll").is_file())
                self.assertIn("xrsdk-pre-init-library=UgevrUnityD3D12", (game_dir / "SampleIl2Cpp32_Data/boot.config").read_text())
                self.assertTrue((localconfig.parent / "localconfig.vdf.ugevr.bak").is_file())
                vdf_after = localconfig.read_text()
                self.assertIn("UGEVR_IL2CPP_STEREO", vdf_after)
                self.assertIn("version=n,b", vdf_after)

                # Profile edit & reset
                _, raw_prof = call("POST", "/api/profile/steam:420001", {
                    "setting": "Rendering.RenderScale", "value": "0.85", "reset": False,
                })
                self.assertEqual(json.loads(raw_prof)["value"], "0.85")
                _, raw_reset = call("POST", "/api/profile/steam:420001", {
                    "setting": "Rendering.RenderScale", "reset": True,
                })
                self.assertTrue(json.loads(raw_reset)["saved"])

                # Add UGEVR to Steam Gaming Mode (shortcuts.vdf)
                _, raw_sc = call("POST", "/api/steam/register-app", {})
                self.assertTrue(json.loads(raw_sc)["added"])
                shortcuts_bytes = (steam / "userdata/12345/config/shortcuts.vdf").read_bytes()
                self.assertIn(b"UGEVR\x00", shortcuts_bytes)

                # One-click Remove VR from Steam (restores vanilla game dir & previous LaunchOptions)
                _, raw_dis = call("POST", "/api/steam/disable", {"game_id": "steam:420001"})
                dis = json.loads(raw_dis)
                self.assertFalse(dis["enabled"])
                self.assertTrue(dis["restored_steam_config"])
                self.assertFalse((game_dir / "version.dll").exists())
                self.assertFalse((game_dir / "UGEVR").exists())
                self.assertIn("MANGOHUD=1 %command%", localconfig.read_text())

                # Clean quit
                call("POST", "/api/quit", {})
                self.assertEqual(proc.wait(timeout=10), 0)
            finally:
                if proc.poll() is None:
                    proc.terminate()
                    proc.wait(timeout=5)
                if proc.stdout:
                    proc.stdout.close()
                if proc.stderr:
                    proc.stderr.close()


if __name__ == "__main__":
    unittest.main()
