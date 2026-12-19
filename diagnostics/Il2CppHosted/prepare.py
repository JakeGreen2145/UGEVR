"""Build or stage a hosted-camera probe. Never runs a Unity process."""
import argparse
import hashlib
import os
from pathlib import Path
import shutil
import subprocess
from zipfile import ZipFile

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
PLUGIN = ROOT / "adapters/Il2CppHosted/Plugin.cs"
FILES = {
    "loader.zip": (
        "https://builds.bepinex.dev/projects/bepinex_be/794/BepInEx-Unity.IL2CPP-win-x64-6.0.0-be.794%2B54792c7.zip",
        "0db23e255f957d8c8e1eb5fa4c3a02487b14b9440eb2864abf30e9ec76ca1f60"),
    "ref.zip": (
        "https://nuget.bepinex.dev/v3/package/il2cppinterop.referencelibs/1.0.0/il2cppinterop.referencelibs.1.0.0.nupkg",
        "cf268c538460180e540fe89fe4cfbfb7af38515f9d63b37f31bfa4b5e73bc899"),
    "UnityEngine.CoreModule.dll": (
        "https://raw.githubusercontent.com/BepInEx/BepInEx/54792c7/Runtimes/Unity/BepInEx.Unity.IL2CPP/lib/UnityEngine.CoreModule.dll",
        "4bcc37f551deec1d85256cb5941241724680fbe98a94b19b29ec6f92dc7720d6"),
    "unity.zip": (
        "https://unity.bepinex.dev/libraries/2019.4.31.zip",
        "4cffaed1e2de287abdf57585d74854d7d5b6f8b99a61270730f63169d862d739"),
}


def dependencies(cache, fetch):
    for name, (url, digest) in FILES.items():
        path = cache / name
        if fetch and not path.exists():
            cache.mkdir(parents=True, exist_ok=True)
            subprocess.run(["curl.exe", "-fsSL", url, "-o", path], check=True)
        if not path.is_file() or hashlib.sha256(path.read_bytes()).hexdigest() != digest:
            raise SystemExit(f"Missing or changed dependency: {path}")


def native(out):
    finder = Path(os.environ["ProgramFiles(x86)"]) / "Microsoft Visual Studio/Installer/vswhere.exe"
    vs = subprocess.check_output([finder, "-latest", "-products", "*", "-requires",
                                  "Microsoft.VisualStudio.Component.VC.Tools.x86.x64",
                                  "-property", "installationPath"], text=True).strip()
    if not vs:
        raise SystemExit("MSVC x64 required")
    dev = Path(vs) / "Common7/Tools/VsDevCmd.bat"
    lines = subprocess.check_output(
        'cmd.exe /d /c call "%HOST_DEV%" -arch=x64 -host_arch=x64 >nul && set',
        env=dict(os.environ, HOST_DEV=str(dev), PATH=str(finder.parent) + ";" + os.environ["PATH"]), text=True)
    env = dict(line.split("=", 1) for line in lines.splitlines() if "=" in line)
    cl = Path(env["VCToolsInstallDir"]) / "bin/Hostx64/x64/cl.exe"
    subprocess.run([cl, "/nologo", "/std:c++17", "/EHsc", "/MT", "/O2", "/W4", "/WX",
                    "/LD", ROOT / "adapters/Il2Cpp/Bridge.cpp", "/Fe:UgevrCamera.dll"],
                   cwd=out, env=env, check=True)


def build(out, cache):
    out.mkdir(parents=True)
    bundle = out / "bundle"
    with ZipFile(cache / "loader.zip") as archive:
        archive.extractall(bundle)
    with ZipFile(cache / "ref.zip") as archive:
        archive.extract("lib/net6.0/Il2Cppmscorlib.dll", out)
    bep = bundle / "BepInEx"
    (bep / "unity-libs").mkdir(exist_ok=True)
    shutil.copyfile(cache / "unity.zip", bep / "unity-libs/2019.4.31.zip")
    (bep / "config").mkdir(exist_ok=True)
    (bep / "config/BepInEx.cfg").write_text(
        "[IL2CPP]\nUnityBaseLibrariesSource = 2019.4.31.zip\n", encoding="ascii")
    plugins = bep / "plugins/HostedCamera"
    plugins.mkdir(parents=True)
    native(out)
    shutil.copyfile(out / "UgevrCamera.dll", plugins / "UgevrCamera.dll")
    sdk = subprocess.check_output(["dotnet", "--version"], text=True).strip()
    sdks = subprocess.check_output(["dotnet", "--list-sdks"], text=True).splitlines()
    base = next(line.split("[", 1)[1][:-1] for line in sdks if line.startswith(sdk + " ["))
    compiler = Path(base) / sdk / "Roslyn/bincore/csc.dll"
    # Use the loader's own CoreCLR assemblies to avoid framework unification.
    runtime = bundle / "dotnet"
    refs = [runtime / name for name in ("mscorlib.dll", "netstandard.dll", "System.Private.CoreLib.dll",
            "System.Runtime.dll", "System.Runtime.InteropServices.dll", "System.Runtime.InteropServices.RuntimeInformation.dll")]
    refs += [bep / "core" / name for name in ("BepInEx.Core.dll", "BepInEx.Unity.IL2CPP.dll",
                                              "Il2CppInterop.Runtime.dll")]
    refs += [cache / "UnityEngine.CoreModule.dll", out / "lib/net6.0/Il2Cppmscorlib.dll"]
    subprocess.run(["dotnet", compiler, "/nologo", "/nostdlib", "/target:library", "/platform:x64",
                    "/warnaserror", "/out:" + str(plugins / "Ugevr.Hosted.dll"),
                    *("/r:" + str(p) for p in refs), PLUGIN], check=True)


def x64(path):
    with path.open("rb") as f:
        if f.read(2) != b"MZ":
            return False
        f.seek(60)
        f.seek(int.from_bytes(f.read(4), "little"))
        return f.read(6) == b"PE\0\0\x64\x86"


def stage(player, out, cache):
    # Only a fresh sibling copy of the dedicated fixture, never an in-place install.
    if player.name != "Player" or out.parent != player.parent or out.exists():
        raise SystemExit("Require Player and a fresh sibling output")
    data = player / "HostedCamera_Data"
    required = [player / name for name in ("HostedCamera.exe", "UnityPlayer.dll", "GameAssembly.dll")]
    required += [data / "il2cpp_data/Metadata/global-metadata.dat", data / "globalgamemanagers"]
    if not all(p.is_file() for p in required) or b"2019.4.31f1\0" not in required[-1].read_bytes()[:256]:
        raise SystemExit("Expected Unity 2019.4.31f1 IL2CPP fixture")
    if not all(x64(p) for p in required[:3]) or not required[-2].stat().st_size:
        raise SystemExit("Expected x64 binaries and nonempty metadata")
    backup = "HostedCamera_BackUpThisFolder_ButDontShipItWithYourGame"
    allowed = {"HostedCamera.exe", "UnityPlayer.dll", "GameAssembly.dll", "HostedCamera_Data",
               "UnityCrashHandler64.exe", "UnityPlayer_WinPixEventRuntime.dll", backup}
    if (any(p.name not in allowed for p in player.iterdir()) or any(data.rglob("*.dll"))
            or any(p.is_symlink() or p.is_junction() for p in player.rglob("*"))):
        raise SystemExit("Unexpected player files or existing plugins")
    build_dir = out.parent / (out.name + "-build")
    build(build_dir, cache)
    shutil.copytree(player, out, ignore=shutil.ignore_patterns(backup))
    shutil.copytree(build_dir / "bundle", out, dirs_exist_ok=True)


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    parser.add_argument("--cache", type=Path, default=ROOT / "build/hosted-cache")
    parser.add_argument("--fetch", action="store_true")
    parser.add_argument("--player", type=Path)
    args = parser.parse_args(argv)
    cache = args.cache.resolve()
    player = args.player.resolve() if args.player else None
    if player and cache.is_relative_to(player):
        raise SystemExit("Dependency cache must be outside the pristine player")
    dependencies(cache, args.fetch)
    if player:
        stage(player, args.output.resolve(), cache)
    else:
        build(args.output.resolve(), cache)


if __name__ == "__main__":
    main()
