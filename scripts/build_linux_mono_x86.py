"""Cross-build the Windows x86 Mono OpenVR/D3D11 payload on Linux."""

import argparse
from concurrent.futures import ThreadPoolExecutor
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import tempfile
from urllib.request import urlopen
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parents[1]
LOADER = "BepInEx_win_x86_5.4.23.5.zip"
LOADER_SHA256 = "37651c79e40d6f909572a4f461ac25350bb3ef8fe7fbd29f1aa8791a33b84c82"
CXX = "i686-w64-mingw32-g++-posix"
SOURCES = (
    "src/RenderBridge.cpp", "src/D3D11HiddenAreaDepth.cpp", "src/D3D11SpatialUpscaler.cpp",
    "src/OpenVrPoseHost.cpp", "sdk/host/PosePublisher.cpp", "src/NativeXInputFallback.cpp",
    "src/NativeRawInputFallback.cpp", "src/NativeUnityInputFallback.cpp",
    "src/UniversalNativeInputCoordinator.cpp", "src/UniversalNativeInputAbi.cpp",
)


def restore(path, url, digest):
    if path.exists():
        data = path.read_bytes()
    else:
        with urlopen(url, timeout=60) as response:
            data = response.read()
    if hashlib.sha256(data).hexdigest() != digest:
        raise ValueError(f"Unexpected SHA-256 for {path}")
    if not path.exists():
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(data)


def build(output):
    if output.is_symlink() or (output.exists() and not output.is_dir()):
        raise ValueError(f"Expected a payload directory: {output}")
    vendor = ROOT / "vendor"
    for entry in json.loads((vendor / "vr-sdk.json").read_text()):
        if entry["path"] in {"openvr.h", "openvr_api.cs", "win32/openvr_api.dll"}:
            restore(vendor / entry["path"], entry["source"], entry["sha256"])
    archive = ROOT / "downloads" / LOADER
    restore(archive, f"https://github.com/BepInEx/BepInEx/releases/download/v5.4.23.5/{LOADER}",
            LOADER_SHA256)
    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=output.parent) as temp:
        payload = Path(temp) / "payload-x86"
        with ZipFile(archive) as loader:
            for name in loader.namelist():
                if name.startswith("BepInEx/core/") or name in {
                    "winhttp.dll", "doorstop_config.ini", ".doorstop_version"
                }:
                    loader.extract(name, payload)
        # Only the managed references are shared with the x64 build.
        for name in ("BepInEx.dll", "0Harmony.dll"):
            relative = Path("BepInEx/core") / name
            reference = vendor / "BepInEx" / relative
            if reference.exists() and reference.read_bytes() != (payload / relative).read_bytes():
                raise ValueError(f"Unexpected BepInEx reference: {reference}")
            if not reference.exists():
                reference.parent.mkdir(parents=True, exist_ok=True)
                shutil.copyfile(payload / relative, reference)
        subprocess.run(["dotnet", "build", "src/UnityVRInjector.csproj", "-c", "Release",
                        "--no-incremental", "-p:DebugType=none", "-p:EnableSourceLink=false",
                        f"-p:PathMap={ROOT}=/_/ugevr"], cwd=ROOT, check=True)
        plugin = payload / "BepInEx/plugins/UnityVRInjector"
        plugin.mkdir(parents=True)
        shutil.copy(ROOT / "src/bin/Release/net35/UnityVRInjector.dll", plugin)
        config = payload / "BepInEx/config"
        config.mkdir()
        shutil.copy(ROOT / "scripts/templates/BepInEx-5.4.23.5.cfg", config / "BepInEx.cfg")
        shutil.copy(vendor / "win32/openvr_api.dll", payload)

        def compile_source(source):
            obj = Path(temp) / (Path(source).stem + ".o")
            subprocess.run([CXX, "-c", "-O2", "-std=c++20", "-DNOMINMAX", "-Isdk/include",
                            "-Isdk/host", source, "-o", obj], cwd=ROOT, check=True)
            return obj

        with ThreadPoolExecutor(max_workers=4) as pool:
            objects = list(pool.map(compile_source, SOURCES))
        subprocess.run([CXX, "-shared", "-static", "-s", "-Wl,--kill-at,--no-insert-timestamp",
                        "-o", payload / "UnityVRRenderBridge.dll", *objects, payload / "openvr_api.dll",
                        "-lole32", "-lwindowscodecs", "-lxinput", "-ld3d11", "-ldxgi", "-luuid",
                        "-ld3dcompiler"], cwd=ROOT, check=True)
        if output.exists():
            # Never mix old native plugins or a different architecture into this bundle.
            for path in output.rglob("*"):
                if path.is_symlink() or not (payload / path.relative_to(output)).exists():
                    raise ValueError(f"Unexpected previous output: {path}")
        shutil.copytree(payload, output, dirs_exist_ok=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    build(args.output.absolute())
