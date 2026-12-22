"""Launch a SteamXR fixture in an existing, GPU-owner-controlled simulator scope."""

import argparse
import hashlib
import json
import math
import re
import os
from pathlib import Path
import stat
import subprocess

from .steamxr_child_environment import MANIFEST, staged_environment
from .steamxr_evidence import VALVE, document, require
from .UnityDirectSimulator.verify_steamxr_compound import LOG_LIMIT, PIPELINES, replay
from .Unity6MonoSteamXR.replay_il2cpp import replay as replay_d3d12


def ordinary(path, *, directory=False):
    require(path.is_absolute() and path.drive.casefold() == "x:" and ".." not in path.parts,
            "expected an absolute X fixture path")
    require(all(not part.lstat().st_file_attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT
                for part in (*path.parents, path)), "redirected fixture input")
    require(path.is_dir() if directory else path.is_file() and path.stat().st_nlink == 1,
            "unexpected fixture path type")


def component_passed(receipt, log):
    if (receipt.get("pose") is not True or receipt.get("recenter") is not True
            or receipt.get("stereoMirrorVerified") is not False or receipt.get("sample_count") != 89
            or receipt.get("basis") != "OpenXR predicted display cadence"):
        return False
    timings = [receipt.get(key) for key in ("avg_ms", "p50_ms", "p95_ms", "p99_ms", "fps")]
    return (all(type(value) in (int, float) and math.isfinite(value) and value > 0 for value in timings)
            and timings[1] <= timings[2] <= timings[3]
            and math.isclose(timings[4], 1000 / timings[0], rel_tol=1e-8)
            and re.findall(r"^UGEVR_STEAMXR submit frame=([0-9]+) ", log, re.MULTILINE)
            == [str(index) for index in range(1, 91)]
            and log.count("UGEVR_STEAMXR DRAINED submission and input telemetry; mirror not verified") == 1)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("scope", "driver", "player", "loader", "audit", "inventory"):
        parser.add_argument("--" + name, type=Path, required=True)
    parser.add_argument("--graphics-api", choices=("d3d11", "d3d12"), default="d3d11")
    parser.add_argument("--pipeline", choices=PIPELINES, help="Replay an IL2CPP compound player")
    parser.add_argument("--allow-pipelined-transfers", action="store_true",
                        help="Replay a reviewed #983-compatible IL2CPP URP D3D12 Player")
    args = parser.parse_args()
    if args.allow_pipelined_transfers and (args.graphics_api != "d3d12" or args.pipeline != "URP"):
        parser.error("--allow-pipelined-transfers requires --graphics-api d3d12 --pipeline URP")
    for name in ("scope", "driver"):
        ordinary(getattr(args, name), directory=True)
    for name in ("player", "loader", "inventory"):
        ordinary(getattr(args, name))
    if args.pipeline:
        require(args.player.name == "DirectIl2Cpp.exe", "expected IL2CPP fixture executable")
    ordinary(args.audit.parent, directory=True)
    require(not args.audit.exists() and args.loader.name == "openxr_loader.dll", "expected fresh audit")
    registry = args.scope / "openvrpaths.vrpath"
    settings = args.scope / "config/steamvr.vrsettings"
    ordinary(registry)
    ordinary(settings)
    manifest = Path(MANIFEST).read_bytes()
    require(hashlib.sha256(manifest).hexdigest() == VALVE["manifest"] and
            hashlib.sha256(args.loader.read_bytes()).hexdigest() == VALVE["loader"],
            "unexpected Valve manifest or loader bytes")
    profile = document(settings.read_bytes())
    steam = profile["steamvr"]
    driver_settings = profile["driver_unityvrtest"]
    require(steam["forcedDriver"] == "unityvrtest" and steam["activateMultipleDrivers"] is False and
            steam["enableHomeApp"] is False and steam["neverKillProcesses"] is True and
            driver_settings["privatePoseCommand"] is True and driver_settings["simulateHands"] is True,
            "expected private compound simulator profile")
    observed = document(args.inventory.read_bytes())
    require(observed["serverPid"] > 0 and observed["runtime"] == str(MANIFEST.parent) and
            observed["config"] == str(settings.parent) and observed["loadedDrivers"] == ["unityvrtest"] and
            observed["driverPath"] == str(args.driver / "bin/win64/driver_unityvrtest.dll") and
            observed["serial"] == "unityvr-diagnostic-simulated-hmd-001" and observed["gracefulExit"] is False,
            "unexpected GPU-owner original simulator inventory")
    require(all(not (settings.parent / name).exists() for name in ("pose.txt", "hands.txt")),
            "stale simulator commands")
    env = staged_environment(os.environ, args.scope, registry.read_bytes(), manifest, args.driver)
    args.audit.mkdir()
    local, temp = args.audit / "local", args.audit / "temp"
    local.mkdir()
    temp.mkdir()
    env.update(LOCALAPPDATA=str(local), APPDATA=str(local), TMP=str(temp), TEMP=str(temp))
    command = [
        str(args.player), "-force-" + args.graphics_api, "-screen-fullscreen", "0", "-screen-width", "640",
        "-screen-height", "480", "-logFile", str(args.audit / "player.log"),
        "-ugevr-steamxr-compound", str(args.loader),
    ]
    child = subprocess.Popen(command, cwd=args.player.parent, env=env)
    try:
        status = child.wait(timeout=45)
    finally:
        if child.poll() is None:
            child.terminate()
            child.wait(timeout=5)
    metrics = args.audit / "metrics.json"
    if status == 0 and metrics.is_file():
        receipt = json.loads(metrics.read_text(encoding="utf-8"))
        log = args.audit / "player.log"
        ordinary(log)
        with log.open("rb") as stream:
            raw = stream.read(LOG_LIMIT + 1)
        require(len(raw) <= LOG_LIMIT, "player log exceeds compound bound")
        passed = component_passed(receipt, raw.decode("utf-8-sig", errors="replace"))
        if passed and args.pipeline:
            receipt = (replay_d3d12(raw, args.pipeline, allow_pipelined=args.allow_pipelined_transfers)
                       if args.graphics_api == "d3d12" else replay(raw, args.pipeline))
            with (args.audit / "compound-metrics.json").open("x", encoding="utf-8") as stream:
                json.dump(receipt, stream, sort_keys=True)
                stream.flush()
                os.fsync(stream.fileno())
        print(json.dumps({"componentPassed": passed, "matrixQualified": False, "metrics": receipt}))
        return 0 if passed else 2
    return status or 2


if __name__ == "__main__":
    raise SystemExit(main())
