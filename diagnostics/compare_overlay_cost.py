"""Compare matched Outer Wilds simulator runs varying only UI cost or eye shadow distance."""
import argparse
import configparser
import json
from pathlib import Path
import re

if __package__:
    from .compare_ui_pass import compare
    from .verify_outer_world import check_platform_prompt, verify_world
    from .verify_simulated_gameplay import stationary_timing, unity_exceptions
    from .verify_simulated_launches import require
else:
    from compare_ui_pass import compare
    from verify_outer_world import check_platform_prompt, verify_world
    from verify_simulated_gameplay import stationary_timing, unity_exceptions
    from verify_simulated_launches import require


def settings(folder, lightweight):
    cfg = configparser.ConfigParser(interpolation=None)
    cfg.read(folder / "post-test.cfg", encoding="utf-8-sig")
    require(cfg.getboolean("UI", "LightweightOverlayCamera") == lightweight, "Unexpected UI configuration")
    cfg.remove_option("UI", "LightweightOverlayCamera")
    log = (folder / "test.log").read_text(encoding="utf-8-sig")
    require(not unity_exceptions(log), "Game exception during measurement")
    lines = re.findall(r"OVERLAY_CAMERA lightweight=(True|False) sceneDepth=(\d+) sceneHdr=(True|False) "
                       r"sceneMsaa=(True|False) uiDepth=(\d+) uiHdr=(True|False) uiMsaa=(True|False)", log)
    require(len(lines) == 1 and lines[0][0] == str(lightweight), "Missing initial UI camera readback")
    scene, ui = lines[0][1:4], lines[0][4:]
    require(ui == (("0", "False", "False") if lightweight else scene), "Unexpected private camera settings")
    return {k: dict(cfg[k]) for k in cfg.sections()}, scene, ui


def shadow_readbacks(log, pairs, meters):
    require("Game changed shadow distance" not in log, "Lost shadow ownership")
    rows = re.findall(r"EYE_SHADOW eye=(\d) applied=(\S+) after=(\S+)", log)
    require(len(rows) == 2 * pairs and pairs > 0, "Incomplete shadow readbacks")
    applied = 0
    for i, (eye, value, after) in enumerate(rows):
        require(int(eye) == i % 2 and 0 <= float(after) < float("inf"), "Invalid shadow readback")
        limit = meters * .875
        if meters and limit < float(after):
            require(value != "unchanged" and float(value) == limit, "Unexpected eye shadow limit")
            applied += 1
        else:
            require(value == "unchanged", "Unexpected shadow write")
    require(not meters or applied, "Shadow cap never applied")
    return dict(applied=applied, restored_values=sorted({float(row[2]) for row in rows}))


def run(archive, baseline, candidate, shadow_meters=None):
    observations = []
    if shadow_meters is not None:
        require(1 <= shadow_meters <= 10000, "Invalid shadow distance")
    for index, folder in enumerate((baseline, candidate)):
        config, scene, ui = settings(folder, bool(index) and shadow_meters is None)
        if shadow_meters is not None:
            meters = index * shadow_meters
            require(float(config["Rendering"].pop("eyeshadowdistancemeters")) == meters,
                    "Unexpected shadow configuration")
        position_failures = []
        world = verify_world(archive, folder, analog=True, canted=True, report_failures=True,
                             position_failures=position_failures)
        session = world["session"]
        identity = (config, scene, session["game_hash"], session["preset"], session["scale"], session["tracking"])
        if not index:
            reference = identity
        else:
            require(reference == identity and observations[0]["run"] != session["run"], "Unmatched experiment")
        images = folder / "UnityVR-evidence"
        keypad = check_platform_prompt(images, world["frames"], True, check_ui=True)
        timing = stationary_timing(folder, session["pid"])
        require(timing, "Missing stationary timing")
        for path in images.glob("capture-[0-9]*.json"):
            compare(images, int(path.stem[8:]))
        shadows = None
        if shadow_meters is not None:
            require(all("history" in window for window in timing.values()), "Missing timing history")
            shadows = shadow_readbacks((folder / "test.log").read_text(encoding="utf-8-sig"), world["pairs"], meters)
            if index:
                require(shadows["restored_values"] == observations[0]["shadows"]["restored_values"],
                        "Shadow settings differ after eye rendering")
        measurements = world["measurements"]
        observations.append(dict(session=folder.name, run=session["run"], scene=scene, ui=ui, keypad=keypad,
                                 pairs=world["pairs"], shadows=shadows, timing=timing, missed=measurements["missed_coordinates"],
                                 position_failures=position_failures, pressure_failures=world["extension_failures"],
                                 passed=not position_failures and measurements["passed"] and not world["sweep_transform_failures"]
                                 and not world["extension_failures"] and all(t["passed"] for t in timing.values())))
    delta = {}
    for name in ("camp", "platform"):
        delta[name] = {key: observations[1]["timing"][name][key] - observations[0]["timing"][name][key]
                       for key in ("median_gpu_ms", "median_client_interval_ms")
                       if all(o["timing"][name][key] is not None for o in observations)}
    return dict(observations=observations, candidate_minus_baseline_ms=delta,
                checks_passed=all(o["passed"] for o in observations), physical_gameplay_validated=False)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for arg in ("archive", "baseline", "candidate"):
        parser.add_argument(arg, type=Path)
    parser.add_argument("--shadow-meters", type=float, help="Compare shadow ranges instead of UI cameras")
    args = parser.parse_args()
    result = run(args.archive, args.baseline, args.candidate, args.shadow_meters)
    print(json.dumps(result, indent=2))
    raise SystemExit(0 if result["checks_passed"] else 1)
