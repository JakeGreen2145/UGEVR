"""Compact, sanitized repository, queue, and GitHub snapshot for supervisor checks."""

from __future__ import annotations

import argparse
import datetime as dt
import json
import re
import subprocess
import sys
from pathlib import Path
from typing import Any

WINDOWS_PATH_RE = re.compile(r"[A-Za-z]:\\[^\s\"',;\]})]+")
POSIX_USER_PATH_RE = re.compile(r"/(?:Users|home)/[^\s\"',;\]})]+")
LONG_TOKEN_RE = re.compile(r"\b[0-9a-fA-F]{48,}\b")


def sanitize_text(value: str) -> str:
    cleaned = WINDOWS_PATH_RE.sub("[local-path]", value)
    cleaned = POSIX_USER_PATH_RE.sub("[local-path]", cleaned)
    cleaned = LONG_TOKEN_RE.sub("[redacted-hex]", cleaned)
    return cleaned


def _run_cmd(argv: list[str], cwd: Path, timeout: float = 30.0) -> tuple[int, str, str]:
    try:
        proc = subprocess.run(
            argv,
            cwd=str(cwd),
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            text=True,
            encoding="utf-8",
            errors="replace",
            timeout=timeout,
            shell=False,
            check=False,
        )
        return int(proc.returncode), proc.stdout, proc.stderr
    except (OSError, subprocess.TimeoutExpired) as exc:
        return 1, "", str(exc)


def collect_git_snapshot(repo: Path) -> dict[str, Any]:
    def rev_parse(ref: str) -> str | None:
        rc, out, _ = _run_cmd(["git", "rev-parse", ref], repo)
        return out.strip() if rc == 0 and out.strip() else None

    main_sha = rev_parse("main")
    origin_main_sha = rev_parse("origin/main")
    head_sha = rev_parse("HEAD")

    doc_commits: list[dict[str, str]] = []
    rc, out, _ = _run_cmd(
        [
            "git",
            "log",
            origin_main_sha or main_sha or "HEAD",
            "-3",
            "--format=%h%x1f%cI%x1f%s",
            "--",
            "README.md",
            "docs/software-status.md",
        ],
        repo,
    )
    if rc == 0:
        for line in out.splitlines():
            parts = line.split("\x1f")
            if len(parts) == 3:
                doc_commits.append({"sha": parts[0], "date": parts[1], "subject": sanitize_text(parts[2])})

    return {
        "main_sha": main_sha[:12] if main_sha else None,
        "origin_main_sha": origin_main_sha[:12] if origin_main_sha else None,
        "head_sha": head_sha[:12] if head_sha else None,
        "main_matches_origin": bool(main_sha and origin_main_sha and main_sha == origin_main_sha),
        "recent_status_docs": doc_commits,
    }


def summarize_queue_payload(payload: dict[str, Any]) -> dict[str, Any]:
    items = payload.get("items") or []
    counts: dict[str, int] = {
        "running": 0,
        "runnable": 0,
        "blocked": 0,
        "passed": 0,
        "failed": 0,
        "retired": 0,
    }
    active_items: list[dict[str, Any]] = []
    for item in items:
        status = str(item.get("status") or "unknown")
        ready = bool(item.get("ready"))
        if status == "queued":
            counts["runnable" if ready else "blocked"] += 1
        elif status in counts:
            counts[status] += 1
        else:
            counts[status] = counts.get(status, 0) + 1

        if status in ("running", "queued"):
            req = item.get("request") or {}
            reasons = [sanitize_text(str(r)) for r in (item.get("block_reasons") or [])]
            active_items.append(
                {
                    "id": str(req.get("id") or item.get("id") or ""),
                    "kind": str(req.get("kind") or ""),
                    "status": status,
                    "ready": ready,
                    "block_count": len(reasons),
                    "block_reasons": reasons[:3],
                }
            )

    lease = payload.get("lease")
    lease_id = None
    if isinstance(lease, dict):
        raw_id = lease.get("id") or lease.get("request_id")
        lease_id = str(raw_id) if raw_id else None
    lease_summary: dict[str, Any] = {
        "active": lease is not None,
        "request_id": lease_id,
    }
    return {
        "available": True,
        "counts": counts,
        "lease": lease_summary,
        "active_or_queued": active_items,
    }


DEFAULT_QUEUE_CLI = Path(__file__).resolve().parent.parent / "validation_queue" / "validation_queue.py"


def collect_queue_snapshot(
    repo: Path,
    queue_path: Path | None = None,
    queue_cli: Path | None = None,
) -> dict[str, Any]:
    queue_script = (queue_cli or DEFAULT_QUEUE_CLI).resolve()
    if not queue_script.is_file():
        return {"available": False, "error": "validation_queue.py not found"}
    argv = [sys.executable, "-B", str(queue_script)]
    if queue_path is not None:
        argv.extend(["--queue", str(queue_path)])
    argv.append("list")
    rc, out, err = _run_cmd(argv, repo)
    if rc != 0:
        return {"available": False, "error": sanitize_text((err or out).strip() or f"exit {rc}")}
    try:
        payload = json.loads(out)
    except json.JSONDecodeError as exc:
        return {"available": False, "error": f"invalid queue json: {exc}"}
    return summarize_queue_payload(payload)


def classify_pull_requests(prs: list[dict[str, Any]]) -> dict[str, Any]:
    production: list[dict[str, Any]] = []
    trials: list[dict[str, Any]] = []
    for pr in prs:
        title = str(pr.get("title") or "")
        head_ref = str(pr.get("headRefName") or "")
        entry = {
            "number": int(pr.get("number", 0)),
            "draft": bool(pr.get("isDraft", False)),
            "head": head_ref,
            "base": str(pr.get("baseRefName") or ""),
            "title": sanitize_text(title),
        }
        if "DO NOT MERGE" in title.upper() or head_ref.startswith("trial/"):
            trials.append(entry)
        else:
            production.append(entry)
    return {
        "open_production_count": len(production),
        "open_trial_count": len(trials),
        "production_prs": production,
        "trial_prs": trials,
    }


def collect_github_snapshot(repo: Path, gh_repo: str = "JakeGreen2145/UGEVR") -> dict[str, Any]:
    result: dict[str, Any] = {"available": True}
    rc, out, err = _run_cmd(["gh", "api", f"repos/{gh_repo}/branches/main", "--jq", ".protection"], repo)
    if rc == 0 and out.strip():
        try:
            prot = json.loads(out)
            checks = (prot.get("required_status_checks") or {}).get("checks") or []
            result["branch_protection_enabled"] = bool(prot.get("enabled", False))
            result["required_checks"] = [
                c.get("context") if isinstance(c, dict) else str(c) for c in checks
            ]
        except json.JSONDecodeError:
            result["branch_protection_error"] = "invalid json"
    else:
        result["branch_protection_error"] = sanitize_text((err or out).strip() or f"exit {rc}")

    rc, out, err = _run_cmd(
        [
            "gh",
            "pr",
            "list",
            "--repo",
            gh_repo,
            "--state",
            "open",
            "--limit",
            "50",
            "--json",
            "number,title,headRefName,baseRefName,isDraft",
        ],
        repo,
    )
    if rc == 0 and out.strip():
        try:
            result["pull_requests"] = classify_pull_requests(json.loads(out))
        except json.JSONDecodeError:
            result["pull_requests_error"] = "invalid json"
    else:
        result["pull_requests_error"] = sanitize_text((err or out).strip() or f"exit {rc}")

    rc, out, err = _run_cmd(
        ["gh", "issue", "view", "24", "--repo", gh_repo, "--json", "updatedAt"],
        repo,
    )
    if rc == 0 and out.strip():
        try:
            result["issue_24_updated_at"] = json.loads(out).get("updatedAt")
        except json.JSONDecodeError:
            result["issue_24_error"] = "invalid json"
    else:
        result["issue_24_error"] = sanitize_text((err or out).strip() or f"exit {rc}")

    return result


def build_snapshot(
    repo: Path,
    queue_path: Path | None = None,
    offline: bool = False,
    gh_repo: str = "JakeGreen2145/UGEVR",
    queue_cli: Path | None = None,
) -> dict[str, Any]:
    snapshot: dict[str, Any] = {
        "version": 1,
        "timestamp_utc": dt.datetime.now(dt.timezone.utc).isoformat(timespec="seconds"),
        "git": collect_git_snapshot(repo),
        "queue": collect_queue_snapshot(repo, queue_path=queue_path, queue_cli=queue_cli),
    }
    if offline:
        snapshot["github"] = {"available": False, "skipped": "offline"}
    else:
        snapshot["github"] = collect_github_snapshot(repo, gh_repo=gh_repo)
    return snapshot


def parse_args(argv: list[str] | None = None) -> argparse.Namespace:
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("--repo", type=Path, default=Path.cwd(), help="Repository path.")
    cli.add_argument("--queue", type=Path, default=None, help="Optional alternate queue JSON path.")
    cli.add_argument("--queue-cli", type=Path, default=None, help="Optional explicit validation_queue.py path.")
    cli.add_argument("--offline", action="store_true", help="Skip GitHub CLI queries.")
    cli.add_argument("--gh-repo", default="JakeGreen2145/UGEVR", help="GitHub owner/repo slug.")
    return cli.parse_args(argv)


def main(argv: list[str] | None = None) -> int:
    args = parse_args(argv)
    snapshot = build_snapshot(
        repo=args.repo.resolve(),
        queue_path=args.queue.resolve() if args.queue else None,
        offline=args.offline,
        gh_repo=args.gh_repo,
        queue_cli=args.queue_cli.resolve() if args.queue_cli else None,
    )
    print(json.dumps(snapshot, sort_keys=True, ensure_ascii=True))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
