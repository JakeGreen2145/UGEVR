"""Historical V1 replay only. Use the trusted base worker for resource-based routing."""
import argparse
import json
import posixpath
import re
import subprocess
import sys
from urllib.parse import unquote, urlsplit

from .policy import NAME, Subject, changes, evaluate, git, plan


def unit(*names):
    return [sys.executable, "-m", "unittest", *names]


def policy_source(base, head, path):
    """Untouched policy stays at the current base, including on pre-policy forks."""
    delta = changes(base, head)
    if any(p != path and p.casefold() == path.casefold() for p in delta):
        raise ValueError("ambiguous policy path")
    return head if path in delta else base


def retained_exclusions(base, head):
    """Validate inert data only. The candidate registry cannot confer authority."""
    from .single_app import _registry

    path = "tools/pr_readiness/trial_exclusions.json"
    source = policy_source(base, head, path)
    new = _registry(git("show", source + ":" + path))
    if not git("ls-tree", base, "--", path):
        return True  # Initial introduction of the registry.
    old = _registry(git("show", base + ":" + path))
    return all(before <= after for before, after in zip(old, new, strict=True))


COMMANDS = {
    "evidence": unit("tests.test_smoke_evidence", "tests.test_release_readiness",
                     "tests.test_compatibility_matrix"),
    "policy": unit("tools.pr_readiness.test_policy", "tools.pr_readiness.test_single_app"),
    "saves": unit("tests.test_smoke_saves"),
    "queue": unit("tools.validation_queue.test_queue", "tools.validation_queue.test_smoke_integration"),
    "controller": ["dotnet", "build", "controller/UGEVR.Controller", "-p:NuGetAudit=false"],
    "authoring": ["dotnet", "run", "--project", "tests/AuthoringOperations", "-p:NuGetAudit=false"],
    "spectator": ["dotnet", "run", "--project", "tests/Spectator", "-p:NuGetAudit=false"],
}


def broken_links(head):
    files = set(git("ls-tree", "-rz", "--name-only", head).split("\0")[:-1])
    targets = files | {p[:i] for p in files for i, c in enumerate(p) if c == "/"}
    for path in sorted(files):
        if not path.endswith(".md"):
            continue
        body = git("show", head + ":" + path)
        for match in re.finditer(r"\]\(\s*<?([^)\s>]+)", body):
            url = urlsplit(match[1])
            if url.scheme or url.netloc or not url.path:
                continue
            dest = unquote(url.path)
            source = "" if dest.startswith("/") else posixpath.dirname(path)
            target = posixpath.normpath(posixpath.join(source, dest.lstrip("/")))
            if target != "." and target not in targets:
                yield path, dest


def portable(head, checks):
    results = {}
    for check in sorted(checks):
        try:
            if check == "links":
                broken = list(broken_links(head))
                for link in broken:
                    print("Broken link", ascii(link), file=sys.stderr)
                results[check] = not broken
            elif check == "evidence" and git("rev-parse", head + ":docs/validation.json").strip() != (
                    "303bec2bafa2ed281a695fa9af1f4fc1c4bd4be3"):
                # This is historical evidence, never a receipt for the candidate.
                results[check] = False
            else:
                result = subprocess.run(COMMANDS[check], timeout=240, stdout=sys.stderr)
                results[check] = result.returncode == 0
        except (OSError, subprocess.SubprocessError, ValueError):
            results[check] = False
    return results


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--pr", type=int, required=True)
    parser.add_argument("--base", required=True)
    parser.add_argument("--head", required=True)
    parser.add_argument("--run-portable", action="store_true")
    parser.add_argument("--portable-only", action="store_true")
    try:
        args = parser.parse_args()
        subject = Subject(args.pr, args.head, args.base, {})
        if not subject.valid():
            raise ValueError
        paths = changes(subject.base, subject.head)
        results = {}
        if args.run_portable:
            if git("rev-parse", "HEAD").strip() != args.head or git("status", "--porcelain"):
                raise ValueError
            results = portable(subject.head, plan(paths)[1])
            if not retained_exclusions(subject.base, subject.head):
                results["policy"] = False
        # No authenticated channel in shadow CLI. Never load trust from the PR.
        report = evaluate(subject, paths, results, {}, trusted={}, revoked=set())
        print(json.dumps(report, sort_keys=True))
        if args.portable_only and args.run_portable:
            return int(not paths or "unknown" in report["groups"] or bool(report["failed"]))
        return int(not report["ready"])
    except (Exception, SystemExit):
        print(json.dumps(dict(name=NAME, shadow=True, ready=False, reasons=["INVALID_INPUT"])))
        return 1


if __name__ == "__main__":
    sys.exit(main())
