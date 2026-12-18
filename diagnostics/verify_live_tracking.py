"""Check the fixed-pose live tracking sequence in simulated-openvr-regression.md."""
import argparse
import json
import re
from pathlib import Path

import numpy as np
from PIL import Image

if __package__:
    from .bitmap_storage import bitmap_root
else:
    from bitmap_storage import bitmap_root
import yaml

if __package__:
    from .verify_simulated_launches import live_tracking_snapshot, require, tracking_snapshot, verify
else:
    from verify_simulated_launches import live_tracking_snapshot, require, tracking_snapshot, verify


def fixture_rotation(index, canted):
    # Unity's +Z is forward. Negative yaw turns the left eye outward.
    angle = np.deg2rad((2 * index - 1) * 5 if canted else 0)
    c, s = np.cos(angle), np.sin(angle)
    return np.array([[c, 0, s], [0, 1, 0], [-s, 0, c]])


def rotation(quaternion):
    x, y, z, w = quaternion
    require(abs(np.dot(quaternion, quaternion) - 1) < 1e-5, "Invalid rotation")
    return np.array([[1-2*(y*y+z*z), 2*(x*y-z*w), 2*(x*z+y*w)],
                     [2*(x*y+z*w), 1-2*(x*x+z*z), 2*(y*z-x*w)],
                     [2*(x*z-y*w), 2*(y*z+x*w), 1-2*(x*x+y*y)]])


def check_pair(folder, frame, scale, tilt, slot, offset, *, head_moved=False, origin_moved=False, canted=False, render_center=None,
               position_failures=None):
    data = json.loads((folder / f"capture-{frame}.json").read_bytes())
    diagnostics = json.loads((folder / f"capture-diagnostics-{frame}.json").read_bytes())
    require(data["frame"] == frame and diagnostics["applicationFocused"] is True
            and data["gameCameraRestored"] is True, f"Unfocused or unrestored frame {frame}")
    require(data["unitsPerMeter"] == scale and data["retainGameTilt"] is tilt
            and data["cameraSlot"] == slot and data["cameraOffsetMm"] == offset,
            f"Unexpected settings at frame {frame}")
    def pose(prefix, moved):
        # The controller recenter case uses OpenVR (0.2, 1.88, -0.12), yaw +30 degrees.
        position = np.array([.2, 1.88, .12] if moved else [0, 1.7, 0])
        angle = np.deg2rad(-30 if moved else 0)
        c, s = np.cos(angle), np.sin(angle)
        matrix = np.array([[c, 0, s], [0, 1, 0], [-s, 0, c]])
        np.testing.assert_allclose(data[prefix + "Position"], position, atol=1e-6)
        np.testing.assert_allclose(rotation(data[prefix + "Rotation"]), matrix, atol=1e-6)
        return position, matrix

    head, head_basis = pose("head", head_moved)
    origin, origin_basis = pose("origin", origin_moved)
    basis = rotation(data["baseRotation"])
    if not tilt:
        yaw = np.arctan2(basis[0, 2], basis[2, 2])
        basis = rotation([0, np.sin(yaw/2), 0, np.cos(yaw/2)])
    center = data["basePosition"] + basis @ (np.array(offset) * scale / 1000)
    center += basis @ origin_basis.T @ (head - origin) * scale
    basis = basis @ origin_basis.T @ head_basis
    errors = []
    for index, side in enumerate(("left", "right")):
        expected = center + basis[:, 0] * (2*index - 1) * .032 * scale
        eye_basis = basis @ fixture_rotation(index, canted)
        actual = (data[f"eye{index}Position"] if render_center is None
                  else render_center(data, index, eye_basis))
        try:
            np.testing.assert_allclose(actual, expected, atol=2e-5, rtol=2e-7)
        except AssertionError:
            if position_failures is None:
                raise
            position_failures.append(dict(frame=frame, side=side, actual=list(actual), expected=list(expected)))
        np.testing.assert_allclose(rotation(data[f"eye{index}Rotation"]), eye_basis, atol=2e-5)
        errors.append(float(np.max(np.abs(expected - actual))))
        with Image.open(folder / f"eye-{index}-{frame}.png") as unity, Image.open(
                bitmap_root(folder) / f"compositor-{side}-{frame}.bmp-submitted.bmp") as submitted:
            require(np.array_equal(np.asarray(unity.convert("RGB")), np.asarray(submitted.convert("RGB"))[::-1]),
                    f"Submission mismatch at {side} frame {frame}")
    return max(errors)


def check_edits(folder, session):
    for count in session["probes"]:
        probe = json.loads((folder / f"probe-{count}.json").read_bytes())
        np.testing.assert_allclose(probe["eyeOffsetX"], [-.032, .032], atol=1e-6)
        np.testing.assert_allclose(np.reshape(probe["transform"], (3, 4)),
                                   [[1, 0, 0, 0], [0, 1, 0, 1.7], [0, 0, 1, 0]], atol=1e-6)
    initial = float(session["tracking"]["Tracking_UnitsPerMeter"])
    require(session["tracking"]["Tracking_RetainGamePitchAndRoll"] == "true"
            and session["live_tracking"] == dict(revision=3, units=.625, retain_tilt=True)
            and session["resumed_camera"] == "1:0,50,0", "Wrong startup or recovery settings")
    frames, errors = [], []
    for label, scale, tilt, slot, ack, revision in (
            ("baseline", initial, True, "2", 0, 0),
            ("combined", 1.5, False, "1", 1, 1),
            ("scale", .625, False, "1", 2, 2),
            ("tilt", .625, True, "1", 3, 3),
            ("resumed", .625, True, "1", 5, 3),
            ("restore", initial, True, "2", 6, 6)):
        frame = int((folder / f"{label}.frame").read_text(encoding="ascii"))
        require(not frames or frames[-1] < frame, "Repeated or out-of-order capture")
        frames.append(frame)
        record = yaml.safe_load((folder / (f"{label}.yaml" if ack else "receipt.yaml")).read_bytes())
        offset = [40, 0, -80] if slot == "2" else [0, 50, 0]
        require(record["run_id"] == session["run"] and int(record["process_id"]) == session["pid"]
                and record["injector_status"] == "fresh" and not record["injector_error"]
                and tracking_snapshot(record) == session["tracking"]
                and record["camera_offset"] == slot + ":" + ",".join(map(str, offset))
                and int(record["acknowledged_revision"]) == ack, f"Unexpected {label} status")
        if ack:
            require(record["operation_result"] == "acknowledged" and live_tracking_snapshot(record)
                    == dict(revision=revision, units=scale, retain_tilt=tilt), f"Wrong {label} edit")
        errors.append(check_pair(folder / "UnityVR-evidence", frame, scale, tilt, slot, offset))
    return dict(frames=frames, max_position_error=max(errors))


def check_recenter_input(log):
    commands = re.findall(r"CAMERA_SHORTCUT count=(\d+) recenter=position_and_yaw", log)
    require(commands == ["1", "2"], "Expected exactly two recenter callbacks")
    before, after = log.split("CAMERA_SHORTCUT count=2 recenter=position_and_yaw", 1)
    if "REWIRED_DIAGNOSTIC profile=" in log:
        for section in (before, after):
            require("REWIRED_DIAGNOSTIC start camera matched after stable submissions" in section
                    and re.search(r"REWIRED_DIAGNOSTIC profile=.* status=active ", section),
                    "Missing stable Rewired admission")
        require("cleanup=owned_resources_removed" in after, "Missing Rewired cleanup")
        return dict(adapter="rewired", neutral_samples=check_neutral_readback(log))
    for section, resumed in ((before, "False"), (after, "True")):
        require(re.search(r"INPUT_DIAGNOSTIC profile=.* status=active resumed=" + resumed + " ", section),
                "Missing gamepad admission")
    return check_gamepad(log, {"initial": "resumed=False", "resume": "resumed=True"})


def check_neutral_readback(log):
    samples = [line for line in log.splitlines() if "REWIRED_READBACK " in line and "readbackStatus=sampled " in line]
    require(samples and all("readbackFailedFields=0 readbackNonfiniteFields=0" in line
                            and all(f"ownedRawAxis{i}=0 " in line for i in range(5)) for line in samples),
            "Missing or non-neutral Rewired readback")
    return len(samples)


def check_gamepad(log, admissions):
    queues = re.findall(r"INPUT_DIAGNOSTIC profile=.* queues=(\d+) ", log)
    require(queues and set(queues) == {"0"}, "Shortcut leaked to gamepad event queue")
    retries = check_gamepad_ownership(log, admissions)
    return dict(adapter="gamepad", queued_events=0, recovered_adds=retries)


def check_gamepad_ownership(log, admissions):
    require("reason=public_device_creation_failed" not in log and not re.search(r"removeFailures=[1-9]", log),
            "Unrecovered gamepad failure")
    retries = []
    for label, marker in admissions.items():
        rows = [line for line in log.splitlines() if "INPUT_DIAGNOSTIC profile=" in line
                and marker + " " in line]
        attempts = 1
        if any("firstAddCleanup=" in line for line in rows):
            attempts = 2
            retries.append(label)
            require(any("status=active " in line and "addAttempts=2 " in line and
                        "firstAddCleanup=owned_device_and_layout_removed;current=not_required;addFailures=1;"
                        "removeFailures=0;layoutRegisters=1;layoutRemoves=1;addFailureStage=add_device;" in line
                        for line in rows), "Unverified gamepad retry")
        require(not any(re.search(r"addFailures=[1-9]", line.split(";firstAddCleanup=")[0]) for line in rows),
                "Unexpected gamepad creation failure")
        require(any(f"neutralObserved=True removeAttempts={attempts} cleanup=owned_device_and_layout_removed" in line
                    for line in rows), "Missing gamepad cleanup")
    return retries


def check_recenter_frames(folder, session, canted=False, render_center=None):
    scale = float(session["tracking"]["Tracking_UnitsPerMeter"])
    require(session["shortcuts_at_resume"] == 2 and session["resumed_camera"] == "2:40,0,-80",
            "Recenter count or saved viewpoint changed on resume")
    frames, errors = [], []
    for label, count, head_moved, origin_moved in (
            ("baseline", 0, False, False), ("short", 0, True, False),
            ("held", 1, True, True), ("returned", 1, False, True), ("reset", 2, False, False)):
        frame = int((folder / f"{label}.frame").read_text(encoding="ascii"))
        require(not frames or frames[-1] < frame, "Repeated or out-of-order recenter capture")
        frames.append(frame)
        record = yaml.safe_load((folder / f"{label}.yaml").read_bytes())
        require(record["run_id"] == session["run"] and int(record["process_id"]) == session["pid"]
                and record["injector_status"] == "fresh" and not record["injector_error"]
                and record["camera_offset"] == "2:40,0,-80"
                and int(record["camera_shortcut_count"]) == count
                and int(record["acknowledged_revision"]) == 0, f"Unexpected {label} status")
        errors.append(check_pair(folder / "UnityVR-evidence", frame, scale, True, "2", [40, 0, -80],
                                 head_moved=head_moved, origin_moved=origin_moved, canted=canted,
                                 render_center=render_center))
    return dict(frames=frames, max_position_error=max(errors))


def check_recenter(folder, session):
    result = check_recenter_frames(folder, session)
    result["controls"] = check_recenter_input((folder / "test.log").read_text(encoding="utf-8-sig"))
    return result


PRESETS = {"1": [0, 50, 0], "2": [40, 0, -80], "3": [-30, 25, 50]}
SEQUENCE = ("1", "3", "2", "1")


def viewpoint(slot):
    return slot + ":" + ",".join(map(str, PRESETS[slot]))


def check_repeat_input(log, rewired):
    prefix = "REWIRED_DIAGNOSTIC" if rewired else "INPUT_DIAGNOSTIC"
    rows = [line for line in log.splitlines() if prefix + " profile=" in line]
    commands = re.findall(r"CAMERA_SHORTCUT count=(\d+) (\S+)", log)
    require(commands == [(str(i + 1), "offset=" + viewpoint(slot)) for i, slot in enumerate(SEQUENCE)],
            "Unexpected camera shortcut sequence")
    for i in range(len(SEQUENCE)):
        samples = [line for line in rows if f"resumeCount={i} " in line]
        require(any("status=active " in line and "neutralReads=3 " in line for line in samples),
                f"Missing neutral admission {i}")
        require(any("status=complete " in line and "reason=session_disabled " in line and
                    (not rewired or "removeAttempts=1 cleanup=owned_resources_removed" in line)
                    for line in samples), f"Missing disable cleanup {i}")
    if rewired:
        return dict(adapter="rewired", admissions=len(SEQUENCE), neutral_samples=check_neutral_readback(log))
    return check_gamepad(log, {i: f"resumeCount={i}" for i in range(len(SEQUENCE))})


def check_feed_states(states):
    # A producer without feed reporting must be consistently legacy.
    if all(state is None for state in states.values()):
        return {}
    for name, state in states.items():
        if name.startswith("disabled-"):
            expected = {"disabled", "releasing"}
        elif name.startswith("enabled-"):
            expected = {"releasing", "waiting", "active"}
        else:
            expected = {"active"}
        require(state in expected, f"Unexpected input state at {name}: {state}")
    return states


def check_status_observations(folder, session):
    """Audit optional consecutive CLI snapshots during the four shortcut gestures."""
    shots = folder / "status-observations"
    if not shots.exists():
        return 0
    count = len(list(shots.glob("*.yaml")))
    require(count >= 2, "Expected a series of camera status samples")
    previous = (0, 0, 0)
    for index in range(count):
        path = shots / f"{index}.yaml"
        require(path.is_file(), f"Missing camera observation {index}")
        record = yaml.safe_load(path.read_bytes())
        require(record["run_id"] == session["run"] and int(record["process_id"]) == session["pid"]
                and record["process_start_utc_ticks"] == session["start"]
                and record["injector_status"] == "fresh" and not record["injector_error"],
                f"Unusable status sample {index}")
        values = tuple(int(record[key]) for key in
                       ("submitted_pairs", "camera_shortcut_count", "acknowledged_revision"))
        require(all(a <= b for a, b in zip(previous, values)) and values[1] <= len(SEQUENCE),
                f"Unexpected counters at sample {index}")
        slot = SEQUENCE[values[1]-1] if values[1] else session["camera"]["start"]
        require(record["camera_offset"] == viewpoint(slot), f"Camera disagrees with shortcut at sample {index}")
        previous = values
    return count


def check_recovery_frames(folder, session, locked=False):
    states = {}

    def read(name, revision, count):
        record = yaml.safe_load((folder / name).read_bytes())
        states[name] = record.get("gameplay_input_state")
        require(record["run_id"] == session["run"] and int(record["process_id"]) == session["pid"]
                and record["process_start_utc_ticks"] == session["start"]
                and record["injector_status"] == "fresh" and not record["injector_error"]
                and not record["last_error"] and record["camera_offset"] == viewpoint(SEQUENCE[count-1])
                and int(record["camera_shortcut_count"]) == count
                and int(record["acknowledged_revision"]) == revision, f"Unexpected {name} status")
        return record

    scale = float(session["tracking"]["Tracking_UnitsPerMeter"])
    frames, errors, advances = [], [], []
    for i, slot in enumerate(SEQUENCE):
        if i:
            off = read(f"disabled-{i}.txt", 2*i-1, i)
            on = read(f"enabled-{i}.txt", 2*i, i)
            resumed = read(f"resumed-{i}.txt", 2*i, i)
            require(off["operation_result"] == on["operation_result"] == "acknowledged"
                    and off["rendering_active"] == "false" and resumed["rendering_active"] == "true"
                    and pairs <= int(off["submitted_pairs"]) <= int(on["submitted_pairs"])
                    <= int(resumed["submitted_pairs"]) and int(off["submitted_pairs"]) < int(resumed["submitted_pairs"]),
                    f"Failed recovery {i}")
        status = read(f"gesture-{i}.yaml", 2*i, i+1)
        pairs = int(status["submitted_pairs"])
        require(status["rendering_active"] == "true" and (not i or pairs >= int(resumed["submitted_pairs"])),
                f"Inactive gesture {i}")
        if locked:
            held = read(f"locked-{i}.yaml", 2*i, i+1)
            advances.append(int(held["submitted_pairs"]) - pairs)
            require(held["rendering_active"] == "true" and advances[-1] > 0,
                    f"Stalled during marker lock {i}")
            pairs = int(held["submitted_pairs"])
        frame = int((folder / f"gesture-{i}.frame").read_text(encoding="ascii"))
        require(not frames or frames[-1] < frame, "Repeated or out-of-order gesture capture")
        frames.append(frame)
        errors.append(check_pair(folder / "UnityVR-evidence", frame, scale, True, slot, PRESETS[slot]))
    result = dict(frames=frames, max_position_error=max(errors), feed_states=check_feed_states(states),
                  observed_status_count=check_status_observations(folder, session))
    if locked:
        log = (folder / "test.log").read_text(encoding="utf-8-sig")
        # Ordinary menu captures after stick navigation can also race the writer.
        # Count those separately from the four intentionally locked markers.
        sections = re.split(r"INPUT_DIAGNOSTIC profile=[^\n]+ queues=[1-9]", log, maxsplit=1)
        gestures = sections[0].split("CAMERA_SHORTCUT count=")
        warning = "CAPTURE_REQUEST_DEFERRED IOException"
        require(len(gestures) == len(SEQUENCE)+1 and warning not in gestures[0]
                and all(part.startswith(f"{i} offset={viewpoint(slot)}") and part.count(warning) == 1
                        for i, (slot, part) in enumerate(zip(SEQUENCE, gestures[1:]), 1))
                and "reason=vr_failure" not in log, "Missing or repeated deferrals or VR failure")
        result["pairs_during_locks"] = advances
        result["menu_deferrals"] = sections[1].count(warning) if len(sections) > 1 else 0
    return result


def check_repeat(folder, session, locked=False):
    result = check_recovery_frames(folder, session, locked)
    result["controls"] = check_repeat_input((folder / "test.log").read_text(encoding="utf-8-sig"),
                                            session["executable"].lower() == "firewatch.exe")
    return result


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    modes = parser.add_mutually_exclusive_group()
    modes.add_argument("--recenter", action="store_true", help="Check controller recenter captures instead of desktop edits")
    modes.add_argument("--repeat", action="store_true", help="Check three input replacement cycles per launch")
    parser.add_argument("archive", type=Path)
    parser.add_argument("sessions", nargs="+", type=Path)
    args = parser.parse_args()
    report = verify(args.archive, args.sessions)
    for path, row in zip(args.sessions, report["sessions"]):
        if args.repeat:
            row["repeat"] = check_repeat(path, row)
        elif args.recenter:
            row["recenter"] = check_recenter(path, row)
        else:
            row["edits"] = check_edits(path, row)
    report["scope"] = ("simulator_lifecycle_payload_repeat_and_submitted_pixels" if args.repeat
                       else "simulator_lifecycle_payload_recenter_and_submitted_pixels" if args.recenter
                       else "simulator_lifecycle_payload_live_tracking_and_submitted_pixels")
    print(json.dumps(report, indent=2))
