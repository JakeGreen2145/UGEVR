"""Verify retained, isolated diagnostic headset evidence without starting clients."""
import argparse
from datetime import datetime
import hashlib
import json
from pathlib import Path
import re
import subprocess

if __package__:
    from .hmd_profiles import IDS, load, require, verify
    from .support_bundle import read_local
else:
    from hmd_profiles import IDS, load, require, verify
    from support_bundle import read_local


REPO = Path(__file__).resolve().parents[1]
BUILD_NAMES = ("driver_unityvrtest.dll", "VRProbe.exe", "VRProbe.dll")
DRIVER_ROOT = "diagnostics/test-hmd-driver"
PROBE_ROOT = "diagnostics/VRProbe/bin/Release/net10.0"
STAGED_BUILD = (f"{DRIVER_ROOT}/driver/bin/win64/{BUILD_NAMES[0]}",
                f"{PROBE_ROOT}/{BUILD_NAMES[1]}", f"{PROBE_ROOT}/{BUILD_NAMES[2]}")
CHAPERONE = f"{DRIVER_ROOT}/chaperone_info.vrchap"
PROFILE_DEFINITION = (f"{DRIVER_ROOT}/profiles.json", f"{DRIVER_ROOT}/driver/resources/input/legacy.json",
                      f"{DRIVER_ROOT}/driver/resources/input/unityvrtest_profile.json")
STAGED_PATHS = (*STAGED_BUILD, f"{PROBE_ROOT}/VRProbe.deps.json", f"{PROBE_ROOT}/VRProbe.runtimeconfig.json",
                f"{PROBE_ROOT}/openvr_api.dll", f"{DRIVER_ROOT}/pose.txt", PROFILE_DEFINITION[0], CHAPERONE,
                f"{DRIVER_ROOT}/driver/driver.vrdrivermanifest",
                f"{DRIVER_ROOT}/driver/resources/settings/default.vrsettings", *PROFILE_DEFINITION[1:])
HAND_LAYOUT = [dict(model=f"DIAGNOSTIC SIMULATED {side}", axes=[2, 3, 0]) for side in ("LEFT", "RIGHT")]
DIGEST = r"[0-9a-f]{64}"
RUN = r"openvr-[0-9a-f]{32}"
LOG_PREFIX = rb"([A-Za-z]{3} [A-Za-z]{3} [ 0-9]\d \d{4} \d{2}:\d{2}:\d{2}\.\d{3}) \[Info\] - "


def digest(raw):
    return hashlib.sha256(raw).hexdigest()


def reviewed_build(files):
    require(len(files) == len(BUILD_NAMES), "Expected the driver, probe executable and probe assembly")
    hashes = {}
    for file, name in zip(files, BUILD_NAMES):
        path = Path(file).absolute()
        require(path.name.lower() == name.lower(), f"Expected {name}")
        raw = read_local(Path(path.anchor), path, 64 * 1024 * 1024)
        require(raw, f"Empty {name}")
        hashes[name] = digest(raw)
    return hashes


def unique_fields(pairs):
    result = {}
    for key, value in pairs:
        require(key not in result, f"Repeated JSON field {key}")
        result[key] = value
    return result


def no_constant(value):
    raise ValueError(f"Invalid JSON number {value}")


def decode(raw):
    result = json.loads(raw.decode("utf-8-sig"), object_pairs_hook=unique_fields, parse_constant=no_constant)
    require(isinstance(result, dict), "Expected a JSON object")
    return result


def staged_inputs(manifest, expected, build):
    path = Path(manifest).absolute()
    raw = read_local(Path(path.anchor), path)
    require(digest(raw) == expected, "Retained staging manifest digest differs")
    pins = decode(raw)
    require(tuple(pins) == STAGED_PATHS and all(isinstance(pin, str) and re.fullmatch(DIGEST, pin) for pin in pins.values())
            and json.dumps(pins, separators=(",", ":")).encode("ascii") == raw, "Invalid canonical staging manifest")
    require(all(pins[path] == build[name] for path, name in zip(STAGED_BUILD, BUILD_NAMES)),
            "Retained driver/probe build differs from staging manifest")
    require(all(pins[path] == digest(read_local(REPO, REPO / path)) for path in PROFILE_DEFINITION),
            "Replay profile definition differs from staging manifest")
    return pins


def replay_inventory(folder, profile, expected, connection_local):
    script = REPO / "scripts/SmokeDriverInventory.ps1"
    result = subprocess.run(
        ["powershell.exe", "-NoProfile", "-File", script, "-Phase", "Replay",
         "-RunDirectory", folder, "-Headset", profile, "-ExpectedHash", expected,
         "-ProfileConnectionLocal", connection_local],
        capture_output=True, timeout=30,
    )
    require(result.returncode == 0, "Private server inventory replay failed: "
            + result.stderr.decode(errors="replace").strip())
    return decode(result.stdout)


def utc_ticks(text):
    match = re.fullmatch(r"(\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d)(?:\.(\d{1,7}))?(?:Z|\+00:00)", text)
    require(match, "Expected a UTC probe timestamp with up to seven fractional digits")
    value = datetime.fromisoformat(match[1])
    seconds = (value.toordinal() - 1) * 86400 + value.hour * 3600 + value.minute * 60 + value.second
    return seconds * 10_000_000 + int((match[2] or "").ljust(7, "0"))


def process_identity(identity, name, pid):
    record = identity[name]
    ticks = record["started"]
    require(type(pid) is int and 0 < pid <= 2147483647 and type(record["pid"]) is int
            and record["pid"] == pid and isinstance(ticks, str) and re.fullmatch(r"[1-9][0-9]{0,18}", ticks),
            f"Invalid admitted {name} identity")
    return dict(pid=pid, startedUtcTicks=ticks)


def count_records(data, pattern):
    record = re.compile(LOG_PREFIX + pattern, re.IGNORECASE)
    return sum(record.fullmatch(line) is not None for line in data.splitlines())


def check_connection(log, before, after, executable, pid):
    require(type(before) is int and type(after) is int and 0 < before < after < len(log)
            and log[before - 1:before] == log[after - 1:after] == b"\n", "Invalid probe log boundaries")
    # SteamVR records a full client image, OpenVR role, arguments and PID.
    # The profile probe is launched with no arguments. Stop may launch another
    # VRProbe later, outside this admitted readback window.
    pattern = (rb"New Connect message from " + re.escape(str(executable).encode("utf-8"))
               + rb" \(VRApplication_Background\) \(Args: \) " + str(pid).encode("ascii") + rb" *")
    matches = re.compile(LOG_PREFIX + pattern, re.IGNORECASE)
    in_window = [match[1].decode("ascii") for line in log[before:after].splitlines()
                 if (match := matches.fullmatch(line))]
    require(count_records(log, pattern) == len(in_window) == 1,
            "Expected exactly one accepted probe connection inside the same-run admission window")
    weekday, month, day, year, clock = in_window[0].split()
    return f"{weekday} {month} {day.zfill(2)} {year} {clock}"


def replay_run(root, run, build, rows, fingerprint, *, one_shot=False):
    folder = root / run

    def read(name, limit=256 * 1024):
        return read_local(root, folder / name, limit)

    receipt = decode(read("receipt.json"))
    proof_hash = receipt.get("inventorySha256")
    require(isinstance(proof_hash, str) and re.fullmatch(DIGEST, proof_hash),
            "Historical or partial receipt has no replayable isolated inventory")
    proof_raw = read("steamvr-inventory.json")
    require(digest(proof_raw) == proof_hash, "Retained inventory proof changed")
    proof = decode(proof_raw)
    require(re.fullmatch(DIGEST, proof.get("probeClient", "")),
            "Historical or partial receipt has no bound successful probe process")
    require(receipt.get("stopped") is True and type(receipt.get("elapsedMs")) is int
            and receipt["elapsedMs"] > 0, "Missing completed profile receipt")
    observed = receipt["observed"]
    profile = observed["profile"]
    require(profile in rows, "Unknown diagnostic headset profile")

    parts = "/".join(build.values())
    require(isinstance(receipt.get("build"), str) and receipt["build"].lower() == parts, "Different driver/probe build")
    raw = {}
    for key, name in (("admission", "driver-admission.json"), ("check", "driver-check.json"),
                      ("shutdown", "shutdown.json"), ("receipt", "probe.json"), ("probeClient", "probe-client.json")):
        raw[key] = read(name)
        require(digest(raw[key]) == proof.get(key), f"Changed retained {name}")
    before, after = decode(raw["admission"]), decode(raw["check"])
    require(before["identity"]["driverHash"] == build[BUILD_NAMES[0]], "Different admitted driver build")
    client = decode(raw["probeClient"])
    require(isinstance(client.get("build"), str) and client["build"].lower() == parts, "Different accepted probe build")
    require(client.get("snapshotSha256") == proof["receipt"], "Snapshot differs from accepted probe output")
    input_hash = client.get("inputSha256")
    chaperone_hash = client.get("chaperoneSha256")
    if input_hash is not None:
        require(re.fullmatch(DIGEST, input_hash)
                and digest(read("config/steamvr.vrsettings")) == proof["persistedSettings"]
                and digest(read("config/chaperone_info.vrchap")) == proof["chaperone"] == chaperone_hash,
                "Changed or incomplete pinned private profile configuration")
    pid = client["pid"]
    require(type(pid) is int and 0 < pid <= 2147483647, "Invalid accepted probe PID")
    snapshot = decode(raw["receipt"])
    if one_shot:
        require(all(type(snapshot.get(field)) is int and snapshot[field] == 0
                    for field in ("focusProcess", "lastRenderer")), "One-shot probe was not idle")
    started, sampled, exited = (utc_ticks(text) for text in
                                (client["startedUtc"], snapshot["timestamp"], client["exitedUtc"]))
    require(started <= sampled <= exited and exited > started,
            "Raw sample falls outside the accepted probe lifetime")
    require(verify(rows[profile], fingerprint, snapshot) == observed, "Recomputed optical/input observation differs")
    require(snapshot.get("controllerLayout") == HAND_LAYOUT, "Unexpected diagnostic controller layout")

    isolation = proof["driverIsolation"]
    require(isolation == receipt["driverIsolation"] and
            isolation["run_id"] == isolation["session"] == run and isolation["profile"] == profile and
            type(isolation["server_pid"]) is int and isolation["server_pid"] > 0, "Unrelated isolated server proof")
    if one_shot:
        require(Path(isolation["driver"]) == root.parent / STAGED_BUILD[0],
                "One-shot inventory driver differs from the stationary checkout")
    log_path = folder / "logs/vrserver.txt"
    require(Path(isolation["server_log"]) == log_path, "Unrelated server log")
    log = read("logs/vrserver.txt", 64 * 1024 * 1024)
    require(digest(log) == isolation["server_log_sha256"], "Audited final server log changed")
    executable = root.parent / "diagnostics/VRProbe/bin/Release/net10.0/VRProbe.exe"
    connection_local = check_connection(log, before["bytes"], after["bytes"], executable, pid)
    if one_shot:
        require(count_records(log, rb"New Connect message from .*[/\\]VRProbe\.exe \(.*") == 1,
                "Expected one background VRProbe in the entire one-shot log")
    audit = replay_inventory(folder, profile, proof_hash, connection_local)
    require(audit["driverIsolation"] == isolation, "Unrelated isolated server proof")
    connected = utc_ticks(audit["connectionUtc"])
    # SteamVR writes milliseconds. Refuse if the first tick of that millisecond
    # predates the probe, since the record could identify a previous process.
    require(started <= connected <= sampled,
            "Probe connection falls outside the process-to-sample interval")
    monitor = before["identity"]["monitor_pid"]
    server_identity = process_identity(before["identity"], "vrserver", isolation["server_pid"])
    monitor_identity = process_identity(before["identity"], "vrmonitor", monitor)
    quit_marker = f"Process {monitor}: vrmonitor has initiated a quit all".encode("ascii") + rb"\b.*"
    require(count_records(log, quit_marker) == count_records(log[after["bytes"]:], quit_marker) == 1,
            "Missing same-monitor shutdown")
    return dict(run=run, observed=observed, controllerLayout=snapshot["controllerLayout"],
                inputSha256=input_hash, chaperoneSha256=chaperone_hash,
                probePid=pid, probeStartedUtc=client["startedUtc"], connectionUtc=audit["connectionUtc"],
                server=server_identity, monitor=monitor_identity,
                probeSha256=proof["receipt"], inventorySha256=proof_hash,
                serverLogSha256=isolation["server_log_sha256"], elapsedMs=receipt["elapsedMs"])


def replay_matrix(root, runs, files, expected_inputs=None, input_manifest=None):
    root = Path(root).absolute()
    require(root.name == "evidence", "Expected the original evidence directory")
    require(len(runs) == len(IDS) and len(set(runs)) == len(IDS) and all(re.fullmatch(RUN, run) for run in runs),
            "Expected five distinct named private profile runs")
    build = reviewed_build(files)
    require((input_manifest is None) == (expected_inputs is None),
            "Supply the retained staging manifest and its independently verified SHA-256 together")
    expected = None
    if input_manifest is not None:
        require(re.fullmatch(DIGEST, expected_inputs), "Invalid expected profile input hash")
        expected = staged_inputs(input_manifest, expected_inputs, build)
    profiles, fingerprint = load()
    rows = {row["id"]: row for row in profiles}
    results = {}
    for run in runs:
        try:
            record = replay_run(root, run, build, rows, fingerprint)
            require(record["inputSha256"] == expected_inputs, "Missing or different staged profile input hash")
            if expected is not None:
                require(record["chaperoneSha256"] == expected[CHAPERONE], "Private chaperone differs from staging manifest")
            require(all((r["inputSha256"], r["chaperoneSha256"]) ==
                        (record["inputSha256"], record["chaperoneSha256"]) for r in results.values()),
                    "Mixed staged profile inputs")
            profile = record["observed"]["profile"]
            require(profile not in results, f"Duplicate headset profile {profile}")
            for key in ("probeSha256", "inventorySha256", "serverLogSha256", "server", "monitor"):
                require(all(previous[key] != record[key] for previous in results.values()), f"Reused {key}")
            require(all((r["probePid"], utc_ticks(r["probeStartedUtc"])) !=
                        (record["probePid"], utc_ticks(record["probeStartedUtc"])) for r in results.values()),
                    "Reused accepted probe process")
            results[profile] = record
        except (KeyError, OSError, TypeError, ValueError, AttributeError, RecursionError, subprocess.SubprocessError) as exc:
            raise ValueError(f"{run}: {exc}") from exc
    require(reviewed_build(files) == build, "Build files changed during matrix replay")
    if expected is not None:
        require(staged_inputs(input_manifest, expected_inputs, build) == expected, "Staging manifest changed during replay")
    return dict(passed=True, simulated=True, buildSha256=build, fingerprint=fingerprint, inputManifestSha256=expected_inputs,
                profiles={profile: results[profile] for profile in IDS})


def replay_single(root, run, profile, files, expected_inputs, input_manifest):
    root = Path(root).absolute()
    require(root.name == "evidence" and re.fullmatch(RUN, run), "Expected one named run under the original evidence directory")
    require(profile in IDS, "Unknown diagnostic headset profile")
    require(input_manifest is not None and isinstance(expected_inputs, str) and re.fullmatch(DIGEST, expected_inputs),
            "Single-profile replay requires the retained staging manifest and its independently verified SHA-256")
    checkout = root.parent
    require(tuple(Path(file).absolute() for file in files) == tuple(checkout / path for path in STAGED_BUILD),
            "Single-profile replay binaries must be at their pinned paths in the original checkout")
    build = reviewed_build(files)

    def check_stationary_inputs():
        pins = staged_inputs(input_manifest, expected_inputs, build)
        pose = (checkout / DRIVER_ROOT / "pose.txt").as_posix().encode("ascii") + b"\0"
        for path, pin in pins.items():
            raw = read_local(checkout, checkout / path, 64 * 1024 * 1024)
            require(digest(raw) == pin, f"Changed stationary input: {path}")
            if path == STAGED_BUILD[0]:
                require(pose in raw, "Driver does not embed the stationary checkout pose path")
        return pins

    try:
        pins = check_stationary_inputs()
        profiles, fingerprint = load()
        rows = {row["id"]: row for row in profiles}
        record = replay_run(root, run, build, rows, fingerprint, one_shot=True)
        require(record["observed"]["profile"] == profile, "Run does not match the requested headset profile")
        require(record["inputSha256"] == expected_inputs, "Missing or different staged profile input hash")
        require(record["chaperoneSha256"] == pins[CHAPERONE], "Private chaperone differs from staging manifest")
        require(check_stationary_inputs() == pins, "Stationary inputs changed during replay")
    except (KeyError, OSError, TypeError, ValueError, AttributeError, RecursionError, subprocess.SubprocessError) as exc:
        raise ValueError(f"{run}: {exc}") from exc
    return dict(passed=True, simulated=True, scope="single-profile", buildSha256=build, fingerprint=fingerprint,
                inputManifestSha256=expected_inputs, profile=record)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--evidence-root", type=Path, default=REPO / "evidence")
    parser.add_argument("--driver", required=True)
    parser.add_argument("--probe-exe", required=True)
    parser.add_argument("--probe-dll", required=True)
    parser.add_argument("--expected-input-sha256")
    parser.add_argument("--input-manifest", type=Path)
    parser.add_argument("--single-profile", choices=IDS, help="Replay one staged one-shot run for this profile")
    parser.add_argument("run", nargs="+")
    args = parser.parse_args()
    files = (args.driver, args.probe_exe, args.probe_dll)
    if len(args.run) != (1 if args.single_profile else len(IDS)):
        parser.error("Expected one run with --single-profile, or five runs for matrix replay")
    try:
        result = (replay_single(args.evidence_root, args.run[0], args.single_profile, files,
                                args.expected_input_sha256, args.input_manifest) if args.single_profile else
                  replay_matrix(args.evidence_root, args.run, files, args.expected_input_sha256, args.input_manifest))
        print(json.dumps(result))
    except (ValueError, OSError) as exc:
        mode = "single-profile replay" if args.single_profile else "matrix"
        parser.exit(1, f"Headset {mode} refused: {exc}\n")


if __name__ == "__main__":
    main()
