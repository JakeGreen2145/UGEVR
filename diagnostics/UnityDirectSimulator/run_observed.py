"""Run the opted-in player and two independent observers inside a Windows Job Object."""
import argparse
import ctypes as c
from ctypes import wintypes as w
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import time

PREFIX = "UGEVR_DIRECT_SIMULATOR "
JOINT = re.compile(
    r"joint generation=(\d+) seq=(\d+) session=(\d+) swapchain=(\d+) image=(\d+) "
    r"display=(\d+) width=(\d+) height=(\d+) near=([\d.]+) far=([\d.]+) samples=([\d,]+)"
)


def function(name, result, *args):
    call = getattr(c.WinDLL("kernel32", use_last_error=True), name)
    call.argtypes = args
    call.restype = result
    return call


def creation_time(process):
    call = function("GetProcessTimes", w.BOOL, w.HANDLE, *([c.POINTER(w.FILETIME)] * 4))
    stamps = [w.FILETIME() for _ in range(4)]
    if not call(w.HANDLE(int(process._handle)), *(c.byref(stamp) for stamp in stamps)):
        raise c.WinError(c.get_last_error())
    return stamps[0].dwHighDateTime << 32 | stamps[0].dwLowDateTime


def x_path(path):
    path = path.absolute()
    if path.drive.upper() != "X:" or any(
        (part.exists() and (part.is_symlink() or part.is_junction()))
        for part in (path, *path.parents)
    ):
        raise ValueError("ordinary X-drive path required")
    return path


def verify(log, observers, scene, creation):
    if len(observers) != 2:
        raise ValueError("expected exactly two observer transcripts")
    rows = [line[len(PREFIX):].removesuffix(" ") for line in log.splitlines() if line.startswith(PREFIX)]
    if len(rows) != 14 or rows[0] != "host=Unity2019.4.31f1 backend=Mono pipeline=Built-in api=D3D11":
        raise ValueError("incomplete or unexpected player log")
    for generation, (text, pid, connection) in enumerate(observers, 1):
        records = [json.loads(row) for row in text.splitlines()]
        identity = {"pid": scene, "creation": creation, "observerPid": pid}
        terminal = {"closed": True, "connection": connection, "frames": 5}
        offset = (generation - 1) * 6 + 1
        if len(records) != 7 or records[0] != identity or records[-1] != terminal:
            raise ValueError("invalid original observer transcript")
        for sequence, record in enumerate(records[1:-1], 1):
            match = JOINT.fullmatch(rows[offset + sequence - 1])
            if not match:
                raise ValueError("missing player frame")
            fields = match.groups()
            gen, seq, session, swapchain, image, display, width, height = map(int, fields[:8])
            near, far = map(float, fields[8:10])
            counts = tuple(map(int, fields[10].split(",")))
            if (gen, seq) != (generation, sequence) or not near > far + 1 or far <= 0 or (
                    len(counts) != 4 or min(counts) <= 0):
                raise ValueError("invalid scene geometry")
            expected = {
                "connection": connection, "sequence": sequence, "session": session,
                "swapchain": swapchain, "image": image, "displayTime": display, "extent": [width, height],
            }
            if any(record.get(key) != value for key, value in expected.items()):
                raise ValueError("scene/observer frame mismatch")
            digests = [record.get(name, "") for name in ("jointSha256", "leftSha256", "rightSha256")]
            if not all(re.fullmatch(r"[0-9a-f]{64}", value) for value in digests) or digests[1] == digests[2]:
                raise ValueError("invalid stereo digest evidence")
        if rows[offset + 5] != f"drained generation={generation}":
            raise ValueError("missing original scene drain")
    if rows[-1] != "PASS two drained generations; ten stereo projections":
        raise ValueError("missing terminal scene pass")
    return {"componentPassed": True, "matrixQualified": False, "jointFrames": 10, "drainedGenerations": 2}


def ordinary_binary(path):
    stat = path.stat()
    if not path.is_file() or stat.st_nlink != 1:
        raise ValueError(f"expected an ordinary single-link file: {path}")


def interpreter():
    current = function("GetCurrentProcess", w.HANDLE)()
    query = function("QueryFullProcessImageNameW", w.BOOL, w.HANDLE, w.DWORD,
                     w.LPWSTR, c.POINTER(w.DWORD))
    path = c.create_unicode_buffer(32768)
    length = w.DWORD(len(path))
    if not query(current, 0, path, c.byref(length)):
        raise c.WinError(c.get_last_error())
    return path.value


def reap_children(children):
    rows = []
    for child in reversed(children):
        terminated = child.poll() is None
        if terminated:
            # Popen retains the original process handle, so this cannot target a reused PID.
            child.terminate()
        rows.append({"pid": child.pid, "exit": child.wait(timeout=5), "terminated": terminated})
    return rows

def main():
    cli = argparse.ArgumentParser(description=__doc__)
    for flag in ("player", "runtime", "observer", "audit"):
        cli.add_argument(f"--{flag}", type=Path, required=True)
    cli.add_argument("--runtime-sha256", required=True)
    args = cli.parse_args()
    player, runtime, observer, audit = map(x_path, (args.player, args.runtime, args.observer, args.audit))
    for binary in (player, runtime, observer):
        ordinary_binary(binary)
    python = interpreter()
    with runtime.open("rb") as stream:
        digest = hashlib.file_digest(stream, "sha256").hexdigest().upper()
    if digest != args.runtime_sha256.upper():
        raise ValueError("unexpected private runtime bytes")
    if shutil.disk_usage("C:/").free < 10 * 2**30 or shutil.disk_usage("X:/").free < 50 * 2**30:
        raise RuntimeError("disk floors unavailable")
    audit.mkdir()
    local, temp = audit / "local", audit / "temp"
    local.mkdir()
    temp.mkdir()
    binding, log = audit / "observers.txt", audit / "player.log"
    env = {key: value for key, value in os.environ.items() if not key.startswith("XR_")
           and key != "OPENXR_SIMULATOR_CONFIG"}
    env.update(LOCALAPPDATA=str(local), APPDATA=str(local), TMP=str(temp), TEMP=str(temp))
    children = []
    try:
        scene = subprocess.Popen([
            str(player), "-force-d3d11", "-screen-fullscreen", "0", "-screen-width", "640",
            "-screen-height", "480", "-logFile", str(log), "-ugevr-joint-observer",
            str(runtime), digest, str(binding),
        ], cwd=player.parent, env=env)
        children.append(scene)
        creation = creation_time(scene)
        wait_pipe = function("WaitNamedPipeW", w.BOOL, w.LPCWSTR, w.DWORD)
        peers = []
        connections = [time.time_ns(), time.time_ns() + 1]
        for index, connection in enumerate(connections, 1):
            transcript = audit / f"observer-{index}.jsonl"
            peer = subprocess.Popen([
                python, "-I", "-B", str(observer), "--connection", str(connection), "--pid", str(scene.pid),
                "--creation", str(creation), "--transcript", str(transcript),
            ], cwd=audit, env=env)
            children.append(peer)
            peers.append((peer, transcript, connection))
        for peer, _, connection in peers:
            deadline = time.monotonic() + 5
            while not wait_pipe(rf"\\.\pipe\ugevr-joint-{connection:016x}", 50):
                if time.monotonic() > deadline or scene.poll() is not None or peer.poll() is not None:
                    raise RuntimeError("scene or observer unavailable before pipe binding")
                time.sleep(0.01)
        pending = audit / "observers.pending"
        with pending.open("x", encoding="ascii") as file:
            for peer, _, connection in peers:
                file.write(f"{connection} {peer.pid} {creation_time(peer)}\n")
            file.flush()
            os.fsync(file.fileno())
        pending.rename(binding)
        if scene.wait(timeout=45) != 0:
            raise RuntimeError("scene refused observer integration")
        evidence = []
        for peer, transcript, connection in peers:
            if peer.wait(timeout=5) != 0:
                raise RuntimeError("observer did not exit cleanly")
            evidence.append((transcript.read_text(encoding="utf-8"), peer.pid, connection))
        metrics = verify(log.read_text(encoding="utf-8"), evidence, scene.pid, creation)
        with (audit / "metrics.json").open("x", encoding="utf-8") as file:
            json.dump(metrics, file)
    except Exception as error:
        with (audit / "supervisor-error.txt").open("x", encoding="utf-8") as file:
            file.write(f"{type(error).__name__}: {error}\n")
        raise
    finally:
        with (audit / "owned-children.json").open("x", encoding="utf-8") as file:
            json.dump(reap_children(children), file)

if __name__ == "__main__":
    main()
