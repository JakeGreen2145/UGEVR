"""Read-only link between a pinned Unity V5 player trace and one SteamXR presentation."""
import json
import re

from diagnostics import steamxr_collector_evidence as collector
from diagnostics import steamxr_evidence as xr


def submitted(log, *, run, pid, start_ticks, luid):
    """Extract every retired projection, using independent process and adapter observations."""
    lines = [line.strip() for line in log.splitlines()]
    xr.require(not any(re.match(r"^\S*Exception:|^Shader error|^Crash!!!|^UGEVR_V5_MONO "
                                r"(?:failed|refused|retained)|.*D3D12.*(?:error|device removed)", line, re.I)
                       for line in lines), "player failure")
    rows = [line for line in lines if line.startswith("V5_EXTERNAL")]
    xr.require(len(rows) == 52 and rows[0] == f"V5_EXTERNAL begin {run} {pid} {start_ticks}" and
               rows[-3:] == ["V5_EXTERNAL xrRequestExitSession=0", "V5_EXTERNAL STOPPING xrEndSession=0",
                             "V5_EXTERNAL closed 48 96"], "incomplete observation")
    result = []
    for row in rows[1:-3]:
        match = re.fullmatch(r"V5_EXTERNAL retired ([1-9][0-9]*) 1 ([1-9][0-9]*) ([1-9][0-9]*) "
                             r"([1-9][0-9]*) ([0-9a-f]{16}) ([0-9a-f]{4}) ([0-9a-f]{4})", row)
        xr.require(match and match[5] == luid, "binding")
        generation, epoch, frame, time = map(int, match.groups()[:4])
        key = dict(run=run, pid=pid, startTicks=start_ticks, generation=generation, revision=1,
                   epoch=epoch, frame=frame, predictedDisplayTime=time, luid=luid)
        xr.check_key(key)
        if result:
            last = result[-1]
            xr.require((generation, epoch) == (last["generation"], last["epoch"]) and
                       frame > last["frame"] and time > last["predictedDisplayTime"], "stale projection")
        codes = [f"{xr.eye_word(key, eye):04x}" for eye in ("L", "R")]
        xr.require(len({"0000", "ffff", *codes}) == 4 and codes == list(match.groups()[5:]), "grid")
        result.append(key)
    return result


def match_witness(projections, visibility):
    selected = collector.identify(projections, visibility["eyes"])
    xr.exact(selected, visibility["key"], "different visibility key")
    return selected


def verify_presentation(base, *, pins_sha256, journal_sha256, player_sha256, client, luid):
    """Pins, exact client image/process identity and expected adapter come from outside the capture."""
    xr.process(client, "V5Mono.exe")
    pins = xr.document(xr.read(base / "pins.json", pins_sha256))
    lineage = xr.document(xr.read(base / "lineage.json", pins["lineage.json"]))
    xr.exact(lineage["client"], client, "unexpected V5 client")
    log = xr.read(base / "player.log", player_sha256, 16 << 20).decode("utf-8-sig")
    keys = submitted(log, run=base.name, pid=client["pid"], start_ticks=client["startTicks"], luid=luid)
    result = collector.verify_collection(base, pins_sha256, journal_sha256, keys)
    xr.exact(result["api"], "d3d12", "wrong graphics route")
    visibility = xr.document(xr.read(base / "visibility.json", pins["visibility.json"]))
    xr.exact(match_witness(keys, visibility), result["key"], "different presented projection")
    return dict(result, playerSha256=player_sha256, retiredPairs=len(keys),
                projectionsSha256=xr.digest(json.dumps(keys, sort_keys=True, separators=(",", ":")).encode()))
