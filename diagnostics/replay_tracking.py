"""Replay Matrix129 head and canted-eye observations without Unity or SteamVR."""
import argparse
import json
from pathlib import Path
import subprocess
import time

import numpy as np
import yaml

if __package__:
    from .measure_simulated_eyes import measure, probe_eyes, require, rotation, view_center
    from .tracking_fixture import requested_pose
else:
    from measure_simulated_eyes import measure, probe_eyes, require, rotation, view_center
    from tracking_fixture import requested_pose

ROOT = Path(__file__).resolve().parents[1]
CASES = ("x", "y", "z", "yaw", "pitch", "roll", "reset")


def samples(root):
    runs = set()
    for game, profile, scale, checkpoints in (("fw", "steam:383870", 1.25, ("sweep",)),
                                               ("ow", "steam:753640", .875, ("camp", "platform"))):
        for launch in "abc":
            session = root / f"{game}-matrix129{launch}"
            receipt = yaml.safe_load((session / "receipt.yaml").read_bytes())
            require(receipt["profile_game_id"] == profile and receipt["state"] == "active"
                    and receipt["run_id"] not in runs, f"Wrong or repeated session {session.name}")
            runs.add(receipt["run_id"])
            frames = set()
            for checkpoint in checkpoints:
                sweep = root / f"{session.name}-{checkpoint}"
                probes = {case: json.loads((sweep/case/"runtime.json").read_bytes()) for case in CASES}
                eyes = probe_eyes(int(receipt["process_id"]), list(probes.values()))
                for case, probe in probes.items():
                    label = f"{sweep.name}/{case}"
                    folder = sweep / case
                    frame = int((folder/"current-frame.txt").read_text())
                    path = folder / f"capture-{frame}.json"
                    raw = path.read_bytes()
                    data = json.loads(raw)
                    require(frame > 0 and frame not in frames and data["frame"] == frame and
                            raw == (session/"UnityVR-evidence"/path.name).read_bytes(), f"Wrong frame {label}")
                    frames.add(frame)
                    require(data["unitsPerMeter"] == scale and data["cameraSlot"] == "2"
                            and data["cameraOffsetMm"] == [40, 0, -80] and data["retainGameTilt"] is True
                            and data["gameCameraRestored"] is True, f"Unexpected settings or restoration {label}")
                    np.testing.assert_allclose(np.reshape(probe["transform"], (3, 4)), requested_pose(case),
                                               atol=2e-5, rtol=0, err_msg=label)
                    # The diagnostic exported round-trip single precision matrices.
                    inputs = {k: data[k] for k in ("basePosition", "baseRotation", "unitsPerMeter", "retainGameTilt")}
                    inputs.update(offset="2:40,0,-80", transform=np.float32(probe["transform"]).tolist(),
                                  reset=np.float32(probes["reset"]["transform"]).tolist(),
                                  eyeToHead=np.float32(eyes).tolist())
                    yield label, data, inputs


def check(data, inputs, result):
    np.testing.assert_allclose(result["head"]["position"], data["headPosition"], atol=1e-5, rtol=0)
    np.testing.assert_allclose(rotation(result["head"]["rotation"]), rotation(data["headRotation"]),
                               atol=2e-5, rtol=0)
    # Preserve the independent matrix oracle as well as the production replay.
    for view in (False, True):
        _, failed = measure(data, inputs["eyeToHead"], render_view=view, canted=True)
        require(not failed.any(), "Captured placement failed independent check")
    require(len(result["eyes"]) == 2, "Expected both eyes")
    worst = 0
    for i, eye in enumerate(result["eyes"]):
        basis = rotation(eye["rotation"])
        np.testing.assert_allclose(rotation(data[f"eye{i}Rotation"]), basis, atol=2e-5, rtol=0)
        for actual in (data[f"eye{i}Position"], view_center(data, i, basis)):
            np.testing.assert_allclose(actual, eye["position"], atol=2e-5, rtol=2e-7)
            worst = max(worst, np.max(np.abs(np.subtract(actual, eye["position"]))))
    return float(worst) * 1000 / data["unitsPerMeter"]


def replay(root):
    start = time.perf_counter()
    rows = list(samples(root))
    cli = ["dotnet", "run", "--project", "tests/ManagedBoundary", "-c", "Release",
           "--no-restore", "--", "--replay-tracking"]
    proc = subprocess.run(cli, cwd=ROOT, input="".join(json.dumps(i, allow_nan=False)+"\n" for _, _, i in rows),
                          text=True, capture_output=True, timeout=90)
    if proc.returncode:
        raise RuntimeError((proc.stderr or proc.stdout)[-500:])
    lines = proc.stdout.splitlines()
    require(len(lines) == len(rows) == 63, "Incomplete tracking replay")
    errors = {}
    for (label, data, inputs), line in zip(rows, lines):
        try:
            errors[label] = check(data, inputs, json.loads(line))
        except (AssertionError, ValueError, KeyError) as exc:
            raise ValueError(f"{label}: {exc}") from exc
    return dict(passed=True, pairs=len(errors), eyes=2*len(errors), maxAxisErrorMm=max(errors.values()),
                elapsedMs=round((time.perf_counter()-start)*1000))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("matrix129", type=Path)
    try:
        print(json.dumps(replay(parser.parse_args().matrix129)))
    except (AssertionError, ValueError, KeyError, TypeError, IndexError, OSError, RuntimeError,
            yaml.YAMLError, subprocess.TimeoutExpired) as exc:
        print(json.dumps(dict(passed=False, failure=str(exc)[:500])))
        raise SystemExit(1)
