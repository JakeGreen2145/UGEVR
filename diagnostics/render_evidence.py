"""Bounded render observations for one approved local smoke support bundle."""
import io
import json
import math

import numpy as np
from PIL import Image

if __package__:
    from . import support_bundle as bundle
    from .retained_timeline import capture_rows, counter, vector
else:
    import support_bundle as bundle
    from retained_timeline import capture_rows, counter, vector


TOLERANCE = 2e-5


def timing_summary(report):
    selected = bundle.summary(report, "timing")
    worker = bundle.mapping(report.get("worker"))
    timing = bundle.mapping(bundle.mapping(worker.get("metrics")).get("timing"))
    p95 = {k: value for group in ("application", "compositor")
           for k, value in selected[group].items() if k.endswith("P95Ms")}
    budget = bundle.number(timing.get("budgetMs"))
    skipped = counter(selected["application"]["skippedSlots"])
    eyes = counter(selected["application"]["eyeSamples"])
    frames = counter(selected["compositor"]["historyFrames"])
    reported = bundle.flag(timing.get("sampledP95WithinBudget"))
    state = "unavailable"
    exceeded = None
    if selected["valid"] is False:
        state = "invalid-window"
    elif (selected["valid"] and budget and eyes and frames and skipped == 0
          and all(value is not None for value in p95.values())):
        exceeded = [key for key, value in p95.items() if value > budget]
        # measure_eye_gpu withholds P95 for zero totals and compositor history
        # rejects zeros. Keep any other measured exceedances without passing it.
        if 0 in p95.values():
            state = "invalid-p95"
        elif reported is not None and reported != (not exceeded):
            state = "inconsistent-report"
        else:
            state = "over-budget" if exceeded else "within-budget"
    elif skipped:
        state = "incomplete-sampling"
    return dict(state=state, valid=selected["valid"], budgetMs=budget, p95=p95, eyeSamples=eyes,
                historyFrames=frames, skippedSlots=skipped, reportedWithinBudget=reported, overBudget=exceeded)


def projection(details, index):
    raw = details.get("projectionRaw")
    if not isinstance(raw, list) or len(raw) != 2:
        return dict(state="unavailable")
    eye = bundle.mapping(raw[index])
    bounds = vector([eye.get(k) for k in ("left", "right", "top", "bottom")], 4)
    matrix = eye.get("beforeRenderCallback")
    if (counter(eye.get("eye")) != index or not bounds or not isinstance(matrix, list)
            or len(matrix) != 4 or not all(vector(row, 4) for row in matrix)):
        return dict(state="unavailable")
    # EyeProjection.FromOpenVrRaw maps raw top to the negative Y edge.
    left, right, bottom, top = bounds
    width, height = right - left, top - bottom
    if width <= 0 or height <= 0:
        return dict(state="invalid-tangents")
    expected = [[2 / width, 0, (right + left) / width, 0],
                [0, 2 / height, (top + bottom) / height, 0], [0, 0, -1, 0]]
    errors = [max(abs(a - b) for a, b in zip(matrix[row], ref))
              for row, ref in zip((0, 1, 3), expected)]
    if not all(math.isfinite(error) for error in errors):
        return dict(state="unavailable")
    return dict(state="different" if max(errors) > TOLERANCE else "aligned",
                maxAbsX=errors[0], maxAbsY=errors[1], maxAbsW=errors[2])


def read_image(root, path, kind):
    try:
        raw = bundle.read_local(root, path, 64 * 1024 * 1024)
        with Image.open(io.BytesIO(raw), formats=[kind]) as image:
            if image.width * image.height > 16 * 1024 * 1024 or getattr(image, "n_frames", 1) != 1:
                return "invalid", None
            return "available", np.asarray(image.convert("RGB"))
    except FileNotFoundError:
        return "missing", None
    except (OSError, ValueError, SyntaxError, Image.DecompressionBombError):
        return "invalid", None


def submission(root, images, frame, index, side, external):
    capture, source = read_image(root, images / f"eye-{index}-{frame}.png", "PNG")
    if external:
        mirror, pixels = "external-excluded", None
    else:
        mirror, pixels = read_image(root, images / f"compositor-{side}-{frame}.bmp-submitted.bmp", "BMP")
    result = dict(capture=capture, submitted=mirror, state="unavailable")
    if source is not None and pixels is not None:
        if source.shape != pixels.shape:
            result.update(state="size-mismatch")
        else:
            changed = int(np.count_nonzero(np.any(source != pixels[::-1], axis=2)))
            result.update(state="different" if changed else "identical",
                          comparedPixels=source.shape[0] * source.shape[1], differentPixels=changed)
    return result


def render_summary(root, run, report):
    result = dict(schema="ugevr.render-evidence.v1", timing=timing_summary(report),
                  projectionTolerance=TOLERANCE, captures=[], limits=[
                      "P95 windows are independent and cannot identify a slow capture.",
                      "Pose fields do not establish tracking accuracy or sample age.",
                      "X/Y/W compare pre-callback projection with raw tangents. Jitter can shift offsets.",
                      "RGB compares the eye PNG with vertically flipped submitted BMP, not compositor acceptance.",
                      "Only capture metadata has a session identity. Images are associated by file labels."])
    folder = root / run / "session"
    images = folder / "UnityVR-evidence"
    try:
        receipt, status = bundle.session_records(root, run, report)
        snapshot = bundle.load_timeline_snapshot(root, run)
        bundle.timeline_summary(root, run, receipt, status, snapshot)
    except FileNotFoundError:
        return dict(result, captureState="missing-session-input")
    if "capture_correlation_version" not in snapshot:
        return dict(result, captureState="uncorrelated")
    rows, reason = capture_rows(root, folder, receipt, snapshot)
    if not rows:
        return dict(result, captureState="unavailable", captureNote=reason)
    # Do not follow a path supplied by a raw-bmp-directory marker, even if local.
    try:
        bundle.local_stat(root, images / "raw-bmp-directory.txt")
        external = True
    except FileNotFoundError:
        external = False
    for row in rows:
        detail = row["detail"]
        frame = detail["captureFrame"]
        game = detail["renderUnityFrame"]
        try:
            details = bundle.mapping(json.loads(bundle.read_local(root, images / f"capture-diagnostics-{frame}.json")))
        except (FileNotFoundError, ValueError, RecursionError):
            details = {}
        if (game is None or counter(details.get("gameFrame")) != game
                or counter(details.get("diagnosticVersion")) != 1):
            details = {}
        entry = dict(captureFrame=frame, generation=row["generation"], vrFrame=row["frame"],
                     gameFrame=game, poseFieldsPresent="pose gap" not in row["flags"])
        for index, side in enumerate(("left", "right")):
            entry[side] = dict(projection=projection(details, index),
                               submission=submission(root, images, frame, index, side, external))
        result["captures"].append(entry)
    return dict(result, captureState="correlated-metadata")
