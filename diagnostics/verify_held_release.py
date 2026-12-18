"""Check simulated stick readings around disable and the owned gamepad cleanup log."""
import argparse
from datetime import datetime
import json
from pathlib import Path

import yaml


def require(condition, reason):
    if not condition:
        raise ValueError(reason)


def verify(folder, resume=False):
    receipt = yaml.safe_load((folder / "disabled.txt").read_bytes())
    pid, ticks = int(receipt["process_id"]), int(receipt["process_start_utc_ticks"])
    require(receipt["operation_result"] == "acknowledged" and receipt["rendering_active"] == "false"
            and receipt["last_error"] == "", "Disable was not acknowledged")
    start, end = (datetime.fromisoformat((folder / f"disable-{name}.txt").read_text().strip())
                  for name in ("start", "end"))
    require(start < end, "Invalid disable interval")
    rows = [json.loads(line) for line in (folder / "hold.jsonl").read_bytes().splitlines()]
    samples = rows[1:-1]
    require(rows[0]["type"] == "begin" and rows[-1]["type"] == "end"
            and rows[-1]["shutdownConfirmed"] is True and rows[-1]["samples"] == len(samples),
            "Incomplete controller window")
    times, sticks = [], []
    for index, row in enumerate(samples):
        require(row["type"] == "sample" and row["sequence"] == index and row["status"] == "observed"
                and row["expectedScenePid"] == row["focusProcessBefore"] == row["focusProcessAfter"] == pid
                and row["processStartBefore"] == row["processStartAfter"] == row["expectedProcessStartUtcTicks"] == ticks
                and row["inputAvailableBefore"] is True and row["inputAvailableAfter"] is True,
                "Invalid focus, process or sample sequence")
        times.append(datetime.fromisoformat(row["timestamp"]))
        pair = []
        for hand in ("Left", "Right"):
            device, = [c for c in row["snapshot"]["controllers"] if c["role"] == hand + "Hand"]
            require(device["serial"]["value"] == "unityvr-diagnostic-" + hand.lower()
                    and device["connected"] is True and device["stateAvailable"] is True,
                    "Expected simulated controller")
            x, y = device["axes"][0]
            require(-1 <= x <= 1 and -1 <= y <= 1, "Invalid stick")
            pair.extend((x, y))
        sticks.append(pair)
    require(all(a < b for a, b in zip(times, times[1:])), "Non-monotonic sample timestamps")
    inside = [i for i, time in enumerate(times) if start <= time <= end]
    require(len(inside) >= 2 and inside[0] > 0 and inside[-1] < len(samples)-1,
            "Missing samples bracketing disable")
    held = sticks[inside[0]]
    require(sticks[0] == sticks[-1] == [0]*4 and max(map(abs, held)) > .2,
            "Expected neutral endpoints and a held stick")
    require(sticks[inside[0]-1] == held, "Stick not held before disable")
    last = inside[-1]
    if resume:
        enabled = yaml.safe_load((folder / "enabled.txt").read_bytes())
        require(all(enabled[k] == receipt[k] for k in ("process_id", "process_start_utc_ticks", "run_id"))
                and enabled["operation_result"] == "acknowledged" and enabled["last_error"] == ""
                and int(enabled["acknowledged_revision"]) > int(receipt["acknowledged_revision"]),
                "Missing matching enable acknowledgement")
        enable_end = datetime.fromisoformat((folder / "enable-end.txt").read_text().strip())
        require(end < enable_end < times[-1], "Enable outside the controller window")
        last = max(i for i, t in enumerate(times) if t <= enable_end)
    for i in range(inside[0], last+2):
        require(sticks[i] == held and (times[i]-times[i-1]).total_seconds() <= .2,
                "Stick changed or sampling gap during disable")
    # BepInEx can leave a partial final line when the process exits.
    log = (folder / "game.log").read_text(encoding="utf-8-sig")
    events = [dict(field.split("=", 1) for field in line.split() if "=" in field)
              for line in log.splitlines(keepends=True)
              if "INPUT_DIAGNOSTIC profile=" in line and line.endswith("\n")]
    releases = [event for event in events if event.get("reason") == "session_disabled"]
    releasing, complete = releases[:2]
    require(releasing["status"] == "releasing" and releasing["neutralObserved"] == "False"
            and releasing["removeAttempts"] == "0" and int(releasing["appliedStateSamples"]) > 0
            and (int(releasing["queues"]) >= 1 if resume else releasing["queues"] == "1")
            and releasing["releaseAttempts"] == "1", "Missing applied state before release")
    require(complete["profile"] == releasing["profile"] and complete["status"] == "complete"
            and complete["neutralObserved"] == "True" and complete["removeAttempts"] == "1"
            and complete["releaseAttempts"] == "1"
            and complete["cleanup"].startswith("owned_device_and_layout_removed;"),
            "Missing processed neutral state or owned cleanup")
    if resume:
        require(complete["resumed"] == "False", "Expected original device cleanup")
        recovered = [event for event in events[events.index(complete)+1:] if event.get("resumed") == "True"]
        require(recovered and all(e["profile"] == complete["profile"] for e in recovered),
                "Missing matching resumed profile")
        waiting = recovered[0]
        require(waiting["status"] == "waiting_neutral" and waiting["reason"] == "pair_not_neutral"
                and waiting["addAttempts"] == waiting["queues"] == "0", "Held input did not block admission")
        active = [e for e in recovered if e["status"] == "active"]
        require(active and active[0]["neutralReads"] == "3" and active[0]["addAttempts"] == "1"
                and active[0]["queues"] == "0" and int(active[-1]["queues"]) > 0
                and int(active[-1]["appliedStateSamples"]) > 0, "Missing fresh input after neutral admission")
        final = recovered[-1]
        require(final["status"] == "complete" and final["neutralObserved"] == "True"
                and final["cleanup"].startswith("owned_device_and_layout_removed;"),
                "Resumed device cleanup unconfirmed")
    return dict(session=folder.name, samples=len(samples), during_disable=len(inside), resume_checked=resume,
                left_xy=held[:2], right_xy=held[2:], scope="simulated_source_and_owned_device_only")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folders", type=Path, nargs="+")
    parser.add_argument("--resume", action="store_true", help="Check held stick through re-enable and subsequent fresh input")
    args = parser.parse_args()
    print(json.dumps([verify(folder, args.resume) for folder in args.folders], indent=2))
