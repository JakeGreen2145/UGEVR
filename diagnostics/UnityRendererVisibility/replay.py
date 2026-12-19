"""Read-only image oracle for separately scheduled renderer visibility passes."""

import argparse
from pathlib import Path


WIDTH, HEIGHT = 160, 120
RGB_LENGTH = WIDTH * HEIGHT * 3
MARKERS = (
    "image baseline_left", "image baseline_right", "image baseline_shadow",
    "image baseline_additional", "image control_shadow_off", "image control_shadow_restored",
    "reload refused", "image reload_fallback_left", "image hidden_left", "image hidden_right",
    "pair complete", "image after_shadow", "image after_additional", "image after_left",
    "image fault_left", "fault pair discarded", "image fault_shadow", "image fault_additional",
    "image fault_restored_left", "unsave refused", "image revoked_left", "complete",
)
IMAGES = tuple(line.removeprefix("image ") for line in MARKERS if line.startswith("image "))
GREEN = bytes((0, 255, 0))
# Body bounds contain the entire projected box for each orthographic eye, with rasterization margin.
# Each capture also has a distinct clear color identifying its camera.
EYES = {
    "left": ((19, 45, 46, 75), (29, 35, 57, 63), (145, 151, 57, 63), bytes((0, 0, 0))),
    "right": ((11, 37, 46, 75), (21, 27, 57, 63), (137, 143, 57, 63), bytes((0, 0, 255))),
    "additional": ((0, 0, 0, 0), (25, 31, 57, 63), (141, 147, 57, 63), bytes((255, 0, 0))),
}
BODY_SHADOW = (92, 96, 58, 62)
LIT_CONTROL = (100, 104, 85, 89)


def require(condition, reason):
    if not condition:
        raise ValueError(reason)


def region(image, box):
    x0, x1, y0, y1 = box
    for y in range(y0, y1):
        for x in range(x0, x1):
            start = (y * WIDTH + x) * 3
            yield image[start:start + 3]


def require_color(image, box, color, reason):
    require(all(pixel == color for pixel in region(image, box)), reason)


def without_body(image, box, background):
    x0, x1, y0, y1 = box
    result = bytearray(image)
    replacement = background * (x1 - x0)
    for y in range(y0, y1):
        start = (y * WIDTH + x0) * 3
        result[start:start + len(replacement)] = replacement
    return bytes(result)


def luminance_range(image, box):
    levels = [sum(pixel) / 3 for pixel in region(image, box)]
    return min(levels), max(levels)


def verify(images, markers):
    require(tuple(markers) == MARKERS, "pass markers are missing, reordered or include an accepted fault pair")
    require(set(images) == set(IMAGES), "missing or unexpected pass image")
    require(all(len(image) == RGB_LENGTH for image in images.values()), "invalid RGB24 image length")
    for view, (bounds, body, sibling, background) in EYES.items():
        ordinary = images[f"baseline_{view}"]
        require_color(ordinary, (0, 4, 0, 4), background, f"{view} camera identity")
        require_color(ordinary, body, GREEN, f"{view} baseline body absent")
        require_color(ordinary, sibling, GREEN, f"{view} baseline sibling absent")
        if view != "additional":
            hidden = images[f"hidden_{view}"]
            require(hidden == without_body(ordinary, bounds, background), f"{view} hidden image mismatch")

    shadow = images["baseline_shadow"]
    off = images["control_shadow_off"]
    lit_min, _ = luminance_range(shadow, LIT_CONTROL)
    _, shadow_max = luminance_range(shadow, BODY_SHADOW)
    off_min, _ = luminance_range(off, BODY_SHADOW)
    require(lit_min - shadow_max >= 16 and off_min - shadow_max >= 16,
            "selected shadow or shadow-off sensitivity missing")
    require(tuple(region(shadow, LIT_CONTROL)) == tuple(region(off, LIT_CONTROL)),
            "shadow-off changed the lit control")
    for name in ("control_shadow_restored", "after_shadow", "fault_shadow"):
        require(images[name] == shadow, f"{name} differs from the shadow baseline")
    for name in ("after_additional", "fault_additional"):
        require(images[name] == images["baseline_additional"], f"{name} differs from the additional baseline")
    for name in ("reload_fallback_left", "after_left", "fault_restored_left", "revoked_left"):
        require(images[name] == images["baseline_left"], f"{name} differs from the ordinary color baseline")
    require(images["fault_left"] == images["hidden_left"], "fault did not occur after the first hidden eye")


def replay(folder):
    paths = {path.stem: path for path in folder.glob("*.rgb")}
    require(set(paths) == set(IMAGES), "missing or unexpected pass image")
    images = {}
    for name, path in paths.items():
        with path.open("rb") as capture:
            images[name] = capture.read(RGB_LENGTH + 1)
    with (folder / "markers.txt").open("rb") as sequence:
        raw = sequence.read(4097)
    require(len(raw) <= 4096, "pass marker file exceeds the fixture limit")
    markers = raw.decode("ascii").splitlines()
    verify(images, markers)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder", type=Path)
    args = parser.parse_args()
    try:
        replay(args.folder)
    except (ValueError, OSError) as error:
        parser.exit(1, f"Visibility replay refused: {error}\n")
    print("Separate-pass visibility replay passed.")


if __name__ == "__main__":
    main()
