"""Check the recorded simulator launch sequence and deployed ZIP payload (requires PyYAML)."""
import argparse
import hashlib
import json
import math
import re
import struct
from pathlib import Path, PureWindowsPath
from zipfile import ZipFile

import yaml


def require(condition, detail):
    if not condition:
        raise ValueError(detail)


def payload_hashes(archive):
    with ZipFile(archive) as bundle:
        files = [item for item in bundle.infolist()
                 if item.filename.startswith("payload/") and not item.is_dir()]
        result = {item.filename[8:]: hashlib.sha256(bundle.read(item)).hexdigest() for item in files}
        require(result and len(result) == len(files), "Missing or duplicate ZIP payload files")
        return result


def tracking_snapshot(record):
    keys = ("Tracking_UnitsPerMeter", "Tracking_RetainGamePitchAndRoll")
    if "profile_game_id" not in record:
        require(not any(k in record or "requested_" + k in record for k in keys),
                "Tracking values without a selected profile")
        return None
    snapshot = {"game_id": record["profile_game_id"]}
    revision_keys = ("profile_global_revision", "profile_personal_revision")
    layered = any(k in record for k in revision_keys)
    if layered:
        for field in revision_keys:
            revision = record.get(field)
            require(isinstance(revision, str) and re.fullmatch(r"0|[1-9][0-9]{0,18}", revision)
                    and int(revision) < 2**63, "Invalid profile revision")
            snapshot[field] = revision
    for key in keys:
        expected = record.get("requested_" + key)
        actual = record.get(key)
        source = record.get(key + "_source")
        if "requested_game_preset" in record:
            target = {"firewatch-v1": "steam:383870", "firewatch-observed-v1": "steam:383870",
                      "firewatch-observed-pause-v1": "steam:383870",
                      "firewatch-observed-menu-v1": "steam:383870",
                      "outer-wilds-v1": "steam:753640", "outer-wilds-right-confirm-v1": "steam:753640"}
            preset = record["requested_game_preset"]
            override = layered and source in ("global", "shared", "personal", "session")
            require(isinstance(preset, str) and preset in target and preset == record.get("game_preset")
                    and target[preset] == record["profile_game_id"] and (source == preset or override),
                    "Wrong game preset tracking source")
        else:
            require(source in ("built_in", "global", "shared", "personal", "session"), "Missing tracking source")
        require(isinstance(actual, str) and isinstance(expected, str), "Missing tracking value")
        if key == keys[0]:
            # Unity Mono and the controller can format the same Single differently.
            try:
                a, b = (struct.unpack("f", struct.pack("f", float(v)))[0] for v in (actual, expected))
            except OverflowError as exc:
                raise ValueError("Tracking scale outside single precision") from exc
            require(math.isfinite(a) and a > 0 and a == b, "Tracking scale mismatch")
        else:
            require(actual in ("true", "false") and actual == expected, "Tracking tilt mismatch")
        snapshot[key] = expected
        snapshot[key + "_source"] = source
    return snapshot


def live_tracking_snapshot(record):
    keys = ("tracking_revision", "live_Tracking_UnitsPerMeter", "live_Tracking_RetainGamePitchAndRoll")
    if not any(key in record for key in keys):
        return None
    revision, scale, tilt = (record.get(key) for key in keys)
    require("profile_game_id" in record and isinstance(revision, str)
            and re.fullmatch(r"[1-9][0-9]*", revision)
            and int(revision) <= int(record["acknowledged_revision"]) < 2**63,
            "Invalid live tracking revision")
    require(isinstance(scale, str) and tilt in ("true", "false"), "Incomplete live tracking state")
    try:
        value = struct.unpack("f", struct.pack("f", float(scale)))[0]
    except OverflowError as exc:
        raise ValueError("Live tracking scale outside single precision") from exc
    require(math.isfinite(value) and value > 0, "Invalid live tracking scale")
    return dict(revision=int(revision), units=value, retain_tilt=tilt == "true")


def camera_snapshot(record):
    if "requested_camera_offset" not in record:
        require("requested_Tracking_CameraSlot" not in record, "Missing requested camera offset")
        return None
    slots = {"0": "0,0,0"}
    for slot in ("1", "2", "3"):
        slots[slot] = record.get("requested_Tracking_CameraPreset" + slot)
    selected = record.get("requested_Tracking_CameraSlot")
    require(selected in slots and record["requested_camera_offset"] == f"{selected}:{slots[selected]}",
            "Invalid startup slot")
    actual = record.get("camera_offset", "")
    require(isinstance(actual, str), "Invalid camera offset receipt")
    slot, _, offset = actual.partition(":")
    require(slot == "custom" or (slot in slots and slots[slot] == offset), "Camera offset disagrees with slot")
    for value in (*slots.values(), offset):
        require(isinstance(value, str) and re.fullmatch(r"-?[0-9]+(?:,-?[0-9]+){2}", value)
                and all(abs(int(v)) <= 10000 for v in value.split(",")), "Invalid camera offset")
    return dict(start=selected, slots=slots)


def verify_restored_payload(folder, launch, payload):
    deployment = yaml.safe_load((folder/"deployment-receipt.yaml").read_bytes())
    require(deployment["deployment_id"] and deployment["state"] == "restored" and PureWindowsPath(deployment["game_root"])
            == PureWindowsPath(launch["executable"]).parent, f"{folder.name}: deployment mismatch")
    observed = {}
    for item in deployment["files"]:
        path = PureWindowsPath(item["relative_path"]).as_posix()
        observed[path] = item["deployed_sha256"]
        require((item["owned"] is True and item["restore_state"] == "restored")
                or (item["owned"] is False and item["restore_state"] == "reused"
                    and item["deployed_sha256"] == item["original_sha256"]),
                f"{folder.name}: unresolved deployment entry {path}")
    require(len(observed) == len(deployment["files"]) and observed == payload,
            f"{folder.name}: payload differs from archive")
    return deployment


def verify_session(folder, payload):
    def read(name):
        return yaml.safe_load((folder / name).read_bytes())

    launch, off, on, resumed, stop = map(read, (
        "receipt.yaml", "disabled.txt", "enabled.txt", "resumed.txt", "stop.txt"))
    identity = ("run_id", "process_id", "process_start_utc_ticks", "executable", "executable_sha256")
    for record in (launch, off, on, resumed, stop):
        require(all(record[key] and record[key] == launch[key] for key in identity),
                f"{folder.name}: session identity changed")
        require(record["last_error"] == "" and record["owned_process"] == "true",
                f"{folder.name}: controller error or foreign process")
    game_preset = launch.get("requested_game_preset")
    if "requested_game_preset" in launch:
        require(isinstance(game_preset, str) and game_preset, "Empty game preset")
    for record in (launch, off, on, resumed, stop):
        require(record.get("requested_game_preset") == game_preset, "Changed game preset request")
        if record is not stop:
            require(record.get("game_preset") == game_preset, "Game preset acknowledgement mismatch")
    tracking = tracking_snapshot(launch)
    require(live_tracking_snapshot(launch) is None, "Unexpected live override at launch")
    live = live_tracking_snapshot(off)
    require(live == live_tracking_snapshot(on) == live_tracking_snapshot(resumed),
            "Live tracking changed during disable and resume")
    camera = camera_snapshot(launch)
    if camera:
        require(launch["camera_offset"] == launch["requested_camera_offset"], "Wrong launch viewpoint")
        require(off.get("camera_offset") == on.get("camera_offset") == resumed.get("camera_offset"),
                "Viewpoint changed during disable and resume")
    shortcuts = None
    counts = [record.get("camera_shortcut_count") for record in (launch, off, on, resumed)]
    if any(value is not None for value in counts):
        require(camera and all(isinstance(n, str) and re.fullmatch(r"[0-9]+", n) and int(n) < 2**64
                               for n in counts), "Missing or invalid camera shortcut counter")
        require(int(counts[0]) <= int(counts[1]) and counts[1] == counts[2] == counts[3],
                "Camera shortcut counter regressed or changed during recovery")
        shortcuts = int(counts[3])
    for record in (launch, off, on, resumed):
        require(camera_snapshot(record) == camera, f"{folder.name}: camera settings changed")
        require(tracking_snapshot(record) == tracking, f"{folder.name}: startup profile changed")
        require(record["state"] == "active" and record["injector_status"] == "fresh"
                and record["runtime"] == "openvr" and record["runtime_ready"] == "true"
                and record["engine_ready"] == "true" and record["process_alive"] == "true"
                and not record["injector_error"] and not record["initialization_error"],
                f"{folder.name}: runtime unavailable or failed")
        for key in ("render_preset", "render_scale"):
            require(record[key] == record["requested_" + key] == launch["requested_" + key],
                    f"{folder.name}: {key} mismatch")
        require(record.get("render_scale_source") == launch.get("render_scale_source"),
                f"{folder.name}: render scale source changed")
    pid = int(launch["process_id"])
    probes = sorted((int(file.stem.split("-")[1]), json.loads(file.read_bytes()))
                    for file in folder.glob("probe-*.json"))
    require(len(probes) >= 2 and int(launch["submitted_pairs"]) <= probes[0][0] < probes[-1][0]
            <= int(off["submitted_pairs"]), f"{folder.name}: missing advancing pair counts")
    for _, probe in probes:
        require(probe["serial"] == "unityvr-diagnostic-simulated-hmd-001"
                and probe["connected"] is True and probe["valid"] is True and probe["canRender"] is True
                and probe["lastRenderer"] == probe["focusProcess"] == pid,
                f"{folder.name}: invalid simulated headset, focus or renderer")
    require(launch["rendering_active"] == resumed["rendering_active"] == "true"
            and off["rendering_active"] == "false"
            and off["operation_result"] == on["operation_result"] == "acknowledged"
            and int(launch["acknowledged_revision"]) < int(off["acknowledged_revision"])
            < int(on["acknowledged_revision"]) == int(resumed["acknowledged_revision"])
            and int(off["submitted_pairs"]) <= int(on["submitted_pairs"])
            <= int(resumed["submitted_pairs"]) and int(resumed["submitted_pairs"]) > int(off["submitted_pairs"]),
            f"{folder.name}: disable/resume sequence incomplete")
    require(stop["state"] == "stopped" and stop["process_alive"] == "false" and stop["exit_code"] == "0"
            and stop["cleanup_complete"] == stop["deployment_restored"] == "true"
            and stop["disable_result"] == "acknowledged", f"{folder.name}: incomplete shutdown")
    deployment = verify_restored_payload(folder, launch, payload)
    return dict(session=folder.name, run=launch["run_id"], pid=pid, start=launch["process_start_utc_ticks"],
                deployment=deployment["deployment_id"], executable=PureWindowsPath(launch["executable"]).name,
                game_hash=launch["executable_sha256"], unity=launch["unity_version"],
                game_preset=game_preset, preset=launch["render_preset"], scale=launch["render_scale"], tracking=tracking, live_tracking=live,
                camera=camera, resumed_camera=resumed.get("camera_offset"), shortcuts_at_resume=shortcuts,
                probes=[n for n, _ in probes], disabled=int(off["submitted_pairs"]),
                resumed=int(resumed["submitted_pairs"]))


def verify(archive, folders):
    payload = payload_hashes(archive)
    sessions = [verify_session(folder, payload) for folder in folders]
    for field in ("run", "deployment", "start"):
        require(len({row[field] for row in sessions}) == len(sessions), f"Repeated {field}")
    groups = {}
    for row in sessions:
        key = (row["executable"], row["game_hash"], row["unity"], row["game_preset"], row["preset"], row["scale"])
        groups[key] = groups.get(key, 0) + 1
    require(len({key[0].casefold() for key in groups}) >= 2 and len({key[1] for key in groups}) >= 2
            and all(n >= 3 for n in groups.values()),
            "Need at least three distinct launches per configuration across two games")
    return dict(scope="recorded_simulator_lifecycle_and_payload_only",
                archive_sha256=hashlib.sha256(archive.read_bytes()).hexdigest(),
                payload_files=len(payload), sessions=sessions)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", type=Path)
    parser.add_argument("sessions", nargs="+", type=Path)
    args = parser.parse_args()
    print(json.dumps(verify(args.archive, args.sessions), indent=2))
