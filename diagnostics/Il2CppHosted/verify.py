"""Compare a single fresh BepInEx log with the fixture's independent Unity log."""
import math
from pathlib import Path
import sys


def require(condition, reason):
    if not condition:
        raise ValueError(reason)


def verify(player, loader):
    truth = [tuple(map(int, line.split()[1:])) for line in player.splitlines()
             if line.startswith("HOST_TRUTH ")]
    require([(frame, x, y) for frame, _, _, x, y in truth] ==
            [(8, 11, 707), (13, 12, 707), (18, 23, 707), (23, 0, 0), (28, 12, 707),
             (38, 37, 707)], "fixture motion")
    original, scene = truth[0][1:3]
    replacement = truth[2][1]
    final, next_scene = truth[-1][1:3]
    require(original and replacement and final and replacement != original and scene != next_scene
            and [row[1] for row in truth[:5]] == [original, original, replacement, 0, original]
            and all(row[2] == scene for row in truth[:5]), "fixture lifetime")
    events = [line.split("UGEVR_HOST ", 1)[1].strip() for line in loader.splitlines()
              if "UGEVR_HOST " in line]
    require(events and events[0] == "startup=LateUpdate" and events[-1] == "cleanup=Ok read=Drained",
            "startup or drain")
    expected = [(1, original, scene, 11), (1, original, scene, 12), (2, replacement, scene, 23),
                (2, 0, 0, 0), (3, original, scene, 12), (4, final, next_scene, 37)]
    states = []
    deaths = 0
    for index, line in enumerate(events[1:-1], 1):
        op, seq, gen, camera, handle, dead, *pose = line.split()
        require(op == "sample" and int(seq) == index and dead in ("0", "1"), "callback order")
        pose = list(map(float, pose))
        require(len(pose) == 7, "incomplete pose")
        state = (int(gen), int(camera), int(handle), round(pose[0]))
        target = [state[3], 2, -3, 0, 2**-.5, 0, 2**-.5] if state[1] else [0] * 7
        require(all(math.isclose(a, b, abs_tol=.001) for a, b in zip(pose, target)), "world pose")
        if state == (0, 0, 0, 0) and not states and dead == "0":
            continue
        changed = not states or states[-1] != state
        if changed:
            states.append(state)
        if dead == "1":
            deaths += 1
            require(len(states) in (4, 6) and changed, "late destruction")

    require(states == expected and deaths == 2, "camera generations or destruction")
    return len(events) - 2


if __name__ == "__main__":
    print(verify(*(Path(p).read_text(encoding="utf-8-sig") for p in sys.argv[1:])), "verified samples")
