"""V3. Load only from the authenticated base, with independently authenticated inputs."""
from fnmatch import fnmatchcase
import json
from pathlib import Path
import re

from tools.validation_queue.publisher import digest, positive, valid_hash
from . import policy, single_app

NAME = "UGEVR / readiness"
CANARY_REF = "trial/readiness-v3-worker"
CANARY_PATH = "docs/agents/review-trial-v3.md"
CANARY_AUTHOR = "mcp:launch:730a609408cda66ce42dfd22a55a1283cc1ecc7a12f4e2f8b28293eb468452ac"
CANARY_REVIEWER = "mcp:launch:10aef40a62129239dacead6f1a39350c2708b95312e2f8e6a2f6dc4703b7ad4f"
ID = re.compile("[a-z0-9][a-z0-9._-]{0,95}")
ACTOR = re.compile("[a-z0-9][a-z0-9._:-]{0,127}")
INVALID = (TypeError, ValueError, AttributeError, KeyError, OverflowError, RecursionError)


def _fields(obj, names):
    return type(obj) is dict and obj.keys() == set(names.split())


def _strings(items):
    return type(items) is list and all(type(v) is str and v for v in items)


def _require(value):
    if not value:
        raise ValueError("invalid trusted routing data")


def load_catalog(raw):
    c = json.loads(raw, object_pairs_hook=single_app._unique_object)
    _require(_fields(c, "version tests historical hosted") and type(c["version"]) is int
             and c["version"] == 3 and type(c["tests"]) is dict and c["tests"]
             and type(c["historical"]) is dict and _strings(c["hosted"])
             and c["hosted"] == sorted(set(c["hosted"])))
    for name, task in c["tests"].items():
        _require(ID.fullmatch(name) and _fields(task, "resource argv paths held")
                 and task["resource"] in {"repo", "gpu", "singleton", "shared"}
                 and type(task["held"]) is bool and _strings(task["paths"])
                 and all(not set("?[]\\").intersection(p) for p in task["paths"])
                 and _strings(task["argv"]))
        if task["resource"] == "repo":
            _require(task["paths"] and not task["held"] and task["argv"]
                     and task["argv"][0] in {"python", "dotnet", "@links", "@integrity", "@syntax"})
        else:
            _require(not task["argv"])  # Never a launch instruction.
    for key, old in c["historical"].items():
        _require(ID.fullmatch(key) and _fields(old, "pr head test") and positive(old["pr"])
                 and valid_hash(old["head"], 40) and old["test"] in c["tests"]
                 and c["tests"][old["test"]]["resource"] != "repo")
    return c


CATALOG = load_catalog(Path(__file__).with_name("catalog.json").read_bytes())
CATALOG_SHA256 = digest(CATALOG)


def _subject(s, canary):
    _require(_fields(s, "repo pr head base head_ref paths dependencies")
             and s["repo"] == policy.REPO and positive(s["pr"])
             and valid_hash(s["base"], 40) and valid_hash(s["head"], 40) and s["base"] != s["head"]
             and (canary or single_app._ordinary_branch(s["head_ref"]))
             and s["head_ref"].lower() != "coordinate/readiness-v3-base"
             and _strings(s["paths"]) and s["paths"] and s["paths"] == sorted(set(s["paths"]))
             and type(s["dependencies"]) is dict
             and all(ID.fullmatch(k) and valid_hash(v, 40) for k, v in s["dependencies"].items())
             and not single_app._trial_material(dict(s, evidence_sha256=[])))


def plan(subject):
    """Union every applicable test. No exclusions, labels or caller-selected suites."""
    return _plan(subject, False)


def canary_plan(subject, subject_sha256):
    """Separate nonmergeable proof only. The external profile pins both refs and file."""
    _require(digest(subject) == subject_sha256 and subject["head_ref"] == CANARY_REF
             and subject["paths"] == [CANARY_PATH] and subject["dependencies"] == {})
    route = _plan(subject, True)
    _require(route["route"] == "repo" and route["tests"] == ["integrity", "links"])
    return route


def _plan(subject, canary):
    _require(digest(CATALOG) == CATALOG_SHA256)
    _subject(subject, canary)
    selected = {row["test"] for row in CATALOG["historical"].values()
                if row["pr"] == subject["pr"] and row["head"] == subject["head"]}
    # A new head for an assigned PR needs trusted reclassification.
    unknown = not selected and any(row["pr"] == subject["pr"] for row in CATALOG["historical"].values())
    # Independently reviewed parser-only delta. The same file also launches
    # players, so every other revision retains its ordinary GPU mapping.
    stored_probe = "diagnostics/UnityAttachment/stored_probe.py"
    stored_replay_only = (
        subject["pr"] == 324 and subject["head"] == "3f3dc3fc17cf32b312f208792542fbc680b650c1"
        and subject["paths"] == [stored_probe, "diagnostics/UnityAttachment/test_stored_replay.py"]
        and not subject["dependencies"]
    )
    for path in subject["paths"]:
        hits = {key for key, task in CATALOG["tests"].items()
                if any(fnmatchcase(path.lower(), glob.lower()) for glob in task["paths"])}
        if stored_replay_only and path == stored_probe:
            hits.remove("stored-attachment-d3d11")
            hits.add("stored-attachment-replay")
        # Parsing a file and checking the repository-wide evidence pin don't
        # exercise its behavior. Check every path before unioning the suites.
        if (hits <= {"syntax", "integrity"} or policy.category(path) == "unknown"
                or path.lower() in single_app.TRIAL_PATHS
                or (path.lower().startswith(".github/workflows/") and path.lower().endswith((".yml", ".yaml")))
                or (not canary and path.lower().startswith("docs/agents/review-trial"))):
            unknown = True
        selected.update(hits)
    repo = {key for key in selected if CATALOG["tests"][key]["resource"] == "repo"}
    exclusive = selected - repo
    route = "mixed" if repo and exclusive else "exclusive" if exclusive else "repo"
    return dict(version=3, name=NAME, repo=policy.REPO, pr=subject["pr"], head=subject["head"],
                base=subject["base"], route="triage" if unknown else route, tests=sorted(repo),
                exclusive=sorted(exclusive), hosted=list(CATALOG["hosted"]),
                catalog_sha256=CATALOG_SHA256, subject_sha256=digest(subject))


def exclusive_test(subject, plan_sha256, test_id):
    """Positive eligibility only. The queue independently verifies readiness and authority."""
    try:
        route = plan(subject)
        if route["route"] in {"exclusive", "mixed"} and digest(route) == plan_sha256:
            if test_id in route["exclusive"]:
                task = CATALOG["tests"][test_id]
                if not task["held"]:
                    return dict(task, paths=list(task["paths"]), argv=[])
    except INVALID:
        pass
    return None


def _actor(actor):
    return type(actor) is str and ACTOR.fullmatch(actor) and actor not in single_app.RESERVED


def _hash(value):
    return valid_hash(value) and value not in single_app.TRIAL_EVIDENCE


def _outcomes(data, author, ids, pin, key):
    if not (_fields(data, "actor plan_sha256 results") and data["actor"] == author
            and data["plan_sha256"] == key and _hash(pin) and digest(data) == pin
            and type(data["results"]) is dict and data["results"].keys() == set(ids)):
        return False
    for name, result in data["results"].items():
        if not (_fields(result, "argv_sha256 exit_code output_sha256")
                and result["argv_sha256"] == digest(CATALOG["tests"][name]["argv"])
                and type(result["exit_code"]) is int and result["exit_code"] == 0
                and _hash(result["output_sha256"])):
            return False
    return True


def _records(records, pins, ids, key):
    return (type(records) is dict and type(pins) is dict and records.keys() == pins.keys() == set(ids)
            and all(_hash(pins[k]) and digest(v) == pins[k] and v["plan_sha256"] == key
                    for k, v in records.items()))


def evaluate(subject, **inputs):
    """Pins come from current authenticated sources, outside all candidate control."""
    return _evaluate(subject, None, **inputs)


def evaluate_canary(subject, subject_sha256, **inputs):
    if not valid_hash(subject_sha256):
        return dict(name=NAME, version=3, route="triage", ready=False, reasons=["INVALID_INPUT"])
    return _evaluate(subject, subject_sha256, **inputs)


def _evaluate(subject, canary_pin, *, author=None, reviewer=None, review=None, outcomes=None,
              hosted=None, exclusive=None, pins=None, **extra):
    try:
        _require(not extra)
        if canary_pin is None:
            route = plan(subject)
        else:
            _require(author == CANARY_AUTHOR and reviewer == CANARY_REVIEWER)
            route = canary_plan(subject, canary_pin)
        key = digest(route)
        reasons = []
        if route["route"] == "triage":
            reasons.append("TRIAGE_REQUIRED")
        if route["hosted"]:
            # No trusted workflow registry exists yet. Job names alone cannot qualify.
            reasons.append("HOSTED_REGISTRY_REQUIRED")
        _require(_fields(pins, "review outcomes hosted exclusive"))
        if not (_actor(author) and _actor(reviewer) and author != reviewer
                and review == dict(plan_sha256=key, actor=reviewer, decision="approved")
                and _hash(pins["review"]) and digest(review) == pins["review"]):
            reasons.append("REVIEW_REQUIRED")
        if not _outcomes(outcomes, author, route["tests"], pins["outcomes"], key):
            reasons.append("TESTS_REQUIRED")
        if not (_records(hosted, pins["hosted"], route["hosted"], key)
                and all(_fields(row, "plan_sha256 run_id job_id conclusion")
                        and positive(row["run_id"]) and positive(row["job_id"])
                        and row["conclusion"] == "success" for row in hosted.values())):
            reasons.append("HOSTED_REQUIRED")
        if any(CATALOG["tests"][k]["held"] for k in route["exclusive"]):
            reasons.append("HOLD")
        if not (_records(exclusive, pins["exclusive"], route["exclusive"], key)
                and all(_fields(row, "plan_sha256 request_sha256 attempt scope validator evidence_sha256 verdict")
                        and row["scope"] == name and _actor(row["validator"])
                        and row["validator"] not in {author, reviewer}
                        and _hash(row["request_sha256"]) and positive(row["attempt"])
                        and _hash(row["evidence_sha256"]) and row["verdict"] == "passed"
                        for name, row in exclusive.items())
                and len({x["evidence_sha256"] for x in exclusive.values()}) == len(exclusive)):
            reasons.append("EXCLUSIVE_REQUIRED")
        return dict(route, ready=not reasons, reasons=sorted(reasons))
    except INVALID:
        return dict(name=NAME, version=3, route="triage", ready=False, reasons=["INVALID_INPUT"])
