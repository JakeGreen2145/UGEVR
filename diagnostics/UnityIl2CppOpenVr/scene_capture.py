"""Seal single-Scene fixture captures and purge only independently bound raw files."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import stat
import sys

from single_scene import exact_x, read_pin, require, runtime_processes, write_atomic_json

MAX_RAW = 32 << 20
BMP = re.compile(r"[12]-([1-9]|1[0-9]|2[0-4])-[LR]\.bmp(?:-submitted\.bmp)?")
RGBA = {"left.rgba", "right.rgba"}


def capture_identity(path):
    before = exact_x(path).lstat()
    require(stat.S_ISREG(before.st_mode) and before.st_nlink == 1 and before.st_size <= MAX_RAW,
            f"Unexpected capture type or length: {path}")
    with path.open("rb") as stream:
        opened = os.fstat(stream.fileno())
        require(os.path.samestat(before, opened), "Capture identity changed before reading")
        sha = hashlib.file_digest(stream, "sha256").hexdigest()
        after = os.fstat(stream.fileno())
    require((before.st_size, before.st_mtime_ns) == (after.st_size, after.st_mtime_ns) and
            os.path.samestat(before, after), "Capture changed while reading")
    return dict(identity=[before.st_dev, before.st_ino, before.st_size, before.st_mtime_ns], sha256=sha)


def accepted_names(profile, names):
    require(isinstance(names, dict) and len(names) <= 8, "Unexpected raw capture count")
    if profile == "il2cpp-d3d11":
        require(all(BMP.fullmatch(name) for name in names), "Unrecognized D3D11 capture")
    elif profile == "mono-d3d12":
        require(names.keys() <= RGBA, "Unrecognized D3D12 capture")
    else:
        raise ValueError("Unknown Scene profile")


def original_inputs(root, disposition):
    player = read_pin(root / "player-job.json", disposition["playerJobSha256"])
    runtime = read_pin(root / "runtime-job.json", disposition["runtimeJobSha256"])
    after = read_pin(root / "runtime-after.json", disposition["runtimeAfterSha256"])
    require(disposition["writerAbsent"] is True and type(disposition["supervisorExit"]) is int and
            len(after["samples"]) == 2 and
            all(sample["owned"] == sample["runtimeOrServices"] == [] for sample in after["samples"]) and
            all(job["root_in_private_job"] is True and job["job_final"]["active"] == 0 and
                job["job_final"]["pids"] == [] for job in (player, runtime)) and
            not runtime_processes(), "Original Jobs or runtime have not been reconciled")
    handoff = read_pin(root / "handoff.json", disposition["handoffSha256"])
    require(player["argv"] == handoff["playerArgv"] and player["root_image"] == handoff["player"],
            "Original Scene handoff or player Job changed")
    require(disposition["sceneProfile"] == handoff["sceneProfile"], "Scene profile changed")
    accepted_names(handoff["sceneProfile"], disposition["eyes"])
    return player, runtime, handoff


def read_original_log(root, disposition):
    path = exact_x(root / "player.log")
    with path.open("rb") as stream:
        raw = stream.read((8 << 20) + 1)
    require(len(raw) <= 8 << 20 and hashlib.sha256(raw).hexdigest() == disposition["playerLogSha256"],
            "Original player log changed")
    return raw.decode("utf-8")


def scene_diagnostic(scene, log, player, captures, directory, nonce):
    prefix = "UGEVR_D3D12_FIXTURE "
    statuses = [line.removeprefix(prefix).strip() for line in log.splitlines()
                if line.startswith((prefix + "SCENE_MIRROR_CAPTURED", prefix + "SCENE_SUBMIT_ONLY",
                                    prefix + "SCENE_HELD", prefix + "SCENE_REFUSED"))]
    require(statuses == ["SCENE_MIRROR_CAPTURED same-client only; consumer retirement unverified"],
            "Scene did not complete a same-client mirror capture")
    integers = ("generation", "frame", "revision", "present", "width", "height", "pid", "priorPresent",
                "afterCopies", "afterRead", "openingQpc", "closingQpc", "qpcFrequency", "processCreated", "leftFormat", "rightFormat")
    require(all(type(scene.get(key)) is int and scene[key] > 0 for key in integers) and
            scene["frame"] == 17 and scene["revision"] == 1 and scene["generation"] <= 254 and
            scene["pid"] == player["root_pid"] and scene["processCreated"] == player["root_created_filetime"] and
            {scene["leftFormat"], scene["rightFormat"]} <= {28, 87} and
            scene["priorPresent"] < scene["present"] == scene["afterCopies"] == scene["afterRead"] and
            scene["openingQpc"] <= scene["closingQpc"] and
            6 <= scene["width"] <= 2048 and 4 <= scene["height"] <= 2048 and
            scene.get("independentAssociation") is False and scene.get("consumerRetired") is False,
            "D3D12 Scene receipt does not bind a complete same-client bracket")
    require(all(row["identity"][2] == scene["width"] * scene["height"] * 4 for row in captures.values()),
            "D3D12 eye lengths do not match the observed Scene dimensions")
    submit_prefix = f"UGEVR_D3D12_SCENE submit nonce={nonce} generation={scene['generation']} frame="
    observed = [line.strip() for line in log.splitlines() if line.startswith("UGEVR_D3D12_SCENE submit ")]
    expected = [f"{submit_prefix}{frame} revision=1 status=Submitted transfer=Complete left=0 right=0"
                for frame in (16, 17)]
    require(observed == expected, "Missing exact warmup and scored Scene submissions")
    tag_rows = {}
    for eye, name in enumerate(("left.rgba", "right.rgba")):
        path = directory / name
        require(capture_identity(path) == captures[name], "Original Scene eye changed")
        pixels = []
        with path.open("rb") as stream:
            for band in range(3):
                column = (2 * band + 1) * scene["width"] // 6
                stream.seek((scene["height"] // 2 * scene["width"] + column) * 4)
                marker = scene["frame"] + (2 - band if eye else band)
                expected_pixel = bytes((scene["generation"], 255, marker, 255) if eye else
                                       (255, scene["generation"], marker, 255))
                pixel = stream.read(4)
                require(pixel == expected_pixel, "Original Scene eye marker band differs")
                pixels.append(list(pixel))
        require(capture_identity(path) == captures[name], "Scene eye changed during pixel read")
        tag_rows[name] = pixels
    return {"scene": scene, "tagBands": tag_rows, "sameClientDiagnosticOnly": True}


def seal(root, disposition, disposition_sha):
    player, runtime, handoff = original_inputs(root, disposition)
    log = read_original_log(root, disposition)
    captures = exact_x(root / "mirrors")
    eyes = disposition["eyes"]
    raw_names = {p.name for p in captures.iterdir() if p.suffix.lower() in {".bmp", ".rgba"}}
    require(raw_names == eyes.keys(), "Original capture inventory differs from independent disposition")
    for name, original in eyes.items():
        require(capture_identity(captures / name) == original, f"Original capture changed: {name}")
    refusal = None
    metrics = None
    clean = disposition["supervisorExit"] == 0 and all(
        j["clean_pass"] and j["exit_code"] == 0 and j["job_final"]["terminated"] == 0 for j in (player, runtime))
    observed = root / "runtime-observations.json"
    if not clean or "runtimeObservationsSha256" not in disposition:
        refusal = "Original Scene supervisor or Jobs refused"
    else:
        terminal = read_pin(exact_x(observed), disposition["runtimeObservationsSha256"])
        require(terminal["nonce"] == handoff["nonce"] and terminal["appKey"] == handoff["appKey"] and
                terminal["player"]["pid"] == player["root_pid"] and
                terminal["player"]["creationUtc"] == player["root_created_utc"] and
                terminal["finalInventory"]["gracefulExit"] is True,
                "Original outgoing Scene/runtime custody changed")
    if refusal is None and handoff["sceneProfile"] == "il2cpp-d3d11":
        sys.path.insert(0, str(Path(__file__).resolve().parents[2]))
        from diagnostics import il2cpp_openvr_stack_evidence as verifier

        pipeline = disposition["pipeline"]
        require(pipeline in {"Built-in", "URP", "HDRP"}, "Unknown fixture pipeline")
        try:
            verifier.records(log, handoff["nonce"], player_pid=player["root_pid"], pipeline=pipeline)
            metrics, consumed = verifier.compact(root, log, handoff["nonce"], pipeline=pipeline)
            require(set(consumed) == {captures / name for name in eyes},
                    "Decoder did not consume the independently pinned capture set")
            for name, original in eyes.items():
                require(capture_identity(captures / name) == original, "Capture changed during reduction")
        except (ValueError, OSError, RuntimeError) as error:
            refusal, metrics = str(error), None
    elif refusal is None:
        # A same-client D3D12 diagnostic is not a matrix or retirement witness.
        try:
            require(eyes.keys() == RGBA, "Expected both D3D12 diagnostic eyes")
            scene = read_pin(exact_x(captures / "scene.json"), disposition["sceneSha256"])
            metrics = scene_diagnostic(scene, log, player, eyes, captures, handoff["nonce"])
        except (KeyError, OSError, RuntimeError, ValueError) as error:
            refusal = str(error)
    pending = root / "scene-capture-compact.json"
    if metrics is not None and handoff["sceneProfile"] == "il2cpp-d3d11":
        mirror = root / "mirror-metrics.json"
        if mirror.exists():
            require(json.loads(exact_x(mirror).read_bytes()) == metrics, "Existing mirror metrics differ")
        else:
            write_atomic_json(mirror, metrics)
    observation_rows = [line for line in log.splitlines()
                        if line.startswith(("UGEVR_IL2CPP_OPENVR", "UGEVR_D3D12_FIXTURE SCENE_"))]
    write_atomic_json(pending, dict(dispositionSha256=disposition_sha, sceneProfile=handoff["sceneProfile"],
                                   refusal=refusal, metrics=metrics, eyes=eyes,
                                   observations=observation_rows[-256:] if refusal else [],
                                   qualification=False))
    with pending.open("rb") as stream:
        digest = hashlib.file_digest(stream, "sha256").hexdigest()
    print(json.dumps(dict(compactSha256=digest, refused=refusal is not None)), flush=True)
    return refusal is None


def cleanup(root, disposition, disposition_sha, compact_sha, *, verify_removed):
    original_inputs(root, disposition)
    read_original_log(root, disposition)
    row = read_pin(root / "scene-capture-compact.json", compact_sha)
    eyes = disposition["eyes"]
    require(row["dispositionSha256"] == disposition_sha and row["eyes"] == eyes,
            "Compact seal does not bind the independently reviewed capture identities")
    captures = exact_x(root / "mirrors")
    for name, original in eyes.items():
        path = captures / name
        intent = root / (name + ".delete-intent.json")
        done = root / (name + ".deleted.json")
        binding = dict(dispositionSha256=disposition_sha, compactSha256=compact_sha, original=original)
        if intent.exists():
            require(json.loads(exact_x(intent).read_bytes()) == binding, "Existing delete intent changed")
        if verify_removed or done.exists():
            require(intent.is_file() and json.loads(exact_x(done).read_bytes()) == binding and
                    not path.exists() and not path.is_symlink(), "Original eye removal is not reconciled")
            continue
        if path.exists() or path.is_symlink():
            require(capture_identity(path) == original, "Capture identity or bytes changed before deletion")
            if not intent.exists():
                write_atomic_json(intent, binding)
            require(capture_identity(path) == original, "Capture changed after recording deletion intent")
            path.unlink()
        else:
            require(intent.is_file(), "Original capture missing without a retained deletion intent")
        write_atomic_json(done, binding)
    remaining = {p.name for p in captures.iterdir() if p.suffix.lower() in {".bmp", ".rgba"}}
    require(not remaining, "Raw capture files remain")
    print(json.dumps(dict(compactSha256=compact_sha, rawAbsent=True, refused=row["refusal"] is not None)))
    return row["refusal"] is None


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("mode", choices=("seal", "purge", "verify-removed"))
    parser.add_argument("audit", type=Path)
    parser.add_argument("--disposition-sha256", required=True)
    parser.add_argument("--compact-sha256")
    args = parser.parse_args()
    root = exact_x(args.audit)
    disposition = read_pin(exact_x(root / "independent-player-disposition.json"), args.disposition_sha256)
    if args.mode == "seal":
        require(args.compact_sha256 is None, "Sealing cannot reuse a compact pin")
        passed = seal(root, disposition, args.disposition_sha256)
    else:
        require(args.compact_sha256, "Retain and supply the exact original compact SHA-256")
        passed = cleanup(root, disposition, args.disposition_sha256, args.compact_sha256,
                         verify_removed=args.mode == "verify-removed")
    return 0 if passed else 1


if __name__ == "__main__":
    sys.exit(main())
