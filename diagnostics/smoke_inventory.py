"""Bind the private server inventory to the controller's actual smoke player."""
import hashlib
import json
from pathlib import Path
import re
import subprocess
import sys

import yaml

if __package__:
    from .support_bundle import load_report, read_local, session_records
    from .smoke_evidence import headset_identity
else:
    from support_bundle import load_report, read_local, session_records
    from smoke_evidence import headset_identity


def verify_player(root, run, log, digest, offset):
    folder = root / run / "session"
    launch = yaml.safe_load(read_local(root, folder / "receipt.yaml"))
    game = Path(launch["executable"]).stem
    if game not in ("Firewatch", "OuterWilds") or Path(launch["executable"]) != root/run/game/(game+".exe"):
        raise ValueError("Wrong staged player executable")
    launch, status = session_records(root, run, {"scenario": game})
    stop = yaml.safe_load(read_local(root, folder / "stop.txt"))
    if not (launch["state"] == "active" and launch["owned_process"] == "true"
            and all(launch[k] and launch[k] == stop[k] for k in
                    ("run_id", "process_id", "process_start_utc_ticks", "executable", "executable_sha256"))
            and stop["state"] == "stopped" and stop["process_alive"] == "false" and not stop["last_error"]
            and stop["owned_process"] == stop["cleanup_complete"] == stop["deployment_restored"] == "true"):
        raise ValueError("Invalid controller ownership or stop")
    raw = read_local(root, log, 64 * 1024 * 1024)
    if hashlib.sha256(raw).hexdigest() != digest:
        raise ValueError("Completed server log changed")
    scenes = [line for line in raw.decode("utf8").splitlines()
              if "New Connect message from" in line and "(VRApplication_Scene)" in line]
    marker = f" [Info] - New Connect message from {launch['executable']} (VRApplication_Scene) (Args: "
    pattern = (r"[A-Za-z]{3} [A-Za-z]{3} [ 0-9]\d \d{4} \d{2}:\d{2}:\d{2}\.\d{3}"
               + re.escape(marker) + r".*\) " + str(status["process_id"]) + r" *")
    if (len(scenes) != 1 or not re.fullmatch(pattern, scenes[0]) or
            scenes[0].encode() not in raw[offset:]):
        raise ValueError("Expected the owned player connection after admission")


def driver_isolation(root, run, profile):
    """Rebuild the proof using trusted checker code. No historical retrofit."""
    root = Path(root).absolute()
    report = load_report(root, run)
    if "driverIsolation" not in report or "inventorySha256" not in report:
        markers = {"inventoryRequired", "inventoryFailure", "driverIsolation", "inventorySha256"}
        artifacts = {"driver-admission.json", "driver-check.json", "steamvr-inventory.json"}
        if markers.isdisjoint(report) and not any(p.name.lower() in artifacts for p in (root/run).iterdir()):
            return None
        raise ValueError("Missing required smoke inventory proof")
    headset = headset_identity(report)
    digest = report.get("inventorySha256")
    if (profile != (headset["profile"] if headset else "canted")
            or report.get("runtimeStopped") is not True or report.get("inventoryFailure")
            or not isinstance(digest, str) or not re.fullmatch("[0-9a-f]{64}", digest)):
        raise ValueError("Missing or mismatched smoke inventory")
    session_records(root, run, report)
    script = Path(__file__).resolve().parents[1] / "scripts/SmokeDriverInventory.ps1"
    try:
        audit = subprocess.run(["powershell.exe", "-NoProfile", "-File", script, "-Phase", "Replay",
                                "-RunDirectory", root/run, "-Headset", profile, "-ExpectedHash", digest],
                               capture_output=True, timeout=30, check=True)
    except (subprocess.CalledProcessError, subprocess.TimeoutExpired) as exc:
        raise ValueError("Private server inventory replay failed") from exc
    isolation = json.loads(audit.stdout)
    if (isolation != report["driverIsolation"] or isolation["run_id"] != run or isolation["profile"] != profile
            or type(report["driverIsolation"]["server_pid"]) is not int):
        raise ValueError("Server inventory differs from retained report")
    return isolation


if __name__ == "__main__":
    folder, log, digest, offset = sys.argv[1:]
    verify_player(Path(folder).parent, Path(folder).name, Path(log), digest, int(offset))
