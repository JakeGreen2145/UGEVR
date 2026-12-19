"""Verify independent Unity transform observations from the scripted turning player."""
import argparse
import json
import math
from pathlib import Path


STEPS = (
    ("game-default", "GameOwned"),
    ("smooth-neutral", "Idle"),
    ("roomscale-seed", "Idle"),
    ("clear", "Applied"),
    ("duplicate", "Duplicate"),
    ("stale", "Unavailable"),
    ("held-after-stale", "WaitingForNeutral"),
    ("remote", "GameOwned"),
    ("invalid-neutral", "Idle"),
    ("invalid-head", "Unavailable"),
    ("held-after-invalid", "WaitingForNeutral"),
    ("snap-neutral", "Idle"),
    ("blocked", "Applied"),
    ("wall-open-held", "WaitingForNeutral"),
    ("tracking-loss", "Unavailable"),
    ("held-after-loss", "WaitingForNeutral"),
    ("old-source", "Unavailable"),
    ("held-after-rebind", "WaitingForNeutral"),
    ("fresh-neutral", "Idle"),
    ("reverse", "Applied"),
)
ZERO, FORWARD, RIGHT = (0, 0, 0), (0, 0, 1), (1, 0, 0)
HEAD = (1, 1.6, 0)
VECTORS = ("before", "after", "headBefore", "headAfter", "forwardBefore", "forwardAfter",
           "remoteBefore", "remoteAfter", "remoteForwardBefore", "remoteForwardAfter",
           "viewBefore", "viewAfter", "anchorBefore", "anchorAfter")


def require(condition, message):
    if not condition:
        raise ValueError(message)


def vector(row, field):
    value = tuple(row[field][axis] for axis in "xyz")
    require(all(type(item) in (float, int) and math.isfinite(item) for item in value),
            f"{row['step']} invalid {field}")
    return value


def near(actual, expected, message, tolerance=.003):
    require(math.dist(actual, expected) <= tolerance, f"{message}: {actual} vs {expected}")


def verify(rows):
    require(len(rows) == len(STEPS), "wrong phase count")
    writes = 0
    previous = None
    for row, (step, status) in zip(rows, STEPS):
        require(row["step"] == step and row["status"] == status, f"{step}: wrong transition")
        require(row["batch"] is True and row["unity"] == "2019.4.31f1" and row["graphics"] == "Null",
                f"{step}: wrong runtime")
        p = {field: vector(row, field) for field in VECTORS}
        for suffix in ("Before", "After"):
            near(p["remote" + suffix], (12, 0, 0), f"{step}: remote body moved")
            near(p["remoteForward" + suffix], FORWARD, f"{step}: remote actor turned")
        if step in ("game-default", "smooth-neutral", "snap-neutral"):
            writes = 0
            near(p["before"], ZERO, f"{step}: start body")
            near(p["headBefore"], (.75, 1.6, 0) if step == "smooth-neutral" else HEAD,
                 f"{step}: start head")
            near(p["viewBefore"], ZERO, f"{step}: start roomscale correction")
            near(p["anchorBefore"], ZERO, f"{step}: start anchor correction")
            near(p["forwardBefore"], FORWARD, f"{step}: start heading")
        else:
            for before, after in (("before", "after"), ("headBefore", "headAfter"),
                                  ("forwardBefore", "forwardAfter"), ("viewBefore", "viewAfter"),
                                  ("anchorBefore", "anchorAfter")):
                near(p[before], previous[after], f"{step}: discontinuity in {before}")
        previous = p
        if status == "Applied":
            writes += 1
            near(p["headBefore"], p["headAfter"], f"{step}: pivot head moved")
            near(p["forwardAfter"], FORWARD if step == "reverse" else RIGHT,
                 f"{step}: actual game-facing heading")
        elif step == "game-default":
            near(p["after"], ZERO, "default body translated")
            near(p["forwardAfter"], RIGHT, "default game did not turn")
            near(p["headAfter"], (0, 1.6, -1), "default game head did not follow body")
        elif step == "roomscale-seed":
            near(p["after"], (.25, 0, 0), "roomscale seed sweep did not move the capsule")
            near(p["headAfter"], HEAD, "roomscale seed double-counted the accepted sweep")
            near(p["forwardAfter"], FORWARD, "roomscale seed changed heading")
            near(p["viewAfter"], (-.25, 0, 0), "roomscale seed correction")
            near(p["anchorAfter"], ZERO, "roomscale seed moved turning anchor")
        else:
            near(p["after"], p["before"], f"{step}: unexpected body movement")
            near(p["headAfter"], p["headBefore"], f"{step}: unexpected head movement")
            near(p["forwardAfter"], p["forwardBefore"], f"{step}: unexpected yaw")
        if step == "clear":
            near(p["after"], (1.25, 0, 1), "clear pivot displacement")
            near(p["viewBefore"], (-.25, 0, 0), "clear pivot pre-rebase correction")
            near(p["viewAfter"], (0, 0, .25), "clear pivot post-rebase correction")
            delta = tuple(a - b for a, b in zip(p["anchorAfter"], p["anchorBefore"]))
            near(delta, (-.25, 0, -.25), "clear pivot anchor delta after roomscale rebase")
        if step == "blocked":
            # Wall front at z=.60, capsule radius .25 and skin width .01.
            x, y, z = p["after"]
            require(.30 <= z <= .39 and .25 <= x <= 1.1 and abs(y) < .003,
                    f"blocked pivot did not stop at the wall: {p['after']}")
        if step == "reverse":
            dx, dy, dz = (a - b for a, b in zip(p["after"], p["before"]))
            # Existing world anchor offset is unchanged by the body rotation.
            near((dx, dy, dz), (-1, 0, -1), "fresh reverse pivot displacement")
        for name in ("yawWrites", "pivotWrites", "anchorWrites", "rebases"):
            require(type(row[name]) is int and row[name] == writes, f"{step}: wrong {name}")
        require(type(row["gameYawWrites"]) is int and row["gameYawWrites"] == 1,
                f"{step}: duplicate game yaw or missing default")
        contact = "Contact" if step in ("snap-neutral", "blocked") else "Clear"
        require(row["contactBefore"] == row["contactAfter"] == contact, f"{step}: wrong head contact")
        require(row["invalidated"] == ("Unavailable" if status == "Applied" else ""),
                f"{step}: cached contact survived rebase")
        phase = ("Baseline" if status == "Applied" or step in ("smooth-neutral", "snap-neutral")
                 else "Swept" if step == "roomscale-seed"
                 else "Stationary" if step == "wall-open-held" else "")
        require(row["roomscale"] == phase, f"{step}: incorrect roomscale phase")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("receipt", type=Path)
    args = parser.parse_args()
    try:
        verify([json.loads(line) for line in args.receipt.read_text(encoding="utf-8").splitlines()])
    except (KeyError, TypeError, ValueError, OverflowError, OSError) as error:
        parser.exit(1, f"Turning receipt rejected: {error}\n")
    print(f"Turning receipt accepted ({len(STEPS)} phases).")


if __name__ == "__main__":
    main()
