"""Bounded controller session for the disposable Unity stack player."""
import json
import os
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


def verify(folder, log, universal=False, overlay=False, hd=False):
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
    previous = 0
    for i, generation in enumerate((1, 1, 3)):
        number = int((folder/f"stack{i}.frame").read_text())
        d = json.loads((images/f"capture-{number}.json").read_bytes())
        frame = d["gameFrame"]
        require(d["generation"] == generation and frame > previous, "Stale pair after controller restart")
        previous = frame
        tick, order, restored = frames[frame]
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
            require(not (blue > 200).any(), "Unrelated blue layer reached an eye")
            view = np.asarray(d["eyeViews"][eye])
            for mask, x, z in ((red > 200, -.5+(tick % 61)/240, 2), (green > 200, .125, .5)):
                _, cols = np.where(mask)
                require(len(cols) > 20, "Missing scene or viewmodel pixels")
                # The isolated driver supplies symmetric unit tangents. Project
                # both vertical edges to account for perspective under cant.
                points = [view @ [x+side*z/16, 0, z, 1] for side in (-1, 1)]
                expected = red.shape[1]*.5*(1+np.mean([p[0]/-p[2] for p in points]))
                errors.append(abs((cols.min()+cols.max()+1)/2-expected))
    require(len(offsets) == 1 and len(positions) > 1 and len(errors) == 12 and max(errors) <= 1,
            f"Unexpected simulation advance or image error {errors}")
    return dict(pairs=3, generations=[1, 1, 3], nativeReferenceDrains=drains,
                movingPositions=len(positions), maxHorizontalErrorPx=float(max(errors)))


def run(name, package, universal=False, overlay=False, hd=False):
    require(re.fullmatch("unity-stack-[0-9a-f]{32}", name), "Invalid stack run")
    settings = json.loads((Path(os.environ["VR_CONFIG_PATH"])/"steamvr.vrsettings").read_bytes())
    require(settings["steamvr"]["forcedDriver"] == "unityvrtest" and settings["driver_unityvrtest"]["cantedEyes"],
            "Expected isolated canted simulator")
    base = ROOT/"evidence"/name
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
        stream.write("UseHighDefinitionCameraPass = true\n" if hd else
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
    metrics = verify(folder, player_log.read_text(encoding="utf-8", errors="replace"), universal, overlay, hd)
    result = dict(run=name, package=identity, metrics=metrics, restored=True, universal=universal, overlay=overlay, highDefinition=hd,
                  workerMs=round((time.monotonic()-start)*1000))
    (base/"result.json").write_text(json.dumps(result))


if __name__ == "__main__":
    if len(sys.argv) == 3 and sys.argv[1] == "--replay":
        require(re.fullmatch("unity-stack-[0-9a-f]{32}", sys.argv[2]), "Invalid stack run")
        base = ROOT/"evidence"/sys.argv[2]
        log = (base/"player.log").read_text(encoding="utf-8", errors="replace")
        result = json.loads((base/"result.json").read_bytes())
        metrics = verify(base/"session", log, result.get("universal", False), result.get("overlay", False),
                         result.get("highDefinition", False))
        print(json.dumps(dict(scope="recorded frames", metrics=metrics)))
    elif len(sys.argv) == 3 or (len(sys.argv) == 4 and sys.argv[3] in ("--universal", "--universal-overlay", "--high-definition")):
        run(sys.argv[1], Path(sys.argv[2]), sys.argv[-1] in ("--universal", "--universal-overlay"),
            sys.argv[-1] == "--universal-overlay", sys.argv[-1] == "--high-definition")
    else:
        raise SystemExit("Use --replay RUN or launch via Test-UnityCameraStack.ps1 -Package")
