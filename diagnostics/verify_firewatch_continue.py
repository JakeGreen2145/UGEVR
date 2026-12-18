"""Check the simulated Firewatch Continue, reload and movement experiment."""
import argparse
from datetime import datetime
from itertools import groupby
import json
from pathlib import Path
import re

import numpy as np
import yaml
from PIL import Image

if __package__:
    from .verify_firewatch_pulse import check_pulse
    from .verify_outer_menu import simulated_hands
    from .measure_simulated_eyes import audit, view_center
    from .verify_live_tracking import check_recenter_frames
    from .verify_simulated_launches import payload_hashes, require, verify_session
else:
    from verify_firewatch_pulse import check_pulse
    from verify_outer_menu import simulated_hands
    from measure_simulated_eyes import audit, view_center
    from verify_live_tracking import check_recenter_frames
    from verify_simulated_launches import payload_hashes, require, verify_session


def check_body_filter(folder, log):
    """Match every captured Firewatch pair to the renderer restoration log."""
    images = folder / "UnityVR-evidence"
    prime = int((folder / "prime.frame").read_text())
    frames = sorted(int(path.stem[8:]) for path in images.glob("capture-[0-9]*.json"))
    require(len(frames) > 1 and frames[0] == prime > 0 and len(set(frames)) == len(frames),
            "Expected the title followed by Firewatch gameplay captures")
    rows = []
    for line in log.splitlines():
        if "EYE_BODY_FILTER " not in line:
            continue
        match = re.search(r"EYE_BODY_FILTER frame=(\d+) status=(\w+)\s*$", line)
        require(match, "Malformed body filter receipt")
        rows.append((int(match[1]), match[2]))
    require([frame for frame, _ in rows] == frames, "Body filter receipts do not match captured frames")
    for frame, status in rows:
        capture = json.loads((images / f"capture-{frame}.json").read_bytes())
        details = json.loads((images / f"capture-diagnostics-{frame}.json").read_bytes())
        require(capture["frame"] == frame and capture["gameFrame"] == details["gameFrame"]
                and capture["gameCameraRestored"] is True, f"Mismatched or unrestored camera at {frame}")
        expected = ("Main Camera", "camera_mismatch") if frame == prime else ("ActualCamera", "restored_with_accessory")
        require((details["selectedCamera"], status) == expected, f"Unexpected body filter at {frame}: {status}")
    return len(rows) - 1


def check_release_readbacks(log):
    """Check the resumed controller after the final Firewatch movement/menu input."""
    actions = ("MoveX", "MoveY", "LookX", "LookY", "ContextUse", "Confirm", "Pause", "UiX", "UiY")
    channels = [f"ownedRawAxis{i}" for i in range(9)] + ["systemRaw"+name for name in actions]
    previous = 0
    fresh = 0
    active = False
    for line in log.splitlines():
        if "REWIRED_DIAGNOSTIC profile=" in line:
            fields = dict(re.findall(r"(\w+)=(\S*)", line))
            if fields["status"] == "complete":
                break  # Shutdown can report the last cached sample repeatedly.
            require(fields["status"] == "active" and fields["resumeCount"] == "2"
                    and fields["expiryRecovery"] == "False", "Lost resumed controller during release")
            active = True
        elif active and "REWIRED_READBACK samples=" in line:
            active = False
            fields = dict(re.findall(r"(\w+)=(\S*)", line))
            count = int(fields["samples"])
            require(count >= previous and count > 0, "Rewired readback counter regressed")
            if count == previous:
                continue
            # The first log line can describe a sample taken before the checkpoint.
            baseline = previous == 0
            previous = count
            if baseline:
                continue
            require(fields["readbackStatus"] == "sampled" and fields["channelCount"] == "9"
                    and fields["readbackFailedFields"] == fields["readbackNonfiniteFields"] == "0"
                    and fields["ownedMapEnabled"] == fields["ownedControllerEnabled"] == "true"
                    and 0 <= float(fields["sampleAgeSeconds"]) <= 1,
                    f"Unusable Rewired release sample {count}")
            for key in channels:
                require(float(fields.get(key, "nan")) == 0, f"Non-neutral or missing {key} at sample {count}")
            fresh += 1
    require(fresh >= 2, "Expected two fresh neutral Rewired samples before shutdown")
    return fresh


def check_camera_reselection(snapshot, names, loading_repeat, player_repeat):
    """Accept only the recorded same-camera interruptions before player admission."""
    rows = snapshot["events"]
    cameras = [i for i, row in enumerate(rows) if row["kind"] == "camera"]
    expected = ["Main Camera"] + ["LoadingCamera"]*(1+loading_repeat) + ["ActualCamera"]*(1+player_repeat)
    require(len(cameras) == len(names) and names[-len(expected):] == expected, "Unmatched camera observations")
    observed = cameras[-len(expected):]
    title, first = observed[:2]
    loading = observed[1+loading_repeat]
    player = observed[2+loading_repeat]
    final = observed[-1]
    ids = [rows[i]["value"] for i in observed]
    require(rows[first]["value"] == rows[loading]["value"] and rows[player]["value"] == rows[final]["value"]
            and len(set(ids)) == 3 and all(re.fullmatch(r"-?[1-9][0-9]*", str(value)) for value in ids),
            "Unverified camera identity")
    active = [i for i, row in enumerate(rows) if row["kind"] == "input" and row["value"] == "active"]
    require(len(active) >= 2 and title < active[0] < first <= loading < player <= final < active[1],
            "Wrong controller handoff order")
    span = rows[active[0]:active[1]+1]
    require(all(row["generation"] == 1 and row["revision"] == 0 for row in span)
            and [row["value"] for row in span if row["kind"] == "input"] == ["active", "waiting", "active"]
            and any(row["kind"] == "input" and row["value"] == "waiting" for row in rows[active[0]+1:first]),
            "Input remained admitted or generation changed during loading")

    def interruption(before, after, end):
        require([(r["kind"], r["value"]) for r in rows[before+1:after]] == [("session", "runtime_ready")]
                and [(r["kind"], r["value"]) for r in rows[after+1:end]] == [("session", "rendering")]
                and rows[after-1]["submitted_pairs"] == rows[after]["submitted_pairs"]
                < rows[after+1]["submitted_pairs"] <= rows[end]["submitted_pairs"],
                "Missing camera interruption or resumed stereo")

    if loading_repeat:
        interruption(first, loading, player)
        require(rows[first]["submitted_pairs"] < rows[loading]["submitted_pairs"], "No loading progress")
    if player_repeat:
        interruption(player, final, active[1])
        require(rows[player]["submitted_pairs"] == rows[final]["submitted_pairs"]
                and rows[final+1]["submitted_pairs"] < rows[active[1]]["submitted_pairs"],
                "Unverified player camera restart")
    require(rows[final]["submitted_pairs"] < rows[active[1]]["submitted_pairs"]
            and rows[active[1]]["ticks"] - rows[final]["ticks"] >= 2*snapshot["ticks_per_second"],
            "Missing player settling")


def check_handoff(log, *, observed=False, pause=False, menu=False, tracking_loss=False, timeline=None):
    expected = ("firewatch-2017-rewired-dual-sticks-observed-trigger-axis1-confirm-pause-menu-v1" if menu
                else "firewatch-2017-rewired-dual-sticks-observed-trigger-axis1-confirm-pause-v1" if pause
                else "firewatch-2017-rewired-dual-sticks-observed-trigger-axis1-confirm-v1" if observed
                else "firewatch-2017-rewired-dual-sticks-declared-trigger-confirm-v1")
    events = []
    pending = None
    for line in log.splitlines():
        if "CAMERA selected=" in line:
            events.append(line.split("CAMERA selected=")[1].split(" depth=")[0])
        if "REWIRED_DIAGNOSTIC profile=" not in line:
            continue
        fields = dict(re.findall(r"(\w+)=(\S*)", line))
        state = fields["status"]
        require(fields["profile"] == expected
                and fields["channelCount"] == ("9" if menu else "7" if pause else "6") and fields["failureStage"] == "none"
                and fields["requiredNeutralReads"] == "3",
                f"Unexpected controller diagnostic {line}")
        count = int(fields["resumeCount"])
        if state == "waiting_neutral":
            # The periodic report can fall between the first and third reads.
            prior = next((e for e in reversed(events) if isinstance(e, tuple)), None)
            require((prior is None and count == 0 or prior is not None and prior[0] == "complete"
                     and count == prior[1] + 1) and fields["reason"] == "neutral_pair_admission_pending"
                    and fields["neutralReads"] in ("1", "2") and fields["cleanup"] == "not_created"
                    and fields["expiryRecovery"] == "False"
                    and fields["addAttempts"] == fields["removeAttempts"] == fields["publicUpdateFeedsReturned"] == "0",
                    f"Invalid pending controller admission {line}")
            pending = count
            continue
        require(state in ("active", "complete") and fields["addAttempts"] == "1"
                and fields["neutralReads"] == "3"
                and (pending is None or (state == "active" and pending == count)),
                f"Unexpected controller diagnostic {line}")
        pending = None
        active = state == "active"
        require(fields["cleanup"] == ("owned_active" if active else "owned_resources_removed")
                and fields["removeAttempts"] == ("0" if active else "1"), "Controller ownership failure")
        event = (state, count, fields["reason"])
        if not events or events[-1] != event:
            events.append(event)
    start = ("active", 0, "")
    if timeline is not None and start in events:
        index = events.index(start) + 2
        loading_repeat = events[index:index+2] == ["LoadingCamera", "LoadingCamera"]
        player = index + 1 + loading_repeat
        player_repeat = events[player:player+2] == ["ActualCamera", "ActualCamera"]
        if loading_repeat or player_repeat:
            check_camera_reselection(timeline, [event for event in events if isinstance(event, str)],
                                     loading_repeat, player_repeat)
            if player_repeat:
                del events[player+1]
            if loading_repeat:
                del events[index+1]
    require(pending is None and start in events and not any(isinstance(e, tuple) for e in events[:events.index(start)])
            and events[events.index(start)-1:] == [
        "Main Camera", start, ("complete", 0, "menu_confirm"), "LoadingCamera", "ActualCamera",
        ("active", 1, ""), ("complete", 1, "tracking_lost" if tracking_loss else "session_disabled"),
        ("active", 2, ""), ("complete", 2, "session_disabled")
    ], f"Unexpected handoff {events}")


def movement(resumed, turn, walk):
    def forward(data):
        x, y, z, w = data["baseRotation"]
        return np.array([2*(x*z+w*y), 2*(y*z-w*x), 1-2*(x*x+y*y)])

    def delta(a, b):
        return np.subtract(b["basePosition"], a["basePosition"])

    before, after = forward(resumed), forward(turn)
    yaw = np.degrees(np.arctan2(np.cross(before, after)[1], np.dot(before, after)))
    distance = np.dot(delta(turn, walk), after)
    require(3 < yaw < 30 and np.linalg.norm(delta(resumed, turn)) < .1, "Expected a right turn")
    require(.4 < distance < 2 and np.linalg.norm(forward(walk) - after) < .02,
            "Expected forward movement with stable heading")
    return dict(turn_degrees=float(yaw), forward_units=float(distance))


def check_recenter_log(log):
    shortcuts = [line.split("CAMERA_SHORTCUT ", 1)[1].strip()
                 for line in log.splitlines() if "CAMERA_SHORTCUT " in line]
    require(shortcuts == ["count=1 recenter=position_and_yaw", "count=2 recenter=position_and_yaw"],
            "Expected exactly two position and yaw recenters")


def check_menu_row(bright, label):
    # Interior bands omit the shared edge between adjacent selection boxes.
    resume = int(bright[195:240].sum())
    save = int(bright[242:282].sum())
    if label == "menuDown":
        require(resume < 40 and save > 150, "Expected Save Game after one downward tap")
    else:
        require(resume > 150 and save < 40, f"Expected Resume at {label}")


def check_windowed_pause(bright):
    # At 720p the lower menu text rasterizes differently. Keep the unchanged
    # heading and Resume selection independent of the lower text count.
    check_menu_row(bright, "pause")
    require(2100 < bright[:390].sum() < 2450 and 3000 < bright[390:].sum() < 4200,
            "Unexpected 720p pause menu regions")


def check_pause(folder, pid, walk, log, *, menu_start=None, windowed_probe=False):
    """Check left A, Rewired readback and the fixed elevator scene in both eyes."""
    images = folder / "UnityVR-evidence"
    readings = re.findall(r"REWIRED_READBACK .*?readbackFailedFields=0 .*?ownedRawAxis6=([01]) systemRawPause=([01]) ", log)
    menu = menu_start is not None
    if windowed_probe:
        require(not menu, "Windowed probe only supports pause and resume")
        with Image.open(folder/"desktop-pause.png") as desktop:
            require(desktop.size == (1280, 720), "Expected 720p pause window")
    expected = [("0", "0")] + [("1", "1"), ("0", "0")] * (1 if menu else 2)
    require([state for state, _ in groupby(readings)] == expected, "Unexpected Pause holds or release")
    frames = [walk["frame"]]
    previous = None
    labels = ("pause", "menuDown", "menuUp", "confirmResume") if menu else ("pause", "unpause")
    held_samples = {}
    for label in labels:
        frame = int((folder / f"{label}.frame").read_text())
        capture = json.loads((images / f"capture-{frame}.json").read_bytes())
        require(frame > frames[-1] and frame == capture["frame"] and capture["generation"] == walk["generation"],
                "Pause sequence changed generation or frame order")
        frames.append(frame)
        if menu and label != "pause":
            stamp = datetime.fromisoformat((folder / f"{label}-origin.txt").read_text().strip().replace("Z", "+00:00"))
            require(stamp > previous, "Unordered menu input")
            previous = stamp
            held_samples[label] = check_pulse(folder, label, pid, int(menu_start))
            continue
        command = (folder / f"{label}-input.txt").read_text().split()
        require(command[1:] == ["1500"] + ["0"] * 8 + ["1"], f"Unexpected {label} input")
        for phase, mask in (("held", 128), ("neutral", 0)):
            probe = json.loads((folder / f"{label}-{phase}.json").read_text(encoding="utf-8-sig"))
            hands = simulated_hands(probe, pid)
            stamp = datetime.fromisoformat(probe["timestamp"].replace("Z", "+00:00"))
            require(previous is None or previous < stamp, "Unordered pause probes")
            previous = stamp
            require(int(hands["LeftHand"]["pressed"]) == mask and int(hands["RightHand"]["pressed"]) == 0
                    and all(axis == [0, 0] for hand in hands.values() for axis in hand["axes"]),
                    f"Unexpected hands at {label}-{phase}")
    counts = []
    for eye in (0, 1):
        pixels = []
        for label, frame in zip(("walk", *labels), frames):
            with Image.open(images / f"eye-{eye}-{frame}.png") as image:
                require(image.size == (1565, 1565), "Unexpected Firewatch pause resolution")
                rgb = np.asarray(image.convert("RGB"))[425:1075, 500:1070]
            bright = (rgb[:, :, 0] > 225) & (rgb[:, :, 1] > 125) & (rgb[:, :, 2] < 50)
            pixels.append(int(bright.sum()))
            if menu and label in labels[:-1]:
                check_menu_row(bright, label)
            if windowed_probe and label == "pause":
                check_windowed_pause(bright)
        require(max(pixels[0], pixels[-1]) < 100 and
                (windowed_probe or all(3500 < count < 5800 for count in pixels[1:-1])),
                f"Expected menu highlights only during pause in eye {eye}")
        counts.append(pixels)
    return dict(frames=frames[1:], highlight_pixels=counts, held_samples=held_samples)


def check_restart_inputs(folder, *, require_states=False):
    states = [yaml.safe_load((folder / f"{name}.txt").read_bytes()).get("gameplay_input_state")
              for name in ("disabled", "enabled", "resumed")]
    if require_states or any(state is not None for state in states):
        require(states[0] == "disabled" and states[1] in ("waiting", "active") and states[2] == "active",
                f"Unexpected input states across restart {states}")
    pulses = [line.split() for line in (folder / "pulses.txt").read_text().splitlines()]
    require([p[1] for p in pulses] == ["prime", "confirm", "turn", "walk"], "Wrong input sequence")
    np.testing.assert_allclose([[float(v) for v in p[3:]] for p in pulses], [
        [690, 0, 0, .7, 0, 0, 0, 0, 0], [520, 0, 0, 0, 0, 0, 1, 0, 0],
        [450, 0, 0, .65, 0, 0, 0, 0, 0], [950, 0, .8, 0, 0, 0, 0, 0, 0]])


def check_continue(folder, payload, canted=False, require_recenter=False):
    row = verify_session(folder, payload)
    require(row["executable"].lower() == "firewatch.exe" and row["resumed_camera"] == "2:40,0,-80",
            "Expected the Firewatch slot 2 experiment")
    log = (folder / "test.log").read_text(encoding="utf-8-sig")
    menu = row["game_preset"] == "firewatch-observed-menu-v1"
    check_handoff(log, menu=menu, observed=row["game_preset"] == "firewatch-observed-v1",
                  pause=row["game_preset"] == "firewatch-observed-pause-v1")
    check_restart_inputs(folder)
    samples = []
    for label in ("prime", "confirm", "resumed", "turn", "walk"):
        frame = int((folder / f"{label}.frame").read_text())
        data = json.loads((folder / "UnityVR-evidence" / f"capture-{frame}.json").read_bytes())
        require(data["frame"] == frame and (not samples or samples[-1]["frame"] < frame)
                and data["cameraOffsetMm"] == [40, 0, -80], f"Invalid checkpoint {label}")
        np.testing.assert_allclose(data["headPosition"], [0, 1.7, 0], atol=1e-6)
        np.testing.assert_allclose(data["headRotation"], [0, 0, 0, 1], atol=1e-6)
        samples.append(data)
    _, confirm, resumed, turn, walk = samples
    require(confirm["generation"] < resumed["generation"] == turn["generation"] == walk["generation"],
            "Expected a VR restart before movement")
    np.testing.assert_allclose(confirm["basePosition"], resumed["basePosition"], atol=.05)
    result = movement(resumed, turn, walk)
    if menu:
        result["bodyFilterRestorations"] = check_body_filter(folder, log)
    if menu or row["game_preset"] == "firewatch-observed-pause-v1":
        result["pause"] = check_pause(folder, row["pid"], walk, log, menu_start=row["start"] if menu else None)
    eyes = audit(folder, canted=canted)
    require(eyes["render_view"] and eyes["render_view"]["passed"], "Failed eye render views")
    recenter = None
    if require_recenter or row["shortcuts_at_resume"] or (folder / "baseline.frame").exists():
        check_recenter_log(log)
        # The all-frame audit above retains strict Transform failures separately.
        recenter = check_recenter_frames(folder, row, canted, render_center=view_center)
        require(confirm["frame"] < recenter["frames"][0] and recenter["frames"][-1] < resumed["frame"],
                "Recenter sequence outside pre-restart gameplay")
        for frame in recenter["frames"]:
            capture = json.loads((folder / "UnityVR-evidence" / f"capture-{frame}.json").read_bytes())
            details = json.loads((folder / "UnityVR-evidence" / f"capture-diagnostics-{frame}.json").read_bytes())
            require(capture["generation"] == confirm["generation"] and details["selectedCamera"] == "ActualCamera",
                    "Lost gameplay camera during recenter")
    limited = {}
    for frame, axes in eyes["failed_frames"].items():
        bounds = eyes["hierarchy_bounds"].get(frame, [])
        outside = {axis for eye in bounds if eye for axis in eye["outside_tolerance"]}
        if outside:
            limited[frame] = sorted(outside.intersection(axes))
    return dict(session=folder.name, pid=row["pid"], **result, pairs=eyes["stereo_pairs"],
                feed_states=states, recenter=recenter, hierarchy_limited_axes=limited,
                render_view=eyes["render_view"], axis_probes=eyes["axis_probes"], missed_coordinates=eyes["missed_coordinates"],
                strict_transform_failures=len(eyes["failed_frames"]),
                unhandled_exception=bool(re.search(r"Unhandled Exception:", log, re.IGNORECASE)))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", type=Path)
    parser.add_argument("session", type=Path)
    parser.add_argument("--canted", action="store_true", help="Require the five-degree outward simulator")
    parser.add_argument("--require-recenter", action="store_true", help="Require the five pre-restart recenter checkpoints")
    args = parser.parse_args()
    print(json.dumps(check_continue(args.session, payload_hashes(args.archive), canted=args.canted, require_recenter=args.require_recenter), indent=2))
