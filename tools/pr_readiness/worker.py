"""Run unprivileged in the implementation worker's disposable, reviewed checkout."""
import argparse
import ast
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[2]
OFFLINE = "tools/pr_readiness/openxr_offline.py"
INSPECTION = "tools/pr_readiness/inspection_offline.py"
if __name__ == "__main__":
    if not (sys.flags.isolated and sys.flags.no_site and sys.dont_write_bytecode):
        sys.exit("Use python -I -S -B with the reviewed base runner")
    sys.path.insert(0, str(ROOT))

from tools.pr_readiness import policy, replay, routing
from tools.validation_queue.publisher import digest


def require(value, message):
    if not value:
        raise ValueError(message)


def executable(name):
    path = sys.executable if name == "python" else shutil.which(name)
    require(path and Path(path).is_absolute() and not Path(path).resolve().is_relative_to(Path.cwd()),
            "missing or candidate-local executable")
    return path


def git(*args):
    return subprocess.check_output([executable("git"), "--no-replace-objects", *args])


def verify_base(base):
    """Compare protected installation with exact base blobs before any candidate test."""
    require(policy.SHA.fullmatch(base) and not ROOT.is_relative_to(Path.cwd()), "separate base required")
    workflows = git("ls-tree", "-r", "--name-only", "-z", base, "--", ".github/workflows/")
    require(not any(path.lower().endswith((b".yml", b".yaml")) for path in workflows.split(b"\0")),
            "hosted workflow identity review required")
    files = ["tools/pr_readiness/" + name for name in (
        "worker.py", "routing.py", "policy.py", "replay.py", "catalog.json",
        "single_app.py", "trial_exclusions.json")]
    files.append("tools/validation_queue/publisher/__init__.py")
    files.append(OFFLINE)
    files.append(INSPECTION)
    for name in files:
        source = ROOT / name
        require(source.resolve() == source and source.read_bytes().replace(b"\r\n", b"\n")
                == git("show", base + ":" + name).replace(b"\r\n", b"\n"), "base policy mismatch")


def check_tree(subject):
    require(git("rev-parse", "--show-prefix").strip() == b"", "run at checkout root")
    require(git("rev-parse", "HEAD").decode().strip() == subject["head"], "wrong head")
    require(not git("status", "--porcelain", "--untracked-files=all"), "dirty checkout")
    require(sorted(policy.changes(subject["base"], subject["head"])) == subject["paths"],
            "incomplete diff")


def syntax(subject):
    tracked = set(git("ls-tree", "-rz", "--name-only", subject["head"]).decode().split("\0"))
    for path in subject["paths"]:
        if path not in tracked:
            continue
        suffix = Path(path).suffix.lower()
        if suffix not in {".py", ".json", ".ps1", ".csproj", ".props", ".xml"}:
            continue
        raw = git("show", subject["head"] + ":" + path)
        if suffix == ".py":
            ast.parse(raw, filename=path)
        elif suffix == ".json":
            json.loads(raw, object_pairs_hook=routing.single_app._unique_object)
        elif suffix == ".ps1":
            script = ("$e=$null; $t=$null; [void][System.Management.Automation.Language.Parser]::"
                      "ParseInput([Console]::In.ReadToEnd(),[ref]$t,[ref]$e); if($e.Count){exit 1}")
            subprocess.run([executable("powershell"), "-NoProfile", "-NonInteractive", "-Command", script],
                           input=raw, check=True, timeout=60)
        else:
            ET.fromstring(raw)


def builtin(command, subject):
    if command == "@syntax":
        syntax(subject)
    elif command == "@links":
        require(not list(replay.broken_links(subject["head"])), "broken local Markdown link")
    elif command == "@integrity":
        require(git("rev-parse", subject["head"] + ":docs/validation.json").strip()
                == b"303bec2bafa2ed281a695fa9af1f4fc1c4bd4be3", "historical evidence changed")
        require(replay.retained_exclusions(subject["base"], subject["head"]), "removed trial exclusion")
        path = "tools/pr_readiness/catalog.json"
        source = replay.policy_source(subject["base"], subject["head"], path)
        routing.load_catalog(git("show", source + ":" + path))
    else:
        raise ValueError("unknown builtin")
    return json.dumps([command, digest(subject), "passed"], separators=(",", ":")).encode()


def command_output(argv):
    command = [executable(argv[0]), *argv[1:]]
    if argv[:4] == ["python", "-I", "-S", "-B"] and len(argv) >= 5 and argv[4] in {OFFLINE, INSPECTION}:
        command[4] = str(ROOT / argv[4])
    unit = argv[:4] == ["python", "-B", "-m", "unittest"]
    if unit:
        # Resolve the test harness before adding candidate imports in this child only.
        command = [command[0], "-I", "-B", "-c",
                   "import unittest,sys,site; sys.path.extend([site.getusersitepackages(), '.']); "
                   "unittest.main(module=None)", *argv[4:]]
    result = subprocess.run(command, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE,
                            stderr=subprocess.STDOUT, timeout=300)
    raw = result.stdout
    if result.returncode or (unit and not (re.search(rb"Ran [1-9][0-9]* tests? in ", raw)
                                          and raw.strip().endswith(b"OK"))):
        raise ValueError("failed, empty or skipped test suite")
    return raw


def execute(subject, author, canary_pin=None):
    def classify():
        if canary_pin is None:
            return routing.plan(subject)
        require(author == routing.CANARY_AUTHOR, "wrong canary author")
        return routing.canary_plan(subject, canary_pin)

    route = classify()
    require(route["route"] != "triage" and routing._actor(author), "scope needs triage")
    check_tree(subject)
    results = {}
    for name in route["tests"]:
        task = routing.CATALOG["tests"][name]
        require(task["resource"] == "repo" and not task["held"], "exclusive test in worker plan")
        argv = task["argv"]
        print("Running", name, file=sys.stderr)
        raw = builtin(argv[0], subject) if argv[0].startswith("@") else command_output(argv)
        results[name] = dict(argv_sha256=digest(argv), exit_code=0,
                             output_sha256=hashlib.sha256(raw).hexdigest())
        print(name, results[name]["output_sha256"], file=sys.stderr)
    check_tree(subject)
    require(classify() == route, "plan changed")
    return dict(actor=author, plan_sha256=digest(route), results=results)


def main():
    parser = argparse.ArgumentParser()
    for name in ("base", "head", "author", "head-ref", "pr"):
        parser.add_argument("--" + name, required=True, type=int if name == "pr" else str)
    parser.add_argument("--dependencies", default="{}")
    parser.add_argument("--canary-subject-sha256")
    args = parser.parse_args()
    os.environ["GIT_NO_REPLACE_OBJECTS"] = "1"
    verify_base(args.base)
    subject = dict(repo=policy.REPO, pr=args.pr, head=args.head, base=args.base,
                   head_ref=args.head_ref, paths=sorted(policy.changes(args.base, args.head)),
                   dependencies=json.loads(args.dependencies, object_pairs_hook=routing.single_app._unique_object))
    outcomes = execute(subject, args.author, args.canary_subject_sha256)
    verify_base(args.base)
    print(json.dumps(dict(subject=subject, outcomes=outcomes), sort_keys=True, separators=(",", ":")))


if __name__ == "__main__":
    try:
        main()
    except Exception as error:
        sys.exit("Worker checks blocked: " + type(error).__name__ + " " + str(error))
