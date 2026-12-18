"""Compare pre-UI and submitted eye pixels for one local capture."""
import argparse
import json
from pathlib import Path

import numpy as np
from PIL import Image

if __package__:
    from .bitmap_storage import bitmap_root
else:
    from bitmap_storage import bitmap_root


def read_rgb(path, size):
    with Image.open(path) as image:
        if image.size != size:
            raise ValueError(f"Unexpected dimensions for {path.name}")
        return np.asarray(image.convert("RGB"))


def solid_bands(mask, x, width):
    # Report complete horizontal spans, excluding any row with holes or extra pixels.
    rows = np.flatnonzero(mask[:, x:x+width].all(axis=1) & (mask.sum(axis=1) == width))
    if not rows.size:
        return []
    return [[x, int(group[0]), width, len(group)]
            for group in np.split(rows, np.flatnonzero(np.diff(rows) != 1) + 1)]


def check_oblique_panel(scene, scratch, final, region):
    height, width = scene.shape[:2]
    corners = np.asarray(region["corners"], dtype=float)
    if (corners.shape != (4, 3) or not np.isfinite(corners).all() or
            np.any(corners[:, 2] <= 0) or type(region["runs"]) is not int):
        raise ValueError("Invalid panel projection")
    # Validate the entire integer vertex grid, independent of column clipping.
    y, x = np.ogrid[height:-1:-1, :width+1]
    vertices = np.ones((height+1, width+1), dtype=bool)
    for i, (ax, ay, _) in enumerate(corners):
        bx, by, _ = corners[(i+1) % 4]
        cx, cy, _ = corners[(i+2) % 4]
        if (bx-ax)*(cy-by) >= (by-ay)*(cx-bx):
            raise ValueError("Non-convex panel or invalid winding")
        vertices &= (bx-ax)*(y-ay) <= (by-ay)*(x-ax)
    panel = vertices[1:, 1:] & vertices[1:, :-1] & vertices[:-1, 1:] & vertices[:-1, :-1]
    nonempty = panel.any(axis=0)
    starts = np.r_[True, np.any(panel[:, 1:] != panel[:, :-1], axis=0)]
    runs = int(np.count_nonzero(starts & nonempty))
    if runs == 0 or runs != region["runs"]:
        raise ValueError("Panel run count mismatch")
    if (panel & np.any(final != scratch, axis=2)).any():
        raise ValueError("Final panel differs from scratch")
    if (~panel & np.any(final != scene, axis=2)).any():
        raise ValueError("UI changed pixels outside the panel")
    removed = np.any(scratch != final, axis=2)
    return dict(panel_runs=runs, panel_pixels=int(panel.sum()), excluded_pixels=int(removed.sum()),
                excluded_black_pixels=int((removed & np.all(scratch == 0, axis=2)).sum()))


def check_panel(scene, scratch, final, rect):
    if isinstance(rect, dict):
        return check_oblique_panel(scene, scratch, final, rect)
    height, width = scene.shape[:2]
    if not isinstance(rect, list) or len(rect) != 4 or any(type(v) is not int for v in rect):
        raise ValueError("Expected four integer panel coordinates")
    x, bottom, w, h = rect
    if min(x, bottom) < 0 or min(w, h) <= 0 or x+w > width or bottom+h > height:
        raise ValueError("Panel rectangle outside the eye")
    # Unity copy coordinates start at bottom left. The PNG starts at top left.
    y = height - bottom - h
    panel = np.s_[y:y+h, x:x+w]
    if not np.array_equal(final[panel], scratch[panel]):
        raise ValueError("Final panel differs from scratch")
    outside = np.any(final != scene, axis=2)
    outside[panel] = False
    if outside.any():
        raise ValueError("UI changed pixels outside the panel")
    removed = np.any(scratch != final, axis=2)
    black = removed & np.all(scratch == 0, axis=2)
    return dict(panel_xywh_top_left=[x, y, w, h], excluded_pixels=int(removed.sum()),
                solid_black_bands_xywh_top_left=solid_bands(black, x, w),
                excluded_black_pixels=int(black.sum()),
                excluded_black_above=int(black[:y].sum()), excluded_black_below=int(black[y+h:].sum()))


def compare(folder, frame, require_panel=False):
    capture = json.loads((folder / f"capture-{frame}.json").read_text(encoding="utf-8-sig"))
    details = json.loads((folder / f"capture-diagnostics-{frame}.json").read_text(encoding="utf-8-sig"))
    if capture["frame"] != frame or capture["gameFrame"] != details["gameFrame"]:
        raise ValueError("Capture frame mismatch")
    overlay = details["overlayCapture"]
    if not (capture["gameCameraRestored"] and overlay and overlay["afterImageEffects"]
            and overlay["selectedCount"] > 0 and overlay["restorationConflicts"] == 0):
        raise ValueError("Expected restored camera and isolated UI")
    size = capture["eyeWidth"], capture["eyeHeight"]
    rects = capture.get("panelCopyXYWHBottomLeft")
    if "panelCopyRegionsBottomLeft" in capture:
        if rects is not None:
            raise ValueError("Conflicting panel descriptions")
        rects = capture["panelCopyRegionsBottomLeft"]
    if require_panel and (capture.get("copyPanelOnly") is not True or
                          not isinstance(rects, list) or len(rects) != 2):
        raise ValueError("Expected both panel copies")
    eyes = {}
    for index, side in enumerate(("left", "right")):
        scene = read_rgb(folder / f"before-ui-{index}-{frame}.png", size)
        final = read_rgb(folder / f"eye-{index}-{frame}.png", size)
        submitted = read_rgb(bitmap_root(folder) / f"compositor-{side}-{frame}.bmp-submitted.bmp", size)
        if not np.array_equal(final, submitted[::-1]):
            raise ValueError(f"{side} eye submission mismatch")
        if not np.any(scene != scene[0, 0]):
            raise ValueError(f"{side} scene is uniform, cannot establish a useful comparison")
        changed = np.any(scene != final, axis=2)
        rows = np.flatnonzero(changed.any(axis=1))
        cols = np.flatnonzero(changed.any(axis=0))
        bounds = None
        if rows.size:
            bounds = [int(cols[0]), int(rows[0]), int(cols[-1])+1, int(rows[-1])+1]
        eyes[side] = dict(changed_pixels=int(changed.sum()), changed_bounds_xyxy_exclusive=bounds)
        if require_panel:
            scratch = read_rgb(folder / f"uncropped-ui-{index}-{frame}.png", size)
            eyes[side].update(check_panel(scene, scratch, final, rects[index]))
    return dict(frame=frame, camera=details["selectedCamera"], size=size, eyes=eyes,
                stereo_submission_checked=True, scope="panel_copy_rgb" if require_panel else "scene_to_final_rgb_only")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder", type=Path)
    parser.add_argument("frame", type=int, nargs="?")
    parser.add_argument("--all", action="store_true", help="Verify every pair in a complete simulator session")
    parser.add_argument("--require-panel", action="store_true",
                        help="Verify both full scratch targets against the exact projected coverage")
    args = parser.parse_args()
    if args.all == (args.frame is not None):
        parser.error("Specify either a frame number or --all")
    if args.all:
        if __package__:
            from .measure_simulated_eyes import completed_captures
        else:
            from measure_simulated_eyes import completed_captures
        result = [compare(args.folder, int(path.stem[8:]), args.require_panel)
                  for path in completed_captures(args.folder)]
    else:
        result = compare(args.folder, args.frame, args.require_panel)
    print(json.dumps(result))
