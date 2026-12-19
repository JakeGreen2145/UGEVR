"""Offline v1 receipt verifier. Authority comes from the caller's current App registry."""
import hashlib
import json
import re

REPO = "JakeGreen2145/UGEVR"
PROFILES = ["frame", "index", "quest2", "quest3", "quest3s"]
IDENTITY = ("app_id", "installation_id", "repository_id")
BINDING = {"repo", "pr", "head", "base", "dependencies", "kind", "scope",
           "request_sha256", "attempt"}
FIELDS = BINDING.union(IDENTITY, {"version", "evidence_sha256", "cleanup", "profiles", "verdict"})
INVALID = (TypeError, ValueError, KeyError, IndexError, AttributeError, RecursionError, OverflowError)


def digest(value):
    data = json.dumps(value, ensure_ascii=True, allow_nan=False, sort_keys=True, separators=(",", ":"))
    return hashlib.sha256(data.encode("ascii")).hexdigest()


def positive(value):
    return type(value) is int and 0 < value <= 2**63 - 1


def valid_hash(value, size=64):
    return type(value) is str and re.fullmatch(f"[0-9a-f]{{{size}}}", value) is not None


def valid_binding(value):
    if type(value) is not dict or value.keys() != BINDING:
        return False
    deps = value["dependencies"]
    scope = value["scope"]
    return (
        value["repo"] == REPO and positive(value["pr"]) and positive(value["attempt"])
        and valid_hash(value["head"], 40) and valid_hash(value["base"], 40)
        and valid_hash(value["request_sha256"])
        and type(deps) is dict and all(
            type(key) is str and re.fullmatch("[a-z0-9][a-z0-9._-]{0,95}", key)
            and valid_hash(commit, 40) for key, commit in deps.items())
        and (scope == "review" and value["kind"] == "review"
             or scope in ("controlled", "simulated", "gameplay") and value["kind"] == "desktop")
    )


def verify(receipt, expected, *, trusted, revoked):
    """Require an independently pinned live receipt digest and its authenticated identity."""
    try:
        if type(trusted) is not dict:
            return False
        return _matches(receipt, expected, trusted.get(digest(receipt)), revoked)
    except INVALID:
        return False


def _matches(receipt, expected, identity, revoked):
    try:
        if type(receipt) is not dict or receipt.keys() != FIELDS or not valid_binding(expected):
            return False
        binding = {k: receipt[k] for k in BINDING}
        if not valid_binding(binding) or binding != expected:
            return False
        evidence = receipt["evidence_sha256"]
        if (type(evidence) is not list or not evidence or not all(map(valid_hash, evidence))
                or evidence != sorted(set(evidence))):
            return False
        if type(revoked) not in (set, frozenset) or not all(map(valid_hash, revoked)):
            return False
        key = digest(receipt)
        gameplay = binding["scope"] == "gameplay"
        return (
            type(identity) is tuple and len(identity) == 3 and all(map(positive, identity))
            and all(positive(receipt[k]) for k in IDENTITY)
            and tuple(receipt[k] for k in IDENTITY) == identity and key not in revoked
            and type(receipt["version"]) is int and receipt["version"] == 1
            and receipt["verdict"] == "passed"
            and receipt["cleanup"] is (binding["kind"] == "desktop")
            and receipt["profiles"] == (PROFILES if gameplay else [])
            and (not gameplay or len(evidence) >= 11)
        )
    except INVALID:
        return False
