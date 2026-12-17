"""Run production eye refinement against recorded Unity hierarchies without SteamVR."""
import argparse
import json
from pathlib import Path
import subprocess
import time

ROOT = Path(__file__).resolve().parents[1]


def replay(timing=None):
    start = time.perf_counter()
    cmd = ["dotnet", "run", "--project", "tests/ManagedBoundary", "-c", "Release",
           "--no-restore", "--", "--replay-eyes"]
    result = subprocess.run(cmd, cwd=ROOT, capture_output=True, text=True, timeout=90)
    try:
        eyes = json.loads(result.stdout.splitlines()[-1])
    except (IndexError, ValueError):
        raise RuntimeError((result.stderr or result.stdout)[-600:]) from None
    if result.returncode or not eyes["passed"] or eyes["checks"] < 14:
        raise RuntimeError(eyes.get("failure") or "Incomplete eye replay")
    report = {"eyes": eyes}
    if timing:
        if __package__:
            from .verify_simulated_gameplay import history_summary
        else:
            from verify_simulated_gameplay import history_summary
        probes = json.loads(timing.read_text(encoding="utf-8-sig"))
        window = history_summary(probes)
        if not window or not window["complete"] or window["passed"] or (
                window["zero_intervals"] != [10920, 10922, 10986, 10987, 10988]
                or window["zero_gpu"] != [10985]):
            raise ValueError("Expected matrix129b platform timing failure was not reproduced")
        report["timing"] = {k: window[k] for k in ("passed", "zero_intervals", "zero_gpu")}
        counts = {}
        for key, field in (("zero_intervals", "m_flClientFrameIntervalMs"),
                           ("zero_gpu", "m_flTotalRenderGpuMs")):
            for n in window[key]:
                values = [frame[field] for probe in probes for frame in probe["timingHistory"]
                          if frame["m_nFrameIndex"] == n < probe["timing"]["m_nFrameIndex"]]
                if len(values) < 2 or any(values):
                    raise ValueError(f"Expected persistent zero at {n}")
                counts[n] = len(values)
        report["timing"]["zeroObservations"] = counts
    return dict(report, passed=True, elapsedMs=round((time.perf_counter()-start)*1000))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--matrix129b-timing", type=Path, help="Captured timing-platform.json for the negative control")
    try:
        print(json.dumps(replay(parser.parse_args().matrix129b_timing)))
    except (ValueError, RuntimeError, OSError, KeyError, TypeError, subprocess.TimeoutExpired) as exc:
        print(json.dumps({"passed": False, "failure": str(exc)}))
        raise SystemExit(1)
