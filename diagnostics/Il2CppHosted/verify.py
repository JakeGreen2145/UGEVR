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
    require([(update, x, y) for update, _, _, _, x, y in truth] ==
            [(8, 11, 707), (13, 12, 707), (18, 23, 707), (23, 0, 0), (28, 12, 707),
             (38, 37, 707)], "fixture motion")
    offset = truth[0][1] - truth[0][0]
    require(all(frame == offset + update for update, frame, *_ in truth), "fixture frame order")
    original, scene = truth[0][2:4]
    replacement = truth[2][2]
    final, next_scene = truth[-1][2:4]
    require(original and replacement and final and replacement != original and scene != next_scene
            and [row[2] for row in truth[:5]] == [original, original, replacement, 0, original]
            and all(row[3] == scene for row in truth[:5]), "fixture lifetime")
    events = [line.split("UGEVR_HOST ", 1)[1].strip() for line in loader.splitlines()
              if "UGEVR_HOST " in line]
    require(events and events[0] == "startup=LateUpdate" and events[-1] == "cleanup=Ok read=Drained",
            "startup or drain")
    expected = [(gen, camera, handle if camera else 0, x)
                for gen, (_, _, camera, handle, x, _) in zip((1, 1, 2, 2, 3, 4), truth)]
    samples = {}
    previous = None
    for index, line in enumerate(events[1:-1], 1):
        op, seq, frame, gen, camera, handle, dead, *pose = line.split()
        frame = int(frame)
        require(op == "sample" and int(seq) == index and dead in ("0", "1"), "callback order")
        require(previous is None or frame == previous + 1, "missing or repeated Unity frame")
        previous = frame
        pose = list(map(float, pose))
        require(len(pose) == 7, "incomplete pose")
        state = (int(gen), int(camera), int(handle), round(pose[0]))
        target = [state[3], 2, -3, 0, 2**-.5, 0, 2**-.5] if state[1] else [0] * 7
        require(all(math.isclose(a, b, abs_tol=.001) for a, b in zip(pose, target)), "world pose")
        samples[frame] = (state, int(dead))

    for (_, frame, *_), state in zip(truth, expected):
        require(samples.get(frame) == (state, 0), f"readback disagrees at Unity frame {frame}")

    # A deferred Destroy or single-scene load can become visible before
    # LateUpdate on the request frame or by the following LateUpdate.
    for frame, (state, dead) in samples.items():
        update = frame - offset
        if update < 1 and state == (0, 0, 0, 0) and not dead:
            continue
        phase = sum(update >= transition for transition in (10, 15, 20, 25, 30))
        if update in (20, 30) and state == expected[phase - 1]:
            phase -= 1
        destroyed = phase in (3, 5) and samples[frame - 1][0] != state
        require(state == expected[phase] and dead == destroyed, f"wrong transition at Unity frame {frame}")
    return len(samples)


if __name__ == "__main__":
    print(verify(*(Path(p).read_text(encoding="utf-8-sig") for p in sys.argv[1:])), "verified samples")
