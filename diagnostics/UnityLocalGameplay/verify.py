"""Independently check Unity recipient ray, hits and CharacterController movement."""

import argparse
import json
import math
from pathlib import Path


DELIVERED = {
    "default-and-roomscale": ("Game", "north", (0, 0, 1), (0, 0, .25)),
    "head-aim-left-move": ("Head", "east", (1, 0, 0), (-.25, 0, 0)),
    "left-aim-head-move": ("LeftHand", "west", (-1, 0, 0), (.25, 0, 0)),
    "right-aim-game-move": ("RightHand", "south", (0, 0, -1), (.25, 0, 0)),
    "vertical-aim": ("Head", "ceiling", (0, 1, 0), (0, 0, .25)),
    "two-hands": ("TwoHandRightPrimary", "north", (0, 0, 1), (-.25, 0, 0)),
    "support-loss-neutral-move": ("RightHand", "south", (0, 0, -1), (0, 0, 0)),
    "primary-loss-game-aim": ("Game", "north", (0, 0, 1), (-.25, 0, 0)),
    "coincident-hands": ("RightHand", "south", (0, 0, -1), (-.25, 0, 0)),
    "fresh": ("TwoHandRightPrimary", "north", (0, 0, 1), (-.25, 0, 0)),
    "fresh-generation": ("Game", "north", (0, 0, 1), (0, 0, .25)),
}
CASE_ORDER = [
    *list(DELIVERED)[:-1],
    "duplicate", "stale", "remote-recipient", "wrong-routed-recipient",
    "foreign-source", "old-generation", "menu", "revoked", "old-after-rebind", "fresh-generation",
]
ZERO = (0, 0, 0)


def require(condition, label):
    if not condition:
        raise ValueError(label)


def vector(row, field, expected):
    for axis, value in zip("xyz", expected):
        actual = row[field][axis]
        require(type(actual) in (int, float) and math.isfinite(actual) and abs(actual - value) < .002,
                f"{row['step']} {field}.{axis}: expected {value}, observed {actual}")


def verify(rows):
    require([row["step"] for row in rows] == CASE_ORDER, "Incomplete, extra, or out-of-order cases")
    for row in rows:
        step = row["step"]
        accepted = step in DELIVERED
        aim, hit, ray, request = DELIVERED.get(step, ("none", "", ZERO, ZERO))
        require(row["delivered"] is accepted and row["calls"] == int(accepted), f"{step}: delivery count")
        require(row["otherCalls"] == 0, f"{step}: remote recipient invoked")
        require((row["effectiveAim"], row["hit"]) == (aim, hit), f"{step}: effective aim or physics hit")
        vector(row, "request", request)
        vector(row, "rayOrigin", (0, 1.5, 0) if accepted else ZERO)
        vector(row, "rayDirection", ray)
        vector(row, "body", (request[0], 1 + request[1], request[2]))
        vector(row, "other", (12, 1, 0))
        vector(row, "roomscale", (.125, 0, 0) if step == "default-and-roomscale" else ZERO)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("receipt", type=Path)
    verify([json.loads(line) for line in parser.parse_args().receipt.read_text(encoding="utf-8").splitlines()])
    print("Unity recipient, physics hits, movement and ownership receipt passed.")
