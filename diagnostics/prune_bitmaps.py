"""Conservative housekeeping for generated UGEVR bitmaps. Dry run by default."""
import argparse
import json
import os
from pathlib import Path
import re
import stat
import struct
import time
import uuid

KEEP = 6
MIN_AGE = 3 * 3600
RAW = re.compile(r"compositor-(left|right)-([1-9][0-9]*)\.bmp(?:-submitted\.bmp)?")
CASES = ("x", "y", "z", "yaw", "pitch", "roll", "reset")


def plain(path, directory=False):
    try:
        info = path.lstat()
    except FileNotFoundError:
        return False
    return (not getattr(info, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT
            and (stat.S_ISDIR(info.st_mode) if directory else stat.S_ISREG(info.st_mode) and info.st_nlink == 1))


def safe_dir(path):
    return all(plain(p, True) for p in (path, *path.parents))


def pinned(path):
    return any(re.match(r"[._-]*(keep|retain|pin|protect|preserve)", item.name, re.I)
               and not plain(item, True) for item in path.iterdir())


def fields(path):
    if not plain(path) or path.stat().st_size > 131072:
        return {}
    result = {}
    data = path.read_bytes()
    encoding = "utf-16" if data.startswith((b"\xff\xfe", b"\xfe\xff")) else "utf-8-sig"
    for line in data.decode(encoding).splitlines():
        match = re.fullmatch(r'([a-z_]+): "([^"]*)"', line)
        if match:
            key, value = match.groups()
            if key in result:
                return {}
            result[key] = value
    return result


def completed(session):
    record = fields(session / "session.yaml")
    stop = fields(session / "stop.txt")
    required = dict(state="stopped", owned_process="true", cleanup_complete="true", deployment_restored="true")
    if not all(record.get(k) == stop.get(k) == v for k, v in required.items()):
        return None
    if stop.get("process_alive") != "false" or any(not record.get(k) or record[k] != stop.get(k)
            for k in ("run_id", "process_id", "process_start_utc_ticks")):
        return None
    key = record["run_id"]
    return key if str(uuid.UUID(key)) == key else None


def generated(path):
    sidecar = path.with_name(path.name + ".txt")
    if not plain(path) or not plain(sidecar) or sidecar.stat().st_size > 256:
        return False
    fmt = re.fullmatch(rb"width=(\d+) height=(\d+) format=\d+ arraySize=\d+ mipLevels=\d+ sampleCount=\d+",
                       sidecar.read_bytes().strip())
    if not fmt:
        return False
    width, height = map(int, fmt.groups())
    size = 54 + width * height * 4
    if not (0 < width <= 16384 and 0 < height <= 16384 and path.stat().st_size == size):
        return False
    with path.open("rb") as image:
        return image.read(34) == struct.pack("<2sI4xIIiiHHI", b"BM", size, 54, 40, width, -height, 1, 32, 0)


def sessions(root):
    # Only the two established layouts, evidence/run and evidence/batch/run.
    if not safe_dir(root):
        return
    for batch in root.iterdir():
        if not plain(batch, True) or batch.name.startswith("openvr-") or batch.name.endswith("-sweep"):
            continue
        if plain(batch / "session.yaml"):
            yield batch
        else:
            for session in batch.iterdir():
                if plain(session, True) and plain(session / "session.yaml"):
                    yield session


def candidates(session, key, raw_root):
    images = session / "UnityVR-evidence"
    sweep = session.with_name(session.name + "-sweep")
    folders = [images]
    if safe_dir(sweep):
        folders.extend(sweep / name for name in CASES)
    # Never interpret an evidence pointer as authority to delete files.
    external = raw_root / key
    if not safe_dir(images):
        return []
    if plain(images / "raw-bmp-directory.txt") and safe_dir(external):
        if Path((images / "raw-bmp-directory.txt").read_text().strip()) == external:
            folders.append(external)
    if any(pinned(p) for p in [session.parent, session, sweep, *folders] if safe_dir(p)):
        return []
    files = []
    for folder in folders:
        if not safe_dir(folder):
            continue
        for path in folder.iterdir():
            match = RAW.fullmatch(path.name)
            if not match or not plain(path) or not plain(folder / (path.name + ".txt")):
                continue
            frame = match[2]
            if all(plain(images / name) for name in
                   (f"capture-{frame}.json", f"eye-0-{frame}.png", f"eye-1-{frame}.png")):
                files.append(path)
    return files


def prune(roots, raw_root, apply=False, now=None):
    cutoff = (time.time() if now is None else now) - MIN_AGE
    report = dict(apply=apply, eligible_runs=0, protected_runs=0, files=0, bytes=0, skipped=[], runs=[])
    for root in roots:
        runs = []
        for session in sessions(root):
            try:
                key = completed(session)
                if not key:
                    continue
                files = candidates(session, key, raw_root)
                if files:
                    stamp = max(p.stat().st_mtime for p in [session / "stop.txt", session / "session.yaml", *files])
                    runs.append((stamp, session, key, files))
            except (OSError, ValueError):
                report["skipped"].append(str(session))
        for index, (stamp, session, key, files) in enumerate(sorted(runs, reverse=True)):
            if index < KEEP or stamp >= cutoff:
                report["protected_runs"] += 1
                continue
            try:
                if not safe_dir(session) or completed(session) != key:
                    continue
                current = set(candidates(session, key, raw_root))
                if current != set(files) or any(p.stat().st_mtime >= cutoff for p in current):
                    continue
                verified = [p for p in files if generated(p)]
                if not verified or completed(session) != key or set(candidates(session, key, raw_root)) != current:
                    continue
                report["eligible_runs"] += 1
                report["runs"].append(str(session))
                for path in verified:
                    size = path.stat().st_size
                    if apply:
                        path.unlink()
                    report["bytes"] += size
                    report["files"] += 1
            except (OSError, ValueError):
                report["skipped"].append(str(session))
    return report


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--apply", action="store_true")
    parser.add_argument("--automatic", action="store_true")
    args = parser.parse_args()
    config = Path(os.environ["LOCALAPPDATA"]) / "UGEVR" / "raw-bmp-root.txt"
    raw = Path(config.read_text(encoding="utf-8-sig").strip())
    if raw != Path(r"X:\UGEVR\RawStereo") or not safe_dir(raw):
        raise SystemExit("Expected the configured X: bitmap store. No files removed.")
    roots = [Path(__file__).resolve().parents[1] / "evidence", Path(r"X:\Projects\UnityVRInjector\evidence")]
    if args.apply:
        import msvcrt
        lock = config.with_name("raw-bmp-prune.lock").open("a+b")
        lock.seek(0)
        try:
            msvcrt.locking(lock.fileno(), msvcrt.LK_NBLCK, 1)
        except OSError:
            raise SystemExit("Bitmap housekeeping already running.")
        stamp = config.with_name("raw-bmp-prune.json")
        if args.automatic and stamp.exists() and time.time() - stamp.stat().st_mtime < 1800:
            raise SystemExit(0)
    report = json.dumps(prune(roots, raw, args.apply))
    if args.apply:
        temporary = stamp.with_suffix(".tmp")
        temporary.write_text(report, encoding="utf-8")
        temporary.replace(stamp)
    print(report)
