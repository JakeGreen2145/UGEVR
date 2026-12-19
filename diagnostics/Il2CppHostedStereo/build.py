"""Compile the hosted stereo plugin and the production host. No player launch or install."""
import argparse
import hashlib
import os
from pathlib import Path
import shutil
import subprocess
import sys
from zipfile import ZipFile

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
sys.path.insert(0, str(HERE.parent / "Il2CppHosted"))
import prepare
sys.path.pop(0)

SOURCES = """OpenXRStartup OpenXRBuiltInEyes OpenXRD3D11Scheduler OpenXRD3D11Host
OpenXRD3D11Handoff OpenXRStereo CameraOffset TrackingMath EyeProjection EngineCallbacks
CameraLifetime RenderActivity""".split()


def project(name, text):
    """Adapt delegate and disposal syntax only in the private build directory."""
    def replace(old, new, count=1):
        nonlocal text
        if text.count(old) != count:
            raise ValueError(f"Review {name} interop binding: {old}")
        text = text.replace(old, new)

    if name == "OpenXRD3D11Scheduler":
        replace("using (var commands = new CommandBuffer())\n                {",
                "using (var lease = new HostedCommands())\n                {\n"
                "                    var commands = lease.Buffer;", 2)
    elif name == "OpenXRBuiltInEyes":
        replace("Camera.CameraCallback check = delegate(Camera camera)",
                "Camera.CameraCallback check = new Action<Camera>(delegate(Camera camera)")
        replace("};\n            Camera.onPreRender += check;", "});\n            Camera.onPreRender += check;")
    elif name == "CameraLifetime":
        # Keep the exact converted IL2CPP delegate instances for removal.
        replace("readonly RenderActivity activity;", """readonly RenderActivity activity;
        readonly UnityEngine.Events.UnityAction<Scene, Scene> changed;
        readonly UnityEngine.Events.UnityAction<Scene> unloaded;""")
        replace("this.activity=activity;", """this.activity=activity;
            changed = new Action<Scene, Scene>(ActiveChanged);
            unloaded = new Action<Scene>(Unloaded);""")
        replace("+=ActiveChanged;", "+=changed;")
        replace("+=Unloaded;", "+=unloaded;")
        replace("-=ActiveChanged;", "-=changed;", 2)
        replace("-=Unloaded;", "-=unloaded;")
    return text


def compile_plugin(out, cache, interop=None, accepted_native=None, receiver=False):
    prepare.dependencies(cache, False)
    out.mkdir(parents=True)
    with ZipFile(cache / "loader.zip") as archive:
        archive.extractall(out / "loader")
    with ZipFile(cache / "ref.zip") as archive:
        archive.extract("lib/net6.0/Il2Cppmscorlib.dll", out)
    core = out / "loader/BepInEx/core"
    runtime = out / "loader/dotnet"
    refs = [runtime / name for name in ("mscorlib.dll", "netstandard.dll", "System.Private.CoreLib.dll",
            "System.Runtime.dll", "System.Runtime.InteropServices.dll", "System.Threading.Thread.dll",
            "System.Runtime.InteropServices.RuntimeInformation.dll", "System.Security.Cryptography.Algorithms.dll",
            "System.Security.Cryptography.Primitives.dll")]
    refs += [core / name for name in ("BepInEx.Core.dll", "BepInEx.Unity.IL2CPP.dll",
                                     "Il2CppInterop.Runtime.dll")]
    refs += [interop / "UnityEngine.CoreModule.dll" if interop else cache / "UnityEngine.CoreModule.dll",
             (interop or out / "lib/net6.0") / "Il2Cppmscorlib.dll"]
    for ref in refs[-2:]:
        print(ref, hashlib.sha256(ref.read_bytes()).hexdigest(), flush=True)
    sources = [ROOT / "adapters/Il2CppHostedStereo" / name for name in ("Plugin.cs", "RunTick.cs", "Completion.cs")]
    for name in SOURCES:
        source = ROOT / "src" / (name + ".cs")
        local = out / source.name
        local.write_text(project(name, source.read_text(encoding="utf-8-sig")), encoding="utf-8")
        sources.append(local)
    if receiver:
        sources.extend([ROOT / "controller/UGEVR.Controller/ChartWire.cs",
                        ROOT / "adapters/Il2CppHostedStereo/Receiver.cs",
                        ROOT / "adapters/Il2CppHostedStereo/Desktop.cs"])
        refs[0:0] = [runtime / name for name in ("System.IO.Pipes.dll", "System.Diagnostics.Process.dll",
                                               "System.Threading.dll", "System.ComponentModel.Primitives.dll")]
    sdk = subprocess.check_output(["dotnet", "--version"], text=True).strip()
    sdks = subprocess.check_output(["dotnet", "--list-sdks"], text=True).splitlines()
    base = next(line.split("[", 1)[1][:-1] for line in sdks if line.startswith(sdk + " ["))
    compiler = Path(base) / sdk / "Roslyn/bincore/csc.dll"
    plugin = out / "HostedStereo"
    plugin.mkdir()
    if accepted_native:
        # ca06681's accepted binaries are build-path sensitive. Never silently
        # substitute a freshly linked host for the controller's exact pins.
        for name, digest in {
            "UGEVR.OpenXR.dll": "725a6d4dd8a510a1ad50a4294a12badc87faf7cf94b81f900713d68ef21525cb",
            "openxr_loader.dll": "3aaa412e000eaff818c6a67fb013c015224408c387bf53473a4a3a25137a143e",
        }.items():
            data = (accepted_native / name).read_bytes()
            if hashlib.sha256(data).hexdigest() != digest:
                raise ValueError("Expected accepted ca06681 native binary: " + name)
            (plugin / name).write_bytes(data)
    else:
        native(out, plugin)
    pins = out / "Pins.cs"
    def sha(path):
        return hashlib.sha256(path.read_bytes()).hexdigest().upper()
    pins.write_text(f"""namespace Ugevr;
internal static class Pins
{{
    internal const string Loader = "{sha(plugin / 'openxr_loader.dll')}";
    internal const string Host = "{sha(plugin / 'UGEVR.OpenXR.dll')}";
    internal const string Core = "{sha(refs[-2])}";
    internal const string Corlib = "{sha(refs[-1])}";
}}
""", encoding="ascii")
    sources.append(pins)
    subprocess.run(["dotnet", compiler, "/nologo", "/nostdlib", "/target:library", "/platform:x64",
                    *(["/define:CHART_RECEIVER"] if receiver else []),
                    "/deterministic+", f"/pathmap:{out}=generated,{ROOT}=repo",
                    "/warnaserror", "/out:" + str(plugin / "Ugevr.HostedStereo.dll"),
                    *("/r:" + str(p) for p in refs), *sources], check=True)
    return plugin


def native(out, plugin):
    subprocess.run(["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command",
                    "$ErrorActionPreference='Stop'; $tools=& ./scripts/Resolve-BuildTools.ps1; "
                    "& ./scripts/Build-OpenXRD3D11Host.ps1 -Tools $tools -OutputDirectory $env:STEREO_HOST; "
                    "& ./scripts/Build-OpenXRProbeLoader.ps1 -OutputDirectory $env:STEREO_PROBE"],
                   cwd=ROOT, env=dict(os.environ, STEREO_HOST=str(out / "host"),
                                     STEREO_PROBE=str(out / "probe")), check=True, timeout=180)
    for path in (out / "host/UGEVR.OpenXR.dll", out / "probe/openxr_loader.dll"):
        shutil.copyfile(path, plugin / path.name)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    parser.add_argument("--cache", type=Path, default=ROOT / "build/hosted-cache")
    parser.add_argument("--interop", type=Path)
    parser.add_argument("--accepted-native", type=Path)
    parser.add_argument("--receiver", action="store_true")
    args = parser.parse_args()
    out = args.output.resolve()
    compile_plugin(out, args.cache.resolve(), args.interop, args.accepted_native, args.receiver)
