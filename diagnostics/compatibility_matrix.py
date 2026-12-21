"""Replay packaged controlled players and inventory the 24 S2 combinations."""
import argparse
import itertools
import json
import re
import subprocess
from pathlib import Path, PureWindowsPath

import yaml

from . import il2cpp_openvr_stack_evidence
from .injected_stack import verify
from .stack_inventory_proof import verify as verify_inventory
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
    launch_bytes = (base / "launch.yaml").read_bytes()
    launch = yaml.safe_load(launch_bytes)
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
    shutdown = json.loads((base / "shutdown.json").read_bytes())
    require(result["restored"] is True and result["runtimeStopped"] is True
            and stop["state"] == "stopped" and stop["process_alive"] == "false"
            and stop["cleanup_complete"] == stop["deployment_restored"] == "true"
            and stop["exit_code"] == "0" and shutdown["GracefulExit"] is True,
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
    qualified, reason = verify_inventory(base, launch, launch_bytes, shutdown)
    return dict(simulatorOnlyQualified=qualified, simulatorOnlyReason=reason,
                run=base.name, pipeline="URP" if urp else "HDRP" if hd else "Built-in",
                unity=version, playerSha256=receipt["executable_sha256"],
                adapterInputsSha256=receipt["adapter_inputs_sha256"], package=identity,
                overlay=overlay, temporal=temporal, poseWait=wait,
                pairs=metrics["pairs"], maxHorizontalErrorPx=metrics["maxHorizontalErrorPx"],
                teardownDiagnostic=bool(status["last_error"]))


CELL = {
    "backend": ("Mono", "IL2CPP"),
    "pipeline": ("Built-in", "URP", "HDRP"),
    "runtime": ("OpenVR", "OpenXR"),
    "graphics": ("D3D11", "D3D12"),
}
OPTIONS = ("overlay", "temporal", "poseWait")
HASHES = ("playerSha256", "adapterInputsSha256")


class _CandidateLoader(yaml.SafeLoader):
    def construct_mapping(self, node, deep=False):
        result = {}
        for key, value in self.construct_pairs(node, deep=deep):
            require(isinstance(key, str) and key not in result, "Duplicate or non-string candidate field")
            result[key] = value
        return result


def read_candidate(path):
    candidate = yaml.load(path.read_bytes(), Loader=_CandidateLoader)
    require(candidate is not None, "Empty stack candidate")
    return candidate


def _validate_candidate(candidate):
    require(isinstance(candidate, dict) and
            set(candidate) == {*CELL, *OPTIONS, *HASHES, "unity", "package"},
            "Expected exact stack candidate fields")
    for key, choices in CELL.items():
        require(candidate[key] in choices, f"Unknown candidate {key}")
    require(isinstance(candidate["unity"], str) and candidate["unity"].strip()
            and all(type(candidate[k]) is bool for k in OPTIONS)
            and (not candidate["overlay"] or candidate["pipeline"] == "URP"),
            "Invalid candidate Unity version or stack options")
    package = candidate["package"]
    required = {"sourceRevision", "sourceDirty", "manifestSha256", "payloadFiles"}
    require(isinstance(package, dict) and set(package) in (required, required | {"archiveSha256"})
            and isinstance(package["sourceRevision"], str) and re.fullmatch("[0-9a-f]{40}", package["sourceRevision"])
            and type(package["sourceDirty"]) is bool
            and type(package["payloadFiles"]) is int and package["payloadFiles"] > 0,
            "Invalid candidate package identity")
    for obj, keys in ((candidate, HASHES), (package, ("manifestSha256", "archiveSha256"))):
        for key in keys:
            if key in obj:
                require(isinstance(obj[key], str) and re.fullmatch("[0-9a-f]{64}", obj[key]),
                        f"Invalid candidate {key}")


def _revalidate(cells, candidate):
    package = candidate["package"]
    comparisons = []
    for cell in cells:
        changed = [k for k in CELL if candidate[k] != cell[k]]
        for row in cell["runs"]:
            reasons = changed + [k for k in ("unity", *HASHES, *OPTIONS) if candidate[k] != row[k]]
            reasons.extend(f"package.{k}" for k in sorted(package.keys() | row["package"].keys())
                           if package.get(k) != row["package"].get(k))
            comparisons.append(dict(run=row["run"], changedFields=reasons,
                                    state="invalidated" if reasons else "controlled-replay",
                                    simulatorOnlyQualified=not reasons and row.get("simulatorOnlyQualified") is True))
    state = "invalidated" if comparisons else "unverified"
    if any(item["state"] == "controlled-replay" for item in comparisons):
        state = "controlled-replay"
    return dict(candidate=candidate, state=state, comparisons=comparisons,
                simulatorOnlyQualified=any(item["simulatorOnlyQualified"] for item in comparisons))


def inventory(inputs, candidate=None, *, il2cpp_stacks=()):
    if candidate is not None:
        _validate_candidate(candidate)
    groups = {}
    seen = set()
    for base, package in inputs:
        require(base.name not in seen, "Duplicate stack run")
        seen.add(base.name)
        row = replay(base, package)
        groups.setdefault(("Mono", row["pipeline"], "OpenVR", "D3D11"), []).append(row)
    for pipeline, directory, digest in il2cpp_stacks:
        require(pipeline in CELL["pipeline"] and re.fullmatch("[0-9a-f]{64}", digest),
                "Expected pipeline and independent IL2CPP receipt SHA256")
        require(digest not in seen, "Duplicate IL2CPP receipt")
        seen.add(digest)
        result = il2cpp_openvr_stack_evidence.replay(
            Path(directory), receipt_sha256=digest, pipeline=pipeline)
        key = ("IL2CPP", pipeline, "OpenVR", "D3D11")
        require(tuple(result[k] for k in CELL) == key and result["simulatorOnlyQualified"] is True,
                "Unexpected IL2CPP replay route or qualification")
        groups.setdefault(key, []).append(dict(result, run=digest, receiptSha256=digest))
    cells = []
    for key in itertools.product(*CELL.values()):
        runs = groups.get(key, [])
        cells.append(dict(zip(CELL, key),
                          evidence="controlled-replay" if runs else "unverified", runs=runs,
                          simulatorOnlyQualified=any(r.get("simulatorOnlyQualified") is True for r in runs)))
    report = dict(scope="controlled stack replay only", cells=cells)
    if candidate is not None:
        # Packaged Injector candidates have no identity equivalent in the authored AOT fixture.
        report["revalidation"] = _revalidate([cell for cell in cells if cell["backend"] == "Mono"], candidate)
    return report


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--stack", nargs=2, type=Path, action="append", metavar=("RUN_DIR", "PACKAGE_DIR"))
    parser.add_argument("--il2cpp-stack", nargs=3, action="append", default=[],
                        metavar=("PIPELINE", "AUDIT_DIR", "RECEIPT_SHA256"),
                        help="Replay one authored D3D11 OpenVR run with its independently retained digest")
    parser.add_argument("--candidate", type=Path, help="Compare a local stack identity YAML or JSON file")
    args = parser.parse_args()
    if not args.stack and not args.il2cpp_stack and not args.candidate:
        parser.error("provide --stack, --il2cpp-stack or --candidate")
    try:
        candidate = read_candidate(args.candidate) if args.candidate else None
        print(json.dumps(inventory(args.stack or [], candidate, il2cpp_stacks=args.il2cpp_stack), indent=2))
    except (OSError, ValueError, TypeError, KeyError, subprocess.SubprocessError, yaml.YAMLError) as exc:
        parser.error(str(exc))
