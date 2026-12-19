"""Replay Unity RGB24 desktop readbacks in bottom-to-top row order."""
import argparse
import hashlib
import json
from pathlib import Path, PureWindowsPath
import re
import sys
import tempfile
import numpy as np

STEPS = [
    ("Off", "Upright", 12),
    ("Left", "Upright", 12),
    ("Right", "UpsideDown", 12),
    ("Left", "UpsideDown", 24),
    ("Right", "Upright", 24),
    ("Off", "Upright", 24),
]


def require(ok, message):
    if not ok:
        raise ValueError(message)


def background(step):
    return np.full((480, 640, 3), (6, 31 + 20*(step-1), 244), dtype=np.uint8)


def expected(step):
    eye, orientation, width = STEPS[step-1]
    if eye == "Off":
        return background(step)
    # Known fixture geometry, independent of the presenter's UV calculation.
    # Square: crop 80 pixels off each vertical edge of a 640-square image.
    # Wide: crop 160 pixels off each side of a 960 x 480 image.
    y, x = np.indices((480, 640))
    if width == 12:
        col = ((2*x + 1)*3) // 320
        row = ((2*y + 161)*3) // 320
    else:
        col = (x + 160) // 40
        row = y // 40
    if orientation == "UpsideDown":
        row = 11 - row
    return np.stack((np.full_like(col, 40 if eye == "Left" else 220),
                     12 + col*9, 16 + row*18), axis=-1).astype(np.uint8)


def pixels(raw, want, label):
    require(len(raw) == want.size, label + " invalid RGB24 size")
    got = np.frombuffer(raw, dtype=np.uint8).reshape(want.shape)
    diff = np.abs(got.astype(np.int16) - want)
    peak = int(diff.max())
    if peak > 1:
        y, x, _ = np.unravel_index(int((diff > 1).argmax()), diff.shape)
        raise ValueError(f"{label} at ({x},{y}) got {got[y,x].tolist()} expected {want[y,x].tolist()} max delta {peak}")
    return dict(sha256=hashlib.sha256(raw).hexdigest(), maxDelta=peak)


def build_record(root, text, project=None):
    """Correlate the receipt with Unity's own managed path. Never open paths supplied by a log."""
    paths = re.findall(r"^Mono path\[0\] = '([^']+)'", text, re.MULTILINE)
    require(len(paths) == 1, "missing or duplicate player identity")
    managed = PureWindowsPath(paths[0])
    base = managed.parents[2] if len(managed.parents) > 2 else None
    require(base and managed.is_absolute() and re.fullmatch(r"unity-spectator-[0-9a-f]{32}", base.name)
            and managed == base / "Player/SpectatorProbe_Data/Managed", "invalid player path")
    here = Path(__file__).resolve().parent
    src = here.parents[1] / "src"
    sources = {"Assets/SpectatorOutput.cs": src / "SpectatorOutput.cs",
               "Assets/SpectatorProbe.cs": here / "SpectatorProbe.cs",
               "Assets/Editor/BuildSpectator.cs": here / "BuildSpectator.cs"}
    optional = "Assets/SpectatorSettings.cs"
    binaries = {"Player/SpectatorProbe.exe", "Player/SpectatorProbe_Data/Managed/Assembly-CSharp.dll"}
    records = json.loads((root / "hashes.json").read_text(encoding="utf-8-sig"))
    require(isinstance(records, list), "invalid hash inventory")
    hashes = {}
    for row in records:
        require(isinstance(row, dict) and isinstance(row.get("Path"), str) and
                isinstance(row.get("Hash"), str) and re.fullmatch("[0-9a-fA-F]{64}", row["Hash"]),
                "invalid build fingerprint")
        name = PureWindowsPath(row["Path"]).relative_to(base).as_posix()
        require(name not in hashes, "duplicate build fingerprint")
        hashes[name] = row["Hash"].lower()
    required = set(sources) | binaries
    require(set(hashes) in (required, required | {optional}), "wrong build inventory")
    if (src / "SpectatorSettings.cs").is_file():
        sources[optional] = src / "SpectatorSettings.cs"
    current = set(hashes) == set(sources) | binaries and all(
        path.is_file() and hashlib.sha256(path.read_bytes()).hexdigest() == hashes[name]
        for name, path in sources.items())
    if project is not None:
        require(current and PureWindowsPath(project.resolve()) == base, "current source or project mismatch")
        for name, digest in hashes.items():
            require(hashlib.sha256((project / name).read_bytes()).hexdigest() == digest, "changed " + name)
    return dict(id=base.name, currentSources=current, checkedBuildFiles=project is not None, hashes=hashes)


def verify(root, project=None):
    run = json.loads((root / "run.json").read_text())
    text = (root / "player.log").read_text(encoding="utf-8-sig", errors="replace")
    build = build_record(root, text, project)
    lines = [s.strip() for s in text.splitlines() if s.startswith("SPECTATOR")]
    require(lines and lines[0] == "SPECTATOR_BEGIN 2019.4.31f1 Direct3D11", "unexpected player")
    frames = []
    last = 0
    for step, (eye, orientation, width) in enumerate(STEPS, 1):
        status = "Disabled" if eye == "Off" else "BlitIssued"
        match = re.fullmatch(fr"SPECTATOR {step} ([0-9]+) {eye} {orientation} {width} {status} True",
                             lines[step] if step < len(lines) else "")
        require(match and int(match[1]) > last, f"step {step} presentation or restoration")
        last = int(match[1])
        item = dict(step=step, frame=last, eye=eye, source=orientation, width=width)
        for phase, want in (("before", background(step)), ("after", expected(step))):
            name = f"{step}-{phase}.rgb"
            item[phase] = pixels((root / name).read_bytes(), want, name)
        if eye == "Off":
            require(item["before"] == item["after"], f"step {step} Off changed pixels")
        frames.append(item)
    require(lines[7:] == ["SPECTATOR_END 0"] and run["exit"] == 0, "unclean player exit")
    return dict(passed=True, evidence="unity-builtin-d3d11-backbuffer", run=run, build=build, frames=frames)


def build_controls():
    with tempfile.TemporaryDirectory() as tmp:
        root = Path(tmp)
        project = root / ("unity-spectator-" + "a"*32)
        managed = project / "Player/SpectatorProbe_Data/Managed"
        log = f"Mono path[0] = '{managed.as_posix()}'"
        here = Path(__file__).resolve().parent
        rows = []
        for name, source in [("Assets/SpectatorOutput.cs", here.parents[1] / "src/SpectatorOutput.cs"),
                             ("Assets/SpectatorSettings.cs", here.parents[1] / "src/SpectatorSettings.cs"),
                             ("Assets/SpectatorProbe.cs", here / "SpectatorProbe.cs"),
                             ("Assets/Editor/BuildSpectator.cs", here / "BuildSpectator.cs"),
                             ("Player/SpectatorProbe.exe", None),
                             ("Player/SpectatorProbe_Data/Managed/Assembly-CSharp.dll", None)]:
            if source and not source.exists() and name.endswith("Settings.cs"):
                continue
            path = project / name
            path.parent.mkdir(exist_ok=True, parents=True)
            path.write_bytes(source.read_bytes() if source else b"fixture")
            rows.append(dict(Path=str(path), Hash=hashlib.sha256(path.read_bytes()).hexdigest()))
        receipt = root / "hashes.json"

        def refuse(data):
            receipt.write_text(json.dumps(data))
            try:
                build_record(root, log, project)
            except ValueError:
                return
            raise AssertionError("invalid build accepted")

        receipt.write_text(json.dumps(rows))
        require(build_record(root, log, project)["checkedBuildFiles"], "live check missing")
        refuse(rows[:-1])
        refuse(rows + rows[:1])
        refuse([dict(rows[0], Path=str(root / "another/Assets/SpectatorOutput.cs"))] + rows[1:])
        refuse([dict(rows[0], Hash="0"*64)] + rows[1:])
        require(not build_record(root, log)["currentSources"], "incorrect current source match")
        (managed / "Assembly-CSharp.dll").write_bytes(b"changed")
        refuse(rows)


def controls():
    build_controls()
    for step in range(1, 7):
        want = expected(step)
        pixels(want.tobytes(), want, "valid")
    wrong = expected(2)
    wrong[:, :, 0] = 220
    for step, sample in [(2, wrong), (3, expected(3)[::-1]), (4, np.roll(expected(4), 1, axis=1)),
                         (2, np.roll(expected(2), 1, axis=0)), (6, expected(5)), (1, background(1)[:-1])]:
        try:
            pixels(sample.tobytes(), expected(step), "fault")
        except ValueError:
            continue
        raise AssertionError(f"accepted fault at {step}")
    print("PASS build correlation, RGB24 eye, orientation, both crop axes, Off and truncation controls")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--self-test", action="store_true")
    parser.add_argument("--project", type=Path)
    parser.add_argument("directory", nargs="?", type=Path)
    args = parser.parse_args()
    if args.self_test:
        controls()
    else:
        if args.directory is None:
            parser.error("an evidence directory is required")
        directory = args.directory
        try:
            report = verify(directory, args.project)
        except (ValueError, KeyError, OSError) as error:
            report = dict(passed=False, failure=str(error))
        (directory / "result.json").write_text(json.dumps(report, indent=2))
        summary = {k: v for k, v in report.items() if k not in ("frames", "build")}
        if "build" in report:
            summary.update({k: v for k, v in report["build"].items() if k != "hashes"})
        print(json.dumps(summary))
        sys.exit(0 if report["passed"] else 1)
