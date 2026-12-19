"""Read-only postflight replay for standard simulated gameplay smoke runs."""
import argparse
import json
from pathlib import Path
import time

import yaml

from .hmd_profiles import IDS
from .smoke_inventory import driver_isolation
from .smoke_evidence import STANDARD_SWITCHES, headset_identity, profile_hash, route_hash
from .run_smoke import GAMES, packaged_adapter, package_identity, verify_restored_payload
from .smoke_scenarios import (check_input_lifecycle, check_title, firewatch_movement, outer_extension, outer_prompt,
                              require, verify_shutdown, verify_submissions)
from .support_bundle import EVIDENCE, load_report, read_local, session_records
from .verify_firewatch_continue import check_body_filter


def save_isolation(run, report):
    """Legacy reports only counted hashes. Never infer isolation from that count."""
    worker = report["worker"]
    require(not report.get("saveFailure"), "Reported save recovery failure")
    if not ("saveIsolation" in report or "saveIsolation" in worker or "saveRecovery" in report):
        return False
    from .smoke_saves import FIXTURES
    fixture = FIXTURES[report["scenario"]][2]
    for receipt in (report.get("saveIsolation"), worker.get("saveIsolation")):
        require(isinstance(receipt, dict) and receipt.get("run") == run
                and receipt.get("fixture") == fixture and receipt.get("isolated") is True,
                "Missing or mismatched save isolation")
    recovery = report.get("saveRecovery")
    require(isinstance(recovery, dict) and recovery.get("run") == run
            and recovery.get("fixture") == fixture and recovery.get("restored") is True
            and type(recovery.get("saveHashes")) is int and type(report.get("saveHashes")) is int
            and recovery["saveHashes"] == report["saveHashes"] > 0,
            "Missing or mismatched save recovery")
    return True


def replay(run, package):
    started = time.perf_counter()
    report = load_report(EVIDENCE, run)
    game = report["scenario"]
    worker = report["worker"]
    isolated = save_isolation(run, report)
    folder = EVIDENCE / run / "session"
    receipt, _ = session_records(EVIDENCE, run, report)
    stop = yaml.safe_load(read_local(EVIDENCE, folder/"stop.txt"))
    require(worker["scenario"] == game and worker["livePayloadVerified"] is True
            and worker["restored"] is True and report["runtimeStopped"] is True
            and report["copyRemoved"] is True and report["saveHashes"] > 0,
            "Missing original deployment, shutdown or save checks")
    require(all(receipt[k] and stop[k] == receipt[k] for k in
                ("run_id", "process_id", "process_start_utc_ticks", "executable", "executable_sha256"))
            and receipt["requested_game_preset"] == GAMES[game][1]
            and stop["owned_process"] == stop["cleanup_complete"] == stop["deployment_restored"] == "true"
            and stop["state"] == "stopped" and stop["process_alive"] == "false" and not stop["last_error"],
            "Missing matching clean stop")
    identity, payload = package_identity(package)
    require(identity == worker["package"], "Package differs from original smoke run")
    headset = headset_identity(report)
    drivers = driver_isolation(EVIDENCE, run, headset["profile"] if headset else "canted")
    if "playerShutdown" in worker or (headset and game == "OuterWilds"):
        verify_shutdown(worker.get("playerShutdown"), game, ordered=bool(headset))
    verify_restored_payload(folder, receipt, payload)
    metrics = check_input_lifecycle(folder, game, int(receipt["process_id"]),
                                    expected_adapter=packaged_adapter(package, payload))
    if headset:
        check_title(folder, game == "Firewatch", headset)
        if game == "OuterWilds":
            outer_prompt(folder, headset)
            metrics.update(outer_extension(folder, int(receipt["process_id"]), headset))
        metrics.update(verify_submissions(folder, game, observe_aa=worker.get("observeOuterAA") is True, headset=headset))
    elif worker.get("observeOuterAA") is True:
        metrics.update(verify_submissions(folder, game, observe_aa=True))
    else:
        metrics.update(verify_submissions(folder, game))
    if game == "Firewatch":
        movement, _ = firewatch_movement(folder)
        metrics.update(movement)
        metrics["bodyFilterRestorations"] = check_body_filter(
            folder, (folder/"input-lifecycle.txt").read_text(encoding="utf8"))
    return dict(scope="postflight", scenario=game, saveIsolationVerified=isolated, originalPassed=report["passed"],
                originalStage=worker["stage"], replayPassed=True, metrics=metrics, driverIsolation=drivers,
                elapsedMs=round((time.perf_counter()-started)*1000))


def replay_matrix(runs, package):
    """Accept only one complete, successful series for the same game and distribution."""
    require(len(runs) == len(set(runs)) == len(IDS), "Expected five distinct smoke runs")
    profiles = {}
    common = None
    for run in runs:
        report = load_report(EVIDENCE, run)
        worker = report["worker"]
        headset = headset_identity(report)
        require(report["passed"] is True and worker["passed"] is True and worker["stage"] == "done"
                and headset and headset["profile"] in IDS and headset["profile"] not in profiles,
                "Failed, missing or duplicate profile")
        identity = worker["evidenceIdentity"]
        receipt, _ = session_records(EVIDENCE, run, report)
        require(identity["profile"] == profile_hash(receipt), "Profile differs from retained receipt")
        options = dict.fromkeys(STANDARD_SWITCHES, False)
        require(identity["route"] == route_hash(receipt, dict(options, hmdProfile=headset["profile"])),
                "Expected standard smoke route without optional switches")
        candidate = (report["scenario"], identity["components"], identity["profile"],
                     headset["package"], headset["fingerprint"], route_hash(receipt, options))
        require(common is None or common == candidate, "Mixed game, settings, package or manifest")
        common = candidate
        profiles[headset["profile"]] = run
    elapsed = 0
    isolation = {}
    drivers = {}
    for profile in IDS:
        result = replay(profiles[profile], package)
        require(result["replayPassed"] and result["originalPassed"], "Incomplete profile replay")
        isolation[profile] = result["saveIsolationVerified"]
        drivers[profile] = result["driverIsolation"]
        elapsed += result["elapsedMs"]
    return dict(scope="simulated_gameplay_matrix", scenario=common[0], manifestSha256=common[3],
                headsetFingerprint=common[4], runs=profiles, saveIsolationVerified=isolation,
                driverIsolation=drivers, replayPassed=True, elapsedMs=elapsed)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("run", help="smoke-... directory name under evidence")
    parser.add_argument("package", type=Path, help="Original extracted distribution")
    parser.add_argument("--matrix", nargs=4, metavar="OTHER_RUN", help="Four additional runs from the same game")
    args = parser.parse_args()
    try:
        print(json.dumps(replay_matrix([args.run, *args.matrix], args.package)
                         if args.matrix else replay(args.run, args.package)))
    except (ValueError, KeyError, TypeError, OSError, yaml.YAMLError) as exc:
        print(json.dumps(dict(scope="postflight", replayPassed=False, failure=str(exc)[:400])))
        raise SystemExit(1)
