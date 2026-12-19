"""Bounded controller session for the disposable Unity stack player."""
import argparse
import json
from pathlib import Path
import re
import subprocess
import sys
import time

import numpy as np
from PIL import Image
import yaml

from .measure_simulated_eyes import audit
from .run_smoke import ROOT, PROBE, check_deployed_files, package_identity, verify_restored_payload
from .smoke_scenarios import capture, require
from .stack_inventory_producer import check_admission


def verify_temporal(log, frames, cameras):
    rows = re.findall(r"^STACK_TAA (\d+) (\d+) (-?\d+) (-?\d+) (-?\d+) (-?\d+)", log, re.M)
    require(len(rows) == len(frames) == len(cameras), "Missing TAA receipts")
    groups = []
    expected_motion = set()
    expected_resets = []
    streak = longest = 0
    previous_frame = 0
    for row in rows:
        frame, pair, *textures = map(int, row)
        require(frame > previous_frame and frame in cameras and frame in frames and
                frames[frame][1:] == ("BEBE", "True"), "Unexpected TAA frame")
        if pair == 1 or frame != previous_frame + 1:
            expected_resets.append(frame)
            streak = 0
        streak += 1
        longest = max(longest, streak)
        previous_frame = frame
        ids = cameras[frame]
        require(len(set(ids)) == 2 and 0 not in ids and len(set(textures)) == 4 and 0 not in textures,
                "Missing or shared TAA cameras or textures")
        if not groups or ids != groups[-1][0]:
            if groups:
                require(set(ids).isdisjoint(groups[0][0]) and set(textures).isdisjoint(groups[0][1]),
                        "Stale TAA resources after restart")
            groups.append([ids, textures, 0])
        group = groups[-1]
        require(pair == group[2]+1, "TAA pair skipped or repeated")
        if pair > 1:
            a, b, c, d = group[1]
            require(textures == [b, a, d, c], "TAA read/write rotation changed")
        if pair % 32 == 8:
            expected_motion.update(((frame, 0), (frame, 1)))
        group[1:] = [textures, pair]
    resets = list(map(int, re.findall(r"^STACK_TAA_RESET (\d+)", log, re.M)))
    require(expected_resets == resets, "HDRP history reset cadence mismatch")
    counts = [group[2] for group in groups]
    require(len(counts) == 2 and min(counts) >= 8, "Expected a full TAA cycle on both sides of restart")
    motion = re.findall(r"^STACK_MOTION (\d+) ([01]) (\S+)", log, re.M)
    require(len(motion) == len(expected_motion) and
            {(int(frame), int(eye)) for frame, eye, _ in motion} == expected_motion,
            "Missing or duplicate motion samples")
    errors = [float(error) for _, _, error in motion]
    require(all(0 <= error < .0001 for error in errors), "Invalid motion vector")
    return dict(temporalPairsByGeneration=counts, longestHistoryPairs=longest, gapResets=len(resets)-len(counts),
                continuousPairs=sum(counts)-len(resets), motionEyes=len(errors), maxMotionErrorUv=max(errors))


def check_temporal_marker(channel, points, half_size):
    # Canted views tilt the vertical bounds with depth. Interpolate the
    # projected top and bottom edges across the two projected x coordinates.
    height, width = channel.shape
    left, right = [width*.5*(1+p[0]/-p[2]) for p in points]
    require(0 < left < right < width, "TAA marker outside the eye")
    x = np.arange(width)+.5
    y = np.arange(height)[:, None]+.5
    top, bottom = [np.interp(x, [left, right],
                  [height*.5*(1-(p[1]+side*half_size)/-p[2]) for p in points]) for side in (1, -1)]
    distance = np.maximum(np.maximum(left-x, x-right), np.maximum(top-y, y-bottom))
    require((distance < -2).any() and (channel[distance < -2] > 128).all(), "TAA marker core missing")
    require(not (channel[distance > 2] > 128).any(), "TAA marker leaked outside projected edges")


def submission_rate(path):
    timeline = yaml.safe_load(path.read_bytes())
    require(timeline["clock"] == "stopwatch" and timeline["ticks_per_second"] > 0
            and timeline["dropped"] == timeline["write_failures"] == 0, "Invalid cadence timeline")
    sessions = [e for e in timeline["events"] if e["kind"] == "session"]
    windows = [(start, stop) for start, stop in zip(sessions, sessions[1:])
               if start["value"] == "rendering"]
    require([a["generation"] for a, _ in windows] == [1, 3], "Missing active rendering windows")
    pairs = ticks = 0
    for a, b in windows:
        require(b["value"] == "runtime_ready" and b["generation"] == a["generation"]+1 and
                b["ticks"] > a["ticks"] and b["submitted_pairs"] > a["submitted_pairs"],
                "Invalid active rendering interval")
        pairs += b["submitted_pairs"]-a["submitted_pairs"]
        ticks += b["ticks"]-a["ticks"]
    seconds = ticks/timeline["ticks_per_second"]
    return dict(submittedDuringWindows=pairs, activeSeconds=round(seconds, 6),
                submittedPairsPerSecond=round(pairs/seconds, 3))


def verify(folder, log, universal=False, overlay=False, hd=False, temporal=False, require_wait=False):
    require(not require_wait or temporal, "Pose wait experiment requires TAA")
    report = audit(folder, canted=True)
    require(report["passed"] and report["render_view"]["passed"] and report["stereo_pairs"] == 3,
            "Expected three verified stereo submissions")
    samples = re.findall(r"^STACK_FRAME (\d+) (\d+) (\S+) (\S+)", log, re.M)
    frames = {int(frame): (int(tick), order, restored) for frame, tick, order, restored in samples}
    require(len(frames) == len(samples) and "STACK_FAILURE" not in log and
            not re.search(r"^\S*Exception:|^Shader error", log, re.M), "Invalid player frame log")
    drains = log.count("VR_DISABLED camera restored; native references drained;")
    require(drains == 2, "Expected native reference drain at disable and stop")
    images = folder/"UnityVR-evidence"
    offsets, positions, errors = set(), set(), []
    hd_samples = re.findall(r"^STACK_HD (\d+) (-?\d+) (-?\d+)", log, re.M)
    cameras = {int(frame): (int(left), int(right)) for frame, left, right in hd_samples}
    require(len(cameras) == len(hd_samples) and bool(cameras) == hd, "Inconsistent HDRP evidence")
    require(temporal == ("STACK_TAA " in log) and (not temporal or hd), "Inconsistent TAA evidence")
    temporal_counts = verify_temporal(log, frames, cameras) if temporal else None
    previous = 0
    waits = []
    for i, generation in enumerate((1, 1, 3)):
        number = int((folder/f"stack{i}.frame").read_text())
        d = json.loads((images/f"capture-{number}.json").read_bytes())
        frame = d["gameFrame"]
        require(d["generation"] == generation and frame > previous, "Stale pair after controller restart")
        previous = frame
        tick, order, restored = frames[frame]
        if temporal:
            require(d.get("earlyPose") is True, "Expected EarlyPose for temporal captures")
            if "poseCompletionWaitMs" in d:
                attempts, hits, elapsed = d["poseWaitAttempts"], d["poseWaitHits"], d["poseWaitTotalMs"]
                require(d["poseCompletionWaitMs"] == 12 and 0 <= hits <= attempts and
                        np.isfinite(elapsed) and elapsed >= 0 and
                        (not waits or all(a >= b for a, b in zip((attempts, hits, elapsed), waits[-1]))),
                        "Invalid pose wait receipt")
                waits.append((attempts, hits, elapsed))
        if hd:
            ids = cameras.get(frame, ())
            require(len(set(ids)) == 2 and 0 not in ids, "Missing or shared HDRP cameras")
            if i == 0:
                original = ids
            elif i == 1:
                require(ids == original, "Unstable HDRP cameras")
            else:
                require(set(original).isdisjoint(ids), "Stale HDRP cameras after restart")
        expected_order = "BEHFBEHF" if overlay else "BEBE" if universal or hd else "SHSH"
        require(order == expected_order and restored == "True", f"Frame {frame} camera or restoration failure")
        offsets.add(frame-tick)
        positions.add(tick % 61)
        for eye in range(2):
            with Image.open(images/f"eye-{eye}-{d['frame']}.png") as image:
                red, green, blue = np.moveaxis(np.asarray(image.convert("RGB")), 2, 0)
            require(not (blue > (128 if temporal else 200)).any(), "Unrelated blue layer reached an eye")
            view = np.asarray(d["eyeViews"][eye])
            for channel, x, z in ((red, -.5+(tick % 61)/240, 2), (green, .125, .5)):
                _, cols = np.where(channel > 200)
                require(len(cols) > 20, "Missing scene or viewmodel pixels")
                # The isolated driver supplies symmetric unit tangents. Project
                # both vertical edges to account for perspective under cant.
                points = [view @ [x+side*z/16, 0, z, 1] for side in (-1, 1)]
                if temporal:
                    check_temporal_marker(channel, points, z/16)
                expected = red.shape[1]*.5*(1+np.mean([p[0]/-p[2] for p in points]))
                errors.append(abs((cols.min()+cols.max()+1)/2-expected))
    require(len(offsets) == 1 and len(positions) > 1 and len(errors) == 12 and max(errors) <= 1,
            f"Unexpected simulation advance or image error {errors}")
    metrics = dict(pairs=3, generations=[1, 1, 3], nativeReferenceDrains=drains,
                movingPositions=len(positions), maxHorizontalErrorPx=float(max(errors)))
    if temporal:
        metrics.update(temporal_counts)
        if waits or require_wait:
            require(len(waits) == 3, "Missing pose wait receipt")
            attempts, hits, elapsed = waits[-1]
            metrics["poseWaitAtLastCapture"] = dict(attempts=attempts, hits=hits,
                totalMs=round(elapsed, 3), meanMs=round(elapsed/attempts, 3) if attempts else None)
        timeline = folder/"injector-timeline.yaml"
        if timeline.exists() or require_wait:
            metrics.update(submission_rate(timeline))
    return metrics


def run(name, package, universal=False, overlay=False, hd=False, *, admission_hash):
    require(re.fullmatch("unity-stack-[0-9a-f]{32}", name), "Invalid stack run")
    base = ROOT/"evidence"/name
    check_admission(base, admission_hash)
    folder = base/"session"
    root = ROOT/"build"/name/"Player"
    exe = root/"Stack.exe"
    player_log = base/"player.log"
    controller = package/"controller/UGEVR.Controller.exe"
    require(not folder.exists() and exe.is_file() and PROBE.is_file(), "Missing fixture or VRProbe")
    identity, payload = package_identity(package)
    cfg = root/"BepInEx/config/dev.codex.unityvrinjector.cfg"
    cfg.parent.mkdir(parents=True, exist_ok=True)
    with cfg.open("x") as stream:
        stream.write("[Rendering]\nCameraViewport = 0,0,0,0.5,1\n")
        if overlay:
            stream.write("CameraStack = Player,Hands\n")
        stream.write("UseHighDefinitionCameraPass = true\nEarlyPose = true\nPoseCompletionWaitMs = 12\nResetHdrpHistoryOnFrameGap = true\n" if hd else
                     "UseUniversalCameraPass = true\n" if universal else
                     "CameraStack = Player,Hands\nUseEyeCullingMatrix = true\n")
        stream.write("RenderScale = 0.5\nRefineEyeView = true\n"
                     "[Tracking]\nRetainGamePitchAndRoll = true\nUnitsPerMeter = 0.875\n"
                     "[Diagnostics]\nCaptureImages = true\n")

    def command(label, args, timeout):
        result = subprocess.run(list(map(str, args)), stdout=subprocess.PIPE, timeout=timeout, check=False)
        (base/label).write_bytes(result.stdout)
        result.check_returncode()
        return yaml.safe_load(result.stdout)

    args = [controller, "launch", "--exe", exe, "--game-root", root, "--session-dir", folder,
            "--distribution-root", package/"payload", "--deployment-script", package/"scripts/Deploy-Session.ps1",
            "--wait-for-render", "true", "--timeout-seconds", "70"]
    if overlay:
        args += ["--game-arg", "-stack-overlay"]
    for arg in ["-stack-injected", "-force-d3d11", "-screen-fullscreen", "0", "-screen-width", "800",
                "-screen-height", "600", "-logFile", player_log]:
        args += ["--game-arg", arg]
    start = time.monotonic()
    try:
        check_admission(base, admission_hash)
        launch = command("launch.yaml", args, 105)
        require(launch["state"] == "active" and Path(launch["executable"]) == exe, "Unexpected launch")
        (folder/"receipt.yaml").write_bytes((base/"launch.yaml").read_bytes())
        check_deployed_files(root, payload)
        for i in range(3):
            if i == 2:
                session = ["--session-dir", folder, "--expected-run-id", launch["run_id"], "--timeout-seconds", "12"]
                disabled = command("disable.yaml", [controller, "disable", *session], 20)
                require(disabled["requested_revision"] == disabled["acknowledged_revision"]
                        and disabled["rendering_active"] == "false", "Disable not acknowledged")
                resumed = command("resume.yaml", [controller, "configure", *session, "--enabled", "true",
                                                  "--wait-for-render", "true"], 20)
                require(resumed["requested_revision"] == resumed["acknowledged_revision"]
                        and int(resumed["acknowledged_revision"]) > int(disabled["acknowledged_revision"])
                        and resumed["process_id"] == launch["process_id"]
                        and int(resumed["submitted_pairs"]) > int(resumed["pairs_at_ack"]),
                        "No new stereo pair after restart")
            time.sleep(.5)
            check_admission(base, admission_hash)
            probe = command(f"session/probe-stack-{i}.json", [PROBE], 8)
            require(probe["valid"] and probe["focusProcess"] == probe["lastRenderer"] == int(launch["process_id"])
                    and probe["serial"] == "unityvr-diagnostic-simulated-hmd-001", "Unexpected headset or renderer")
            capture(folder, f"stack{i}")
        time.sleep(1)
    finally:
        if (folder/"session.yaml").exists():
            stop = command("stop.yaml", [controller, "stop", "--session-dir", folder, "--timeout-seconds", "80"], 100)
            require(stop["state"] == "stopped" and stop["process_alive"] == "false"
                    and stop["cleanup_complete"] == stop["deployment_restored"] == "true", "Player cleanup incomplete")
            verify_restored_payload(folder, {"executable": str(exe)}, payload)
            (base/"restored").touch(exist_ok=False)
    metrics = verify(folder, player_log.read_text(encoding="utf-8", errors="replace"), universal, overlay, hd, temporal=hd, require_wait=hd)
    result = dict(run=name, package=identity, metrics=metrics, restored=True, universal=universal, overlay=overlay, highDefinition=hd, temporal=hd, requireWait=hd,
                  workerMs=round((time.monotonic()-start)*1000))
    (base/"result.json").write_text(json.dumps(result))


if __name__ == "__main__":
    if len(sys.argv) == 3 and sys.argv[1] == "--replay":
        require(re.fullmatch("unity-stack-[0-9a-f]{32}", sys.argv[2]), "Invalid stack run")
        base = ROOT/"evidence"/sys.argv[2]
        log = (base/"player.log").read_text(encoding="utf-8", errors="replace")
        result = json.loads((base/"result.json").read_bytes())
        metrics = verify(base/"session", log, result.get("universal", False), result.get("overlay", False),
                         result.get("highDefinition", False), result.get("temporal", False),
                         require_wait=result.get("requireWait", "poseWaitAtLastCapture" in result.get("metrics", {})))
        print(json.dumps(dict(scope="recorded frames", metrics=metrics)))
    else:
        parser = argparse.ArgumentParser(description=__doc__)
        parser.add_argument("run")
        parser.add_argument("package", type=Path)
        parser.add_argument("--admission-hash", required=True)
        options = parser.add_mutually_exclusive_group()
        options.add_argument("--universal", action="store_true")
        options.add_argument("--universal-overlay", action="store_true")
        options.add_argument("--high-definition", action="store_true")
        cli = parser.parse_args()
        run(cli.run, cli.package, cli.universal or cli.universal_overlay, cli.universal_overlay,
            cli.high_definition, admission_hash=cli.admission_hash)
