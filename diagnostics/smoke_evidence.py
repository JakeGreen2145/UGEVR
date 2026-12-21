"""Compare simulated smoke evidence without transferring verdicts across builds."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import stat
import sys

if __package__:
    from .smoke_saves import directory, inspect
    from .support_bundle import EVIDENCE, load_report
else:
    from smoke_saves import directory, inspect
    from support_bundle import EVIDENCE, load_report


def fingerprint(record):
    return hashlib.sha256(json.dumps(record, sort_keys=True, separators=(",", ":")).encode()).hexdigest()


def game_components(root, game, *, verified_paths=False):
    data = game + "_Data/"
    paths = [game + ".exe", "UnityPlayer.dll", data + "globalgamemanagers",
             data + "Managed/Assembly-CSharp.dll", data + "Managed/UnityEngine.CoreModule.dll"]
    components = {}
    for name in paths:
        path = root / name
        if verified_paths:
            directory(path.parent)
            if not stat.S_ISREG(inspect(path).st_mode):
                raise ValueError(f"Expected a regular title component: {name}")
        with path.open("rb") as source:
            components[name] = hashlib.file_digest(source, "sha256").hexdigest()
    return components


def verify_game_components(root, game, expected):
    if game not in ("Firewatch", "OuterWilds") or not isinstance(expected, str) or not re.fullmatch(r"[a-f0-9]{64}", expected):
        raise ValueError("An independently approved title component digest is required")
    components = game_components(root, game, verified_paths=True)
    if fingerprint(components) != expected:
        raise ValueError("Staged title component digest mismatch")
    return components


STANDARD_SWITCHES = ("pause_comparison", "measure_timing", "resize_for_timing", "test_tracking_loss",
                     "test_tracking_pause", "test_tracking_f8", "test_tracking_disable")


def route_hash(receipt, options):
    return fingerprint(dict(unity=receipt["unity_version"], runtime=receipt["runtime"],
                            requestedGraphics="d3d11", options=options))


def profile_hash(receipt):
    profile = {key: receipt[key] for key in (
        "profile_game_id", "profile_global_revision", "profile_personal_revision", "shared_profile",
        "requested_game_preset", "requested_render_preset", "requested_render_scale",
        "requested_Tracking_UnitsPerMeter", "requested_Tracking_RetainGamePitchAndRoll",
        "requested_Tracking_CameraPreset1", "requested_Tracking_CameraPreset2",
        "requested_Tracking_CameraPreset3", "requested_Tracking_CameraSlot")}
    for key in ("requested_pose_completion_wait_ms", "pose_completion_wait_ms", "pose_completion_wait_ms_source"):
        if key in receipt:
            profile[key] = receipt[key]
    if receipt.get("snapshot_camera") == "true":
        profile["snapshot_camera"] = "true"
    spectator = receipt.get("requested_spectator_mode", "")
    if spectator != receipt.get("spectator_mode", "") or spectator not in (
            "", "off", "left-upright", "right-upright", "left-flipped", "right-flipped"):
        raise ValueError("Spectator startup mismatch")
    if spectator:
        profile["spectator_mode"] = spectator
        profile["spectator_mode_source"] = receipt["spectator_mode_source"]
    for axis in ("X", "Y", "Z", "Yaw"):
        key = f"requested_Tracking_Base{axis}HalfLifeMs"
        if key in receipt:
            profile[key] = receipt[key]
    if "base_motion_ms" in receipt:
        profile["base_motion_ms"] = receipt["base_motion_ms"]
    return fingerprint(profile)


def evidence_identity(game, components, package, receipt, options):
    if receipt["executable_sha256"] != components[game + ".exe"]:
        raise ValueError("Launch and fixture executable hashes differ")
    # This describes the selected simulation route. It cannot certify the graphics API.
    return dict(game=game, components=fingerprint(components), package=package["manifestSha256"],
                profile=profile_hash(receipt), route=route_hash(receipt, options))


def capabilities(report):
    worker = report.get("worker") or {}
    metrics = worker.get("metrics") or {}
    results = dict(stereo="untested", inputRelease="untested", pausePanel="untested")
    if not (all(report.get(k) is True for k in ("passed", "runtimeStopped", "copyRemoved"))
            and all(worker.get(k) is True for k in ("passed", "restored", "livePayloadVerified"))
            and worker.get("scenario") == report["scenario"] and worker.get("stage") == "done"):
        return results
    if type(metrics.get("submittedPairs")) is int and metrics["submittedPairs"] > 0:
        results["stereo"] = "experimental"
    if metrics.get("inputReleased") is True:
        results["inputRelease"] = "experimental"
    rings = metrics.get("reticlePixels")
    if (report["scenario"] == "Firewatch" and type(metrics.get("maxCoverageDelta")) in (int, float)
            and 0 <= metrics["maxCoverageDelta"] <= .05 and isinstance(rings, dict)
            and all(isinstance(rings.get(key), list) and len(rings[key]) == 2
                    and all(type(n) is int and 32 <= n <= 80 for n in rings[key])
                    for key in ("walk", "unpause"))):
        results["pausePanel"] = "experimental"
    return results


def headset_identity(report):
    worker = report["worker"]
    headset = worker.get("headset")
    if headset is None and "hmdProfile" not in report and "headset" not in (worker.get("evidenceIdentity") or {}):
        return None
    if (not isinstance(headset, dict) or headset != (worker.get("evidenceIdentity") or {}).get("headset")
            or headset.get("profile") != report.get("hmdProfile") or not report.get("hmdProfile")
            or headset.get("package") != worker["package"]["manifestSha256"]
            or not re.fullmatch("[0-9a-f]{64}", headset.get("fingerprint", ""))):
        raise ValueError("Headset request or package mismatch")
    return headset


def compare(reference, candidate):
    fields = ("game", "components", "package", "profile", "route")

    def identity(report):
        worker = report.get("worker") or {}
        values = worker.get("evidenceIdentity") or {}
        if (not isinstance(values, dict) or values.get("game") != report["scenario"]
                or values.get("package") != (worker.get("package") or {}).get("manifestSha256")
                or any(not isinstance(values.get(key), str) or not re.fullmatch("[0-9a-f]{64}", values[key])
                       for key in fields[1:])):
            raise ValueError("Missing or inconsistent run identity. Older reports require revalidation.")
        return values

    old, new = identity(reference), identity(candidate)
    changed = [key for key in fields if old[key] != new[key]]
    if headset_identity(reference) != headset_identity(candidate):
        changed.append("headset")
    return dict(schema_version=1, scope="simulated_smoke", changed=changed,
                revalidationRequired=bool(changed), reference=capabilities(reference),
                candidate=capabilities(candidate), physical="untested")


if __name__ == "__main__":
    if sys.argv[1:2] == ["--verify-fixture"]:
        parser = argparse.ArgumentParser(description="Verify an approved staged title build")
        parser.add_argument("--verify-fixture", action="store_true")
        parser.add_argument("game", choices=("Firewatch", "OuterWilds"))
        parser.add_argument("root", type=Path)
        parser.add_argument("digest")
        args = parser.parse_args()
        try:
            verify_game_components(args.root, args.game, args.digest)
        except (ValueError, OSError) as error:
            parser.error(str(error))
        raise SystemExit(0)
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("reference")
    parser.add_argument("candidate")
    args = parser.parse_args()
    try:
        print(json.dumps(compare(load_report(EVIDENCE, args.reference), load_report(EVIDENCE, args.candidate))))
    except (ValueError, OSError, KeyError, TypeError, AttributeError):
        parser.error("Unusable run identity or report. Revalidation required.")
