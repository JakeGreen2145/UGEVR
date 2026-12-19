"""Deterministic happy-path runner for desktop validation queue jobs.

Verifies pinned inputs offline before touching the queue lease, optionally
stages allowlisted files into a validator-owned directory, claims the lease,
executes the job command with exact numeric exit-code capture, runs optional
offline replay and cleanup verification hooks, writes a sanitized receipt
without any lease token, and completes or fails the queue item cleanly.
"""

from __future__ import annotations

import argparse
import datetime as dt
import hashlib
import json
import re
import shutil
import subprocess
import sys
import tempfile
import time
from pathlib import Path
from typing import Any

HEX64_RE = re.compile(r"^[0-9a-fA-F]{64}$")
DEFAULT_QUEUE_CLI = Path(__file__).resolve().parent / "validation_queue.py"


def canonical_json_bytes(value: Any) -> bytes:
    return json.dumps(
        value,
        sort_keys=True,
        separators=(",", ":"),
        ensure_ascii=True,
        allow_nan=False,
    ).encode("utf-8")


def sha256_bytes(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest().upper()


def sha256_file(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as handle:
        for chunk in iter(lambda: handle.read(65536), b""):
            digest.update(chunk)
    return digest.hexdigest().upper()


def _resolve_path(raw: str, base: Path) -> Path:
    path = Path(raw)
    return path.resolve() if path.is_absolute() else (base / path).resolve()


def _safe_relative_path(raw: str, label: str) -> Path:
    if not isinstance(raw, str) or not raw.strip():
        raise ValueError(f"{label} must be a non-empty relative path string")
    candidate = Path(raw.replace("\\", "/"))
    if candidate.is_absolute() or candidate.drive or ".." in candidate.parts:
        raise ValueError(f"{label} must be a safe relative path: {raw!r}")
    return candidate


def _ensure_within(root: Path, target: Path, label: str) -> Path:
    r_root = root.resolve()
    r_target = target.resolve()
    try:
        r_target.relative_to(r_root)
    except ValueError as exc:
        raise ValueError(f"{label} escapes root: {target}") from exc
    return r_target


def verify_pins(pin_files: dict[str, str], base_dir: Path) -> tuple[bool, list[dict[str, Any]], list[str]]:
    records: list[dict[str, Any]] = []
    errors: list[str] = []
    for raw_path, expected in sorted(pin_files.items()):
        if not isinstance(expected, str) or not HEX64_RE.match(expected):
            errors.append(f"invalid expected sha256 for {raw_path}")
            records.append({"path": raw_path, "ok": False, "error": "invalid_sha256_format"})
            continue
        target = _resolve_path(raw_path, base_dir)
        expected_upper = expected.upper()
        if not target.is_file():
            errors.append(f"missing pinned file: {raw_path}")
            records.append(
                {
                    "path": raw_path,
                    "expected_sha256": expected_upper,
                    "actual_sha256": None,
                    "ok": False,
                }
            )
            continue
        actual = sha256_file(target)
        ok = actual == expected_upper
        if not ok:
            errors.append(f"pin mismatch for {raw_path}: actual={actual} expected={expected_upper}")
        records.append(
            {
                "path": raw_path,
                "expected_sha256": expected_upper,
                "actual_sha256": actual,
                "ok": ok,
            }
        )
    return len(errors) == 0, records, errors


def stage_files(stage_spec: dict[str, Any], base_dir: Path) -> tuple[bool, dict[str, str], list[str]]:
    errors: list[str] = []
    staged: dict[str, str] = {}
    src_dir = _resolve_path(str(stage_spec["source_dir"]), base_dir)
    dst_dir = _resolve_path(str(stage_spec["dest_dir"]), base_dir)
    files = stage_spec.get("files") or []
    if not src_dir.is_dir():
        return False, staged, [f"stage source_dir missing: {src_dir}"]
    if not isinstance(files, list) or not files:
        return False, staged, ["stage.files must be a non-empty list"]
    dst_dir.mkdir(parents=True, exist_ok=True)
    for raw_rel in files:
        rel = _safe_relative_path(raw_rel, "stage.files entry")
        src = _ensure_within(src_dir, src_dir / rel, f"stage source {raw_rel}")
        dst = _ensure_within(dst_dir, dst_dir / rel, f"stage dest {raw_rel}")
        if not src.is_file():
            errors.append(f"missing stage file: {rel.as_posix()}")
            continue
        dst.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(src, dst)
        staged[rel.as_posix()] = sha256_file(dst)
    return len(errors) == 0, staged, errors


def _run_subprocess(spec: dict[str, Any], default_cwd: Path, name: str) -> dict[str, Any]:
    argv = spec.get("argv")
    if not isinstance(argv, list) or not argv or not all(isinstance(x, str) and x != "" for x in argv):
        raise ValueError(f"{name}.argv must be a non-empty list of non-empty strings")
    cwd = _resolve_path(str(spec["cwd"]), default_cwd) if spec.get("cwd") else default_cwd
    timeout = float(spec.get("timeout_seconds", 600))
    expected_exit = int(spec.get("expected_exit", 0))
    started = time.monotonic()
    timed_out = False
    exit_code: int | None
    output_bytes = b""
    error_message: str | None = None
    try:
        completed = subprocess.run(
            argv,
            cwd=str(cwd),
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
            timeout=timeout,
            shell=False,
            check=False,
        )
        exit_code = int(completed.returncode)
        output_bytes = completed.stdout or b""
    except subprocess.TimeoutExpired as exc:
        timed_out = True
        exit_code = None
        raw = exc.stdout or b""
        output_bytes = raw if isinstance(raw, bytes) else raw.encode("utf-8", errors="replace")
        error_message = f"timed out after {timeout}s"
    except OSError as exc:
        exit_code = None
        error_message = f"launch error: {exc}"

    duration_ms = int(round((time.monotonic() - started) * 1000))
    ok = (not timed_out) and (error_message is None) and (exit_code == expected_exit)
    record: dict[str, Any] = {
        "name": name,
        "exit_code": exit_code,
        "expected_exit": expected_exit,
        "timed_out": timed_out,
        "duration_ms": duration_ms,
        "output_sha256": sha256_bytes(output_bytes),
        "output_bytes": len(output_bytes),
        "ok": ok,
    }
    if error_message is not None:
        record["error"] = error_message
    return record


def _call_queue(
    queue_cli: Path,
    queue_path: Path | None,
    subargs: list[str],
    cwd: Path,
) -> tuple[int, dict[str, Any]]:
    argv = [sys.executable, "-B", str(queue_cli)]
    if queue_path is not None:
        argv.extend(["--queue", str(queue_path)])
    argv.extend(subargs)
    completed = subprocess.run(
        argv,
        cwd=str(cwd),
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        text=True,
        encoding="utf-8",
        errors="replace",
        timeout=60,
        shell=False,
        check=False,
    )
    payload: dict[str, Any] = {}
    if completed.stdout.strip():
        try:
            payload = json.loads(completed.stdout)
        except json.JSONDecodeError:
            payload = {"raw_output": completed.stdout.strip()}
    if completed.returncode != 0 and "error" not in payload:
        payload["error"] = completed.stderr.strip() or f"queue cli exited {completed.returncode}"
    return int(completed.returncode), payload


def run_job(
    spec: dict[str, Any],
    spec_dir: Path,
    queue_cli: Path = DEFAULT_QUEUE_CLI,
    queue_path: Path | None = None,
    hold_lease_on_cleanup_failure: bool = True,
) -> dict[str, Any]:
    request_id = str(spec.get("request_id") or "").strip()
    worker = str(spec.get("worker") or "").strip()
    if not request_id:
        raise ValueError("spec.request_id is required")
    if not worker:
        raise ValueError("spec.worker is required")
    if not spec.get("repo"):
        raise ValueError("spec.repo is required")
    if not spec.get("receipt_path"):
        raise ValueError("spec.receipt_path is required")
    if not isinstance(spec.get("command"), dict):
        raise ValueError("spec.command object is required")

    repo = _resolve_path(str(spec["repo"]), spec_dir)
    receipt_path = _resolve_path(str(spec["receipt_path"]), spec_dir)
    jit_confirmed = bool(spec.get("jit_confirmed", False))
    pin_files = spec.get("pin_files") or {}
    if not isinstance(pin_files, dict):
        raise ValueError("spec.pin_files must be an object")

    started_utc = dt.datetime.now(dt.timezone.utc).isoformat(timespec="seconds")

    # 1. Offline pin check BEFORE touching the queue lease
    pins_ok, pin_records, pin_errors = verify_pins(pin_files, spec_dir)
    if not pins_ok:
        return {
            "version": 1,
            "request_id": request_id,
            "claimed": False,
            "status": "preflight_failed",
            "ok": False,
            "pins": pin_records,
            "errors": pin_errors,
            "started_at": started_utc,
        }

    # 2. Optional offline staging BEFORE touching the queue lease
    staged_files: dict[str, str] = {}
    if spec.get("stage") is not None:
        stage_ok, staged_files, stage_errors = stage_files(spec["stage"], spec_dir)
        if not stage_ok:
            return {
                "version": 1,
                "request_id": request_id,
                "claimed": False,
                "status": "stage_failed",
                "ok": False,
                "pins": pin_records,
                "staged_files": staged_files,
                "errors": stage_errors,
                "started_at": started_utc,
            }

    # 3. Claim queue lease (token kept strictly in memory, never emitted)
    claim_args = ["claim", "--repo", str(repo), "--worker", worker, "--id", request_id]
    if jit_confirmed:
        claim_args.append("--jit-confirmed")
    claim_rc, claim_payload = _call_queue(queue_cli, queue_path, claim_args, cwd=repo)
    claimed_flag = bool(claim_payload.get("claimed")) if isinstance(claim_payload, dict) else False
    lease_info = claim_payload.get("lease") if isinstance(claim_payload, dict) else None
    lease_token = (
        claim_payload.get("token")
        if isinstance(claim_payload, dict) and isinstance(claim_payload.get("token"), str)
        else (lease_info.get("token") if isinstance(lease_info, dict) else None)
    )
    if claim_rc != 0 or not claimed_flag or not isinstance(lease_token, str) or not lease_token:
        block_reasons = claim_payload.get("block_reasons") if isinstance(claim_payload, dict) else None
        error_msg = (
            claim_payload.get("error")
            if isinstance(claim_payload, dict) and claim_payload.get("error")
            else "claim did not grant lease"
        )
        return {
            "version": 1,
            "request_id": request_id,
            "claimed": False,
            "status": "claim_refused",
            "ok": False,
            "pins": pin_records,
            "block_reasons": block_reasons or [],
            "errors": [str(error_msg)],
            "started_at": started_utc,
        }

    item_info = claim_payload.get("item") if isinstance(claim_payload, dict) else None
    attempts = item_info.get("attempts") if isinstance(item_info, dict) else None
    attempt_num = (
        attempts[-1].get("number")
        if isinstance(attempts, list) and attempts and isinstance(attempts[-1], dict)
        else (lease_info.get("attempt") if isinstance(lease_info, dict) else None)
    )
    command_record: dict[str, Any] | None = None
    replay_record: dict[str, Any] | None = None
    cleanup_record: dict[str, Any] | None = None
    cleanup_verified = spec.get("cleanup_check_command") is None
    errors: list[str] = []
    queue_finalized = False
    queue_action = "none"
    lease_held = False

    try:
        # 4. Run main job command
        command_record = _run_subprocess(spec["command"], default_cwd=repo, name="command")
        if not command_record["ok"]:
            errors.append(
                f"command failed (exit={command_record['exit_code']}, timed_out={command_record['timed_out']})"
            )

        # 5. Optional offline replay verifier
        if spec.get("replay_command") is not None:
            replay_record = _run_subprocess(spec["replay_command"], default_cwd=repo, name="replay")
            if not replay_record["ok"]:
                errors.append(
                    f"replay failed (exit={replay_record['exit_code']}, timed_out={replay_record['timed_out']})"
                )

        # 6. Optional process-cleanup verification
        cleanup_ok = True
        if spec.get("cleanup_check_command") is not None:
            cleanup_record = _run_subprocess(
                spec["cleanup_check_command"], default_cwd=repo, name="cleanup_check"
            )
            cleanup_ok = bool(cleanup_record["ok"])
            cleanup_verified = cleanup_ok
            if not cleanup_ok:
                errors.append(
                    f"cleanup verification failed (exit={cleanup_record['exit_code']}, timed_out={cleanup_record['timed_out']})"
                )

        all_ok = (
            bool(command_record["ok"])
            and (replay_record is None or bool(replay_record["ok"]))
            and cleanup_ok
            and len(errors) == 0
        )
        finished_utc = dt.datetime.now(dt.timezone.utc).isoformat(timespec="seconds")

        receipt_body: dict[str, Any] = {
            "version": 1,
            "request_id": request_id,
            "attempt": attempt_num,
            "status": "passed" if all_ok else "failed",
            "ok": all_ok,
            "cleanup_ok": cleanup_ok,
            "started_at": started_utc,
            "finished_at": finished_utc,
            "pins": pin_records,
            "staged_files": staged_files,
            "command": command_record,
            "replay": replay_record,
            "cleanup_check": cleanup_record,
            "errors": errors,
        }
        receipt_sha = sha256_bytes(canonical_json_bytes(receipt_body))
        receipt = {**receipt_body, "receipt_sha256": receipt_sha}

        receipt_path.parent.mkdir(parents=True, exist_ok=True)
        receipt_path.write_text(canonical_json_bytes(receipt).decode("utf-8") + "\n", encoding="utf-8")

        evidence_paths = [str(receipt_path)]
        for extra in spec.get("extra_evidence_paths") or []:
            resolved_extra = str(_resolve_path(str(extra), spec_dir))
            if resolved_extra not in evidence_paths:
                evidence_paths.append(resolved_extra)

        summary_text = (
            f"job_runner passed (cmd_exit={command_record['exit_code']}, receipt={receipt_sha[:12]})"
            if all_ok
            else f"job_runner failed (cmd_exit={command_record['exit_code']}, cleanup_ok={cleanup_ok}): {'; '.join(errors)}"
        )

        if not cleanup_ok and hold_lease_on_cleanup_failure:
            lease_held = True
            queue_action = "held_for_recovery"
        else:
            queue_action = "complete" if all_ok else "fail"
            with tempfile.NamedTemporaryFile(
                mode="w", suffix=".json", encoding="utf-8", delete=False
            ) as tmp_result:
                json.dump({"summary": summary_text, "evidence_paths": evidence_paths}, tmp_result)
                result_file = Path(tmp_result.name)
            try:
                fin_rc, fin_payload = _call_queue(
                    queue_cli,
                    queue_path,
                    [queue_action, request_id, "--token", lease_token, "--result", str(result_file)],
                    cwd=repo,
                )
                if fin_rc == 0:
                    queue_finalized = True
                else:
                    lease_held = True
                    errors.append(f"queue {queue_action} failed: {fin_payload.get('error')}")
            finally:
                try:
                    result_file.unlink(missing_ok=True)
                except OSError:
                    pass

        return {
            "version": 1,
            "request_id": request_id,
            "attempt": attempt_num,
            "claimed": True,
            "status": "passed" if (all_ok and queue_finalized) else "failed",
            "ok": bool(all_ok and queue_finalized),
            "cleanup_ok": cleanup_ok,
            "queue_action": queue_action,
            "queue_finalized": queue_finalized,
            "lease_held": lease_held,
            "receipt_sha256": receipt_sha,
            "command": command_record,
            "replay": replay_record,
            "cleanup_check": cleanup_record,
            "errors": errors,
        }
    except Exception as exc:
        # Preserve lease if cleanup remains unverified and default hold policy is active
        err_msg = f"runner exception: {exc}"
        errors.append(err_msg)
        receipt_path.parent.mkdir(parents=True, exist_ok=True)
        fallback_receipt = {
            "version": 1,
            "request_id": request_id,
            "status": "failed",
            "ok": False,
            "cleanup_ok": cleanup_verified,
            "errors": errors,
        }
        receipt_path.write_text(canonical_json_bytes(fallback_receipt).decode("utf-8") + "\n", encoding="utf-8")
        if hold_lease_on_cleanup_failure and not cleanup_verified:
            return {
                "version": 1,
                "request_id": request_id,
                "attempt": attempt_num,
                "claimed": True,
                "status": "failed",
                "ok": False,
                "cleanup_ok": False,
                "queue_action": "held_for_recovery",
                "queue_finalized": False,
                "lease_held": True,
                "errors": errors,
            }
        with tempfile.NamedTemporaryFile(
            mode="w", suffix=".json", encoding="utf-8", delete=False
        ) as tmp_result:
            json.dump({"summary": err_msg, "evidence_paths": [str(receipt_path)]}, tmp_result)
            result_file = Path(tmp_result.name)
        fin_rc = 1
        fin_payload: dict[str, Any] = {}
        try:
            fin_rc, fin_payload = _call_queue(
                queue_cli,
                queue_path,
                ["fail", request_id, "--token", lease_token, "--result", str(result_file)],
                cwd=repo,
            )
            if fin_rc != 0:
                errors.append(f"fallback queue fail rejected: {fin_payload.get('error')}")
        finally:
            result_file.unlink(missing_ok=True)
        finalized = fin_rc == 0
        return {
            "version": 1,
            "request_id": request_id,
            "attempt": attempt_num,
            "claimed": True,
            "status": "failed",
            "ok": False,
            "cleanup_ok": cleanup_verified,
            "queue_action": "fail" if finalized else "fail_rejected",
            "queue_finalized": finalized,
            "lease_held": not finalized,
            "errors": errors,
        }


def parse_args(argv: list[str] | None = None) -> argparse.Namespace:
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("--spec", type=Path, required=True, help="Path to job runner JSON spec.")
    cli.add_argument("--queue", type=Path, default=None, help="Optional alternate queue JSON path.")
    cli.add_argument("--queue-cli", type=Path, default=DEFAULT_QUEUE_CLI, help="Path to validation_queue.py.")
    cli.add_argument(
        "--release-lease-on-cleanup-failure",
        action="store_true",
        help="Release the queue lease even if cleanup_check_command fails (default holds lease for recovery).",
    )
    return cli.parse_args(argv)


def main(argv: list[str] | None = None) -> int:
    args = parse_args(argv)
    try:
        spec_path = args.spec.resolve()
        spec = json.loads(spec_path.read_text(encoding="utf-8"))
        outcome = run_job(
            spec,
            spec_dir=spec_path.parent,
            queue_cli=args.queue_cli.resolve(),
            queue_path=args.queue.resolve() if args.queue else None,
            hold_lease_on_cleanup_failure=not args.release_lease_on_cleanup_failure,
        )
    except (OSError, ValueError, json.JSONDecodeError) as exc:
        print(canonical_json_bytes({"version": 1, "ok": False, "errors": [str(exc)]}).decode("utf-8"))
        return 1

    print(canonical_json_bytes(outcome).decode("utf-8"))
    return 0 if outcome.get("ok") else 1


if __name__ == "__main__":
    raise SystemExit(main())
