"""Measure per-axis eye placement and submission across an entire simulator session.

Uses recorded poses. Independent runtime pose checks still require verify_captures.py.
"""
import argparse
import json
from uuid import UUID
from pathlib import Path

import numpy as np
import yaml
from PIL import Image

if __package__:
    from .bitmap_storage import bitmap_root
else:
    from bitmap_storage import bitmap_root

if __package__:
    from .verify_live_tracking import fixture_rotation, require, rotation
else:
    from verify_live_tracking import fixture_rotation, require, rotation


POSITION_ATOL = 2e-5
POSITION_RTOL = 2e-7


def view_center(data, index, basis):
    require(data.get("eyeViewReads") == [1, 1] and len(data.get("eyeViews", [])) == 2,
            "Expected one pre-render matrix per eye")
    # Unity emits round-trip single-precision decimals. Recover the real floats
    # before solving in double, particularly for large world translations.
    view = np.asarray(data["eyeViews"][index], dtype=np.float32).astype(np.float64)
    require(view.shape == (4, 4) and np.isfinite(view).all() and
            np.array_equal(view[3], [0, 0, 0, 1]), "Invalid affine view")
    np.testing.assert_allclose(view[:3, :3], np.diag([1, 1, -1]) @ basis.T, atol=2e-5, rtol=0)
    return np.linalg.solve(view[:3, :3], -view[:3, 3])


def translation_floor(target, translations):
    """Minimum axis errors under successive binary32 translations.

    Search the ordered finite float bit patterns. Allow every possible input
    to the translation chain, even those the camera cannot actually reach.
    """
    def project(key):
        bits = (key ^ (0xffffffff if key < 0x80000000 else 0x80000000))
        value = np.uint32(bits).view(np.float32)
        with np.errstate(over="ignore"):
            for shift in translations:
                value = np.float32(value + shift)
        return float(value)

    low, high = 0x00800000, 0xff7fffff
    require(project(low) <= target <= project(high), "Unbracketed eye position")
    while high - low > 1:
        mid = (low + high) // 2
        if project(mid) < target:
            low = mid
        else:
            high = mid
    return min(abs(project(k) - target) for k in (low, high))


def check_hierarchy(record, actual, expected):
    require(type(record.get("atTranslationLimit", False)) is bool, "Invalid refinement status")
    limit = record.get("atTranslationLimit", False)
    chain = np.array(record["localTrs"], dtype=np.float32)
    require(chain.ndim == 2 and chain.shape[1] == 10 and 1 <= len(chain) <= 32 and
            np.isfinite(chain).all(), "Invalid eye hierarchy")
    tail = chain[2:]
    if (record.get("complete") is not True or not len(tail) or np.any(tail[:, 3:6]) or
            np.any(abs(tail[:, 6]) != 1) or np.any(tail[:, 7:] != 1)):
        require(not limit, "Unverified translation limit")
        return None
    floors = np.array([translation_floor(t, shifts) for t, shifts in zip(expected, tail[:, :3].T)])
    require(np.all(np.abs(actual - expected) >= floors), "Readback contradicts translation model")
    if limit:
        # The Unity setter takes a Vector3. Separately keep the original
        # double-precision goal and strict tolerances in the main audit.
        for a, t, shifts in zip(actual, expected.astype(np.float32).astype(float), tail[:, :3].T):
            require(abs(a - t) == translation_floor(t, shifts), "Skipped reachable improvement")
    return dict(at_limit=limit, minimum_error_xyz=floors.tolist(),
                outside_tolerance=[axis for axis, bad in zip("xyz", floors > POSITION_ATOL + POSITION_RTOL * abs(expected)) if bad])


def missed_coordinates(actual, expected, bound, index):
    """Keep per-eye attribution even if the other eye misses the same axis."""
    for k in np.flatnonzero(~np.isclose(actual, expected, atol=POSITION_ATOL, rtol=POSITION_RTOL)):
        axis = "xyz"[k]
        floor = bound["minimum_error_xyz"][k] if bound else None
        error = float(abs(actual[k] - expected[k]))
        yield dict(eye=index, axis=axis, error=error, minimum_error=floor,
                   tolerance=float(POSITION_ATOL + POSITION_RTOL * abs(expected[k])),
                   unreachable=bool(bound and axis in bound["outside_tolerance"]),
                   nearest=error == floor if bound else None)


def axis_comparison(record, actual, expected, index, field="beforeAxis"):
    """Compare binary32 engine readbacks with an independently computed goal."""
    prior = np.asarray(record[field], dtype=np.float32).astype(float)
    require(prior.shape == (3,) and np.isfinite(prior).all() and not record.get("atTranslationLimit"),
            "Invalid isolated-axis readback")
    if field == "beforeAxis" and "beforeFinish" in record:
        # Attribute only the first improvement to the axis search.
        actual = np.asarray(record["beforeFinish"], dtype=np.float32).astype(float)
        require(actual.shape == (3,) and np.isfinite(actual).all(), "Invalid final eye readback")
    before = float(np.linalg.norm(prior - expected))
    after = float(np.linalg.norm(actual - expected))
    if field == "beforeFinish":
        require(after <= before, "Invalid final eye correction")
        if "beforeAxis" in record:
            axis = np.asarray(record["beforeAxis"], dtype=np.float32).astype(float)
            require(axis.shape == (3,) and np.isfinite(axis).all() and
                    before < np.linalg.norm(axis - expected), "Invalid final eye correction sequence")
    return dict(eye=index, before=before, after=after,
                changed=not np.array_equal(prior, actual),
                passed_before=bool(np.allclose(prior, expected, atol=POSITION_ATOL, rtol=POSITION_RTOL)),
                passed_after=bool(np.allclose(actual, expected, atol=POSITION_ATOL, rtol=POSITION_RTOL)))


def measure(data, eyes, render_view=False, hierarchy=None, canted=False, misses=None, probes=None, finishes=None, ipd_mm=64):
    require(len(eyes) == 2, "Expected two eye transforms")
    require(data["evidenceVersion"] == 2 and data["retainGameTilt"] is True,
            "Expected version 2 captures with retained game tilt")
    scale = data["unitsPerMeter"]
    require(scale > 0 and np.isfinite(scale), "Invalid world scale")
    base = rotation(data["baseRotation"])
    head = rotation(data["headRotation"])
    reference = base @ rotation(data["originRotation"]).T
    anchor = data["basePosition"] + base @ (np.array(data["cameraOffsetMm"]) * scale / 1000)
    delta = np.subtract(data["headPosition"], data["originPosition"])
    errors = []
    failed = []
    for index, raw in enumerate(eyes):
        eye = np.asarray(raw).reshape(3, 4)
        flip = np.diag([1, 1, -1])
        relative = flip @ eye[:, :3] @ flip
        require(np.allclose(relative, fixture_rotation(index, canted), atol=1e-7 if canted else 0, rtol=0) and
                np.allclose(eye[:, 3], [(2 * index - 1) * ipd_mm / 2000, 0, 0], atol=1e-7, rtol=0),
                "Unexpected simulator eye geometry")
        expected = anchor + reference @ ((delta + head @ eye[:, 3]) * scale)
        basis = reference @ head @ relative
        actual = (view_center(data, index, basis) if render_view else
                  np.asarray(data[f"eye{index}Position"]))
        require(actual.shape == expected.shape == (3,) and np.isfinite(actual - expected).all(),
                "Invalid eye data")
        np.testing.assert_allclose(rotation(data[f"eye{index}Rotation"]), basis, atol=2e-5)
        bound = None
        if hierarchy is not None:
            require(len(data["eyeHierarchy"]) == 2, "Missing eye hierarchy")
            bound = check_hierarchy(data["eyeHierarchy"][index], actual, expected)
            hierarchy.append(bound)
            if probes is not None and "beforeAxis" in data["eyeHierarchy"][index]:
                probes.append(axis_comparison(data["eyeHierarchy"][index], actual, expected, index))
            if finishes is not None and "beforeFinish" in data["eyeHierarchy"][index]:
                finishes.append(axis_comparison(data["eyeHierarchy"][index], actual, expected, index, "beforeFinish"))
        if misses is not None:
            misses.extend(missed_coordinates(actual, expected, bound, index))
        errors.append(np.abs(actual - expected))
        failed.append(~np.isclose(actual, expected, atol=POSITION_ATOL, rtol=POSITION_RTOL))
    return np.max(errors, axis=0), np.any(failed, axis=0)


def completed_captures(images):
    receipts = sorted(images.glob("capture-[0-9]*.json"))
    frames = {path.stem.removeprefix("capture-") for path in receipts}
    for template in ("capture-diagnostics-{}.json", "eye-0-{}.png", "eye-1-{}.png",
                     "compositor-left-{}.bmp-submitted.bmp", "compositor-right-{}.bmp-submitted.bmp"):
        root = bitmap_root(images) if template.endswith(".bmp") else images
        prefix, suffix = template.split("{}")
        found = {path.name[len(prefix):-len(suffix)] for path in root.glob(template.format("[0-9]*"))}
        require(found == frames, f"Incomplete capture set for {template} at frames {sorted(found ^ frames)}")
    require(receipts, "Missing captures")
    return receipts


def probe_eyes(pid, probes):
    require(pid > 0 and len(probes) >= 2 and all(p["valid"] and p["serial"] == "unityvr-diagnostic-simulated-hmd-001"
            and p["focusProcess"] == p["lastRenderer"] == pid
            and len(p["eyeToHead"]) == 2 and p["eyeToHead"] == probes[0]["eyeToHead"] for p in probes),
            "Expected matching simulator probes")
    return probes[0]["eyeToHead"]


def correlated_captures(paths, receipt, timeline):
    """Validate metadata in render order before measuring each submitted pair."""
    version = timeline.get("capture_correlation_version")
    if "capture_correlation_version" in timeline:
        require(type(version) is int and version == 1, "Unsupported capture correlation version")
        require(timeline["run_id"] == receipt["run_id"]
                and type(timeline["process_id"]) is int and timeline["process_id"] == int(receipt["process_id"])
                and timeline["runtime"] == receipt["runtime"] == "openvr"
                and timeline["clock"] == "stopwatch" and type(timeline["ticks_per_second"]) is int
                and timeline["ticks_per_second"] > 0 and isinstance(timeline["start_utc"], str)
                and timeline["start_utc"].endswith("Z") and UUID(timeline["adapter_mvid"]).int != 0,
                "Capture timeline does not match session")
        expected = dict(version=1, capability="stereo_capture", runId=timeline["run_id"],
                        processId=timeline["process_id"], adapterMvid=timeline["adapter_mvid"],
                        runtime=timeline["runtime"], clock=timeline["clock"], startUtc=timeline["start_utc"],
                        ticksPerSecond=timeline["ticks_per_second"])
    ticks = revision = 0
    for path in sorted(paths, key=lambda p: int(p.stem[8:])):
        data = json.loads(path.read_bytes())
        if version is None:
            require("correlation" not in data, "Missing capture timeline identity")
        else:
            c = data.get("correlation")
            require(isinstance(c, dict) and all(type(c.get(k)) is type(v) and c[k] == v
                                               for k, v in expected.items())
                    and type(c.get("ticks")) is int and c["ticks"] >= ticks
                    and type(c.get("revision")) is int and c["revision"] >= revision
                    and all(type(data.get(k)) is int and data[k] >= 0 for k in ("generation", "vrFrameId")),
                    f"Invalid capture correlation at {path.name}")
            ticks, revision = c["ticks"], c["revision"]
        yield path, data


def audit(folder, canted=False):
    receipt = yaml.safe_load((folder / "receipt.yaml").read_bytes())
    pid = int(receipt["process_id"])
    snapshot = folder / "injector-timeline.yaml"
    timeline = yaml.safe_load(snapshot.read_bytes()) if snapshot.exists() else {}
    eyes = probe_eyes(pid, [json.loads(p.read_bytes()) for p in folder.glob("probe-*.json")])
    images = folder / "UnityVR-evidence"
    failures, errors = {}, []
    view_failures, view_errors = {}, []
    bounds, misses, axis_probes, finish_probes = {}, {}, {}, {}
    for path, data in correlated_captures(completed_captures(images), receipt, timeline):
        frame = data["frame"]
        details = json.loads((images / f"capture-diagnostics-{frame}.json").read_bytes())
        require(path.name == f"capture-{frame}.json" and data["gameCameraRestored"] is True
                and details["applicationFocused"] is True, f"Invalid checkpoint {frame}")
        for index, side in enumerate(("left", "right")):
            with Image.open(images / f"eye-{index}-{frame}.png") as source, Image.open(
                    bitmap_root(images) / f"compositor-{side}-{frame}.bmp-submitted.bmp") as submitted:
                require(np.array_equal(np.asarray(source.convert("RGB")), np.asarray(submitted.convert("RGB"))[::-1]),
                        f"Submission mismatch at {side} frame {frame}")
        records = bounds.setdefault(frame, []) if "eyeHierarchy" in data else None
        missed, attempts, finishes = [], [], []
        error, failed = measure(data, eyes, hierarchy=records, canted=canted, misses=missed,
                                probes=attempts, finishes=finishes)
        if finishes:
            finish_probes[frame] = finishes
        if attempts:
            axis_probes[frame] = attempts
        if missed:
            misses[frame] = missed
        errors.append(error)
        if failed.any():
            failures[frame] = [axis for axis, bad in zip("xyz", failed) if bad]
        if "eyeViews" in data or "eyeViewReads" in data:
            error, failed = measure(data, eyes, render_view=True, canted=canted)
            view_errors.append(error)
            if failed.any():
                view_failures[frame] = [axis for axis, bad in zip("xyz", failed) if bad]
    require(not view_errors or len(view_errors) == len(errors), "Missing render views on some frames")
    render = (dict(max_absolute_error_xyz=np.max(view_errors, axis=0).tolist(),
                   failed_frames=view_failures, passed=not view_failures) if view_errors else None)
    require(not bounds or len(bounds) == len(errors), "Incomplete hierarchy evidence")
    return dict(session=folder.name, capture_correlation_version=timeline.get("capture_correlation_version"),
                compatibility={key: receipt.get(key) for key in (
                    "executable_sha256", "adapter_inputs_sha256", "unity_version", "runtime",
                    "scripting_backend", "graphics_api", "render_pipeline")},
                axis_probes=axis_probes, finish_probes=finish_probes, missed_coordinates=misses, hierarchy_bounds=bounds, render_view=render, stereo_pairs=len(errors), max_absolute_error_xyz=np.max(errors, axis=0).tolist(),
                failed_frames=failures, passed=not failures and not view_failures, physical_gameplay_validated=False)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("session", type=Path)
    parser.add_argument("--canted", action="store_true", help="Require five degrees outward per eye")
    args = parser.parse_args()
    report = audit(args.session, args.canted)
    print(json.dumps(report, indent=2))
    raise SystemExit(0 if report["passed"] else 1)
