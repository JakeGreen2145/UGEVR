"""Launch a SteamXR fixture in an existing, GPU-owner-controlled simulator scope."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import stat
import subprocess

from .steamxr_child_environment import MANIFEST, staged_environment
from .steamxr_evidence import VALVE, document, require


def ordinary(path, *, directory=False):
    require(path.is_absolute() and path.drive.casefold() == "x:" and ".." not in path.parts,
            "expected an absolute X fixture path")
    require(all(not part.lstat().st_file_attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT
                for part in (*path.parents, path)), "redirected fixture input")
    require(path.is_dir() if directory else path.is_file() and path.stat().st_nlink == 1,
            "unexpected fixture path type")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("scope", "driver", "player", "loader", "audit", "inventory"):
        parser.add_argument("--" + name, type=Path, required=True)
    args = parser.parse_args()
    for name in ("scope", "driver"):
        ordinary(getattr(args, name), directory=True)
    for name in ("player", "loader", "inventory"):
        ordinary(getattr(args, name))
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
        str(args.player), "-force-d3d11", "-screen-fullscreen", "0", "-screen-width", "640",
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
        print(json.dumps({"componentPassed": True, "matrixQualified": False, "metrics": receipt}))
    return status


if __name__ == "__main__":
    raise SystemExit(main())
