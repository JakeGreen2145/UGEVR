"""Run the explicitly authorized Unity v5 probe once, or replay captured evidence."""
import argparse
import json
from pathlib import Path
import re
import sys

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))
from UnityD3D12.observe import VERSION, digest, load, read_bound, require, run_once, save

PLUGIN = "Assets/Plugins/x86_64/UgevrV5Player.dll"
EXE = "UnityV5PlayerProbe.exe"
PLAYER_PLUGIN = "UnityV5PlayerProbe_Data/Plugins/x86_64/UgevrV5Player.dll"
SOURCES = ("Assets/V5PlayerProbe.cs", "Assets/Editor/BuildV5Player.cs")


def inputs(root, expected):
    info = load(root / "preflight.json", expected)
    require(info["editor"] == VERSION and info["probe"] == "v5-player" and
            info["submitted"] is False, "Unexpected preflight")
    files = {p.replace("\\", "/"): h.lower() for p, h in info["inputs"].items()}
    require(set(files) == {*SOURCES, PLUGIN, "Packages/manifest.json", "ProjectSettings/ProjectVersion.txt"},
            "Unexpected inputs")
    return info, files


def preflight(root, expected, editor):
    info, files = inputs(root, expected)
    require(editor == Path(info["editorPath"]) and digest(editor) == info["editorHash"].lower(),
            "Editor drift")
    for name in SOURCES:
        require(digest(HERE / Path(name).name) == files[name], "Probe source changed")
    for name, sha in files.items():
        require(digest(root / name) == sha, "Staged input changed " + name)
    actual = {p.relative_to(root).as_posix() for base in ("Assets", "Packages", "ProjectSettings")
              for p in (root / base).rglob("*") if p.is_file()}
    require(actual == set(files), "Extra staged input")
    require(not any((root / p).exists() for p in ("Player", "Library", "editor.log", "player.log",
                "editor-request.json", "player-request.json", "editor-exit.json", "player-exit.json",
                "build.json", "run.json")), "Project already used")
    return files[PLUGIN]


def inventory(player, plugin):
    files = {p.relative_to(player).as_posix(): digest(p) for p in player.rglob("*") if p.is_file()}
    for name in (EXE, "UnityPlayer.dll", "UnityV5PlayerProbe_Data/Managed/Assembly-CSharp.dll"):
        require(name in files and (player / name).stat().st_size, "Missing " + name)
    basename = Path(PLAYER_PLUGIN).name.casefold()
    matches = [p for p in files if Path(p).name.casefold() == basename]
    plugins = [p for p in files if "plugins" in p.casefold().split("/") and p.casefold().endswith(".dll")]
    require(matches == [PLAYER_PLUGIN] and plugins == matches and files[PLAYER_PLUGIN] == plugin,
            "Player plugin mismatch")
    require(not any(Path(name).name.lower() in {"openvr_api.dll", "openxr_loader.dll", "winhttp.dll",
                "unityvrrenderbridge.dll", "ugevr.openxr.dll"} for name in files), "Unexpected runtime")
    return files


def verify(log):
    lines = [s.strip() for s in log.splitlines()]
    require(lines.count("Initialize engine version: 2019.4.31f1 (bd5abf232a62)") == 1, "Player version")
    versions = [s for s in lines if s.startswith("Version:") and "Direct3D" in s]
    require(len(versions) == 1 and re.match(r"Version:\s+Direct3D 12\b", versions[0]), "Renderer")
    require(not any(re.search(r"^\S*Exception:|^Shader error|^Crash!!!|D3D12.*(?:error|device removed)",
                              s, re.I) for s in lines), "Player error")
    events = [s for s in lines if s.startswith("UGEVR_V5")]
    require(len(events) == 1, "Expected one v5 observation")
    match = re.fullmatch(
        r"UGEVR_V5 pass frames=(\d+) cleanup=(\d+) epoch=(\d+) boot=(\d+) render=(\d+) marker=(\d+) callbacks=1 "
        r"left=13x7,(?P<fmt>27|28),1 right=13x7,(?P=fmt),1 before=(\d+) submitted=(\d+) completed=(\d+) "
        r"take=3 privateFence=1 matched=91,91 drained=1", events[0])
    require(match, events[0])
    frames, cleanup, epoch, boot, render, marker, fmt, before, submitted, completed = map(int, match.groups())
    require(2 <= frames <= 120 and 1 <= cleanup <= 30 and 0 < epoch < 2**64 and 0 < boot == render == marker < 2**32,
            "Invalid timing or callback identity")
    require(before < submitted <= completed < 2**64 - 1, "Invalid fence evidence")
    return dict(unity=VERSION, renderer=versions[0], frames=frames, generation=epoch, thread=boot,
                format=fmt, before=before, submitted=submitted, completed=completed,
                stereo="13x7 RGBA8 red/green", drained=True)


def commands(root, editor):
    return dict(editor=[str(editor), "-batchmode", "-quit", "-projectPath", str(root), "-buildTarget",
                        "Win64", "-executeMethod", "BuildV5Player.Build"],
                player=[str(root / "Player" / EXE), "-force-d3d12", "-screen-fullscreen", "0",
                        "-screen-width", "640", "-screen-height", "480"])


def observe(root, expected, editor):
    plugin = preflight(root, expected, editor)
    args = commands(root, editor)
    run_once(root, "editor", args["editor"], root, 240)
    player = root / "Player"
    files = inventory(player, plugin)
    identity = save(root / "build.json", dict(preflight=expected.lower(), plugin=plugin, files=files,
                    editor=digest(root / "editor-exit.json")))
    run_once(root, "player", args["player"], player, 60)
    save(root / "run.json", dict(build=identity, player=digest(root / "player-exit.json")))


def replay(root, expected):
    run = json.loads((root / "run.json").read_bytes())
    build = load(root / "build.json", run["build"])
    info, files = inputs(root, expected)
    require(build["preflight"] == expected.lower() and build["plugin"] == files[PLUGIN] and
            inventory(root / "Player", files[PLUGIN]) == build["files"], "Player drift")
    args = commands(root, info["editorPath"])
    for name, identity in (("editor", build["editor"]), ("player", run["player"])):
        receipt = load(root / (name + "-exit.json"), identity)
        require(type(receipt.get("exit")) is int and receipt["exit"] == 0 and "timeout" not in receipt,
                "Invalid " + name + " receipt")
        path = root / (name + ".log")
        log = read_bound(path, receipt["log"])
        command = load(root / (name + "-request.json"), receipt["request"])
        require(command == args[name] + ["-logFile", str(path)], "Unexpected " + name + " arguments")
    return dict(verify(log.decode("utf-8-sig")), plugin=build["plugin"], build=run["build"])


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=["observe", "replay"])
    parser.add_argument("root", type=Path)
    parser.add_argument("--preflight-sha256", required=True)
    parser.add_argument("--editor", type=Path)
    options = parser.parse_args()
    folder = options.root.resolve()
    if options.action == "observe":
        require(options.editor, "Expected editor")
        observe(folder, options.preflight_sha256, options.editor.resolve())
    print(json.dumps(replay(folder, options.preflight_sha256)))
