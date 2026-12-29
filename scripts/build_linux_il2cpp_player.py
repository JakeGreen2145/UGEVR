"""Rebuild the Windows x64 IL2CPP player against a staged Proton payload.

Requires clang++ and Debian's g++-mingw-w64-x86-64-posix. Clang supports
the SEH guards used when reading Unity objects. Link the static C++ runtime
so Proton needs only the DLLs already shipped alongside the player.
"""

import argparse
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
import shutil
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
CXX = "x86_64-w64-mingw32-g++-posix"
SOURCES = (
    "Il2CppPlayer", "Il2CppRuntimeApi", "Il2CppCameraDiscovery",
    "Il2CppTransport", "Il2CppMotionInput", "Il2CppScreenUi",
    "UniversalNativeInputCoordinator", "NativeXInputFallback",
    "NativeRawInputFallback", "NativeUnityInputFallback",
)


def build(payload, output):
    compiler = Path(shutil.which(CXX) or CXX).absolute()
    sysroot = compiler.parent.parent
    lib = subprocess.check_output([compiler, "-print-file-name=libgcc.a"], text=True)
    headers = Path(lib.strip()).parent / "include/c++"
    target = "x86_64-w64-mingw32"
    dlls = [payload / "UGEVR" / name for name in ("UgevrIl2CppStereoRuntime.dll", "openvr_api.dll")]
    for path in [*dlls, headers]:
        if not path.exists():
            raise FileNotFoundError(path)
    output.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=output) as work:
        temp = Path(work)
        (temp / "Windows.h").write_text("#include <windows.h>\n")

        def compile_source(name):
            obj = temp / (name + ".o")
            subprocess.run([
                "clang++", "--target=x86_64-w64-windows-gnu", f"--sysroot={sysroot}",
                "-fms-extensions", "-std=c++17", "-O2", "-D_M_X64=100", "-DUNICODE", "-D_UNICODE",
                "-isystem", headers, "-isystem", headers / target, "-isystem", headers / "backward",
                "-I", temp, "-c", ROOT / "src" / (name + ".cpp"), "-o", obj,
            ], check=True)
            return obj

        with ThreadPoolExecutor(max_workers=4) as pool:
            objects = list(pool.map(compile_source, SOURCES))
        player = temp / "UgevrIl2CppPlayer.dll"
        subprocess.run([compiler, "-shared", "-static", "-s", "-Wl,--no-insert-timestamp",
                        *objects, *dlls, "-ladvapi32", "-lversion", "-o", player], check=True)
        player.replace(output / player.name)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("payload", type=Path, help="Existing payload-il2cpp directory")
    parser.add_argument("output", type=Path, help="Output directory for UgevrIl2CppPlayer.dll")
    args = parser.parse_args()
    build(args.payload, args.output)
