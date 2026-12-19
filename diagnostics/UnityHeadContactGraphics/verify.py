"""Independent paired-pixel and interaction oracle for the desktop D3D11 fixture."""

import argparse
import json
import math
from pathlib import Path

WIDTH, HEIGHT = 384, 256
STATES = [
    # Label, head Z, contact, opacity, panel state, recenter release.
    ("clear", 0, "Clear", 0, "idle", False),
    ("near-hover", .22, "Near", .5, "hover", False),
    ("contact-press", .48, "Contact", 1, "pressed", False),
    ("contact-release", .48, "Contact", 1, "hidden", True),
    ("separated", 0, "Clear", 0, "hidden", False),
    ("duplicate-neutral", .48, "Contact", 1, "hover", False),
    ("duplicate-press", .48, "Contact", 1, "pressed", False),
    ("duplicate-refused", .48, "Contact", 1, "hidden", False),
    ("duplicate-no-late-release", .48, "Contact", 1, "hidden", False),
    ("stale-neutral", .48, "Contact", 1, "hover", False),
    ("stale-press", .48, "Contact", 1, "pressed", False),
    ("stale-refused", .48, "Contact", 1, "hidden", False),
    ("loss-neutral", .48, "Contact", 1, "hover", False),
    ("loss-press", .48, "Contact", 1, "pressed", False),
    ("owner-lost", .48, "Unavailable", 0, "hidden", False),
    ("loss-no-late-release", .48, "Unavailable", 0, "hidden", False),
]
PALETTE = {"idle": (24, 43, 63), "hover": (14, 77, 87), "pressed": (255, 203, 93)}


def check(condition, context):
    if not condition:
        raise ValueError(context)


def near(actual, expected, label, tolerance=.002):
    check(type(actual) in (int, float) and math.isfinite(actual) and abs(actual - expected) <= tolerance, label)


def pixel(image, x, y):
    offset = 3 * (y * WIDTH + x)
    return tuple(image[offset:offset + 3])


def color_near(actual, expected, tolerance=4):
    return all(abs(a - e) <= tolerance for a, e in zip(actual, expected))


def bounds(z, eye):
    # Analytic projection of a .6 x .2 m rectangle at Z=1.
    eye_x = (-.032, .032)[eye]
    left = (-.72, -.68)[eye]
    distance = 1 - z
    return (
        ((-.3 - eye_x) / distance - left) * WIDTH / 1.4,
        (-.1 / distance + .5) * HEIGHT,
        ((.3 - eye_x) / distance - left) * WIDTH / 1.4,
        (.1 / distance + .5) * HEIGHT,
    )


def read_triplet(path, step, eye):
    images = tuple((path / f"{step}-{eye}-{stage}.rgb").read_bytes() for stage in ("raw", "world", "final"))
    check(all(len(image) == WIDTH * HEIGHT * 3 for image in images), f"{step}/{eye}: invalid image size")
    return images


def verify_pixels(images, step, eye, z, opacity, panel):
    raw, world, final = images
    check(color_near(pixel(raw, 58, 35), (184, 72, 44)), f"{step}/{eye}: warm world geometry")
    check(color_near(pixel(raw, 326, 35), (48, 132, 200)), f"{step}/{eye}: cool world geometry")
    factor = 1 - opacity
    check(all(abs(b - a * factor) <= 2 for a, b in zip(raw, world)), f"{step}/{eye}: world opacity")
    if panel == "hidden":
        check(final == world, f"{step}/{eye}: unexpected panel pixels")
        return None

    left, bottom, right, top = bounds(z, eye)
    changed = [i // 3 for i in range(0, len(world), 3) if final[i:i+3] != world[i:i+3]]
    check(len(changed) > .92 * (right - left) * (top - bottom), f"{step}/{eye}: panel coverage")
    xs, ys = zip(*((i % WIDTH, i // WIDTH) for i in changed))
    actual = min(xs), min(ys), max(xs) + 1, max(ys) + 1
    expected = left, bottom, right, top
    check(all(abs(a - e) <= 2 for a, e in zip(actual, expected)), f"{step}/{eye}: panel bounds {actual}")
    for u, expected_color in ((.12, PALETTE[panel]), (.78, PALETTE["idle"])):
        x = int(left + (right - left) * u)
        y = int(bottom + (top - bottom) * .66)
        check(color_near(pixel(final, x, y), expected_color, 8), f"{step}/{eye}: button fill")
    return (actual[0] + actual[2]) / 2


def verify(path):
    device = (path / "device.txt").read_text(encoding="utf-8").splitlines()
    check(len(device) == 3 and device[0] == "Direct3D11" and bool(device[1]) and device[2] == "2019.4.31f1",
          "Unexpected graphics device receipt")
    check((path / "cleanup.txt").read_text(encoding="utf-8") == "fixture resources destroyed\n", "Missing cleanup marker")
    rows = [json.loads(line) for line in (path / "frames.jsonl").read_text(encoding="utf-8").splitlines()]
    check(len(rows) == len(STATES), "Incorrect phase count")
    origin = (0, 0, 0)
    for row, (step, z, contact, opacity, panel, applied) in zip(rows, STATES):
        check((row["step"], row["contact"]) == (step, contact), f"{step}: phase/contact")
        check(row["visible"] is (panel != "hidden") and row["graphicsRestored"] is True, f"{step}: visibility/state")
        check(row["pending"] is False and row["applied"] is applied, f"{step}: shortcut state")
        check(row["action"] == ("Recenter" if applied else "None"), f"{step}: action")
        check(row["hover"] == ("Recenter" if panel in ("hover", "pressed") else "None"), f"{step}: hover")
        check(row["pressed"] == ("Recenter" if panel == "pressed" else "None"), f"{step}: press")
        near(row["opacity"], opacity, f"{step}: fade opacity")
        if applied:
            origin = (0, 1.6, .48)
        for field, expected in (("head", (0, 1.6, z)), ("origin", origin),
                                ("body", (0, 1, 0)), ("other", (12, 1, 0))):
            for axis, value in zip("xyz", expected):
                near(row[field][axis], value, f"{step}: {field}.{axis}")
        centers = [verify_pixels(read_triplet(path, step, eye), step, eye, z, opacity, panel) for eye in range(2)]
        if panel != "hidden":
            check(centers[0] - centers[1] > 23, f"{step}: eye disparity")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("captures", type=Path)
    verify(parser.parse_args().captures)
    print("Paired world fade, dedicated panel pixels, pointer action and restoration passed.")
