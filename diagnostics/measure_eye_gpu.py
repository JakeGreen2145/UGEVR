"""Summarize one fixed-viewpoint window of optional D3D11 stereo timestamps."""
import argparse
import json
import math
from pathlib import Path
import re
from statistics import median

if __package__:
    from .timing_budget import budget_90hz
else:
    from timing_budget import budget_90hz


def wall_times(lines, expected):
    stages = ("poseTexturesMs", "poseToTickMs", "prepareMs", "eyesMs", "restoreMs", "submitTexturesMs", "ackMs")
    detail = ("inventoryMs", "panelMs", "sceneWallMs", "uiWallMs", "rectRestoreMs", "rectVerifyMs")
    rebuilds = ("panelRebuildMs", "restoreRebuildMs", "desktopRebuildMs")
    pattern = re.compile(r".*PAIR_WALL generation=(\d+) frame=(\d+) unityFrames=(\d+)" +
                         "".join(fr" {stage}=(\S+)" for stage in stages) +
                         "(?:" + "".join(fr" {stage}=(\S+)" for stage in detail) +
                         "(?:" + "".join(fr" {stage}=(\S+)" for stage in rebuilds) + ")?)?")
    matched = {}
    breakdown = []
    for line in lines:
        if "PAIR_WALL " not in line:
            continue
        match = pattern.fullmatch(line.strip())
        if not match:
            raise ValueError("Incomplete main-thread timing record")
        key = int(match[1]), int(match[2])
        if key not in expected:
            continue
        values = [float(v) for v in match.groups()[3:] if v is not None]
        if key in matched or any(not math.isfinite(v) or v < 0 for v in values):
            raise ValueError("Duplicate or invalid main-thread timing")
        matched[key] = int(match[3]), values[:len(stages)]
        parts = values[len(stages):]
        if parts:
            # The two subintervals within each stage do not overlap.
            for total, first, second in zip(values[2:5], parts[:6:2], parts[1:6:2]):
                if first + second > total + 1e-6:
                    raise ValueError("Overlay timing exceeds its enclosing stage")
            if len(parts) > len(detail):
                # Panel rebuild is inside panel preparation. The two desktop
                # rebuilds and both rectangle loops are disjoint in restoration.
                remaining = values[4] - sum(parts[4:6]) - sum(parts[7:9])
                if parts[6] > parts[1] + 1e-6 or remaining < -1e-6:
                    raise ValueError("Canvas rebuild exceeds its enclosing stage")
                parts.append(max(0, remaining))
            breakdown.append(parts)
    if matched.keys() != expected:
        raise ValueError("Missing main-thread observations for GPU samples")
    frames, rows = zip(*matched.values())
    # PairTiming.PoseObserved through Submitted, immediately before issuing
    # the submit event. Sum each frame before computing the distribution.
    tick_to_submit = [sum(row[2:6]) for row in rows]
    budget = budget_90hz(tick_to_submit)
    if breakdown and (len(breakdown) != len(rows) or len({len(row) for row in breakdown}) != 1):
        raise ValueError("Mixed overlay timing coverage")
    result = dict(same_unity_frame=frames.count(0), max_unity_frame_gap=max(frames),
                median_tick_to_submit_ms=median(tick_to_submit),
                tick_to_submit_p95_ms=budget["p95_ms"] if min(tick_to_submit) > 0 else None,
                tick_to_submit_over_90hz_budget=budget["over_budget"],
                median_ms=dict(zip(stages, map(median, zip(*rows)))),
                median_request_to_ack_ms=median(sum(row) for row in rows))
    if breakdown:
        names = detail + rebuilds + ("restoreOtherMs",)
        result["overlay_median_ms"] = dict(zip(names, map(median, zip(*breakdown))))
    return result


def summarize(lines, log=None):
    samples = []
    gaps = []
    for line in lines:
        match = re.fullmatch(r".*EYE_GPU generation=(\d+) frame=(\d+) leftSceneMs=(\S+) leftUiMs=(\S+) "
                             r"rightSceneMs=(\S+) rightUiMs=(\S+)"
                             r"(?: beforeEyesMs=(\S+) betweenEyesMs=(\S+) afterEyesMs=(\S+))?", line.strip())
        if not match:
            raise ValueError("Expected a complete eye timing record")
        generation, frame = map(int, match.groups()[:2])
        values = [float(v) for v in match.groups()[2:] if v is not None]
        if (not generation or not frame or frame % 15 or
                any(not math.isfinite(v) or v < 0 for v in values) or
                (samples and (generation != samples[-1][0] or frame <= samples[-1][1]))):
            raise ValueError("Invalid or unordered GPU timing window")
        samples.append((generation, frame, *values[:4]))
        if len(values) == 7:
            gaps.append(values[4:])
    if not samples:
        raise ValueError("Empty GPU timing window")
    totals = [sum(row[2:]) for row in samples]
    budget = budget_90hz(totals)
    result = dict(generation=samples[0][0], first_frame=samples[0][1], last_frame=samples[-1][1],
                samples=len(samples), skipped_slots=(samples[-1][1]-samples[0][1])//15+1-len(samples),
                scene_median_ms=median(row[2]+row[4] for row in samples),
                ui_median_ms=median(row[3]+row[5] for row in samples),
                combined_median_ms=median(totals), over_90hz_budget=budget["over_budget"],
                combined_p95_ms=budget["p95_ms"] if min(totals) > 0 else None)
    if gaps:
        if len(gaps) != len(samples):
            raise ValueError("Mixed GPU timing coverage")
        spans = [total + sum(rest) for total, rest in zip(totals, gaps)]
        span_budget = budget_90hz(spans)
        result["gpu_span"] = dict(beforeEyesMedianMs=median(row[0] for row in gaps),
                                  betweenEyesMedianMs=median(row[1] for row in gaps),
                                  afterEyesMedianMs=median(row[2] for row in gaps),
                                  medianMs=median(spans), p95Ms=span_budget["p95_ms"],
                                  overBudget=span_budget["over_budget"])
    if log is not None:
        result["main_thread"] = wall_times(log, {row[:2] for row in samples})
    return result


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("window", type=Path)
    parser.add_argument("--log", type=Path, help="Unity log containing PAIR_WALL records for this window")
    args = parser.parse_args()
    lines = args.window.read_text(encoding="ascii").splitlines()
    if args.log:
        with args.log.open(encoding="utf-8", errors="replace") as log:
            result = summarize(lines, log)
    else:
        result = summarize(lines)
    print(json.dumps(result, indent=2))
