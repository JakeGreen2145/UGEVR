"""Deterministic clean-directory rebuild, SHA-256 verification, and self-test runner."""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import re
import shutil
import subprocess
import tempfile
import time
from pathlib import Path
from typing import Any

HEX64_RE = re.compile(r"^[0-9a-fA-F]{64}$")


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


def _safe_relative_path(raw: str, label: str) -> Path:
    if not isinstance(raw, str) or not raw.strip():
        raise ValueError(f"{label} must be a non-empty relative path string")
    if "\\" in raw:
        normalized = raw.replace("\\", "/")
    else:
        normalized = raw
    candidate = Path(normalized)
    if candidate.is_absolute() or candidate.drive:
        raise ValueError(f"{label} must be relative: {raw!r}")
    if ".." in candidate.parts:
        raise ValueError(f"{label} must not traverse parent directories: {raw!r}")
    return candidate


def _ensure_within(root: Path, target: Path, label: str) -> Path:
    resolved_root = root.resolve()
    resolved_target = target.resolve()
    try:
        resolved_target.relative_to(resolved_root)
    except ValueError as exc:
        raise ValueError(f"{label} escapes root directory: {target}") from exc
    return resolved_target


def _run_step(
    name: str,
    argv: list[str],
    cwd: Path,
    timeout_seconds: float,
    expected_exit: int = 0,
    env: dict[str, str] | None = None,
) -> dict[str, Any]:
    if not isinstance(argv, list) or not argv or not all(isinstance(x, str) and x != "" for x in argv):
        raise ValueError(f"step {name!r} argv must be a non-empty list of non-empty strings")
    expanded = [arg.replace("{work_dir}", str(cwd)) for arg in argv]
    started = time.monotonic()
    timed_out = False
    exit_code: int | None
    output_bytes = b""
    error_message: str | None = None
    try:
        completed = subprocess.run(
            expanded,
            cwd=str(cwd),
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
            timeout=timeout_seconds,
            shell=False,
            check=False,
            env=env,
        )
        exit_code = int(completed.returncode)
        output_bytes = completed.stdout or b""
    except subprocess.TimeoutExpired as exc:
        timed_out = True
        exit_code = None
        raw_out = exc.stdout or b""
        output_bytes = raw_out if isinstance(raw_out, bytes) else raw_out.encode("utf-8", errors="replace")
        error_message = f"timed out after {timeout_seconds}s"
    except OSError as exc:
        exit_code = None
        error_message = f"failed to launch command: {exc}"

    duration_ms = int(round((time.monotonic() - started) * 1000))
    ok = (not timed_out) and (error_message is None) and (exit_code == expected_exit)
    result: dict[str, Any] = {
        "name": name,
        "argv": argv,
        "exit_code": exit_code,
        "expected_exit": expected_exit,
        "timed_out": timed_out,
        "duration_ms": duration_ms,
        "output_sha256": sha256_bytes(output_bytes),
        "output_bytes": len(output_bytes),
        "ok": ok,
    }
    if error_message is not None:
        result["error"] = error_message
    return result


def verify_manifest(
    manifest: dict[str, Any],
    manifest_dir: Path,
    work_dir: Path | None = None,
    keep_work_dir: bool = False,
) -> dict[str, Any]:
    if not isinstance(manifest, dict):
        raise ValueError("manifest must be a JSON object")

    source_raw = manifest.get("source_dir")
    if not isinstance(source_raw, str) or not source_raw.strip():
        raise ValueError("manifest.source_dir is required")
    source_path = Path(source_raw)
    if not source_path.is_absolute():
        source_path = (manifest_dir / source_path).resolve()
    else:
        source_path = source_path.resolve()
    if not source_path.is_dir():
        raise ValueError(f"source_dir does not exist or is not a directory: {source_path}")

    reference_dir: Path | None = None
    if manifest.get("reference_dir") is not None:
        ref_raw = manifest["reference_dir"]
        if not isinstance(ref_raw, str) or not ref_raw.strip():
            raise ValueError("manifest.reference_dir must be a non-empty path string when set")
        reference_dir = Path(ref_raw)
        if not reference_dir.is_absolute():
            reference_dir = (manifest_dir / reference_dir).resolve()
        else:
            reference_dir = reference_dir.resolve()
        if not reference_dir.is_dir():
            raise ValueError(f"reference_dir does not exist or is not a directory: {reference_dir}")

    copy_files = manifest.get("copy_files", [])
    if not isinstance(copy_files, list) or not copy_files:
        raise ValueError("manifest.copy_files must be a non-empty list of relative file paths")

    build_commands = manifest.get("build_commands", [])
    if not isinstance(build_commands, list):
        raise ValueError("manifest.build_commands must be a list")

    expected_hashes = manifest.get("expected_hashes", {})
    if not isinstance(expected_hashes, dict) or not expected_hashes:
        raise ValueError("manifest.expected_hashes must be a non-empty object")

    for rel, digest in expected_hashes.items():
        _safe_relative_path(rel, "expected_hashes key")
        if not isinstance(digest, str) or not HEX64_RE.match(digest):
            raise ValueError(f"expected_hashes[{rel!r}] must be a 64-character SHA-256 hex digest")

    self_tests = manifest.get("self_tests", [])
    if not isinstance(self_tests, list):
        raise ValueError("manifest.self_tests must be a list")

    manifest_sha = sha256_bytes(canonical_json_bytes(manifest))
    created_temp = work_dir is None
    if work_dir is None:
        active_work = Path(tempfile.mkdtemp(prefix="ugevr-repro-"))
    else:
        parent_work = work_dir.resolve()
        if parent_work.exists():
            if not parent_work.is_dir():
                raise ValueError(f"work_dir is not a directory: {parent_work}")
            if any(parent_work.iterdir()):
                raise ValueError(f"work_dir must be empty to prevent stale artifact reuse: {parent_work}")
        else:
            parent_work.mkdir(parents=True, exist_ok=True)
        # Isolate each invocation inside its own unique subdirectory to prevent concurrent reuse.
        active_work = Path(tempfile.mkdtemp(prefix="run-", dir=str(parent_work)))

    errors: list[str] = []
    copied_records: dict[str, str] = {}
    build_records: list[dict[str, Any]] = []
    artifact_records: dict[str, dict[str, Any]] = {}
    test_records: list[dict[str, Any]] = []

    try:
        # 1. Copy allowlisted source files into isolated work dir
        for raw_rel in copy_files:
            rel = _safe_relative_path(raw_rel, "copy_files entry")
            src = _ensure_within(source_path, source_path / rel, f"copy_files[{raw_rel}]")
            if not src.is_file():
                errors.append(f"missing source file: {rel.as_posix()}")
                continue
            dst = _ensure_within(active_work, active_work / rel, f"work_dir/{raw_rel}")
            dst.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(src, dst)
            copied_records[rel.as_posix()] = sha256_file(dst)

        # 2. Execute deterministic build commands
        builds_ok = len(errors) == 0
        if builds_ok:
            for idx, step in enumerate(build_commands):
                if not isinstance(step, dict):
                    errors.append(f"build_commands[{idx}] must be an object")
                    builds_ok = False
                    break
                name = str(step.get("name") or f"build-{idx}")
                timeout = float(step.get("timeout_seconds", 120))
                expected_exit = int(step.get("expected_exit", 0))
                record = _run_step(name, step.get("argv", []), active_work, timeout, expected_exit)
                build_records.append(record)
                if not record["ok"]:
                    errors.append(
                        f"build step {name!r} failed (exit={record['exit_code']}, expected={expected_exit})"
                    )
                    builds_ok = False
                    break

        # 3. Verify rebuilt artifact hashes (and optional byte-for-byte reference comparison)
        hashes_ok = builds_ok
        if builds_ok:
            for raw_rel, expected in sorted(expected_hashes.items()):
                rel = _safe_relative_path(raw_rel, "expected_hashes key")
                expected_upper = expected.upper()
                try:
                    target = _ensure_within(active_work, active_work / rel, f"artifact[{raw_rel}]")
                except ValueError as exc:
                    errors.append(str(exc))
                    hashes_ok = False
                    continue
                if not target.is_file():
                    artifact_records[rel.as_posix()] = {
                        "expected_sha256": expected_upper,
                        "actual_sha256": None,
                        "matches_expected": False,
                        "ok": False,
                    }
                    errors.append(f"missing rebuilt artifact: {rel.as_posix()}")
                    hashes_ok = False
                    continue

                actual = sha256_file(target)
                matches_expected = actual == expected_upper
                entry: dict[str, Any] = {
                    "expected_sha256": expected_upper,
                    "actual_sha256": actual,
                    "size_bytes": target.stat().st_size,
                    "matches_expected": matches_expected,
                }
                matches_reference = True
                if reference_dir is not None:
                    ref_target = _ensure_within(reference_dir, reference_dir / rel, f"reference[{raw_rel}]")
                    if not ref_target.is_file():
                        entry["reference_sha256"] = None
                        entry["matches_reference"] = False
                        matches_reference = False
                        errors.append(f"missing reference artifact: {rel.as_posix()}")
                    else:
                        ref_sha = sha256_file(ref_target)
                        entry["reference_sha256"] = ref_sha
                        matches_reference = ref_sha == actual
                        entry["matches_reference"] = matches_reference
                        if not matches_reference:
                            errors.append(
                                f"reference mismatch for {rel.as_posix()}: rebuilt={actual} reference={ref_sha}"
                            )
                entry["ok"] = matches_expected and matches_reference
                artifact_records[rel.as_posix()] = entry
                if not matches_expected:
                    errors.append(
                        f"hash mismatch for {rel.as_posix()}: actual={actual} expected={expected_upper}"
                    )
                if not entry["ok"]:
                    hashes_ok = False

        # 4. Run self-tests only when builds and hashes passed
        tests_ok = hashes_ok
        if hashes_ok:
            for idx, step in enumerate(self_tests):
                if not isinstance(step, dict):
                    errors.append(f"self_tests[{idx}] must be an object")
                    tests_ok = False
                    break
                name = str(step.get("name") or f"self-test-{idx}")
                timeout = float(step.get("timeout_seconds", 120))
                expected_exit = int(step.get("expected_exit", 0))
                record = _run_step(name, step.get("argv", []), active_work, timeout, expected_exit)
                test_records.append(record)
                if not record["ok"]:
                    errors.append(
                        f"self-test {name!r} failed (exit={record['exit_code']}, expected={expected_exit})"
                    )
                    tests_ok = False

        ok = len(errors) == 0 and builds_ok and hashes_ok and tests_ok
        report_body: dict[str, Any] = {
            "version": 1,
            "ok": ok,
            "manifest_sha256": manifest_sha,
            "copied_files": copied_records,
            "builds": build_records,
            "artifacts": artifact_records,
            "self_tests": test_records,
            "errors": errors,
        }
        report_sha = sha256_bytes(canonical_json_bytes(report_body))
        return {**report_body, "report_sha256": report_sha}
    finally:
        if created_temp and not keep_work_dir:
            shutil.rmtree(active_work, ignore_errors=True)


def parse_args(argv: list[str] | None = None) -> argparse.Namespace:
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("--manifest", type=Path, required=True, help="Path to JSON verification manifest.")
    cli.add_argument("--work-dir", type=Path, default=None, help="Optional isolated working directory.")
    cli.add_argument("--keep-work-dir", action="store_true", help="Keep temporary work directory after exit.")
    cli.add_argument("--write-report", type=Path, default=None, help="Write canonical JSON report to file.")
    return cli.parse_args(argv)


def main(argv: list[str] | None = None) -> int:
    args = parse_args(argv)
    try:
        manifest_path = args.manifest.resolve()
        manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
        report = verify_manifest(
            manifest,
            manifest_dir=manifest_path.parent,
            work_dir=args.work_dir,
            keep_work_dir=args.keep_work_dir,
        )
    except (OSError, ValueError, json.JSONDecodeError) as exc:
        error_payload = {"version": 1, "ok": False, "errors": [str(exc)]}
        print(canonical_json_bytes(error_payload).decode("utf-8"))
        return 1

    rendered = canonical_json_bytes(report).decode("utf-8")
    if args.write_report is not None:
        out_path = args.write_report.resolve()
        out_path.parent.mkdir(parents=True, exist_ok=True)
        out_path.write_text(rendered + "\n", encoding="utf-8")
    print(rendered)
    return 0 if report["ok"] else 1


if __name__ == "__main__":
    raise SystemExit(main())
