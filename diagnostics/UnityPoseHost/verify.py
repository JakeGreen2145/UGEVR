"""Verify the observed callback values independently of managed pose conversion."""
import json
import math
from pathlib import Path
import re
import sys


def require(condition, message):
    if not condition:
        raise ValueError(message)


def inspect(lines):
    q = math.sqrt(.5)
    first = [1.25, -2, -3.5, 0, -q, 0, q]
    second = [-4, 5, 6, 0, 0, 0, 1]
    expected = ["registered duplicate=Busy", (7, 42, first), (8, 1, second),
                "stale=Expired oldStop=Ok", (8, 2, second),
                "failure=-9 client=-9 expired=True detached=True", (9, 1, first),
                "closed calls=4 restart=Stopped", "cleanup ok"]
    durations = []
    for index, item in enumerate(expected):
        require(index < len(lines), f"missing event {index}")
        line = lines[index]
        if isinstance(item, str):
            require(line == item, f"expected {item}, got {line}")
            continue
        generation, frame, values = item
        row = line.split()
        require(len(row) == 11 and row[:3] == ["copy", str(generation), str(frame)] and
                re.fullmatch(r"ns=[0-9]+", row[-1]), "unexpected callback " + line)
        require(all(abs(float(actual) - wanted) <= 1e-12 for actual, wanted in zip(row[3:10], values)),
                "pose mismatch " + line)
        durations.append(int(row[-1][3:]))
    require(len(lines) == len(expected), "extra events")
    return durations


def verify(folder):
    run = json.loads((folder / "run.json").read_text())
    hashes = json.loads((folder / "hashes.json").read_text())
    expected = {"OpenVrPoseHost.cs", "TrackingMath.cs", "CameraOffset.cs", "OpenVrPoseRegistration.cs",
                "PoseScenario.cs", "PoseProbe.cs", "BuildPose.cs", "PoseProbe.exe", "UnityVRRenderBridge.dll",
                "openvr_api.dll", "Assembly-CSharp.dll", "UGEVR.Pose.dll", "input-sdk"}
    require(set(hashes) == expected and all(re.fullmatch("[0-9A-F]{64}", v) for v in hashes.values()),
            "invalid build fingerprints")
    require(hashes["input-sdk"] == hashes["UGEVR.Pose.dll"], "player SDK differs from registered build")
    offline = inspect((folder / "stdout.txt").read_text().splitlines())
    log = (folder / "player.log").read_text(encoding="utf-8-sig", errors="replace")
    rows = [s[5:].strip() for s in log.splitlines() if s.startswith("POSE ")]
    require(rows and rows[0] == "unity 2019.4.31f1", "unexpected player")
    durations = inspect(rows[1:-1])
    require(rows[-1] == "exit 0" and run["exit"] == 0, "unclean exit")
    return dict(passed=True, evidence="controlled-unity-mono-synthetic-head", run=run,
                callbackNs=durations, clrCallbackNs=offline, hashes=hashes)


if __name__ == "__main__":
    if sys.argv[1] == "--offline":
        events = Path(sys.argv[2]).read_text().splitlines()
        inspect(events)
        for index, bad in [(1, events[2]), (2, events[2].replace(" -4 ", " 4 ")),
                           (5, "failure=0"), (7, "closed calls=5"), (8, "")]:
            altered = events.copy()
            altered[index] = bad
            try:
                inspect(altered)
            except ValueError:
                continue
            raise AssertionError("accepted altered event " + str(index))
        print("PASS generation, coordinate, callback failure, shutdown and cleanup controls")
    else:
        folder = Path(sys.argv[1])
        result = verify(folder)
        (folder / "result.json").write_text(json.dumps(result, indent=2))
        print(json.dumps({k:v for k,v in result.items() if k != "hashes"}))
