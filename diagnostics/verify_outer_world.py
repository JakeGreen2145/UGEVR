"""Audit a recorded Outer Wilds campfire and platform simulator session."""
import argparse
from datetime import datetime
import filecmp
import json
from pathlib import Path
import re
import subprocess
import sys
import tempfile

import numpy as np
from PIL import Image

if __package__:
    from .measure_simulated_eyes import audit
    from .verify_outer_menu import simulated_hands
    from .verify_live_tracking import PRESETS, check_pair, check_recenter_frames, fixture_rotation
    from .verify_simulated_launches import payload_hashes, require, verify_session
else:
    from measure_simulated_eyes import audit
    from verify_outer_menu import simulated_hands
    from verify_live_tracking import PRESETS, check_pair, check_recenter_frames, fixture_rotation
    from verify_simulated_launches import payload_hashes, require, verify_session


def verify_sweep(folder, name, first, last, pid, check_views=False, report_failures=False, *, render_scale=.75):
    run = folder.with_name(folder.name + "-" + name)
    with tempfile.TemporaryDirectory() as tmp:
        output = Path(tmp) / "result.json"
        process = subprocess.run([sys.executable, str(Path(__file__).with_name("verify_captures.py")), str(run.resolve()),
                        "--render-scale", str(render_scale), "--tracking-profile", ".875", "true",
                        "--camera-offset-mm", "40", "0", "-80", "--require-application-focus",
                        "--check-stereo-submission", "--check-depth-slice", "--check-early-pose",
                        *(["--session-dir", str(folder), "--check-render-view"] if check_views else []),
                        "--output", str(output)], check=False, stdout=subprocess.PIPE)
        if not output.is_file():
            process.check_returncode()
        report = json.loads(output.read_bytes())
        # Only the combined report can carry a failed sweep forward. The
        # combined verdict includes both sweep and all-frame failures.
        if process.returncode:
            if not (report_failures and process.returncode == 1 and not report["passed"]
                    and report.get("render_views_passed") and report["transform_failures"]):
                process.check_returncode()
        else:
            require(report["passed"], "Failed tracking sweep")
    require(len(report["results"]) == 7, "Incomplete tracking sweep")
    frames = []
    for row in report["results"]:
        frame = row["frame"]
        case = run / row["case"]
        runtime = json.loads((case / "runtime.json").read_text(encoding="utf-8-sig"))
        require(runtime["focusProcess"] == runtime["lastRenderer"] == pid and
                runtime["serial"] == "unityvr-diagnostic-simulated-hmd-001" and runtime["valid"],
                "Wrong receiver during sweep")
        require(first < frame < last, "Tracking sweep outside expected interaction")
        for item in case.glob(f"*-{frame}.*"):
            require(filecmp.cmp(item, folder / "UnityVR-evidence" / item.name, shallow=False),
                    f"Sweep file differs from game session at {frame}")
        frames.append(frame)
    return frames, report.get("transform_failures", [])


def check_pressure(folder, pid, labels):
    def time(value):
        return datetime.fromisoformat(value.replace("Z", "+00:00")).timestamp()

    rows = [line.split() for line in (folder / "pulses.txt").read_text().splitlines()]
    results = {}
    previous = 0
    for label, expected in labels:
        command, = [row for row in rows if row[1] == label]
        confirm = label == "loading"
        require(command[3:8] == ["2000", "0", "0", "0", "0"] and float(command[8]) == expected
                and command[9:] == ["0", "1" if confirm else "0", "0"], f"Unexpected pulse for {label}")
        start = time(command[0])
        require(start > previous, f"Out of order pressure sample at {label}")
        samples = []
        for suffix, value in (("held", expected), ("neutral", 0)):
            sample = json.loads((folder / f"{label}-{suffix}.json").read_text(encoding="utf-8-sig"))
            hands = simulated_hands(sample, pid)
            right = hands["RightHand"]
            buttons = (1 << 33 if value == 1 else 0) | (2 if confirm and suffix == "held" else 0)
            require(right["axes"][1] == [value, 0] and int(right["pressed"]) == buttons
                    and hands["LeftHand"]["axes"][1] == [0, 0] and int(hands["LeftHand"]["pressed"]) == 0,
                    f"Unexpected pressure or button state at {label}-{suffix}")
            previous = time(sample["timestamp"])
            elapsed = previous - start
            require(0 < elapsed < 2 if suffix == "held" else 2 <= elapsed < 10,
                    f"Sample outside pressure window at {label}-{suffix}")
            samples.append(elapsed)
        results[label] = dict(pressure=expected, sample_seconds=samples)
    return results


def tip_pixels(mask):
    """Separate the tip from small blue highlights in the background."""
    points = set(zip(*np.nonzero(mask)))
    require(len(points) <= 6000, "Excess blue pixels in campfire view")
    candidates = []
    while points:
        component = [points.pop()]
        for y, x in component:
            for neighbor in ((y+1, x), (y-1, x), (y, x+1), (y, x-1)):
                if neighbor in points:
                    points.remove(neighbor)
                    component.append(neighbor)
        if len(component) >= 300:
            candidates.append(component)
    require(len(candidates) == 1, "Missing or ambiguous roasting stick tip")
    return np.asarray(candidates[0]).T


def sample_region(eye, index, canted, top, bottom, left, right, *, expected_size=None):
    """Sample the original parallel simulator rays from the same eye center."""
    sizes = (expected_size,) if expected_size is not None else ((939, 939), (783, 783))
    require(eye.ndim == 3 and eye.shape[2] == 3 and (eye.shape[1], eye.shape[0]) in sizes,
            "Unexpected gameplay view size")
    if not canted and eye.shape[:2] == (939, 939):
        return eye[top:bottom, left:right]
    # Both fixtures use +/-1 tangents. Rotate each pixel-center ray into
    # the canted eye, then sample the recorded pixel without interpolation.
    y, x = np.mgrid[top:bottom, left:right]
    # Prompt regions, masks and disparities use the 939-pixel reference grid.
    half = 939 / 2
    rays = np.stack(((x+.5)/half - 1, 1 - (y+.5)/half, np.ones_like(x)), axis=-1)
    local = rays @ fixture_rotation(index, True) if canted else rays
    require((local[:, :, 2] > 0).all(), "Region behind eye")
    u, v = (local[:, :, :2] / local[:, :, 2:]).transpose(2, 0, 1)
    cols = np.floor((1 + u) * (eye.shape[1] / 2)).astype(int)
    rows = np.floor((1 - v) * (eye.shape[0] / 2)).astype(int)
    # Require the actual measurement region to be visible. No padded evidence.
    require((cols >= 0).all() and (rows >= 0).all() and
            (cols < eye.shape[1]).all() and (rows < eye.shape[0]).all(), "Region outside eye")
    return eye[rows, cols]


def tip_measurement(left, right, canted=False, *, expected_size=None):
    """Measure the blue shaded part of the marshmallow in the fixed campfire view."""
    centers, areas = [], []
    for index, eye in enumerate((left, right)):
        # The fully extended tip can cross x=560 in the right eye. Leave
        # one tip width of margin while still rejecting clipped silhouettes.
        top, x_start = 180, 520
        region = sample_region(eye, index, canted, top, 510, x_start, 770, expected_size=expected_size)
        r, g, b = region.astype(np.int16).transpose(2, 0, 1)
        y, x = tip_pixels((b > r + 20) & (b > g + 8) & (b > 40))
        require(300 <= len(x) <= 5500, "Missing or obscured roasting stick tip")
        # Reject clipped masks, spread-out background pixels and long thin features.
        low, high = np.percentile([x, y], [5, 95], axis=1)
        width, height = high - low
        rows, cols = region.shape[:2]
        require(x.min() > 0 and y.min() > 0 and x.max() < cols-1 and y.max() < rows-1
                and (low > 2).all() and (high < [cols-3, rows-3]).all()
                and .5 < width / max(height, 1) < 1.5 and .6 < width * height / len(x) < 1.5,
                "Ambiguous roasting stick silhouette")
        centers.append([float(np.median(x) + x_start), float(np.median(y) + top)])
        areas.append(len(x))
    disparity = centers[0][0] - centers[1][0]
    require(abs(centers[0][1] - centers[1][1]) <= 3 and 5 < disparity < 40
            and max(areas) < 1.2 * min(areas), "Inconsistent stereo stick tip")
    return dict(centers_px=centers, areas_px=areas, disparity_px=disparity)


def check_extension(images, frames, canted=False, failures=None):
    results = {}
    suffixes = ["Before", ""]
    if "partialRepeat" in frames or "fullRepeat" in frames:
        suffixes.append("Repeat")
    for suffix in suffixes:
        for pressure in ("partial", "full"):
            label = pressure + suffix
            pair = []
            for eye in (0, 1):
                with Image.open(images / f"eye-{eye}-{frames[label]}.png") as source:
                    pair.append(np.asarray(source.convert("RGB")))
            results[label] = tip_measurement(*pair, canted=canted)
        near, far = results["partial" + suffix], results["full" + suffix]
        if not (near["disparity_px"] - far["disparity_px"] >= 4 and
                min(near["areas_px"]) > 1.5 * max(far["areas_px"])):
            require(failures is not None, "No visible stick extension at full pressure")
            failures.append(suffix or "After")
    return results


def check_title_return(images, frames, eye_size=939):
    """Only allow title-camera frames after a complete, ordered exit from gameplay."""
    labels = ("pausedAgain", "options", "quitChoice", "quitPrompt", "titleRequest", "titleReturned")
    if not any(label in frames for label in labels):
        return {}
    require("away" in frames and all(label in frames for label in labels), "Incomplete return to title")
    sequence = [frames["away"]] + [frames[name] for name in labels]
    require(all(a < b for a, b in zip(sequence, sequence[1:])), "Out-of-order return to title")
    counts = {}
    reference = {}
    for label in ("expedition", "pausedAgain", "titleReturned"):
        counts[label] = []
        for eye in (0, 1):
            with Image.open(images / f"eye-{eye}-{frames[label]}.png") as image:
                require(image.size == (eye_size, eye_size), "Expected Outer Wilds simulator dimensions")
                rgb = np.asarray(image.convert("RGB"))
            bounds = (390, 427, 340, 599) if label == "pausedAgain" else (80, 320, 0, 939)
            region = sample_region(rgb, eye, False, *bounds)
            red, green, blue = region.transpose(2, 0, 1)
            mask = (red > 220) & (green > 90) & (green < 170) & (blue < 90)
            pixels = int(mask.sum())
            low, high = (300, 650) if label == "pausedAgain" else (10000, 18000)
            require(low < pixels < high, f"Missing {label} in eye {eye}")
            if label == "expedition":
                reference[eye] = mask
            elif label == "titleReturned":
                require((mask ^ reference[eye]).sum() < .1 * pixels, f"Different title image in eye {eye}")
            counts[label].append(pixels)
    return counts


def check_platform_prompt(images, frames, canted=False, check_ui=False):
    """Check the keypad label geometry and exit transition, without inferring its text."""
    require("away" in frames and frames["ramp"] < frames["restored"] < frames["away"], "Missing platform exit sequence")
    # Scene highlights can overlap the label region. Use both matching scene
    # captures when available, retaining the final-only check for older runs.
    scene_pair = [images / f"before-ui-{eye}-{frames['restored']}.png" for eye in (0, 1)]
    if check_ui or any(path.exists() for path in scene_pair):
        require(all(path.is_file() for path in scene_pair), "Incomplete keypad pre-UI pair")
        check_ui = True
    counts = {}
    for label in ("ramp", "restored", "away"):
        counts[label] = []
        for eye in (0, 1):
            with Image.open(images / f"eye-{eye}-{frames[label]}.png") as image:
                pixels = np.asarray(image.convert("RGB"))
            shift = 15 * eye
            region = sample_region(pixels, eye, canted, 455, 485, 402-shift, 552-shift)
            bright = np.all(region > 190, axis=2)
            if check_ui and label == "restored":
                with Image.open(scene_pair[eye]) as image:
                    require(image.size == (pixels.shape[1], pixels.shape[0]), "Mismatched keypad pre-UI dimensions")
                    scene = np.asarray(image.convert("RGB"))
                prior = sample_region(scene, eye, canted, 455, 485, 402-shift, 552-shift)
                # Count only new bright pixels, excluding scenery under the label.
                bright &= ~np.all(prior > 190, axis=2)
            y, x = np.nonzero(bright)
            counts[label].append(len(x))
            # The centered label spans about 100 x 10 pixels at this scale.
            if label == "restored":
                require(140 <= len(x) <= 340 and 20 <= x.min() <= 30 and 119 <= x.max() <= 130
                        and 8 <= y.min() <= 14 and 17 <= y.max() <= 23,
                        f"Missing or displaced keypad prompt in eye {eye}")
            else:
                require(len(x) < 80, f"Unexpected keypad prompt at {label}, eye {eye}")
    return counts


def verify_world(archive, folder, analog=False, canted=False, report_failures=False, *, position_failures=None,
                 render_scale=.75):
    require(not canted or analog, "Canted checks require analog session evidence")
    session = verify_session(folder, payload_hashes(archive))
    require(render_scale in (.75, .625) and session["executable"].lower() == "outerwilds.exe"
            and float(session["scale"]) == render_scale
            and float(session["tracking"]["Tracking_UnitsPerMeter"]) == .875, "Wrong game or profile")
    eye_size = int(1252 * render_scale + .5)
    images = folder / "UnityVR-evidence"
    frames = {p.stem: int(p.read_text(encoding="ascii")) for p in folder.glob("*.frame")}
    order = ("expedition arrival wake look fire aim walk baseline short held returned reset roast resumed "
             "moveStick modified cancel ramp approach platform controls panel shifted restored").split()
    repeated = "partialRepeat" in frames or "fullRepeat" in frames
    if repeated:
        require(analog and "partialRepeat" in frames and "fullRepeat" in frames, "Incomplete repeat")
        repeat_index = order.index("moveStick")
        order[repeat_index:repeat_index] = ["partialRepeat", "fullRepeat"]
    if analog:
        index = order.index("resumed")
        order[index:index+1] = ["partialBefore", "fullBefore", "resumed", "partial", "full"]
    require(all(frames[a] < frames[b] for a, b in zip(order, order[1:])), "Out-of-order interaction")
    title_return = check_title_return(images, frames, eye_size)
    recenter = check_recenter_frames(folder, session, canted=canted)
    for label, frame in frames.items():
        if frame not in recenter["frames"]:
            slot = "3" if label == "shifted" else "2"
            check_pair(images, frame, .875, True, slot, PRESETS[slot], canted=canted,
                       position_failures=position_failures)
        details = json.loads((images / f"capture-diagnostics-{frame}.json").read_bytes())
        if canted:
            require(len(details["projectionRaw"]) == 2, "Missing projection")
            for index, projection in enumerate(details["projectionRaw"]):
                require(projection["eye"] == index and
                        [projection[k] for k in ("left", "right", "top", "bottom")] == [-1, 1, -1, 1],
                        "Expected symmetric simulator tangents")
        if title_return and label in ("titleRequest", "titleReturned"):
            require(details["selectedCamera"] == "Camera", f"Missing title camera at {label}")
        elif frame >= frames["arrival"]:
            require(details["selectedCamera"] == "PlayerCamera", f"Lost player camera at {label}")
        if label == "expedition":
            require(details["selectedCamera"] == "Camera", "Missing title camera")
    # These fixed prompt regions are specific to the saved viewpoint and UI settings.
    prompts = {}
    for label in ("walk", "reset", "roast", "resumed", "moveStick", "modified", "cancel"):
        prompts[label] = []
        for index in (0, 1):
            with Image.open(images / f"eye-{index}-{frames[label]}.png") as image:
                pixels = np.asarray(image.convert("RGB"))
            # The panel is 2 m away. At 939 px across a 90 degree frustum,
            # the 64 mm IPD shifts the parallel right image by 15 pixels.
            shift = 15 * index
            edge = 860 if canted and index == 0 else 870
            side_region = sample_region(pixels, index, canted, 259, 340, 775-shift, edge-shift)
            center_region = sample_region(pixels, index, canted, 450, 490, 415-shift, 540-shift)
            side = int(np.all(side_region > 175, axis=2).sum())
            center = int(np.all(center_region > 190, axis=2).sum())
            roasting = label in ("roast", "resumed", "moveStick", "modified")
            require((side > 250 and center < 80) if roasting else (side < 80 and center > 120),
                    f"Unexpected campfire prompt at {label}, eye {index}")
            prompts[label].append([side, center])
    reports = {name: verify_sweep(folder, name, frames[a], frames[b], session["pid"], analog, report_failures,
                                  render_scale=render_scale)
              for name, a, b in (("camp", "roast", "resumed"), ("platform", "panel", "shifted"))}
    # Optional additional seven-pose runs taken after the pressure samples.
    # Verify the same probe, camera and file evidence as the main sweeps.
    extras = sorted(folder.parent.glob(folder.name + "-extra[0-9]*"))
    if extras:
        require(analog, "Additional pose sweeps require analog checkpoints")
        prior = frames["fullRepeat" if repeated else "full"]
        for index in range(1, len(extras) + 1):
            name = f"extra{index}"
            require(folder.with_name(folder.name + "-" + name) in extras, "Nonconsecutive extra sweeps")
            reports[name] = verify_sweep(folder, name, prior, frames["moveStick"], session["pid"],
                                         True, report_failures, render_scale=render_scale)
            prior = max(reports[name][0])
    sweeps = {name: pair[0] for name, pair in reports.items()}
    sweep_failures = {name: pair[1] for name, pair in reports.items() if pair[1]}
    all_frames = list(frames.values()) + [frame for sweep in sweeps.values() for frame in sweep]
    recorded = {int(p.stem[8:]) for p in images.glob("capture-*.json") if p.stem[8:].isdigit()}
    require(len(all_frames) == len(recorded) and set(all_frames) == recorded, "Unmatched or reused captures")
    for frame in all_frames:
        capture = json.loads((images / f"capture-{frame}.json").read_bytes())
        require(float(capture["renderScale"]) == render_scale and
                capture["eyeWidth"] == capture["eyeHeight"] == eye_size, "Unexpected capture dimensions")
        for index in (0, 1):
            with Image.open(images / f"eye-{index}-{frame}.png") as image:
                require(image.size == (eye_size, eye_size), "Unexpected eye dimensions")
    log = (folder / "test.log").read_text(encoding="utf-8-sig")
    for i in (0, 1):
        require(re.search(rf"INPUT_DIAGNOSTIC profile=.* status=complete resumed={bool(i)} resumeCount={i} "
                          r"reason=session_disabled .* queues=[1-9]\d* appliedStateSamples=[1-9]\d* .* "
                          r"neutralObserved=True removeAttempts=1 cleanup=owned_device_and_layout_removed", log),
                f"Unconfirmed gamepad cleanup {i}")
    pressure = measurements = extension = None
    extension_failures = []
    if analog:
        measurements = audit(folder, canted=canted)
        require((measurements["passed"] or report_failures) and measurements["render_view"] and measurements["render_view"]["passed"], "Missing or failed eye measurements")
        right_confirm = session["game_preset"] == "outer-wilds-right-confirm-v1"
        profile = ("outer-1.4.1-dual-hand-right-menu-trigger-south-analog-v1" if right_confirm
                   else "outer-1.4.1-dual-hand-left-a-south-right-trigger-analog-v1")
        for index in (0, 1):
            require(re.search(rf"INPUT_DIAGNOSTIC profile={re.escape(profile)} .* status=active "
                              rf"resumed={bool(index)} resumeCount={index} ", log),
                    f"Missing active analog profile on admission {index}")
        levels = [("partialBefore", .4), ("fullBefore", 1), ("partial", .4), ("full", 1)]
        if right_confirm:
            levels.insert(0, ("loading", 1))
        if repeated:
            levels.extend([("partialRepeat", .4), ("fullRepeat", 1)])
        pressure = check_pressure(folder, session["pid"], levels)
        extension = check_extension(images, frames, canted=canted,
                                    failures=extension_failures if report_failures else None)
        prompts.update(check_platform_prompt(images, frames, canted))
    return dict(session=session, frames=frames, sweeps=sweeps, pairs=len(all_frames), prompts=prompts, pressure=pressure, title_return=title_return,
                extension=extension, extension_failures=extension_failures, sweep_transform_failures=sweep_failures,
                measurements=measurements, physical_gameplay_validated=False)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", type=Path)
    parser.add_argument("session", type=Path)
    parser.add_argument("--analog", action="store_true", help="Verify partial and full pulls before and after resume")
    parser.add_argument("--render-scale", type=float, choices=(.75, .625), default=.75)
    parser.add_argument("--canted", action="store_true", help="Require five-degree outward eyes with --analog")
    args = parser.parse_args()
    print(json.dumps(verify_world(args.archive, args.session, args.analog, args.canted,
                                  render_scale=args.render_scale), indent=2))
