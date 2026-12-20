"""Read-only world Canvas geometry replay for the retained #580 HUD pairs."""

import argparse
import hashlib
import json
from pathlib import Path

WIDTH, HEIGHT = 800, 600
CYAN = bytes((0, 255, 255))
POSES = {
    "ordinary-open": 0.0, "fixed-open": 0.0, "follow-open": 0.0,
    "ordinary-moved": 0.3, "fixed-moved": 0.3, "follow-moved": 0.3,
    "follow-half": 0.3, "follow-zero": 0.3,
}
ROUTE = (
    "root-screen-overlay-borrowed\n"
    "screen-camera-unborrowed\n"
    "world-space-unborrowed\n"
    "imgui-desktop-repaint-only\n"
    "alpha-and-canvas-restored\n"
)
FRAME_NAMES = {f"{case}-{eye}.rgb" for case in POSES for eye in range(2)}


def expected_bounds(eye, head_x):
    # Authored parallel optics and panel scene, independent of Unity matrices
    # and of the raw images. Scene marker is 100 px * .004 m/px at z = 2.1 m.
    eye_x = (-0.032, 0.032)[eye] + head_x
    frustum_left = (-1.2, -0.8)[eye]
    left, right = (-1.3 - 0.2, -1.3 + 0.2)
    bottom, top = (-0.12 - 0.2, -0.12 + 0.2)
    return (
        max(0.0, 400 * ((left - eye_x) / 2.1 - frustum_left)),
        300 * (1 + bottom / 2.1),
        min(WIDTH, 400 * ((right - eye_x) / 2.1 - frustum_left)),
        300 * (1 + top / 2.1),
    )


def cyan_bounds(image, expected, name):
    if len(image) != WIDTH * HEIGHT * 3:
        raise ValueError(f"{name}: wrong RGB24 size")
    points = []
    offset = image.find(CYAN)
    while offset != -1:
        if offset % 3 == 0:
            y, x = divmod(offset // 3, WIDTH)
            points.append((x, y))
        offset = image.find(CYAN, offset + 1)
    if not points:
        raise ValueError(f"{name}: missing world-space marker")
    xs, ys = zip(*points)
    bounds = min(xs), min(ys), max(xs) + 1, max(ys) + 1
    left, bottom, right, top = bounds
    if len(points) != (right - left) * (top - bottom):
        raise ValueError(f"{name}: world-space marker mask is not solid")
    for actual, projected in zip(bounds, expected):
        # Allow one raster pixel at each projected edge. A clipped edge is exact.
        if abs(actual - projected) > (0 if projected in (0, WIDTH) else 1.25):
            raise ValueError(f"{name}: world-space marker projection differs")
    return bounds, len(points)


def replay(directory):
    entries = list(directory.iterdir())
    if directory.is_symlink() or {path.name for path in entries} != FRAME_NAMES | {"route-trace.txt"} or any(
        path.is_symlink() or not path.is_file() for path in entries
    ):
        raise ValueError("unexpected #580 HUD presentation inventory")
    if (directory / "route-trace.txt").read_text(encoding="utf-8") != ROUTE:
        raise ValueError("unexpected #580 HUD presentation route")
    result = {}
    for eye in range(2):
        ordinary = {}
        for case, pose in POSES.items():
            name = f"{case}-{eye}.rgb"
            image = (directory / name).read_bytes()
            bounds, count = cyan_bounds(image, expected_bounds(eye, pose), name)
            if case.startswith("ordinary-"):
                ordinary[pose] = (bounds, image)
            else:
                baseline_bounds, baseline = ordinary[pose]
                # Equal solid rectangles establish exact equality of the cyan masks.
                if bounds != baseline_bounds:
                    raise ValueError(f"{name}: world-space mask changed with HUD presentation")
                if case == "follow-zero" and image != baseline:
                    raise ValueError(f"{name}: zero-opacity eye differed from ordinary rendering")
            result[name] = {"bounds": bounds, "cyan_pixels": count, "sha256": hashlib.sha256(image).hexdigest()}
    return {"scope": "#580 ordinary world-space Canvas rendering", "frames": result}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path, help="retained display-transitions/hud-presentation directory")
    args = parser.parse_args()
    try:
        print(json.dumps(replay(args.directory), indent=2, sort_keys=True))
    except (OSError, ValueError) as error:
        parser.exit(1, f"World Canvas replay refused: {error}\n")


if __name__ == "__main__":
    main()
