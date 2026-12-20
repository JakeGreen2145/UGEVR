"""Replay the cooperative IMGUI managed draw and retained repaint exclusion."""

import argparse
import hashlib
import json
from pathlib import Path

from diagnostics.replay_world_canvas_evidence import FRAME_NAMES, replay as world_replay

WIDTH, HEIGHT = 16, 12
TRACE = (
    "managed-stand-in\n"
    "ordinary-pass-excluded\n"
    "draw-fault-restored\n"
    "context-change-refused\n"
    "clear-fault-restored\n"
    "valid-private-capture\n"
)
FILES = {"ordinary-before.rgba", "private.rgba", "ordinary-after.rgba", "trace.txt"}
BLUE = bytes((0, 0, 255))


def replay_managed(directory):
    entries = list(directory.iterdir())
    if directory.is_symlink() or {path.name for path in entries} != FILES or any(
        path.is_symlink() or not path.is_file() for path in entries
    ):
        raise ValueError("unexpected managed draw evidence inventory")
    if (directory / "trace.txt").read_text(encoding="utf-8") != TRACE:
        raise ValueError("managed draw restoration trace differs")
    frames = {name: (directory / name).read_bytes() for name in FILES if name.endswith(".rgba")}
    if any(len(image) != WIDTH * HEIGHT * 4 for image in frames.values()):
        raise ValueError("wrong managed RGBA size")
    ordinary = bytes((13, 37, 71, 255)) + bytes((WIDTH * HEIGHT - 1) * 4)
    if frames["ordinary-before.rgba"] != ordinary or frames["ordinary-after.rgba"] != ordinary:
        raise ValueError("ordinary pass changed or received private draw")
    empty = bytes(4)
    mark = BLUE + bytes((255,))
    private = frames["private.rgba"]
    for y in range(HEIGHT):
        for x in range(WIDTH):
            offset = (y * WIDTH + x) * 4
            expected = mark if 5 <= x < 11 and 4 <= y < 8 else empty
            if private[offset:offset + 4] != expected:
                raise ValueError("private target marker or transparent outside differs")
    return {"scope": "managed stand-in", "private_pixels": 24, "frames": {
        name: hashlib.sha256(image).hexdigest() for name, image in sorted(frames.items())
    }}


def replay_retained(directory):
    checked = world_replay(directory)
    for name in FRAME_NAMES:
        image = (directory / name).read_bytes()
        if hashlib.sha256(image).hexdigest() != checked["frames"][name]["sha256"]:
            raise ValueError(f"{name}: retained frame changed during read")
        offset = image.find(BLUE)
        while offset != -1:
            if offset % 3 == 0:
                raise ValueError(f"{name}: desktop IMGUI marker entered a manual eye frame")
            offset = image.find(BLUE, offset + 1)
    return {"scope": "#580 desktop repaint exclusion only", "frames": len(FRAME_NAMES)}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--retained", action="store_true", help="check #580 HUD eye repaint exclusion")
    parser.add_argument("directory", type=Path)
    args = parser.parse_args()
    try:
        replay = replay_retained if args.retained else replay_managed
        print(json.dumps(replay(args.directory), indent=2, sort_keys=True))
    except (OSError, ValueError) as error:
        parser.exit(1, f"Cooperative IMGUI replay refused: {error}\n")


if __name__ == "__main__":
    main()
