"""Check a controlled Unity player's JSONL receipt without starting Unity."""

import argparse
import json
import math
from pathlib import Path


CASES = [
    ("opt-out", "OptOut", (0, 0, 0)),
    ("baseline", "Baseline", (0, 0, 0)),
    ("free", "Swept", (.5, 0, 0)),
    ("duplicate", "Duplicate", (0, 0, 0)),
    ("partial", "Swept", (2, 0, 0)),
    ("blocked", "Swept", (.5, 0, 0)),
    ("door-open", "Stationary", (0, 0, 0)),
    ("reverse", "Swept", (-.25, 0, 0)),
    ("gravity", "Stationary", (0, 0, 0)),
    ("platform", "Stationary", (0, 0, 0)),
    ("lost", "Untracked", (0, 0, 0)),
    ("reacquire", "Baseline", (0, 0, 0)),
    ("reacquired-step", "Swept", (.25, 0, 0)),
    ("turn", "Baseline", (0, 0, 0)),
    ("turned-step", "Swept", (0, 0, -.25)),
    ("teleport", "Baseline", (0, 0, 0)),
    ("recenter", "Baseline", (0, 0, 0)),
    ("recentered-step", "Swept", (0, 0, -.25)),
    ("respawn", "Baseline", (0, 0, 0)),
    ("respawned-step", "Swept", (0, 0, -.25)),
]


def require(condition, message):
    if not condition:
        raise ValueError(message)


def vector(row, field):
    value = tuple(row[field][axis] for axis in "xyz")
    require(all(type(x) in (int, float) and math.isfinite(x) for x in value), field)
    return value


def difference(end, start):
    return tuple(b - a for a, b in zip(start, end))


def near(actual, expected, label, tolerance=.002):
    require(all(abs(a - b) <= tolerance for a, b in zip(actual, expected)),
            f"{label}: expected {expected}, observed {actual}")


def verify(path):
    rows = [json.loads(line) for line in path.read_text(encoding="utf-8").splitlines()]
    require(len(rows) == len(CASES), "Incomplete or extra scenario records")
    previous = (0, 1, 0)
    previous_view = None
    for row, (name, status, request) in zip(rows, CASES):
        require((row["step"], row["status"]) == (name, status), f"{name}: incorrect phase outcome")
        before, after = vector(row, "before"), vector(row, "after")
        near(vector(row, "requested"), request, f"{name} request")
        actual = difference(after, before)
        near(vector(row, "accepted"), actual, f"{name} attribution")
        near(vector(row, "other"), (12, 1, 0), f"{name} other player")
        near(difference(vector(row, "interaction"), after), (0, .75, 0), f"{name} interaction")

        if name == "teleport":
            near(before, (-4, 2, 3), "teleport destination")
        elif name == "respawn":
            near(before, (0, 1, 0), "new local body")
        else:
            outside = {"gravity": (0, -.25, 0), "platform": (0, 0, 2)}.get(name, (0, 0, 0))
            near(difference(before, previous), outside, f"{name} outside movement")
        previous = after

        if name == "partial":
            # Door's near face is x=1.5. Radius is .25 and skin width is .02.
            require(1.21 <= after[0] <= 1.29 and .7 < actual[0] < .8, "partial sweep missed door")
            near(actual[1:], (0, 0), "partial lateral/vertical movement")
        elif name == "blocked":
            near(actual, (0, 0, 0), "closed door blocked motion", tolerance=.025)
            require(after[0] <= 1.29, "blocked sweep penetrated the door")
        else:
            near(actual, request, f"{name} observed body displacement")

        view = vector(row, "view")
        height = 0 if name == "baseline" else .3
        near((view[1] - after[1],), (height,), f"{name} vertical view")
        if name in ("opt-out", "free", "partial", "door-open", "reverse"):
            expected_x = {"opt-out": .5, "free": .5, "partial": 2.5, "door-open": 3, "reverse": 2.75}
            near((view[0], view[2]), (expected_x[name], 0), f"{name} horizontal view")
        if name in ("recenter", "recentered-step", "respawn", "respawned-step"):
            anchor = (-4, 2.3, 3) if name.startswith("recenter") else (0, 1.3, 0)
            offset = -.25 if name.endswith("-step") else 0
            near(view, (anchor[0], anchor[1], anchor[2] + offset), f"{name} composed view")
        if name in ("lost", "turned-step"):
            expected = (0, 0, 0) if name == "lost" else (0, 0, -.25)
            near(difference(view, previous_view), expected, f"{name} view motion")
        previous_view = view


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("receipt", type=Path)
    verify(parser.parse_args().receipt)
    print("Roomscale controlled-player receipt passed.")
