"""Observe an already preflighted registry project once, or replay its receipts."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess

VERSION = "2019.4.31f1_bd5abf232a62"
PLUGIN = "Assets/Plugins/x86_64/UgevrRegistry.dll"
EXE = "UnityRegistryProbe.exe"
HERE = Path(__file__).resolve().parent


def require(ok, message):
    if not ok:
        raise ValueError(message)


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def save(path, data):
    blob = json.dumps(data, indent=2).encode("utf-8")
    with path.open("xb") as stream:
        stream.write(blob)
    return hashlib.sha256(blob).hexdigest()


def read_bound(path, sha):
    require(isinstance(sha, str) and len(sha) == 64, "Missing digest for " + path.name)
    data = path.read_bytes()
    require(hashlib.sha256(data).hexdigest() == sha.lower(), "Changed " + path.name)
    return data


def load(path, sha):
    return json.loads(read_bound(path, sha))


def preflight(root, expected):
    receipt = root / "preflight.json"
    info = load(receipt, expected)
    require(info["editor"] == VERSION and info["v7Registered"] is None and
            info["submitted"] is False, "Unexpected preflight")
    files = {Path(p).as_posix(): h.lower() for p, h in info["inputs"].items()}
    sources = ["Assets/RegistryProbe.cs", "Assets/Editor/BuildRegistry.cs"]
    require(set(files) == {*sources, PLUGIN, "Packages/manifest.json", "ProjectSettings/ProjectVersion.txt"},
            "Unexpected staged inputs")
    for name in sources:
        require(digest(HERE / Path(name).name) == files[name], "Probe source changed " + name)
    for name, sha in files.items():
        require(digest(root / name) == sha, "Staged input changed " + name)
    actual = {p.relative_to(root).as_posix() for p in root.rglob("*") if p.is_file()
              and p.parts[len(root.parts)] in {"Assets", "Packages", "ProjectSettings"}}
    require(actual == set(files), "Extra staged input")
    return files[PLUGIN]


def inventory(player, plugin):
    files = {p.relative_to(player).as_posix(): digest(p) for p in player.rglob("*") if p.is_file()}
    for name in (EXE, "UnityPlayer.dll", "UnityRegistryProbe_Data/Managed/Assembly-CSharp.dll"):
        require(name in files and (player / name).stat().st_size, "Missing " + name)
    plugins = [p for p in files if "/plugins/" in p.lower() and p.lower().endswith(".dll")]
    require(len(plugins) == 1 and Path(plugins[0]).name == "UgevrRegistry.dll" and
            files[plugins[0]] == plugin, "Registry plugin inventory mismatch")
    require(not any(Path(name).name.lower() in {"openvr_api.dll", "openxr_loader.dll", "winhttp.dll",
                "unityvrrenderbridge.dll", "ugevr.openxr.dll"} for name in files), "Unexpected runtime")
    return files


def verify(log, code):
    require(type(code) is int and code == 0, "Player exit " + str(code))
    lines = [line.strip() for line in log.splitlines()]
    require(lines.count("Initialize engine version: 2019.4.31f1 (bd5abf232a62)") == 1, "Player version")
    renderers = [s for s in lines if s.startswith("Version:") and "Direct3D" in s]
    require(len(renderers) == 1 and re.match(r"Version:\s+Direct3D 12\b", renderers[0]), "D3D12 renderer")
    require(not any(re.match(r"^\S*Exception:|^Shader error", s) for s in lines), "Player exception")
    events = [s for s in lines if s.startswith("UGEVR_REGISTRY")]
    require(len(events) == 1, "Missing or duplicated registry observation")
    result = re.fullmatch(r"UGEVR_REGISTRY unity=2019\.4\.31f1 renderer=D3D12 v5=([01]) v6=([01]) v7=([01]) "
                          r"queue=unobserved states=unobserved submit=no", events[0])
    require(result, events[0])
    bits = [int(v) for v in result.groups()]
    return dict(unity=VERSION, renderer=renderers[0], mask=sum(v << i for i, v in enumerate(bits)),
                v5=bool(bits[0]), v6=bool(bits[1]), v7=bool(bits[2]), queue=None, eyeStates=None, submitted=False)


def run_once(root, name, command, cwd, limit):
    log = root / (name + ".log")
    args = [*map(str, command), "-logFile", str(log)]
    request = save(root / (name + "-request.json"), args)
    try:
        code = subprocess.run(args, cwd=cwd, timeout=limit).returncode
    except subprocess.TimeoutExpired:
        save(root / (name + "-exit.json"), dict(timeout=True))
        raise
    save(root / (name + "-exit.json"), dict(exit=code, log=digest(log) if log.exists() else None,
         request=request))
    require(code == 0, f"{name} exit {code}, inspect {log}")


def player_args(root):
    return [str(root / "Player" / EXE), "-force-d3d12", "-screen-fullscreen", "0",
            "-screen-width", "640", "-screen-height", "480"]


def observe(root, expected, editor):
    plugin = preflight(root, expected)
    metadata = subprocess.check_output(["powershell.exe", "-NoProfile", "-Command",
        "(Get-Item -LiteralPath $env:REGISTRY_EDITOR).VersionInfo.ProductVersion"],
        env=dict(os.environ, REGISTRY_EDITOR=str(editor)), timeout=15, text=True).strip()
    require(metadata == VERSION, "Wrong editor revision")
    require(not any((root / p).exists() for p in ("Player", "Library", "editor.log", "player.log")),
            "Project already used")
    run_once(root, "editor", [editor, "-batchmode", "-quit", "-projectPath", root,
             "-buildTarget", "Win64", "-executeMethod", "BuildRegistry.Build"], root, 240)
    player = root / "Player"
    files = inventory(player, plugin)
    identity = save(root / "build.json", dict(preflight=expected.lower(), plugin=plugin, files=files,
         editor=digest(root / "editor-exit.json")))
    run_once(root, "player", player_args(root), player, 60)
    save(root / "run.json", dict(build=identity, player=digest(root / "player-exit.json")))


def replay(root):
    run = json.loads((root / "run.json").read_bytes())
    build = load(root / "build.json", run["build"])
    inputs = load(root / "preflight.json", build["preflight"])["inputs"]
    require(build["plugin"] == inputs[PLUGIN.replace("/", "\\")].lower() and
            inventory(root / "Player", build["plugin"]) == build["files"], "Player drift")
    for name, identity in (("editor", build["editor"]), ("player", run["player"])):
        path = root / (name + "-exit.json")
        receipt = load(path, identity)
        require(type(receipt.get("exit")) is int and receipt["exit"] == 0 and "timeout" not in receipt,
                "Invalid " + name + " receipt")
        log = read_bound(root / (name + ".log"), receipt["log"])
        command = load(root / (name + "-request.json"), receipt["request"])
        if name == "editor":
            require(command[1:] == ["-batchmode", "-quit", "-projectPath", str(root), "-buildTarget", "Win64",
                    "-executeMethod", "BuildRegistry.Build", "-logFile", str(root / "editor.log")],
                    "Unexpected editor arguments")
    require(command == player_args(root) + ["-logFile", str(root / "player.log")], "Unexpected player arguments")
    return dict(verify(log.decode("utf-8-sig"), receipt["exit"]),
                plugin=build["plugin"], build=run["build"], exit=receipt["exit"])


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=["observe", "replay"])
    parser.add_argument("root", type=Path)
    parser.add_argument("--preflight-sha256")
    parser.add_argument("--editor", type=Path)
    args = parser.parse_args()
    folder = args.root.resolve()
    if args.action == "observe":
        require(args.editor and args.preflight_sha256, "Expected editor and preflight SHA256")
        observe(folder, args.preflight_sha256, args.editor.resolve())
    print(json.dumps(replay(folder)))
