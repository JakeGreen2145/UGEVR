"""Replay Unity RGB24 desktop readbacks in bottom-to-top row order."""
import hashlib
import json
from pathlib import Path
import re
import sys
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


def verify(root):
    run = json.loads((root / "run.json").read_text())
    text = (root / "player.log").read_text(encoding="utf-8-sig", errors="replace")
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
    return dict(passed=True, evidence="unity-builtin-d3d11-backbuffer", run=run, frames=frames)


def controls():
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
    print("PASS RGB24 eye, orientation, both crop axes, Off and truncation controls")


if __name__ == "__main__":
    if sys.argv[1:] == ["--self-test"]:
        controls()
    else:
        directory = Path(sys.argv[1])
        try:
            report = verify(directory)
        except (ValueError, KeyError, OSError) as error:
            report = dict(passed=False, failure=str(error))
        (directory / "result.json").write_text(json.dumps(report, indent=2))
        print(json.dumps({k: v for k, v in report.items() if k != "frames"}))
        sys.exit(0 if report["passed"] else 1)
