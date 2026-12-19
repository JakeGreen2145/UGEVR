"""Read-only V5 projection evidence. No process, device or runtime access."""
from hashlib import sha256
from pathlib import Path
import re


def require(condition, message):
    if not condition:
        raise ValueError(message)


def commands(session, player, loader, approved_digest):
    """Construct the sole external profile. The digest must come from independent approval."""
    session, player, loader = map(Path, (session, player, loader))
    require(re.fullmatch(r"openvr-[0-9a-f]{32}", session.name), "run")
    for path in (session, player, loader):
        require(path.is_absolute() and path.resolve(strict=True) == path, "absolute canonical path")
    require(session.is_dir() and not (session / "player.log").exists() and
            not (session / "visibility.json").exists(), "fresh session")
    require(player.name == "V5Mono.exe" and player.is_file() and
            not any(p.name.lower() in {"openxr_loader.dll", "openvr_api.dll", "warphost.dll"}
                    for p in player.parent.rglob("*")), "player or shadow runtime")
    require(loader.name == "openxr_loader.dll" and loader.is_file() and
            player.parent not in loader.parents and session not in loader.parents, "external loader")
    require(sha256(loader.read_bytes()).hexdigest() == approved_digest, "loader digest")
    return [str(player), "-force-d3d12", "-screen-fullscreen", "0", "-screen-width", "640",
            "-screen-height", "480", "-v5ExternalRun", session.name, "-ugevrOpenXRV5",
            str(loader), "-logFile", str(session / "player.log")]


def mask(generation, frame, predicted, eye):
    return sha256(f"{generation}:{frame}:{predicted}:{eye}".encode("ascii")).hexdigest()[:4]


def submitted(log, *, run, pid, start_ticks, luid):
    """Bind to a separately observed process and the required XR adapter, never a log-derived pin."""
    require(re.fullmatch(r"openvr-[0-9a-f]{32}", run) and type(pid) is int and pid > 0 and
            type(start_ticks) is int and start_ticks > 0, "peer")
    require(re.fullmatch("[0-9a-f]{16}", luid) and int(luid, 16), "adapter")
    lines = [line.strip() for line in log.splitlines()]
    require(not any(re.match(r"^\S*Exception:|^Shader error|^Crash!!!|^UGEVR_V5_MONO "
                             r"(?:failed|refused|retained)|.*D3D12.*(?:error|device removed)", line, re.I)
                    for line in lines), "player failure")
    rows = [line for line in lines if line.startswith("V5_EXTERNAL")]
    require(len(rows) == 52 and rows[0] == f"V5_EXTERNAL begin {run} {pid} {start_ticks}" and
            rows[-3:] == ["V5_EXTERNAL xrRequestExitSession=0", "V5_EXTERNAL STOPPING xrEndSession=0",
                          "V5_EXTERNAL closed 48 96"], "incomplete observation")
    result = []
    for row in rows[1:-3]:
        match = re.fullmatch(r"V5_EXTERNAL retired ([1-9][0-9]*) 1 ([1-9][0-9]*) ([1-9][0-9]*) "
                             r"([1-9][0-9]*) ([0-9a-f]{16}) ([0-9a-f]{4}) ([0-9a-f]{4})", row)
        require(match and match[5] == luid, "binding")
        generation, epoch, frame, time = map(int, match.groups()[:4])
        require(max(generation, epoch, frame) < 2**64 and time < 2**63, "range")
        if result:
            last = result[-1]
            require((generation, epoch) == (last["generation"], last["epoch"]) and
                    frame > last["frame"] and time > last["predictedDisplayTime"], "stale projection")
        codes = [mask(generation, frame, time, eye) for eye in ("L", "R")]
        require(len({"0000", "ffff", *codes}) == 4 and codes == list(match.groups()[5:]), "grid")
        result.append(dict(run=run, pid=pid, startTicks=start_ticks, generation=generation, revision=1,
                           epoch=epoch, frame=frame, predictedDisplayTime=time, luid=luid))
    return result


def match_witness(projections, visibility):
    """Pixel and key join only. The caller must separately verify collector provenance and lineage."""
    key = visibility["key"]
    require(type(key) is dict and key in projections and
            all(type(v) is (str if k in ("run", "luid") else int) for k, v in key.items()), "unsubmitted key")
    eyes = visibility["eyes"]
    require(type(eyes) is dict and set(eyes) == {"L", "R"}, "stereo")
    for eye, colors in eyes.items():
        expected = int(mask(key["generation"], key["frame"], key["predictedDisplayTime"], eye), 16)
        require(sum(int(mask(k["generation"], k["frame"], k["predictedDisplayTime"], side), 16) == expected
                    for k in projections for side in ("L", "R")) == 1, "ambiguous witness")
        require(type(colors) is list and len(colors) == 16, "grid size")
        for i, rgb in enumerate(colors):
            white = expected & (1 << (15 - i))
            require(type(rgb) is list and len(rgb) == 3 and all(
                type(v) is int and (223 <= v <= 255 if white else 0 <= v <= 32) for v in rgb), "pixel")
    return key
