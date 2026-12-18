"""Compare the pinned Firewatch elevator pause UI with the game window and submitted eyes."""
import argparse
import json
from pathlib import Path

import numpy as np
from PIL import Image
import yaml

if __package__:
    from .compare_ui_pass import compare, read_rgb
    from .verify_simulated_launches import require
else:
    from compare_ui_pass import compare, read_rgb
    from verify_simulated_launches import require


def panel_sample(rgb, corners):
    # Sample the central 70% in panel space, visible in both canted eyes.
    # Project pixel centers using the recorded BL, TL, TR, BR view depths.
    points = np.array(corners, dtype=float, copy=True)
    require(points.shape == (4, 3) and np.isfinite(points).all() and
            np.all(points[:, 2] > 0), "Invalid panel corners")
    points[:, :2] *= points[:, 2:]
    v, u = np.mgrid[:180, 48:272]
    top_left, top_right, bottom_left = points[[1, 2, 0]]
    require(np.allclose(points[3], top_right+bottom_left-top_left, atol=.001),
            "Inconsistent projected panel")
    projected = (top_left + (top_right-top_left)*((u+.5)/320)[:, :, None]
                 + (bottom_left-top_left)*((v+.5)/180)[:, :, None])
    require(np.all(projected[:, :, 2] > 0), "Panel behind camera")
    x, y = np.floor(projected[:, :, :2]/projected[:, :, 2:]).astype(int).transpose(2, 0, 1)
    require(x.min() >= 0 and x.max() < rgb.shape[1] and y.min() >= 0 and y.max() < rgb.shape[0],
            "Central panel outside image")
    return rgb[len(rgb)-1-y, x]


def reticle_pixels(scene, final, corners, label):
    # Undo perspective division before finding the projected panel midpoint.
    points = np.asarray(corners, dtype=float)
    require(points.shape == (4, 3) and np.isfinite(points).all() and
            np.all(points[:, 2] > 0), "Invalid reticle panel")
    x, y = np.average(points[:, :2], axis=0, weights=points[:, 2])
    y = len(scene) - y
    require(scene.shape == final.shape == (1565, 1565, 3) and
            10 <= x < 1555 and 10 <= y < 1555, "Unexpected reticle geometry")
    rows, cols = np.mgrid[int(y)-9:int(y)+10, int(x)-9:int(x)+10]
    radius = np.hypot(cols+.5-x, rows+.5-y)
    bright = np.all(final[rows, cols].astype(int) - scene[rows, cols] > 30, axis=2)
    ring = bright & (radius >= 4) & (radius <= 7)
    require(32 <= ring.sum() <= 80 and not np.any(bright & ~ring) and
            all(np.any(ring & horizontal & vertical)
                for horizontal in (cols+.5 < x, cols+.5 >= x)
                for vertical in (rows+.5 < y, rows+.5 >= y)),
            f"{label} missing or displaced Firewatch reticle")
    return int(ring.sum())


def check_reticles(images, frame):
    capture = json.loads((images/f"capture-{frame}.json").read_bytes())
    regions = capture["panelCopyRegionsBottomLeft"]
    require(len(regions) == 2, "Expected both reticle panels")
    counts = []
    for i, region in enumerate(regions):
        scene, final = (read_rgb(images/f"{name}-{i}-{frame}.png", (1565, 1565))
                        for name in ("before-ui", "eye"))
        counts.append(reticle_pixels(scene, final, region["corners"], f"frame {frame} eye {i}"))
    return counts


def dimming(before, paused):
    darker = np.all(paused < before, axis=2)
    return np.mean(darker.reshape(10, -1), axis=1).round(4).tolist()


def match_dimming(eyes, windows):
    # Fixture-specific coverage check, not a brightness or color calibration.
    values = np.asarray([eyes, windows], dtype=float)
    require(values.shape == (2, 2, 10) and np.all((values >= .90) & (values <= 1)),
            "Expected full-height pause dimming")
    delta = np.max(np.abs(values[0, :, None, :] - values[1, None, :, :]))
    require(delta <= .05, "Pause dimming differs from game window")
    return round(float(delta), 4)


def check(folder):
    images = folder / "UnityVR-evidence"
    record = yaml.safe_load((folder/"session.yaml").read_bytes())
    resumed = yaml.safe_load((folder/"resumed.txt").read_bytes())
    windows, reports, reticles = {}, {}, {}
    last = 0
    for label in ("walk", "pause", "unpause"):
        status = yaml.safe_load((folder/f"desktop-{label}.yaml").read_bytes())
        require(status["run_id"] == record["run_id"] and status["process_id"] == int(record["process_id"])
                and status["rendering_active"] is True and status["submitted_pairs"] > last
                and status["acknowledged_revision"] == int(resumed["acknowledged_revision"])
                and status["game_preset"] == "firewatch-observed-menu-v1", "Wrong desktop session or order")
        last = status["submitted_pairs"]
        with Image.open(folder/f"desktop-{label}.png") as window:
            require(window.width*9 == window.height*16, "Unexpected window aspect")
            windows[label] = np.asarray(window.convert("RGB").resize((320, 180)))[:, 48:272]
        frame = int((folder/f"{label}.frame").read_text())
        report = compare(images, frame, require_panel=True)
        require(report["camera"] == "ActualCamera", "Unexpected game camera")
        reports[label] = [eye["excluded_black_pixels"] for eye in report["eyes"].values()]
        if label == "pause":
            pause_frame = frame
        else:
            reticles[label] = check_reticles(images, frame)
    capture = json.loads((images/f"capture-{pause_frame}.json").read_bytes())
    eye_bands = []
    for i, region in enumerate(capture["panelCopyRegionsBottomLeft"]):
        def read(name):
            with Image.open(images/f"{name}-{i}-{pause_frame}.png") as image:
                return np.asarray(image.convert("RGB"))
        scene, scratch, final = (read(k) for k in ("before-ui", "uncropped-ui", "eye"))
        black = np.all(scratch == 0, axis=2) & np.any(scene != 0, axis=2)
        require(np.array_equal(final[black], scene[black]),
                "Solid black overlay pixels leaked into the submitted view")
        eye_bands.append(dimming(panel_sample(scene, region["corners"]),
                                 panel_sample(final, region["corners"])))
    window_bands = [dimming(windows[k], windows["pause"]) for k in ("walk", "unpause")]
    return dict(excludedBlack=reports, maxCoverageDelta=match_dimming(eye_bands, window_bands),
                eyes=eye_bands, window=window_bands, reticlePixels=reticles)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("session", type=Path)
    print(json.dumps(check(parser.parse_args().session)))
