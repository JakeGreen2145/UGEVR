"""Lean offline check runner and GitHub PR helper.

Selects fast, deterministic local checks directly from changed files (no catalog
tables or SHA manifests), prints a crisp pass/fail summary, and optionally opens
or comments on the GitHub PR via `gh`.
"""

from __future__ import annotations

import argparse
from dataclasses import asdict, dataclass
import json
import os
from pathlib import Path
import py_compile
import re
import shutil
import subprocess
import sys
import time
from typing import Sequence
from urllib.parse import unquote

LINK_RE = re.compile(r"\[[^\]]*\]\(([^)#\s]+)")
DOTNET_ENV = {
    "MSBUILDDISABLENODEREUSE": "1",
    "DOTNET_CLI_TELEMETRY_OPTOUT": "1",
}


@dataclass(frozen=True)
class CheckPlan:
    name: str
    kind: str  # "py_compile", "json", "md_links", "command"
    argv: tuple[str, ...] = ()
    targets: tuple[str, ...] = ()


@dataclass
class CheckResult:
    name: str
    ok: bool
    exit_code: int
    duration_s: float
    command: str
    summary: str = ""


def _repo_root(start: Path | None = None) -> Path:
    cwd = start or Path.cwd()
    out = subprocess.check_output(
        ["git", "rev-parse", "--show-toplevel"],
        cwd=str(cwd),
        text=True,
        stderr=subprocess.PIPE,
    ).strip()
    return Path(out).resolve()


def _current_branch(repo: Path) -> str:
    return subprocess.check_output(
        ["git", "rev-parse", "--abbrev-ref", "HEAD"],
        cwd=str(repo),
        text=True,
        stderr=subprocess.PIPE,
    ).strip()


def _head_sha(repo: Path) -> str:
    return subprocess.check_output(
        ["git", "rev-parse", "HEAD"],
        cwd=str(repo),
        text=True,
        stderr=subprocess.PIPE,
    ).strip()


def changed_files(repo: Path, base: str = "origin/main") -> list[str]:
    """Return sorted repo-relative paths changed vs `base` plus uncommitted files."""
    files: set[str] = set()
    diff = subprocess.run(
        ["git", "diff", "--name-only", f"{base}...HEAD"],
        cwd=str(repo),
        capture_output=True,
        text=True,
        check=False,
    )
    if diff.returncode == 0:
        files.update(line.strip().replace("\\", "/") for line in diff.stdout.splitlines() if line.strip())
    status = subprocess.run(
        ["git", "status", "--porcelain"],
        cwd=str(repo),
        capture_output=True,
        text=True,
        check=False,
    )
    if status.returncode == 0:
        for line in status.stdout.splitlines():
            if len(line) > 3:
                entry = line[3:].strip()
                if " -> " in entry:
                    entry = entry.split(" -> ", 1)[1]
                files.add(entry.strip('"').replace("\\", "/"))
    return sorted(p for p in files if (repo / p).exists())


def _find_csproj(repo: Path, rel_path: str) -> str | None:
    cur = (repo / rel_path).parent
    while cur != repo and repo in cur.parents:
        projs = sorted(cur.glob("*.csproj"))
        if projs:
            return projs[0].relative_to(repo).as_posix()
        cur = cur.parent
    return None


def _python_test_cmd(targets: Sequence[str], *, use_pytest: bool = False) -> tuple[str, ...]:
    if use_pytest:
        return (sys.executable, "-B", "-m", "pytest", "-q", *targets)
    modules = [Path(t).with_suffix("").as_posix().replace("/", ".") for t in targets]
    return (sys.executable, "-B", "-m", "unittest", *modules)


def plan_checks(
    paths: Sequence[str],
    repo: Path,
    *,
    has_dotnet: bool | None = None,
    use_pytest: bool = False,
) -> list[CheckPlan]:
    """Derive a minimal, deterministic set of offline checks from changed paths."""
    norm = sorted({p.replace("\\", "/") for p in paths})
    plans: list[CheckPlan] = []

    py_files = [p for p in norm if p.endswith(".py") and (repo / p).is_file()]
    if py_files:
        plans.append(CheckPlan(name="python-syntax", kind="py_compile", targets=tuple(py_files)))

    json_files = [p for p in norm if p.endswith(".json") and (repo / p).is_file()]
    if json_files:
        plans.append(CheckPlan(name="json-syntax", kind="json", targets=tuple(json_files)))

    md_files = [p for p in norm if p.endswith(".md") and (repo / p).is_file()]
    if md_files:
        plans.append(CheckPlan(name="markdown-links", kind="md_links", targets=tuple(md_files)))

    py_test_files: set[str] = set()
    if {"LICENSE", "THIRD_PARTY_NOTICES.md"} & set(norm):
        py_test_files.add("tools/test_check_and_pr.py")
    for p in norm:
        if p.startswith("tools/validation_queue/"):
            py_test_files.update(
                f.relative_to(repo).as_posix()
                for f in (repo / "tools" / "validation_queue").rglob("test_*.py")
            )
        elif p.startswith("tools/pr_readiness/"):
            py_test_files.update(
                f.relative_to(repo).as_posix()
                for f in (repo / "tools" / "pr_readiness").glob("test_*.py")
            )
        elif p.startswith("tools/") and p.endswith(".py"):
            name = Path(p).name
            if name.startswith("test_"):
                py_test_files.add(p)
            else:
                sibling = repo / "tools" / f"test_{name}"
                if sibling.is_file():
                    py_test_files.add(sibling.relative_to(repo).as_posix())
        elif p.startswith("tests/") and Path(p).name.startswith("test_") and p.endswith(".py"):
            py_test_files.add(p)
        elif p.startswith("diagnostics/"):
            parts = Path(p).parts
            if len(parts) >= 3:
                subdir = repo / parts[0] / parts[1]
                if subdir.is_dir():
                    py_test_files.update(
                        f.relative_to(repo).as_posix() for f in subdir.glob("test_*.py")
                    )
            elif Path(p).suffix == ".py":
                candidate = repo / "tests" / f"test_{Path(p).stem}.py"
                if candidate.is_file():
                    py_test_files.add(candidate.relative_to(repo).as_posix())

    if py_test_files:
        ordered = sorted(t for t in py_test_files if (repo / t).is_file())
        if ordered:
            plans.append(
                CheckPlan(
                    name="python-tests",
                    kind="command",
                    argv=_python_test_cmd(ordered, use_pytest=use_pytest),
                    targets=tuple(ordered),
                )
            )

    if has_dotnet is None:
        has_dotnet = shutil.which("dotnet") is not None

    cs_files = [p for p in norm if p.endswith((".cs", ".csproj", ".props"))]
    if cs_files and has_dotnet:
        projects: set[str] = set()
        for p in cs_files:
            proj = _find_csproj(repo, p)
            if proj:
                projects.add(proj)
            elif p.startswith("src/") and (repo / "controller" / "UGEVR.Controller" / "UGEVR.Controller.csproj").is_file():
                projects.add("controller/UGEVR.Controller/UGEVR.Controller.csproj")
        for proj in sorted(projects):
            plans.append(
                CheckPlan(
                    name=f"dotnet-build:{Path(proj).stem}",
                    kind="command",
                    argv=(
                        "dotnet",
                        "build",
                        proj,
                        "-nr:false",
                        "-p:UseSharedCompilation=false",
                        "-p:NuGetAudit=false",
                    ),
                    targets=(proj,),
                )
            )

    return plans


def _run_py_compile(plan: CheckPlan, repo: Path) -> CheckResult:
    started = time.monotonic()
    errors: list[str] = []
    for rel in plan.targets:
        try:
            py_compile.compile(str(repo / rel), doraise=True)
        except py_compile.PyCompileError as exc:
            errors.append(f"{rel}: {exc.msg}")
    ok = not errors
    return CheckResult(
        name=plan.name,
        ok=ok,
        exit_code=0 if ok else 1,
        duration_s=round(time.monotonic() - started, 2),
        command=f"py_compile ({len(plan.targets)} files)",
        summary="ok" if ok else "; ".join(errors[:3]),
    )


def _run_json_check(plan: CheckPlan, repo: Path) -> CheckResult:
    started = time.monotonic()
    errors: list[str] = []
    for rel in plan.targets:
        try:
            json.loads((repo / rel).read_text(encoding="utf-8-sig"))
        except (OSError, json.JSONDecodeError) as exc:
            errors.append(f"{rel}: {exc}")
    ok = not errors
    return CheckResult(
        name=plan.name,
        ok=ok,
        exit_code=0 if ok else 1,
        duration_s=round(time.monotonic() - started, 2),
        command=f"json.loads ({len(plan.targets)} files)",
        summary="ok" if ok else "; ".join(errors[:3]),
    )


def _run_md_links(plan: CheckPlan, repo: Path) -> CheckResult:
    started = time.monotonic()
    broken: list[str] = []
    # GitHub paths are case-sensitive even when the checkout is on Windows.
    children: dict[Path, set[str]] = {}
    for rel in plan.targets:
        md_path = repo / rel
        text = md_path.read_text(encoding="utf-8-sig", errors="replace")
        for match in LINK_RE.finditer(text):
            target = match.group(1).strip()
            if not target or target.startswith(("http://", "https://", "mailto:", "#")):
                continue
            path = unquote(target.split("?", 1)[0])
            if path.startswith(("file:", "/", "\\")) or re.match(r"^[A-Za-z]:", path):
                broken.append(f"{rel} -> {target}")
                continue
            relative = Path(os.path.normpath(Path(rel).parent / path))
            parent = repo
            for part in relative.parts:
                if parent not in children:
                    children[parent] = set(os.listdir(parent)) if parent.is_dir() else set()
                if part not in children[parent]:
                    broken.append(f"{rel} -> {target}")
                    break
                parent = parent / part
            else:
                if not parent.exists():
                    broken.append(f"{rel} -> {target}")
    ok = not broken
    return CheckResult(
        name=plan.name,
        ok=ok,
        exit_code=0 if ok else 1,
        duration_s=round(time.monotonic() - started, 2),
        command=f"markdown-links ({len(plan.targets)} files)",
        summary="ok" if ok else f"broken links: {', '.join(broken[:5])}",
    )


def run_plan(plan: CheckPlan, repo: Path, timeout_s: int = 300) -> CheckResult:
    if plan.kind == "py_compile":
        return _run_py_compile(plan, repo)
    if plan.kind == "json":
        return _run_json_check(plan, repo)
    if plan.kind == "md_links":
        return _run_md_links(plan, repo)

    started = time.monotonic()
    env = {**os.environ, **DOTNET_ENV}
    cmd_str = " ".join(plan.argv)
    try:
        proc = subprocess.run(
            list(plan.argv),
            cwd=str(repo),
            env=env,
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
            text=True,
            encoding="utf-8",
            errors="replace",
            timeout=timeout_s,
            check=False,
        )
        lines = [ln.strip() for ln in proc.stdout.splitlines() if ln.strip()]
        tail = lines[-1] if lines else ""
        return CheckResult(
            name=plan.name,
            ok=proc.returncode == 0,
            exit_code=int(proc.returncode),
            duration_s=round(time.monotonic() - started, 2),
            command=cmd_str,
            summary=tail[:200],
        )
    except subprocess.TimeoutExpired:
        return CheckResult(
            name=plan.name,
            ok=False,
            exit_code=124,
            duration_s=round(time.monotonic() - started, 2),
            command=cmd_str,
            summary=f"timed out after {timeout_s}s",
        )


def format_markdown(
    *,
    branch: str,
    head_sha: str,
    files: Sequence[str],
    results: Sequence[CheckResult],
) -> str:
    all_ok = all(r.ok for r in results)
    status = "PASS" if all_ok else "FAIL"
    lines = [
        f"### Offline Checks: **{status}**",
        f"- Branch: `{branch}` @ `{head_sha[:12]}`",
        f"- Changed files: {len(files)}",
        "",
        "| Check | Status | Time | Summary |",
        "| --- | --- | ---: | --- |",
    ]
    if not results:
        lines.append("| *(none required)* | PASS | 0.0s | No matching offline checks for changed files |")
    else:
        for r in results:
            badge = "PASS" if r.ok else f"FAIL ({r.exit_code})"
            summary = r.summary.replace("|", "\\|")
            lines.append(f"| `{r.name}` | {badge} | {r.duration_s:.2f}s | {summary} |")
    return "\n".join(lines)


def _ensure_pr(repo: Path, branch: str, title: str | None, body: str, draft: bool) -> str:
    view = subprocess.run(
        ["gh", "pr", "view", branch, "--json", "url", "--jq", ".url"],
        cwd=str(repo),
        capture_output=True,
        text=True,
        check=False,
    )
    if view.returncode == 0 and view.stdout.strip():
        return view.stdout.strip()
    subprocess.run(["git", "push", "-u", "origin", branch], cwd=str(repo), check=True)
    pr_title = title or branch.replace("/", ": ").replace("-", " ")
    cmd = ["gh", "pr", "create", "--head", branch, "--title", pr_title, "--body", body]
    if draft:
        cmd.append("--draft")
    created = subprocess.run(cmd, cwd=str(repo), capture_output=True, text=True, check=True)
    return created.stdout.strip().splitlines()[-1]


def _comment_pr(repo: Path, pr_ref: str, body: str) -> None:
    subprocess.run(["gh", "pr", "comment", pr_ref, "--body", body], cwd=str(repo), check=True)


def parse_args(argv: Sequence[str] | None = None) -> argparse.Namespace:
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("--base", default="origin/main", help="Base ref for changed-file detection.")
    cli.add_argument("--files", nargs="*", help="Explicit repo-relative files instead of git diff.")
    cli.add_argument("--dry-run", action="store_true", help="Print planned checks without running.")
    cli.add_argument("--json", dest="as_json", action="store_true", help="Emit JSON output.")
    cli.add_argument("--open-pr", action="store_true", help="Push branch and open/reuse a GitHub PR if checks pass.")
    cli.add_argument("--comment-pr", nargs="?", const="CURRENT", default=None, help="Post summary comment to PR (default: current branch PR).")
    cli.add_argument("--title", default=None, help="PR title when creating a PR via --open-pr.")
    cli.add_argument("--body", default=None, help="Optional PR body prefix when creating a PR.")
    cli.add_argument("--draft", action="store_true", help="Create PR as draft when using --open-pr.")
    cli.add_argument("--timeout", type=int, default=300, help="Per-check timeout in seconds.")
    return cli.parse_args(argv)


def main(argv: Sequence[str] | None = None) -> int:
    args = parse_args(argv)
    repo = _repo_root()
    branch = _current_branch(repo)
    head = _head_sha(repo)
    files = sorted(args.files) if args.files is not None else changed_files(repo, base=args.base)
    plans = plan_checks(files, repo)

    if args.dry_run:
        payload = {
            "branch": branch,
            "head": head,
            "files": files,
            "planned": [asdict(p) for p in plans],
        }
        print(json.dumps(payload, indent=2) if args.as_json else "\n".join(f"- {p.name}: {p.kind} ({len(p.targets)} targets)" for p in plans) or "No checks planned.")
        return 0

    results = [run_plan(p, repo, timeout_s=args.timeout) for p in plans]
    all_ok = all(r.ok for r in results)
    markdown = format_markdown(branch=branch, head_sha=head, files=files, results=results)

    pr_url: str | None = None
    if all_ok and args.open_pr:
        pr_body = f"{args.body}\n\n{markdown}" if args.body else markdown
        pr_url = _ensure_pr(repo, branch, args.title, pr_body, args.draft)
    if args.comment_pr is not None:
        target_pr = pr_url if args.comment_pr == "CURRENT" and pr_url else (branch if args.comment_pr == "CURRENT" else args.comment_pr)
        _comment_pr(repo, target_pr, markdown)

    if args.as_json:
        print(json.dumps({
            "ok": all_ok,
            "branch": branch,
            "head": head,
            "files": files,
            "pr_url": pr_url,
            "results": [asdict(r) for r in results],
        }, indent=2))
    else:
        print(markdown)
        if pr_url:
            print(f"\nPR: {pr_url}")
    return 0 if all_ok else 1


if __name__ == "__main__":
    raise SystemExit(main())
