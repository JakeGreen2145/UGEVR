"""Controlled 2019.4.31f1 Windows IL2CPP camera fixture. Default is offline."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile

HERE = Path(__file__).resolve().parent
ADAPTER = HERE.parents[1] / "adapters/Il2Cpp"
REVISION = "2019.4.31f1_bd5abf232a62"
PLUGIN = "UgevrCamera.dll"
EXE = "Il2CppCamera.exe"
PREFIX = "UGEVR_IL2CPP "
EXPECTED = [
    "startup=windows_x64_2019.4.31f1 native=callable late_attach=no render=no unload=no",
    "wrappers=camera_main,object_equality,world_pose aot=observed callback=LateUpdate",
    "cleanup=Ok",
    "verified=motion,replacement,destroyed,absent,scene,drain",
]


def require(condition, reason):
    if not condition:
        raise SystemExit(reason)


def digest(path):
    with path.open("rb") as f:
        return hashlib.file_digest(f, "sha256").hexdigest()


def inventory(folder):
    return {p.relative_to(folder).as_posix(): digest(p)
            for p in sorted(folder.rglob("*")) if p.is_file()}


def save(path, data):
    with path.open("x", encoding="utf-8") as out:
        json.dump(data, out, indent=2)


def verify(log):
    events = [line.split(PREFIX, 1)[1].strip() for line in log.splitlines()
              if line.startswith(PREFIX)]
    require(events == EXPECTED, f"Unexpected capability/lifetime evidence {events}")
    samples = [line.split() for line in log.splitlines() if line.startswith("UGEVR_SAMPLE ")]
    require(len(samples) == 8 and all(len(row) == 7 and row[1] == str(index)
            for index, row in enumerate(samples, 1)), "Incomplete callback trace")
    rows = [tuple(map(int, row[2:])) for row in samples]
    _, original, scene, _, _ = rows[0]
    _, replacement, _, _, _ = rows[2]
    _, final, next_scene, _, _ = rows[7]
    require(original and replacement and final and scene != next_scene, "Invalid camera or scene")
    moved = (1, original, scene, 0, 12)
    swapped = (2, replacement, scene, 0, 23)
    resumed = (3, original, scene, 0, 12)
    require(rows[:3] == [(1, original, scene, 0, 11), moved, swapped] and rows[5] == resumed,
            "Unexpected camera motion or replacement")
    require(rows[3:5] in ([(2, 0, 0, 1, 0), (2, 0, 0, 0, 0)],
                          [swapped, (2, 0, 0, 1, 0)]), "Invalid destruction gap")
    loaded = (4, final, next_scene, 1, 37)
    require(rows[6:] in ([resumed, loaded], [loaded, (4, final, next_scene, 0, 37)]),
            "Invalid scene transition")


def compile_offline(root, editor):
    data = editor.parent / "Data"
    managed = data / "Managed"
    refs = [managed / "UnityEditor.dll", managed / "UnityEngine/UnityEngine.CoreModule.dll",
            managed / "UnityEngine/UnityEngine.dll"]
    csc = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    version = subprocess.check_output([
        "powershell.exe", "-NoProfile", "-Command",
        "(Get-Item -LiteralPath $env:PROBE_EDITOR).VersionInfo.ProductVersion"],
        env=dict(os.environ, PROBE_EDITOR=str(editor)), text=True).strip()
    require(version == REVISION, f"Wrong editor revision {version}")
    vswhere = Path(os.environ["ProgramFiles(x86)"]) / "Microsoft Visual Studio/Installer/vswhere.exe"
    vs = subprocess.check_output([vswhere, "-latest", "-products", "*", "-requires",
                                  "Microsoft.VisualStudio.Component.VC.Tools.x86.x64",
                                  "-property", "installationPath"], text=True).strip()
    require(vs, "Missing MSVC x64 tools")
    dev = Path(vs) / "Common7/Tools/VsDevCmd.bat"
    lines = subprocess.check_output(
        'cmd.exe /d /c call "%PROBE_DEV%" -arch=x64 -host_arch=x64 >nul && set',
        env=dict(os.environ, PROBE_DEV=str(dev), PATH=str(vswhere.parent) + ";" + os.environ["PATH"]), text=True)
    env = dict(line.split("=", 1) for line in lines.splitlines() if "=" in line)
    cl = Path(env["VCToolsInstallDir"]) / "bin/Hostx64/x64/cl.exe"
    plugin = root / PLUGIN
    subprocess.run([cl, "/nologo", "/std:c++17", "/EHsc", "/MT", "/O2", "/W4", "/WX",
                    "/LD", ADAPTER / "Bridge.cpp", "/Fe:" + str(plugin)],
                   cwd=root, env=env, check=True)
    runtime = [ADAPTER / "StartupCamera.cs", HERE / "CameraScenario.cs"]
    builder = HERE / "BuildIl2Cpp.cs"
    common = [csc, "/nologo", "/warnaserror", "/platform:x64"]
    defines = "/define:UNITY_STANDALONE_WIN,ENABLE_IL2CPP"
    subprocess.run(common + [defines, "/target:library", "/out:Reference.dll",
                             *("/r:" + str(p) for p in refs[1:]), *runtime], cwd=root, check=True)
    subprocess.run(common + ["/define:UNITY_EDITOR", "/target:library", "/out:Editor.dll",
                             *("/r:" + str(p) for p in refs), *runtime, builder], cwd=root, check=True)
    subprocess.run(common + [defines, "/out:Offline.exe", *runtime, HERE / "Offline.cs"], cwd=root, check=True)
    isolated = root / "missing"
    isolated.mkdir()
    shutil.copy2(root / "Offline.exe", isolated)
    refusal = subprocess.check_output([isolated / "Offline.exe", "missing"], cwd=isolated, text=True)
    require("refusal=native_library" in refusal, "Missing library refusal")
    print(refusal, end="")
    for args in (["mismatch"], [], ["early"]):
        log = subprocess.check_output([root / "Offline.exe", *args], cwd=root, text=True)
        print(log, end="")
        if args == ["mismatch"]:
            require("refusal=version_or_platform" in log, "Missing version refusal")
        else:
            trace = log.replace("SIMULATED ", "")
            verify(trace)
            for invalid in (log, trace.replace("cleanup=Ok", "cleanup=Inactive"),
                            trace + PREFIX + "refusal=late", trace.replace("UGEVR_SAMPLE 3 ", "")):
                try:
                    verify(invalid)
                except SystemExit:
                    continue
                raise AssertionError("Verifier accepted invalid evidence")
    assets = root / "Assets"
    for path, sub in [(runtime[0], ""), (runtime[1], ""), (builder, "Editor"),
                      (ADAPTER / "link.xml", ""), (plugin, "Plugins/x86_64")]:
        dest = assets / sub
        dest.mkdir(parents=True, exist_ok=True)
        shutil.copy2(path, dest)
    (root / "Packages").mkdir()
    (root / "Packages/manifest.json").write_text('{"dependencies":{}}', encoding="ascii")
    (root / "ProjectSettings").mkdir()
    (root / "ProjectSettings/ProjectVersion.txt").write_text(
        "m_EditorVersion: 2019.4.31f1\n", encoding="ascii")
    inputs = [editor, *refs, cl, csc, ADAPTER / "Bridge.cpp", HERE / "Offline.cs", Path(__file__)]
    save(root / "inputs.json", dict(revision=version, sdk=env["WindowsSDKVersion"],
         compiler=env["VCToolsVersion"], files={str(p): digest(p) for p in inputs},
         assets=inventory(assets), packages=inventory(root / "Packages")))
    print("Offline callback and reference checks passed. IL2CPP execution unobserved.")


def build(root, editor):
    data = editor.parent / "Data"
    variation = data / "PlaybackEngines/windowsstandalonesupport/Variations/win64_nondevelopment_il2cpp"
    require((variation / "UnityPlayer.dll").is_file(), f"Missing IL2CPP variation {variation}")
    backend = data / "il2cpp"
    require((backend / "build/deploy/net471/il2cpp.exe").is_file(), "Missing IL2CPP compiler")
    save(root / "module.json", dict(variation=inventory(variation), backend=inventory(backend)))
    command = [editor, "-batchmode", "-nographics", "-quit", "-projectPath", root,
               "-buildTarget", "Win64", "-executeMethod", "BuildIl2Cpp.Build",
               "-logFile", root / "editor.log"]
    subprocess.run(command, cwd=root, timeout=1800, check=True)
    player = root / "Player"
    for name in (EXE, "GameAssembly.dll", "UnityPlayer.dll",
                 "Il2CppCamera_Data/il2cpp_data/Metadata/global-metadata.dat"):
        require((player / name).stat().st_size > 0, f"Missing {name}")
    plugins = list(player.rglob(PLUGIN))
    inputs = json.loads((root / "inputs.json").read_text())
    require(len(plugins) == 1 and digest(plugins[0]) == inputs["assets"]["Plugins/x86_64/" + PLUGIN],
            "Plugin mismatch")
    for name, expected in inputs["assets"].items():
        require(digest(root / "Assets" / name) == expected, f"Changed build input {name}")
    save(root / "build.json", dict(player=inventory(player), assets=inventory(root / "Assets"),
         arguments=list(map(str, command)),
         generated={str(p.relative_to(root)): digest(p) for p in (root / "Library").rglob("*.cpp")},
         packages=inventory(root / "Packages"),
         settings=inventory(root / "ProjectSettings"), inputs=digest(root / "inputs.json"),
         module=digest(root / "module.json"), editor_log=digest(root / "editor.log")))


def run(root):
    blob = (root / "build.json").read_bytes()
    build_hash = hashlib.sha256(blob).hexdigest()
    manifest = json.loads(blob)
    player = root / "Player"
    require(inventory(player) == manifest["player"], "Changed player contents")
    for key in ("inputs", "module"):
        require(digest(root / (key + ".json")) == manifest[key], "Changed provenance")
    evidence = Path(tempfile.mkdtemp(prefix="run-", dir=root))
    print(evidence, flush=True)
    log = evidence / "player.log"
    command = [player / EXE, "-batchmode", "-nographics", "-logFile", log]
    try:
        result = subprocess.run(command, cwd=player, timeout=60)
    except subprocess.TimeoutExpired:
        save(evidence / "run.json", dict(build=build_hash, timeout=True,
             arguments=list(map(str, command))))
        raise
    save(evidence / "run.json", dict(build=build_hash, exit=result.returncode,
         log=digest(log), arguments=[str(a) for a in result.args]))
    require(digest(root / "build.json") == build_hash, "Changed build manifest during run")
    verify(log.read_text(encoding="utf-8", errors="replace"))
    require(result.returncode == 0, "Player exit failed")
    print("Controlled IL2CPP scenario passed")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", nargs="?", choices=["offline", "build", "run"], default="offline")
    parser.add_argument("--root", type=Path)
    parser.add_argument("--editor", type=Path, default=Path(
        r"C:\Program Files\Unity\Hub\Editor\2019.4.31f1\Editor\Unity.exe"))
    args = parser.parse_args()
    if args.action == "run":
        require(args.root, "Specify trusted build directory with --root")
        run(args.root.resolve())
    else:
        if args.root:
            folder = args.root.resolve()
            folder.mkdir(parents=True)
        else:
            folder = Path(tempfile.mkdtemp(prefix="ugevr-il2cpp-"))
        print(folder, flush=True)
        compile_offline(folder, args.editor.resolve())
        if args.action == "build":
            build(folder, args.editor.resolve())
