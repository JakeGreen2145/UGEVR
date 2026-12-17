"""Check the fixed Outer Wilds simulator menu sequence in simulated-openvr-regression.md."""
import argparse
from datetime import datetime
import json
from pathlib import Path
import re
import subprocess
import sys
import tempfile

import numpy as np
from PIL import Image

if __package__:
    from .measure_simulated_eyes import audit
    from .verify_live_tracking import PRESETS, SEQUENCE, check_gamepad_ownership, check_pair, check_recovery_frames, check_repeat
    from .verify_simulated_launches import payload_hashes, require, verify_session, verify
else:
    from measure_simulated_eyes import audit
    from verify_live_tracking import PRESETS, SEQUENCE, check_gamepad_ownership, check_pair, check_recovery_frames, check_repeat
    from verify_simulated_launches import payload_hashes, require, verify_session, verify


def menu_regions(image):
    # Fixed left-eye pixel regions for slot 1, 0.75 render scale and 1.75 m UI.
    data = np.asarray(image.convert("RGB"))
    bright = np.all(data > [120, 110, 95], axis=2)
    return int(bright[232:275, 106:292].sum()), int(bright[497:516, 145:290].sum())


def simulated_hands(snapshot, pid):
    require(snapshot["status"] == "observed" and snapshot["inputAvailable"]
            and snapshot["focusProcessBefore"] == snapshot["focusProcessAfter"] == pid
            and snapshot["expectedScenePid"] == pid, "Unfocused snapshot")
    hands = {hand["role"]: hand for hand in snapshot["controllers"]}
    require(len(snapshot["controllers"]) == len(hands) == 2, "Expected a controller pair")
    for side in ("left", "right"):
        hand = hands[side.title() + "Hand"]
        require(hand["serial"]["value"] == "unityvr-diagnostic-" + side and hand["connected"]
                and hand["stateAvailable"] and hand["poseValid"] and hand["axis1Type"]["value"] == 3,
                "Unexpected controller identity or trigger")
    return hands


def receiver_samples(path, pid, start):
    records = [json.loads(line) for line in path.read_text(encoding="utf-8-sig").splitlines()]
    begin, end = records[0], records[-1]
    require(begin["type"] == "begin" and begin["expectedScenePid"] == pid
            and begin["expectedProcessStartUtcTicks"] == start and end["type"] == "end"
            and end["shutdownConfirmed"] and end["samples"] == len(records)-2, "Incomplete receiver window")
    for i, row in enumerate(records[1:-1]):
        require(row["type"] == "sample" and row["sequence"] == i and row["status"] == "observed"
                and row["processStartBefore"] == row["processStartAfter"] == start
                and row["inputAvailableBefore"] and row["inputAvailableAfter"], "Receiver identity or input lost")
        yield row


def check_receiver(folder, session):
    """Correlate a continuous OpenVR receiver with the two independent snapshots."""
    def read(name):
        return json.loads((folder / name).read_bytes())

    def time(record):
        return datetime.fromisoformat(record["timestamp"].replace("Z", "+00:00")).timestamp()

    pid, start = session["pid"], int(session["start"])

    def state(snapshot):
        hands = simulated_hands(snapshot, pid)
        left = hands["LeftHand"]
        return left["axes"][1][0], int(left["pressed"]), int(hands["RightHand"]["pressed"])

    samples = [(time(row), state(row["snapshot"]))
               for row in receiver_samples(folder / "back-window.jsonl", pid, start)]
    result = {}
    for label, modifier in (("modified", 2), ("cancel", 0)):
        pulse = read(label + "-pulse.json")
        command = pulse["command"]
        if isinstance(command, dict):  # Windows PowerShell Get-Content metadata in the first run.
            command = command["value"]
        require(command.split()[1:] == ["1650", "0", "0", "0", "0", "0", "0", str(modifier//2), "1"],
                "Unexpected pulse command")
        origin = time(pulse)
        snapshot = read(label + "-snapshot.json")
        require(.15 < time(snapshot)-origin < 1.5, "Snapshot outside pulse")
        held = (1, 1 << 33, modifier)
        for lo, hi, target, minimum in ((-.5, -.1, (0, 0, 0), 2), (.15, 1.5, held, 10),
                                        (1.8, 2.2, (0, 0, 0), 2)):
            segment = [value for t, value in samples if lo < t-origin < hi]
            require(len(segment) >= minimum and all(v == target for v in segment),
                    f"Unexpected {label} input between {lo} and {hi} seconds")
        result[label] = dict(held_samples=sum(v == held for t, v in samples if 0 <= t-origin < 1.75),
                             snapshot=state(snapshot), snapshot_matches_hold=state(snapshot) == held)
    return result


def check_menu_frame(folder, label, scale, slot="1"):
    images = folder / "UnityVR-evidence"
    frame = int((folder / f"{label}.frame").read_text(encoding="ascii"))
    error = check_pair(images, frame, scale, True, slot, PRESETS[slot])
    with Image.open(images / f"eye-0-{frame}.png") as image:
        tab, option = menu_regions(image)
    if label.startswith(("confirm", "modified")):
        require(tab > 3000 and option < 100, f"Expected Gameplay tab at {label}")
    elif not label.startswith("gesture-"):
        require(tab < 100 and option > 250, f"Expected Options highlighted at {label}")
    return dict(label=label, frame=frame, error=error, tab=tab, option=option)


def check_menu_admissions(log, expect_retries=()):
    retries = check_gamepad_ownership(log, {i: f"resumeCount={i}" for i in range(4)})
    require(retries == sorted(expect_retries), f"Unexpected gamepad retries {retries}")
    profile = "outer-1.4.1-dual-hand-a-west-triggers-south-east-sticks-v1"
    for i, queues in enumerate((0, 0, 0, 10)):
        attempts = 2 if i in retries else 1
        pattern = (rf"INPUT_DIAGNOSTIC profile={re.escape(profile)} .* status=complete resumed={i > 0} "
                   rf"resumeCount={i} reason=session_disabled .* neutralReads=3 requiredNeutralReads=3 "
                   rf"addAttempts={attempts} queues={queues} .* "
                   rf"neutralObserved=True removeAttempts={attempts} cleanup=owned_device_and_layout_removed")
        require(re.search(pattern, log), f"Missing gamepad queue or cleanup evidence for admission {i}")
    return retries


def check_menu(folder, session, expect_retries=()):
    require(session["executable"].lower() == "outerwilds.exe" and float(session["scale"]) == .75,
            "Expected the Outer Wilds menu fixture")
    scale = float(session["tracking"]["Tracking_UnitsPerMeter"])
    frames = []
    sequence = [(f"gesture-{i}", slot) for i, slot in enumerate(SEQUENCE)]
    sequence.extend((label, "1") for label in ("down", "confirm", "modified", "cancel", "released",
                                              "confirm2", "modified2", "cancel2"))
    for label, slot in sequence:
        sample = check_menu_frame(folder, label, scale, slot)
        require(not frames or sample["frame"] > frames[-1]["frame"], f"Out of order frame for {label}")
        frames.append(sample)
    log = (folder / "test.log").read_text(encoding="utf-8-sig")
    retries = check_menu_admissions(log, expect_retries)
    report = dict(frames=frames, recovered_adds=retries)
    if (folder / "back-window.jsonl").exists():
        report["receiver"] = check_receiver(folder, session)
    return report


def verify_menu(archive, folder, expect_retries=()):
    session = verify_session(folder, payload_hashes(archive))
    return dict(session=session, **check_menu(folder, session, expect_retries))


def measure_resume_sweep(folder, row, slot, prior):
    """Keep a completed sweep's transform failures available for the combined report."""
    sweep = folder.with_name(folder.name + "-sweep")
    with tempfile.TemporaryDirectory() as tmp:
        output = Path(tmp) / "sweep.json"
        result = subprocess.run([sys.executable, str(Path(__file__).with_name("verify_captures.py")),
                        str(sweep.resolve()), "--session-dir", str(folder), "--output", str(output),
                        "--tracking-profile", row["tracking"]["Tracking_UnitsPerMeter"], "true",
                        "--render-scale", str(row["scale"]), "--camera-offset-mm", *map(str, PRESETS[slot]),
                        "--require-application-focus", "--check-stereo-submission", "--check-depth-slice",
                        "--check-early-pose", "--check-render-view"], stdout=subprocess.PIPE)
        if not output.exists():
            result.check_returncode()
        report = json.loads(output.read_bytes())
    require(report["passed"] == (not report["transform_failures"])
            and result.returncode == (0 if report["passed"] else 1), "Inconsistent tracking report")
    require(report["render_views_passed"] and report["process_id"] == row["pid"]
            and report["run_id"] == row["run"], "Tracking sweep does not match controller launch")
    frames = [result["frame"] for result in report["results"]]
    require(len(frames) == 7 and prior[-1] < frames[0] and frames == sorted(set(frames)),
            "Expected seven new pose captures after the final input sample")
    return frames, report


def check_post_resume_sweep(folder, row):
    """Tie the final slot-1 motion sequence to the same process and submitted images."""
    prior = ([sample["frame"] for sample in row["menu"]["frames"]]
             if "menu" in row else row["recovery"]["frames"])
    frames, report = measure_resume_sweep(folder, row, "1", prior)
    require(report["passed"], "Tracking sweep failed strict transform checks")
    all_pairs = audit(folder)
    require(all_pairs["passed"] and all_pairs["render_view"] and
            all_pairs["stereo_pairs"] == len(prior) + len(frames), "Unexpected or failed capture in session")
    log = (folder / "test.log").read_text(encoding="utf-8-sig")
    require(not re.search(r"CAPTURE_WRITE_(?:FAILED|PENDING)|reason=source_expired|source_refresh_expired", log),
            "Capture writer or input expiry failure")
    return dict(frames=frames, measurements=all_pairs)


def verify_locked_matrix(archive, folders, tracking_sweeps=False):
    report = verify(archive, folders)
    require({s["executable"].lower() for s in report["sessions"]} == {"firewatch.exe", "outerwilds.exe"},
            "Expected Firewatch and Outer Wilds")
    for folder, row in zip(folders, report["sessions"]):
        if row["executable"].lower() == "firewatch.exe":
            row["recovery"] = check_repeat(folder, row, locked=True)
        else:
            row["recovery"] = check_recovery_frames(folder, row, locked=True)
            row["menu"] = check_menu(folder, row)
            receiver = row["menu"].get("receiver", {})
            require(set(receiver) == {"modified", "cancel"} and
                    all(sample["snapshot_matches_hold"] for sample in receiver.values()),
                    "One-shot probe disagreed with held input or missing receiver data")
        if tracking_sweeps:
            row["sweep"] = check_post_resume_sweep(folder, row)
    report["scope"] = "simulated_menu_input_capture_contention_and_stereo_submission"
    report["tracking_sweeps_checked"] = tracking_sweeps
    report["physical_gameplay_validated"] = False
    return report


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", type=Path)
    parser.add_argument("--locked-matrix", action="store_true")
    parser.add_argument("--tracking-sweeps", action="store_true",
                        help="Require a sibling <session>-sweep after each locked session's inputs")
    parser.add_argument("sessions", type=Path, nargs="+")
    parser.add_argument("--expect-retry", type=int, choices=range(4), action="append", default=[],
                        help="Require a recovered device creation at this admission (single session only)")
    args = parser.parse_args()
    if args.expect_retry and args.locked_matrix:
        parser.error("--expect-retry requires a single session")
    if args.locked_matrix:
        report = verify_locked_matrix(args.archive, args.sessions, args.tracking_sweeps)
    elif args.tracking_sweeps:
        parser.error("--tracking-sweeps requires --locked-matrix")
    elif len(args.sessions) == 1:
        report = verify_menu(args.archive, args.sessions[0], args.expect_retry)
    else:
        parser.error("Pass a single session or use --locked-matrix")
    print(json.dumps(report, indent=2))
