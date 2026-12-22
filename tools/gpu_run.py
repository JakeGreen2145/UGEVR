"""Self-verifying single-command GPU validation runner.

Enforces all real GPU/runtime safety rails in code (no multi-agent handoffs):
  1. Clean game copy guard (rejects steamapps\\common before touching the lease)
  2. Disposable save isolation + byte-for-byte SHA-256 restore verification
  3. Exclusive GPU lease via tools/validation_queue/validation_queue.py
  4. Win32 Job Object process-tree teardown (+ optional stray-process check)
  5. Automatic purge of raw .bmp / .depth / .raw dumps after metrics extraction
  6. Compact JSON + Markdown summary suitable for pasting straight into a PR comment
"""

from __future__ import annotations

import argparse
from contextlib import contextmanager
import ctypes
from ctypes import wintypes
from datetime import datetime, timezone
import hashlib
import json
import math
import os
from pathlib import Path
import re
import shutil
import signal
from statistics import median
import subprocess
import sys
import tempfile
import time
from typing import Any, Iterator, Sequence

DEFAULT_QUEUE_CLI = Path(__file__).resolve().parent / "validation_queue" / "validation_queue.py"
RAW_DUMP_SUFFIXES = {".bmp", ".depth", ".raw"}
STEAMAPPS_COMMON_RE = re.compile(r"(?:^|[\\/])steamapps[\\/]common(?:[\\/]|$)", re.IGNORECASE)
FRAME_TIME_METRICS_ENV = "UGEVR_FRAME_TIME_METRICS_PATH"
FRAME_TIME_METRICS_FILENAME = "frame-time-baseline.json"
OPENVR_CADENCE_BASIS = "focused compositor sample intervals"
OPENVR_HOST_FIELDS = {
    "warmupSpacingFloorMs": "spacing floor",
    "priorOutcomeToPoseCallMs": "outcome to next pose call",
    "waitGetPosesMs": "WaitGetPoses",
    "poseReturnToOutcomeMs": "pose return to observed submit",
}
OPENVR_HISTORICAL_FIELDS = {
    "preSubmitGpuMs": "pre-submit GPU",
    "compositorGpuMs": "compositor GPU",
    "totalRenderGpuMs": "total render GPU",
    "compositorSubmitCpuMs": "Submit CPU",
}
FRAME_TIME_LOG_RE = re.compile(r"FRAME_TIME_BASELINE\s+([^\r\n]+)")
FRAME_TIME_KV_RE = re.compile(
    r"\b(sample_count|total_samples|fps|avg_ms|p50_ms|p95_ms|p99_ms)=([0-9]+(?:\.[0-9]+)?)\b"
)


def _as_float(value: Any) -> float | None:
    if isinstance(value, bool) or value is None:
        return None
    try:
        num = float(value)
    except (TypeError, ValueError, OverflowError):
        return None
    if not math.isfinite(num):
        return None
    return num


def _as_int(value: Any) -> int | None:
    if isinstance(value, bool) or value is None:
        return None
    if isinstance(value, int):
        return value
    if isinstance(value, float):
        if not math.isfinite(value) or not value.is_integer():
            return None
        return int(value)
    try:
        if isinstance(value, str):
            return int(value.strip())
        return int(value)
    except (TypeError, ValueError, OverflowError):
        return None


def _normalize_frame_time(raw: Any, source: str) -> dict[str, Any] | None:
    if not isinstance(raw, dict):
        return None
    avg_ms = _as_float(raw.get("avg_ms"))
    p50_ms = _as_float(raw.get("p50_ms"))
    p95_ms = _as_float(raw.get("p95_ms"))
    p99_ms = _as_float(raw.get("p99_ms"))
    fps = _as_float(raw.get("fps"))
    sample_count = _as_int(raw.get("sample_count"))
    total_samples = _as_int(raw.get("total_samples"))

    if fps is None and avg_ms is not None and avg_ms > 0:
        fps = 1000.0 / avg_ms
    if avg_ms is None and fps is not None and fps > 0:
        avg_ms = 1000.0 / fps

    if all(v is None for v in (fps, avg_ms, p50_ms, p95_ms, p99_ms)):
        return None

    result: dict[str, Any] = {
        "fps": round(fps, 2) if fps is not None else None,
        "avg_ms": round(avg_ms, 2) if avg_ms is not None else None,
        "p50_ms": round(p50_ms, 2) if p50_ms is not None else None,
        "p95_ms": round(p95_ms, 2) if p95_ms is not None else None,
        "p99_ms": round(p99_ms, 2) if p99_ms is not None else None,
        "sample_count": sample_count,
        "source": source,
    }
    if raw.get("basis") == OPENVR_CADENCE_BASIS:
        result["basis"] = OPENVR_CADENCE_BASIS
    if total_samples is not None:
        result["total_samples"] = total_samples
    return result


def parse_frame_time_log(text: str, source: str = "log") -> dict[str, Any] | None:
    """Parse the latest FRAME_TIME_BASELINE log line from `text`."""
    if not text:
        return None
    latest: dict[str, Any] | None = None
    for match in FRAME_TIME_LOG_RE.finditer(text):
        parsed: dict[str, Any] = {}
        for key, val in FRAME_TIME_KV_RE.findall(match.group(1)):
            parsed[key] = int(val) if key in ("sample_count", "total_samples") else float(val)
        normalized = _normalize_frame_time(parsed, source=source)
        if normalized is not None:
            latest = normalized
    return latest


def _has_percentiles(frame_time: dict[str, Any] | None) -> bool:
    return frame_time is not None and any(
        frame_time.get(k) is not None for k in ("p50_ms", "p95_ms", "p99_ms")
    )


def _file_prefix_sha256(path: Path, limit: int | None = None) -> str:
    digest = hashlib.sha256()
    remaining = limit
    with path.open("rb") as handle:
        while remaining is None or remaining > 0:
            chunk_size = 65536 if remaining is None else min(65536, remaining)
            chunk = handle.read(chunk_size)
            if not chunk:
                break
            digest.update(chunk)
            if remaining is not None:
                remaining -= len(chunk)
    return digest.hexdigest()


def _snapshot_artifact_files(artifact_dir: Path | None) -> dict[Path, tuple[int, int, str | None]]:
    """Snapshot (mtime_ns, size, sha256) of candidate frame-time files before a run starts."""
    snapshot: dict[Path, tuple[int, int, str | None]] = {}
    if artifact_dir is None or not artifact_dir.is_dir():
        return snapshot
    for path in artifact_dir.rglob("*"):
        if not path.is_file():
            continue
        is_log = path.suffix.lower() in {".log", ".txt"}
        if path.name == FRAME_TIME_METRICS_FILENAME or is_log:
            try:
                st = path.stat()
                digest = _file_prefix_sha256(path) if (is_log and st.st_size > 0) else None
                snapshot[path.resolve()] = (st.st_mtime_ns, st.st_size, digest)
            except OSError:
                continue
    return snapshot


def _is_fresh_artifact(path: Path, pre_run_snapshot: dict[Path, tuple[int, int, str | None]] | None) -> bool:
    if pre_run_snapshot is None:
        return True
    try:
        st = path.stat()
    except OSError:
        return False
    prev = pre_run_snapshot.get(path.resolve())
    if prev is None:
        return True
    return (st.st_mtime_ns, st.st_size) != (prev[0], prev[1])


def extract_frame_time_baseline(
    *,
    metrics_data: Any = None,
    artifact_dir: Path | None = None,
    run_metrics_path: Path | None = None,
    pre_run_snapshot: dict[Path, tuple[int, int, str | None]] | None = None,
    command_output: str = "",
    preparsed_output: dict[str, Any] | None = None,
) -> dict[str, Any] | None:
    """Extract normalized FPS / frame-time baseline metrics from current-run artifacts or logs."""
    fallback_metrics: dict[str, Any] | None = None

    if isinstance(metrics_data, dict):
        for nested_key in ("frame_time", "frame_time_baseline"):
            nested = _normalize_frame_time(metrics_data.get(nested_key), source=f"metrics.{nested_key}")
            if nested is not None:
                return nested
        direct = _normalize_frame_time(metrics_data, source="metrics_json")
        if _has_percentiles(direct):
            return direct
        fallback_metrics = direct

    # 1. Run-specific metrics file exported via UGEVR_FRAME_TIME_METRICS_PATH.
    if run_metrics_path is not None and run_metrics_path.is_file():
        try:
            payload = json.loads(run_metrics_path.read_text(encoding="utf-8-sig"))
        except (OSError, json.JSONDecodeError):
            payload = None
        source = (
            run_metrics_path.relative_to(artifact_dir).as_posix()
            if artifact_dir is not None and artifact_dir in run_metrics_path.parents
            else run_metrics_path.name
        )
        normalized = _normalize_frame_time(payload, source=source)
        if normalized is not None:
            return normalized

    # 2. Current-run stdout/stderr (always belongs to this run; preferred over generic files).
    from_stdout = preparsed_output if preparsed_output is not None else parse_frame_time_log(command_output, source="stdout")
    if from_stdout is not None:
        return from_stdout

    # 3. Freshly created/updated default frame-time-baseline.json under artifact_dir.
    if artifact_dir is not None and artifact_dir.is_dir():
        candidates: list[Path] = []
        root_file = artifact_dir / FRAME_TIME_METRICS_FILENAME
        if root_file.is_file() and _is_fresh_artifact(root_file, pre_run_snapshot):
            candidates.append(root_file)
        for path in sorted(artifact_dir.rglob(FRAME_TIME_METRICS_FILENAME)):
            if path.is_file() and path not in candidates and _is_fresh_artifact(path, pre_run_snapshot):
                candidates.append(path)
        for candidate in candidates:
            try:
                payload = json.loads(candidate.read_text(encoding="utf-8-sig"))
            except (OSError, json.JSONDecodeError):
                continue
            normalized = _normalize_frame_time(payload, source=candidate.relative_to(artifact_dir).as_posix())
            if normalized is not None:
                return normalized

        # 4. Freshly created/updated .log/.txt files under artifact_dir.
        # For pre-existing log files that were appended to during this run, read
        # only the newly appended bytes from the pre-run byte offset so old lines
        # cannot be misattributed to the current run.
        log_files = sorted(
            (
                p for p in artifact_dir.rglob("*")
                if p.is_file() and p.suffix.lower() in {".log", ".txt"} and _is_fresh_artifact(p, pre_run_snapshot)
            ),
            key=lambda p: p.stat().st_mtime,
            reverse=True,
        )
        for log_file in log_files:
            try:
                prev = pre_run_snapshot.get(log_file.resolve()) if pre_run_snapshot is not None else None
                prev_size = prev[1] if prev is not None else 0
                prev_sha = prev[2] if prev is not None else None
                cur_size = log_file.stat().st_size
                if (
                    prev_size > 0
                    and cur_size >= prev_size
                    and prev_sha is not None
                    and _file_prefix_sha256(log_file, limit=prev_size) == prev_sha
                ):
                    start_offset = prev_size
                else:
                    start_offset = 0
                with log_file.open("rb") as handle:
                    if start_offset > 0:
                        handle.seek(start_offset)
                    raw_bytes = handle.read()
                text = raw_bytes.decode("utf-8-sig", errors="replace")
            except OSError:
                continue
            parsed = parse_frame_time_log(text, source=log_file.relative_to(artifact_dir).as_posix())
            if parsed is not None:
                return parsed

    return fallback_metrics


def format_frame_time_summary(frame_time: dict[str, Any]) -> str:
    """Format compact `FPS | avg / p50 / p95 / p99 ms` summary string."""
    def _fmt(key: str) -> str:
        val = frame_time.get(key)
        return f"{val:.2f}" if isinstance(val, (int, float)) else "n/a"

    fps_val = frame_time.get("fps")
    fps_str = f"{fps_val:.2f} FPS" if isinstance(fps_val, (int, float)) else "n/a FPS"
    line = (
        f"{fps_str} | avg {_fmt('avg_ms')} / p50 {_fmt('p50_ms')} / "
        f"p95 {_fmt('p95_ms')} / p99 {_fmt('p99_ms')} ms"
    )
    sample_count = frame_time.get("sample_count")
    if isinstance(sample_count, int):
        line += f" ({sample_count} samples)"
    return line


def check_clean_game_copy(game_dir: Path) -> tuple[bool, str]:
    """Reject missing directories or any path inside Steam's live steamapps\\common."""
    resolved = game_dir.resolve()
    raw = str(resolved)
    if STEAMAPPS_COMMON_RE.search(raw):
        return False, f"refusing live Steam install under steamapps\\common: {raw}"
    if not resolved.is_dir():
        return False, f"game directory does not exist: {raw}"
    return True, f"clean copy verified: {raw}"


def _tree_manifest(root: Path) -> dict[str, str]:
    """Return sorted relative-path -> SHA-256 map for all files under `root`."""
    manifest: dict[str, str] = {}
    if not root.exists():
        return manifest
    for item in sorted(root.rglob("*")):
        if item.is_file():
            digest = hashlib.sha256()
            with item.open("rb") as handle:
                for chunk in iter(lambda: handle.read(65536), b""):
                    digest.update(chunk)
            manifest[item.relative_to(root).as_posix()] = digest.hexdigest()
    return manifest


def _copy_tree_contents(src: Path, dst: Path) -> None:
    dst.mkdir(parents=True, exist_ok=True)
    for item in src.iterdir():
        target = dst / item.name
        if item.is_dir():
            shutil.copytree(item, target, dirs_exist_ok=True)
        else:
            shutil.copy2(item, target)


def _clear_dir(path: Path) -> None:
    if not path.exists():
        return
    for item in list(path.iterdir()):
        if item.is_dir() and not item.is_symlink():
            shutil.rmtree(item)
        else:
            item.unlink()


@contextmanager
def isolated_saves(
    save_dir: Path,
    seed_dir: Path | None = None,
    *,
    require_explicit_allow: bool = False,
) -> Iterator[dict[str, Any]]:
    """Back up `save_dir`, run with a disposable copy, then restore & verify SHA-256.

    Safety invariants:
    - Never clears `save_dir` until the full backup has been copied and SHA-256 verified.
    - When `require_explicit_allow=True`, restoration is blocked by default until the caller
      sets `state["restore_allowed"] = True` after verifying Job teardown and empty process
      inventory; any exception during execution or inventory unwinds safely without touching
      `save_dir`.
    - Preserves `backup_root` by default (even on BaseException / KeyboardInterrupt) and only
      deletes it after a validated restore (or if `save_dir` was never displaced and is intact).
    """
    save_dir = save_dir.resolve()
    existed = save_dir.exists()
    before_manifest = _tree_manifest(save_dir)
    backup_root = Path(tempfile.mkdtemp(prefix="ugevr-save-backup-"))
    backup_dir = backup_root / "original"
    displaced = False
    created_new = False
    state: dict[str, Any] = {
        "enabled": True,
        "save_dir": str(save_dir),
        "pre_files": len(before_manifest),
        "restored": False,
        "error": None,
        "backup_preserved": None,
        "restore_allowed": not require_explicit_allow,
        "block_restore_reason": None,
    }
    try:
        if existed:
            _copy_tree_contents(save_dir, backup_dir)
            backup_manifest = _tree_manifest(backup_dir)
            if backup_manifest != before_manifest:
                raise OSError("initial save backup manifest mismatch; refusing to displace live saves")
            _clear_dir(save_dir)
            displaced = True
        else:
            save_dir.mkdir(parents=True, exist_ok=True)
            created_new = True
        if seed_dir is not None and seed_dir.is_dir():
            _copy_tree_contents(seed_dir, save_dir)
        yield state
    finally:
        # Default to preserving the verified backup until restore is positively validated.
        delete_backup = False
        try:
            block_reason = state.get("block_restore_reason")
            if not displaced and not created_new:
                # Live saves were never cleared or created; leave save_dir untouched.
                after_manifest = _tree_manifest(save_dir)
                if after_manifest == before_manifest and (save_dir.exists() == existed):
                    state["restored"] = True
                    delete_backup = True
                else:
                    state["error"] = "save directory changed before displacement completed"
            elif block_reason:
                state["error"] = f"save restore blocked: {block_reason}"
            elif not state.get("restore_allowed"):
                state["error"] = "save restore blocked: post-run teardown/inventory check did not complete"
            else:
                if existed:
                    _clear_dir(save_dir)
                    if backup_dir.exists():
                        _copy_tree_contents(backup_dir, save_dir)
                elif save_dir.exists():
                    shutil.rmtree(save_dir)
                after_manifest = _tree_manifest(save_dir)
                if after_manifest == before_manifest and (save_dir.exists() == existed):
                    state["restored"] = True
                    delete_backup = True
                else:
                    state["error"] = "save directory manifest mismatch after restore"
        except OSError as exc:
            state["error"] = f"save restore failed: {exc}"
        finally:
            if delete_backup:
                shutil.rmtree(backup_root, ignore_errors=True)
            elif backup_root.exists():
                state["backup_preserved"] = str(backup_root)


def purge_raw_dumps(artifact_dir: Path) -> dict[str, int]:
    """Delete raw .bmp/.depth/.raw dump files under `artifact_dir`, keeping summaries."""
    removed_files = 0
    removed_bytes = 0
    if not artifact_dir.is_dir():
        return {"files": 0, "bytes": 0}
    for path in list(artifact_dir.rglob("*")):
        if path.is_file() and path.suffix.lower() in RAW_DUMP_SUFFIXES:
            try:
                size = path.stat().st_size
                path.unlink()
                removed_files += 1
                removed_bytes += size
            except OSError:
                pass
    return {"files": removed_files, "bytes": removed_bytes}


def find_stray_processes(names: Sequence[str]) -> list[str]:
    """Return any watched process names currently running.

    Raises OSError if the OS process inventory command exits nonzero so callers
    never mistake a failed scan for an empty process list.
    """
    wanted = {n.lower() for n in names if n.strip()}
    if not wanted:
        return []
    found: set[str] = set()
    if os.name == "nt":
        proc = subprocess.run(
            ["tasklist", "/FO", "CSV", "/NH"],
            capture_output=True,
            text=True,
            check=False,
        )
        if proc.returncode != 0:
            detail = (proc.stderr or proc.stdout or "").strip()
            raise OSError(f"tasklist process inventory failed (exit {proc.returncode}): {detail}")
        for line in proc.stdout.splitlines():
            parts = [p.strip().strip('"') for p in line.split(",")]
            if parts and parts[0].lower() in wanted:
                found.add(parts[0])
    else:
        proc = subprocess.run(["ps", "-A", "-o", "comm="], capture_output=True, text=True, check=False)
        if proc.returncode != 0:
            detail = (proc.stderr or proc.stdout or "").strip()
            raise OSError(f"ps process inventory failed (exit {proc.returncode}): {detail}")
        for line in proc.stdout.splitlines():
            name = line.strip()
            if name.lower() in wanted:
                found.add(name)
    return sorted(found)


def _run_in_job_object(
    argv: Sequence[str],
    cwd: Path,
    timeout_s: int,
    env: dict[str, str] | None = None,
) -> dict[str, Any]:
    """Execute `argv` inside a Win32 Job Object (or POSIX process group) with guaranteed teardown."""
    started = time.monotonic()
    timed_out = False
    exit_code: int | None = None
    output = ""
    teardown_method = "win32_job_object" if os.name == "nt" else "posix_process_group"
    teardown_ok = False
    error: str | None = None

    if os.name == "nt":
        import msvcrt
        import threading

        kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)

        class _IO_COUNTERS(ctypes.Structure):
            _fields_ = [(n, ctypes.c_uint64) for n in (
                "ReadOperationCount", "WriteOperationCount", "OtherOperationCount",
                "ReadTransferCount", "WriteTransferCount", "OtherTransferCount",
            )]

        class _BASIC_LIMIT(ctypes.Structure):
            _fields_ = [
                ("PerProcessUserTimeLimit", ctypes.c_int64),
                ("PerJobUserTimeLimit", ctypes.c_int64),
                ("LimitFlags", wintypes.DWORD),
                ("MinimumWorkingSetSize", ctypes.c_size_t),
                ("MaximumWorkingSetSize", ctypes.c_size_t),
                ("ActiveProcessLimit", wintypes.DWORD),
                ("Affinity", ctypes.c_size_t),
                ("PriorityClass", wintypes.DWORD),
                ("SchedulingClass", wintypes.DWORD),
            ]

        class _EXTENDED_LIMIT(ctypes.Structure):
            _fields_ = [
                ("BasicLimitInformation", _BASIC_LIMIT),
                ("IoInfo", _IO_COUNTERS),
                ("ProcessMemoryLimit", ctypes.c_size_t),
                ("JobMemoryLimit", ctypes.c_size_t),
                ("PeakProcessMemoryUsed", ctypes.c_size_t),
                ("PeakJobMemoryUsed", ctypes.c_size_t),
            ]

        class _BASIC_ACCOUNTING(ctypes.Structure):
            _fields_ = [
                ("TotalUserTime", ctypes.c_int64),
                ("TotalKernelTime", ctypes.c_int64),
                ("ThisPeriodTotalUserTime", ctypes.c_int64),
                ("ThisPeriodTotalKernelTime", ctypes.c_int64),
                ("TotalPageFaultCount", wintypes.DWORD),
                ("TotalProcesses", wintypes.DWORD),
                ("ActiveProcesses", wintypes.DWORD),
                ("TotalTerminatedProcesses", wintypes.DWORD),
            ]

        class _SECURITY_ATTRIBUTES(ctypes.Structure):
            _fields_ = [
                ("nLength", wintypes.DWORD),
                ("lpSecurityDescriptor", wintypes.LPVOID),
                ("bInheritHandle", wintypes.BOOL),
            ]

        class _STARTUPINFOW(ctypes.Structure):
            _fields_ = [
                ("cb", wintypes.DWORD),
                ("lpReserved", wintypes.LPWSTR),
                ("lpDesktop", wintypes.LPWSTR),
                ("lpTitle", wintypes.LPWSTR),
                ("dwX", wintypes.DWORD),
                ("dwY", wintypes.DWORD),
                ("dwXSize", wintypes.DWORD),
                ("dwYSize", wintypes.DWORD),
                ("dwXCountChars", wintypes.DWORD),
                ("dwYCountChars", wintypes.DWORD),
                ("dwFillAttribute", wintypes.DWORD),
                ("dwFlags", wintypes.DWORD),
                ("wShowWindow", wintypes.WORD),
                ("cbReserved2", wintypes.WORD),
                ("lpReserved2", ctypes.c_void_p),
                ("hStdInput", wintypes.HANDLE),
                ("hStdOutput", wintypes.HANDLE),
                ("hStdError", wintypes.HANDLE),
            ]

        class _PROCESS_INFORMATION(ctypes.Structure):
            _fields_ = [
                ("hProcess", wintypes.HANDLE),
                ("hThread", wintypes.HANDLE),
                ("dwProcessId", wintypes.DWORD),
                ("dwThreadId", wintypes.DWORD),
            ]

        kernel32.CreateJobObjectW.argtypes = [wintypes.LPVOID, wintypes.LPCWSTR]
        kernel32.CreateJobObjectW.restype = wintypes.HANDLE
        kernel32.SetInformationJobObject.argtypes = [wintypes.HANDLE, ctypes.c_int, wintypes.LPVOID, wintypes.DWORD]
        kernel32.SetInformationJobObject.restype = wintypes.BOOL
        kernel32.QueryInformationJobObject.argtypes = [
            wintypes.HANDLE, ctypes.c_int, wintypes.LPVOID, wintypes.DWORD, ctypes.POINTER(wintypes.DWORD)
        ]
        kernel32.QueryInformationJobObject.restype = wintypes.BOOL
        kernel32.AssignProcessToJobObject.argtypes = [wintypes.HANDLE, wintypes.HANDLE]
        kernel32.AssignProcessToJobObject.restype = wintypes.BOOL
        kernel32.TerminateJobObject.argtypes = [wintypes.HANDLE, wintypes.UINT]
        kernel32.TerminateJobObject.restype = wintypes.BOOL
        kernel32.CreatePipe.argtypes = [
            ctypes.POINTER(wintypes.HANDLE), ctypes.POINTER(wintypes.HANDLE),
            ctypes.POINTER(_SECURITY_ATTRIBUTES), wintypes.DWORD,
        ]
        kernel32.CreatePipe.restype = wintypes.BOOL
        kernel32.SetHandleInformation.argtypes = [wintypes.HANDLE, wintypes.DWORD, wintypes.DWORD]
        kernel32.SetHandleInformation.restype = wintypes.BOOL
        kernel32.CreateProcessW.argtypes = [
            wintypes.LPCWSTR, wintypes.LPWSTR, wintypes.LPVOID, wintypes.LPVOID,
            wintypes.BOOL, wintypes.DWORD, wintypes.LPVOID, wintypes.LPCWSTR,
            ctypes.POINTER(_STARTUPINFOW), ctypes.POINTER(_PROCESS_INFORMATION),
        ]
        kernel32.CreateProcessW.restype = wintypes.BOOL
        kernel32.ResumeThread.argtypes = [wintypes.HANDLE]
        kernel32.ResumeThread.restype = wintypes.DWORD
        kernel32.TerminateProcess.argtypes = [wintypes.HANDLE, wintypes.UINT]
        kernel32.TerminateProcess.restype = wintypes.BOOL
        kernel32.WaitForSingleObject.argtypes = [wintypes.HANDLE, wintypes.DWORD]
        kernel32.WaitForSingleObject.restype = wintypes.DWORD
        kernel32.GetExitCodeProcess.argtypes = [wintypes.HANDLE, ctypes.POINTER(wintypes.DWORD)]
        kernel32.GetExitCodeProcess.restype = wintypes.BOOL
        kernel32.CloseHandle.argtypes = [wintypes.HANDLE]
        kernel32.CloseHandle.restype = wintypes.BOOL

        JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000
        JobObjectBasicAccountingInformation = 1
        JobObjectExtendedLimitInformation = 9
        CREATE_SUSPENDED = 0x00000004
        CREATE_UNICODE_ENVIRONMENT = 0x00000400
        STARTF_USESTDHANDLES = 0x00000100
        HANDLE_FLAG_INHERIT = 0x00000001
        WAIT_OBJECT_0 = 0x00000000
        WAIT_TIMEOUT = 0x00000102

        job = kernel32.CreateJobObjectW(None, None)
        if not job:
            raise OSError(f"CreateJobObjectW failed: {ctypes.get_last_error()}")

        read_pipe = wintypes.HANDLE()
        write_pipe = wintypes.HANDLE()
        pi = _PROCESS_INFORMATION()
        proc_started = False
        read_chunks: list[bytes] = []
        reader_thread: threading.Thread | None = None
        read_fd: int | None = None

        try:
            info = _EXTENDED_LIMIT()
            info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            if not kernel32.SetInformationJobObject(
                job, JobObjectExtendedLimitInformation, ctypes.byref(info), ctypes.sizeof(info)
            ):
                raise OSError(f"SetInformationJobObject failed: {ctypes.get_last_error()}")

            sa = _SECURITY_ATTRIBUTES(ctypes.sizeof(_SECURITY_ATTRIBUTES), None, True)
            if not kernel32.CreatePipe(ctypes.byref(read_pipe), ctypes.byref(write_pipe), ctypes.byref(sa), 0):
                raise OSError(f"CreatePipe failed: {ctypes.get_last_error()}")
            if not kernel32.SetHandleInformation(read_pipe, HANDLE_FLAG_INHERIT, 0):
                raise OSError(f"SetHandleInformation failed: {ctypes.get_last_error()}")

            si = _STARTUPINFOW()
            si.cb = ctypes.sizeof(_STARTUPINFOW)
            si.dwFlags = STARTF_USESTDHANDLES
            si.hStdInput = None
            si.hStdOutput = write_pipe
            si.hStdError = write_pipe

            cmdline = ctypes.create_unicode_buffer(subprocess.list2cmdline(list(argv)))
            env_buf = None
            lp_env = None
            creation_flags = CREATE_SUSPENDED
            if env is not None:
                env_str = "\0".join(f"{k}={v}" for k, v in env.items()) + "\0\0"
                env_buf = ctypes.create_unicode_buffer(env_str)
                lp_env = ctypes.cast(env_buf, wintypes.LPVOID)
                creation_flags |= CREATE_UNICODE_ENVIRONMENT
            created = kernel32.CreateProcessW(
                None,
                cmdline,
                None,
                None,
                True,
                creation_flags,
                lp_env,
                str(cwd),
                ctypes.byref(si),
                ctypes.byref(pi),
            )
            if not created:
                raise OSError(f"CreateProcessW failed: {ctypes.get_last_error()}")
            proc_started = True

            # Parent no longer needs the child's write end of the pipe.
            kernel32.CloseHandle(write_pipe)
            write_pipe = wintypes.HANDLE()

            # Atomically bind the suspended process to the Job Object before any instruction runs.
            if not kernel32.AssignProcessToJobObject(job, pi.hProcess):
                assign_err = ctypes.get_last_error()
                kernel32.TerminateProcess(pi.hProcess, 1)
                raise OSError(f"AssignProcessToJobObject failed: {assign_err}")

            read_fd = msvcrt.open_osfhandle(int(read_pipe.value), os.O_RDONLY)
            read_pipe = wintypes.HANDLE()  # ownership transferred to read_fd

            def _drain_pipe(fd: int) -> None:
                try:
                    while True:
                        chunk = os.read(fd, 8192)
                        if not chunk:
                            break
                        read_chunks.append(chunk)
                except OSError:
                    pass
                finally:
                    try:
                        os.close(fd)
                    except OSError:
                        pass

            reader_thread = threading.Thread(target=_drain_pipe, args=(read_fd,), daemon=True)
            reader_thread.start()
            read_fd = None

            if kernel32.ResumeThread(pi.hThread) == 0xFFFFFFFF:
                resume_err = ctypes.get_last_error()
                kernel32.TerminateJobObject(job, 1)
                raise OSError(f"ResumeThread failed: {resume_err}")

            wait_ms = max(1, int(timeout_s * 1000))
            wait_res = kernel32.WaitForSingleObject(pi.hProcess, wait_ms)
            if wait_res == WAIT_TIMEOUT:
                timed_out = True
                kernel32.TerminateJobObject(job, 1)
                kernel32.WaitForSingleObject(pi.hProcess, 10_000)
                error = f"timed out after {timeout_s}s"
            elif wait_res == WAIT_OBJECT_0:
                code = wintypes.DWORD()
                if kernel32.GetExitCodeProcess(pi.hProcess, ctypes.byref(code)):
                    exit_code = int(code.value)
                else:
                    error = f"GetExitCodeProcess failed: {ctypes.get_last_error()}"
            else:
                error = f"WaitForSingleObject failed: {wait_res} (last_error={ctypes.get_last_error()})"
        except OSError as exc:
            error = str(exc)
        finally:
            if write_pipe.value:
                kernel32.CloseHandle(write_pipe)
            if read_pipe.value:
                kernel32.CloseHandle(read_pipe)
            if read_fd is not None:
                try:
                    os.close(read_fd)
                except OSError:
                    pass

            # Terminate any remaining descendants in the Job Object and verify ActiveProcesses == 0.
            kernel32.TerminateJobObject(job, 0)
            acct = _BASIC_ACCOUNTING()
            ret_len = wintypes.DWORD()
            drained = False
            deadline = time.monotonic() + 5.0
            while time.monotonic() < deadline:
                if kernel32.QueryInformationJobObject(
                    job, JobObjectBasicAccountingInformation, ctypes.byref(acct), ctypes.sizeof(acct), ctypes.byref(ret_len)
                ):
                    if acct.ActiveProcesses == 0:
                        drained = True
                        break
                time.sleep(0.05)

            if proc_started:
                if pi.hThread:
                    kernel32.CloseHandle(pi.hThread)
                if pi.hProcess:
                    kernel32.CloseHandle(pi.hProcess)
            kernel32.CloseHandle(job)

            if reader_thread is not None:
                reader_thread.join(timeout=2.0)
            output = b"".join(read_chunks).decode("utf-8", errors="replace")
            teardown_ok = drained
            if not drained and error is None:
                error = f"Job Object failed to drain (ActiveProcesses={acct.ActiveProcesses})"
    else:
        proc = subprocess.Popen(
            list(argv),
            cwd=str(cwd),
            env=env,
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
            text=True,
            encoding="utf-8",
            errors="replace",
            start_new_session=True,
        )
        try:
            output, _ = proc.communicate(timeout=timeout_s)
            exit_code = int(proc.returncode)
        except subprocess.TimeoutExpired:
            timed_out = True
            try:
                os.killpg(proc.pid, signal.SIGKILL)
            except ProcessLookupError:
                pass
            output, _ = proc.communicate(timeout=10)
            error = f"timed out after {timeout_s}s"
        finally:
            try:
                os.killpg(proc.pid, signal.SIGKILL)
            except ProcessLookupError:
                pass
            except OSError:
                pass
            if proc.poll() is None:
                try:
                    proc.wait(timeout=5)
                except subprocess.TimeoutExpired:
                    pass
            drained = False
            deadline = time.monotonic() + 5.0
            while time.monotonic() < deadline:
                if proc.poll() is not None:
                    try:
                        os.killpg(proc.pid, 0)
                    except ProcessLookupError:
                        drained = True
                        break
                    except PermissionError:
                        # Process group still has a live member we cannot signal.
                        pass
                time.sleep(0.05)
            teardown_ok = drained
            if not drained and error is None:
                error = f"POSIX process group {proc.pid} failed to drain"

    return {
        "exit_code": exit_code,
        "timed_out": timed_out,
        "ok": (not timed_out) and exit_code == 0,
        "duration_s": round(time.monotonic() - started, 2),
        "teardown_method": teardown_method,
        "teardown_ok": teardown_ok,
        "output_tail": "\n".join(output.splitlines()[-15:]),
        "frame_time_from_output": parse_frame_time_log(output, source="stdout"),
        "error": error,
    }


def _call_queue(queue_cli: Path, queue_path: Path | None, subargs: Sequence[str], cwd: Path) -> tuple[int, dict[str, Any]]:
    argv = [sys.executable, "-B", str(queue_cli)]
    if queue_path is not None:
        argv.extend(["--queue", str(queue_path)])
    argv.extend(subargs)
    proc = subprocess.run(argv, cwd=str(cwd), capture_output=True, text=True, check=False, timeout=60)
    payload: dict[str, Any] = {}
    if proc.stdout.strip():
        try:
            payload = json.loads(proc.stdout)
        except json.JSONDecodeError:
            payload = {"raw": proc.stdout.strip()}
    if proc.returncode != 0 and "error" not in payload:
        payload["error"] = proc.stderr.strip() or f"queue cli exited {proc.returncode}"
    return int(proc.returncode), payload


def _git_head(repo: Path) -> str:
    return subprocess.check_output(
        ["git", "-C", str(repo), "rev-parse", "--verify", "HEAD^{commit}"],
        text=True,
    ).strip()


def summarize_openvr_budget(log: str) -> dict[str, dict[str, float | int]]:
    values: dict[str, list[float]] = {key: [] for key in (*OPENVR_HOST_FIELDS, *OPENVR_HISTORICAL_FIELDS)}
    for line in log.splitlines():
        _, found, raw = line.partition("UGEVR_D3D12_BUDGET ")
        if not found:
            continue
        row = dict(field.split("=", 1) for field in raw.split() if "=" in field)
        for key, samples in values.items():
            if key in OPENVR_HISTORICAL_FIELDS and row.get("compositorSample") != "1":
                continue
            ms = _as_float(row.get(key))
            if ms is not None and ms >= 0 and (key != "warmupSpacingFloorMs" or ms > 0):
                samples.append(ms)
    return {key: {"median_ms": median(samples), "samples": len(samples)}
            for key, samples in values.items() if samples}


def format_markdown(report: dict[str, Any]) -> str:
    status = "PASS" if report["ok"] else "FAIL"
    rails = report["safety_rails"]
    lines = [
        f"### Self-Verifying GPU Run: **{status}**",
        f"- Request: `{report['request_id']}` | Commit: `{report['commit'][:12]}` | Duration: `{report['duration_s']}s`",
        f"- Command: `{' '.join(report['command'])}` (exit `{report['exit_code']}`)",
        "- Safety rails: "
        f"clean_game_copy=`{rails['clean_game_copy']}`, "
        f"save_restored=`{rails['save_restored']}`, "
        f"teardown=`{rails['teardown_method']}:{rails['teardown_ok']}`, "
        f"stray_processes=`{len(rails['stray_processes'])}`, "
        f"raw_purged=`{rails['raw_purged']['files']} files ({rails['raw_purged']['bytes']} B)`",
    ]
    if report.get("frame_time") is not None:
        frame_time = report["frame_time"]
        label = "Frame time"
        if frame_time.get("basis") == OPENVR_CADENCE_BASIS:
            label = f"Paced fixture cadence ({OPENVR_CADENCE_BASIS})"
        lines.append(f"- {label}: `{format_frame_time_summary(frame_time)}`")
    budget = report.get("openvr_budget", {})
    for fields, label in ((OPENVR_HOST_FIELDS, "Fixture host timing"),
                          (OPENVR_HISTORICAL_FIELDS, "Historical OpenVR timing, may overlap host intervals")):
        parts = [f"{name} {budget[key]['median_ms']:.3f} ms (n={budget[key]['samples']})"
                 for key, name in fields.items() if key in budget]
        if parts:
            lines.append(f"- {label} (medians): {', '.join(parts)}")
    if report.get("metrics") is not None:
        lines.append(f"- Metrics: `{json.dumps(report['metrics'], sort_keys=True)}`")
    if report.get("errors"):
        lines.append(f"- Errors: {'; '.join(report['errors'])}")
    return "\n".join(lines)


def run_gpu_job(
    *,
    repo: Path,
    command: Sequence[str],
    request_id: str | None = None,
    title: str = "self-verifying GPU run",
    kind: str = "controlled",
    worker: str = "gpu-singleton",
    game_dir: Path | None = None,
    save_dir: Path | None = None,
    save_seed_dir: Path | None = None,
    artifact_dir: Path | None = None,
    keep_raw: bool = False,
    metrics_json: Path | None = None,
    watch_processes: Sequence[str] = (),
    timeout_s: int = 600,
    queue_cli: Path = DEFAULT_QUEUE_CLI,
    queue_path: Path | None = None,
    release_on_cleanup_failure: bool = False,
) -> dict[str, Any]:
    repo = repo.resolve()
    commit = _git_head(repo)
    req_id = request_id or f"gpu-{commit[:8]}-{int(time.time())}"
    errors: list[str] = []
    rails: dict[str, Any] = {
        "clean_game_copy": "skipped",
        "save_restored": "skipped",
        "teardown_method": None,
        "teardown_ok": False,
        "stray_processes": [],
        "raw_purged": {"files": 0, "bytes": 0},
    }

    # 1. Clean game copy guard BEFORE touching the GPU lease
    if game_dir is not None:
        clean_ok, msg = check_clean_game_copy(game_dir)
        rails["clean_game_copy"] = clean_ok
        if not clean_ok:
            return {
                "ok": False,
                "status": "preflight_failed",
                "request_id": req_id,
                "commit": commit,
                "command": list(command),
                "exit_code": None,
                "duration_s": 0.0,
                "safety_rails": rails,
                "errors": [msg],
            }

    # 2. Submit request if needed & claim exclusive GPU lease
    spec = {
        "id": req_id,
        "title": title,
        "commit": commit,
        "kind": kind,
        "expected_runtime": {"target": "gpu-singleton", "estimated_seconds": timeout_s},
        "priority": 10,
        "prerequisites": [],
        "acceptance_criteria": ["self-verifying gpu_run passed with safety rails"],
    }
    if kind == "gameplay":
        spec["prerequisites"].append({
            "type": "gate",
            "id": "save-isolation",
            "commit": commit,
            "description": "Automatic disposable save isolation enforced by gpu_run.py",
        })
        if save_dir is None:
            return {
                "ok": False,
                "status": "preflight_failed",
                "request_id": req_id,
                "commit": commit,
                "command": list(command),
                "exit_code": None,
                "duration_s": 0.0,
                "safety_rails": rails,
                "errors": ["kind=gameplay requires --save-dir for automatic save isolation"],
            }

    with tempfile.NamedTemporaryFile("w", suffix=".json", encoding="utf-8", delete=False) as handle:
        json.dump(spec, handle)
        req_file = Path(handle.name)
    try:
        sub_rc, sub_payload = _call_queue(queue_cli, queue_path, ["submit", str(req_file)], repo)
        if sub_rc != 0 and "already exists" not in str(sub_payload.get("error", "")):
            return {
                "ok": False,
                "status": "submit_failed",
                "request_id": req_id,
                "commit": commit,
                "command": list(command),
                "exit_code": None,
                "duration_s": 0.0,
                "safety_rails": rails,
                "errors": [str(sub_payload.get("error", "submit failed"))],
            }
    finally:
        req_file.unlink(missing_ok=True)

    if kind == "gameplay":
        gate_evidence = Path(tempfile.mkdtemp(prefix="ugevr-save-gate-")) / "save-isolation.txt"
        gate_evidence.write_text(f"save_dir={save_dir}\n", encoding="utf-8")
        _call_queue(
            queue_cli,
            queue_path,
            ["verify-gate", "save-isolation", "--commit", commit, "--evidence", str(gate_evidence)],
            repo,
        )

    claim_rc, claim_payload = _call_queue(
        queue_cli,
        queue_path,
        ["claim", "--repo", str(repo), "--worker", worker, "--id", req_id],
        repo,
    )
    token = claim_payload.get("token") if isinstance(claim_payload, dict) else None
    if claim_rc != 0 or not claim_payload.get("claimed") or not isinstance(token, str):
        return {
            "ok": False,
            "status": "claim_refused",
            "request_id": req_id,
            "commit": commit,
            "command": list(command),
            "exit_code": None,
            "duration_s": 0.0,
            "safety_rails": rails,
            "block_reasons": claim_payload.get("block_reasons", []),
            "errors": [str(claim_payload.get("error", "claim did not grant GPU lease"))],
        }

    # 3. Execute under disposable save isolation + Win32 Job Object teardown.
    # Restore is blocked by default until positive Job accounting + empty stray inventory pass.
    run_res: dict[str, Any] = {
        "ok": False,
        "exit_code": None,
        "timed_out": False,
        "duration_s": 0.0,
        "teardown_method": "win32_job_object" if os.name == "nt" else "posix_process_group",
        "teardown_ok": False,
        "error": None,
        "output_tail": "",
    }
    metrics_data: Any = None
    save_state: dict[str, Any] | None = None
    stray: list[str] = []
    stray_error: str | None = None

    @contextmanager
    def _noop() -> Iterator[None]:
        yield None

    child_env: dict[str, str] | None = None
    run_frame_time_path: Path | None = None
    pre_run_artifact_snapshot = _snapshot_artifact_files(artifact_dir)
    budget_log = None
    if metrics_json is not None:
        candidate = metrics_json.with_name("player.log")
        if not metrics_json.exists() and not candidate.exists():
            budget_log = candidate
    if artifact_dir is not None:
        safe_req = re.sub(r"[^A-Za-z0-9_.-]+", "_", req_id)
        run_frame_time_path = artifact_dir.resolve() / f"frame-time-baseline-{safe_req}.json"
        if run_frame_time_path.exists():
            try:
                run_frame_time_path.unlink()
            except OSError:
                pass
        child_env = os.environ.copy()
        child_env.setdefault(FRAME_TIME_METRICS_ENV, str(run_frame_time_path))

    save_ctx = (
        isolated_saves(save_dir, save_seed_dir, require_explicit_allow=True)
        if save_dir is not None
        else _noop()
    )
    with save_ctx as ctx_state:
        save_state = ctx_state
        try:
            run_res = _run_in_job_object(command, cwd=repo, timeout_s=timeout_s, env=child_env)
        except Exception as exc:
            run_res["error"] = f"runner failed: {exc}"
            if ctx_state is not None:
                ctx_state["block_restore_reason"] = run_res["error"]
        else:
            try:
                stray = find_stray_processes(watch_processes)
            except OSError as exc:
                stray_error = str(exc)
            if ctx_state is not None:
                block_reasons: list[str] = []
                if not run_res["teardown_ok"]:
                    block_reasons.append("Job Object teardown did not drain")
                if stray_error:
                    block_reasons.append(stray_error)
                if stray:
                    block_reasons.append(f"stray processes remain: {', '.join(stray)}")
                if block_reasons:
                    ctx_state["block_restore_reason"] = "; ".join(block_reasons)
                else:
                    ctx_state["restore_allowed"] = True

    rails["teardown_method"] = run_res["teardown_method"]
    rails["teardown_ok"] = run_res["teardown_ok"]
    if not run_res["ok"]:
        errors.append(run_res["error"] or f"command exited {run_res['exit_code']}")

    rails["stray_processes"] = stray
    if stray_error:
        errors.append(stray_error)
    if stray:
        errors.append(f"stray processes remain: {', '.join(stray)}")

    if save_state is not None:
        rails["save_restored"] = bool(save_state["restored"])
        if save_state.get("backup_preserved"):
            rails["backup_preserved"] = save_state["backup_preserved"]
        if not save_state["restored"]:
            errors.append(save_state.get("error") or "save restoration failed")

    # 5. Read metrics if provided, then purge raw .bmp/.depth/.raw dumps
    if metrics_json is not None and metrics_json.is_file():
        try:
            metrics_data = json.loads(metrics_json.read_text(encoding="utf-8-sig"))
        except (OSError, json.JSONDecodeError) as exc:
            errors.append(f"failed reading metrics JSON: {exc}")

    frame_time_data: dict[str, Any] | None = None
    try:
        frame_time_data = extract_frame_time_baseline(
            metrics_data=metrics_data,
            artifact_dir=artifact_dir,
            run_metrics_path=run_frame_time_path,
            pre_run_snapshot=pre_run_artifact_snapshot,
            preparsed_output=run_res.get("frame_time_from_output"),
        )
    except Exception as exc:
        errors.append(f"failed extracting frame-time baseline: {exc}")

    openvr_budget = {}
    if (budget_log is not None and isinstance(metrics_data, dict) and
            metrics_data.get("basis") == OPENVR_CADENCE_BASIS):
        try:
            with budget_log.open("r", encoding="utf-8-sig", errors="replace") as stream:
                log = stream.read(4 * 1024 * 1024 + 1)
            if len(log) <= 4 * 1024 * 1024:
                openvr_budget = summarize_openvr_budget(log)
        except OSError:
            pass  # Supplemental timing may be missing without invalidating the run.

    if artifact_dir is not None and not keep_raw:
        rails["raw_purged"] = purge_raw_dumps(artifact_dir)

    cleanup_ok = (
        bool(rails["teardown_ok"])
        and (rails["save_restored"] in (True, "skipped"))
        and not stray
        and stray_error is None
    )
    all_ok = bool(run_res["ok"]) and cleanup_ok and not errors

    # 6. Write compact receipt and finalize queue lease
    out_dir = artifact_dir.resolve() if artifact_dir is not None else Path(tempfile.mkdtemp(prefix="ugevr-gpu-run-"))
    out_dir.mkdir(parents=True, exist_ok=True)
    receipt_path = out_dir / f"gpu-run-{req_id}.json"

    report: dict[str, Any] = {
        "ok": all_ok,
        "status": "passed" if all_ok else "failed",
        "request_id": req_id,
        "commit": commit,
        "recorded_at": datetime.now(timezone.utc).isoformat(timespec="seconds"),
        "command": list(command),
        "exit_code": run_res["exit_code"],
        "duration_s": run_res["duration_s"],
        "safety_rails": rails,
        "frame_time": frame_time_data,
        "metrics": metrics_data,
        "receipt_path": str(receipt_path),
        "errors": errors,
    }
    if openvr_budget:
        report["openvr_budget"] = openvr_budget
    receipt_path.write_text(json.dumps(report, indent=2, sort_keys=True) + "\n", encoding="utf-8")

    if not cleanup_ok and not release_on_cleanup_failure:
        report["queue_action"] = "held_for_recovery"
        report["lease_held"] = True
    else:
        action = "complete" if all_ok else "fail"
        with tempfile.NamedTemporaryFile("w", suffix=".json", encoding="utf-8", delete=False) as handle:
            json.dump({
                "summary": f"gpu_run {report['status']} (exit={run_res['exit_code']}, cleanup_ok={cleanup_ok})",
                "evidence_paths": [str(receipt_path)],
            }, handle)
            res_file = Path(handle.name)
        try:
            fin_rc, fin_payload = _call_queue(
                queue_cli,
                queue_path,
                [action, req_id, "--token", token, "--result", str(res_file)],
                repo,
            )
            report["queue_action"] = action
            report["lease_held"] = fin_rc != 0
            if fin_rc != 0:
                report["ok"] = False
                report["status"] = "failed"
                report["errors"].append(f"queue {action} failed: {fin_payload.get('error')}")
        finally:
            res_file.unlink(missing_ok=True)

    return report


def parse_args(argv: Sequence[str] | None = None) -> argparse.Namespace:
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("--repo", type=Path, default=Path.cwd(), help="Clean git checkout path.")
    cli.add_argument("--request-id", default=None, help="Queue request ID (auto-generated if omitted).")
    cli.add_argument("--title", default="self-verifying GPU run", help="Short run title.")
    cli.add_argument("--kind", choices=("controlled", "simulated", "gameplay"), default="controlled")
    cli.add_argument("--worker", default="gpu-singleton", help="Worker name for the lease.")
    cli.add_argument("--game-dir", type=Path, default=None, help="Game copy path (must NOT be in steamapps\\common).")
    cli.add_argument("--save-dir", type=Path, default=None, help="Save directory to isolate and auto-restore.")
    cli.add_argument("--save-seed-dir", type=Path, default=None, help="Optional disposable seed saves.")
    cli.add_argument("--artifact-dir", type=Path, default=None, help="Artifact directory (raw dumps purged unless --keep-raw).")
    cli.add_argument("--keep-raw", action="store_true", help="Skip purging raw .bmp/.depth/.raw dumps.")
    cli.add_argument("--metrics-json", type=Path, default=None, help="Optional metrics JSON produced by the run.")
    cli.add_argument("--watch-process", action="append", default=[], help="Process name that must not remain running after teardown.")
    cli.add_argument("--timeout", type=int, default=600, help="Command timeout in seconds.")
    cli.add_argument("--queue", type=Path, default=None, help="Optional alternate queue JSON path.")
    cli.add_argument("--release-on-cleanup-failure", action="store_true")
    cli.add_argument("--comment-pr", default=None, help="Post compact Markdown result directly to this GitHub PR number/URL.")
    cli.add_argument("--json", dest="as_json", action="store_true", help="Emit JSON instead of Markdown.")
    cli.add_argument("command", nargs=argparse.REMAINDER, help="Command to execute (prefix with --).")
    return cli.parse_args(argv)


def main(argv: Sequence[str] | None = None) -> int:
    args = parse_args(argv)
    cmd = list(args.command)
    if cmd and cmd[0] == "--":
        cmd = cmd[1:]
    if not cmd:
        print("error: command is required (pass after --)", file=sys.stderr)
        return 2

    report = run_gpu_job(
        repo=args.repo,
        command=cmd,
        request_id=args.request_id,
        title=args.title,
        kind=args.kind,
        worker=args.worker,
        game_dir=args.game_dir,
        save_dir=args.save_dir,
        save_seed_dir=args.save_seed_dir,
        artifact_dir=args.artifact_dir,
        keep_raw=args.keep_raw,
        metrics_json=args.metrics_json,
        watch_processes=args.watch_process,
        timeout_s=args.timeout,
        queue_path=args.queue,
        release_on_cleanup_failure=args.release_on_cleanup_failure,
    )
    markdown = format_markdown(report)
    if args.comment_pr:
        subprocess.run(["gh", "pr", "comment", args.comment_pr, "--body", markdown], cwd=str(args.repo), check=True)
    print(json.dumps(report, indent=2, sort_keys=True) if args.as_json else markdown)
    return 0 if report.get("ok") else 1


if __name__ == "__main__":
    raise SystemExit(main())
