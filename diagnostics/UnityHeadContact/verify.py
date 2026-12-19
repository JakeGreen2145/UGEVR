"""Replay a Null-device head-contact receipt against fixed scene geometry."""

import argparse
import json
import math
from pathlib import Path


# Sweeping no body, the head enters the elevated box at X=1 and leaves
# underneath its bottom face at Y=2.3. The near band is [.1,.5] units.
EXPECTED = [
    ("opt-out", "Unavailable", 0, (0, 2.8, 0)),
    ("owned-and-trigger-excluded", "Clear", 0, (0, 2.8, 0)),
    ("near", "Near", .5, (.7, 2.8, 0)),
    ("surface-contact", "Contact", 1, (.95, 2.8, 0)),
    ("penetration", "Contact", 1, (1.2, 2.8, 0)),
    ("stale-frame", "Unavailable", 0, (1.2, 2.8, 0)),
    ("wrong-scene", "Unavailable", 0, (1.2, 2.8, 0)),
    ("older-sample-ignored", "Contact", 1, (1.2, 2.8, 0)),
    ("duck-clear", "Clear", 0, (1.2, 1.6, 0)),
    ("vertical-return", "Contact", 1, (1.2, 2.8, 0)),
    ("tracking-loss", "Unavailable", 0, (1.2, 2.8, 0)),
    ("reacquire", "Contact", 1, (1.2, 2.8, 0)),
    ("teleport-invalidated", "Unavailable", 0, (1.2, 2.8, 0)),
    ("teleport-resample", "Clear", 0, (0, 2.8, 0)),
    ("saturation", "Unavailable", 0, (5, 2.8, 0)),
    ("before-scene-transfer", "Contact", 1, (1.2, 2.8, 0)),
    ("old-scene-after-transfer", "Unavailable", 0, (1.2, 2.8, 0)),
    ("new-scene-clear", "Clear", 0, (1.2, 2.8, 0)),
    ("before-disable", "Contact", 1, (1.2, 2.8, 0)),
    ("owner-disabled", "Unavailable", 0, (1.2, 2.8, 0)),
]


def near(actual, expected, label):
    if type(actual) not in (int, float) or not math.isfinite(actual) or abs(actual - expected) > .001:
        raise ValueError(f"{label}: expected {expected}, observed {actual}")


def verify(rows):
    if len(rows) != len(EXPECTED):
        raise ValueError("Incorrect receipt length")
    for row, (step, status, opacity, head) in zip(rows, EXPECTED):
        if (row["step"], row["status"]) != (step, status):
            raise ValueError(f"{step}: expected {status}, observed {row['step']}/{row['status']}")
        near(row["opacity"], opacity, f"{step} opacity")
        for field, expected in (("head", head), ("local", (0, 1, 0)), ("other", (12, 1, 0))):
            for axis, value in zip("xyz", expected):
                near(row[field][axis], value, f"{step} {field}.{axis}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("receipt", type=Path)
    path = parser.parse_args().receipt
    verify([json.loads(line) for line in path.read_text(encoding="utf-8").splitlines()])
    print("Independent head-contact and fade-opacity receipt passed.")
