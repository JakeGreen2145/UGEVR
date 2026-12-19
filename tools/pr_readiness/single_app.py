"""Offline only. Verify independent decisions against authenticated caller inputs."""
from dataclasses import asdict
import hashlib
import json
import re
from pathlib import Path

from tools.validation_queue.publisher import digest, positive, valid_hash

from . import policy

APP = policy.SINGLE_APP_ID
INSTALLATION = 194743160
REPOSITORY = 1417766717
IDENTITY = (APP, INSTALLATION, REPOSITORY)
REQUIRED_CHECKS = {"review": "UGEVR / independent review", "check": "UGEVR / validation"}
GRANTS = {"metadata": "read", "pull_requests": "write", "checks": "write"}
OPERATIONS = {"review": ("reviewer", "approved", "pull_requests"),
              "check": ("validator", "passed", "checks")}
RESERVED = {"jakegreen2145", "35708120", "ugevr-reviewer", "370965156",
            str(APP), str(INSTALLATION), "iv23liaypochhsonbv8j"}
TRIAL_BASE = "e01a2709953c24d14c7ec106dd47273700bea55e"
TRIAL_HEAD = "c5942118a8d1641d68d4958a0de84795f9ea84f8"
TRIAL_FILE = "7e621a40c91c89c4c3542414967e979dcb00b34307c2e8f1bb84929072d41508"
TRIAL_PATH = "docs/agents/review-trial.md"
TRIAL_ROLES = {
    "author": "mcp:launch:730a609408cda66ce42dfd22a55a1283cc1ecc7a12f4e2f8b28293eb468452ac",
    "reviewer": "mcp:launch:6dbcc5a8c9380c4e2045cdc8e65c292568873f4278190b66ac3c3c8cdbcc3074",
    "validator": "5b8ab0cc-ad8a-4771-a855-26b9b41a9ed9",
}
INVALID = (AttributeError, KeyError, TypeError, ValueError, OverflowError, RecursionError)


def _unique_object(items):
    if len(dict(items)) != len(items):
        raise ValueError("duplicate trial registry key")
    return dict(items)


def _registry(raw):
    rows = json.loads(raw, object_pairs_hook=_unique_object)
    if type(rows) is not list or not rows:
        raise ValueError("missing trial exclusions")
    prs, heads, evidence, refs, paths = set(), set(), set(), set(), set()
    for row in rows:
        if (type(row) is not dict or row.keys() != {"pr", "heads", "head_ref", "path", "evidence_sha256"}
                or not positive(row["pr"]) or row["pr"] in prs
                or not isinstance(row["head_ref"], str)
                or not re.fullmatch(r"[a-zA-Z0-9][a-zA-Z0-9._/-]{0,199}", row["head_ref"])
                or not isinstance(row["path"], str) or policy.category(row["path"]) == "unknown"):
            raise ValueError("invalid trial identity")
        prs.add(row["pr"])
        refs.add(row["head_ref"].lower())
        paths.add(row["path"].lower())
        for target, values, size in ((heads, row["heads"], 40), (evidence, row["evidence_sha256"], 64)):
            if type(values) is not list or not values or not all(valid_hash(v, size) for v in values):
                raise ValueError("invalid trial digest")
            target.update(values)
    return tuple(map(frozenset, (prs, heads, evidence, refs, paths)))


# Load once alongside the separately reviewed policy. Never consult the candidate tree.
TRIAL_PRS, TRIAL_HEADS, TRIAL_EVIDENCE, TRIAL_REFS, TRIAL_PATHS = _registry(
    Path(__file__).with_name("trial_exclusions.json").read_bytes())


def _binding(data):
    return (type(data) is dict and data.keys() == {
        "repo", "pr", "head", "base", "dependencies", "scope", "evidence_sha256"}
        and data["repo"] == policy.REPO and positive(data["pr"])
        and all(valid_hash(data[key], 40) for key in ("head", "base"))
        and data["head"] != data["base"]
        and type(data["dependencies"]) is dict
        and all(re.fullmatch("[a-z0-9][a-z0-9._-]{0,95}", key) and valid_hash(value, 40)
                for key, value in data["dependencies"].items())
        and data["scope"] in {"portable", "controlled", "simulated", "gameplay"}
        and type(data["evidence_sha256"]) is list and bool(data["evidence_sha256"])
        and all(map(valid_hash, data["evidence_sha256"]))
        and data["evidence_sha256"] == sorted(set(data["evidence_sha256"])))


def _trial_material(binding):
    return (binding["pr"] in TRIAL_PRS or binding["head"] in TRIAL_HEADS
            or binding["base"] in TRIAL_HEADS
            or not TRIAL_HEADS.isdisjoint(binding["dependencies"].values())
            or not TRIAL_EVIDENCE.isdisjoint(binding["evidence_sha256"]))


def verify_decision(raw, *, operation, current, assignment, pin, revoked, checked_at, now):
    """A pin must come from the independent authority, never the supplied bytes."""
    try:
        role, verdict, _ = OPERATIONS[operation]
        if not (type(raw) is bytes and 0 < len(raw) <= 65536
                and valid_hash(pin) and hashlib.sha256(raw).hexdigest() == pin
                and _binding(current)
                and type(assignment) is dict and assignment.keys() == {"author", "reviewer", "validator"}
                and len(set(assignment.values())) == 3
                and all(re.fullmatch("[a-z0-9][a-z0-9._:-]{0,127}", actor) and actor not in RESERVED
                        for actor in assignment.values())
                and type(revoked) in (set, frozenset) and all(map(valid_hash, revoked))
                and revoked.isdisjoint({pin, digest(assignment), *current["evidence_sha256"]})
                and positive(now) and positive(checked_at) and 0 <= now - checked_at <= 60):
            return False
        if _trial_material(current) and (
                current["pr"] != 288 or assignment != TRIAL_ROLES or current["head"] != TRIAL_HEAD
                or current["base"] != TRIAL_BASE or current["dependencies"]
                or current["scope"] != "portable" or current["evidence_sha256"] != [TRIAL_FILE]):
            return False
        record = json.loads(raw.decode("ascii"))
        issued, expires = record["issued_at"], record["expires_at"]
        if not (positive(issued) and positive(expires) and issued <= now < expires <= issued + 900):
            return False
        expected = dict(version=1, operation=operation, actor=assignment[role], decision=verdict,
                        binding=current, assignment=assignment, issued_at=issued, expires_at=expires)
        # Exact bytes reject extra or duplicate keys and JSON bool/int substitutions.
        return raw == json.dumps(expected, sort_keys=True, separators=(",", ":")).encode("ascii")
    except INVALID:
        return False


def _ordinary_branch(branch):
    return (type(branch) is str and re.fullmatch(r"[a-zA-Z0-9][a-zA-Z0-9._/-]{0,199}", branch)
            and branch.lower() not in TRIAL_REFS
            and branch.lower() not in {"main", "coordinate/review-trial-base"}
            and not branch.lower().startswith(("trial/", "refs/"))
            and all(part and not part.startswith(".") and not part.lower().endswith((".", ".lock"))
                    and ".." not in part for part in branch.split("/")))


def _origin(observed, subject, trial, head_ref):
    """Compare authenticated issuer and PR observations. No credentials enter policy."""
    expected = dict(owner="JakeGreen2145", owner_id=35708120, repo=policy.REPO,
                    repository_id=REPOSITORY, head_repository_id=REPOSITORY,
                    app_id=APP, client_id="Iv23liAYPoChhSonbv8J", installation_id=INSTALLATION,
                    bot="ugevr-reviewer[bot]", bot_id=370965156, app_permissions=GRANTS,
                    installation_permissions=GRANTS, repository_ids=[REPOSITORY],
                    pr=subject.pr, head=subject.head, base=subject.base,
                    base_ref="coordinate/review-trial-base" if trial else "main",
                    state="open", draft=False)
    if trial:
        expected.update(head_ref="trial/app-review-canary", added=[TRIAL_PATH], auto_merge=False)
    else:
        if not _ordinary_branch(head_ref):
            return False
        expected.update(head_ref=head_ref)
    return type(observed) is dict and observed == expected and digest(observed) == digest(expected)


def _operations(grants, trial):
    # Opaque issuance records from trusted transport, never tokens or token hashes.
    if type(grants) is not dict or grants.keys() != OPERATIONS.keys():
        return False
    for op, (_, _, permission) in OPERATIONS.items():
        if not trial:
            permission = "checks"
        grant = grants[op]
        if not (type(grant) is dict and grant.keys() == {"issuance_id", "repository_ids", "permissions"}
                and positive(grant["issuance_id"]) and grant["repository_ids"] == [REPOSITORY]
                and grant["permissions"] == {"metadata": "read", permission: "write"}):
            return False
    return grants["review"]["issuance_id"] != grants["check"]["issuance_id"]


def evaluate(subject, paths, results, *, enabled, trial, observed, grants, assignment,
             decisions, pins, portable_sha256, scope, desktop, trusted, revoked, checked_at, now,
             head_ref=None):
    """Offline combined decision. The caller supplies one authenticated, current snapshot."""
    reasons = []
    try:
        if enabled is not True:
            reasons.append("DISABLED")
        if (type(trial) is not bool or not _origin(observed, subject, trial, head_ref)
                or not _operations(grants, trial)):
            reasons.append("INVALID_ISSUER_OR_GRANT")
        if trial and (subject.pr != 288 or subject.head != TRIAL_HEAD or subject.base != TRIAL_BASE
                      or portable_sha256 != TRIAL_FILE or subject.dependencies or paths != [TRIAL_PATH]
                      or assignment != TRIAL_ROLES or scope != "portable"):
            reasons.append("OUTSIDE_TRIAL")
        if not trial and any(path.lower() in TRIAL_PATHS or path.lower().startswith("docs/agents/review-trial")
                             for path in paths):
            reasons.append("TRIAL_ONLY")
        groups, checks = policy.plan(paths)
        if not subject.valid() or not paths or "unknown" in groups:
            reasons.append("INVALID_INPUT")
        if trial:
            if results.keys() != {"exact_file"} or results["exact_file"] is not True:
                reasons.append("FILE_VALIDATION_REQUIRED")
        elif (not valid_hash(portable_sha256) or results.keys() != checks
              or any(results[c] is not True for c in checks)):
            reasons.append("PORTABLE_FAILED")
        evidence = [portable_sha256]
        if "runtime" in groups:
            if desktop is None:
                reasons.append("DESKTOP_REQUIRED")
            elif desktop.base != subject.base:
                reasons.append("REBIND_REQUIRED")
            else:
                key = digest(desktop.receipt)
                if (scope != desktop.scope or trusted.get(key) != IDENTITY or key == portable_sha256
                        or not policy.verified(subject, "desktop", desktop, trusted, revoked)
                        or desktop.request_sha256 in TRIAL_EVIDENCE
                        or not TRIAL_EVIDENCE.isdisjoint(desktop.receipt["evidence_sha256"])
                        or not revoked.isdisjoint(desktop.receipt["evidence_sha256"])):
                    reasons.append("INVALID_EVIDENCE")
                evidence.append(key)
        elif scope != "portable" or desktop is not None:
            reasons.append("INVALID_EVIDENCE")
        current = dict(**asdict(subject), scope=scope, evidence_sha256=sorted(evidence))
        if not trial and _trial_material(current):
            reasons.append("TRIAL_ONLY")
        if decisions.keys() != OPERATIONS.keys() or pins.keys() != OPERATIONS.keys():
            reasons.append("INVALID_INPUT")
        for op in OPERATIONS:
            if not verify_decision(decisions.get(op), operation=op, current=current,
                                   assignment=assignment, pin=pins.get(op), revoked=revoked,
                                   checked_at=checked_at, now=now):
                reasons.append(op.upper() + "_DECISION_INVALID")
    except INVALID:
        reasons.append("INVALID_INPUT")
    return dict(name=policy.NAME, shadow=True, ready=not reasons, reasons=sorted(set(reasons)),
                required_checks={} if trial else dict(REQUIRED_CHECKS))


def matches_required_checks(readback, **snapshot):
    """Match normalized trusted observations to freshly verified production decisions."""
    try:
        if snapshot["trial"] is not False or not evaluate(**snapshot)["ready"]:
            return False
        if type(readback) is not dict or readback.keys() != REQUIRED_CHECKS.keys():
            return False
        for op, name in REQUIRED_CHECKS.items():
            check = readback[op]
            expected = dict(name=name, app_id=APP, installation_id=INSTALLATION,
                            repository_id=REPOSITORY, head_sha=snapshot["subject"].head,
                            status="completed", conclusion="success", external_id=snapshot["pins"][op])
            if check != expected or digest(check) != digest(expected):
                return False
        return True
    except INVALID:
        return False
