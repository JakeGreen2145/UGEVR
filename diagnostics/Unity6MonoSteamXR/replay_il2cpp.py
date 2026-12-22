"""Replay Unity 6 IL2CPP D3D12 SteamXR application evidence."""

import math
import re

from ..UnityDirectSimulator.verify_steamxr_compound import FLOAT, FRAME_COUNT, LOG_LIMIT, PIPELINES, require

HOST = "UGEVR_DIRECT_SIMULATOR host=Unity6000.0.64f1 backend=IL2CPP pipeline={pipeline} api=D3D12"
SUBMIT = "UGEVR_STEAMXR submit "
EYE = "UGEVR_STEAMXR_D3D12 eye "
DRAIN = "UGEVR_STEAMXR DRAINED submission and input telemetry; mirror not verified"
FRAME = re.compile(
    r"frame=(\d+) generation=(\d+) display=(\d+) width=(\d+) height=(\d+) "
    + " ".join(f"{key}=({FLOAT})" for key in ("headX", "relativeX", "trigger"))
    + r" active=([01]) moved=([01]) recentered=([01]) released=([01]) nativeFrame=(\d+)"
      r" format=(28|29|87|91) positionTracked=([01]) transfer=(?P<transfer>Complete|Queued|Pending) release=0 end=0"
      r"(?: elapsedMs=(?P<elapsed>[0-9]+\.[0-9]{6}))?",
    re.ASCII,
)
SRP = re.compile(r"pipeline=(URP|HDRP) generation=(\d+) nativeFrame=(\d+) display=(\d+) eye=([01]) detached=yes",
                 re.ASCII)


def replay(raw, pipeline, *, allow_pipelined=False):
    require(pipeline in PIPELINES and 0 < len(raw) <= LOG_LIMIT, "invalid route or log size")
    require(not allow_pipelined or pipeline == "URP", "pipelined replay requires the IL2CPP URP route")
    rows = [row.removesuffix(" ") for row in raw.decode("utf-8-sig").splitlines()]
    require(not any(row.startswith(("UGEVR_STEAMXR_D3D12 REFUSED ", "UGEVR_STEAMXR_D3D12 HELD ",
                                    "UGEVR_STEAMXR_D3D12 SRP_RENDER_FAILED ", "UGEVR_STEAMXR_D3D12 SRP_RENDER_REFUSED ",
                                    "UGEVR_STEAMXR_D3D12 SRP_RETIREMENT_UNCONFIRMED "))
                    for row in rows), "player failed")
    trace = [row for row in rows if row.startswith(("UGEVR_DIRECT_SIMULATOR host=", SUBMIT, EYE,
                                                    "UGEVR_STEAMXR DRAINED "))]
    require(len(trace) >= FRAME_COUNT + 2 and trace[0] == HOST.format(pipeline=pipeline) and trace[-1] == DRAIN,
            "missing original IL2CPP D3D12 lifecycle")
    evidence = iter(trace[1:-1])
    intervals = []
    receipt_times = []
    original = None
    anchor = None
    neutral = moved = recentered = released = False
    prior_display = prior_frame = 0
    srp_key = (0, 0)
    transfers = dict.fromkeys(("Queued", "Pending", "Complete"), 0)
    for expected in range(1, FRAME_COUNT + 1):
        row = next(evidence, "")
        pair = None
        while pipeline != "Built-in" and row.startswith(EYE):
            right = next(evidence, "")
            l = SRP.fullmatch(row.removeprefix(EYE))
            r = SRP.fullmatch(right.removeprefix(EYE)) if right.startswith(EYE) else None
            require(l and r and l[1] == pipeline and l.groups()[:4] == r.groups()[:4]
                    and l[5] == "0" and r[5] == "1", "unpaired typed SRP eyes")
            pair = tuple(map(int, l.groups()[1:4]))
            require(pair[1] > srp_key[0] and pair[2] > srp_key[1], "reused SRP eye frame")
            srp_key = pair[1:]
            row = next(evidence, "")
        found = FRAME.fullmatch(row.removeprefix(SUBMIT)) if row.startswith(SUBMIT) else None
        require(found is not None, "invalid or unfenced projection row")
        seq, gen, display, width, height = map(int, found.groups()[:5])
        head, relative, trigger = map(float, found.groups()[5:8])
        active, move, recenter, release, native_frame, fmt, tracked = map(int, found.groups()[8:15])
        if found["elapsed"] is not None:
            elapsed = float(found["elapsed"])
            require(math.isfinite(elapsed) and elapsed > (receipt_times[-1] if receipt_times else 0),
                    "invalid managed receipt chronology")
            receipt_times.append(elapsed)
        transfer = found["transfer"]
        # The pinned fixture reaches ExitSteam only after the final transfer
        # fence completes. Transfers signal increasing values on that same
        # queue; the final fence covers both slots and all earlier copies.
        require(transfer == "Complete" or (allow_pipelined and expected < FRAME_COUNT),
                "projection transfer did not complete at the required boundary")
        transfers[transfer] += 1
        identity = (gen, width, height, fmt)
        if original is None:
            original = identity
        require(identity == original and 0 < gen < 2**64 and expected == seq and
                prior_frame < native_frame < 2**64 and prior_display < display < 2**63 and
                128 <= width <= 2048 and 128 <= height <= 2048, "frame, resource or chronology changed")
        require(pipeline == "Built-in" or pair == (gen, native_frame, display), "projection differs from typed eyes")
        require(all(math.isfinite(x) and abs(x) <= 100 for x in (head, relative)) and
                0 <= trigger <= 1 and (active or not trigger) and
                move >= moved and recenter >= recentered and release >= released, "invalid pose or action continuity")
        if tracked and anchor is None:
            anchor = head
        if move and not moved:
            require(tracked and abs(relative) >= .049 and abs(head - anchor) >= .049 and not recenter,
                    "missing tracked head translation")
        if recenter and not recentered:
            require(tracked and moved and neutral and active and trigger > .65 and abs(relative) <= .001 and not release,
                    "missing tracked trigger recenter")
        if release and not released:
            require(recentered and active and trigger < .25, "missing post-recenter trigger release")
        neutral = bool(active and tracked and (trigger < .25 or neutral and trigger <= .65))
        moved, recentered, released = bool(move), bool(recenter), bool(release)
        if prior_display:
            intervals.append((display - prior_display) / 1_000_000)
        prior_frame, prior_display = native_frame, display
    require(moved and recentered and released and next(evidence, None) is None, "incomplete or extra projection evidence")
    intervals.sort()
    mean = sum(intervals) / len(intervals)
    percentiles = {f"p{p}_ms": intervals[math.ceil(len(intervals) * p / 100) - 1] for p in (50, 95, 99)}
    verdict = {"pipeline": pipeline, "applicationProjectionCount": FRAME_COUNT, "swapchainFormat": original[-1],
               "matrixQualified": False, "stereoMirrorVerified": False,
               "frame_time": {"basis": "OpenXR predicted display cadence", "sample_count": len(intervals),
                              "avg_ms": mean, "fps": 1000 / mean, **percentiles}}
    if receipt_times:
        require(len(receipt_times) == FRAME_COUNT, "partial managed receipt timing")
        delivery = sorted(b - a for a, b in zip(receipt_times, receipt_times[1:]))
        avg = sum(delivery) / len(delivery)
        verdict["delivery_time"] = {
            "basis": "elapsed managed accepted pair receipt intervals", "sample_count": len(delivery),
            "avg_ms": avg, "fps": 1000 / avg,
            **{f"p{p}_ms": delivery[math.ceil(len(delivery) * p / 100) - 1] for p in (50, 95, 99)},
        }
    if allow_pipelined:
        verdict["transferStatuses"] = transfers
    return verdict
