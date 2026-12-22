"""Run the pinned, inert observer handoff control on 64-bit Windows."""
import argparse
from contextlib import ExitStack
import ctypes as c
from ctypes import wintypes as w
import hashlib
import json
import os
from pathlib import Path
import secrets
import struct
import time

from diagnostics.UnityIl2CppOpenVr.scene_job import Win32JobRunner
from .compact_compound import linked
from .verify_association import PROCESSES, handoff, valid_hex


PACKET = struct.Struct("<10Q32s32s32s")


def encode(record):
    if not handoff(record):
        raise ValueError("invalid handoff")
    identities = [record[name][field] for name in PROCESSES for field in ("pid", "processCreated")]
    return PACKET.pack(1, *identities, int(record["adapterLuid"], 16),
                       *(bytes.fromhex(record[k]) for k in ("nonce", "brokerNonceSha256", "submitSha256")))


def _locked_image(exe, digest, kernel):
    import msvcrt

    if (not valid_hex(digest, 64) or exe.drive.upper() != "X:" or exe != exe.resolve(strict=True)
            or any(linked(p.lstat()) for p in (exe, *exe.parents))
            or not exe.is_file() or exe.stat().st_nlink != 1):
        raise ValueError("expected an ordinary pinned X observer executable")
    open_file = kernel.CreateFileW
    open_file.argtypes = (w.LPCWSTR, w.DWORD, w.DWORD, w.LPVOID, w.DWORD, w.DWORD, w.HANDLE)
    open_file.restype = w.HANDLE
    # Deny writes and replacement for the entire process lifetime.
    handle = open_file(str(exe), 0x80000000, 1, None, 3, 0x00200000, None)
    if handle in (None, c.c_void_p(-1).value):
        raise c.WinError(c.get_last_error())
    try:
        fd = msvcrt.open_osfhandle(handle, os.O_RDONLY | os.O_BINARY)
    except OSError:
        kernel.CloseHandle(handle)
        raise
    stream = os.fdopen(fd, "rb")
    if hashlib.file_digest(stream, "sha256").hexdigest() != digest:
        stream.close()
        raise ValueError("observer executable digest mismatch")
    return stream


def offline_control(exe, digest, fault=None):
    """Exercise only the built-in CPU worker using disposable, synthetic facts."""
    import msvcrt

    exe = Path(exe)
    win = Win32JobRunner()
    kernel = c.WinDLL("kernel32", use_last_error=True)
    kernel.CloseHandle.argtypes = (w.HANDLE,)
    kernel.CloseHandle.restype = w.BOOL
    kernel.GetCurrentProcess.restype = w.HANDLE
    with _locked_image(exe, digest, kernel), ExitStack() as pipes:
        pipe_in, send = (pipes.enter_context(os.fdopen(fd, mode, buffering=0))
                         for fd, mode in zip(os.pipe(), ("rb", "wb")))
        receive, pipe_out = (pipes.enter_context(os.fdopen(fd, mode, buffering=0))
                             for fd, mode in zip(os.pipe(), ("rb", "wb")))
        job = win.create_job()
        child = None
        try:
            inherited = (job, msvcrt.get_osfhandle(pipe_in.fileno()), msvcrt.get_osfhandle(pipe_out.fileno()))
            try:
                for handle in inherited:
                    os.set_handle_inheritable(handle, True)
                child, pid = win.launch(job, [str(exe), "--offline-handoff", *map(str, inherited)], exe.parent,
                                        inherited=inherited)
            finally:
                os.set_handle_inheritable(job, False)
                pipe_in.close()
                pipe_out.close()
            if not win.is_in_job(child, job) or Path(win.query_image(child)) != exe:
                raise ValueError("observer is outside its private Job or image changed")
            initial = win.accounting(job)
            if initial != dict(active=1, total=1, terminated=0, pids=[pid]):
                raise ValueError(f"observer Job admission accounting differed: {initial}")
            parent_created = win.query_creation_filetime(kernel.GetCurrentProcess())
            observer_created = win.query_creation_filetime(child)
            used_pids = {os.getpid(), pid}
            synthetic_pids = [pid for pid in range(0xFFFFFFF0, 0xFFFFFFFF) if pid not in used_pids]
            record = dict(scene=dict(pid=os.getpid(), processCreated=parent_created),
                          observer=dict(pid=pid, processCreated=observer_created),
                          broker=dict(pid=synthetic_pids[0], processCreated=1),
                          compositor=dict(pid=synthetic_pids[1], processCreated=1), adapterLuid="0000000000000001",
                          nonce=secrets.token_hex(32), brokerNonceSha256=secrets.token_hex(32),
                          submitSha256=hashlib.sha256(b"inert CPU handoff control").hexdigest())
            if fault == "creation":
                record["observer"]["processCreated"] += 1
            if fault == "pid":
                record["observer"]["pid"] = synthetic_pids[2]
            request = encode(record)
            packet = request * (2 if fault == "replay" else 1)
            if send.write(packet) != len(packet):
                raise ValueError("incomplete observer handoff write")
            send.close()
            if win.WaitForSingleObject(child, 10000) != 0:
                raise ValueError("observer handoff exceeded its CPU deadline")
            result = w.DWORD()
            if not win.GetExitCodeProcess(child, c.byref(result)):
                raise c.WinError(c.get_last_error())
            deadline = time.monotonic() + 2
            final = win.accounting(job)
            while (final["active"] or final["pids"]) and time.monotonic() < deadline:
                time.sleep(.01)
                final = win.accounting(job)
            if final != dict(active=0, total=1, terminated=0, pids=[]):
                raise ValueError(f"observer Job did not exit naturally: {final}")
            reply = receive.read(PACKET.size + 1)
            expected_exit = {"creation": 4, "pid": 4, "replay": 3}.get(fault, 0)
            if result.value != expected_exit or reply != (b"" if fault else request):
                raise ValueError("observer transport response differed")
            return dict(offlineHandoffPassed=True, fault=fault, workerExit=result.value, job=final,
                        observer=record["observer"] if not fault else None, runtimeStarted=False,
                        independentAssociation=False, matrixQualified=False)
        finally:
            send.close()  # Unblock only our inert worker. The Job has no kill-on-close.
            if child is not None and win.WaitForSingleObject(child, 10000) == 0:
                win.CloseHandle(child)
            if win.accounting(job)["active"] == 0:
                win.CloseHandle(job)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("exe", type=Path)
    parser.add_argument("sha256")
    args = parser.parse_args()
    try:
        for fault in (None, "creation", "pid", "replay"):
            print(json.dumps(offline_control(args.exe, args.sha256, fault)))
    except (OSError, ValueError) as error:
        parser.error(str(error))
