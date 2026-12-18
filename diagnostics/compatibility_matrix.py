"""Replay packaged controlled players and inventory the 24 S2 combinations."""
import argparse
import itertools
import json
import re
from pathlib import Path, PureWindowsPath

import yaml

from .injected_stack import verify
from .run_smoke import package_identity, verify_restored_payload
from .smoke_scenarios import require


TEARDOWN_WARNING = ("Process teardown: queued native work and GPU completion cannot be acknowledged "
                    "after the final engine callback.")


def replay(base, package):
    """Accept only the Mono/D3D11/OpenVR stack fixture. Never infer other routes."""
    result = json.loads((base / "result.json").read_bytes())
    require(re.fullmatch("unity-stack-[0-9a-f]{32}", base.name) and result["run"] == base.name,
            "Wrong stack run")
    identity, payload = package_identity(package)
    require(identity == result["package"] and identity["sourceDirty"] is False, "Package mismatch or dirty build")
    folder = base / "session"
    launch = yaml.safe_load((base / "launch.yaml").read_bytes())
    stop = yaml.safe_load((base / "stop.yaml").read_bytes())
    receipt = yaml.safe_load((folder / "receipt.yaml").read_bytes())
    status = yaml.safe_load((folder / "injector-status.yaml").read_bytes())
    pid = status["process_id"]
    require(type(pid) is int and pid > 0 and status["run_id"] and all(
        row["run_id"] == status["run_id"] and str(row["process_id"]) == str(pid)
        for row in (launch, receipt, stop)), "Session mismatch")
    exe = PureWindowsPath(launch["executable"])
    require(launch["state"] == "active" and launch["executable"] == receipt["executable"]
            and exe.parts[-3:] == (base.name, "Player", "Stack.exe"), "Unexpected stack player")
    require(result["restored"] is True and result["runtimeStopped"] is True
            and stop["state"] == "stopped" and stop["process_alive"] == "false"
            and stop["cleanup_complete"] == stop["deployment_restored"] == "true"
            and stop["exit_code"] == "0" and json.loads((base / "shutdown.json").read_bytes())["GracefulExit"] is True,
            "Incomplete shutdown")
    require(status["engine_callback_state"] == "stopped" and status["runtime_ready"] is False
            and status["rendering_active"] is False and status["last_error"] in ("", TEARDOWN_WARNING),
            "Unresolved injector status")
    require(all(re.fullmatch("[0-9a-f]{64}", receipt[k])
                for k in ("executable_sha256", "adapter_inputs_sha256")), "Missing player identity")
    verify_restored_payload(folder, launch, payload)
    for i in range(3):
        probe = json.loads((folder / f"probe-stack-{i}.json").read_bytes())
        require(probe["valid"] is True and probe["connected"] is True
                and probe["focusProcess"] == probe["lastRenderer"] == pid
                and probe["serial"] == "unityvr-diagnostic-simulated-hmd-001", "Unexpected simulated renderer")

    log = (base / "player.log").read_text(encoding="utf-8", errors="replace")
    version = receipt["unity_version"]
    require(receipt["runtime"] == status["runtime"] == "openvr" and status["unity_version"] == version
            and f"Initialize engine version: {version} (" in log
            and f"Mono path[0] = '{exe.parent.as_posix()}/Stack_Data/Managed'" in log
            and re.search(r"^Direct3D:\s+Version:\s+Direct3D 11\.", log, re.M), "Unconfirmed engine or graphics route")
    flags = [result.get(name, False) for name in ("universal", "overlay", "highDefinition", "temporal")]
    urp, overlay, hd, temporal = flags
    wait = result.get("requireWait", "poseWaitAtLastCapture" in result["metrics"])
    require(all(type(flag) is bool for flag in [*flags, wait]) and not (urp and hd)
            and (not overlay or urp), "Invalid pipeline flags")
    metrics = verify(folder, log, urp, overlay, hd, temporal, require_wait=wait)
    return dict(run=base.name, pipeline="URP" if urp else "HDRP" if hd else "Built-in",
                unity=version, playerSha256=receipt["executable_sha256"],
                adapterInputsSha256=receipt["adapter_inputs_sha256"], package=identity,
                overlay=overlay, temporal=temporal, poseWait=wait,
                pairs=metrics["pairs"], maxHorizontalErrorPx=metrics["maxHorizontalErrorPx"],
                teardownDiagnostic=bool(status["last_error"]))


def inventory(inputs):
    rows = []
    seen = set()
    for base, package in inputs:
        require(base.name not in seen, "Duplicate stack run")
        seen.add(base.name)
        rows.append(replay(base, package))
    cells = []
    for backend, pipeline, runtime, api in itertools.product(
            ("Mono", "IL2CPP"), ("Built-in", "URP", "HDRP"), ("OpenVR", "OpenXR"), ("D3D11", "D3D12")):
        runs = [row for row in rows if row["pipeline"] == pipeline and
                (backend, runtime, api) == ("Mono", "OpenVR", "D3D11")]
        cells.append(dict(backend=backend, pipeline=pipeline, runtime=runtime, graphics=api,
                          evidence="controlled-replay" if runs else "unverified", runs=runs))
    return dict(scope="controlled stack replay only", cells=cells)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--stack", nargs=2, type=Path, action="append", required=True, metavar=("RUN_DIR", "PACKAGE_DIR"))
    args = parser.parse_args()
    try:
        print(json.dumps(inventory(args.stack), indent=2))
    except (OSError, ValueError, TypeError, KeyError, yaml.YAMLError) as exc:
        parser.error(str(exc))
