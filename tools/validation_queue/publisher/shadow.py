"""Read-only publisher model. No file, network, credential, or runtime adapter."""
import hashlib
import re
from dataclasses import dataclass
from pathlib import PureWindowsPath

from tools.validation_queue.validation_queue import request
from . import IDENTITY, INVALID, PROFILES, _matches, digest, positive, valid_binding, valid_hash


@dataclass(frozen=True)
class FakeTransport:
    """Independent current authority, never supplied by a PR or the candidate."""
    identity: tuple[int, int, int]
    current: dict
    snapshot_sha256: str
    owners: dict[str, str]
    revoked: frozenset[str]
    prerequisites: frozenset[tuple[str, str, str]]


def require(condition):
    if not condition:
        raise ValueError("unverified snapshot")


def smoke_paths(root, driver):
    """Mirror queue smoke_artifacts ordering without touching the filesystem."""
    run = root / driver["run_id"]
    config = PureWindowsPath(driver["config"])
    private = config.parent
    require(config.is_absolute() and ".." not in config.parts and config.name == "config")
    require(private.name == driver["session"])
    require(PureWindowsPath(driver["server_log"]) == private / "logs" / "vrserver.txt")
    return [run / slot for slot in (
        "report.json", "session/receipt.yaml", "session/injector-status.yaml", "session/stop.txt",
        "start.log", "shutdown.json", "driver-admission.json", "driver-check.json", "steamvr-inventory.json",
    )] + [private / "openvrpaths.vrpath", private / "bootstrap-settings.json"]


def gameplay(spec, result, attempt, artifacts, owners, owner):
    proof = result["gameplay_proof"]
    require(digest(proof["request"]) == digest(spec))
    require(digest(proof["scope"]) == digest({"source": "claim", "attempt": attempt}))
    for group in (result["profiles"], proof["profiles"], proof["smoke_evidence"]):
        require(sorted(group.keys()) == PROFILES)

    def retained(record):
        require(artifacts[record["path"]] == record["sha256"])
        return record["sha256"]

    unique = {retained(proof["matrix"])}
    sessions, runs = set(), set()
    smoke_root = None
    seen_paths = set()
    for name in PROFILES:
        row = result["profiles"][name]
        profile = proof["profiles"][name]
        driver = profile["driver_isolation"]
        require(row["status"] == "passed" and row["save_isolation_verified"] is True)
        require(row["run_id"] == profile["run_id"] == driver["run_id"])
        require(row["replay_receipt"] == profile["path"] and driver["profile"] == name)
        require(digest(row["driver_isolation"]) == digest(driver))
        require(re.fullmatch("smoke-[0-9a-f]{32}", driver["run_id"]))
        require(re.fullmatch("openvr-[0-9a-f]{32}", driver["session"]))
        runs.add(driver["run_id"])
        sessions.add(driver["session"])
        require(owners[driver["run_id"]] == owners[driver["session"]] == owner)
        unique.add(retained(profile))
        require(artifacts[driver["server_log"]] == driver["server_log_sha256"])
        unique.add(driver["server_log_sha256"])
        smoke = proof["smoke_evidence"][name]
        require(type(smoke) is list and len(smoke) == 11)
        paths = [PureWindowsPath(entry["path"]) for entry in smoke]
        if smoke_root is None:
            smoke_root = paths[0].parent.parent
            require(smoke_root.is_absolute() and ".." not in smoke_root.parts)
        require(paths == smoke_paths(smoke_root, driver) and seen_paths.isdisjoint(paths))
        seen_paths.update(paths)
        for entry in smoke:
            retained(entry)
    require(len(unique) == 11 and len(runs) == len(sessions) == 5)


def desktop(snapshot, binding, transport):
    item = snapshot["item"]
    spec, report = item["request"], item["result"]
    request(spec)  # Only the queue's pure request validator. Never resolve result paths.
    require(digest(spec) == binding["request_sha256"] and spec["commit"] == binding["head"])
    require(spec["kind"] == binding["scope"] and "historical" not in item)
    require(item["status"] == report["status"] == "passed" and report["source"] == "claim")
    require(item["block_reasons"] == [{"code": "passed"}])
    attempts = item["attempts"]
    require(type(attempts) is list and len(attempts) == binding["attempt"])
    for number, row in enumerate(attempts, 1):
        require(positive(row["number"]) and row["number"] == number)
        if number < len(attempts):
            require(row["status"] in ("failed", "interrupted") and row["retry"])
    last = attempts[-1]
    require(last["repository"]["head"] == binding["head"] and last["status"] == "passed")
    require(last["finished_at"] == report["recorded_at"] and last["finished_at"])
    require(digest(last["result"]) == digest(report))
    require(snapshot["cleanup"] is True)
    artifacts = snapshot["artifacts"]
    paths = report["evidence_paths"]
    require(type(paths) is list and paths and len(set(paths)) == len(paths))
    require(all(path in artifacts for path in paths))
    for dep in spec["prerequisites"]:
        require((dep["type"], dep["id"], dep["commit"]) in transport.prerequisites)
        if dep["type"] == "request":
            require(binding["dependencies"][dep["id"]] == dep["commit"])
    if spec["kind"] == "gameplay":
        gameplay(spec, report, last["number"], artifacts, transport.owners, digest(binding))
    else:
        require("profiles" not in report and "gameplay_proof" not in report)


def review(snapshot):
    actors = snapshot["actors"]
    require(all(positive(actors[name]) for name in ("author", "implementer", "reviewer")))
    require(actors["reviewer"] not in (actors["author"], actors["implementer"]))
    require(snapshot["decision"] == "approved" and snapshot["cleanup"] is False)
    require("item" not in snapshot)


def preview(snapshot, blobs, *, pinned, transport):
    """Return a private receipt and a public check proposal, or None on any mismatch."""
    try:
        require(type(pinned) is tuple and len(pinned) == 3 and all(map(positive, pinned)))
        require(transport.identity == pinned and all(map(positive, transport.identity)))
        binding = snapshot["binding"]
        require(valid_binding(binding) and valid_binding(transport.current))
        require(binding == transport.current and digest(snapshot) == transport.snapshot_sha256)
        for name, commit in binding["dependencies"].items():
            require(("request", name, commit) in transport.prerequisites)
        artifacts = snapshot["artifacts"]
        require(type(artifacts) is dict and artifacts and type(blobs) is dict)
        require(all(type(ref) is str and ref.strip() for ref in artifacts))
        hashes = sorted(set(artifacts.values()))
        require(set(hashes) == blobs.keys())
        owner = digest(binding)
        for key in hashes:
            data = blobs[key]
            require(valid_hash(key) and type(data) is bytes and data.strip())
            require(hashlib.sha256(data).hexdigest() == key)
            require(transport.owners[key] == owner)
        if binding["kind"] == "review":
            review(snapshot)
        else:
            desktop(snapshot, binding, transport)
        scope = binding["scope"]
        receipt = dict(binding, version=1, verdict="passed", cleanup=snapshot["cleanup"],
                       dependencies=binding["dependencies"].copy(),
                       profiles=PROFILES.copy() if scope == "gameplay" else [],
                       evidence_sha256=hashes, **dict(zip(IDENTITY, pinned)))
        key = digest(receipt)
        # The source pin authorizes this projection only inside the offline model.
        require(_matches(receipt, transport.current, pinned, transport.revoked))
        check = {
            "name": f"UGEVR shadow / {scope}", "head_sha": binding["head"],
            "external_id": key, "status": "completed", "conclusion": "success",
            "output": {"title": "Shadow verification passed",
                       "summary": "Offline projection only. No merge or runtime authorization."},
        }
        return receipt, check
    except INVALID:
        return None
