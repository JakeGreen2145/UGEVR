"""Correlate one short Firewatch menu command with a supervised OpenVR window."""
from datetime import datetime
from pathlib import Path
import sys

if __package__:
    from .verify_outer_menu import receiver_samples, simulated_hands
    from .verify_simulated_launches import require
else:
    from verify_outer_menu import receiver_samples, simulated_hands
    from verify_simulated_launches import require


# Keep both previous tap durations replayable with the same receipt requirements.
TAP_MS = (140, 160, 220)
PULSES = {"menuDown": (TAP_MS, -0.95, 0), "menuUp": (TAP_MS, 0.95, 0), "confirmResume": ((400,), 0, 1)}


def timestamp(value):
    return datetime.fromisoformat(value.strip().replace("Z", "+00:00")).timestamp()


def check_pulse(folder, label, pid, start):
    durations, y, a = PULSES[label]
    command = (folder / f"{label}-input.txt").read_text().split()
    require(len(command) == 10 and command[1].isdigit() and int(command[1]) in durations, "Unexpected duration")
    duration = int(command[1])
    require(command[0].isdigit() and list(map(float, command[1:])) ==
            [duration, 0, y, 0, 0, 0, a, 0, 0], "Unexpected simulator command")
    origin = timestamp((folder / f"{label}-origin.txt").read_text())
    before = held = after = 0
    previous = float("-inf")
    for row in receiver_samples(folder / f"{label}-window.jsonl", pid, start):
        t = (timestamp(row["timestamp"]) - origin) * 1000
        require(t > previous, "Receiver timestamps out of order")
        previous = t
        hands = simulated_hands(row["snapshot"], pid)
        left, right = hands["LeftHand"], hands["RightHand"]
        require(int(left["pressed"]) == 0 and left["axes"][0][0] == 0
                and left["axes"][1:] == [[0, 0]] * 4 and right["axes"] == [[0, 0]] * 5,
                "Unexpected simultaneous input")
        state = left["axes"][0][1], int(right["pressed"])
        neutral = state == (0, 0)
        if t < 0:
            require(neutral, "Missing neutral baseline")
            before += t > -500
        elif t < duration:
            require(neutral or state == (y, a << 7), "Unexpected menu input")
            held += not neutral
        elif t >= duration + 100:
            require(neutral, "Input remained active after release")
            after += t < duration + 600
        else:
            require(neutral or state == (y, a << 7), "Unexpected release input")
    require(min(before, held, after) >= 2, "Insufficient baseline, held or release samples")
    return held


if __name__ == "__main__":
    _, directory, checkpoint, process, ticks = sys.argv
    count = check_pulse(Path(directory), checkpoint, int(process), int(ticks))
    print(f"{checkpoint} observed in {count} OpenVR samples with neutral baseline and release")
