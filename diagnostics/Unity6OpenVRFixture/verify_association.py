"""Replay pinned association and sentinel inputs without enabling qualification."""
import argparse
import hashlib
import json
from pathlib import Path
import re

from .compact_compound import file_bytes
from .verify_geometry import _fields, _key, _observer, verify


def valid_hex(value, length):
    return type(value) is str and re.fullmatch(f"[0-9a-f]{{{length}}}", value) is not None and value != "0" * length


def process(value):
    return (type(value) is dict and set(value) == {"pid", "processCreated"}
            and type(value["pid"]) is int and 0 < value["pid"] < 2**32
            and type(value["processCreated"]) is int and 0 < value["processCreated"] < 2**64)


PROCESSES = ("scene", "observer", "broker", "compositor")
HANDOFF_FIELDS = {"nonce", "brokerNonce", "adapterLuid", "submitSha256", *PROCESSES}


def handoff(record):
    return (type(record) is dict and set(record) == HANDOFF_FIELDS
            and all(valid_hex(record[field], 64) for field in ("nonce", "brokerNonce", "submitSha256"))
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


def replay(root, pins):
    """Check receipt consistency. Only a future live collector can attest custody."""
    root = Path(root)
    if type(pins) is not dict:
        raise ValueError("expected external receipt pins")

    def record(name):
        digest = pins.get(name)
        if not valid_hex(digest, 64):
            raise ValueError(f"missing external receipt pin: {name}")
        data = file_bytes(root / name, 4096)
        if hashlib.sha256(data).hexdigest() != digest:
            raise ValueError(f"receipt digest differs: {name}")
        return json.loads(data, object_pairs_hook=_fields)

    scored = record("handoff.json")
    later = record("sentinel-handoff.json")
    if not handoff(scored) or not handoff(later):
        raise ValueError("invalid supervisor handoff")
    if scored["nonce"] == later["nonce"]:
        raise ValueError("replayed observer handoff nonce")
    if any(scored[k] != later[k] for k in HANDOFF_FIELDS - {"nonce", "submitSha256"}):
        raise ValueError("sentinel changed the broker, process, or adapter binding")
    present = record("present.json")
    _mapping(record("binding.json"), scored, pins.get("submit.json"), pins["present.json"])
    geometry = verify(root, pins.get("capture.json"), pins.get("reference.json"), scored["submitSha256"],
                      pins["present.json"], require_hud=True)
    if ({k: geometry[k] for k in scored["scene"]} != scored["scene"]
            or {k: present["observer"][k] for k in scored["observer"]} != scored["observer"]):
        raise ValueError("scored Scene/observer identity differs from supervisor")

    # The first four consecutive submissions are sufficient to exceed the
    # investigated ring depth. Require each original successful Submit receipt.
    key = geometry["key"]
    for step in range(1, 5):
        name = f"sentinel-{step}.json"
        _submit(record(name), scored["scene"], key["generation"], key["frame"] + step, key["revision"])
    sentinel = record("sentinel-present.json")
    _mapping(record("sentinel-binding.json"), later, pins["sentinel-4.json"], pins["sentinel-present.json"])
    if (type(sentinel) is not dict or set(sentinel) != {"key", "pid", "processCreated", "submitSha256", "observer"}
            or not _key(sentinel["key"]) or not process({k: sentinel[k] for k in scored["scene"]})
            or any(sentinel[k] != scored["scene"][k] for k in scored["scene"])
            or sentinel["submitSha256"] != pins["sentinel-4.json"]
            or sentinel["key"]["generation"] != key["generation"]
            or sentinel["key"]["revision"] != key["revision"]
            or sentinel["key"]["frame"] != key["frame"] + 4
            or sentinel["key"]["present"] <= key["present"]):
        raise ValueError("sentinel did not advance to the fourth submitted frame")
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
    return dict(associationReplayPassed=True, sentinelReplayPassed=True, scoredPresent=key["present"],
                sentinelPresent=sentinel["key"]["present"], independentAssociation=False, consumerRetired=False,
                appQueueCopyRetired=False, compositorRingOverwrittenAndMirrored=False, matrixQualified=False,
                compositorResourceReleaseFence="notSupportedByStockOpenVR")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path)
    parser.add_argument("pins", type=Path, help="Independently supplied receipt digests")
    args = parser.parse_args()
    try:
        print(json.dumps(replay(args.root, json.loads(file_bytes(args.pins, 4096), object_pairs_hook=_fields))))
    except (OSError, ValueError) as error:
        parser.error(str(error))
