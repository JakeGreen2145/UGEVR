"""Run the explicitly authorized Unity v5 probe once, or replay captured evidence."""
import argparse
import json
from pathlib import Path
import re
import subprocess
import sys

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))
from UnityD3D12.observe import VERSION, digest, load, read_bound, require, save
from UnityV5Transport.receipt import verify_transport
from UnityV5Camera.receipt import SOURCES as CAMERA_SOURCES, verify_camera

PLUGIN = "Assets/Plugins/x86_64/UgevrV5Player.dll"
TRANSPORT = PLUGIN.replace("V5Player.dll", "V5Transport.dll")
EXE = "UnityV5PlayerProbe.exe"
PLAYER_PLUGIN = "UnityV5PlayerProbe_Data/Plugins/x86_64/UgevrV5Player.dll"
SOURCES = ("Assets/V5PlayerProbe.cs", "Assets/Editor/BuildV5Player.cs")
PREDICTION = "Assets/Prediction.cs"


def inputs(root, expected):
    info = load(root / "preflight.json", expected)
    require(info["editor"] == VERSION and info["probe"] in ("v5-player", "v5-scripted", "v5-camera", "v5-transport") and
            info["submitted"] is False, "Unexpected preflight")
    files = {p.replace("\\", "/"): h.lower() for p, h in info["inputs"].items()}
    transport = info["probe"] == "v5-transport"
    required = {*SOURCES, TRANSPORT if transport else PLUGIN, "Packages/manifest.json", "ProjectSettings/ProjectVersion.txt"}
    if info["probe"] == "v5-scripted":
        required.add(PREDICTION)
    if info["probe"] in ("v5-camera", "v5-transport"):
        required.update("Assets/" + source + ".cs" for source in CAMERA_SOURCES)
    if transport:
        required.add("Assets/V5RenderTransport.cs")
    require(set(files) == required, "Unexpected inputs")
    return info, files


def preflight(root, expected, editor):
    info, files = inputs(root, expected)
    require(editor == Path(info["editorPath"]) and digest(editor) == info["editorHash"].lower(),
            "Editor drift")
    fixture = HERE
    if info["probe"] in ("v5-camera", "v5-transport"):
        fixture = HERE.parent / "UnityV5Camera"
        for source in CAMERA_SOURCES:
            name = source + ".cs"
            require(digest(HERE.parents[1] / "src" / name) == files["Assets/" + name], "Camera source changed")
    transport = info["probe"] == "v5-transport"
    if transport:
        require(digest(HERE.parents[1] / "src/V5RenderTransport.cs") == files["Assets/V5RenderTransport.cs"],
                "Transport source changed")
    for name in SOURCES:
        folder = HERE.parent / "UnityV5Transport" if transport and name == SOURCES[0] else fixture
        require(digest(folder / Path(name).name) == files[name], "Probe source changed")
    if PREDICTION in files:
        require(digest(HERE.parent / "UnityV5Scripted/Prediction.cs") == files[PREDICTION], "Prediction drift")
    for name, sha in files.items():
        require(digest(root / name) == sha, "Staged input changed " + name)
    actual = {p.relative_to(root).as_posix() for base in ("Assets", "Packages", "ProjectSettings")
              for p in (root / base).rglob("*") if p.is_file()}
    require(actual == set(files), "Extra staged input")
    require(not any((root / p).exists() for p in ("Player", "Library", "editor.log", "player.log",
                "editor-request.json", "player-request.json", "editor-exit.json", "player-exit.json",
                "build.json", "run.json")), "Project already used")
    return files[TRANSPORT if transport else PLUGIN]


def inventory(player, plugin, transport=False):
    expected = PLAYER_PLUGIN.replace("V5Player.dll", "V5Transport.dll") if transport else PLAYER_PLUGIN
    files = {p.relative_to(player).as_posix(): digest(p) for p in player.rglob("*") if p.is_file()}
    for name in (EXE, "UnityPlayer.dll", "UnityV5PlayerProbe_Data/Managed/Assembly-CSharp.dll"):
        require(name in files and (player / name).stat().st_size, "Missing " + name)
    basename = Path(expected).name.casefold()
    matches = [p for p in files if Path(p).name.casefold() == basename]
    plugins = [p for p in files if "plugins" in p.casefold().split("/") and p.casefold().endswith(".dll")]
    require(matches == [expected] and plugins == matches and files[expected] == plugin,
            "Player plugin mismatch")
    require(not any(Path(name).name.lower() in {"openvr_api.dll", "openxr_loader.dll", "winhttp.dll",
                "unityvrrenderbridge.dll", "ugevr.openxr.dll"} for name in files), "Unexpected runtime")
    return files


def verify(log, scripted=False, camera=False, transport=False):
    lines = [s.strip() for s in log.splitlines()]
    require(lines.count("Initialize engine version: 2019.4.31f1 (bd5abf232a62)") == 1, "Player version")
    versions = [s for s in lines if s.startswith("Version:") and "Direct3D" in s]
    require(len(versions) == 1 and re.match(r"Version:\s+Direct3D 12\b", versions[0]), "Renderer")
    require(not any(re.search(r"^\S*Exception:|^Shader error|^Crash!!!|D3D12.*(?:error|device removed)",
                              s, re.I) for s in lines), "Player error")
    if transport:
        return dict(unity=VERSION, renderer=versions[0], **verify_transport(lines, require))
    if camera:
        return dict(unity=VERSION, renderer=versions[0], **verify_camera(lines, require))
    events = [s for s in lines if s.startswith("UGEVR_V5")]
    require(len(events) == 1, "Expected one v5 observation")
    event = events[0]
    details = {}
    if scripted:
        event, _, evidence = event.partition(" xr=")
        xr = re.fullmatch(r"scripted generation=1 number=1 time=123456789 revision=(\d+) epochXR=(\d+) "
                          r"phase=7 projection=1 closed=1 managed=1,1,123456789,\1,\2", evidence)
        require(xr, "Missing scripted projection or cleanup")
        revision, producer_epoch = map(int, xr.groups())
        require(0 < revision < 2**64, "Invalid texture revision")
        details = dict(xr="scripted", revision=revision, prediction=123456789, projection=True, closed=True)
    match = re.fullmatch(
        r"UGEVR_V5 pass frames=(\d+) cleanup=(\d+) route=GL issuer=(\d+) epoch=(\d+) "
        r"boot=(\d+) render=(\d+) marker=(\d+) callbacks=1 invalid=0 "
        r"left=13x7,(?P<fmt>27|28),1 right=13x7,(?P=fmt),1 before=(\d+) submitted=(\d+) completed=(\d+) "
        r"take=3 privateFence=1 matched=91,91 drained=1", event)
    require(match, events[0])
    frames, cleanup, issuer, epoch, boot, render, marker, fmt, before, submitted, completed = map(int, match.groups())
    require(0 < issuer < 2**32 and issuer != boot, "Expected a separate rendering thread")
    require(2 <= frames <= 120 and 1 <= cleanup <= 30 and 0 < epoch < 2**64 and 0 < boot == render == marker < 2**32,
            "Invalid timing or callback identity")
    require(before < submitted <= completed < 2**64 - 1, "Invalid fence evidence")
    if scripted:
        require(producer_epoch == epoch, "Stale prediction epoch")
    return dict(unity=VERSION, renderer=versions[0], frames=frames, generation=epoch, issuer=issuer, thread=boot,
                format=fmt, before=before, submitted=submitted, completed=completed,
                stereo="13x7 RGBA8 red/green", drained=True, **details)


def commands(root, editor):
    return dict(editor=[str(editor), "-batchmode", "-quit", "-projectPath", str(root), "-buildTarget",
                        "Win64", "-executeMethod", "BuildV5Player.Build"],
                player=[str(root / "Player" / EXE), "-force-d3d12", "-screen-fullscreen", "0",
                        "-screen-width", "640", "-screen-height", "480"])


def capture(root, name, args, cwd, limit):
    log = root / (name + ".log")
    command = args + ["-logFile", str(log)]
    request = save(root / (name + "-request.json"), command)
    try:
        result = dict(exit=subprocess.run(command, cwd=cwd, timeout=limit).returncode)
    except subprocess.TimeoutExpired:
        result = dict(timeout=True)
    return save(root / (name + "-exit.json"), dict(result, request=request,
                log=digest(log) if log.is_file() else None))


def read_stage(root, name, identity, args):
    receipt = load(root / (name + "-exit.json"), identity)
    path = root / (name + ".log")
    command = load(root / (name + "-request.json"), receipt["request"])
    require(command == args + ["-logFile", str(path)], "Unexpected " + name + " arguments")
    require((type(receipt.get("exit")) is int and "timeout" not in receipt) or
            (receipt.get("timeout") is True and "exit" not in receipt), "Invalid " + name + " receipt")
    if receipt["log"] is None:
        require(not path.exists(), "Unexpected " + name + " log")
        return receipt, ""
    return receipt, read_bound(path, receipt["log"]).decode("utf-8-sig", errors="replace")


def outcome(stage, receipt, log, scripted=False, camera=False, transport=False):
    code = receipt.get("exit")
    if code != 0 or not log:
        events = [s.strip() for s in log.splitlines() if s.strip().startswith(("UGEVR_V5", "UGEVR_CAMERA", "UGEVR_TRANSPORT"))]
        return dict(status="failed", stage=stage, exit=code, timeout=code is None, observations=events)
    if stage == "editor":
        return None
    try:
        return dict(status="passed", stage=stage, exit=0, **verify(log, scripted, camera, transport))
    except ValueError as error:
        return dict(status="failed", stage=stage, exit=0, reason=str(error))


def observe(root, expected, editor):
    plugin = preflight(root, expected, editor)
    args = commands(root, editor)
    editor_id = capture(root, "editor", args["editor"], root, 240)
    failure = outcome("editor", *read_stage(root, "editor", editor_id, args["editor"]))
    if failure:
        save(root / "run.json", dict(preflight=expected.lower(), editor=editor_id, outcome=failure))
        return
    player = root / "Player"
    files = inventory(player, plugin, inputs(root, expected)[0]["probe"] == "v5-transport")
    identity = save(root / "build.json", dict(preflight=expected.lower(), plugin=plugin, files=files,
                    editor=editor_id))
    player_id = capture(root, "player", args["player"], player, 60)
    info, _ = inputs(root, expected)
    result = outcome("player", *read_stage(root, "player", player_id, args["player"]),
                     scripted=info["probe"] == "v5-scripted", camera=info["probe"] == "v5-camera",
                     transport=info["probe"] == "v5-transport")
    save(root / "run.json", dict(build=identity, player=player_id, outcome=result))


def replay(root, expected, failed_build=None, failed_exit=None):
    legacy = failed_build is not None or failed_exit is not None
    if legacy:
        require(failed_build and failed_exit and not (root / "run.json").exists(), "Expected incomplete failed run")
        run = dict(build=failed_build, player=failed_exit)
    else:
        run = json.loads((root / "run.json").read_bytes())
    info, files = inputs(root, expected)
    args = commands(root, info["editorPath"])
    if "editor" in run:
        result = outcome("editor", *read_stage(root, "editor", run["editor"], args["editor"]))
        require(result and result == run["outcome"] and run["preflight"] == expected.lower(), "Editor outcome drift")
        return result
    build = load(root / "build.json", run["build"])
    transport = info["probe"] == "v5-transport"
    require(build["preflight"] == expected.lower() and build["plugin"] == files[TRANSPORT if transport else PLUGIN] and
            inventory(root / "Player", build["plugin"], transport) == build["files"], "Player drift")
    require(not outcome("editor", *read_stage(root, "editor", build["editor"], args["editor"])), "Editor failed")
    result = outcome("player", *read_stage(root, "player", run["player"], args["player"]),
                     scripted=info["probe"] == "v5-scripted", camera=info["probe"] == "v5-camera",
                     transport=info["probe"] == "v5-transport")
    if legacy:
        require(result["exit"] not in (0, None), "Only failed player exits can be recovered")
    else:
        require(result == run["outcome"], "Player outcome drift")
    return dict(result, plugin=build["plugin"], build=run["build"])


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=["observe", "replay"])
    parser.add_argument("root", type=Path)
    parser.add_argument("--preflight-sha256", required=True)
    parser.add_argument("--editor", type=Path)
    parser.add_argument("--scripted-xr", action="store_true")
    parser.add_argument("--transport", action="store_true")
    parser.add_argument("--camera", action="store_true")
    parser.add_argument("--failed-build-sha256")
    parser.add_argument("--failed-exit-sha256")
    options = parser.parse_args()
    folder = options.root.resolve()
    if options.transport:
        profile, _ = inputs(folder, options.preflight_sha256)
        require(profile["probe"] == "v5-transport", "Expected transport preflight")
    if options.camera:
        profile, _ = inputs(folder, options.preflight_sha256)
        require(profile["probe"] == "v5-camera", "Expected repeated camera preflight")
    if options.scripted_xr:
        profile, _ = inputs(folder, options.preflight_sha256)
        require(profile["probe"] == "v5-scripted", "Expected scripted XR preflight")
    if options.action == "observe":
        require(options.editor and not options.failed_build_sha256 and not options.failed_exit_sha256,
                "Expected editor without replay arguments")
        observe(folder, options.preflight_sha256, options.editor.resolve())
    result = replay(folder, options.preflight_sha256, options.failed_build_sha256, options.failed_exit_sha256)
    print(json.dumps(result))
    sys.exit(0 if result["status"] == "passed" else 1)
