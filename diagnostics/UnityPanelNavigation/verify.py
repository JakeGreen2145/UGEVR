"""Read only the fixture artifacts. Coordinates use bottom-up Unity RGB24."""
import argparse
from pathlib import Path

WIDTH, HEIGHT = 800, 600
WHITE = bytes((248, 252, 255))
ACCENT = bytes((88, 231, 213))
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
OWNED_TRACE = """owned-gameplay None None fixed 0 1
owned-neutral None None fixed 0 1
owned-open-held PreviewFixed Fixed fixed 0 2
owned-still-held PreviewFixed Fixed fixed 0 2
owned-release PreviewFixed Fixed fixed 0 2
owned-right PreviewFollow Fixed fixed 0 2
owned-preview-neutral PreviewFollow Fixed fixed 0 2
owned-preview PreviewFollow HeadFollow fixed 0 2
owned-loss None None fixed 0 2
owned-unarmed None None fixed 0 2
owned-rearm None None fixed 0 2
owned-open PreviewFixed Fixed fixed 0 2
owned-apply-neutral PreviewFixed Fixed fixed 0 2
owned-apply-right PreviewFollow Fixed fixed 0 2
owned-apply-preview-neutral PreviewFollow Fixed fixed 0 2
owned-apply-preview PreviewFollow HeadFollow fixed 0 2
owned-down-neutral PreviewFollow HeadFollow fixed 0 2
owned-down Cancel HeadFollow fixed 0 2
owned-left-neutral Cancel HeadFollow fixed 0 2
owned-left Apply HeadFollow fixed 0 2
owned-submit-neutral Apply HeadFollow fixed 0 2
owned-applied None None head-follow 0 2
owned-reopen-neutral None None head-follow 0 2
owned-reopen PreviewFollow HeadFollow head-follow 0 2
"""
OWNED_PAIRS = {"owned-preview", "owned-loss", "owned-applied", "owned-reopen"}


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
    selected = "PreviewFixed" if preview == "Fixed" else "PreviewFollow"
    for button, (u, v) in BUTTONS.items():
        x = int(cx + (u + 15 - 300) * .4)
        if button in (focus, selected):
            edge = int(cy + (100 - v - 2.5) * .3)
            if pixel(image, x, edge) != (WHITE if button == focus else ACCENT):
                raise ValueError("Wrong focus or preview border for " + button)
        interior = int(cy + (100 - v - 12) * .3)
        fill = (14, 77, 87) if button in (focus, selected) else (24, 43, 63)
        if pixel(image, x, interior) != bytes(fill):
            raise ValueError("Wrong focus or preview color for " + button)


def check_owned_trace(trace, status):
    if trace != OWNED_TRACE:
        raise ValueError("Owned navigation, gameplay or session trace mismatch")
    fields = [line for line in status.splitlines() if line.startswith("panel_placement:")]
    if fields != ["panel_placement: 'head-follow'"]:
        raise ValueError("Final placement heartbeat mismatch")


def verify(root):
    expected = {"trace.txt", "released.txt", "owned-trace.txt", "owned-session"}
    if (root / "trace.txt").read_text() != TRACE or (root / "released.txt").read_text() != "released\n":
        raise ValueError("Trace or teardown mismatch")
    session = root / "owned-session"
    if session.is_symlink() or not session.is_dir():
        raise ValueError("Missing owned session evidence directory")
    session_files = list(session.iterdir())
    if {entry.name for entry in session_files} != {"injector-status.yaml", "injector-timeline.yaml"} or any(
            not entry.is_file() or entry.is_symlink() for entry in session_files):
        raise ValueError("Unexpected owned session evidence inventory")
    check_owned_trace((root / "owned-trace.txt").read_text(),
                      (session / "injector-status.yaml").read_text())
    model_rows = [row.split()[:3] for row in TRACE.splitlines()]
    owned_rows = [row.split()[:3] for row in OWNED_TRACE.splitlines()]
    for name, focus, preview in model_rows + [row for row in owned_rows if row[0] in OWNED_PAIRS]:
        for eye in range(2):
            filename = f"{name}-{eye}.rgb"
            expected.add(filename)
            try:
                inspect_eye((root / filename).read_bytes(), eye, focus, preview)
            except ValueError as error:
                raise ValueError(f"{filename}: {error}") from error
    if {entry.name for entry in root.iterdir()} != expected or any(
            entry != session and (not entry.is_file() or entry.is_symlink()) for entry in root.iterdir()):
        raise ValueError("Unexpected evidence inventory")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("evidence", type=Path)
    verify(parser.parse_args().evidence)
    print("PASS panel navigation trace, paired eye geometry, and teardown")
