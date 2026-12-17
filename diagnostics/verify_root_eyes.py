"""Audit three canted Firewatch Continue runs with scoped scene-root eye rendering."""
import argparse
import configparser
import json
from pathlib import Path
import re

if __package__:
    from .verify_simulated_gameplay import (check_continue, compare, measure_resume_sweep,
                                            sweep_timing, unity_exceptions)
    from .verify_simulated_launches import payload_hashes, require, verify_session
else:
    from verify_simulated_gameplay import (check_continue, compare, measure_resume_sweep,
                                           sweep_timing, unity_exceptions)
    from verify_simulated_launches import payload_hashes, require, verify_session


def check_root(log, pairs):
    require("ROOT_EYE_SKIPPED" not in log and not unity_exceptions(log)
            and "Unhandled Exception:" not in log, "Skipped selector or game exception")
    require(re.findall(r"ROOT_EYE_RESTORED eye=(\d+)", log) == ["0", "1"] * pairs,
            "Missing or out-of-order eye restoration")


def audit(folder, payload):
    config = configparser.ConfigParser(interpolation=None)
    config.read(folder / "post-test.cfg", encoding="utf-8-sig")
    require(config["Rendering"]["RootEyeCamera"] == "ActualCamera/PlayerCamera", "Unexpected selector")
    row = verify_session(folder, payload)
    result = check_continue(folder, payload, canted=True, require_recenter=True)
    frames, sweep = measure_resume_sweep(folder, row, "2", [int((folder / "walk.frame").read_text())])
    timing = sweep_timing(folder.with_name(folder.name + "-sweep"), frames, row["pid"])
    images = folder / "UnityVR-evidence"
    menu = int((folder / "prime.frame").read_text())
    captures = list(images.glob("capture-[0-9]*.json"))
    require(len(captures) == result["pairs"] == 17, "Expected 17 stereo pairs")
    check_root((folder / "test.log").read_text(encoding="utf-8-sig"), len(captures) - 1)
    for path in captures:
        data = json.loads(path.read_bytes())
        frame = data["frame"]
        details = json.loads((images / f"capture-diagnostics-{frame}.json").read_bytes())
        require(details["selectedCamera"] == ("Main Camera" if frame == menu else "ActualCamera"),
                f"Unexpected camera at {frame}")
        chain = data["eyeHierarchy"]
        require(len(chain) == 2 and all(h["complete"] is True and len(h["localTrs"]) > 0
                and (len(h["localTrs"]) == 1) == (frame != menu) for h in chain),
                f"Unexpected eye hierarchy at {frame}")
        compare(images, frame, require_panel=True)
    return dict(run=row["run"], start=row["start"], deployment=row["deployment"],
                game=row["game_hash"], preset=row["preset"], scale=row["scale"], tracking=row["tracking"],
                checks=result, timing=timing, passed=not result["strict_transform_failures"]
                and sweep["passed"] and timing["passed"] and all(result["feed_states"]))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", type=Path)
    parser.add_argument("sessions", nargs=3, type=Path)
    args = parser.parse_args()
    payload = payload_hashes(args.archive)
    runs = [audit(folder, payload) for folder in args.sessions]
    for key in ("run", "deployment", "start"):
        require(len({r[key] for r in runs}) == 3, f"Repeated {key}")
    for key in ("game", "preset", "scale", "tracking"):
        require(all(r[key] == runs[0][key] for r in runs), f"Unmatched {key}")
    passed = all(r["passed"] for r in runs)
    print(json.dumps(dict(runs=runs, passed=passed, physical_gameplay_validated=False), indent=2))
    raise SystemExit(0 if passed else 1)
