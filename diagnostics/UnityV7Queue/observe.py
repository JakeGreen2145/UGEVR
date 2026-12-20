"""One-shot Unity 6 queue observation. Preflight and replay never launch anything."""
import argparse
import json
from pathlib import Path
import re
import sys

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parents[1]))
from diagnostics.UnityD3D12.observe import digest, load, read_bound, require, run_once, save

EDITOR = Path(r"C:\Program Files\Unity\Hub\Editor\6000.0.64f1\Editor\Unity.exe")
DLL = "UgevrV7Queue.dll"
PLUGIN = "Assets/Plugins/x86_64/" + DLL
SOURCES = ("Assets/QueueProbe.cs", "Assets/Editor/BuildQueue.cs")
FILES = {*SOURCES, PLUGIN, "Packages/manifest.json", "ProjectSettings/ProjectVersion.txt"}


def inventory(root):
    return {p.relative_to(root).as_posix(): digest(p) for p in root.rglob("*") if p.is_file()}


def inputs(root, expected):
    info = load(root / "preflight.json", expected)
    files = {k: v.lower() for k, v in info["inputs"].items()}
    require(set(files) == FILES and info["editor"] == str(EDITOR), "Wrong fixture")
    for path in SOURCES:
        require(files[path] == digest(HERE / Path(path).name), "Source drift")
    require(type(info.get("targets")) is bool, "Missing target selection")
    series = info.get("series", False)
    require(type(series) is bool and not (series and info["targets"]), "Conflicting profiles")
    return files, info["editorHash"].lower(), "series" if series else info["targets"]


def preflight(root, expected):
    files, editor_hash, _ = inputs(root, expected)
    require(digest(EDITOR) == editor_hash, "Editor drift")
    require(inventory(root / "Project") == files, "Project drift")
    require({p.name for p in root.iterdir()} <= {"preflight.json", "Project", "Offline"}, "Used stage")
    return files[PLUGIN]


HOST = ("V7_HOST version=6000.0.64f1 editor=False api=Direct3D12 graphicsMultiThreaded=True "
        "renderingThreadingMode=MultiThreaded pointerBytes=8 receiptBytes=64 accepted=True")


def check_build(text):
    require([s.strip() for s in text.splitlines() if s.strip().startswith("V7_BUILD")] ==
            ["V7_BUILD graphicsJobs=False MTRendering=True"], "Unexpected threading settings")


def check_boot(text):
    # The generated mode is a configuration hint, not an observation of startup.
    seen = set()
    for line in text.splitlines():
        key, sep, value = line.partition("=")
        key = key.strip().lower()
        if key not in {"gfx-enable-gfx-jobs", "gfx-enable-native-gfx-jobs", "gfx-threading-mode"}:
            continue
        require(sep and key not in seen, "Ambiguous graphics setting")
        seen.add(key)
        if key == "gfx-threading-mode":
            require(value.strip() in {"2", "6"}, "Unexpected configured threading mode")
        else:
            require(value.strip() == "0", "Graphics Jobs enable flag not off")


def player(root, plugin):
    base = root / "Project/Player"
    files = inventory(base)
    for path in ("V7Queue.exe", "UnityPlayer.dll", "V7Queue_Data/Managed/Assembly-CSharp.dll"):
        require(path in files and (base / path).stat().st_size > 0, "Missing " + path)
    boot = (base / "V7Queue_Data/boot.config").read_text(encoding="utf-8-sig")
    check_boot(boot)
    expected = "V7Queue_Data/Plugins/x86_64/" + DLL
    candidates = [p for p in files if Path(p).name.lower() == DLL.lower() or "/plugins/" in p.lower()]
    require(candidates == [expected] and files[expected] == plugin, "Unexpected plugin")
    require(not any(Path(p).name.lower() in {"winhttp.dll", "openvr_api.dll", "openxr_loader.dll"}
                    for p in files), "Unexpected runtime")
    return files


def commands(root, targets=False):
    project = root / "Project"
    return dict(editor=[str(EDITOR), "-batchmode", "-quit", "-projectPath", str(project),
                        "-buildTarget", "Win64", "-executeMethod", "BuildQueue.Build"],
                player=[str(project / "Player/V7Queue.exe"), "-force-d3d12", "-screen-fullscreen", "0",
                        "-screen-width", "640", "-screen-height", "480"] + (["-v7-series"] if targets == "series" else
                        ["-v7-targets"] if targets else []))


def verify(text, targets=False):
    rows = [s.strip() for s in text.splitlines()]
    require(len([s for s in rows if s.startswith("Initialize engine version:")]) == 1 and
            any(re.fullmatch(r"Initialize engine version: 6000\.0\.64f1 \([a-f0-9]+\)", s) for s in rows),
            "Wrong player")
    require(any(re.match(r"Version:\s+Direct3D 12\b", s) for s in rows), "Wrong renderer")
    require(not any(re.search(r"\w*Exception:|Shader error|V7_QUEUE unresolved", s) for s in rows),
            "Player error")
    events = [s for s in rows if s.startswith("V7_QUEUE")]
    series = targets == "series"
    require(len(events) == (6 if series else 1), "Unexpected queue receipt count")
    startup = "GfxDevice: creating device client; kGfxThreadingModeThreaded"
    require([s for s in rows if "kGfxThreadingMode" in s] == [startup], "Unexpected engine threading")
    require([s for s in rows if s.startswith("V7_HOST")] == [HOST] and
            rows.index(startup) < rows.index(HOST) < rows.index(events[0]), "Unexpected host")
    evidence = [s for s in rows[rows.index(HOST)+1:] if s.startswith("V7_")]
    require(len(evidence) == sum(s.startswith("V7_") for s in rows) - 1, "Early evidence")
    if series:
        return verify_series(evidence)
    require(len(evidence) == (3 if targets else 1), "Unexpected profile rows")
    offers = [s for s in rows if s.startswith("V7_OFFER")]
    require(len(offers) == int(targets), "Unexpected offer")
    target_rows = [s for s in rows if s.startswith("V7_TARGETS")]
    require(len(target_rows) == int(targets), "Unexpected target selection")
    lease = {}
    if targets:
        line = target_rows[0]
        require(rows.index(HOST) < rows.index(line) < rows.index(events[0]), "Target ordering")
        receipt = re.fullmatch(r"V7_TARGETS left=([0-9a-f]{16}) right=([0-9a-f]{16}) before=(\d+) "
                               r"value=(\d+) completed=(\d+) released=True", line)
        require(receipt, "Missing eye release")
        left, right = receipt.groups()[:2]
        require(offers[0] == f"V7_OFFER left={left} right={right}" and
                rows.index(HOST) < rows.index(offers[0]) < rows.index(line), "Offer identity")
        before, value, done = map(int, receipt.groups()[2:])
        require(int(left, 16) and int(right, 16) and left != right and
                before < value <= done < 2**64 - 1, "Target lease")
        lease = dict(sources=[left, right], frameFence=[before, value, done])
    return dict(queue_row(events[0], 4 if targets else 3), **lease)


def verify_series(rows):
    require(len(rows) == 24, "Incomplete series")
    frames = []
    for i in range(6):
        offer, tag, result, queue = rows[i*4:i*4+4]
        require(tag == f"V7_SERIES frame={i+1} generation={1+i//3}", "Series order")
        match = re.fullmatch(r"V7_TARGETS left=([0-9a-f]{16}) right=([0-9a-f]{16}) before=(\d+) "
                             r"value=(\d+) completed=(\d+) released=(True|False)", result)
        require(match and match[6] == str(i in (2, 5)), "Series release")
        eyes = list(match.groups()[:2])
        require(offer == f"V7_OFFER left={eyes[0]} right={eyes[1]}" and
                all(int(x, 16) for x in eyes) and eyes[0] != eyes[1], "Series offer")
        before, value, completed = map(int, match.groups()[2:5])
        require(before < value <= completed < 2**64-1, "Series fence")
        binding = queue_row(queue, 3 if i else 4)
        if i:
            require(binding == frames[0]["binding"] and before >= frames[-1]["frameFence"][2],
                    "Replaced queue or stale completion")
            old = frames[-1]["sources"]
            require(set(old).isdisjoint(eyes) if i == 3 else eyes == old, "Wrong replacement")
        frames.append(dict(binding=binding, sources=eyes, frameFence=[before, value, completed]))
    return dict(series=frames, pairs=6, generations=2, releases=[3, 6])


def queue_row(line, count):
    match = re.fullmatch(r"V7_QUEUE state=2 issuer=(\d+) boot=(\d+) bind=(\d+) submit=(\d+) marker=(\d+) "
                         r"first=(\d+) events=" + str(count) + r" resets=0 luid=([0-9a-f]{16}) device=([0-9a-f]{16}) "
                         r"queue=([0-9a-f]{16}) pixels=91,91", line)
    require(match, "Incomplete transfer")
    issuer, boot, bind, submit, marker, first = map(int, match.groups()[:6])
    luid, device, queue = match.groups()[6:]
    require(0 < issuer < 2**32 and 0 < boot == marker < 2**32 and 0 < bind == submit < 2**32 and
            issuer not in {boot, submit} and 0 < first < 2**31-1, "Event identity")
    require(all(int(k, 16) for k in (luid, device, queue)) and device != queue, "Binding identity")
    return dict(host=HOST, issuer=issuer, renderer=boot, submission=submit, events=[first, first+1],
                luid=luid, device=device, queue=queue, pixels=[91, 91])


def observe(root, expected):
    plugin = preflight(root, expected)
    args = commands(root, inputs(root, expected)[2])
    project = root / "Project"
    run_once(root, "editor", args["editor"], project, 240)
    editor = digest(root / "editor-exit.json")
    receipt = load(root / "editor-exit.json", editor)
    check_build(read_bound(root / "editor.log", receipt["log"]).decode("utf-8-sig"))
    key = save(root / "build.json", dict(preflight=expected, editor=editor,
                                        files=player(root, plugin)))
    run_once(root, "player", args["player"], project / "Player", 60)
    save(root / "run.json", dict(build=key, player=digest(root / "player-exit.json")))


def replay(root, expected):
    files, _, targets = inputs(root, expected)
    run = json.loads((root / "run.json").read_bytes())
    build = load(root / "build.json", run["build"])
    require(build["preflight"] == expected and player(root, files[PLUGIN]) == build["files"], "Build drift")
    for name, args in commands(root, targets).items():
        receipt = load(root / (name + "-exit.json"), (run if name == "player" else build)[name])
        require(type(receipt["exit"]) is int and receipt["exit"] == 0 and "timeout" not in receipt,
                "Stage failed")
        path = root / (name + ".log")
        require(load(root / (name + "-request.json"), receipt["request"]) == args + ["-logFile", str(path)],
                "Unexpected argv")
        log = read_bound(path, receipt["log"])
        if name == "editor":
            check_build(log.decode("utf-8-sig"))
    return verify(log.decode("utf-8-sig"), targets)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=["preflight", "observe", "replay"])
    parser.add_argument("root", type=Path)
    parser.add_argument("--preflight-sha256", required=True)
    a = parser.parse_args()
    folder, pin = a.root.resolve(), a.preflight_sha256.lower()
    if a.action == "observe":
        observe(folder, pin)
    print(json.dumps(preflight(folder, pin) if a.action == "preflight" else replay(folder, pin)))
