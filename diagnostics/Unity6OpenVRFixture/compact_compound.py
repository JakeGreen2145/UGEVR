"""Seal and remove the two original compound OpenVR eye buffers after drain."""
import hashlib
import json
import math
from pathlib import Path
import stat
import sys


def linked(info):
    return stat.S_ISLNK(info.st_mode) or bool(
        getattr(info, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT
    )


def file_bytes(path, maximum):
    info = path.lstat()
    if (linked(info) or not stat.S_ISREG(info.st_mode) or
            info.st_nlink != 1 or info.st_size > maximum):
        raise ValueError(f"unexpected evidence file: {path.name}")
    with path.open("rb") as stream:
        data = stream.read(maximum + 1)
    if len(data) != info.st_size:
        raise ValueError(f"evidence size changed: {path.name}")
    return data


def has_recenter_hud(data, width, height):
    # The native Scene Submit reverses V.
    row = height - 1 - height * 9 // 64
    offset = (row * width + width // 2) * 4
    return data[offset:offset + 4] == bytes((0, 255, 0, 255))


def compact(root):
    root = root.absolute()
    if root.drive.upper() != "X:" or any(
        linked(directory.lstat()) for directory in (root, *root.parents)
    ):
        raise ValueError("expected an ordinary private X audit")

    def record(name):
        return json.loads(file_bytes(root / name, 1 << 20))

    for name in ("player-job.json", "runtime-job.json"):
        job = record(name)
        final = job["job_final"]
        if not (job["clean_pass"] is True and job["drained_cleanly"] is True and
                final["active"] == final["terminated"] == 0 and not final["pids"]):
            raise ValueError("owned process Job did not drain naturally")
    samples = record("runtime-after.json")["samples"]
    if len(samples) != 2 or any(row["owned"] or row["runtimeOrServices"] for row in samples):
        raise ValueError("original terminal samples still show possible writers")
    metrics = record("metrics.json")
    numbers = [metrics[key] for key in ("avg_ms", "p50_ms", "p95_ms", "p99_ms", "fps")]
    if (metrics["componentPassed"] is not True or metrics["matrixQualified"] is not False or
            type(metrics["sample_count"]) is not int or not 8 <= metrics["sample_count"] <= 63 or
            not all(type(value) in (int, float) and math.isfinite(value) and value > 0 for value in numbers) or
            not numbers[1] <= numbers[2] <= numbers[3] or
            not math.isclose(numbers[0] * numbers[4], 1000, rel_tol=1e-9)):
        raise ValueError("compound cadence metrics refused")
    mirrors = root / "mirrors"
    if linked(mirrors.lstat()) or {p.name for p in mirrors.iterdir()} != {
        "scene.json", "left.rgba", "right.rgba"
    }:
        raise ValueError("unexpected mirror inventory")
    scene = json.loads(file_bytes(mirrors / "scene.json", 4096))
    width, height = scene["width"], scene["height"]
    if (scene["frame"] != 65 or scene["revision"] != 1 or
            not scene["priorPresent"] < scene["present"] == scene["afterCopies"] == scene["afterRead"] or
            type(width) is not int or type(height) is not int or not 6 <= width <= 2048 or not 4 <= height <= 2048):
        raise ValueError("original compound stereo bracket refused")
    caps = {}
    for name in ("left.rgba", "right.rgba"):
        path = mirrors / name
        data = file_bytes(path, width * height * 4)
        if len(data) != width * height * 4 or not has_recenter_hud(data, width, height):
            raise ValueError("original recenter HUD pixels refused")
        caps[name] = hashlib.sha256(data).hexdigest()
    if len(set(caps.values())) != 2:
        raise ValueError("original stereo eyes are identical")
    with (root / "compound-compact.json").open("x", encoding="utf-8") as file:
        json.dump({"scene": scene, "metrics": metrics, "eyes": caps}, file)
    for name, digest in caps.items():
        path = mirrors / name
        if hashlib.sha256(file_bytes(path, width * height * 4)).hexdigest() != digest:
            raise ValueError("original eye changed before purge")
        path.unlink()
    with (root / "compound-raw-removed.json").open("x", encoding="utf-8") as file:
        json.dump({"removed": list(caps), "remaining": sorted(p.name for p in mirrors.iterdir())}, file)


if __name__ == "__main__":
    compact(Path(sys.argv[1]))
