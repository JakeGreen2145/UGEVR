"""Read only the fixture artifacts. Coordinates use bottom-up Unity RGB24."""
import argparse
from pathlib import Path

WIDTH, HEIGHT = 800, 600
WHITE = bytes((248, 252, 255))
ACCENT = bytes((88, 231, 213))
IDLE = bytes((84, 110, 134))
BACKGROUNDS = (bytes((255, 0, 0)), bytes((0, 0, 255)))
BUTTONS = {"PreviewFixed": (20, 20), "PreviewFollow": (310, 20),
           "Apply": (20, 110), "Cancel": (310, 110)}
# Name, focus, preview, committed choice, returned action.
TRACE = """baseline None Fixed Fixed None
opening-held PreviewFixed Fixed Fixed None
first-neutral PreviewFixed Fixed Fixed None
focus-follow PreviewFollow Fixed Fixed None
held-follow PreviewFollow Fixed Fixed None
before-preview PreviewFollow Fixed Fixed None
preview-follow PreviewFollow HeadFollow Fixed PreviewFollow
before-back PreviewFollow HeadFollow Fixed None
back None Fixed Fixed Cancel
restart-neutral PreviewFixed Fixed Fixed None
restart-right PreviewFollow Fixed Fixed None
restart-release PreviewFollow Fixed Fixed None
restart-preview PreviewFollow HeadFollow Fixed PreviewFollow
source-loss None Fixed Fixed None
reopen-held PreviewFixed Fixed Fixed None
apply-neutral PreviewFixed Fixed Fixed None
apply-right PreviewFollow Fixed Fixed None
apply-release-right PreviewFollow Fixed Fixed None
apply-preview PreviewFollow HeadFollow Fixed PreviewFollow
apply-release-preview PreviewFollow HeadFollow Fixed None
apply-down Cancel HeadFollow Fixed None
apply-release-down Cancel HeadFollow Fixed None
apply-left Apply HeadFollow Fixed None
apply-release-left Apply HeadFollow Fixed None
apply None HeadFollow HeadFollow Apply
committed-focus PreviewFollow HeadFollow HeadFollow None
"""


def center(eye):
    # 1 m plane, eye offsets +/-32 mm, raw frusta [-1.2,.8], [-.8,1.2].
    return (492.8, 307.2)[eye], 300


def pixel(image, x, y):
    offset = (y * WIDTH + x) * 3
    return image[offset:offset + 3]


def inspect_eye(image, eye, focus, preview):
    if len(image) != WIDTH * HEIGHT * 3:
        raise ValueError("Wrong RGB24 length")
    background = BACKGROUNDS[eye]
    original = background * WIDTH
    if focus == "None":
        if image != original * HEIGHT:
            raise ValueError("Hidden frame changed scene pixels")
        return

    cx, cy = center(eye)
    left, right = round(cx - 120), round(cx + 120)
    for y in range(HEIGHT):
        start = y * WIDTH * 3
        row = image[start:start + WIDTH * 3]
        if y < cy - 31 or y >= cy + 31:
            if row != original:
                raise ValueError("Draw escaped vertical bounds")
        elif row[:(left - 1) * 3] != original[:(left - 1) * 3] or row[(right + 1) * 3:] != original[(right + 1) * 3:]:
            raise ValueError("Draw escaped horizontal bounds")
        if cy - 29 <= y < cy + 29:
            if any(pixel(image, x, y) == background for x in range(left + 1, right - 1)):
                raise ValueError("Missing panel interior")
    for button, (u, v) in BUTTONS.items():
        x = int(cx + (u + 15 - 300) * .4)
        # Sample the left border for idle controls (2 texels) using a patch
        # of the flat interior instead. Focus/preview use a 5-texel top edge.
        y = int(cy + (100 - v - 2.5) * .3)
        if button == focus:
            expected = WHITE
        elif button == ("PreviewFixed" if preview == "Fixed" else "PreviewFollow"):
            expected = ACCENT
        else:
            expected = bytes((24, 43, 63))
            y = int(cy + (100 - v - 12) * .3)
        if pixel(image, x, y) != expected:
            raise ValueError("Wrong focus or preview color for " + button)


def verify(root):
    expected = {"trace.txt", "released.txt"}
    if (root / "trace.txt").read_text() != TRACE or (root / "released.txt").read_text() != "released\n":
        raise ValueError("Trace or teardown mismatch")
    for row in TRACE.splitlines():
        name, focus, preview, _, _ = row.split()
        for eye in range(2):
            filename = f"{name}-{eye}.rgb"
            expected.add(filename)
            try:
                inspect_eye((root / filename).read_bytes(), eye, focus, preview)
            except ValueError as error:
                raise ValueError(f"{filename}: {error}") from error
    if {entry.name for entry in root.iterdir() if entry.is_file()} != expected or any(
            not entry.is_file() or entry.is_symlink() for entry in root.iterdir()):
        raise ValueError("Unexpected evidence inventory")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("evidence", type=Path)
    verify(parser.parse_args().evidence)
    print("PASS panel navigation trace, paired eye geometry, and teardown")
