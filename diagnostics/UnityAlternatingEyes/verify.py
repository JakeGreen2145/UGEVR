"""Replay the controlled player's cadence receipts and desktop pixel captures."""
import argparse
from pathlib import Path


def require(condition, message):
    if not condition:
        raise ValueError(message)


def expected_eyes(step):
    if step < 2:
        return [0, 1]
    if step == 20:
        return []
    start = max(start for start in (2, 7, 9, 12, 14, 16, 18, 21) if start <= step)
    return [(step - start) % 2]


def check_log(lines, opt_in):
    events = [line.split() for line in lines if line.startswith("ALT_")]
    require(len(events) >= 3 and events[0][:4] == [
        "ALT_PLAYER_SHADER", "Direct3D11", "Unlit/Color", "True"
    ] and len(events[0]) == 5 and int(events[0][4]) > 0, "Player marker shader unqualified")
    for line in lines:
        require("Shader Unsupported" not in line or
                not any(name in line for name in ("Unlit/Color", "Hidden/BlitCopy")),
                "Required player shader unsupported")
    require(events[1][:4] == [
        "ALT_BEGIN", "2019.4.31f1", "Direct3D11", str(opt_in)
    ] and events[-1] == ["ALT_END", "0"], "Unexpected runtime or unsuccessful run")
    frequency = int(events[1][4])
    require(frequency > 0, "Invalid clock")
    draws, mirrors = {}, {}
    for event, step, *fields in events[2:-1]:
        step = int(step)
        if event == "ALT_DRAW":
            draws.setdefault(step, []).append(tuple(map(int, fields)))
        elif event == "ALT_MIRROR":
            require(step not in mirrors, "Repeated presentation")
            mode, *numbers = fields
            mirrors[step] = (mode, *map(int, numbers))
        else:
            raise ValueError("Unknown event")
    steps = range(23 if opt_in else 2)
    ready = {0, 1, 3, 4, 5, 6, 8, 10, 13, 15, 17, 19, 22} & set(steps)
    require(set(mirrors) == ready and set(draws) == set(steps) - {20},
            "Unexpected frames in receipt")
    by_capture = {}
    previous_frame = previous_update = previous_fixed = -1
    for step in steps:
        observed = draws.get(step, [])
        require([eye for eye, *_ in observed] == expected_eyes(step),
                f"Wrong camera render order at step {step}")
        if not observed:
            continue
        _, frame, update, fixed = observed[0]
        require(frame > previous_frame and update > previous_update and fixed >= previous_fixed,
                "Gameplay counters did not advance independently")
        require(all(row[1:] == (frame, update, fixed) for row in observed),
                "Stereo render advanced simulation")
        previous_frame, previous_update, previous_fixed = frame, update, fixed
        for eye, *_ in observed:
            by_capture[eye, frame] = update

    last_generation = 0
    seen = {}
    for step in sorted(ready):
        mode, selected, display, generation, lf, lp, li, rf, rp, ri = mirrors[step]
        require(display == draws[step][0][1] and selected == int(step >= 7),
                "Wrong desktop frame or selected eye")
        require(0 < lp < li and 0 < rp < ri and
                max(li, ri) - min(lp, rp) <= frequency // 4, "Invalid eye timestamps")
        for eye, frame, pose, image in ((0, lf, lp, li), (1, rf, rp, ri)):
            require((eye, frame) in by_capture, "Presented eye has no completed render")
            key = (eye, frame)
            require(seen.setdefault(key, (generation, pose, image)) == (generation, pose, image),
                    "Retained eye was relabeled")
        fresh_generation = step in (0, 3, 8, 10, 13, 15, 17, 19, 22)
        require((generation > last_generation if fresh_generation else generation == last_generation),
                "Selection, resize, fault, scene or frame gap generation mismatch")
        last_generation = generation
        if step < 2:
            require(mode == "Sequential" and lf == rf == display and lp == rp and li < ri,
                    "Incorrect sequential baseline")
        else:
            require(mode == "Alternating" and min(lf, rf) == display - 1 and max(lf, rf) == display and
                    (li <= rp if lf < rf else ri <= lp) and
                    by_capture[0, lf] != by_capture[1, rf], "Incorrect alternating provenance")
    return set(steps), mirrors


def replay(folder, opt_in):
    steps, mirrors = check_log((folder / "player.log").read_text(encoding="utf-8-sig").splitlines(), opt_in)
    retained = {}
    for step in sorted(steps):
        desktop = (folder / f"{step}-desktop.rgb").read_bytes()
        image = (folder / f"{step}-mirror.rgb").read_bytes()
        require(len(image) == len(desktop) == 640 * 480 * 3, "Truncated image")
        if step not in mirrors:
            require(image == desktop, "Stale or disabled presentation changed desktop")
            continue
        _, eye, _, generation, lf, _, _, rf, _, _ = mirrors[step]
        key = generation, eye, (lf, rf)[eye]
        require(image != desktop and retained.setdefault(key, image) == image, "Unstable selected eye")
    return len(mirrors)


def self_test():
    baseline = [
        "ALT_PLAYER_SHADER Direct3D11 Unlit/Color True 1",
        "ALT_BEGIN 2019.4.31f1 Direct3D11 False 1000",
        "ALT_DRAW 0 0 1 10 5", "ALT_DRAW 0 1 1 10 5",
        "ALT_MIRROR 0 Sequential 0 1 1 1 10 20 1 10 30",
        "ALT_DRAW 1 0 2 11 5", "ALT_DRAW 1 1 2 11 5",
        "ALT_MIRROR 1 Sequential 0 2 1 2 40 50 2 40 60",
        "ALT_END 0",
    ]
    check_log(baseline, False)
    for index, replacement in (
        (0, "ALT_PLAYER_SHADER Direct3D11 Unlit/Color False 0"),
        (0, "ALT_PLAYER_SHADER Null Unlit/Color True 1"),
        (3, "ALT_DRAW 0 1 1 11 5"),
        (4, "ALT_MIRROR 0 Sequential 0 1 1 1 10 20 1 11 30"),
        (7, "ALT_MIRROR 1 Sequential 0 2 1 1 40 50 2 40 60"),
        (7, "ALT_MIRROR 1 Sequential 0 2 2 2 40 50 2 40 60"),
        (8, "ALT_END 1"),
    ):
        mutated = baseline[:]
        mutated[index] = replacement
        try:
            check_log(mutated, False)
        except ValueError:
            continue
        raise AssertionError(f"Mutation passed: {replacement}")
    print("Verifier fault controls passed")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("evidence", type=Path, nargs="?")
    parser.add_argument("--self-test", action="store_true")
    args = parser.parse_args()
    if args.self_test:
        self_test()
    else:
        editor_lines = (args.evidence / "editor.log").read_text(encoding="utf-8-sig").splitlines()
        builds = [line.split() for line in editor_lines if line.startswith("ALT_BUILD_SHADER ")]
        require(len(builds) == 1 and len(builds[0]) == 4 and
                builds[0][1:3] == ["Direct3D11", "Unlit/Color"] and int(builds[0][3]) > 0,
                "Editor marker shader unqualified")
        print(f"Verified baseline presentations: {replay(args.evidence / 'baseline', False)}")
        print(f"Verified opt-in presentations: {replay(args.evidence / 'opt-in', True)}")
