"""V3. Load only from the authenticated base, with independently authenticated inputs."""
from fnmatch import fnmatchcase
import json
from pathlib import Path
import re
import subprocess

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
STORED_PROBE = "diagnostics/UnityAttachment/stored_probe.py"
STORED_TEST = "diagnostics/UnityAttachment/test_stored_replay.py"

FEATURES = {
    "258": {
        "anchors": [
            "src/OpenXRD3D11Depth.cs",
            "tests/native/OpenXRDepthProbe.h"
        ],
        "paths": [
            "diagnostics/UnityOpenXR/BuildOpenXRProbe.cs",
            "diagnostics/UnityOpenXR/OpenXRProbe.cs",
            "docs/openxr-d3d11-depth.md",
            "docs/openxr-d3d11-host.md",
            "scripts/Build-OpenXRProbeLoader.ps1",
            "scripts/Read-UnityMatchedDepthEvidence.ps1",
            "scripts/Read-UnityOpenXRProbe.ps1",
            "scripts/Test-OpenXRDepth.ps1",
            "scripts/Test-OpenXRProbeLoader.ps1",
            "scripts/Test-UnityMatchedDepthEvidence.ps1",
            "scripts/Test-UnityOpenXRProbe.ps1",
            "scripts/Test-UnityOpenXRProbeReport.ps1",
            "src/OpenXRBuiltInEyes.cs",
            "src/OpenXRD3D11Depth.cs",
            "src/OpenXRD3D11Frame.cpp",
            "src/OpenXRD3D11Frame.h",
            "src/OpenXRD3D11Handoff.cpp",
            "src/OpenXRD3D11Handoff.h",
            "src/OpenXRD3D11Host.cpp",
            "src/OpenXRD3D11Host.cs",
            "src/OpenXRD3D11Instance.cpp",
            "src/OpenXRD3D11Instance.h",
            "src/OpenXRD3D11Scheduler.cs",
            "src/OpenXRD3D11Session.cpp",
            "src/OpenXRD3D11Session.h",
            "src/OpenXRD3D11Transfer.cpp",
            "src/OpenXRD3D11Transfer.h",
            "src/OpenXRFrame.cpp",
            "src/OpenXRFrame.h",
            "src/OpenXRInstance.h",
            "src/UnityVRInjector.csproj",
            "tests/OpenXRBuiltInSurface.cs",
            "tests/OpenXRDepthContract.cs",
            "tests/OpenXRProbeRefusalContract.cs",
            "tests/native/OpenXRDepthContract.cpp",
            "tests/native/OpenXRDepthProbe.h",
            "tests/native/OpenXRProbeContract.cpp",
            "tests/native/OpenXRProbeLoader.cpp"
        ],
        "tests": [
            "controller",
            "depth-evidence",
            "depth-warp",
            "openxr-depth",
            "probe-compile",
            "probe-loader",
            "probe-report"
        ]
    },
    "286": {
        "anchors": [
            "controller/UGEVR.Controller/ChartRestart.cs"
        ],
        "paths": [
            "controller/UGEVR.Controller/ChartConnection.cs",
            "controller/UGEVR.Controller/ChartReceipt.cs",
            "controller/UGEVR.Controller/ChartRestart.cs",
            "controller/UGEVR.Controller/HostedChart.cs",
            "diagnostics/Il2CppHostedStereo/ReceiverOffline/Program.cs",
            "diagnostics/Il2CppHostedStereo/ReceiverOffline/ReceiverOffline.csproj",
            "diagnostics/Il2CppHostedStereo/ReceiverOffline/Restart.cs",
            "diagnostics/Il2CppHostedStereo/capture_chart.py",
            "diagnostics/Il2CppHostedStereo/restart.md",
            "diagnostics/Il2CppHostedStereo/test_capture_chart.py",
            "diagnostics/Il2CppHostedStereo/test_chart_cli.py"
        ],
        "tests": [
            "chart-offline",
            "chart-restart",
            "controller"
        ]
    },
    "291": {
        "anchors": [
            "src/Injector.OpenXRActions.cs",
            "src/OpenXRActionExports.h",
            "src/OpenXRActionMailbox.h",
            "src/OpenXRActionRoute.cs"
        ],
        "paths": [
            "diagnostics/UnityOpenXR/OpenXRProbe.cs",
            "docs/openxr-action-client.md",
            "docs/openxr-actions.md",
            "scripts/Build-OpenXRD3D11Host.ps1",
            "scripts/Build-OpenXRProbeLoader.ps1",
            "scripts/Package-DevelopmentDistribution.ps1",
            "scripts/Read-UnityOpenXRActions.ps1",
            "scripts/Test-OpenXRActionHost.ps1",
            "scripts/Test-UnityOpenXRProbe.ps1",
            "src/Injector.OpenXR.cs",
            "src/Injector.OpenXRActions.cs",
            "src/OpenXRActionExports.h",
            "src/OpenXRActionMailbox.h",
            "src/OpenXRActionRoute.cs",
            "src/OpenXRActions.cpp",
            "src/OpenXRActions.h",
            "src/OpenXRBuiltInEyes.cs",
            "src/OpenXRD3D11Host.cpp",
            "src/OpenXRD3D11Host.cs",
            "src/OpenXRD3D11Scheduler.cs",
            "tests/OpenXRActionHostContract.cs",
            "tests/native/OpenXRActionDevice.cpp",
            "tests/native/OpenXRActionScript.h",
            "tests/native/OpenXRProbeContract.cpp",
            "tests/native/OpenXRProbeLoader.cpp",
            "tests/native/OpenXRProbePixels.h"
        ],
        "tests": [
            "actions-offline",
            "controller",
            "openxr-actions",
            "probe-compile",
            "probe-loader",
            "probe-report"
        ]
    },
    "292": {
        "anchors": [
            "diagnostics/UnityV5Mono/BuildV5Player.cs",
            "diagnostics/UnityV5Mono/Check.ps1",
            "diagnostics/UnityV5Mono/Loader.inl",
            "diagnostics/UnityV5Mono/V5PlayerProbe.cs",
            "src/Injector.V5.cs",
            "src/V5MonoHost.inl",
            "src/V5MonoOptions.cs"
        ],
        "paths": [
            "diagnostics/UnityV5Copy/Copy.cpp",
            "diagnostics/UnityV5Mono/BuildV5Player.cs",
            "diagnostics/UnityV5Mono/Check.ps1",
            "diagnostics/UnityV5Mono/Loader.inl",
            "diagnostics/UnityV5Mono/Prepare.ps1",
            "diagnostics/UnityV5Mono/V5PlayerProbe.cs",
            "diagnostics/UnityV5Mono/Validation.md",
            "diagnostics/UnityV5Mono/XRSettings.cs",
            "diagnostics/UnityV5Mono/observe.py",
            "diagnostics/UnityV5Mono/test_observe.py",
            "diagnostics/UnityV5Scripted/Script.cpp",
            "diagnostics/UnityV5Transport/Checks.inl",
            "diagnostics/UnityV5Transport/ManagedChecks.cs",
            "docs/v5-mono.md",
            "scripts/Package-V5Mono.ps1",
            "src/Injector.OpenXR.cs",
            "src/Injector.V5.cs",
            "src/V5MonoHost.inl",
            "src/V5MonoOptions.cs",
            "src/V5RenderTransport.cpp",
            "src/V5StereoCamera.cs"
        ],
        "tests": [
            "controller",
            "v5-camera",
            "v5-mono",
            "v5-mono-offline",
            "v5-transport"
        ]
    },
    "705": {
        "anchors": [
            "diagnostics/UguiPointer/BuildPointerGame.cs",
            "diagnostics/UguiPointer/PointerGame.cs"
        ],
        "paths": [
            "diagnostics/UguiPointer/BuildPointerGame.cs",
            "diagnostics/UguiPointer/PointerGame.cs",
            "diagnostics/UguiPointer/Prepare.ps1",
            "diagnostics/UguiPointer/SentinelModule.cs",
            "diagnostics/UguiPointer/test_verify.py",
            "diagnostics/UguiPointer/verify.py",
            "docs/ugui-pointer.md"
        ],
        "tests": ["ugui-pointer-visible-d3d11"]
    }
}
STORED_REPLAY_DELTA = {
    "diagnostics/UnityAttachment/stored_probe.py": [
        "100644",
        "100644",
        "aca9965540b64d53dba3b95f963e1f276fdb4b66",
        "8bc47d4b559717f791922edbd4959afa361ee8fb",
        "M"
    ],
    "diagnostics/UnityAttachment/test_stored_replay.py": [
        "000000",
        "100644",
        "0000000000000000000000000000000000000000",
        "d04e53a2d5def0c4f5e6a86be6c2ec5bc44919d8",
        "A"
    ]
}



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
    for pr, feature in FEATURES.items():
        _require(re.fullmatch("[1-9][0-9]*", pr) and _fields(feature, "paths anchors tests"))
        for key in ("paths", "anchors", "tests"):
            values = feature[key]
            _require(_strings(values) and values and values == sorted(set(values)))
        _require(all(policy.category(path) != "unknown" for path in feature["paths"])
                 and set(feature["anchors"]) <= set(feature["paths"])
                 and set(feature["tests"]) <= c["tests"].keys()
                 and any(c["tests"][name]["resource"] != "repo" for name in feature["tests"]))
    for path, status, mode in ((STORED_PROBE, "M", "100644"), (STORED_TEST, "A", "000000")):
        row = STORED_REPLAY_DELTA[path]
        _require(_strings(row) and len(row) == 5 and row[0] == mode and row[1] == "100644"
                 and all(valid_hash(blob, 40) for blob in row[2:4]) and row[4] == status
                 and (row[2] == "0" * 40) == (mode == "000000") and row[3] != "0" * 40)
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


def _stored_replay_only(subject):
    delta = STORED_REPLAY_DELTA
    if subject["pr"] != 324 or subject["paths"] != sorted(delta) or subject["dependencies"]:
        return False
    base, head = subject["base"], subject["head"]
    try:
        if policy.git("merge-base", "--all", base, head).splitlines() != [base]:
            return False
        raw = policy.git("diff", "--raw", "--no-abbrev", "--no-renames", "-z", base, head)
    except (OSError, ValueError, subprocess.SubprocessError):
        return False
    expected = "".join(f":{' '.join(delta[path])}\0{path}\0" for path in sorted(delta))
    return raw == expected


def _plan(subject, canary):
    _require(digest(CATALOG) == CATALOG_SHA256)
    _subject(subject, canary)
    selected = {row["test"] for row in CATALOG["historical"].values()
                if row["pr"] == subject["pr"] and row["head"] == subject["head"]}
    paths = set(subject["paths"])
    feature = FEATURES.get(str(subject["pr"]))
    scoped = bool(feature and paths.intersection(feature["anchors"]))
    unknown = (not scoped or bool(paths.difference(feature["paths"]))) if feature else (
        not selected and any(row["pr"] == subject["pr"] for row in CATALOG["historical"].values()))
    # An additional feature anchor must never disappear behind the PR's own
    # route, even if the expanded scope still requires triage.
    for other in FEATURES.values() if feature else ():
        if paths.intersection(other["anchors"]):
            selected.update(name for name in other["tests"] if CATALOG["tests"][name]["resource"] != "repo")
            if other is not feature:
                unknown = True
    stored_replay_only = _stored_replay_only(subject)
    for path in subject["paths"]:
        hits = {key for key, task in CATALOG["tests"].items()
                if any(fnmatchcase(path.lower(), glob.lower()) for glob in task["paths"])}
        if scoped and path in feature["paths"]:
            hits.update(feature["tests"])
        if stored_replay_only and path == STORED_PROBE:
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
