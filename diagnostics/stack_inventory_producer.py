"""Stack-specific admission and publication of a completed inventory receipt."""
import hashlib
import json
from pathlib import Path
import re
import subprocess
import sys

import yaml

from .run_smoke import ROOT
from .smoke_scenarios import require
from .stack_inventory_proof import PROOF, hex_digest, unique_mapping, verify
from .support_bundle import read_local


def check_admission(base, admission_hash):
    require(hex_digest(admission_hash), "Expected a verified stack admission hash")
    helper = ROOT / "scripts" / "SmokeDriverInventory.ps1"
    subprocess.run(["powershell.exe", "-NoProfile", "-NonInteractive", "-File", str(helper),
                    "-RunDirectory", str(base), "-Headset", "canted", "-Phase", "Check",
                    "-ExpectedHash", admission_hash], stdin=subprocess.DEVNULL, check=True)


def publish(base):
    result = json.loads(read_local(base, base / "result.json"), object_pairs_hook=unique_mapping)
    shutdown = json.loads(read_local(base, base / "shutdown.json"), object_pairs_hook=unique_mapping)
    require(result["run"] == base.name and result["restored"] is True and shutdown["GracefulExit"] is True,
            "Expected the exact restored stack run and graceful server shutdown")
    launch_bytes = read_local(base, base / "launch.yaml")
    require(launch_bytes == read_local(base, base / "session" / "receipt.yaml"),
            "Stack launch and retained receipt differ")
    launch = yaml.safe_load(launch_bytes)
    completed = json.loads(read_local(base, base / "stack-completed-inventory.json"),
                           object_pairs_hook=unique_mapping)
    proof = dict(completed["driverIsolation"], schema=1, client_run_id=launch["run_id"],
                 player_pid=int(launch["process_id"]), launch_sha256=hashlib.sha256(launch_bytes).hexdigest())
    raw = json.dumps(proof).encode("utf-8")
    valid, reason = verify(base, launch, launch_bytes, shutdown, raw=raw)
    require(valid, reason)
    with (base / PROOF).open("xb") as stream:
        stream.write(raw)


if __name__ == "__main__":
    if len(sys.argv) != 2 or not re.fullmatch(r"unity-stack-[a-f0-9]{32}", sys.argv[1]):
        raise SystemExit("Expected one completed stack run name")
    publish(Path(ROOT) / "evidence" / sys.argv[1])
