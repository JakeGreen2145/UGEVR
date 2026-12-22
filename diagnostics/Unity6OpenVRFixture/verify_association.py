"""Replay pinned association and sentinel inputs without enabling qualification."""
import argparse
import hashlib
import json
from pathlib import Path, PureWindowsPath
import re
import struct

from .compact_compound import file_bytes
from .verify_geometry import _fields, _key, _observer, verify


def valid_hex(value, length):
    return type(value) is str and re.fullmatch(f"[0-9a-f]{{{length}}}", value) is not None and value != "0" * length


def process(value):
    return (type(value) is dict and set(value) == {"pid", "processCreated"}
            and type(value["pid"]) is int and 0 < value["pid"] < 2**32
            and type(value["processCreated"]) is int and 0 < value["processCreated"] < 2**64)


PROCESSES = ("scene", "observer", "broker", "compositor")
HANDOFF_FIELDS = {"nonce", "brokerNonceSha256", "adapterLuid", "submitSha256", *PROCESSES}
OBSERVER_REPLY = struct.Struct("<Q6I11Q2I32s24s2I64s")
IL2CPP_PAYLOAD = ("GameAssembly.dll", "D3D12OpenVRFixture_Data/il2cpp_data/Metadata/global-metadata.dat")


def observer_eye_layout(data):
    fields = OBSERVER_REPLY.unpack(data)
    width, height, hashes = fields[-3:]
    left, right = fields[-7:-5]
    if not 6 <= width <= 2048 or not 4 <= height <= 2048 or any(fmt not in (28, 29, 87) for fmt in (left, right)):
        raise ValueError("invalid native observer eye layout")
    eyes = dict(left=hashes[:32].hex(), right=hashes[32:].hex())
    if not all(valid_hex(digest, 64) for digest in eyes.values()):
        raise ValueError("missing native independent eye digest")
    return dict(width=width, height=height, formats=dict(left=left, right=right), eyes=eyes)


def observation(data, processes, key, digest):
    if len(data) != OBSERVER_REPLY.size:
        raise ValueError("unexpected native observer reply extent")
    (status, observer_pid, scene_pid, present, after_copies, after_read, prior,
     observer_created, scene_created, generation, frame, revision, queue_us, full_us,
     arm_us, opening, closing, frequency, left, right, observed_digest, tags, _width, _height,
     _eye_hashes) = OBSERVER_REPLY.unpack(data)
    if (status != 1 or (generation, frame, revision) != key or observed_digest.hex() != digest
            or (observer_pid, observer_created) != (processes["observer"]["pid"], processes["observer"]["processCreated"])
            or (scene_pid, scene_created) != (processes["scene"]["pid"], processes["scene"]["processCreated"])
            or not 0 <= queue_us <= full_us <= 5_000_000 or not 0 <= arm_us < 5_000_000
            or any(fmt not in (28, 29, 87) for fmt in (left, right))):
        raise ValueError("native observer identity, frame, format or Submit digest differs")
    frame_key = dict(generation=generation, frame=frame, revision=revision, present=present)
    witness = dict(pid=observer_pid, processCreated=observer_created, priorPresent=prior,
                   afterCopies=after_copies, afterRead=after_read, openingQpc=opening,
                   closingQpc=closing, qpcFrequency=frequency,
                   tags={eye: [list(tags[i:i + 4]) for i in range(start, start + 12, 4)]
                         for eye, start in (("left", 0), ("right", 12))})
    _observer(witness, frame_key, scene_pid)
    return dict(key=frame_key, pid=scene_pid, processCreated=scene_created, submitSha256=digest, observer=witness)


def handoff(record):
    return (type(record) is dict and set(record) == HANDOFF_FIELDS
            and all(valid_hex(record[field], 64) for field in ("nonce", "brokerNonceSha256", "submitSha256"))
            and valid_hex(record["adapterLuid"], 16)
            and all(process(record[name]) for name in PROCESSES)
            and len({record[name]["pid"] for name in PROCESSES}) == len(PROCESSES))


def _mapping(record, request, submit_digest, present_digest):
    if (type(record) is not dict or set(record) != {"handoff", "presentSha256"}
            or not handoff(record["handoff"]) or record["handoff"] != request
            or record["presentSha256"] != present_digest or request["submitSha256"] != submit_digest):
        raise ValueError("observer handoff does not match its original submit and present pins")


def _submit(record, scene, generation, frame, revision):
    if (type(record) is not dict or set(record) != {"key", "pid", "processCreated", "status", "left", "right"}
            or not process({k: record[k] for k in scene}) or any(record[k] != scene[k] for k in scene)
            or type(record["key"]) is not dict or any(type(v) is not int for v in record["key"].values())
            or record["key"] != dict(generation=generation, frame=frame, revision=revision)
            or record["status"] != "Submitted" or any(type(record[k]) is not int or record[k] != 0 for k in ("left", "right"))):
        raise ValueError("sentinel submit differs from the original Scene or ordered frame")


def replay(root, pins, *, live=False, require_il2cpp=False, require_urp=False, require_hdrp=False):
    """Check the sealed native and supervisor originals before enabling live qualification."""
    root = Path(root)
    if type(pins) is not dict or type(live) is not bool:
        raise ValueError("expected external receipt pins")
    if require_il2cpp and (not live or "package.json" not in pins):
        raise ValueError("IL2CPP qualification requires a pinned live AOT package")
    if require_urp and (not live or "urp-pipeline.json" not in pins):
        raise ValueError("URP qualification requires original live camera evidence")
    if require_hdrp and (not live or "hdrp-pipeline.json" not in pins):
        raise ValueError("HDRP qualification requires original live camera evidence")
    if "urp-pipeline.json" in pins and "hdrp-pipeline.json" in pins:
        raise ValueError("Ambiguous live render pipeline evidence")
    pipeline = None

    def artifact(name, maximum=8192):
        digest = pins.get(name)
        if not valid_hex(digest, 64):
            raise ValueError(f"missing external receipt pin: {name}")
        data = file_bytes(root / name, maximum)
        if hashlib.sha256(data).hexdigest() != digest:
            raise ValueError(f"receipt digest differs: {name}")
        return data

    def record(name):
        return json.loads(artifact(name), object_pairs_hook=_fields)

    scored = record("association-handoff.json")
    later = record("sentinel-association-handoff.json")
    if not handoff(scored) or not handoff(later):
        raise ValueError("invalid supervisor handoff")
    if scored["nonce"] == later["nonce"]:
        raise ValueError("replayed observer handoff nonce")
    if any(scored[k] != later[k] for k in HANDOFF_FIELDS - {"nonce", "submitSha256"}):
        raise ValueError("sentinel changed the broker, process, or adapter binding")
    present = record("present.json")
    _mapping(record("binding.json"), scored, pins.get("submit.json"), pins["present.json"])
    geometry = verify(root, pins.get("capture.json"), pins.get("reference.json"), scored["submitSha256"],
                      pins["present.json"], require_hud=True, eye_root=root / "mirrors")
    if ({k: geometry[k] for k in scored["scene"]} != scored["scene"]
            or {k: present["observer"][k] for k in scored["observer"]} != scored["observer"]):
        raise ValueError("scored Scene/observer identity differs from supervisor")

    key = geometry["key"]
    copy = record("queue-copy.json")
    copy_numbers = {"leftTextureToken", "rightTextureToken", "leftFence", "rightFence"}
    copy_binding = {k: key[k] for k in ("generation", "frame", "revision")} | scored["scene"]
    if (type(copy) is not dict or set(copy) != {*copy_binding, *copy_numbers, "adapterLuid", "submitSha256"}
            or any(type(copy[k]) is not int or copy[k] != v for k, v in copy_binding.items())
            or copy["adapterLuid"] != scored["adapterLuid"] or copy["submitSha256"] != scored["submitSha256"]
            or any(type(copy[k]) is not int or not 0 < copy[k] < 2**64 - 1 for k in copy_numbers)
            or copy["leftTextureToken"] == copy["rightTextureToken"] or copy["leftFence"] >= copy["rightFence"]):
        raise ValueError("original scored queue copy evidence is missing or disagrees")
    sentinel = record("sentinel-present.json")
    if (type(sentinel) is not dict or set(sentinel) != {"key", "pid", "processCreated", "submitSha256", "observer"}
            or not _key(sentinel["key"]) or not process({k: sentinel[k] for k in scored["scene"]})
            or any(sentinel[k] != scored["scene"][k] for k in scored["scene"])
            or sentinel["key"]["generation"] != key["generation"]
            or sentinel["key"]["revision"] != key["revision"]
            or sentinel["key"]["frame"] < key["frame"] + 4
            or sentinel["key"]["present"] <= key["present"]):
        raise ValueError("sentinel did not advance at least four submitted frames")
    # Each original successful pair must be present through the observed
    # sentinel. _key bounds the submitted frame number to 250.
    advance = sentinel["key"]["frame"] - key["frame"]
    for step in range(1, advance + 1):
        name = f"sentinel-{step}.json"
        _submit(record(name), scored["scene"], key["generation"], key["frame"] + step, key["revision"])
    sentinel_digest = pins[f"sentinel-{advance}.json"]
    if sentinel["submitSha256"] != sentinel_digest:
        raise ValueError("sentinel observation does not match its submitted frame")
    _mapping(record("sentinel-binding.json"), later, sentinel_digest, pins["sentinel-present.json"])
    observer = sentinel["observer"]
    _observer(observer, sentinel["key"], scored["scene"]["pid"])
    if ({k: observer[k] for k in scored["observer"]} != scored["observer"]
            or observer["openingQpc"] <= present["observer"]["closingQpc"]
            or observer["qpcFrequency"] != present["observer"]["qpcFrequency"]):
        raise ValueError("sentinel observer identity or clock changed")
    terminal = record("association-terminal.json")
    if (type(terminal) is not dict or set(terminal) != {
        "broker", "compositor", "sceneShutdown", "observerShutdown", "compositorExit", "sentinelPresentSha256"
    } or any(not process(terminal[k]) or terminal[k] != scored[k] for k in ("broker", "compositor"))
            or terminal["sceneShutdown"] is not True or terminal["observerShutdown"] is not True
            or type(terminal["compositorExit"]) is not int or terminal["compositorExit"] != 0
            or terminal["sentinelPresentSha256"] != pins["sentinel-present.json"]):
        raise ValueError("sentinel lacks original clean runtime disposition")
    if live:
        for prefix, request, typed in (("", scored, present), ("sentinel-", later, sentinel)):
            frame = tuple(typed["key"][name] for name in ("generation", "frame", "revision"))
            native = artifact(prefix + "native-observer.bin")
            if observation(native, request, frame, request["submitSha256"]) != typed:
                raise ValueError("typed observation differs from the original native reply")
            if not prefix:
                capture = record("capture.json")
                if any(capture[k] != v for k, v in observer_eye_layout(native).items()):
                    raise ValueError("scored pixels do not match the original observer eye layout")
        proof = record("association-live.json")
        resources = {"playerJob": "player-job.json", "runtimeJob": "runtime-job.json",
                     "runtimeAfter": "runtime-after.json", "observerModules": "observer-module-observations.json"}
        proof_fields = {"brokerNonceSha256", "observer", "broker", "observerExeSha256", *resources}
        if "hdrp-pipeline.json" in pins:
            proof_fields.update(("sceneProfile", "pipelineReceipt"))
        if (type(proof) is not dict or set(proof) != proof_fields
                or proof["brokerNonceSha256"] != scored["brokerNonceSha256"]
                or not valid_hex(proof["observerExeSha256"], 64)
                or any(not process(proof[k]) or proof[k] != scored[k] for k in ("broker", "observer"))
                or any(proof[k] != pins.get(name) for k, name in resources.items())):
            raise ValueError("live custody does not bind the original authenticated clients")
        player_job, runtime_job = (record(resources[k]) for k in ("playerJob", "runtimeJob"))
        for job in (player_job, runtime_job):
            final = job["job_final"]
            if (type(job["exit_code"]) is not int or job["exit_code"] != 0 or job["clean_pass"] is not True
                    or job["drained_cleanly"] is not True or job["root_in_private_job"] is not True
                    or any(job[k] is not False for k in ("timed_out", "terminated_on_timeout", "terminated_stragglers"))
                    or type(final["active"]) is not int or final["active"] != 0
                    or type(final["terminated"]) is not int or final["terminated"] != 0 or final["pids"] != []):
                raise ValueError("live Job did not naturally drain")
        if (player_job["root_pid"] != scored["scene"]["pid"]
                or player_job["root_created_filetime"] != scored["scene"]["processCreated"]
                or type(player_job["job_final"]["total"]) is not int or player_job["job_final"]["total"] < 2):
            raise ValueError("live Scene/observer Job identity differs")
        samples = record(resources["runtimeAfter"])["samples"]
        if len(samples) != 2 or any(sample["owned"] != [] or sample["runtimeOrServices"] != [] for sample in samples):
            raise ValueError("live terminal runtime scope is not empty")
        modules = record(resources["observerModules"])
        player_modules = record("player-module-observations.json")
        if set(modules) != {"openvr_api.dll", "vrclient_x64.dll"} or any(
            not valid_hex(modules[name].get("sha256"), 64) or modules[name] != player_modules.get(name) for name in modules
        ):
            raise ValueError("Background and Scene loaded different runtime images")
        if "hdrp-pipeline.json" in pins:
            has_aot_package = "package.json" in pins
            expected_profile = "il2cpp-d3d12-hdrp" if has_aot_package else "mono-d3d12-hdrp"
            if (proof["sceneProfile"] != expected_profile or proof["pipelineReceipt"] != pins["hdrp-pipeline.json"]
                    or ("gameassembly.dll" in player_modules) != has_aot_package):
                raise ValueError("HDRP custody does not bind the Scene profile, backend and camera receipt")
        if "package.json" in pins:
            package = json.loads(artifact("package.json", 8 << 20), object_pairs_hook=_fields)
            manifest = package.get("player", {})
            assembly = player_modules.get("gameassembly.dll")
            player_image = PureWindowsPath(player_job["root_image"])
            if (package.get("sourceDirty") is not False or not isinstance(manifest, dict)
                    or not all(valid_hex(manifest.get(name), 64) for name in IL2CPP_PAYLOAD)
                    or not player_image.is_absolute() or player_image.name != "D3D12OpenVRFixture.exe"
                    or not isinstance(assembly, dict) or set(assembly) != {"path", "sha256"}
                    or not isinstance(assembly["path"], str)
                    or PureWindowsPath(assembly["path"]) != player_image.with_name(IL2CPP_PAYLOAD[0])
                    or assembly["sha256"] != manifest[IL2CPP_PAYLOAD[0]]):
                raise ValueError("live IL2CPP module does not match the original AOT package")
        for receipt, label, asset in (("urp-pipeline.json", "URP", "OpenVRUniversalPipeline"),
                                      ("hdrp-pipeline.json", "HDRP", "OpenVRHighDefinitionPipeline")):
            if receipt not in pins:
                continue
            camera = record(receipt)
            if (type(camera) is not dict or set(camera) != {
                "pipeline", "asset", "pid", "processCreated", "scoredCameraFrame", "sentinelCameraFrame",
                "scoredSubmitSha256", "sentinelSubmitSha256",
            } or camera["pipeline"] != label or camera["asset"] != asset
                    or not process({k: camera[k] for k in scored["scene"]})
                    or any(camera[k] != v for k, v in scored["scene"].items())
                    or any(type(camera[k]) is not int for k in ("scoredCameraFrame", "sentinelCameraFrame"))
                    or not 0 < camera["scoredCameraFrame"] < camera["sentinelCameraFrame"]
                    or camera["scoredSubmitSha256"] != scored["submitSha256"]
                    or camera["sentinelSubmitSha256"] != later["submitSha256"]):
                raise ValueError(f"{label} camera evidence does not bind the exact Scene and both submissions")
            pipeline = label
    verdict = dict(associationReplayPassed=True, sentinelReplayPassed=True, queueCopyReplayPassed=True, scoredPresent=key["present"],
                sentinelPresent=sentinel["key"]["present"], independentAssociation=live, consumerRetired=False,
                appQueueCopyRetired=live, compositorRingOverwrittenAndMirrored=live, matrixQualified=live,
                compositorResourceReleaseFence="notSupportedByStockOpenVR")
    if live and "package.json" in pins:
        verdict["scriptingBackend"] = "IL2CPP"
    if pipeline is not None:
        verdict["pipeline"] = pipeline
    return verdict


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path)
    parser.add_argument("pins", type=Path, help="Independently supplied receipt digests")
    parser.add_argument("--live-replay", action="store_true", help="Require original native replies and live Job custody")
    parser.add_argument("--require-il2cpp", action="store_true", help="Also require original IL2CPP package and loaded module")
    srp = parser.add_mutually_exclusive_group()
    srp.add_argument("--require-urp", action="store_true", help="Also require original URP asset and camera evidence")
    srp.add_argument("--require-hdrp", action="store_true", help="Also require original HDRP asset and camera evidence")
    args = parser.parse_args()
    try:
        pins = json.loads(file_bytes(args.pins, 32768), object_pairs_hook=_fields)
        print(json.dumps(replay(args.root, pins, live=args.live_replay, require_il2cpp=args.require_il2cpp,
                                require_urp=args.require_urp, require_hdrp=args.require_hdrp)))
    except (OSError, ValueError) as error:
        parser.error(str(error))
