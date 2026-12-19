"""Read-only image oracle for separately scheduled renderer visibility passes."""

import argparse
from pathlib import Path


WIDTH, HEIGHT = 160, 120
RGB_LENGTH = WIDTH * HEIGHT * 3
LEGACY_MARKERS = (
    "image baseline_left", "image baseline_right", "image baseline_shadow",
    "image baseline_additional", "image control_shadow_off", "image control_shadow_restored",
    "reload refused", "image reload_fallback_left", "image hidden_left", "image hidden_right",
    "pair complete", "image after_shadow", "image after_additional", "image after_left",
    "image fault_left", "fault pair discarded", "image fault_shadow", "image fault_additional",
    "image fault_restored_left", "unsave refused", "image revoked_left", "complete",
)
SLOT_MARKERS = {
    "image hidden_right": "slots hidden pair unchanged",
    "image after_additional": "slots pair restored",
    "image fault_left": "slots hidden fault unchanged",
    "image fault_additional": "slots fault restored",
}
MARKERS = tuple(line for marker in LEGACY_MARKERS
                for line in ((marker, SLOT_MARKERS[marker]) if marker in SLOT_MARKERS else (marker,)))
IMAGES = tuple(line.removeprefix("image ") for line in MARKERS if line.startswith("image "))
GREEN = bytes((0, 255, 0))
CYAN = bytes((0, 255, 255))
# Body bounds contain the entire projected box for each orthographic eye, with rasterization margin.
# Each capture also has a distinct clear color identifying its camera.
EYES = {
    "left": ((19, 45, 46, 75), (29, 35, 57, 63), (145, 151, 57, 63), bytes((0, 0, 0))),
    "right": ((11, 37, 46, 75), (21, 27, 57, 63), (137, 143, 57, 63), bytes((0, 0, 255))),
    "additional": ((0, 0, 0, 0), (25, 31, 57, 63), (141, 147, 57, 63), bytes((255, 0, 0))),
}
BODY_SHADOW = (92, 96, 58, 62)
LIT_CONTROL = (100, 104, 85, 89)
# The meshes meet at the body center. Sample interiors on either side, away from the seam.
SLOT_PIXELS = {
    "left": ((25, 29, 57, 63), (35, 39, 57, 63)),
    "right": ((17, 21, 57, 63), (27, 31, 57, 63)),
    "additional": ((21, 25, 57, 63), (31, 35, 57, 63)),
}
SIBLING_AREAS = {
    "left": (136, 160, 46, 75),
    "right": (128, 153, 46, 75),
    "additional": (132, 157, 46, 75),
}
SIBLING_CAPTURES = {
    "left": ("hidden_left", "reload_fallback_left", "after_left", "fault_left", "fault_restored_left", "revoked_left"),
    "right": ("hidden_right",),
    "additional": ("after_additional", "fault_additional"),
}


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


def verify(images, markers, *, legacy=False):
    expected_markers = LEGACY_MARKERS if legacy else MARKERS
    require(tuple(markers) == expected_markers, "pass or material markers are missing, reordered or include an accepted fault pair")
    require(set(images) == set(IMAGES), "missing or unexpected pass image")
    require(all(len(image) == RGB_LENGTH for image in images.values()), "invalid RGB24 image length")
    for view, (bounds, body, sibling, background) in EYES.items():
        ordinary = images[f"baseline_{view}"]
        require_color(ordinary, (0, 4, 0, 4), background, f"{view} camera identity")
        if legacy:
            require_color(ordinary, body, GREEN, f"{view} baseline body absent")
        else:
            first, second = SLOT_PIXELS[view]
            require_color(ordinary, first, GREEN, f"{view} body slot 0 absent")
            require_color(ordinary, second, CYAN, f"{view} body slot 1 absent")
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

    sibling_counts = {}
    if not legacy:
        for view, captures in SIBLING_CAPTURES.items():
            area = SIBLING_AREAS[view]
            reference = tuple(region(images[f"baseline_{view}"], area))
            count = reference.count(GREEN)
            require(count >= 350, f"{view} shared sibling has insufficient visible green pixels")
            for name in captures:
                require(tuple(region(images[name], area)) == reference, f"{name} shared sibling changed")
            sibling_counts[view] = count
    return sibling_counts


def replay(folder, *, legacy=False):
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
    return verify(images, markers, legacy=legacy)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder", type=Path)
    parser.add_argument("--legacy-single-slot", action="store_true", help="Replay the original e17c7ff capture schema")
    args = parser.parse_args()
    try:
        counts = replay(args.folder, legacy=args.legacy_single_slot)
    except (ValueError, OSError) as error:
        parser.exit(1, f"Visibility replay refused: {error}\n")
    print("Separate-pass visibility replay passed.")
    if counts:
        print("Shared sibling green pixels: " + ", ".join(f"{view}={n}" for view, n in counts.items()))


if __name__ == "__main__":
    main()
