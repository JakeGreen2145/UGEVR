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
DISPLAY_TRACE = """stereo
hud-hidden
unsupported-refused
ancestor-refused
foreign-camera-refused
flat
stereo-moved
flat-moved
returned
restored
"""
DISPLAY_PAIRS = ("stereo", "hud-hidden", "flat", "stereo-moved", "flat-moved", "returned")
HUD_PAIRS = (
    "ordinary-open", "ordinary-moved", "fixed-open", "fixed-moved",
    "follow-open", "follow-moved", "follow-half", "follow-zero",
)
HUD_ROUTE_TRACE = """root-screen-overlay-borrowed
screen-camera-unborrowed
world-space-unborrowed
imgui-desktop-repaint-only
alpha-and-canvas-restored
"""
GREEN = bytes((0, 255, 0))
CYAN = bytes((0, 255, 255))
YELLOW = bytes((255, 255, 0))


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


def color_bounds(image, color):
    left, bottom, right, top = WIDTH, HEIGHT, -1, -1
    offset = image.find(color)
    while offset >= 0:
        if offset % 3 == 0:
            row, col = divmod(offset // 3, WIDTH)
            left, bottom = min(left, col), min(bottom, row)
            right, top = max(right, col), max(top, row)
        offset = image.find(color, offset + 1)
    return None if right < 0 else (left, bottom, right + 1, top + 1)


def color_pixels(image, color):
    offsets = []
    offset = image.find(color)
    while offset >= 0:
        if offset % 3 == 0:
            offsets.append(offset)
        offset = image.find(color, offset + 1)
    return offsets


def check_outside_hud(reference, image, bounds):
    left, bottom, right, top = bounds
    left, right = max(0, left - 2) * 3, min(WIDTH, right + 2) * 3
    for y in range(HEIGHT):
        row = y * WIDTH * 3
        end = row + WIDTH * 3
        if bottom - 2 <= y < top + 2:
            equal = (reference[row:row + left] == image[row:row + left] and
                     reference[row + right:end] == image[row + right:end])
        else:
            equal = reference[row:end] == image[row:end]
        if not equal:
            raise ValueError("Pixels changed outside the captured HUD footprint")


def check_hud_visibility(stereo, hidden):
    hud = color_bounds(stereo, GREEN)
    if hud is None or color_bounds(hidden, GREEN) is not None:
        raise ValueError("Captured HUD visibility toggle failed")
    world = color_pixels(stereo, CYAN)
    if not world or color_pixels(hidden, CYAN) != world:
        raise ValueError("World UI changed with captured HUD visibility")

    # The exact green interior defines the HUD footprint. A two-pixel border
    # admits raster edges without ignoring differences elsewhere in the eye.
    check_outside_hud(stereo, hidden, hud)

def check_flat_eye(image, mono, eye):
    # Independent projection of a 1.8 m, 4:3 plane 2 m ahead with
    # +/- 32 mm eye translations and the fixture's two horizontal frusta.
    left = (306.4, 133.6)[eye]
    bottom = 198.75
    right, top = left + 360, bottom + 202.5
    stride = WIDTH * 3
    black = bytes(stride)
    for y in range(HEIGHT):
        row = image[y * stride:(y + 1) * stride]
        if y < int(bottom) - 1 or y >= round(top) + 1:
            if row != black:
                raise ValueError("Flat display escaped vertical bounds")
        elif any(row[:(int(left) - 1) * 3]) or any(row[(round(right) + 1) * 3:]):
            raise ValueError("Flat display escaped horizontal bounds")
    for color in (GREEN, CYAN):
        source = color_bounds(mono, color)
        actual = color_bounds(image, color)
        if source is None or actual is None:
            raise ValueError("Missing flat HUD or world marker")
        x0, y0, x1, y1 = source
        expected = (left + x0 * .45, bottom + y0 * .3375,
                    left + x1 * .45, bottom + y1 * .3375)
        if any(abs(a - e) > 3 for a, e in zip(actual, expected)):
            raise ValueError("Wrong flat marker projection")


def check_display_frames(read):
    mono = read("mono.rgb")
    for eye in range(2):
        stereo, hidden, flat, moved, flat_moved, returned = (
            read(f"{case}-{eye}.rgb") for case in DISPLAY_PAIRS
        )
        if any(len(image) != WIDTH * HEIGHT * 3 for image in
               (mono, stereo, hidden, flat, moved, flat_moved, returned)):
            raise ValueError("Wrong display RGB24 length")
        if any(color_bounds(image, YELLOW) is not None for image in
               (mono, stereo, hidden, flat, moved, flat_moved, returned)):
            raise ValueError("Unrelated display HUD leaked")
        check_hud_visibility(stereo, hidden)
        world = color_bounds(stereo, CYAN)
        moved_world = color_bounds(moved, CYAN)
        if moved_world is None or moved_world == world or flat != flat_moved:
            raise ValueError("Head motion did not separate stereo and flat presentation")
        if returned != stereo:
            raise ValueError("Returned stereo differs from original")
        check_flat_eye(flat, mono, eye)


def check_hud_presentation(read):
    for eye in range(2):
        ordinary, moved, fixed_open, fixed_moved, follow_open, follow_moved, half, zero = (
            read(f"{case}-{eye}.rgb") for case in HUD_PAIRS
        )
        if any(len(image) != WIDTH * HEIGHT * 3 for image in
               (ordinary, moved, fixed_open, fixed_moved, follow_open, follow_moved, half, zero)):
            raise ValueError("Wrong HUD presentation RGB24 length")
        if any(color_pixels(image, bytes((0, 0, 255))) for image in
               (ordinary, moved, fixed_open, fixed_moved, follow_open, follow_moved, half, zero)):
            raise ValueError("Desktop IMGUI marker leaked into the eyes")
        for baseline in (ordinary, moved):
            if color_bounds(baseline, GREEN) is not None:
                raise ValueError("Captured HUD leaked into ordinary eye rendering")
            if not color_pixels(baseline, CYAN) or not color_pixels(baseline, bytes((255, 0, 255))):
                raise ValueError("Ordinary camera or world UI marker missing")
        if color_pixels(ordinary, CYAN) == color_pixels(moved, CYAN):
            raise ValueError("Authored head motion did not move world UI")
        # Parallel frusta have 400 pixels per unit slope, with +/-32 mm
        # eye offsets. A centered 0.2 m marker is 1.5 m from the eye.
        center_x = (480 + 400 * .032 / 1.5, 320 - 400 * .032 / 1.5)[eye]
        for baseline, frame, expected_x in (
            (ordinary, fixed_open, center_x), (moved, fixed_moved, center_x - 80),
            (ordinary, follow_open, center_x), (moved, follow_moved, center_x),
        ):
            bounds = color_bounds(frame, GREEN)
            if bounds is None:
                raise ValueError("Borrowed HUD marker missing")
            x0, y0, x1, y1 = bounds
            if (abs((x0 + x1) / 2 - expected_x) > 2 or abs((y0 + y1) / 2 - 300) > 2 or
                    abs(x1 - x0 - 400 * .2 / 1.5) > 3 or abs(y1 - y0 - 300 * .2 / 1.5) > 3):
                raise ValueError("Wrong fixed or following HUD eye geometry")
            if any(color_pixels(frame, color) != color_pixels(baseline, color)
                   for color in (CYAN, bytes((255, 0, 255)))):
                raise ValueError("Camera or world UI changed during HUD capture")
            check_outside_hud(baseline, frame, bounds)
        bounds = color_bounds(follow_moved, GREEN)
        if zero != moved:
            raise ValueError("Zero-opacity HUD changed the ordinary eye")
        check_outside_hud(moved, half, bounds)
        x0, y0, x1, y1 = bounds
        for y in range(y0 + 2, y1 - 2):
            for x in range(x0 + 2, x1 - 2):
                if pixel(moved, x, y) != b"\0\0\0":
                    raise ValueError("HUD opacity patch overlaps ordinary scene content")
                red, green, blue = pixel(half, x, y)
                if red != 0 or blue != 0 or not 126 <= green <= 129:
                    raise ValueError("Wrong half-opacity HUD blend")


def verify_hud_presentation(directory):
    expected = {"route-trace.txt"} | {f"{case}-{eye}.rgb" for case in HUD_PAIRS for eye in range(2)}
    if directory.is_symlink() or not directory.is_dir() or {
        file.name for file in directory.iterdir()
    } != expected or any(not file.is_file() or file.is_symlink() for file in directory.iterdir()):
        raise ValueError("Unexpected HUD presentation evidence inventory")
    if (directory / "route-trace.txt").read_text() != HUD_ROUTE_TRACE:
        raise ValueError("HUD presentation route or restoration trace mismatch")
    check_hud_presentation(lambda filename: (directory / filename).read_bytes())


SCREEN_CAPTURE_TRACE = """screen-camera-opaque
screen-camera-half
foreign-layer-refused
stereo-target-refused
ordinary-state-retained
"""
SCREEN_CAPTURE_FILES = {"capture-trace.txt", "opaque.rgba", "half.rgba"} | {
    f"ordinary-{phase}-{eye}.rgb" for phase in ("before", "after") for eye in range(2)
}


def check_screen_camera_capture(read):
    width, height = 256, 192
    transparent = bytes(4)
    opaque, half = (read(name) for name in ("opaque.rgba", "half.rgba"))
    if any(len(image) != width * height * 4 for image in (opaque, half)):
        raise ValueError("Wrong isolated screen-camera RGBA32 size")
    for y in range(height):
        for x in range(width):
            offset = (y * width + x) * 4
            full_pixel = opaque[offset:offset + 4]
            half_pixel = half[offset:offset + 4]
            if 98 <= x < 158 and 66 <= y < 126:
                # The dedicated shader writes premultiplied RGB with
                # separate coverage alpha over the transparent clear.
                if full_pixel != bytes((255, 0, 0, 255)):
                    raise ValueError("Isolated opaque HUD interior differs")
                red, green, blue, alpha = half_pixel
                if green or blue or not (126 <= red <= 129 and 126 <= alpha <= 129):
                    raise ValueError("Isolated half-alpha HUD interior differs")
            elif not (94 <= x < 162 and 62 <= y < 130):
                if full_pixel != transparent or half_pixel != transparent:
                    raise ValueError("Ordinary scene leaked into isolated HUD target")
    for eye in range(2):
        before = read(f"ordinary-before-{eye}.rgb")
        after = read(f"ordinary-after-{eye}.rgb")
        if any(len(image) != WIDTH * HEIGHT * 3 for image in (before, after)):
            raise ValueError("Wrong ordinary eye RGB24 size")
        if not color_pixels(before, CYAN) or not color_pixels(before, bytes((255, 0, 255))):
            raise ValueError("Ordinary world or screen-camera control missing")
        if color_pixels(before, bytes((255, 0, 0))):
            raise ValueError("Isolated screen-camera HUD leaked into ordinary eyes")
        if before != after:
            raise ValueError("Ordinary eye differed after screen-camera capture")


def verify_screen_camera_capture(directory):
    if directory.is_symlink() or not directory.is_dir() or {
        child.name for child in directory.iterdir()
    } != SCREEN_CAPTURE_FILES or any(not child.is_file() or child.is_symlink() for child in directory.iterdir()):
        raise ValueError("Unexpected screen-camera HUD evidence inventory")
    if (directory / "capture-trace.txt").read_text() != SCREEN_CAPTURE_TRACE:
        raise ValueError("Screen-camera capture refusal or routing trace mismatch")
    check_screen_camera_capture(lambda filename: (directory / filename).read_bytes())


def verify_display(directory):
    expected = {"mono.rgb", "display-trace.txt"} | {
        f"{case}-{eye}.rgb" for case in DISPLAY_PAIRS for eye in range(2)
    }
    if directory.is_symlink() or not directory.is_dir() or {
        file.name for file in directory.iterdir()
    } != expected | {"hud-presentation", "screen-camera-hud"} or any(
            not (directory / name).is_file() or (directory / name).is_symlink() for name in expected):
        raise ValueError("Unexpected display-transition evidence inventory")
    if (directory / "display-trace.txt").read_text() != DISPLAY_TRACE:
        raise ValueError("Display-transition refusal or restoration trace mismatch")
    check_display_frames(lambda filename: (directory / filename).read_bytes())
    verify_hud_presentation(directory / "hud-presentation")
    verify_screen_camera_capture(directory / "screen-camera-hud")


def verify(root):
    expected = {"trace.txt", "released.txt", "owned-trace.txt", "owned-session", "display-transitions"}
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
    display = root / "display-transitions"
    verify_display(display)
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
            entry not in (session, display) and (not entry.is_file() or entry.is_symlink()) for entry in root.iterdir()):
        raise ValueError("Unexpected evidence inventory")


IMGUI_TRACE = (
    "desktop-repaint-positive\nordinary-skipped 0\nprivate 1\nfault-discarded 2\nrecovered 3\n"
    "repaint-count-unchanged\nactive-target-srgb-culling-restored\n"
)
IMGUI_ORDINARY = ("ordinary-before", "ordinary-refused", "ordinary-after-fault", "ordinary-matrix-canary")
IMGUI_PRIVATE = ("private", "private-recovered")


def check_cooperative_imgui(images, trace, released):
    if trace != IMGUI_TRACE or released != "released\n":
        raise ValueError("Cooperative IMGUI repaint, fault, restoration or release receipt mismatch")
    for names, bounds, rgba in (
        (IMGUI_ORDINARY, (4, 4, 12, 12), bytes((0, 0, 255, 255))),
        (IMGUI_PRIVATE, (16, 12, 48, 36), bytes((0, 255, 0, 255))),
    ):
        x0, y0, x1, y1 = bounds
        expected = b"".join(
            rgba if x0 <= x < x1 and y0 <= y < y1 else bytes(4)
            for y in range(48) for x in range(64)
        )
        for name in names:
            if images(name + ".rgba") != expected:
                raise ValueError(f"{name}: cooperative IMGUI pixel mismatch")


def verify_cooperative_imgui(root):
    expected = {name + ".rgba" for name in IMGUI_ORDINARY + IMGUI_PRIVATE}
    expected.update({"imgui-trace.txt", "released.txt"})
    entries = list(root.iterdir())
    if {entry.name for entry in entries} != expected or any(
            entry.is_symlink() or not entry.is_file() for entry in entries):
        raise ValueError("Unexpected cooperative IMGUI evidence inventory")
    check_cooperative_imgui(lambda name: (root / name).read_bytes(),
                            (root / "imgui-trace.txt").read_text(), (root / "released.txt").read_text())


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("evidence", type=Path)
    parser.add_argument("--cooperative-imgui", action="store_true")
    args = parser.parse_args()
    if args.cooperative_imgui:
        verify_cooperative_imgui(args.evidence)
        print("PASS cooperative IMGUI private pixels, repaint exclusion, and teardown")
    else:
        verify(args.evidence)
        print("PASS panel navigation trace, paired eye geometry, and teardown")
