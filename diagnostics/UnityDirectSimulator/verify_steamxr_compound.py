"""Replay the original standard-loader IL2CPP application trace."""
import math
import re

PREFIX = "UGEVR_STEAMXR "
EYES = "UGEVR_DIRECT_SIMULATOR eye "
PIPELINES = ("Built-in", "URP", "HDRP")
LOG_LIMIT = 8 << 20
FRAME_COUNT = 90
FLOAT = r"[+-]?(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+)(?:[eE][+-]?[0-9]+)?"
FRAME = re.compile(
    r"submit frame=([0-9]+) session=([0-9]+) swapchain=([0-9]+) image=([0-9]+) display=([0-9]+) "
    r"width=([0-9]+) height=([0-9]+) "
    + " ".join(f"{name}=({FLOAT})" for name in ("headX", "relativeX", "trigger"))
    + r" active=([01]) moved=([01]) recentered=([01]) released=([01]) elapsedMs=([0-9]+\.[0-9]{6})"
      r" format=(28|29|87|91) positionTracked=([01])"
)
EYE = re.compile(r"pipeline=(URP|HDRP) generation=1 seq=([0-9]+) display=([0-9]+) eye=([01]) detached=yes")


def require(ok, reason):
    if not ok:
        raise ValueError(reason)


def replay(raw, pipeline):
    require(pipeline in PIPELINES and 0 < len(raw) <= LOG_LIMIT, "invalid route or log size")
    # Unity 2019 appends a single space to Debug.Log text in the player log.
    lines = [line.removesuffix(" ") for line in raw.decode("utf-8-sig").splitlines()]
    require(not any(line.startswith(("UGEVR_DIRECT_SIMULATOR HELD ", "UGEVR_DIRECT_SIMULATOR REFUSED ",
                                     "UGEVR_DIRECT_SIMULATOR SRP_ABORT ")) for line in lines), "player refused")
    trace = [line for line in lines if line.startswith((PREFIX + "route=", PREFIX + "submit ",
                                                         PREFIX + "DRAINED ", EYES))]
    require(len(trace) >= FRAME_COUNT + 2
            and trace[0] == PREFIX + f"route={pipeline} backend=IL2CPP api=D3D11"
            and trace[-1] == PREFIX + "DRAINED submission and input telemetry; mirror not verified",
            "missing original application lifecycle")
    elapsed = []
    previous_display, previous_move, previous_recenter, previous_release = 0, False, False, False
    original = None
    neutral = False
    tracked_anchor = None
    events = iter(trace[1:-1])
    prior_eye_key = (0, 0)
    for number in range(1, FRAME_COUNT + 1):
        eyes = None
        row = next(events, "")
        while pipeline != "Built-in" and row.startswith(EYES):
            left = EYE.fullmatch(row.removeprefix(EYES))
            right = EYE.fullmatch(next(events, "").removeprefix(EYES))
            require(left and right and left[1] == right[1] == pipeline and left[4] == "0" and right[4] == "1"
                    and left.groups()[:3] == right.groups()[:3], "unpaired or changed SRP eye")
            eyes = int(left[2]), int(left[3])
            require(eyes[0] > prior_eye_key[0] and eyes[1] > prior_eye_key[1], "repeated SRP eye key")
            prior_eye_key = eyes
            row = next(events, "")
        match = FRAME.fullmatch(row.removeprefix(PREFIX))
        require(match is not None, "invalid original frame record")
        seq, session, swapchain, image, display, width, height = map(int, match.groups()[:7])
        head, relative, trigger = map(float, match.groups()[7:10])
        active, moved, recentered, released = map(int, match.groups()[10:14])
        now = float(match[15])
        tracked = match[17] == "1"
        require(seq == number and 0 < session < 2**64 and 0 < swapchain < 2**64 and image < 2**32
                and previous_display < display < 2**63 and 128 <= width <= 2048 and 128 <= height <= 2048
                and all(math.isfinite(x) and abs(x) <= 100 for x in (head, relative))
                and 0 <= trigger <= 1 and (active or not trigger) and (now > elapsed[-1] if elapsed else now > 0)
                and now < 70000, "invalid chronology, pose or active input")
        current = (session, swapchain, width, height, int(match[16]))
        if original is None:
            original = current
        require(original == current and moved >= previous_move and recentered >= previous_recenter,
                "session, movement or recenter continuity changed")
        if pipeline != "Built-in":
            require(eyes is not None and eyes[1] == display, "typed SRP eyes and scored projection disagree")
        if tracked and tracked_anchor is None:
            tracked_anchor = head
        if moved and not previous_move:
            require(tracked and abs(relative) >= .049 and abs(head - tracked_anchor) >= .049 and not recentered,
                    "missing tracked head translation")
        if recentered and not previous_recenter:
            require(tracked and previous_move and neutral and active and trigger > .65 and abs(relative) <= .001
                    and not released, "recenter did not follow a tracked move and trigger edge")
        if recentered and released and not previous_release:
            require(previous_recenter and active and trigger < .25, "missing sampled post-recenter release")
        neutral = tracked and bool(active) and (trigger < .25 or (neutral and trigger <= .65))
        previous_display, previous_move, previous_recenter = display, bool(moved), bool(recentered)
        previous_release = bool(recentered and released)
        elapsed.append(now)
    require(previous_recenter and previous_release and next(events, None) is None,
            "incomplete input and recenter proof or extra original events")
    offsets = sorted(b - a for a, b in zip(elapsed, elapsed[1:]))
    mean = sum(offsets) / len(offsets)
    percentiles = {f"p{p}_ms": offsets[math.ceil(len(offsets) * p / 100) - 1] for p in (50, 95, 99)}
    return {"pipeline": pipeline, "applicationProjectionCount": FRAME_COUNT, "matrixQualified": False,
            "swapchainFormat": original[-1],
            "stereoMirrorVerified": False, "frame_time": {"sample_count": len(offsets), "fps": 1000 / mean,
                                                        "avg_ms": mean, **percentiles}}
