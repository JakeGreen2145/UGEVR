"""Replay only the game's handler trace. No Unity, adapter or platform dependencies."""
import argparse
import math
from pathlib import Path


def expected():
    # Independent original screen coordinates of the four cell centres.
    cells = dict(A=(240, 180), B=(560, 180), C=(240, 420), D=(560, 420), R=(240, 180))
    zero = (0, 0)

    def emit(cell, kinds, point=None, press=None, delta=zero, scroll=zero):
        x, y = point or cells[cell]
        for kind in kinds.split():
            yield (scenario, cell, kind, -49001, x, y, x - 400, y - 300,
                   1, int(press is not None), *(press or zero), *delta, *scroll)

    for scenario in ("crop", "full"):
        for cell in "ABCD":
            yield from emit(cell, "enter")
            yield from emit(cell, "down init up click", press=cells[cell])
            yield from emit(cell, "exit")
    scenario = "edges"
    yield from emit("A", "enter", (208, 108))
    edge = (591.36, 443.2)
    for cell, kind in (("A", "exit"), ("D", "enter")):
        yield from emit(cell, kind, edge, delta=(383.36, 335.2))
    yield from emit("D", "exit", edge)

    def press_a():
        yield from emit("A", "enter")
        yield from emit("A", "down init", press=cells["A"])

    def drag_to_b():
        for cell, kinds in (("A", "exit"), ("B", "enter"), ("A", "begin drag")):
            yield from emit(cell, kinds, cells["B"], cells["A"], (320, 0))

    scenario = "drag"
    yield from press_a()
    yield from drag_to_b()
    yield from emit("B", "scroll", press=cells["A"], scroll=(1, -2))
    yield from emit("A", "up end", cells["B"], cells["A"])
    yield from emit("B", "exit")
    for dragging in (False, True):
        for loss in ("tracking", "focus", "owner", "capture"):
            scenario = loss + ("-drag" if dragging else "-press")
            yield from press_a()
            if dragging:
                yield from drag_to_b()
                yield from emit("A", "up end", cells["B"], cells["A"])
                yield from emit("B", "exit")
            else:
                yield from emit("A", "up", press=cells["A"])
                yield from emit("A", "exit")
            yield from emit("A", "enter exit")
    scenario = "replace"
    yield from press_a()
    yield from emit("A", "up", press=cells["A"])
    yield from emit("A", "exit")
    yield from emit("R", "enter exit")
    scenario = "dispose"
    yield from emit("B", "enter")
    yield from emit("B", "down init up", press=cells["B"])
    yield from emit("B", "exit")


def verify(lines):
    rows = list(expected())
    if len(lines) != len(rows) + 1:
        raise ValueError(f"Expected {len(rows)} events and a module receipt, got {len(lines)} lines")
    for index, (line, row) in enumerate(zip(lines, rows), 1):
        fields = line.split()
        if len(fields) != len(row) or tuple(fields[:3]) != row[:3] or int(fields[3]) != row[3]:
            raise ValueError(f"Wrong event {index}: {line}, expected {row}")
        for column in range(4, len(row)):
            # pressPosition is undefined when there is no press raycast.
            if column in (10, 11) and not row[9]:
                continue
            value = float(fields[column])
            if not math.isfinite(value) or abs(value - row[column]) > (0 if column in (8, 9) else .02):
                raise ValueError(f"Wrong event {index} field {column}: {line}, expected {row}")
    tag, before, after = lines[-1].split()
    if tag != "preserved" or int(before) < 1 or int(after) <= int(before):
        raise ValueError("Missing original input module or selection")
    return len(rows)


def verify_visible(lines, rgb, state):
    count = verify(lines)
    if len(rgb) != 800 * 600 * 3:
        raise ValueError("Wrong visible RGB24 extent")
    # Join actual event coordinates to the independently authored colours.
    for prefix, colour in (("drag A down ", b"\xff\x00\x00"),
                           ("drag B scroll ", b"\x00\xff\x00")):
        fields = next(line.split() for line in lines if line.startswith(prefix))
        x, y = (round(float(value)) for value in fields[4:6])
        for row in range(y - 3, y + 4):
            start = (row * 800 + x - 3) * 3
            if rgb[start:start + 21] != colour * 7:
                raise ValueError(f"Visible target mismatch at {x},{y}")
    if state.splitlines() != ["text append loss rearm delete 2 peer 0 1 selection-empty"]:
        raise ValueError("Missing text, isolation or peer positive receipt")
    return count


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("trace", type=Path)
    parser.add_argument("--visible", action="store_true")
    args = parser.parse_args()
    lines = args.trace.read_text(encoding="utf-8-sig").splitlines()
    if args.visible:
        directory = args.trace.parent
        count = verify_visible(lines, (directory / "visible.rgb").read_bytes(),
                               (directory / "visible-state.txt").read_text(encoding="utf-8-sig"))
    else:
        count = verify(lines)
    print("PASS", count, "game handler events")
