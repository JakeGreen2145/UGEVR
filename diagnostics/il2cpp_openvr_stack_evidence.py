"""Strict replay for the authored Unity 2019 IL2CPP D3D11 OpenVR fixture."""
import argparse
from datetime import datetime
import os
import hashlib
import json
from pathlib import Path, PureWindowsPath
import re
import statistics
import struct
import subprocess

from diagnostics.stack_inventory_proof import unique_mapping
from diagnostics.support_bundle import local_stat, read_local

EXE = "Il2CppOpenVr.exe"
DATA = "Il2CppOpenVr_Data"
APP_KEY = "system.generated.il2cppopenvr.exe"
SERIAL = "unityvr-diagnostic-simulated-hmd-001"
BUILD_METHOD = {"Built-in": "BuildOpenVrIl2Cpp.Build", "URP": "BuildOpenVrUniversal.Build",
                "HDRP": "BuildOpenVrHighDefinition.Build"}
ROUTE = dict(backend="IL2CPP", pipeline="Built-in", graphics="D3D11", runtime="OpenVR", unity="2019.4.31f1")
PLAYER_FILES = (EXE, "UnityPlayer.dll", "GameAssembly.dll",
                f"{DATA}/il2cpp_data/Metadata/global-metadata.dat",
                f"{DATA}/Plugins/x86_64/UnityVRRenderBridge.dll",
                f"{DATA}/Plugins/x86_64/openvr_api.dll")
PREFIX = "UGEVR_IL2CPP_OPENVR "
CHECKER = Path(__file__).resolve().parents[1] / "scripts/Assert-SteamVRDriverInventory.ps1"


def require(ok, reason):
    if not ok:
        raise ValueError(reason)


def sha(value):
    return hashlib.sha256(value).hexdigest()


def is_sha(value):
    return type(value) is str and re.fullmatch(r"[a-f0-9]{64}", value) is not None


def json_object(raw):
    result = json.loads(raw, object_pairs_hook=unique_mapping)
    require(type(result) is dict, "Expected JSON object")
    return result


def save(path, value):
    with path.open("x", encoding="utf-8", newline="\n") as out:
        json.dump(value, out, indent=2)
        out.write("\n")


def records(log, nonce, *, player_pid=None, pipeline="Built-in"):
    require(pipeline in BUILD_METHOD, "Unknown IL2CPP OpenVR pipeline")
    require(type(nonce) is str and re.fullmatch(r"[a-f0-9]{32}", nonce), "Invalid run nonce")
    rows = [line.removeprefix(PREFIX) for line in log.splitlines() if line.startswith(PREFIX)]
    host = (f"host unity=2019.4.31f1 backend=IL2CPP pipeline={pipeline} api=D3D11 "
            f"runtime=OpenVR nonce={nonce}")
    extra_eye_rows = 48 if pipeline != "Built-in" else 0
    require(36 <= len(rows) <= 154 + extra_eye_rows and rows[0] == host and rows[-1] == "closed restored=yes",
            "Missing bounded stream, warmup or terminal records")
    cursor = iter(rows[1:-1])

    def read(pattern, reason):
        match = re.fullmatch(pattern, next(cursor, ""))
        require(match is not None, reason)
        return match.groups()

    def presentation(key, phase, baseline, last_present):
        fields = read(
            rf"presentation {key} phase={phase} elapsedMs=(\d+) timing=([01]) "
            r"pid=(\d+) focus=(\d+) renderer=(\d+) canRender=([01]) index=(\d+) presents=(\d+) "
            r"grid=(\S+) fade=(\S+) gate=(focus|fade|timing|index|count|ready)",
            "Missing raw presentation sample")
        elapsed, timing, pid, focused, rendered, can_render, index, presents = map(int, fields[:8])
        grid, fade = map(float, fields[8:10])
        require(pid in (0, player_pid) and all(value < 2**32 for value in (focused, rendered, index, presents)) and
                (timing or index == presents == 0), "Contradictory original presentation fields")
        if not (pid and focused == rendered == pid and can_render):
            expected = "focus"
        elif not (0 <= grid <= .01 and 0 <= fade <= .01):
            expected = "fade"
        elif not timing or index == 0:
            expected = "timing"
        elif index <= max(baseline, last_present):
            expected = "index"
        elif presents == 0:
            expected = "count"
        else:
            expected = "ready"
        require(fields[10] == expected, "Presentation gate disagrees with original values")
        return elapsed, index, expected

    drain_revision = prior_ticket = native_frame = frame = previous_present = 0
    captures = []
    previous_engine_frame = 0
    for generation in (1, 2):
        warmup, end_frame, elapsed, focus, renderer, steady = map(int, read(
            rf"warmup generation={generation} pairs=([1-9]\d*) nativeFrame=([1-9]\d*) "
            r"elapsedMs=([1-9]\d*) focus=([1-9]\d*) renderer=([1-9]\d*) consecutive=([1-9]\d*)",
            "Missing compositor warmup"))
        if player_pid is None:
            player_pid = focus
        require(type(player_pid) is int and 1 <= player_pid < 2**31 and focus == renderer == player_pid and
                (24 if generation == 1 else 8) <= warmup <= 240 and end_frame == native_frame + warmup and
                (1800 if generation == 1 else 400) <= elapsed < 10000 and 4 <= steady <= warmup,
                "Invalid warmed compositor focus or native frame continuity")
        native_frame = end_frame
        revision = drain_revision + 1
        accepted = None
        submit_previous = previous_present
        for code in range(1, 13):
            frame += 1
            native_frame += 1
            revision += 1
            source_pose = "wait" if code == 1 else "handoff"
            key = f"generation={generation} frame={frame} nativeFrame={native_frame}"
            if pipeline != "Built-in":
                engine_frame, = map(int, read(
                    rf"srp {key} eye=0 engineFrame=([1-9]\d*) order=begin,end",
                    "Missing exact SRP left-eye callbacks"))
                require(engine_frame > previous_engine_frame, "Reused SRP engine frame")
                read(rf"srp {key} eye=1 engineFrame={engine_frame} order=begin,end",
                     "Missing exact SRP right-eye callbacks")
                previous_engine_frame = engine_frame
            submitted, = map(int, read(
                rf"pair generation={generation} frame={frame} nativeFrame={native_frame} revision={revision} "
                rf"code={code} pose={source_pose} submitPresent=([1-9]\d*) left=0 right=0",
                "Wrong source pose, repeated code, reused storage or invalid stereo submit"))
            started, _, _ = presentation(key, "submit", submitted, previous_present)
            yielded, _, yield_gate = presentation(key, "yield", submitted, previous_present)
            acknowledged, current, gate = presentation(key, "ack", submitted, previous_present)
            require(submit_previous <= submitted and started == 0 and 22 <= yielded < 250 and
                    (yield_gate == "ready" or yielded >= 66) and acknowledged < 250,
                    "Unordered or premature submit/WaitGetPoses timing")
            submit_previous = submitted
            if code <= 2 or gate != "ready":
                reason = "decoy" if code <= 2 else gate
                require(code <= 2 or acknowledged >= 125, "Skipped a candidate before its probe deadline")
            else:
                ticket, first, last, completed, sl, sr, ml, mr, status = map(int, read(
                    rf"observation generation={generation} frame={frame} nativeFrame={native_frame} "
                    r"ticket=([1-9]\d*) before=(\d+) after=(\d+) gpuComplete=([01]) "
                    r"sourceGreen=(\d+),(\d+) mirrorGreen=(\d+),(\d+) result=(0|-31|-32|-33|-36)",
                    "Missing candidate-bound GPU mirror observation"))
                require(ticket > prior_ticket and all(0 <= value <= 255 for value in (sl,sr,ml,mr)),
                        "Repeated or invalid mirror ticket")
                prior_ticket = ticket
                if status == -31:
                    require((first,last,completed)==(0,0,0), "Unexpected output on no-present refusal")
                else:
                    require(completed == 1 and first >= current and first > previous_present,
                            "Unfenced or repeated compositor copy")
                    previous_present = first
                if status == -32:
                    require(last != first, "Wrong presentation-change refusal")
                elif status in (0,-33):
                    require(last == first, "Changed presentation across eyes")
                if status == 0:
                    require(abs(sl - sr) <= 4 and abs(ml - mr) <= 4 and abs(sl - ml) <= 10 and abs(sr - mr) <= 10,
                            "Accepted observation does not carry the same per-eye frame codes")
                    read(rf"mirror generation={generation} frame={frame} nativeFrame={native_frame} "
                         rf"revision={revision} ticket={ticket} present={first}", "Mirror receipt not bound to the accepted sample")
                    accepted = dict(generation=generation, frame=frame, code=code, revision=revision, ticket=ticket,
                                    nativeFrame=native_frame, present=first, sourceGreenL=sl, sourceGreenR=sr,
                                    mirrorGreenL=ml, mirrorGreenR=mr)
                    break
                reason = "mirror-refused"
            read(rf"continue generation={generation} frame={frame} code={code} reason={reason}",
                 "Candidate refusal or next submission was relabeled")
        require(accepted is not None, "Missing freshly presented scored pair")
        captures.append(accepted)
        drain_revision = revision + 1
        read(rf"drain generation={generation} frame={frame} nativeFrame={native_frame} revision={drain_revision}",
             "Invalid native drain")
    require(next(cursor,None) is None, "Unexpected records before final shutdown")
    return captures


def sample_bmp(raw):
    """Extract fixed markers from the bridge's top-down 32-bit BGRA BMP."""
    require(54 <= len(raw) <= 32 << 20 and raw[:2] == b"BM", "Incomplete mirror bitmap")
    size, reserved, offset = struct.unpack_from("<III", raw, 2)
    info, width, height, planes, depth, compression = struct.unpack_from("<IiiHHI", raw, 14)
    height = -height
    require((size, reserved, offset, info, planes, depth, compression) == (len(raw), 0, 54, 40, 1, 32, 0)
            and 64 <= width <= 4096 and 64 <= height <= 4096 and 54 + 4 * width * height == len(raw),
            "Unexpected mirror bitmap layout")
    # Nine inset points avoid viewport edges, SteamVR distortion margins and the center target.
    outer = ((22, 22), (50, 22), (78, 22), (22, 50), (78, 50),
             (22, 78), (50, 78), (78, 78), (32, 32))

    def pixel(x, y):
        index = 54 + 4 * ((height * y // 100) * width + width * x // 100)
        return list(raw[index:index + 3][::-1])

    samples = [pixel(x, y) for x, y in outer]
    white = []
    for row in range(35, 66, 3):
        y = height * row // 100
        start = 54 + 4 * y * width
        for x in range(width * 32 // 100, width * 68 // 100):
            index = start + 4 * x
            if min(raw[index:index + 3]) >= 215:
                white.append((x, y))
    rgb = [int(statistics.median(rgb[channel] for rgb in samples)) for channel in range(3)]
    require(len(white) >= 3, "Scene marker absent or obscured")
    return dict(width=width, height=height, background=rgb, whiteCells=len(white),
                center=[round(1000 * statistics.mean(p[i] for p in white) / extent)
                        for i, extent in enumerate((width, height))],
                sha256=sha(raw))


def eye(metric, side):
    require(type(metric) is dict and set(metric) == {"width", "height", "background", "whiteCells", "center", "sha256"},
            "Invalid eye record")
    require(is_sha(metric["sha256"]) and all(type(metric[k]) is int and 64 <= metric[k] <= 4096
                                             for k in ("width", "height")), "Invalid bitmap proof")
    color, center = metric["background"], metric["center"]
    require(type(color) is list and len(color) == 3 and
            all(type(c) is int and 0 <= c <= 255 for c in color) and
            type(metric["whiteCells"]) is int and 3 <= metric["whiteCells"] <= 11 * metric["width"] and
            type(center) is list and len(center) == 2 and all(type(v) is int and 320 <= v <= 680 for v in center),
            "Invalid marker samples")
    high, green, low = color if side == "L" else list(reversed(color))
    require(high >= 190 and low <= 105 and high - low >= 105, "Wrong compositor eye identity")
    return green


def pixels(captures, expected):
    require(type(captures) is list and len(captures) == len(expected), "Wrong mirror capture count")
    seen = {}
    for actual, identity in zip(captures, expected):
        require(type(actual) is dict and set(actual) == {*identity, "eyes"} and
                all(type(actual[k]) is int and actual[k] == v for k, v in identity.items()),
                "Capture does not belong to this frame")
        eyes = actual["eyes"]
        require(type(eyes) is dict and set(eyes) == {"L", "R"}, "Both eye samples required")
        band = (identity["code"] - 1) % 6
        lane = int(identity["code"] > 6)
        group = identity["generation"] - 1
        greens = []
        for side in ("L", "R"):
            pair = eyes[side]
            require(type(pair) is dict and set(pair) == {"submitted", "mirror"}, "Missing source or mirror evidence")
            source = eye(pair["submitted"], side)
            mirror = eye(pair["mirror"], side)
            require(source == identity["sourceGreen" + side] and mirror == identity["mirrorGreen" + side],
                    "Raw eye sample differs from the accepted original observation")
            channels = [pair[surface]["background"][::1 if side == "L" else -1] for surface in ("submitted","mirror")]
            candidates = [(.78,.96), tuple(.10 + .14 * index for index in range(6)), (.04,.12)]
            tags = (lane,band,group)

            def values(options, srgb):
                return [255 * (1.055 * x ** (1 / 2.4) - .055 if srgb else x) for x in options]

            fits = sorted((max(abs(channels[0][i] - values(options,srgb)[tags[i]])
                               for i,options in enumerate(candidates)),srgb) for srgb in (False,True))
            distance,srgb = fits[0]
            require(distance <= 7 and fits[1][0] > 7, "Wrong or ambiguous submitted color identity")
            for i,options in enumerate(candidates):
                ranked = sorted((abs(channels[1][i] - value),j) for j,value in enumerate(values(options,srgb)))
                require(ranked[0][1] == tags[i] and ranked[0][0] <= 12 and
                        ranked[1][0] - ranked[0][0] >= 6 and abs(channels[0][i] - channels[1][i]) <= 10,
                        "Stale, intervening or ambiguous compositor frame")
            greens.append(source)
            for metric in pair.values():
                digest = metric["sha256"]
                owner = (identity["frame"], side)
                require(seen.setdefault(digest, owner) == owner, "Cross-eye or cross-frame artifact reuse")
        require(abs(greens[0] - greens[1]) <= 4, "Temporally mixed eye pair")
        for surface in ("submitted", "mirror"):
            left = eyes["L"][surface]["center"]
            right = eyes["R"][surface]["center"]
            require(20 <= left[0] - right[0] <= 85 and abs(left[1] - right[1]) <= 25,
                    f"Unexpected flat-profile stereo disparity in {surface}")
    return dict(pairs=len(expected), stereoDisparityObserved=True, compositorSource="OpenVR D3D11 mirror")


def compact(base, log, nonce, *, pipeline="Built-in"):
    raw_dir = base / "mirrors"
    expected = records(log, nonce, pipeline=pipeline)
    captures = []
    originals = []
    for entry in expected:
        frame = entry["frame"]
        eyes = {}
        for side in ("L", "R"):
            prefix = f'{entry["generation"]}-{frame}-{side}.bmp'
            variants = dict(submitted=prefix + "-submitted.bmp", mirror=prefix)
            eyes[side] = {}
            for kind, name in variants.items():
                path = raw_dir / name
                eyes[side][kind] = sample_bmp(read_local(raw_dir, path, 32 << 20))
                originals.append(path)
        captures.append(dict(entry, eyes=eyes))
    metrics = pixels(captures, expected)
    return dict(captures=captures, metrics=metrics), originals


def player_argv(player, log, nonce):
    return [str(player), "-force-d3d11", "-screen-fullscreen", "0", "-screen-width", "640",
            "-screen-height", "480", "-logFile", str(log), "-ugevr-il2cpp-openvr", "-ugevr-openvr-nonce", nonce]


def digest_file(root, path):
    info = local_stat(root, path)
    require(info.st_nlink == 1 and path.is_file(), "Expected an independent regular artifact")
    with path.open("rb") as f:
        return hashlib.file_digest(f, "sha256").hexdigest()


def player_inventory(project):
    root = project / "Player"
    pending = [root]
    rows = {}
    while pending:
        directory = pending.pop()
        local_stat(project, directory)
        for path in sorted(directory.iterdir()):
            local_stat(project, path)
            if path.is_dir():
                pending.append(path)
            else:
                key = path.relative_to(root).as_posix()
                require(path.name.lower() not in ("openxr_loader.dll", "winhttp.dll", "bepinex.dll"),
                        "Foreign runtime or loader in authored package")
                rows[key] = digest_file(project, path)
    require(all(key in rows for key in PLAYER_FILES), "Incomplete AOT package")
    for reserved in ("openvr_api.dll", "unityvrrenderbridge.dll"):
        require(sum(name.lower().endswith("/" + reserved) or name.lower() == reserved for name in rows) == 1,
                "Duplicate native package module")
    return rows


def job(record, argv, cwd, timeout, drain):
    require(record.get("schema") == "ugevr.job_phase_receipt.v1" and record.get("argv") == argv and
            record.get("root_image") == argv[0] and record.get("cwd") == str(cwd) and
            type(record.get("root_pid")) is int and record["root_pid"] > 0 and
            type(record.get("exit_code")) is int and record["exit_code"] == 0 and
            type(record.get("timeout_seconds")) in (int, float) and record["timeout_seconds"] == timeout and
            type(record.get("drain_grace_seconds")) in (int, float) and record["drain_grace_seconds"] == drain and
            all(record.get(k) is True for k in ("root_in_private_job", "drained_cleanly", "clean_pass")) and
            all(record.get(k) is False for k in ("timed_out", "terminated_on_timeout", "terminated_stragglers")),
            "No natural private Job completion")
    final = record.get("job_final")
    require(type(final) is dict and set(final) == {"active", "total", "terminated", "pids"} and
            all(type(final[k]) is int for k in ("active", "total", "terminated")) and
            final["active"] == final["terminated"] == 0 and final["total"] > 0 and final["pids"] == [],
            "Incomplete private Job drain")
    require(datetime.fromisoformat(record["started_at"]) < datetime.fromisoformat(record["finished_at"]),
            "Invalid Job chronology")
    return record["root_pid"]


def read_pinned(base, name, expected, limit=256 << 10):
    raw = read_local(base, base / name, limit)
    require(is_sha(expected) and sha(raw) == expected, "Pinned original changed: " + name)
    return raw


def player_binding(runtime, phase, modules, package, player, *, runtime_client_sha256):
    require(runtime["playerPid"] == phase.get("root_pid") and
            runtime["playerCreationUtc"] == phase.get("root_created_utc") and
            runtime["playerSha256"] == package["player"][EXE] and
            runtime["loadedOpenVrSha256"] == package["player"][PLAYER_FILES[-1]] and
            runtime["loadedBridgeSha256"] == package["player"][PLAYER_FILES[-2]],
            "Original player, creation or native module summary changed")
    runtime_path = Path(runtime["runtime"])
    client = runtime_path / "bin" / "vrclient_x64.dll"
    require(is_sha(runtime_client_sha256) and runtime.get("loadedVrClientSha256") == runtime_client_sha256,
            "Derived runtime client does not match the approved image")
    expected = {
        "openvr_api.dll": dict(path=str(player.parent / PLAYER_FILES[-1]), sha256=package["player"][PLAYER_FILES[-1]]),
        "unityvrrenderbridge.dll": dict(path=str(player.parent / PLAYER_FILES[-2]), sha256=package["player"][PLAYER_FILES[-2]]),
        "vrclient_x64.dll": dict(path=str(client), sha256=runtime_client_sha256),
    }
    require(modules == expected and digest_file(runtime_path, client) == runtime_client_sha256,
            "Original loaded image observation changed")


def runtime_custody(loaded, runtime, player_phase, pid, original):
    before = json_object(loaded["runtime-before.json"])
    terminal = json_object(loaded["runtime-job.json"])
    after = json_object(loaded["runtime-after.json"])
    prefix = loaded["server-prefix.log"]
    settings = json_object(loaded["bootstrap-settings.json"])
    pose = loaded["pose.txt"]
    raw_digest = before["inventory"]["logSha256"]
    require(type(raw_digest) is str and re.fullmatch(r"[0-9a-fA-F]{64}", raw_digest) is not None and
            original.startswith(prefix) and prefix.endswith(b"\n") and raw_digest.lower() == sha(prefix) and
            before["inventory"]["logBytes"] == len(prefix),
            "Pre-player log is not the original server prefix")
    inventory = before["inventory"]
    require(inventory["loadedDrivers"] == ["unityvrtest"] and inventory["serial"] == SERIAL and
            inventory["serverPid"] == runtime["serverPid"] and inventory["runtime"] == runtime["runtime"] and
            inventory["config"] == runtime["config"] and inventory["driverPath"] == runtime["driver"] and
            inventory["log"] == runtime["serverLog"] and inventory["gracefulExit"] is False and
            (" [Info] - Active HMD set to unityvrtest." + SERIAL).encode() in prefix and
            not re.search(rb"AppInfoManager\.ProcessConnected BEGIN " + str(pid).encode() + rb" ", prefix),
            "Original pre-player inventory missing or already contains the fixture")
    driver = settings["driver_unityvrtest"]
    steam = settings["steamvr"]
    require(pose.strip() == b"0 1.7 0 0 0 0" and
            all(driver.get(key) is False for key in ("simulateHands", "cantedEyes", "testTrackingLoss", "testTrackingPause")) and
            driver.get("enable") is True and "profileSlot" not in driver and steam.get("forcedDriver") == "unityvrtest" and
            all(steam.get(key) is False for key in ("enableHomeApp", "activateMultipleDrivers")),
            "The retained simulator profile is not stationary parallel unityvrtest")
    first, player_started, player_created, player_finished, runtime_finished = map(datetime.fromisoformat, (
        before["observedUtc"], player_phase["started_at"], runtime["playerCreationUtc"],
        player_phase["finished_at"], terminal["finished_at"]))
    require(first < player_started <= player_created <= player_finished < runtime_finished,
            "Unordered prelaunch, player or runtime observations")
    roles = {"monitor": "vrmonitor.exe", "server": "vrserver.exe", "compositor": "vrcompositor.exe"}
    observed = before["processes"]
    require(set(observed) == set(roles), "Missing original runtime process identities")
    checkout = Path(runtime["runtime"])
    runtime_pids = set()
    for role, image in roles.items():
        proc = observed[role]
        path = checkout / "bin" / "win64" / image
        require(proc["image"] == str(path) and proc["sha256"] == digest_file(checkout, path) and
                type(proc["pid"]) is int and proc["pid"] > 0 and proc["pid"] != pid and
                proc["inPrivateRuntimeJob"] is True and datetime.fromisoformat(proc["creationUtc"]) < first,
                "Original runtime identity or Job membership changed")
        runtime_pids.add(proc["pid"])
    require(len(runtime_pids) == 3 and observed["server"]["pid"] == runtime["serverPid"] and
            observed["compositor"]["pid"] == runtime["compositorPid"], "Runtime roles changed")
    monitor = observed["monitor"]
    command = before["runtimeArgv"]
    require(type(command) is list and command and all(type(arg) is str for arg in command) and
            command[0] == monitor["image"] and before["runtimeCwd"] == str(checkout),
            "Unbound original monitor command")
    require(type(before["runtimeRootSeconds"]) is int and before["runtimeRootSeconds"] > 0 and
            type(before["runtimeDrainSeconds"]) is int and before["runtimeDrainSeconds"] > 0,
            "Unbound runtime Job limits")
    monitor_pid = job(terminal, command, checkout, before["runtimeRootSeconds"], before["runtimeDrainSeconds"])
    require(terminal.get("root_created_utc") == monitor["creationUtc"] and monitor_pid == monitor["pid"] and terminal["job_final"]["total"] >= len(runtime_pids),
            "Original monitor Job result changed")
    samples = after["samples"]
    require(type(samples) is list and len(samples) == 2 and
            runtime_finished < datetime.fromisoformat(samples[0]["observedUtc"]) <
            datetime.fromisoformat(samples[1]["observedUtc"]) and
            all(sample["owned"] == [] and sample["runtimeOrServices"] == [] for sample in samples),
            "Missing two ordered independent empty runtime scopes")


def verify_inventory(runtime, pid, executable, log_bytes):
    require(runtime["provider"] == "unityvrtest" and runtime["serial"] == SERIAL and runtime["appKey"] == APP_KEY
            and runtime["preLaunchInventory"] is True and runtime["runtimeStopped"] is True and
            runtime["scopeBefore"] == runtime["scopeAfter"] == [] and runtime["originalSteamUntouched"] is True and
            type(runtime["serverPid"]) is int and runtime["serverPid"] != pid and
            type(runtime["compositorPid"]) is int and runtime["compositorPid"] not in (pid, runtime["serverPid"]),
            "Runtime custody or isolation proof incomplete")
    path = str(executable)
    connected = re.compile(rf"^.* \[Info\] - AppInfoManager\.ProcessConnected BEGIN {pid} (.*)$", re.M)
    log = log_bytes.decode("utf-8")
    rows = list(connected.finditer(log))
    active = log.find(" [Info] - Active HMD set to unityvrtest." + SERIAL)
    exit_record = log.rfind(" [Info] - [vrserver] Graceful exit")
    require(len(rows) == 1 and rows[0][1].rstrip("\r") == f"{path} 1 {APP_KEY}" and
            0 <= active < rows[0].start() < exit_record, "No exact simulated OpenVR client connection")


def check_srp_inputs(project, pipeline, stage_raw, lock_raw, editor_log):
    from diagnostics.UnityIl2CppOpenVr import srp_inputs

    require(stage_raw == read_local(project, project / "srp-stage.json", 128 << 10) and
            lock_raw == read_local(project, project / "Packages" / "packages-lock.json", 1 << 20),
            "Original SRP stage/lock bytes changed")
    stage = json_object(stage_raw)
    lock = json_object(lock_raw)["dependencies"]
    allowed = set(srp_inputs.CORE + srp_inputs.CLASSES[pipeline][1])
    require(stage["pipeline"] == pipeline and stage["version"] == srp_inputs.VERSION and
            set(stage["packages"]) == allowed and set(lock) >= allowed, "SRP identity or closure changed")
    builder = srp_inputs.CLASSES[pipeline][0]
    stage_set = {"Packages/manifest.json", f"Assets/Editor/{builder}", "Assets/Editor/SrpPackages.cs",
                 f"Assets/Authored{pipeline.title()}Eye.cs"}
    require(set(stage["stage"]) == stage_set and all(
        is_sha(expected) and digest_file(project, project / name) == expected
        for name, expected in stage["stage"].items()), "Private SRP manifest or source changed")
    if pipeline == "HDRP":
        module = srp_inputs.HDRP_JSON_MODULE
        manifest = json_object(read_local(project, project / "Packages" / "manifest.json", 128 << 10))
        require(manifest["dependencies"].get(module) == "1.0.0" and
                lock.get(module) == dict(version="1.0.0", depth=0, source="builtin", dependencies={}),
                "HDRP requires the direct Unity JSONSerialize module")
    for name, row in lock.items():
        if name not in allowed:
            require((name == "com.unity.ugui" or name.startswith("com.unity.modules.")) and
                    row["source"] == "builtin" and row["version"] == "1.0.0", "Unexpected lock package")
            continue
        target = project / "PinnedPackages" / name
        value = row["version"]
        require(row["source"] == "local" and type(value) is str and value.startswith("file:"),
                "Unexpected package resolver source")
        resolved = Path(value.removeprefix("file:"))
        if not resolved.is_absolute():
            resolved = project / "Packages" / resolved
        require(resolved.resolve(strict=True) == target and
                srp_inputs.capture(target, name, allowed) == stage["packages"][name],
                "Unexpected resolved package tree")
    lines = editor_log.decode("utf-8", errors="replace").splitlines()
    native = "DisplayProgressNotification: Build Successful"
    managed = f"UGEVR_SRP_BUILD_SUCCESS pipeline={pipeline} backend=IL2CPP api=D3D11"
    relevant = [(i, line) for i, line in enumerate(lines) if line.startswith(("UGEVR_SRP_PACKAGE ", "UGEVR_SRP_BUILD_SUCCESS "))]
    require(lines.count(native) == 1 and lines.count(managed) == 1, "Missing unique SRP build success boundary")
    require(len(relevant) == 2 * len(allowed) + 1, "Missing paired editor package observations")
    middle, marker = relevant[len(allowed)]
    require(marker == managed and relevant[len(allowed) - 1][0] < lines.index(native) < middle,
            "Original package phases do not straddle successful build")
    for phase, rows in (("pre", relevant[:len(allowed)]), ("post", relevant[len(allowed) + 1:])):
        expected = sorted(f"UGEVR_SRP_PACKAGE {phase} {name} {srp_inputs.VERSION} "
                          f"{(project / 'PinnedPackages' / name).as_posix()}" for name in allowed)
        require(sorted(line.replace("\\", "/") for _, line in rows) == expected,
                f"Wrong {phase}-build SRP package observations")



def replay(base, *, receipt_sha256, pipeline="Built-in"):
    """Replay one explicitly chosen authored IL2CPP pipeline from an independently pinned seal."""
    require(pipeline in BUILD_METHOD, "Unknown IL2CPP OpenVR pipeline")
    base = Path(base).resolve(strict=True)
    receipt = json_object(read_pinned(base, "receipt.json", receipt_sha256))
    return verify_receipt(base, receipt, pipeline)


def original_names(pipeline):
    require(pipeline in BUILD_METHOD, "Unknown IL2CPP OpenVR pipeline")
    names = {"package.json", "build-job.json", "player-job.json", "player.log", "mirror-metrics.json",
             "runtime.json", "runtime-before.json", "runtime-job.json", "runtime-after.json",
             "server-prefix.log", "bootstrap-settings.json", "pose.txt", "player-module-observations.json"}
    if pipeline != "Built-in":
        names |= {"srp-stage.json", "packages-lock.json"}
    return names


CORE = ("steamxr_win64.json", "bin/win64/openxr_loader.dll", "bin/vrclient_x64.dll",
        "bin/win64/vrserver.exe", "bin/win64/vrmonitor.exe", "bin/win64/vrcompositor.exe")


def compare(before, after, job):
    fields = {"observedUtc", "root", "files", "core", "metadataSha256", "saveAggregate"}
    require(set(before) == set(after) == fields and set(before["core"]) == set(CORE) and
            before["files"] >= len(CORE) and is_sha(before["metadataSha256"]) and
            all(is_sha(v) for v in before["core"].values()) and
            all(before[k] == after[k] for k in fields - {"observedUtc"}),
            "Installed metadata, core hashes or save aggregate changed")
    start, end = datetime.fromisoformat(job["started_at"]), datetime.fromisoformat(job["finished_at"])
    require(datetime.fromisoformat(before["observedUtc"]) < start < end <
            datetime.fromisoformat(after["observedUtc"]), "Snapshots do not bracket the original runtime Job")


def runtime_summary(observations, before, handoff, player_hash):
    final = observations["finalInventory"]
    player = observations["player"]
    modules = player["modules"]
    require(observations["nonce"] == handoff["nonce"] and
            observations["appKey"] == handoff["appKey"] == APP_KEY and
            final["loadedDrivers"] == ["unityvrtest"] and final["serial"] == SERIAL and
            final["gracefulExit"] is True and final["serverPid"] == before["processes"]["server"]["pid"],
            "Final server, Scene or driver differs")
    # Historical replay uses originalSteamUntouched to mean installed pre/post equality only.
    return dict(provider="unityvrtest", serial=final["serial"], appKey=handoff["appKey"],
                preLaunchInventory=True, runtimeStopped=True, scopeBefore=[], scopeAfter=[],
                originalSteamUntouched=True, serverPid=final["serverPid"],
                compositorPid=before["processes"]["compositor"]["pid"],
                playerPid=player["pid"], playerCreationUtc=player["creationUtc"], playerSha256=player_hash,
                loadedOpenVrSha256=modules["openvr_api.dll"]["sha256"],
                loadedBridgeSha256=modules["unityvrrenderbridge.dll"]["sha256"],
                loadedVrClientSha256=modules["vrclient_x64.dll"]["sha256"],
                serverLog=final["log"], serverLogSha256=final["logSha256"].lower(),
                config=final["config"], runtime=final["runtime"], driver=final["driverPath"])


SCENE_ORIGINALS = {"installed-steamvr-baseline.json", "installed-steamvr-postflight.json",
                   "independent-player-disposition.json", "scene-capture-compact.json",
                   "runtime-observations.json", "handoff.json"}


def verify_scene_originals(loaded, receipt, runtime, pipeline):
    def row(name):
        return json_object(loaded[name + ".json"])

    before = row("installed-steamvr-baseline")
    after = row("installed-steamvr-postflight")
    compare(before, after, row("runtime-job"))
    installed = Path(receipt["installedSteamvrRoot"])
    private = Path(runtime["runtime"])
    require(before["root"] == str(installed) and installed.is_absolute() and
            installed.name.casefold() == "steamvr" and not installed.is_relative_to(private)
            and not private.is_relative_to(installed) and
            before["core"]["bin/vrclient_x64.dll"] == receipt["runtimeClientSha256"],
            "Installed SteamVR identity differs")
    pins = receipt["pins"]
    disposition = row("independent-player-disposition")
    compact = row("scene-capture-compact")
    handoff = row("handoff")
    for key, name in (("playerJob", "player-job.json"), ("runtimeJob", "runtime-job.json"),
                      ("runtimeAfter", "runtime-after.json"), ("handoff", "handoff.json"),
                      ("runtimeObservations", "runtime-observations.json"), ("playerLog", "player.log")):
        require(disposition[key + "Sha256"] == pins[name], "Disposition original differs")
    require(disposition["writerAbsent"] is True and type(disposition["supervisorExit"]) is int
            and disposition["supervisorExit"] == 0 and disposition["pipeline"] == pipeline
            and disposition["sceneProfile"] == handoff["sceneProfile"] == compact["sceneProfile"] == "il2cpp-d3d11"
            and compact["dispositionSha256"] == pins["independent-player-disposition.json"]
            and compact["eyes"] == disposition["eyes"] and compact["refusal"] is None
            and compact["metrics"] == row("mirror-metrics") and handoff["nonce"] == receipt["nonce"]
            and handoff["playerArgv"] == row("player-job")["argv"]
            and handoff["admittedPrefixSha256"].lower() == pins["server-prefix.log"],
            "Capture or original Scene handoff differs")
    summary = runtime_summary(row("runtime-observations"), row("runtime-before"), handoff,
                              row("package")["player"][EXE])
    summary.update(installedBaselineSha256=pins["installed-steamvr-baseline.json"],
                   installedPostflightSha256=pins["installed-steamvr-postflight.json"],
                   dispositionSha256=pins["independent-player-disposition.json"],
                   compactSha256=pins["scene-capture-compact.json"])
    require(runtime == summary, "Original Scene provenance differs")


def verify_receipt(base, receipt, pipeline):
    """Run the same checks before publishing a seal and when replaying one."""
    names = original_names(pipeline)
    route = dict(ROUTE, pipeline=pipeline)
    portable = "installedSteamvrRoot" in receipt
    if portable:
        names |= SCENE_ORIGINALS
    require(set(receipt) - {"installedSteamvrRoot"} == {"route", "nonce", "project", "source", "pins", "editorPath", "runtimeClientSha256"} and
            receipt["route"] == route and re.fullmatch(r"[0-9a-f]{40}", receipt["source"]),
            "Unsupported IL2CPP evidence route")
    nonce = receipt["nonce"]
    project = Path(receipt["project"])
    require(PureWindowsPath(str(project)).drive.casefold() == "x:" and project.is_absolute(), "Unbound private project")
    pins = receipt["pins"]
    require(type(pins) is dict and set(pins) == names, "Missing independent original pins")
    loaded = {name: read_pinned(base, name, pins[name], 8 << 20 if name in ("player.log", "server-prefix.log") else 1 << 20)
              for name in names}
    package = json_object(loaded["package.json"])
    player = project / "Player" / EXE
    editor = receipt["editorPath"]
    editor_argv = [editor, "-batchmode", "-force-d3d11", "-quit", "-projectPath", str(project),
                   "-buildTarget", "Win64", "-executeMethod", BUILD_METHOD[pipeline],
                   "-logFile", str(project / "editor.log")]
    job(json_object(loaded["build-job.json"]), editor_argv, project, 1800, 630)
    player_phase = json_object(loaded["player-job.json"])
    pid = job(player_phase, player_argv(player, base / "player.log", nonce), player.parent, 90, 15)
    require(package["source"] == receipt["source"] and package["sourceDirty"] is False and
            package["editorLog"] == digest_file(project, project / "editor.log") and
            package["inputs"] == digest_file(project, project / "inputs.json") and
            package["player"] == player_inventory(project), "Package provenance changed")
    editor_log = read_local(project, project / "editor.log", 32 << 20)
    require(sha(editor_log) == package["editorLog"] and b"NullGfxDevice:" not in editor_log and
            b"Direct3D:" in editor_log and b"Launched and connected shader compiler UnityShaderCompiler.exe" in editor_log,
            "Missing actual D3D11 editor shader compilation")
    if pipeline != "Built-in":
        check_srp_inputs(project, pipeline, loaded["srp-stage.json"], loaded["packages-lock.json"], editor_log)
    log = loaded["player.log"].decode("utf-8")
    require(re.search(r"^Initialize engine version: 2019\.4\.31f1 \(bd5abf232a62\)", log, re.M) and
            re.search(r"^Direct3D:\s+Version:\s+Direct3D 11\.", log, re.M) and "Mono path[0]" not in log,
            "Missing effective AOT/D3D11 player observations")
    expected = records(log, nonce, player_pid=pid, pipeline=pipeline)
    evidence = json_object(loaded["mirror-metrics.json"])
    metrics = pixels(evidence["captures"], expected)
    require(evidence["metrics"] == metrics, "Changed mirror metrics")
    runtime = json_object(loaded["runtime.json"])
    if portable:
        verify_scene_originals(loaded, receipt, runtime, pipeline)
    else:
        require("installedBaselineSha256" not in runtime, "Missing portable Scene provenance")
    server_log = Path(runtime["serverLog"])
    config = Path(runtime["config"])
    require(server_log == config.parent / "logs" / "vrserver.txt" and
            all(PureWindowsPath(runtime[k]).drive.casefold() == "x:"
                for k in ("serverLog", "config", "runtime", "driver")), "Unexpected private server paths")
    original = read_local(config.parent, server_log, 64 << 20)
    require(is_sha(runtime["serverLogSha256"]) and sha(original) == runtime["serverLogSha256"], "Runtime log pin changed")
    player_binding(runtime, player_phase, json_object(loaded["player-module-observations.json"]),
                   package, player, runtime_client_sha256=receipt["runtimeClientSha256"])
    runtime_custody(loaded, runtime, player_phase, pid, original)
    verify_inventory(runtime, pid, player, original)
    subprocess.run([str(Path(os.environ["SystemRoot"]) / "System32/WindowsPowerShell/v1.0/powershell.exe"), "-NoProfile", "-NonInteractive", "-File", str(CHECKER),
                    "-Log", str(server_log), "-ServerPid", str(runtime["serverPid"]), "-Config", str(config),
                    "-Runtime", runtime["runtime"], "-Driver", runtime["driver"], "-RequireExit",
                    "-ExpectedSha256", runtime["serverLogSha256"]],
                   stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, timeout=60, check=True)
    return dict(route, source=receipt["source"], playerSha256=package["player"][EXE], submittedPairs=expected[-1]["frame"],
                generations=2, simulatorOnlyQualified=True, **metrics)


def seal_package(project, output):
    inputs = json_object(read_local(project, project / "inputs.json", 1 << 20))
    require(inputs["sourceDirty"] is False and re.fullmatch(r"[0-9a-f]{40}", inputs["source"]),
            "Refuse a dirty source package")
    player = player_inventory(project)
    for relative in PLAYER_FILES[-2:]:
        staged = project / "Assets" / "Plugins/x86_64" / Path(relative).name
        require(player[relative] == digest_file(project, staged), "Shipped native plugin differs from stage")
    save(output, dict(source=inputs["source"], sourceDirty=False,
                      inputs=digest_file(project, project / "inputs.json"),
                      editorLog=digest_file(project, project / "editor.log"), player=player))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    actions = parser.add_subparsers(dest="action", required=True)
    seal_parser = actions.add_parser("package")
    seal_parser.add_argument("project", type=Path)
    seal_parser.add_argument("output", type=Path)
    replay_parser = actions.add_parser("replay")
    replay_parser.add_argument("base", type=Path)
    replay_parser.add_argument("receipt_sha256")
    replay_parser.add_argument("--pipeline", choices=BUILD_METHOD, default="Built-in")
    args = parser.parse_args()
    if args.action == "package":
        seal_package(args.project, args.output)
    else:
        print(json.dumps(replay(args.base, receipt_sha256=args.receipt_sha256, pipeline=args.pipeline)))
