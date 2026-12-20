"""Dedicated cooperative AOT stereo fixture. Default action never starts Unity."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile

HERE = Path(__file__).resolve().parent
REPO = HERE.parents[1]
sys.path.insert(0, str(HERE.parent / "UnityIl2Cpp"))
import probe as camera
from probe import require, digest, inventory, save

SOURCES = """OpenXRStartup OpenXRBuiltInEyes OpenXRD3D11Scheduler OpenXRD3D11Host
OpenXRD3D11Handoff OpenXRStereo CameraOffset TrackingMath EyeProjection EngineCallbacks
CameraLifetime RenderActivity""".split()
PLUGINS = (camera.PLUGIN, "UGEVR.OpenXR.dll", "openxr_loader.dll")
PREFIX = "AOT_STEREO "
CLEANUP = ("cleanup phase=Drained tick={tick} failedCall=none loaderError=0 failure=-2147483648 "
           "restart=None reason=0 outcome=Skipped finished={tick} color=0 space=0 session=0 instance=0")


SCENARIO = "camera-replacement-v1"
LOCAL = "local-change-v1"
STEADY = "steady-v1"
SCENE = "scene-unload-v1"
PRE_RENDER = "pre-render-v1"
MODES = {"replacement": SCENARIO, "local": LOCAL, "steady": STEADY, "scene": SCENE, "prerender": PRE_RENDER}


def pre_render_events(events):
    require(len(events) == 5, "Incomplete pre-render proof")
    ids, frames = [], []
    for index, step, observed, accepted in ((0, "filtered", 1, 0), (1, "accepted", 1, 1),
                                            (3, "silent", 0, 0), (4, "silent", 0, 0)):
        match = re.fullmatch(PREFIX + f"prerender={step} " +
                             r"camera=(-?[1-9][0-9]{0,9}) frame=(0|[1-9][0-9]{0,9}) " +
                             f"witness=1 observed={observed} accepted={accepted}", events[index])
        require(match, "Invalid pre-render event")
        camera_id, frame = map(int, match.groups())
        require(-2**31 <= camera_id < 2**31 and frame < 2**31, "Invalid Unity identity")
        ids.append(camera_id)
        frames.append(frame)
    require(events[2] == PREFIX + "prerender=unsubscribed" and ids[0] != ids[1] == ids[2] == ids[3]
            and frames == [frames[0], frames[0], frames[0] + 1, frames[0] + 2],
            "Pre-render identity or unsubscribe mismatch")
    return dict(target=ids[1], distractor=ids[0], frame=frames[0], silent_frames=frames[2:])


def verify(text, scenario=SCENARIO):
    require(scenario is None or scenario in MODES.values(), "Unknown stereo scenario")
    scene = scenario == SCENE
    replacement = scenario in (SCENARIO, SCENE)
    local = scenario == LOCAL
    lines = [s.strip() for s in text.splitlines()]
    require(not any(re.match(r"^(?:\S*Exception:|Shader error|SIMULATED )", s) for s in lines),
            "Exception or offline trace")
    require(not any("Shader Unsupported: 'Unlit/Color'" in s for s in lines), "Unlit/Color unsupported")
    trace = [s for s in lines if s.startswith((PREFIX, camera.PREFIX))]
    expected = [camera.PREFIX + camera.EXPECTED[0], PREFIX + "marker=Unlit/Color supported=yes",
                PREFIX + "bound=d3d11 pipeline=builtin",
                camera.PREFIX + camera.EXPECTED[1]]
    proof = {}
    if scenario == PRE_RENDER:
        events = trace[len(expected):len(expected) + 5]
        proof["pre_render"] = pre_render_events(events)
        expected.extend(events)
    expected.append(PREFIX + "scheduler=IssuePluginEventAndData,ExecuteCommandBuffer")
    for i in range(1, 9):
        if scene and i == 5:
            expected.extend([PREFIX + "scene=unloaded camera=absent old=invalid",
                             PREFIX + "scene=loaded camera=2 late=refused"])
        elif replacement and i == 5:
            expected.append(PREFIX + "replacement=2 stale=refused retired=restored")
        if local and i == 2:
            expected.append(PREFIX + "local=changed generation=2 frame=4 stale=refused")
        source = f" camera={2 if replacement and i > 4 else 1}" if scenario else ""
        shifted = local and i > 1
        period = i + int(shifted)
        expected.append(PREFIX + f"pair={i} generation={2 if shifted else 1} frame={period+1} "
                        f"time={period*11111111}{source} restored=yes")
    tick = 11 if local else 10
    expected.append(PREFIX + CLEANUP.format(tick=tick))
    if scene:
        expected.append(PREFIX + "scene=drained late=refused")
    if local:
        expected.append(PREFIX + "local=drained events=1 empty=1")
    expected.extend([PREFIX + f"submitted=8 valid=8 time={99999999 if local else 88888888} error=0",
                     camera.PREFIX + camera.EXPECTED[2]])
    for i, event in enumerate(expected):
        require(trace[i:i+1] == [event], f"Expected {event}, observed {trace[i:i+1]}")
    require(len(trace) == len(expected) + 1, "Missing or duplicate final receipt")
    match = re.fullmatch(r"AOT_STEREO restored=yes stopped=yes passes=(\d+)", trace[-1])
    minimum = 14 if scenario == PRE_RENDER else 12 if local or scene else 11
    require(match and minimum <= int(match[1]) <= 360, "Invalid restoration or pass count")
    return dict(pairs=8, passes=int(match[1]), tick=tick, restored=True, drained=True,
                replacement=replacement, local_change=local, scene_change=scene, **proof)


def prepare(root, editor, scenario=SCENARIO):
    require(scenario in MODES.values(), "Unknown stereo scenario")
    # Reuse the exact cooperative startup and native camera offline controls.
    camera.compile_offline(root, editor)
    assets = root / "Assets"
    (assets / "CameraScenario.cs").rename(root / "CameraScenario.cs")
    (assets / "Editor/BuildIl2Cpp.cs").rename(root / "CameraBuilder.cs")
    (root / "inputs.json").rename(root / "camera.json")
    for name in SOURCES:
        shutil.copy2(REPO / "src" / (name + ".cs"), assets)
    shutil.copy2(REPO / "adapters/Il2CppStereo/CooperativeStereo.cs", assets)
    shutil.copy2(HERE / "StereoScenario.cs", assets)
    shutil.copy2(HERE / "BuildIl2Cpp.cs", assets / "Editor")
    (root / "Packages/manifest.json").write_text(
        '{"dependencies":{"com.unity.modules.physics":"1.0.0"}}', encoding="ascii")
    managed = editor.parent / "Data/Managed"
    engine = managed / "UnityEngine"
    refs = [engine / ("UnityEngine" + suffix + ".dll") for suffix in ("", ".CoreModule", ".PhysicsModule")]
    csc = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    offline = root / "StereoOffline.exe"
    subprocess.run([csc, "/nologo", "/warnaserror", "/platform:x64", "/main:StereoOffline",
                    "/define:UNITY_STANDALONE_WIN,ENABLE_IL2CPP,STEREO_OFFLINE", "/out:" + str(offline),
                    assets / "StartupCamera.cs", assets / "CooperativeStereo.cs", assets / "StereoScenario.cs",
                    *(assets / (name + ".cs") for name in ("OpenXRStereo", "OpenXRD3D11Handoff",
                                                          "EyeProjection", "TrackingMath", "CameraOffset")),
                    camera.HERE / "CameraScenario.cs", camera.HERE / "Offline.cs", HERE / "StereoOffline.cs"],
                   cwd=root, check=True)
    for fault in ("initial", "before", "scene", "during", "destroyed", "pose", "republish", "disable", "stop",
                  "replace", "destroy-replace", "gap", "nested", "local", "unload", "prerender"):
        subprocess.run([offline, fault], cwd=root, check=True, timeout=10, stdout=subprocess.DEVNULL)
    print("Stereo thread, sample, camera replacement, scene unload, LOCAL origin, cancellation and drain controls passed.")
    for mode in ("Player", "Editor"):
        args = [csc, "/nologo", "/warnaserror", "/platform:x64", "/target:library",
                f"/out:Stereo{mode}.dll", *("/r:" + str(p) for p in refs), *sorted(assets.glob("*.cs"))]
        if mode == "Editor":
            args.extend(["/define:UNITY_EDITOR", "/r:" + str(managed / "UnityEditor.dll"),
                         assets / "Editor/BuildIl2Cpp.cs"])
        else:
            args.append("/define:UNITY_STANDALONE_WIN,ENABLE_IL2CPP")
        subprocess.run(args, cwd=root, check=True)
    subprocess.run(["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command",
                    "$ErrorActionPreference='Stop'; $tools=& ./scripts/Resolve-BuildTools.ps1; "
                    "& ./scripts/Build-OpenXRD3D11Host.ps1 -Tools $tools -OutputDirectory $env:STEREO_HOST; "
                    "& ./scripts/Build-OpenXRProbeLoader.ps1 -OutputDirectory $env:STEREO_LOADER"],
                   cwd=REPO, env=dict(os.environ, STEREO_HOST=str(root / "host"),
                                      STEREO_LOADER=str(root / "loader")), check=True, timeout=180)
    for folder, name in zip(("host", "loader"), PLUGINS[1:]):
        shutil.copy2(root / folder / name, assets / "Plugins/x86_64")
    inputs = json.loads((root / "camera.json").read_bytes())
    inputs.update(scenario=scenario, assets=inventory(assets), packages=inventory(root / "Packages"),
                  camera=digest(root / "camera.json"))
    sources = [Path(__file__), HERE / "StereoOffline.cs", camera.HERE / "CameraScenario.cs", *refs, REPO / "tests/native/OpenXRProbeLoader.cpp",
               *sorted((REPO / "src").glob("OpenXR*.cpp")), *sorted((REPO / "src").glob("OpenXR*.h")),
               *sorted((REPO / "vendor/openxr").glob("*.h")),
               REPO / "scripts/Build-OpenXRD3D11Host.ps1", REPO / "scripts/Build-OpenXRProbeLoader.ps1"]
    inputs["files"].update({str(p): digest(p) for p in sources})
    save(root / "inputs.json", inputs)
    print("Stereo player and editor references compiled, host and scripted loader staged.")


def editor_command(root, editor):
    return [str(editor), "-batchmode", "-force-d3d11", "-quit", "-projectPath", str(root),
            "-buildTarget", "Win64", "-executeMethod", "BuildIl2Cpp.Build",
            "-logFile", str(root / "editor.log")]


def check_graphics(args, log):
    require("-force-d3d11" in args and "-nographics" not in args, "Missing editor D3D11 request")
    require("NullGfxDevice:" not in log and "Direct3D:" in log and
            "Launched and connected shader compiler UnityShaderCompiler.exe" in log,
            "No D3D11 editor shader compilation")


def build(root, editor):
    # The non-rendering camera builder uses -nographics, which stripped every
    # pass in the first stereo build. Keep that command out of this fixture.
    data = editor.parent / "Data"
    variation = data / "PlaybackEngines/windowsstandalonesupport/Variations/win64_nondevelopment_il2cpp"
    backend = data / "il2cpp"
    compiler = data / "Tools/UnityShaderCompiler.exe"
    require((variation / "UnityPlayer.dll").is_file() and compiler.is_file() and
            (backend / "build/deploy/net471/il2cpp.exe").is_file(), "Missing IL2CPP or shader compiler")
    save(root / "module.json", dict(variation=inventory(variation), backend=inventory(backend),
                                    shader_compiler=digest(compiler)))
    args = editor_command(root, editor)
    subprocess.run(args, cwd=root, timeout=1800, check=True)
    save(root / "build.json", dict(player=inventory(root / "Player"), assets=inventory(root / "Assets"),
         arguments=args, packages=inventory(root / "Packages"), settings=inventory(root / "ProjectSettings"),
         inputs=digest(root / "inputs.json"), module=digest(root / "module.json"),
         editor_log=digest(root / "editor.log")))


def _inspect(root):
    blob = (root / "build.json").read_bytes()
    manifest = json.loads(blob)

    def checked(name, key):
        data = (root / name).read_bytes()
        require(hashlib.sha256(data).hexdigest() == manifest[key], "Changed " + key)
        return data

    inputs = json.loads(checked("inputs.json", "inputs"))
    module = json.loads(checked("module.json", "module"))
    require(inputs["camera"] == digest(root / "camera.json"), "Changed build provenance")
    player = root / "Player"
    check_graphics(manifest["arguments"], checked("editor.log", "editor_log").decode("utf-8", errors="replace"))
    require("StereoMarker.mat" in manifest["assets"] and "Stereo.unity" in manifest["assets"],
            "Missing serialized stereo marker")
    require(manifest["assets"] == inventory(root / "Assets"), "Changed scene or material")
    require(inputs["revision"] == camera.REVISION and "UnityPlayer.dll" in module["variation"] and
            "build/deploy/net471/il2cpp.exe" in module["backend"], "Missing AOT inputs")
    require(all(manifest["assets"].get(k) == v for k, v in inputs["assets"].items()),
            "Staged assets changed")
    files = inventory(player)
    for name in (camera.EXE, "GameAssembly.dll", "UnityPlayer.dll",
                 "Il2CppCamera_Data/il2cpp_data/Metadata/global-metadata.dat"):
        require(name in files and (player / name).stat().st_size > 0, "Missing AOT output " + name)
    require(files == manifest["player"], "Changed player")
    for name in PLUGINS:
        paths = [p for p in files if Path(p).name.lower() == name.lower()]
        expected = "Plugins/x86_64/" + name
        require(paths == ["Il2CppCamera_Data/" + expected] and
                files[paths[0]] == inputs["assets"][expected], "Plugin mismatch " + name)
    require(not any(Path(p).name.lower() in ("openvr_api.dll", "unityvrrenderbridge.dll",
            "winhttp.dll", "bepinex.dll") for p in files), "Unexpected runtime")
    require("scenario" not in inputs or inputs["scenario"] in MODES.values(), "Unknown stereo scenario")
    if inputs.get("scenario") == SCENE:
        require("Next.unity" in manifest["assets"], "Missing replacement scene")
    return hashlib.sha256(blob).hexdigest(), inputs.get("scenario")


def inspect(root):
    return _inspect(root)[0]


def command(root, evidence, scenario=SCENARIO):
    flags = {LOCAL: ["-ugevrLocalChange"], STEADY: ["-ugevrSteady"],
             SCENE: ["-ugevrSceneChange"], PRE_RENDER: ["-ugevrPreRender"]}.get(scenario, [])
    return [str(root / "Player" / camera.EXE), "-force-d3d11", "-screen-fullscreen", "0",
            "-screen-width", "640", "-screen-height", "480", "-logFile", str(evidence / "player.log"), *flags]


def replay(evidence):
    root = evidence.parent
    run = json.loads((evidence / "run.json").read_bytes())
    log = (evidence / "player.log").read_bytes()
    identity, scenario = _inspect(root)
    require(run["build"] == identity and run["arguments"] == command(root, evidence, scenario)
            and run["log"] == hashlib.sha256(log).hexdigest(), "Run association mismatch")
    result = verify(log.decode("utf-8", errors="replace"), scenario)
    require(type(run["exit"]) is int and run["exit"] == 0 and "timeout" not in run, "Player exit failed")
    return dict(result, build=run["build"], evidence=str(evidence))


def run(root):
    identity, scenario = _inspect(root)
    evidence = root / "run"
    evidence.mkdir()
    print(evidence, flush=True)
    args = command(root, evidence, scenario)
    require(identity == digest(root / "build.json"), "Changed build manifest before launch")
    try:
        result = subprocess.run(args, cwd=root / "Player", timeout=90)
    except subprocess.TimeoutExpired:
        save(evidence / "run.json", dict(build=identity, timeout=True, arguments=args))
        raise
    log = evidence / "player.log"
    save(evidence / "run.json", dict(build=identity, exit=result.returncode, arguments=args,
                                     log=digest(log) if log.is_file() else None))
    print(json.dumps(replay(evidence)))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", nargs="?", default="offline", choices=["offline", "build", "run", "replay"])
    parser.add_argument("--editor", type=Path)
    parser.add_argument("--root", type=Path)
    parser.add_argument("--scenario", choices=MODES, help="Select at preparation/build time only")
    options = parser.parse_args()
    if options.action in ("run", "replay"):
        require(not options.scenario, "Run and replay use the scenario from the verified build")
        require(options.root, "Specify a trusted build root")
        folder = options.root.resolve()
        if options.action == "run":
            run(folder)
        else:
            print(json.dumps(replay(folder / "run")))
    else:
        require(options.editor, "Specify --editor")
        folder = options.root.resolve() if options.root else Path(tempfile.mkdtemp(prefix="stereo-"))
        if options.root:
            folder.mkdir()
        print(folder, flush=True)
        prepare(folder, options.editor.resolve(), MODES[options.scenario or "replacement"])
        if options.action == "build":
            build(folder, options.editor.resolve())
            print(inspect(folder))
