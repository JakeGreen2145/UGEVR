"""Read-only postflight replay for standard simulated gameplay smoke runs."""
import argparse
import json
from pathlib import Path
import time

import yaml

from .run_smoke import GAMES, packaged_adapter, package_identity, verify_restored_payload
from .smoke_scenarios import check_input_lifecycle, require, verify_submissions
from .support_bundle import EVIDENCE, load_report, read_local, session_records
from .verify_firewatch_continue import check_body_filter


def replay(run, package):
    started = time.perf_counter()
    report = load_report(EVIDENCE, run)
    game = report["scenario"]
    worker = report["worker"]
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
    verify_restored_payload(folder, receipt, payload)
    metrics = check_input_lifecycle(folder, game, int(receipt["process_id"]),
                                    expected_adapter=packaged_adapter(package, payload))
    if worker.get("observeOuterAA") is True:
        metrics.update(verify_submissions(folder, game, observe_aa=True))
    else:
        metrics.update(verify_submissions(folder, game))
    if game == "Firewatch":
        metrics["bodyFilterRestorations"] = check_body_filter(
            folder, (folder/"input-lifecycle.txt").read_text(encoding="utf8"))
    return dict(scope="postflight", scenario=game, originalPassed=report["passed"],
                originalStage=worker["stage"], replayPassed=True, metrics=metrics,
                elapsedMs=round((time.perf_counter()-started)*1000))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("run", help="smoke-... directory name under evidence")
    parser.add_argument("package", type=Path, help="Original extracted distribution")
    args = parser.parse_args()
    try:
        print(json.dumps(replay(args.run, args.package)))
    except (ValueError, KeyError, TypeError, OSError, yaml.YAMLError) as exc:
        print(json.dumps(dict(scope="postflight", replayPassed=False, failure=str(exc)[:400])))
        raise SystemExit(1)
