"""Local validation queue. Run with Python 3.10+."""
import argparse
from contextlib import contextmanager
from datetime import datetime, timedelta, timezone
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import time
import uuid

PROFILES = {"quest3", "quest2", "quest3s", "index", "frame"}
KINDS = ("controlled", "simulated", "gameplay", "physical")
BOOT_RELEASE_SCOPE = "isolated-boot-release"
BOOT_RELEASE_COMMAND = (
    "powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/Invoke-IsolatedBootCheck.ps1"
)
BOOT_RELEASE_GATES = {"steamvr-hold-release", "runtime-authorization", "boot-fixture"}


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
    if passed and kind == "gameplay":
        profiles = value.get("profiles")
        require(isinstance(profiles, dict) and profiles.keys() == PROFILES,
                "gameplay pass requires all five profile results")
        run_ids, receipts = [], []
        for profile in profiles.values():
            fields(profile, ("run_id", "status", "save_isolation_verified", "replay_receipt",
                             "driver_isolation"))
            require(nonempty(profile["run_id"]) and profile["status"] == "passed" and
                    profile["save_isolation_verified"] is True, "each profile must pass with verified save isolation")
            evidence([profile["replay_receipt"]])
            run_ids.append(profile["run_id"])
            receipts.append(str(Path(profile["replay_receipt"]).resolve()))
        require(len(set(run_ids)) == len(set(receipts)) == 5,
                "gameplay requires five distinct runs and replay receipts")
    else:
        require("profiles" not in value, "profiles are only accepted for a gameplay pass")


def artifact(path, *, matrix=False):
    path = Path(path)
    require(path.is_absolute() and path.is_file(), f"expected an absolute artifact file: {path}")
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        first = stream.read(1024 * 1024)
        require(first.strip(), f"empty artifact: {path}")
        digest.update(first)
        if matrix:
            require(not stream.read(1), "matrix receipt exceeds 1 MiB")
        else:
            for chunk in iter(lambda: stream.read(1024 * 1024), b""):
                digest.update(chunk)
    record = {"path": str(path.resolve()), "sha256": digest.hexdigest()}
    return (record, json.loads(first)) if matrix else record


def driver_isolation(binding, name, run_id):
    fields(binding, ("run_id", "profile", "session", "server_pid", "config", "runtime", "driver",
                     "server_log", "server_log_sha256"))
    require(binding["run_id"] == run_id and binding["profile"] == name,
            "driver isolation must match the gameplay run and profile")
    require(isinstance(binding["session"], str) and re.fullmatch(r"openvr-[0-9a-f]{32}", binding["session"]),
            "invalid private simulator session")
    require(type(binding["server_pid"]) is int and 0 < binding["server_pid"] <= 2147483647,
            "invalid simulator server PID")
    for key in ("config", "runtime", "driver", "server_log"):
        require(nonempty(binding[key]) and Path(binding[key]).is_absolute(),
                f"expected absolute simulator {key} path")
    log = Path(binding["server_log"])
    require(log.name == "vrserver.txt" and log.parent.name == "logs" and
            log.parent.parent.name == binding["session"] and
            Path(binding["config"]) == log.parent.parent / "config",
            "driver evidence must match the private simulator session")
    retained = artifact(binding["server_log"])
    require(retained["sha256"] == binding["server_log_sha256"], "simulator server log digest changed")
    return {**binding, "server_log": retained["path"]}


def verify_smoke_binding(root, binding):
    # Import only for gameplay attestation. Ordinary queue use stays standard-library-only.
    repo = Path(__file__).resolve().parents[2]
    require((repo / "diagnostics" / "smoke_inventory.py").is_file(), "Smoke inventory verifier is missing")
    sys.path.insert(0, str(repo))
    try:
        from diagnostics import smoke_inventory
    except ImportError as error:
        raise ValueError("Smoke inventory verifier or its dependencies are unavailable") from error
    finally:
        sys.path.pop(0)
    require(Path(smoke_inventory.__file__).resolve() == repo / "diagnostics" / "smoke_inventory.py",
            "Unexpected smoke inventory verifier module")
    run = binding["run_id"]
    profile = binding["profile"]
    require(re.fullmatch(r"smoke-[0-9a-f]{32}", run), "invalid smoke run identity")
    require(smoke_inventory.driver_isolation(root, run, profile) == binding,
            f"independent smoke inventory does not match run {run} and profile {profile}")


def smoke_artifacts(root, binding):
    run = binding["run_id"]
    require(re.fullmatch(r"smoke-[0-9a-f]{32}", run), "invalid smoke run identity")
    run_dir = root / run
    private = Path(binding["config"]).parent
    paths = [run_dir / name for name in (
        "report.json", "session/receipt.yaml", "session/injector-status.yaml", "session/stop.txt",
        "start.log", "shutdown.json", "driver-admission.json", "driver-check.json", "steamvr-inventory.json",
    )]
    paths.extend(private / name for name in ("openvrpaths.vrpath", "bootstrap-settings.json"))
    return [artifact(path) for path in paths]


def profile_artifacts(payload):
    profiles = {}
    for name, profile in payload["profiles"].items():
        run_id = profile["run_id"]
        binding = profile["driver_isolation"]
        retained, replay = artifact(profile["replay_receipt"], matrix=True)
        require(isinstance(replay, dict) and replay.get("replayPassed") is True and
                replay.get("saveIsolationVerified") is True and replay.get("driverIsolation") == binding,
                "retained replay must verify save restoration and bind the exact driver evidence")
        profiles[name] = {"run_id": run_id, **retained,
                          "driver_isolation": driver_isolation(binding, name, run_id)}
    require(len({profile["sha256"] for profile in profiles.values()}) == len(PROFILES),
            "reused replay receipt content")
    require(all(len({profile["driver_isolation"][key] for profile in profiles.values()}) == len(PROFILES)
                for key in ("session", "server_log_sha256")), "reused simulator session or server log")
    return profiles


def proof_scope(attempt):
    if attempt is None:
        return {"source": "historical_import"}
    return {"source": "claim", "attempt": attempt}


def attest_gameplay(state, spec, payload, matrix_path, smoke_root, now, attempt):
    request(spec)
    require(spec["kind"] == "gameplay", "attest-gameplay requires a gameplay request")
    scope = proof_scope(attempt)
    result(payload, spec["kind"], passed=True, historical=attempt is None)
    registry = state.setdefault("gameplay_proofs", {})
    proofs = registry.setdefault(spec["id"], [])
    existing = state["requests"].get(spec["id"])
    require(not existing or existing["request"] == spec, "attestation request differs from queued request")
    if attempt is None:
        require(not existing or existing.get("historical"), "historical proof requires an archive request")
    else:
        lease = state["lease"]
        require(existing and existing["status"] == "running" and lease and
                lease["id"] == spec["id"] and lease["attempt"] == attempt,
                "attestation requires the current running attempt")
    matrix, receipt = artifact(matrix_path, matrix=True)
    profiles = profile_artifacts(payload)
    require(isinstance(receipt, dict) and receipt.get("scope") == "simulated_gameplay_matrix" and
            receipt.get("replayPassed") is True and
            receipt.get("runs") == {name: profile["run_id"] for name, profile in profiles.items()} and
            isinstance(receipt.get("saveIsolationVerified"), dict) and
            receipt["saveIsolationVerified"].keys() == PROFILES and
            all(value is True for value in receipt["saveIsolationVerified"].values()),
            "matrix receipt must match all five runs and verify save restoration")
    for proof in proofs:
        if (proof.get("scope") == scope and proof["request"] == spec and proof["matrix"] == matrix and
                proof["profiles"] == profiles):
            return {"created": False, "proof": gameplay_proof(state, spec, payload, attempt=attempt)}
    run_ids = {profile["run_id"] for profile in profiles.values()}
    sessions = {profile["driver_isolation"]["session"] for profile in profiles.values()}
    server_logs = {profile["driver_isolation"]["server_log_sha256"] for profile in profiles.values()}
    digests = {matrix["sha256"], *(profile["sha256"] for profile in profiles.values())}
    require(len(digests) == len(PROFILES) + 1, "reused matrix or replay receipt content")
    for records in registry.values():
        for proof in records:
            require(proof["matrix"]["sha256"] not in digests and all(
                profile["run_id"] not in run_ids and profile["sha256"] not in digests
                for profile in proof["profiles"].values()), "reused gameplay proof evidence")
            require(all(profile.get("driver_isolation", {}).get("session") not in sessions and
                        profile.get("driver_isolation", {}).get("server_log_sha256") not in server_logs
                        for profile in proof["profiles"].values()), "reused simulator session or server log")
    require(smoke_root.is_absolute() and smoke_root.is_dir(), "expected absolute smoke evidence directory")
    smoke_evidence = {}
    for name, profile in profiles.items():
        binding = profile["driver_isolation"]
        before = smoke_artifacts(smoke_root, binding)
        verify_smoke_binding(smoke_root, binding)
        require(before == smoke_artifacts(smoke_root, binding), "smoke session receipts changed during review")
        smoke_evidence[name] = before
    proof = {"scope": scope, "request": spec, "profiles": profiles, "matrix": matrix,
             "smoke_evidence": smoke_evidence, "verified_at": now}
    proofs.append(proof)
    return {"created": True, "proof": proof}


def gameplay_proof(state, spec, payload, *, attempt):
    profiles = profile_artifacts(payload)
    for proof in state.get("gameplay_proofs", {}).get(spec["id"], []):
        if (proof.get("scope") == proof_scope(attempt) and proof["request"] == spec and
                proof["profiles"] == profiles):
            receipts = proof.get("smoke_evidence", {})
            require(receipts.keys() == PROFILES and all(receipts.values()),
                    "independent smoke session receipts required")
            require(all(artifact(record["path"]) == record for records in receipts.values() for record in records),
                    "attested smoke session receipt changed")
            require(artifact(proof["matrix"]["path"]) == proof["matrix"],
                    "attested matrix receipt changed")
            return proof
    raise ValueError("matching coordinator gameplay attestation required")


def admitted_gameplay(state, row):
    """Older passes remain visible but cannot unlock dependencies without current evidence."""
    try:
        report = row["result"]
        attempt = row["attempts"][-1]["number"] if row["attempts"] else None
        return gameplay_proof(state, row["request"], report, attempt=attempt) == report["gameplay_proof"]
    except (KeyError, TypeError, ValueError, OSError):
        return False


def default_queue():
    return Path(os.environ.get("LOCALAPPDATA") or Path.home() / ".local" / "state") / "UGEVR" / "validation-queue" / "queue.json"


@contextmanager
def locked(path):
    path.parent.mkdir(parents=True, exist_ok=True)
    # Never unlink this sidecar. All processes must lock the same file.
    with path.with_suffix(path.suffix + ".lock").open("a+b") as lock:
        if os.name == "nt":
            import msvcrt
            lock.seek(0)
            msvcrt.locking(lock.fileno(), msvcrt.LK_LOCK, 1)
        else:
            import fcntl
            fcntl.flock(lock.fileno(), fcntl.LOCK_EX)
        yield


def write(path, state, before_replace=None):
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
                    if before_replace is not None:
                        before_replace()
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
    elif state.get("direct_admission_required") and not row.get("admission"):
        reasons.append({"code": "exclusive_admission_required"})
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
                    dependency["request"]["commit"] != item["commit"] or
                    (dependency["request"]["kind"] == "gameplay" and
                     not admitted_gameplay(state, dependency))):
                reasons.append({"code": "dependency_not_passed", "prerequisite": item})
    return reasons


def view(state, row, repository=None):
    reasons = blockers(state, row, repository=repository)
    preparation = state.get("preparations", {}).get(row["request"]["id"])
    if row["status"] == "queued" and preparation and preparation_expired(preparation, timestamp()):
        reasons.append({"code": "preparation_expired"})
    return {**row, "ready": not reasons, "block_reasons": reasons}


def check_preparation_inputs(preparation):
    return all(artifact(pin["path"])["sha256"] == pin["sha256"] for pin in preparation["inputs"])


def preparation_expired(preparation, now):
    expiry = preparation["expires_at"]
    return expiry is not None and datetime.fromisoformat(expiry) <= datetime.fromisoformat(now)


def record_preparation(state, row, preparation, now):
    fields(preparation, ("commit", "owner", "commands", "inputs", "staging_gates", "expires_at"))
    spec = row["request"]
    require(row["status"] == "queued" and preparation["commit"] == spec["commit"],
            "preparation requires a queued request at the exact commit")
    require(nonempty(preparation["owner"]) and strings(preparation["commands"], 1),
            "preparation requires an owner and documented commands")
    gate_ids = {item["id"] for item in spec["prerequisites"] if item["type"] == "gate"}
    require(strings(preparation["staging_gates"]) and set(preparation["staging_gates"]) <= gate_ids,
            "staging gates must name existing request gates")
    expiry = preparation["expires_at"]
    require(expiry is None or (isinstance(expiry, str) and
                               datetime.fromisoformat(expiry).utcoffset() == timezone.utc.utcoffset(None)),
            "expires_at must be an ISO UTC timestamp or null")
    require(not preparation_expired(preparation, now), "preparation already expired")
    pins = preparation["inputs"]
    require(isinstance(pins, list) and pins, "preparation requires immutable input pins")
    for pin in pins:
        fields(pin, ("path", "sha256"))
        require(nonempty(pin["path"]) and isinstance(pin["sha256"], str) and
                re.fullmatch(r"[0-9a-f]{64}", pin["sha256"]), "invalid preparation pin")
    require(strings([pin["path"] for pin in pins], 1), "duplicate preparation paths")
    require(check_preparation_inputs(preparation), "preparation input digest changed")
    record = {**preparation, "recorded_at": now}
    state.setdefault("preparations", {})[spec["id"]] = record
    return {"preparation": record}


def readiness(state, now):
    views = {name: [] for name in ("ready", "preparing", "blocked", "running")}
    for row in ordered(state):
        if row["status"] not in ("queued", "running"):
            continue
        spec = row["request"]
        preparation = state.get("preparations", {}).get(spec["id"])
        reasons = blockers({**state, "lease": None}, row) if row["status"] == "queued" else []
        if preparation and preparation_expired(preparation, now) and row["status"] == "queued":
            reasons.append({"code": "preparation_expired"})
        staging_gates = set(preparation["staging_gates"]) if preparation else set()
        if row["status"] == "running":
            bucket = "running"
        elif not reasons:
            bucket = "ready"
        elif all(reason["code"] == "preparation_expired" or (
            reason["code"] == "gate_unverified" and reason["prerequisite"]["id"] in staging_gates
        ) for reason in reasons):
            bucket = "preparing"
        else:
            bucket = "blocked"
        lease = state["lease"]
        jit = {"status": "required_at_claim", "slot_available": lease is None}
        if bucket == "running":
            attempt = row["attempts"][-1]
            jit.update(status="recorded" if "jit_checked_at" in attempt else "legacy_claim",
                       attempt=attempt["number"], checked_at=attempt.get("jit_checked_at"))
        views[bucket].append({"id": spec["id"], "commit": spec["commit"], "priority": spec["priority"],
                              "expected_runtime": spec["expected_runtime"], "preparation": preparation,
                              "block_reasons": reasons, "jit": jit})
    counts = {name: len(rows) for name, rows in views.items()}
    counts["runnable"] = counts["ready"] if state["lease"] is None else 0
    return {**views, "counts": counts}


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


def canonical_digest(value):
    encoded = json.dumps(value, sort_keys=True, ensure_ascii=True, allow_nan=False, separators=(",", ":"))
    return hashlib.sha256(encoded.encode("ascii")).hexdigest()


def submission_id(identifier):
    require(isinstance(identifier, str) and re.fullmatch(r"[a-z0-9][a-z0-9._-]{0,95}", identifier),
            "invalid request id")
    return identifier


def digest_pin(value):
    require(isinstance(value, str) and re.fullmatch(r"[0-9a-f]{64}", value), "expected lowercase SHA256 pin")
    return value


def inbox_path(queue, identifier, digest):
    return queue.parent / "inbox" / f"{submission_id(identifier)}.{digest_pin(digest)}.json"


def deposit(queue, file):
    require(file.stat().st_size <= 1024 * 1024, "submission exceeds 1 MiB")
    submission = read(file)
    fields(submission, ("request", "preparation"))
    request(submission["request"])
    identifier = submission["request"]["id"]
    digest = canonical_digest(submission)
    path = inbox_path(queue, identifier, digest)
    with locked(path):
        if path.exists():
            require(canonical_digest(read(path)) == digest, "inbox entry changed; restore the exact original bytes")
        else:
            write(path, submission)
    return {"submitted": True, "id": identifier, "submission_sha256": digest, "ready": False}


def verify_admission_sources(approval, current):
    sources = [approval[key] for key in ("assignment_source", "review_source", "approval_source")]
    for source in sources:
        fields(source, ("thread_id", "item_id", "message_id", "recipient_thread_id", "updated_at", "message_sha256"))
        require(all(nonempty(source[key]) for key in ("thread_id", "item_id", "message_id", "recipient_thread_id")),
                "admission source identifiers are required")
        digest_pin(source["message_sha256"])
        updated = datetime.fromisoformat(source["updated_at"])
        require(updated.utcoffset() == timedelta(0) and updated <= current, "invalid admission source timestamp")
    require(len({source["message_id"] for source in sources}) == len(sources) and
            sources[1]["thread_id"] == approval["reviewer"], "distinct original sources and exact reviewer are required")


def require_authority_cutoff(binding, checked_at, now):
    issued, expires, checked, current = (datetime.fromisoformat(value) for value in
                                       (binding["issued_at"], binding["expires_at"], checked_at, now))
    require(issued.utcoffset() == expires.utcoffset() == timedelta(0) and issued <= current < expires,
            "exclusive authorization is not current")
    require(checked.utcoffset() == timedelta(0) and timedelta(0) <= current - checked <= timedelta(minutes=2),
            "original authority check is stale or future dated")
    require(checked >= issued, "original authority check predates the grant")


def verify_boot_release(approval, spec, preparation, deployment, catalog, run_git):
    subject = approval["subject"]
    fields(subject, ("scope", "base", "head", "tree"))
    sha(subject["tree"])
    require(approval["test_id"] == "isolated-boot" and spec["kind"] == "simulated" and
            spec["id"] == f'isolated-boot-{subject["head"][:7]}',
            "boot release requires the exact simulated boot test and request ID")
    require({(item["type"], item["id"], item["commit"]) for item in spec["prerequisites"]} ==
            {("gate", gate, subject["head"]) for gate in BOOT_RELEASE_GATES},
            "boot release requires exact hold, authorization and staging gates")
    require(preparation["commit"] == subject["head"] and preparation["owner"] == approval["author"] and
            preparation["commands"] == [BOOT_RELEASE_COMMAND] and preparation["staging_gates"] == ["boot-fixture"],
            "boot release preparation differs from the fixed boot scope")
    roles = [approval[key] for key in ("author", "reviewer", "dispatcher", "validator")]
    require(all(nonempty(role) for role in roles) and len(set(roles)) == len(roles),
            "boot release requires distinct author, reviewer, dispatcher and validator")
    require(approval["approval_source"]["thread_id"] not in roles,
            "boot release requires independent exception authority")
    require(catalog["tests"]["isolated-boot"] == {
        "resource": "singleton", "argv": [], "paths": ["scripts/Invoke-IsolatedBootCheck.ps1"], "held": True,
    }, "boot release requires the unchanged held singleton catalog entry")
    require(subject["head"].encode("ascii") in
            run_git("rev-list", "--first-parent", "--merges", subject["base"]).splitlines() and
            run_git("rev-parse", f'{subject["head"]}^{{tree}}').decode("ascii").strip() == subject["tree"],
            "boot release requires an exact merge tree on protected main")
    require(run_git("ls-tree", subject["head"], "--", "scripts/Invoke-IsolatedBootCheck.ps1")
            .startswith((b"100644 blob ", b"100755 blob ")), "boot release runner is missing or not a regular file")
    plan = {"subject": subject, "catalog_sha256": deployment["catalog_sha256"],
            "test_id": "isolated-boot", "resource": "singleton", "command": BOOT_RELEASE_COMMAND,
            "request_sha256": approval["request_sha256"], "preparation_sha256": approval["preparation_sha256"]}
    require(canonical_digest(plan) == approval["plan_sha256"], "boot release plan differs from reviewed scope")


def authorize_admission(directory, spec, preparation, now, expected_digest, checked_at):
    """Bind untrusted local bytes to authority obtained by the consuming dispatcher."""
    digest_pin(expected_digest)
    current = datetime.fromisoformat(now)
    require(nonempty(checked_at), "fresh original authority check timestamp is required")
    checked = datetime.fromisoformat(checked_at)
    require(checked.utcoffset() == timedelta(0) and timedelta(0) <= current - checked <= timedelta(minutes=2),
            "original authority check is stale or future dated")
    try:
        deployment = read(directory / "policy.json")
        approval = read(directory / f'{spec["id"]}.json')
    except FileNotFoundError as error:
        raise ValueError("current protected deployment and exact request authorization are required") from error
    fields(deployment, ("base", "catalog_sha256"))
    subject = approval.get("subject") if isinstance(approval, dict) else None
    boot_release = isinstance(subject, dict) and subject.get("scope") == BOOT_RELEASE_SCOPE
    fields(approval, ("subject", "plan_sha256", "test_id", "request_sha256", "preparation_sha256",
                      "attempt", "issued_at", "expires_at", "author", "reviewer", "review_sha256",
                      "assignment_source", "review_source", "approval_source") +
           (("dispatcher", "validator") if boot_release else ()))
    require(canonical_digest(approval) == expected_digest, "admission differs from authenticated out-of-band pin")
    verify_admission_sources(approval, checked)
    sha(deployment["base"])
    require(subject["base"] == deployment["base"] and subject["head"] == spec["commit"],
            "protected base or reviewed head does not match request")
    sha(subject["head"])
    dependencies = {item["id"]: item["commit"] for item in spec["prerequisites"] if item["type"] == "request"}
    if not boot_release:
        require(subject["dependencies"] == dependencies, "reviewed dependency pins differ from the request")
    require(approval["request_sha256"] == canonical_digest(spec) and
            approval["preparation_sha256"] == canonical_digest(preparation),
            "request or preparation differs from authorization")
    require(type(approval["attempt"]) is int and approval["attempt"] == 1,
            "authorization must be for one fresh attempt")
    require_authority_cutoff(approval, checked_at, now)
    require(nonempty(approval["author"]) and nonempty(approval["reviewer"]) and
            approval["author"] != approval["reviewer"],
            "independent authenticated review is required")
    review = {"actor": approval["reviewer"], "decision": "approved", "plan_sha256": approval["plan_sha256"]}
    require(approval["review_sha256"] == canonical_digest(review), "review projection differs from approved plan")
    # The deployed CLI and routing package must come from a protected checkout.
    root = Path(__file__).resolve().parents[2]
    def run_git(*args):
        return subprocess.check_output(["git", "--no-replace-objects", "-C", str(root), *args], timeout=15)

    if not boot_release:
        heads = run_git("merge-base", "--all", subject["base"], subject["head"]).splitlines()
        require(len(heads) == 1, "exact subject must have one merge base")
        delta = run_git("diff", "--raw", "--no-ext-diff", "--no-renames", "-z",
                        heads[0].decode("ascii"), subject["head"])
        paths = reviewed_diff_paths(delta)
        require(subject["paths"] == sorted(set(paths)), "protected subject does not match the complete Git diff")
    catalog_path = "tools/pr_readiness/catalog.json"
    catalog = json.loads(run_git("show", f'{deployment["base"]}:{catalog_path}'))
    require(canonical_digest(catalog) == deployment["catalog_sha256"] ==
            canonical_digest(read(root / catalog_path)), "deployed catalog differs from trusted catalog pin")
    policy_paths = [f"tools/pr_readiness/{name}" for name in
                    ("routing.py", "policy.py", "single_app.py", "trial_exclusions.json")]
    policy_paths.append("tools/validation_queue/publisher/__init__.py")
    if boot_release:
        policy_paths.append("tools/validation_queue/validation_queue.py")
    for name in policy_paths:
        source = root / name
        trusted = run_git("cat-file", "blob", f'{deployment["base"]}:{name}').replace(b"\r\n", b"\n")
        require(source.resolve() == source and source.read_bytes().replace(b"\r\n", b"\n") == trusted,
                f"deployed policy differs from trusted base: {name}")
    if boot_release:
        verify_boot_release(approval, spec, preparation, deployment, catalog, run_git)
    else:
        sys.path.insert(0, str(root))
        try:
            from tools.pr_readiness import routing
        except ImportError as error:
            raise ValueError("trusted exclusive catalog implementation is unavailable") from error
        finally:
            sys.path.pop(0)
        require(routing.exclusive_test(subject, approval["plan_sha256"], approval["test_id"]),
                "catalog test is portable, held, or outside the exact reviewed plan")
    binding = {"test_id": approval["test_id"], "plan_sha256": approval["plan_sha256"],
            "authority_sha256": canonical_digest(approval), "issued_at": approval["issued_at"],
            "expires_at": approval["expires_at"]}
    if boot_release:
        binding.update(scope=BOOT_RELEASE_SCOPE, validator=approval["validator"])
    return binding


def reviewed_diff_paths(delta):
    fields = delta.split(b"\0")
    require(fields[-1] == b"" and len(fields) % 2 == 1, "invalid raw Git diff")
    paths = []
    regular_modes = {b"000000", b"100644", b"100755"}
    for header, path in zip(fields[:-1:2], fields[1::2]):
        modes = header[1:].split()[:2]
        require(header.startswith(b":") and len(modes) == 2 and set(modes) <= regular_modes,
                "reviewed Git diff contains a symlink, gitlink or unsupported mode")
        paths.append(path.decode("utf-8"))
    return sorted(set(paths))


def add(state, spec, now, historical=None):
    request(spec)
    existing = state["requests"].get(spec["id"])
    if existing:
        prior = existing.get("historical")
        if prior is not None:
            prior = {"outcome": "passed", **prior}
        require(existing["request"] == spec and prior == historical,
                "request id already exists with different content")
        if historical and historical["outcome"] == "passed" and spec["kind"] == "gameplay":
            require(admitted_gameplay(state, existing),
                    "legacy gameplay import has no coordinator attestation; use a new request id")
        return {"created": False, "item": view(state, existing)}
    row = {"request": spec, "created_at": now, "updated_at": now,
           "status": "queued", "attempts": [], "result": None}
    if historical is not None:
        require(spec["kind"] != "physical", "physical validation is deferred")
        status = historical["outcome"]
        payload = historical["result"]
        result(payload, spec["kind"], passed=status == "passed", historical=True)
        report = {**payload, "status": status, "source": "historical_import", "recorded_at": now}
        if status == "passed" and spec["kind"] == "gameplay":
            report["gameplay_proof"] = gameplay_proof(state, spec, payload, attempt=None)
        row.update(status=status, historical=historical, result=report)
    state["requests"][spec["id"]] = row
    return {"created": True, "item": view(state, row)}


def execute(state, args):
    command = args.command
    now = timestamp()
    authority = getattr(args, "authority", None)
    if command == "init":
        return {"version": state["version"]}
    if command == "readiness":
        return readiness({**state, "direct_admission_required": authority is not None}, now)
    if command == "enqueue":
        require(authority is None, "direct admission is enforced; submit the request to the inbox")
        return add(state, read(args.file), now)
    if command == "admit":
        require(authority is not None, "trusted exclusive admission is unavailable")
        submission = read(args.file)
        if getattr(args, "submission_sha256", None):
            require(canonical_digest(submission) == args.submission_sha256, "inbox submission digest changed")
        fields(submission, ("request", "preparation"))
        spec, preparation = submission["request"], submission["preparation"]
        request(spec)
        identifier = spec["id"]
        require(getattr(args, "id", identifier) == identifier, "inbox request ID differs from admitted ID")
        require(spec["kind"] != "physical", "physical validation is deferred")
        binding = authority(spec, preparation, now)
        present = state["requests"].get(identifier)
        if present is not None and present.get("admission"):
            require(present.get("admission") == binding and present["request"] == spec,
                    "request ID already exists; use a fresh ID for changed authority")
            return {"created": False, "item": view(state, present)}
        if present is not None:
            require(present["status"] == "queued" and not present["attempts"] and present["request"] == spec,
                    "only an identical untouched queued request can be enrolled")
        reasons = blockers({**state, "lease": None}, {"request": spec, "status": "queued"})
        require(not reasons, f"exclusive request is not ready: {json.dumps(reasons, sort_keys=True)}")
        staged = {}
        record_preparation(staged, present or {"request": spec, "status": "queued"}, preparation, now)
        checked_at = getattr(args, "authority_checked_at", None)
        if checked_at:
            require_authority_cutoff(binding, checked_at, timestamp())
        if present is None:
            add(state, spec, now)
        row = state["requests"][identifier]
        state.setdefault("preparations", {}).update(staged["preparations"])
        row["admission"] = binding
        if checked_at:
            row["admission_checked_at"] = checked_at
        return {"created": True, "item": view(state, row)}
    if command == "import-history":
        historical = read(args.file)
        fields(historical, ("request", "result"), ("outcome",))
        spec = historical.pop("request")
        if "outcome" not in historical:
            require(isinstance(spec, dict) and spec.get("id") == "hosted-il2cpp-camera-2e913cd" and
                    spec.get("commit") == "2e913cda57bc390e1d00a2323e03388015c13e70" and
                    spec.get("kind") == "controlled", "historical outcome is required")
            historical["outcome"] = "passed"
        require(historical["outcome"] in ("passed", "failed"), "invalid historical outcome")
        return add(state, spec, now, historical)
    if command == "attest-gameplay":
        return attest_gameplay(state, read(args.request), read(args.result), args.matrix,
                               args.smoke_evidence_root, now, args.attempt)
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
        if command == "claim":
            require(not args.jit_confirmed or args.id, "--jit-confirmed requires --id")
            if authority is not None:
                require(args.id and args.jit_confirmed, "exclusive claim requires --id and --jit-confirmed")
        repository = git(args.repo) if getattr(args, "repo", None) else None
        display = {**state, "direct_admission_required": authority is not None}
        items = [view(display, row, repository) for row in ordered(state)]
        if command != "list":
            for item in items:
                if not item["ready"]:
                    continue
                identifier = item["request"]["id"]
                preparation = state.get("preparations", {}).get(identifier)
                if not preparation:
                    continue
                reason = None
                if command == "claim" and (not args.id or args.id == identifier):
                    if not args.jit_confirmed:
                        reason = "jit_confirmation_required"
                    else:
                        try:
                            if not check_preparation_inputs(preparation):
                                reason = "preparation_input_changed"
                        except (OSError, ValueError):
                            reason = "preparation_input_unavailable"
                if reason:
                    item.update(ready=False, block_reasons=[{"code": reason}])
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
        if authority is not None or row.get("admission"):
            require(authority is not None and row.get("admission"), "current exclusive admission is required")
            require(not row["attempts"], "exclusive admission permits one attempt; use a fresh reviewed request")
            if row["admission"].get("scope") == BOOT_RELEASE_SCOPE:
                require(args.worker == row["admission"]["validator"],
                        "boot release claim requires the assigned validator")
            if admitted_at := row.get("admission_checked_at"):
                checked_at = getattr(args, "authority_checked_at", None)
                require(nonempty(checked_at) and datetime.fromisoformat(checked_at) > datetime.fromisoformat(admitted_at),
                        "claim requires a new original authority observation after admission")
            preparation = dict(state["preparations"][identifier])
            preparation.pop("recorded_at")
            require(authority(row["request"], preparation, timestamp()) == row["admission"],
                    "exclusive admission has changed; use a fresh request ID")
            if getattr(args, "authority_checked_at", None):
                require_authority_cutoff(row["admission"], args.authority_checked_at, timestamp())
        token = uuid.uuid4().hex
        state["lease"] = {"id": identifier, "token": token, "worker": args.worker,
                          "claimed_at": now, "repository": repository,
                          "attempt": len(row["attempts"]) + 1}
        row["attempts"].append({"number": len(row["attempts"]) + 1, "worker": args.worker,
                                "claimed_at": now, "repository": repository, "status": "running"})
        if args.jit_confirmed:
            row["attempts"][-1]["jit_checked_at"] = now
        row.update(status="running", updated_at=now)
        return {"claimed": True, "token": token, "item": view(state, row)}
    row = state["requests"].get(args.id)
    require(row is not None, f"unknown request: {args.id}")
    if command == "inspect":
        return {"item": view({**state, "direct_admission_required": authority is not None}, row)}
    if command == "record-preparation":
        require(not row.get("admission"), "admitted preparation is immutable; use a fresh request ID")
        return record_preparation(state, row, read(args.file), now)
    if command == "retire":
        require(row["status"] == "queued", "only queued requests can be retired")
        require(nonempty(args.reason), "retirement reason is required")
        row.update(status="retired", updated_at=now, result={
            "status": "retired", "summary": args.reason, "evidence_paths": [], "recorded_at": now})
    elif command == "retry":
        require(authority is None and not row.get("admission"), "exclusive requests require a fresh reviewed ID")
        require(row["status"] in ("failed", "interrupted"), "only failed or interrupted requests can be retried")
        require(row["attempts"], "historical imports are immutable; enqueue a new request to rerun")
        require(nonempty(args.reason), "retry reason is required")
        row.update(status="queued", updated_at=now, result=None)
        row["attempts"][-1]["retry"] = {"reason": args.reason, "recorded_at": now}
    else:
        proof = None
        lease = state["lease"]
        require(lease and lease["id"] == args.id, "active lease for this request required")
        if command == "recover":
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
                # Re-evaluate gates and request dependencies without the running-state blockers.
                reasons = blockers({**state, "lease": None}, {**row, "status": "queued"})
                require(not reasons, f"prerequisites changed: {json.dumps(reasons)}")
            payload = read(args.result)
            result(payload, row["request"]["kind"], passed=status == "passed")
            if status == "passed" and row["request"]["kind"] == "gameplay":
                proof = gameplay_proof(state, row["request"], payload, attempt=lease["attempt"])
        report = {**payload, "status": status, "source": "claim", "recorded_at": now}
        if proof is not None:
            report["gameplay_proof"] = proof
        row["attempts"][-1].update(status=status, finished_at=now, result=report)
        row.update(status=status, updated_at=now, result=report)
        state["lease"] = None
    return {"item": view(state, row)}


def parser():
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("--queue", type=Path, default=default_queue())
    commands = cli.add_subparsers(dest="command", required=True)
    commands.add_parser("init")
    commands.add_parser("readiness")
    commands.add_parser("submit").add_argument("file", type=Path)
    admit = commands.add_parser("admit")
    admit.add_argument("id")
    admit.add_argument("--submission-sha256", required=True)
    admit.add_argument("--admission-sha256", required=True)
    admit.add_argument("--authority-checked-at", required=True)
    for name in ("enqueue", "import-history"):
        commands.add_parser(name).add_argument("file", type=Path)
    attest = commands.add_parser("attest-gameplay")
    attest.add_argument("request", type=Path)
    attest.add_argument("--result", type=Path, required=True)
    attest.add_argument("--matrix", type=Path, required=True)
    attest.add_argument("--smoke-evidence-root", type=Path, required=True)
    scope = attest.add_mutually_exclusive_group(required=True)
    scope.add_argument("--attempt", type=int)
    scope.add_argument("--historical", action="store_true")
    for name in ("list", "next"):
        commands.add_parser(name).add_argument("--repo", type=Path)
    claim = commands.add_parser("claim")
    claim.add_argument("--repo", type=Path, required=True)
    claim.add_argument("--worker", required=True)
    claim.add_argument("--id")
    claim.add_argument("--jit-confirmed", action="store_true")
    claim.add_argument("--admission-sha256")
    claim.add_argument("--authority-checked-at")
    commands.add_parser("inspect").add_argument("id")
    preparation = commands.add_parser("record-preparation")
    preparation.add_argument("id")
    preparation.add_argument("file", type=Path)
    for name in ("retire", "retry"):
        command = commands.add_parser(name)
        command.add_argument("id")
        command.add_argument("--reason", required=True)
    for name in ("complete", "fail", "recover"):
        command = commands.add_parser(name)
        command.add_argument("id")
        if name == "recover":
            command.add_argument("--attempt", type=int, required=True)
            command.add_argument("--cleanup-confirmed", action="store_true")
            command.add_argument("--reason", required=True)
            command.add_argument("--evidence", action="append")
        else:
            command.add_argument("--token", required=True)
            command.add_argument("--result", type=Path, required=True)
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
    if path == default_queue().resolve():
        directory = path.parent / "admission"
        args.authority = lambda spec, preparation, now: authorize_admission(
            directory, spec, preparation, now, getattr(args, "admission_sha256", None),
            getattr(args, "authority_checked_at", None))
    try:
        if args.command == "submit":
            print(json.dumps(deposit(path, args.file), sort_keys=True))
            return 0
        if args.command == "admit":
            args.file = inbox_path(path, args.id, args.submission_sha256)
        with locked(path):
            exists = path.exists()
            state = read(path) if exists else fresh()
            require(state["version"] == 1, "unsupported queue version")
            before = json.dumps(state, sort_keys=True)
            output = execute(state, args)
            if (args.command == "init" and not exists) or before != json.dumps(state, sort_keys=True):
                check = None
                if ((args.command == "admit" and output.get("created")) or
                        (args.command == "claim" and output.get("claimed"))):
                    binding = output["item"].get("admission")
                    checked_at = getattr(args, "authority_checked_at", None)
                    if binding and checked_at:
                        check = lambda: require_authority_cutoff(binding, checked_at, timestamp())
                write(path, state, before_replace=check)
        print(json.dumps(output, sort_keys=True))
        return 0
    except (OSError, ValueError, KeyError, TypeError, subprocess.SubprocessError) as error:
        print(json.dumps({"error": str(error)}))
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
