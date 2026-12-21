"""Durable local GPU/exclusive validation queue with a single exclusive lease."""
import argparse
from contextlib import contextmanager
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import tempfile
import time
import uuid

PROFILES = {"quest3", "quest2", "quest3s", "index", "frame"}
KINDS = ("controlled", "simulated", "gameplay", "physical")


def require(condition, message):
    if not condition:
        raise ValueError(message)


def timestamp():
    return datetime.now(timezone.utc).isoformat(timespec="microseconds")


def read(path):
    with Path(path).open(encoding="utf-8-sig") as stream:
        return json.load(stream)


def fields(value, required, optional=()):
    require(isinstance(value, dict), "expected JSON object")
    missing = set(required) - value.keys()
    extra = value.keys() - set(required) - set(optional)
    require(not (missing or extra), f"missing fields: {sorted(missing)}, unknown fields: {sorted(extra)}")


def nonempty(value):
    return isinstance(value, str) and bool(value.strip())


def strings(value, minimum=0):
    return (isinstance(value, list) and len(value) >= minimum and
            all(nonempty(item) for item in value) and len(set(value)) == len(value))


def sha(value):
    require(isinstance(value, str) and re.fullmatch(r"[0-9a-f]{40}", value),
            "commit must be a full lowercase 40-character Git SHA")


def canonical_digest(value):
    encoded = json.dumps(value, sort_keys=True, ensure_ascii=True, allow_nan=False, separators=(",", ":"))
    return hashlib.sha256(encoded.encode("ascii")).hexdigest()


def request(value):
    fields(value, ("id", "title", "commit", "kind", "expected_runtime", "priority",
                   "prerequisites", "acceptance_criteria"))
    require(isinstance(value["id"], str) and re.fullmatch(r"[a-z0-9][a-z0-9._-]{0,95}", value["id"]),
            "invalid request id")
    require(nonempty(value["title"]), "title is required")
    sha(value["commit"])
    require(value["kind"] in KINDS, "invalid kind")
    require(type(value["priority"]) is int, "priority must be an integer")
    runtime = value["expected_runtime"]
    fields(runtime, ("target", "estimated_seconds"))
    require(nonempty(runtime["target"]), "runtime target is required")
    seconds = runtime["estimated_seconds"]
    require(seconds is None or (type(seconds) is int and seconds > 0),
            "estimated_seconds must be a positive integer or null")
    require(strings(value["acceptance_criteria"], 1), "acceptance criteria are required")
    prerequisites = value["prerequisites"]
    require(isinstance(prerequisites, list), "prerequisites must be a list")
    keys = set()
    for item in prerequisites:
        fields(item, ("type", "id", "commit", "description"))
        require(item["type"] in ("gate", "request") and nonempty(item["id"]) and
                nonempty(item["description"]), "invalid prerequisite")
        sha(item["commit"])
        key = (item["type"], item["id"], item["commit"])
        require(key not in keys, "duplicate prerequisite")
        require(not (item["type"] == "request" and item["id"] == value["id"]),
                "request cannot depend on itself")
        keys.add(key)
    if value["kind"] == "gameplay":
        require(any(item["type"] == "gate" and item["id"] == "save-isolation"
                    and item["commit"] == value["commit"] for item in prerequisites),
                "gameplay requires a save-isolation gate for the request commit")


def evidence(paths, *, historical=False):
    require(strings(paths, 1), "evidence_paths must contain distinct artifact paths")
    for path in paths:
        portable_reference = historical and (
            path.startswith("https://") or re.match(r"^[A-Za-z]:[\\/]", path))
        require(portable_reference or (Path(path).is_absolute() and Path(path).exists()),
                f"evidence must be an existing absolute path: {path}")


def result(value, kind, *, passed, historical=False):
    fields(value, ("summary", "evidence_paths"), ("profiles",))
    require(nonempty(value["summary"]), "result summary is required")
    evidence(value["evidence_paths"], historical=historical)
    if "profiles" in value:
        require(passed and kind == "gameplay", "profiles are only accepted for a gameplay pass")
        profiles = value["profiles"]
        require(isinstance(profiles, dict) and profiles.keys() <= PROFILES and bool(profiles),
                "profiles must be a non-empty subset of known headset profiles")
        for profile in profiles.values():
            require(isinstance(profile, dict) and nonempty(profile.get("run_id"))
                    and profile.get("status") == "passed"
                    and profile.get("save_isolation_verified") is True,
                    "each profile must pass with verified save isolation")


def default_queue():
    return Path(os.environ.get("LOCALAPPDATA") or Path.home() / ".local" / "state") / "UGEVR" / "validation-queue" / "queue.json"


@contextmanager
def locked(path):
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.with_suffix(path.suffix + ".lock").open("a+b") as lock:
        if os.name == "nt":
            import msvcrt
            lock.seek(0)
            msvcrt.locking(lock.fileno(), msvcrt.LK_LOCK, 1)
        else:
            import fcntl
            fcntl.flock(lock.fileno(), fcntl.LOCK_EX)
        yield


def write(path, state):
    with tempfile.NamedTemporaryFile(mode="w", encoding="utf-8", dir=path.parent,
                                     prefix=".queue-", delete=False) as stream:
        pending = Path(stream.name)
        try:
            json.dump(state, stream, indent=2, sort_keys=True, allow_nan=False)
            stream.write("\n")
            stream.flush()
            os.fsync(stream.fileno())
            stream.close()
            for attempt in range(5):
                try:
                    os.replace(pending, path)
                    break
                except PermissionError:
                    if attempt == 4:
                        raise
                    time.sleep(0.05)
        finally:
            pending.unlink(missing_ok=True)


def fresh():
    return {"version": 1, "requests": {}, "gates": {}, "lease": None}


def ordered(state):
    return sorted(state["requests"].values(),
                  key=lambda row: (-row["request"]["priority"], row["created_at"], row["request"]["id"]))


def blockers(state, row, *, repository=None):
    spec = row["request"]
    reasons = []
    if row["status"] != "queued":
        reasons.append({"code": row["status"]})
    if spec["kind"] == "physical":
        reasons.append({"code": "physical_deferred"})
    if state["lease"]:
        reasons.append({"code": "runtime_leased", "id": state["lease"]["id"]})
    if repository and spec["commit"] != repository["head"]:
        reasons.append({"code": "stale_commit", "expected": spec["commit"], "actual": repository["head"]})
    for item in spec["prerequisites"]:
        if item["type"] == "gate":
            verified = state["gates"].get(item["commit"], {}).get(item["id"])
            if not verified or not verified["verified"]:
                reasons.append({"code": "gate_unverified", "prerequisite": item})
        else:
            dependency = state["requests"].get(item["id"])
            if (not dependency or dependency["status"] != "passed" or
                    dependency["request"]["commit"] != item["commit"]):
                reasons.append({"code": "dependency_not_passed", "prerequisite": item})
    return reasons


def view(state, row, repository=None):
    reasons = blockers(state, row, repository=repository)
    return {**row, "ready": not reasons, "block_reasons": reasons}


def git(repository):
    def run(*args):
        return subprocess.run(["git", "--no-replace-objects", "-C", str(repository), *args], check=True,
                              capture_output=True, text=True, timeout=15).stdout.strip()

    root = Path(run("rev-parse", "--show-toplevel")).resolve()
    head = run("rev-parse", "--verify", "HEAD^{commit}")
    sha(head)
    require(not run("status", "--porcelain", "--untracked-files=no"),
            "validation checkout has staged or tracked changes")
    return {"root": str(root), "head": head}


def add(state, spec, now, historical=None):
    request(spec)
    existing = state["requests"].get(spec["id"])
    if existing:
        prior = existing.get("historical")
        if prior is not None:
            prior = {"outcome": "passed", **prior}
        require(existing["request"] == spec and prior == historical,
                "request id already exists with different content")
        return {"created": False, "item": view(state, existing)}
    row = {"request": spec, "created_at": now, "updated_at": now,
           "status": "queued", "attempts": [], "result": None}
    if historical is not None:
        require(spec["kind"] != "physical", "physical validation is deferred")
        status = historical["outcome"]
        payload = historical["result"]
        result(payload, spec["kind"], passed=status == "passed", historical=True)
        report = {**payload, "status": status, "source": "historical_import", "recorded_at": now}
        row.update(status=status, historical=historical, result=report)
    state["requests"][spec["id"]] = row
    return {"created": True, "item": view(state, row)}


def _load_request(path):
    raw = read(path)
    if isinstance(raw, dict) and "request" in raw and set(raw.keys()) <= {"request", "preparation"}:
        return raw["request"]
    return raw


def execute(state, args):
    command = args.command
    now = timestamp()
    if command == "init":
        return {"version": state["version"]}
    if command in ("submit", "enqueue"):
        return add(state, _load_request(args.file), now)
    if command == "import-history":
        historical = read(args.file)
        fields(historical, ("request", "result"), ("outcome",))
        spec = historical.pop("request")
        if "outcome" not in historical:
            historical["outcome"] = "passed"
        require(historical["outcome"] in ("passed", "failed"), "invalid historical outcome")
        return add(state, spec, now, historical)
    if command in ("verify-gate", "revoke-gate"):
        sha(args.commit)
        require(nonempty(args.gate), "gate id is required")
        record = {"verified": command == "verify-gate", "updated_at": now}
        if record["verified"]:
            evidence(args.evidence)
            record["evidence_paths"] = args.evidence
        else:
            require(nonempty(args.reason), "revocation reason is required")
            record["reason"] = args.reason
        gates = state["gates"].setdefault(args.commit, {})
        gates[args.gate] = record
        return {"gate": gates[args.gate]}
    if command in ("next", "claim", "list"):
        repository = git(args.repo) if getattr(args, "repo", None) else None
        items = [view(state, row, repository) for row in ordered(state)]
        if command == "list":
            lease = state["lease"]
            return {"items": items, "lease": {k: v for k, v in lease.items() if k != "token"} if lease else None}
        selected = next((row for row in items if row["ready"]), None)
        if command == "next":
            return {"item": selected, "blocked": [
                {"id": row["request"]["id"], "reasons": row["block_reasons"]}
                for row in items if row["status"] == "queued" and not row["ready"]]}
        if args.id:
            selected = next((row for row in items if row["request"]["id"] == args.id), None)
            require(selected is not None, f"unknown request: {args.id}")
            if not selected["ready"]:
                return {"claimed": False, "block_reasons": selected["block_reasons"]}
        if selected is None:
            return {"claimed": False, "block_reasons": [
                {"id": row["request"]["id"], "reasons": row["block_reasons"]}
                for row in items if row["status"] == "queued"]}
        require(nonempty(args.worker), "worker name is required")
        identifier = selected["request"]["id"]
        row = state["requests"][identifier]
        token = uuid.uuid4().hex
        attempt_num = len(row["attempts"]) + 1
        state["lease"] = {"id": identifier, "token": token, "worker": args.worker,
                          "claimed_at": now, "repository": repository, "attempt": attempt_num}
        attempt = {"number": attempt_num, "worker": args.worker,
                   "claimed_at": now, "repository": repository, "status": "running"}
        if getattr(args, "jit_confirmed", False):
            attempt["jit_checked_at"] = now
        row["attempts"].append(attempt)
        row.update(status="running", updated_at=now)
        return {"claimed": True, "token": token, "item": view(state, row)}
    row = state["requests"].get(args.id)
    require(row is not None, f"unknown request: {args.id}")
    if command == "inspect":
        return {"item": view(state, row)}
    if command == "retire":
        require(row["status"] == "queued", "only queued requests can be retired")
        require(nonempty(args.reason), "retirement reason is required")
        row.update(status="retired", updated_at=now, result={
            "status": "retired", "summary": args.reason, "evidence_paths": [], "recorded_at": now})
    elif command == "retry":
        require(row["status"] in ("failed", "interrupted"), "only failed or interrupted requests can be retried")
        require(row["attempts"], "historical imports are immutable; submit a new request to rerun")
        require(nonempty(args.reason), "retry reason is required")
        row.update(status="queued", updated_at=now, result=None)
        row["attempts"][-1]["retry"] = {"reason": args.reason, "recorded_at": now}
    else:
        lease = state["lease"]
        require(lease and lease["id"] == args.id, "active lease for this request required")
        if command == "release":
            if getattr(args, "token", None):
                require(lease["token"] == args.token, "matching lease token required")
            cleanup_receipt = getattr(args, "cleanup_receipt", None)
            if cleanup_receipt:
                evidence([cleanup_receipt])
            require(args.cleanup_confirmed or bool(cleanup_receipt),
                    "explicit cleanup confirmation (--cleanup-verified / --cleanup-confirmed or --cleanup-receipt) is required to release a lease")
            require(nonempty(args.reason), "release reason is required")
            status = "interrupted"
            evidence_paths = list(args.evidence or [])
            if cleanup_receipt and cleanup_receipt not in evidence_paths:
                evidence_paths.append(cleanup_receipt)
            if evidence_paths:
                evidence(evidence_paths)
            payload = {"summary": args.reason, "evidence_paths": evidence_paths,
                       "cleanup_confirmed": True}
        elif command == "recover":
            require(lease["attempt"] == args.attempt, "active attempt number changed")
            require(args.cleanup_confirmed and nonempty(args.reason),
                    "confirm runtime and save cleanup and provide an interruption reason")
            status = "interrupted"
            payload = {"summary": args.reason, "evidence_paths": args.evidence or [],
                       "cleanup_confirmed": True}
            if args.evidence:
                evidence(args.evidence)
        else:
            require(lease["token"] == args.token, "matching lease token required")
            status = "passed" if command == "complete" else "failed"
            if command == "complete":
                current = git(Path(lease["repository"]["root"]))
                require(current == lease["repository"] and current["head"] == row["request"]["commit"],
                        "stale commit: validation checkout changed since claim")
                reasons = blockers({**state, "lease": None}, {**row, "status": "queued"})
                require(not reasons, f"prerequisites changed: {json.dumps(reasons)}")
            payload = read(args.result)
            result(payload, row["request"]["kind"], passed=status == "passed")
        report = {**payload, "status": status, "source": "claim", "recorded_at": now}
        row["attempts"][-1].update(status=status, finished_at=now, result=report)
        row.update(status=status, updated_at=now, result=report)
        state["lease"] = None
    return {"item": view(state, row)}


def parser():
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("--queue", type=Path, default=default_queue())
    commands = cli.add_subparsers(dest="command", required=True)
    commands.add_parser("init")
    for name in ("submit", "enqueue", "import-history"):
        commands.add_parser(name).add_argument("file", type=Path)
    for name in ("list", "next"):
        commands.add_parser(name).add_argument("--repo", type=Path)
    claim = commands.add_parser("claim")
    claim.add_argument("--repo", type=Path, required=True)
    claim.add_argument("--worker", required=True)
    claim.add_argument("--id")
    claim.add_argument("--jit-confirmed", action="store_true")
    commands.add_parser("inspect").add_argument("id")
    for name in ("retire", "retry"):
        command = commands.add_parser(name)
        command.add_argument("id")
        command.add_argument("--reason", required=True)
    for name in ("complete", "fail"):
        command = commands.add_parser(name)
        command.add_argument("id")
        command.add_argument("--token", required=True)
        command.add_argument("--result", type=Path, required=True)
    release = commands.add_parser("release")
    release.add_argument("id")
    release.add_argument("--token")
    release.add_argument("--cleanup-confirmed", "--cleanup-verified", dest="cleanup_confirmed", action="store_true")
    release.add_argument("--cleanup-receipt")
    release.add_argument("--reason", required=True)
    release.add_argument("--evidence", action="append")
    recover = commands.add_parser("recover")
    recover.add_argument("id")
    recover.add_argument("--attempt", type=int, required=True)
    recover.add_argument("--cleanup-confirmed", action="store_true")
    recover.add_argument("--reason", required=True)
    recover.add_argument("--evidence", action="append")
    for name in ("verify-gate", "revoke-gate"):
        command = commands.add_parser(name)
        command.add_argument("gate")
        command.add_argument("--commit", required=True)
        if name == "verify-gate":
            command.add_argument("--evidence", action="append", required=True)
        else:
            command.add_argument("--reason", required=True)
    return cli


def main():
    args = parser().parse_args()
    path = args.queue.resolve()
    try:
        with locked(path):
            exists = path.exists()
            state = read(path) if exists else fresh()
            require(state["version"] == 1, "unsupported queue version")
            before = json.dumps(state, sort_keys=True)
            output = execute(state, args)
            if (args.command == "init" and not exists) or before != json.dumps(state, sort_keys=True):
                write(path, state)
        print(json.dumps(output, sort_keys=True))
        return 0
    except (OSError, ValueError, KeyError, TypeError, subprocess.SubprocessError) as error:
        print(json.dumps({"error": str(error)}))
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
