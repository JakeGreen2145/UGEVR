"""Offline checks for the Linux packages and Steam Launch Options CLI."""

import hashlib
import json
import os
from pathlib import Path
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
            *packager.DOCUMENTS, packager.LAUNCHER, "manifest.json",
            "UGEVR.Controller", "UGEVR.Frontend", "UGEVR.Controller.dll", "UGEVR.Frontend.dll",
            *("payload/" + name for name in packager.WINDOWS_FILES),
        ]
        if self_contained:
            names += ["libcoreclr.so", "vendor/dotnet-LICENSE.TXT", packager.NATIVE_FRONTEND, "bin/dotnet"]
        self.assertEqual(archive.getnames(), sorted("ugevr/" + name for name in names))
        launcher = archive.getmember("ugevr/" + packager.LAUNCHER)
        self.assertEqual(launcher.mode, 0o755)
        body = read(packager.LAUNCHER)
        self.assertTrue(body.startswith(b"#!/bin/sh\n"))
        self.assertNotIn(b"\r", body)
        self.assertEqual(archive.getmember("ugevr/UGEVR.Frontend").mode, 0o755)
        if self_contained:
            for name in (packager.NATIVE_FRONTEND, "bin/dotnet"):
                self.assertEqual(archive.getmember("ugevr/" + name).mode, 0o755)
        for member in archive:
            self.assertTrue(member.isfile())
            self.assertEqual((member.uid, member.gid, member.mtime), (0, 0, 0))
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

    def test_package_bundles_optional_il2cpp_payloads(self):
        def fixture_publish(project, rid, self_contained, output):
            fixture_file(output / f"{project}.dll", f"{project} {rid}".encode())

        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            release = root / "release"
            for name in packager.WINDOWS_FILES:
                fixture_file(release / "payload" / name, name.encode())
            for folder in ("payload-il2cpp", "payload-il2cpp-x86"):
                for name in packager.IL2CPP_FILES:
                    fixture_file(release / folder / name, f"{folder}/{name}".encode())
            archive_path = root / "bundle.tar.gz"
            with patch.object(packager, "publish", side_effect=fixture_publish):
                packager.package("linux-x64", archive_path, False, release)
            with tarfile.open(archive_path) as archive:
                names = set(archive.getnames())
                for folder in ("payload-il2cpp", "payload-il2cpp-x86"):
                    for name in packager.IL2CPP_FILES:
                        self.assertIn(f"ugevr/{folder}/{name}", names)


if __name__ == "__main__":
    unittest.main()
