"""Bind a retained SteamVR inventory to the exact replayed stack player."""
import hashlib
import json
from pathlib import Path, PureWindowsPath
import re
import subprocess

from .support_bundle import read_local


CHECKER = Path(__file__).resolve().parents[1] / "scripts" / "Assert-SteamVRDriverInventory.ps1"
PROOF = "steamvr-inventory.json"
FIELDS = {"schema", "run_id", "profile", "session", "server_pid", "config", "runtime", "driver",
          "server_log", "server_log_sha256", "client_run_id", "player_pid", "launch_sha256"}


def unique_mapping(items):
    result = {}
    for key, value in items:
        if key in result:
            raise ValueError("Ambiguous inventory record")
        result[key] = value
    return result


def hex_digest(value):
    return isinstance(value, str) and re.fullmatch("[a-fA-F0-9]{64}", value)


def verify(base, launch, launch_bytes, stop, *, raw=None):
    """Return a public reason without exposing the proof's private paths."""
    try:
        if raw is None:
            raw = read_local(base, base / PROOF, 16384)
    except FileNotFoundError:
        return False, "No retained simulator-only inventory proof."
    except (OSError, ValueError):
        return False, "Could not read retained simulator-only inventory proof."

    try:
        proof = json.loads(raw, object_pairs_hook=unique_mapping)
        if (not isinstance(proof, dict) or set(proof) != FIELDS or type(proof["schema"]) is not int or
                proof["schema"] != 1 or proof["run_id"] != base.name or proof["profile"] != "canted" or
                proof["client_run_id"] != launch["run_id"] or type(proof["player_pid"]) is not int or
                proof["player_pid"] != int(launch["process_id"]) or
                proof["launch_sha256"] != hashlib.sha256(launch_bytes).hexdigest() or
                not hex_digest(proof["server_log_sha256"]) or type(proof["server_pid"]) is not int or
                not 0 < proof["server_pid"] <= 2147483647 or proof["server_pid"] == proof["player_pid"]):
            return False, "Inventory proof does not match the replayed launch."
        paths = [proof[key] for key in ("config", "runtime", "driver")]
        if not all(isinstance(value, str) and PureWindowsPath(value).is_absolute() for value in paths):
            return False, "Invalid inventory proof paths."
        config = Path(proof["config"])
        private = config.parent
        log = private / "logs" / "vrserver.txt"
        start = read_local(base, base / "start.log", 65536)
        encoding = "utf-16" if start.startswith((b"\xff\xfe", b"\xfe\xff")) else "utf-8-sig"
        prefix = "Isolated OpenVR settings for this shell and its children in "
        recorded = [line[len(prefix):] for line in start.decode(encoding).splitlines() if line.startswith(prefix)]
        if (recorded != [str(private)] or stop.get("ServerLog") != str(log) or
                proof["server_log"] != str(log) or proof["session"] != private.name or
                not re.fullmatch("openvr-[a-f0-9]{32}", private.name) or config.name != "config"):
            return False, "Inventory proof does not match the retained server session."
        data = read_local(private, log, 64 * 1024 * 1024)
        if hashlib.sha256(data).hexdigest() != proof["server_log_sha256"].lower():
            return False, "Retained server log digest differs from proof."
        pid = proof["player_pid"]
        prefix = (r"^[A-Za-z]{3} [A-Za-z]{3} [ 0-9]\d \d{4} \d{2}:\d{2}:\d{2}\.\d{3}"
                  rf" \[Info\] - AppInfoManager\.ProcessConnected BEGIN {pid} ")
        text = data.decode("utf-8")
        connections = list(re.finditer(prefix + r"(.*)$", text, re.MULTILINE))
        active = text.find(" [Info] - Active HMD set to unityvrtest.unityvr-diagnostic-simulated-hmd-001")
        exit_record = text.rfind(" [Info] - [vrserver] Graceful exit")
        if (len(connections) != 1 or not 0 <= active < connections[0].start() < exit_record or
                connections[0][1].rstrip("\r") != launch["executable"] + " 1 system.generated.stack.exe"):
            return False, "Server log lacks an unambiguous connection for the replayed player."
        result = subprocess.run(
            ["powershell.exe", "-NoProfile", "-NonInteractive", "-File", str(CHECKER),
             "-Log", str(log), "-ServerPid", str(proof["server_pid"]), "-Config", proof["config"],
             "-Runtime", proof["runtime"], "-Driver", proof["driver"],
             "-RequireExit", "-ExpectedSha256", proof["server_log_sha256"]],
            stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
            timeout=60, check=False)
        if result.returncode == 0:
            return True, "Complete simulator-only inventory verified for the replayed player."
        return False, "Completed server log failed the simulator-only inventory check."
    except (OSError, ValueError, TypeError, KeyError, AttributeError, subprocess.SubprocessError):
        return False, "Simulator-only inventory proof is invalid or unavailable."
