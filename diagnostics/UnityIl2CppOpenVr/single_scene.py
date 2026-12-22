"""Private OpenVR fixture supervisor. Offline verification is the default."""
import argparse
from contextlib import contextmanager
import ctypes as c
from ctypes import wintypes as w
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import re
import secrets
import shutil
import signal
import stat
import subprocess
import sys
import tempfile
import time

if __package__:
    from .scene_job import Win32JobRunner, process_snapshot
else:
    from scene_job import Win32JobRunner, process_snapshot
CORE = {"monitor": "vrmonitor.exe", "server": "vrserver.exe", "compositor": "vrcompositor.exe"}
RUNTIME_IMAGES = set(CORE.values()) | {
    "vrstartup.exe", "vrdashboard.exe", "vrwebhelper.exe", "vrservice.exe", "vrserverhelper.exe"
}
SERIAL = "unityvr-diagnostic-simulated-hmd-001"
RUNTIME_LIMIT = 300
RUNTIME_DRAIN = 15
PLAYER_LIMIT = 90
PLAYER_DRAIN = 15


def require(condition, reason):
    if not condition:
        raise RuntimeError(reason)


def utc():
    return datetime.now(timezone.utc).isoformat()


def write_json(path, payload):
    with path.open("x", encoding="utf-8", newline="\n") as stream:
        json.dump(payload, stream, indent=2)
        stream.write("\n")


def write_atomic_json(path, payload):
    descriptor, temporary = tempfile.mkstemp(prefix=path.name + ".", dir=path.parent)
    try:
        with os.fdopen(descriptor, "w", encoding="utf-8") as stream:
            json.dump(payload, stream)
            stream.flush()
            os.fsync(stream.fileno())
        os.link(temporary, path)
    finally:
        try:
            Path(temporary).unlink(missing_ok=True)
        except OSError:
            pass


def file_sha(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def read_pin(path, digest):
    require(re.fullmatch(r"[a-f0-9]{64}", digest), "Expected an independent SHA-256 pin")
    with path.open("rb") as stream:
        content = stream.read((8 << 20) + 1)
    require(len(content) <= 8 << 20 and hashlib.sha256(content).hexdigest() == digest,
            f"Pin changed or input oversized: {path}")
    return json.loads(content)


def exact_x(value):
    path = Path(value)
    require(path.is_absolute() and path.drive.casefold() == "x:" and path == path.resolve(strict=True),
            f"Expected an existing canonical X path: {path}")
    for item in (path, *path.parents):
        require(not (item.lstat().st_file_attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT),
                f"Unexpected reparse point: {item}")
    return path


pending_signal = None


def note_interrupt(signum, _frame):
    global pending_signal
    pending_signal = signum


def check_active():
    require(pending_signal is None, "Supervisor interrupted; hold owned processes")
    check_space()


def check_space():
    require(shutil.disk_usage("C:\\").free >= 10 << 30 and
            shutil.disk_usage("X:\\").free >= 50 << 30, "Disk floor reached")


def manifest_files(root):
    files = {}
    for path in root.rglob("*"):
        state = exact_x(path).lstat()
        if stat.S_ISDIR(state.st_mode):
            continue
        require(stat.S_ISREG(state.st_mode) and state.st_nlink == 1, f"Unexpected linked file: {path}")
        files[path.relative_to(root).as_posix()] = file_sha(path)
    return files


def inventory_paths(packet):
    """Match Assert-SteamVRDriverInventory.ps1 before starting the private monitor."""
    scope = Path(packet["scope"])
    config = Path(packet["settings"]).parent
    log = Path(packet["logDirectory"]) / "vrserver.txt"
    providers = packet["externalDriverDirectories"]
    require(len(providers) == 1, "Expected one diagnostic driver")
    provider = Path(providers[0])
    # Windows Path equality folds case. The reader checks the actual config parent case-sensitively.
    require(re.fullmatch(r"openvr-[a-f0-9]{32}", scope.name) and
            config.parent.name == scope.name and config == scope / "config" and
            log == scope / "logs/vrserver.txt" and provider.name.casefold() == "driver",
            "Expected private openvr-<32 lowercase hex> scope, sibling config/logs and diagnostic driver")
    return config, log, provider / "bin/win64/driver_unityvrtest.dll"


def static_inputs(packet, *, fresh, association=False):
    check_space()
    inventory_paths(packet)
    runtime = exact_x(packet["derivedRuntime"])
    scope = exact_x(packet["scope"])
    logs = exact_x(packet["logDirectory"])
    registry_path = exact_x(packet["registry"])
    settings_path = exact_x(packet["settings"])
    driver = exact_x(packet["externalDriverDirectories"][0])
    require(scope != runtime and scope not in runtime.parents and runtime not in scope.parents and
            packet["layout"] == "provider-free" and packet["builtInDriverDirectories"] == [] and
            not any((runtime / "drivers").iterdir()) and len(packet["externalDriverDirectories"]) == 1,
            "Expected intentional zero stock provider discovery paths")
    require(not (runtime / "tools/steamvr_environments/game/steamtours/SAVE").exists(),
            "Disposable runtime contains SteamVR Home save")
    entries = [exact_x(path) for path in runtime.rglob("*")]
    files = [path for path in entries if path.is_file()]
    require(len(files) == packet["runtimeFiles"] and sum(path.stat().st_size for path in files) == packet["runtimeBytes"],
            "Derived runtime tree changed")
    require(not any(re.search(r"(^driver_.*\.dll$|\.vrdrivermanifest$)", path.name, re.I) for path in files),
            "Unexpected stock provider binary or manifest")
    for item in packet["checkedCore"].values():
        path = exact_x(item["path"])
        require(runtime in path.parents and path.stat().st_nlink == 1 and
                file_sha(path) == item["sha256"].lower(), "Derived runtime core changed")
    if "proposedSceneApi" in packet:
        api = packet["proposedSceneApi"]
        path = exact_x(api["path"])
        require(path == runtime / "bin/win64/openvr_api.dll" and file_sha(path) == api["sha256"],
                "Private Scene API changed")
    registry = read_pin(registry_path, packet["registrySha256"].lower())
    require(registry["runtime"] == [str(runtime)] and registry["external_drivers"] == [str(driver)] and
            registry["config"] == [str(scope / "config")] and registry["log"] == [str(logs)] and
            registry_path == scope / "openvrpaths.vrpath" and settings_path == scope / "config/steamvr.vrsettings",
            "Private OpenVR registry changed")
    if fresh:
        require(not any(logs.iterdir()), "Private server log directory is not fresh")
        settings = read_pin(settings_path, packet["settingsSha256"].lower())
    else:
        settings = json.loads(settings_path.read_bytes())
    steam = settings["steamvr"]
    flags = settings["driver_unityvrtest"]
    if fresh:
        require("brokerSessionNonce" not in flags, "Private settings already contain a broker session nonce")
    require(steam["forcedDriver"] == "unityvrtest" and steam["enableHomeApp"] is False and
            steam["activateMultipleDrivers"] is False and steam["neverKillProcesses"] is True and
            flags["enable"] is True and "profileSlot" not in flags and
            flags["simulateHands"] is association and
            (not association or flags.get("privatePoseCommand") is True) and
            all(flags[name] is False for name in
                ("cantedEyes", "observedLayout", "testTrackingPause", "testTrackingLoss")),
            "Unexpected simulator profile")
    for name in packet["omittedStockDrivers"]:
        require(settings[f"driver_{name}"]["enable"] is False, "Stock provider setting enabled")
    allowed = {"driver_unityvrtest"} | {f"driver_{name}" for name in packet["omittedStockDrivers"]}
    require(all(name in allowed or not name.startswith("driver_") for name in settings),
            "Unrecognized runtime driver settings")
    require(Path(registry["log"][0]) == scope / "logs" and registry["log"] == [str(scope / "logs")],
            "Unexpected private log path")
    for key in ("pose", "chaperone", "inventoryReader"):
        record = packet[key]
        require(file_sha(exact_x(record["path"])) == record["sha256"].lower(), f"Changed {key}")
    require(Path(packet["pose"]["path"]).read_text().strip() == "0 1.7 0 0 0 0", "Stationary pose changed")
    require(manifest_files(driver) == {item["path"].replace("\\", "/"): item["sha256"].lower()
                                       for item in packet["providerFiles"]},
            "External unityvrtest provider inventory changed")
    return runtime, scope, logs


def runtime_processes():
    return [(image, pid) for image, pid in process_snapshot() if image in RUNTIME_IMAGES]


def process_record(win, job, pid, path):
    open_process = c.WinDLL("kernel32", use_last_error=True).OpenProcess
    open_process.argtypes = (w.DWORD, w.BOOL, w.DWORD)
    open_process.restype = w.HANDLE
    handle = open_process(0x101000, False, pid)
    require(handle, f"Cannot open original process {pid}")
    try:
        require(win.WaitForSingleObject(handle, 0) == 258 and win.is_in_job(handle, job),
                f"Runtime process {pid} is not alive in the private Job")
        image = win.query_image(handle)
        require(Path(image) == path, f"Unexpected process image: {image}")
        return dict(pid=pid, image=str(path), creationUtc=win.query_creation_utc(handle),
                    sha256=file_sha(path), inPrivateRuntimeJob=True)
    finally:
        win.CloseHandle(handle)


def private_roles(win, job, runtime):
    paths = {image: runtime / "bin/win64" / image for image in CORE.values()}
    scopes = runtime_processes()
    owned = win.accounting(job)["pids"]
    require(all(pid in owned for _, pid in scopes), "A runtime process exists outside the private Job")
    indexed = {}
    for role, image in CORE.items():
        pids = [pid for name, pid in scopes if name == image]
        require(len(pids) <= 1, f"Duplicate {role}")
        if not pids:
            return None
        indexed[role] = process_record(win, job, pids[0], paths[image])
    return indexed


def inventory(packet, original, *, completed=False):
    config, server_log, driver = inventory_paths(packet)
    values = dict(
        UGEVR_AUDIT_SCRIPT=packet["inventoryReader"]["path"],
        UGEVR_AUDIT_LOG=str(server_log),
        UGEVR_AUDIT_PID=str(original["server"]["pid"]),
        UGEVR_AUDIT_CONFIG=str(config),
        UGEVR_AUDIT_RUNTIME=packet["derivedRuntime"],
        UGEVR_AUDIT_DRIVER=str(driver),
        UGEVR_AUDIT_FINISHED=file_sha(server_log) if completed else "",
    )
    command = (
        '$ErrorActionPreference="Stop";'
        '$p=@{Log=$env:UGEVR_AUDIT_LOG;ServerPid=[int]$env:UGEVR_AUDIT_PID;'
        'Config=$env:UGEVR_AUDIT_CONFIG;Runtime=$env:UGEVR_AUDIT_RUNTIME;Driver=$env:UGEVR_AUDIT_DRIVER};'
        'if($env:UGEVR_AUDIT_FINISHED){$p.RequireExit=$true;$p.ExpectedSha256=$env:UGEVR_AUDIT_FINISHED};'
        '& $env:UGEVR_AUDIT_SCRIPT @p | ConvertTo-Json -Depth 6 -Compress'
    )
    power = str(Path(os.environ["SystemRoot"]) / "System32/WindowsPowerShell/v1.0/powershell.exe")
    audited = subprocess.run([power, "-NoProfile", "-NonInteractive", "-Command", command],
                             env=dict(os.environ, **values), capture_output=True, text=True, timeout=15)
    if audited.returncode:
        detail = audited.stderr.strip()
        if not completed and any(reason in detail for reason in
                                 ("Server log changed during read", "Incomplete or malformed server log",
                                  "Incomplete simulator inventory", "Observed 0")):
            return None
        raise RuntimeError(detail)
    result = json.loads(audited.stdout)
    with server_log.open("rb") as stream:
        prefix = stream.read(result["logBytes"])
    require(hashlib.sha256(prefix).hexdigest() == result["logSha256"].lower() and
            result["serial"] == SERIAL and result["loadedDrivers"] == ["unityvrtest"] and
            result["gracefulExit"] is completed, "Original simulator inventory was not admitted")
    return result, prefix


@contextmanager
def process_environment(values):
    previous = {key: os.environ.get(key) for key in values}
    os.environ.update(values)
    try:
        yield
    finally:
        for key, value in previous.items():
            if value is None:
                os.environ.pop(key, None)
            else:
                os.environ[key] = value


def player_modules(pid, expected):
    import psutil
    paths = {Path(row.path) for row in psutil.Process(pid).memory_maps(grouped=False) if row.path}
    result = {}
    for name, (approved, digest) in expected.items():
        matches = {path for path in paths if path.name.casefold() == name}
        if not matches:
            continue
        require(matches == {approved} and file_sha(approved) == digest, f"Unexpected loaded module: {name}")
        result[name] = {"path": str(approved), "sha256": digest}
    return result


def acknowledge_scene_modules(win, job, handle, path, nonce, pid, filetime):
    from diagnostics.Unity6OpenVRFixture.background_controller import write_new
    if win.WaitForSingleObject(handle, 0) != 258:
        return False
    require(win.is_in_job(handle, job) and win.query_creation_filetime(handle) == filetime,
            "Scene identity changed before module acknowledgement")
    write_new(path, f"{nonce} {pid} {filetime}\n".encode("ascii"))
    return True


class PlayerRefusedAfterDrain(RuntimeError):
    """The original player Job was independently empty when refusal was retained."""


def hold_owned_jobs(out, first_failure, jobs):
    def sample():
        rows = {}
        for label, win, job in jobs:
            try:
                rows[label] = win.accounting(job)
            except Exception as error:
                rows[label] = {"active": None, "pids": None, "observationError": str(error)}
        return rows

    def empty(rows):
        return all(row["active"] == 0 and row["pids"] == [] for row in rows.values())

    def record(name, payload):
        try:
            write_atomic_json(out / name, payload)
            return True
        except BaseException as error:
            try:
                print(f"Cannot write {name}: {error}; {payload}", file=sys.stderr, flush=True)
            except BaseException:
                pass
            return False

    suffix = "-".join(label for label, _, _ in jobs)
    first = sample()
    record(f"first-refusal-{suffix}.json", dict(observedUtc=utc(), failure=str(first_failure), jobs=first,
                                    terminationRequested=False, policy="hold-until-natural-drain"))
    next_disk_sample = 0.0
    while True:
        try:
            latest = sample()
            now = time.monotonic()
            if now >= next_disk_sample:
                next_disk_sample = now + 30
                try:
                    readings = {drive: shutil.disk_usage(drive).free for drive in ("C:\\", "X:\\")}
                    status = dict(observedUtc=utc(), freeBytes=readings,
                                  belowFloor=(readings["C:\\"] < 10 << 30 or readings["X:\\"] < 50 << 30))
                    with (out / "held-disk-readings.jsonl").open("a", encoding="utf-8") as stream:
                        stream.write(json.dumps(status) + "\n")
                except Exception as error:
                    try:
                        print(f"Held scope disk observation failed: {error}", file=sys.stderr, flush=True)
                    except Exception:
                        pass
            if empty(latest) and record(f"refusal-reconciled-{suffix}.json", dict(
                    observedUtc=utc(), jobs=latest, terminationRequested=False,
                    failure=str(first_failure))):
                return
            time.sleep(.5)
        except BaseException:
            # Interrupting this wait must not destroy a still-owned Job.
            continue


def drain_player_job(win, job, observer, scene_exit):
    if observer is not None:
        observer.cancel()
    deadline = time.monotonic() + PLAYER_DRAIN
    while True:
        check_active()
        final = win.accounting(job)
        if final["active"] == 0 and not final["pids"]:
            return final
        require(time.monotonic() < deadline, f"Player Job did not naturally drain after Scene exit {scene_exit}")
        time.sleep(.10)


def run_player(original, runtime_handles, runtime_job, runtime, player, expected, out, scene, broker_nonce=None):
    argv = scene["playerArgv"]
    win = Win32JobRunner()
    (out / "mirrors").mkdir()
    started = utc()
    start = time.monotonic()
    job, handle = win.create_job(), None
    modules = {}
    observer = None
    observer_modules = {}
    module_acknowledged = False
    observer_expected = {name: pin for name, pin in expected.items() if name in ("openvr_api.dll", "vrclient_x64.dll")}
    try:
        require(private_roles(win, runtime_job, runtime) == original, "Private runtime moved before player launch")
        for module_path, digest in expected.values():
            require(file_sha(exact_x(module_path)) == digest, "Scene module changed before launch")
        check_active()
        handle, pid = win.launch(job, argv, player.parent)
        created = win.query_creation_utc(handle)
        scene_identity = ({"root_created_filetime": win.query_creation_filetime(handle)}
                          if scene["profile"] in D3D12_SCENE_PROFILES else {})
        require(win.is_in_job(handle, job) and Path(win.query_image(handle)) == player,
                "Fixture image or private Job changed")
        if broker_nonce is not None:
            from diagnostics.Unity6OpenVRFixture.background_controller import BackgroundController
            roles = dict(zip(original, runtime_handles))
            observer = BackgroundController(win, out, scene["association"], broker_nonce)
            api, api_sha = expected["openvr_api.dll"]
            observer.start(job, runtime_job, handle, pid, roles["server"], original["server"]["pid"],
                           roles["compositor"], original["compositor"]["pid"], api, api_sha)
        next_inventory = 0
        while win.WaitForSingleObject(handle, 0) == 258:
            check_active()
            require(time.monotonic() - start < PLAYER_LIMIT, "Player deadline exceeded")
            if time.monotonic() >= next_inventory:
                next_inventory = time.monotonic() + .10
                import psutil
                try:
                    if len(modules) < len(expected):
                        modules.update(player_modules(pid, expected))
                    if module_acknowledged and len(observer_modules) < len(observer_expected):
                        observer_modules.update(player_modules(observer.processes["observer"]["pid"], observer_expected))
                except psutil.NoSuchProcess:
                    pass
                live = runtime_processes()
                owned = win.accounting(runtime_job)["pids"]
                require(all(win.WaitForSingleObject(role, 0) == 258 and win.is_in_job(role, runtime_job)
                            for role in runtime_handles) and
                        all(item["pid"] in {process_id for _, process_id in live} for item in original.values()) and
                        all(process_id in owned for _, process_id in live),
                        "Private runtime changed while player was active")
            if observer is not None:
                require(all(win.WaitForSingleObject(role, 0) == 258 for role in roles.values()),
                        "Original runtime process exited during observer handoff")
                # Give the blocked Scene its acknowledgement before spending time
                # enumerating observer modules. The observer pins still gate the
                # final association receipt independently.
                if not module_acknowledged and len(modules) == len(expected):
                    module_acknowledged = acknowledge_scene_modules(
                        win, job, handle, out / "module-observed.txt", scene["nonce"], pid,
                        scene_identity["root_created_filetime"])
                    if not module_acknowledged:
                        break
                observer.step()
            time.sleep(.002 if observer is not None else .10)
        require(win.WaitForSingleObject(handle, 0) == 0, "Original player exit not observed")
        exit_code = w.DWORD()
        win._check(bool(win.GetExitCodeProcess(handle, c.byref(exit_code))))
        final = drain_player_job(win, job, observer, exit_code.value)
        write_json(out / "player-job.json", dict(
            schema="ugevr.job_phase_receipt.v1", argv=argv, cwd=str(player.parent),
            started_at=started, finished_at=utc(), root_pid=pid, root_image=str(player),
            root_created_utc=created, root_in_private_job=True, exit_code=exit_code.value,
            timeout_seconds=PLAYER_LIMIT, drain_grace_seconds=PLAYER_DRAIN, clean_pass=exit_code.value == 0,
            timed_out=False, terminated_on_timeout=False, terminated_stragglers=False,
            drained_cleanly=True, job_final=final, **scene_identity))
        write_json(out / "player-module-observations.json", modules)
        if observer is not None:
            observer_exit = w.DWORD()
            require(observer.child and win.WaitForSingleObject(observer.child, 0) == 0 and
                    win.GetExitCodeProcess(observer.child, c.byref(observer_exit)), "Original observer exit unavailable")
            write_json(out / "background-exit.json", dict(pid=observer.processes["observer"]["pid"],
                       exitCode=observer_exit.value, cancelled=observer.phase == "cancelled"))
        require(exit_code.value == 0, f"Original Scene exited {exit_code.value}")
        require(set(modules) == set(expected), "Fixture module observations are incomplete")
        observed = dict(pid=pid, creationUtc=created, modules=modules)
        if observer is not None:
            require(observer.phase == "closed" and (out / "scene-closed.txt").read_bytes() == b"ok\n" and
                    final["total"] >= 2 and final["terminated"] == 0 and
                    set(observer_modules) == set(observer_expected),
                    "Original Scene and observer did not close in the same owned Job")
            write_json(out / "observer-module-observations.json", observer_modules)
            observed["association"] = observer.processes
        return observed
    except BaseException as error:
        if observer is not None:
            observer.cancel()
            observer.collect_pipe_failure(PLAYER_DRAIN * 1000)
        try:
            scope = win.accounting(job)
            if scope["active"] == 0 and scope["pids"] == []:
                write_json(out / "player-refusal-after-drain.json", dict(
                    observedUtc=utc(), failure=str(error), playerJob=scope, terminationRequested=False))
                raise PlayerRefusedAfterDrain(str(error)) from error
        except PlayerRefusedAfterDrain:
            raise
        except Exception:
            # No durable independent empty-scope receipt: retain both handles.
            pass
        hold_owned_jobs(out, error, [("player", win, job), ("runtime", win, runtime_job)])
        raise
    finally:
        if observer is not None:
            observer.close()
        if handle:
            win.CloseHandle(handle)
        win.CloseHandle(job)


def execute(packet, runtime, scope, out, player, package, originals, scene, expected):
    nonce = scene["nonce"]
    app_key = scene["appKey"]
    require(not runtime_processes(), "Pre-existing SteamVR runtime")
    broker_nonce = secrets.token_hex(32) if "association" in scene else None
    win = Win32JobRunner()
    job, monitor_handle = win.create_job(), None
    runtime_handles = []
    argv = [str(runtime / "bin/win64/vrmonitor.exe")]
    require(re.fullmatch(r"[0-9a-f]{32}", nonce), "Expected the approved fixture nonce")
    values = dict(VR_PATHREG_OVERRIDE=packet["registry"], VR_CONFIG_PATH=str(scope / "config"),
                  VR_LOG_PATH=packet["logDirectory"], VR_OVERRIDE=str(runtime),
                  STEAMVR_DISABLE_THREAD_WATCHDOGS="1", UGEVR_OPENVR_FIXTURE_SCOPE=str(scope),
                  UGEVR_OPENVR_FIXTURE_RUNTIME=str(runtime), UGEVR_OPENVR_FIXTURE_NONCE=nonce)
    values["UGEVR_D3D12_FIXTURE_PIPELINE"] = SRP_PROFILES.get(scene["profile"], "Built-in")
    out.mkdir()
    for name, (path, digest) in originals.items():
        target = out / name
        shutil.copyfile(path, target)
        require(file_sha(target) == digest, f"Original audit copy changed: {name}")
    for source, name in ((packet["settings"], "bootstrap-settings.json"), (packet["pose"]["path"], "pose.txt")):
        shutil.copyfile(source, out / name)
    require(file_sha(out / "bootstrap-settings.json") == packet["settingsSha256"].lower() and
            file_sha(out / "pose.txt") == packet["pose"]["sha256"].lower(), "Bootstrap snapshot changed")
    with process_environment(values):
        created = utc()
        deadline = time.monotonic() + RUNTIME_LIMIT
        try:
            check_active()
            require(not runtime_processes(), "Pre-existing SteamVR runtime at launch gate")
            if broker_nonce is not None:
                from diagnostics.Unity6OpenVRFixture.background_controller import broker_settings, without_broker_nonce
                settings = exact_x(packet["settings"])
                private = broker_settings(read_pin(settings, packet["settingsSha256"].lower()), broker_nonce)
                fd, staged = tempfile.mkstemp(dir=settings.parent, prefix=".broker-settings-")
                try:
                    with os.fdopen(fd, "w", encoding="utf-8", newline="\n") as stream:
                        json.dump(private, stream)
                        stream.flush()
                        os.fsync(stream.fileno())
                    require(file_sha(settings) == packet["settingsSha256"].lower(), "Private settings changed")
                    os.replace(staged, settings)
                finally:
                    Path(staged).unlink(missing_ok=True)
                require(not runtime_processes(), "External SteamVR runtime appeared during nonce provisioning")
            monitor_handle, monitor_pid = win.launch(job, argv, runtime)
            boot_deadline = time.monotonic() + 35
            while True:
                check_active()
                original = private_roles(win, job, runtime)
                log_path = Path(packet["logDirectory"]) / "vrserver.txt"
                if original and log_path.is_file():
                    require(original["monitor"]["pid"] == monitor_pid, "Monitor identity changed")
                    checked = inventory(packet, original)
                    if checked:
                        break
                require(time.monotonic() < boot_deadline, "Private server admission deadline exceeded")
                time.sleep(.25)
            # Rehash expensive inputs before the final original-server audit.
            static_inputs(packet, fresh=False, association=broker_nonce is not None)
            require(manifest_files(player.parent) == package["player"], "Actual player package changed")
            observed_settings = out / "runtime-settings-before-player.json"
            if broker_nonce is None:
                shutil.copyfile(packet["settings"], observed_settings)
            else:
                current_settings = json.loads(Path(packet["settings"]).read_bytes())
                require(secrets.compare_digest(current_settings["driver_unityvrtest"].get("brokerSessionNonce", ""),
                                               broker_nonce), "Private driver broker setting changed")
                write_json(observed_settings, without_broker_nonce(current_settings))
            original_final = private_roles(win, job, runtime)
            require(original_final == original, "Runtime changed during pre-player checks")
            open_process = c.WinDLL("kernel32", use_last_error=True).OpenProcess
            open_process.argtypes = (w.DWORD, w.BOOL, w.DWORD)
            open_process.restype = w.HANDLE
            for role in original.values():
                handle = open_process(0x101000, False, role["pid"])
                require(handle, "Cannot retain the original runtime handle")
                runtime_handles.append(handle)
                require(Path(win.query_image(handle)) == Path(role["image"]) and
                        win.query_creation_utc(handle) == role["creationUtc"] and
                        win.is_in_job(handle, job), "Original runtime handle identity changed")
            checked = inventory(packet, original)
            require(checked is not None, "Final pre-player log prefix could not be verified")
            audit, prefix = checked
            require(private_roles(win, job, runtime) == original, "Runtime changed after prefix verification")
            with (out / "server-prefix.log").open("xb") as stream:
                stream.write(prefix)
            write_json(out / "runtime-before.json", dict(
                observedUtc=utc(), inventory=audit, processes=original, runtimeArgv=argv, runtimeCwd=str(runtime),
                runtimeRootSeconds=RUNTIME_LIMIT, runtimeDrainSeconds=RUNTIME_DRAIN))
            write_json(out / "handoff.json", dict(nonce=nonce, player=str(player), appKey=app_key,
                                                 sceneProfile=scene["profile"], playerArgv=scene["playerArgv"],
                                                 admittedPrefixSha256=audit["logSha256"],
                                                 observedSettingsSha256=file_sha(observed_settings)))
            player_refusal = None
            try:
                if broker_nonce is None:
                    observed = run_player(original, runtime_handles, job, runtime, player, expected, out, scene)
                else:
                    with process_environment(dict(UGEVR_D3D12_ASSOCIATION=nonce, UGEVR_D3D12_COMPOUND="1",
                          UGEVR_D3D12_COMPOUND_NONCE=nonce, UGEVR_D3D12_TIMING_NONCE=nonce, UGEVR_D3D12_BROKER_NONCE=broker_nonce,
                          UGEVR_D3D12_BROKER_PID=str(original["server"]["pid"]),
                          UGEVR_D3D12_OBSERVER_ADAPTER=scene["association"]["adapterLuid"])):
                        observed = run_player(original, runtime_handles, job, runtime, player, expected, out, scene, broker_nonce)
            except PlayerRefusedAfterDrain as error:
                player_refusal = error
            require(private_roles(win, job, runtime) == original, "Runtime identity changed before shutdown")
            quit_handle, _ = win.launch(job, [argv[0], "vrmonitor://quit"], runtime)
            win.CloseHandle(quit_handle)
            while win.WaitForSingleObject(monitor_handle, 0) == 258:
                check_active()
                require(time.monotonic() < deadline, "Owned monitor shutdown missed deadline")
                time.sleep(.10)
            require(win.WaitForSingleObject(monitor_handle, 0) == 0, "Original monitor exit not observed")
            runtime_drain_deadline = time.monotonic() + RUNTIME_DRAIN
            while True:
                check_active()
                final = win.accounting(job)
                if final["active"] == 0 and not final["pids"]:
                    break
                require(time.monotonic() < runtime_drain_deadline, "Runtime did not naturally drain")
                time.sleep(.10)
            code = w.DWORD()
            win._check(bool(win.GetExitCodeProcess(monitor_handle, c.byref(code))))
            write_json(out / "runtime-job.json", dict(
                schema="ugevr.job_phase_receipt.v1", argv=argv, cwd=str(runtime),
                started_at=created, finished_at=utc(), root_pid=monitor_pid, root_image=argv[0],
                root_created_utc=original["monitor"]["creationUtc"], root_in_private_job=True,
                exit_code=code.value, timeout_seconds=RUNTIME_LIMIT, drain_grace_seconds=RUNTIME_DRAIN,
                clean_pass=code.value == 0, timed_out=False, terminated_on_timeout=False,
                terminated_stragglers=False, drained_cleanly=True, job_final=final))
            samples = []
            for _ in range(2):
                time.sleep(.25)
                samples.append(dict(observedUtc=utc(), owned=win.accounting(job)["pids"],
                                    runtimeOrServices=runtime_processes()))
            write_json(out / "runtime-after.json", {"samples": samples})
            require(code.value == 0 and all(not row["owned"] and not row["runtimeOrServices"] for row in samples),
                    "Private runtime did not exit cleanly")
            static_inputs(packet, fresh=False, association=broker_nonce is not None)
            complete, final_stream = inventory(packet, original, completed=True)
            require(final_stream.startswith(prefix), "Original admitted log prefix changed")
            if player_refusal is not None:
                write_json(out / "runtime-after-player-refusal.json", dict(
                    failure=str(player_refusal), finalInventory=complete, gracefulExit=True))
                raise player_refusal
            exact = f"AppInfoManager.ProcessConnected BEGIN {observed['pid']} {player} 1 {app_key}".encode()
            require(final_stream.count(exact) == 1 and exact not in prefix, "Unexpected fixture AppKey or path")
            if broker_nonce is not None:
                roles = dict(zip(original, runtime_handles))
                code = w.DWORD()
                require(win.WaitForSingleObject(roles["compositor"], 0) == 0 and
                        win.GetExitCodeProcess(roles["compositor"], c.byref(code)) and code.value == 0,
                        "Original compositor did not exit zero")
                identities = observed["association"]
                write_json(out / "association-terminal.json", dict(
                    broker=identities["broker"], compositor=identities["compositor"],
                    sceneShutdown=True, observerShutdown=True, compositorExit=code.value,
                    sentinelPresentSha256=file_sha(out / "sentinel-present.json")))
            # Independent review must attest installed Steam files before constructing the final route receipt.
            write_json(out / "runtime-observations.json", dict(
                nonce=nonce, appKey=app_key, player=observed, finalInventory=complete,
                originalSteamUntouched=None))
            if broker_nonce is not None:
                proof = dict(
                    brokerNonceSha256=hashlib.sha256(bytes.fromhex(broker_nonce)).hexdigest(),
                    observer=identities["observer"], broker=identities["broker"],
                    observerExeSha256=scene["association"]["sha256"], playerJob=file_sha(out / "player-job.json"),
                    runtimeJob=file_sha(out / "runtime-job.json"), runtimeAfter=file_sha(out / "runtime-after.json"),
                    observerModules=file_sha(out / "observer-module-observations.json"))
                pipeline = SRP_PROFILES.get(scene["profile"])
                if pipeline == "HDRP":
                    proof.update(sceneProfile=scene["profile"], pipelineReceipt=file_sha(out / "hdrp-pipeline.json"))
                write_json(out / "association-live.json", proof)
                evidence = (
                    "submit.json", "capture.json", "reference.json", "queue-copy.json", "association-handoff.json",
                    "binding.json", "present.json", "native-observer.bin", "sentinel-association-handoff.json",
                    "sentinel-binding.json", "sentinel-present.json", "sentinel-native-observer.bin",
                    "sentinel-1.json", "sentinel-2.json", "sentinel-3.json", "sentinel-4.json",
                    "association-terminal.json", "association-live.json", "player-job.json", "runtime-job.json",
                    "runtime-after.json", "player-module-observations.json", "observer-module-observations.json",
                )
                if scene["profile"] in IL2CPP_D3D12_PROFILES:
                    evidence += ("package.json",)
                if pipeline is not None:
                    evidence += (f"{pipeline.lower()}-pipeline.json",)
                write_json(out / "association-replay-inputs.json", {name: file_sha(out / name) for name in evidence})
        except PlayerRefusedAfterDrain:
            raise
        except BaseException as error:
            hold_owned_jobs(out, error, [("runtime", win, job)])
            raise
        finally:
            for handle in runtime_handles:
                win.CloseHandle(handle)
            if monitor_handle:
                win.CloseHandle(monitor_handle)
            win.CloseHandle(job)



D3D12_SCENE = ("D3D12OpenVRFixture.exe", "-force-d3d12", "-ugevr-d3d12-openvr-scene",
               "D3D12OpenVRFixture_Data/Plugins/x86_64/UgevrUnityD3D12.dll")
URP_D3D12_PROFILES = {"mono-d3d12-urp", "il2cpp-d3d12-urp"}
SRP_PROFILES = {**dict.fromkeys(URP_D3D12_PROFILES, "URP"),
                "mono-d3d12-hdrp": "HDRP", "il2cpp-d3d12-hdrp": "HDRP"}
IL2CPP_D3D12_PROFILES = {"il2cpp-d3d12", "il2cpp-d3d12-urp", "il2cpp-d3d12-hdrp"}
D3D12_SCENE_PROFILES = {"mono-d3d12", *IL2CPP_D3D12_PROFILES, *SRP_PROFILES}
D3D12_BUILD_METHODS = {
    "il2cpp-d3d12": "BuildFixture.BuildIl2Cpp",
    "mono-d3d12-urp": "BuildFixture.BuildUrp",
    "il2cpp-d3d12-urp": "BuildFixture.BuildIl2CppUrp",
    "mono-d3d12-hdrp": "BuildFixture.BuildHdrp",
    "il2cpp-d3d12-hdrp": "BuildFixture.BuildIl2CppHdrp",
}
SCENE_PROFILES = {
    "il2cpp-d3d11": ("Il2CppOpenVr.exe", "-force-d3d11", "-ugevr-il2cpp-openvr",
                     "Il2CppOpenVr_Data/Plugins/x86_64/UnityVRRenderBridge.dll"),
    **dict.fromkeys(D3D12_SCENE_PROFILES, D3D12_SCENE),
}


def validate_observer(profile, association, inputs):
    observer = association["observer"]
    original = inputs.get("offlineObserver")
    if "buildObserver" in association:
        # An independently pinned URP activation can rebind the standalone observer
        # while retaining and rechecking the observer recorded by the original build.
        require(profile in URP_D3D12_PROFILES and original is not None and
                association["buildObserver"] == original and observer != original,
                "Observer rebind does not identify the original URP build observer")
        original_exe = exact_x(original["path"])
        require(original_exe.name == "ObserverHandoff.exe" and file_sha(original_exe) == original["sha256"],
                "Original URP build observer changed")
    else:
        require(original == observer, "Association requires the original observer pin")

    exe = exact_x(observer["path"])
    require(exe.name == "ObserverHandoff.exe" and file_sha(exe) == observer["sha256"],
            "Approved observer executable changed")
    return exe


def validate_scene(packet, runtime, launch, player, out, manifest):
    profile = launch["sceneProfile"]
    require(profile in SCENE_PROFILES, "Unsupported single Scene fixture")
    executable, graphics, flag, bridge = SCENE_PROFILES[profile]
    nonce = launch["nonce"]
    app_key = "system.generated." + executable.lower()
    argv = [str(player), graphics, "-screen-fullscreen", "0", "-screen-width", "640",
            "-screen-height", "480", "-logFile", str(out / "player.log"),
            flag, "-ugevr-openvr-nonce", nonce]
    require(player.name == executable and packet["fixtureExecutableName"] == executable and
            packet["fixtureAppKey"] == launch["appKey"] == app_key and
            re.fullmatch(r"[a-f0-9]{32}", nonce) and launch["playerArgv"] == argv,
            "Scene executable, AppKey, nonce or literal argv changed")
    client = packet["checkedCore"]["client"]
    client_path = exact_x(client["path"])
    require(client_path == runtime / "bin/vrclient_x64.dll", "Unexpected OpenVR runtime client")
    bridge_path = exact_x(player.parent / bridge)
    if profile == "il2cpp-d3d11":
        api_name = "Il2CppOpenVr_Data/Plugins/x86_64/openvr_api.dll"
        api_path = exact_x(player.parent / api_name)
        api_digest = manifest[api_name]
    else:
        runtime_api = launch["runtimeApi"]
        require(runtime_api == packet.get("proposedSceneApi"), "Scene API and runtime packet differ")
        api_path = exact_x(runtime_api["path"])
        api_digest = runtime_api["sha256"]
        require(api_path == runtime / "bin/win64/openvr_api.dll" and
                not any(Path(name).name.lower() == "openvr_api.dll" for name in manifest),
                "Expected only the absolute approved OpenVR Scene API")
    expected = {"openvr_api.dll": (api_path, api_digest),
                bridge_path.name.lower(): (bridge_path, manifest[bridge]),
                "vrclient_x64.dll": (client_path, client["sha256"].lower())}
    if profile in IL2CPP_D3D12_PROFILES:
        from diagnostics.Unity6OpenVRFixture.verify_association import IL2CPP_PAYLOAD, valid_hex
        require("association" in launch and all(valid_hex(manifest.get(name), 64) for name in IL2CPP_PAYLOAD),
                "IL2CPP D3D12 requires independent association and a sealed AOT payload")
        expected["gameassembly.dll"] = (exact_x(player.parent / IL2CPP_PAYLOAD[0]), manifest[IL2CPP_PAYLOAD[0]])
    elif profile in D3D12_SCENE_PROFILES:
        require(not any(Path(name).name.casefold() == "gameassembly.dll" for name in manifest),
                "An IL2CPP player cannot use the Mono Scene profile")
    if profile in SRP_PROFILES:
        require("association" in launch, f"{SRP_PROFILES[profile]} D3D12 requires independent association")
    for path, digest in expected.values():
        require(file_sha(path) == digest, f"Approved Scene module changed: {path}")
    scene = dict(profile=profile, nonce=nonce, appKey=app_key, playerArgv=argv)
    if "association" in launch:
        from diagnostics.Unity6OpenVRFixture import background_controller, observer_handoff
        from diagnostics.Unity6OpenVRFixture.verify_association import valid_hex
        association = launch["association"]
        observer = association["observer"]
        inputs = read_pin(exact_x(launch["buildInputs"]), launch["buildInputsSha256"])
        require(profile in D3D12_SCENE_PROFILES and
                valid_hex(association["adapterLuid"], 16) and
                file_sha(Path(background_controller.__file__)) == association["controllerSha256"] and
                file_sha(Path(observer_handoff.__file__)) == association["handoffSha256"],
                "Association sources or adapter changed")
        exe = validate_observer(profile, association, inputs)
        if profile in D3D12_BUILD_METHODS:
            backend = "IL2CPP" if profile in IL2CPP_D3D12_PROFILES else "Mono"
            require(inputs.get("scriptingBackend") == backend and
                    inputs.get("executeMethod") == D3D12_BUILD_METHODS[profile],
                    "Scene requires the explicit AOT stage or SRP stage and build method")
        expected_pipeline = SRP_PROFILES.get(profile, "Built-in")
        require(inputs.get("pipeline", "Built-in") == expected_pipeline, "Scene stage pipeline changed")
        projection = read_pin(exact_x(association["projection"]), association["projectionSha256"])
        require(type(projection) is dict and set(projection) == {"width", "height", "formats", "projected"},
                "Expected independent projection without a present supplied by Scene")
        scene["association"] = dict(exe=exe, sha256=observer["sha256"], adapterLuid=association["adapterLuid"],
                                    projection=projection)
    else:
        require(not any(name in os.environ for name in ("UGEVR_D3D12_ASSOCIATION", "UGEVR_D3D12_BROKER_NONCE",
                                                        "UGEVR_D3D12_BROKER_PID")), "Ambient association inputs")
    return scene, expected


def validate_build(launch, build_packet, build, package, player):
    editor = build_packet["editor"]
    # Legacy Scene packets name the project as the original editor working directory.
    project = exact_x(build_packet.get("project") or editor["cwd"])
    inputs = exact_x(launch["buildInputs"])
    editor_log = exact_x(launch["editorLog"])
    require(player.parent == project / "Player" and inputs.parent == project and
            package["source"] == build_packet["source"] and
            file_sha(inputs) == package["inputs"] and file_sha(editor_log) == package["editorLog"] and
            editor["argv"][-2:] == ["-logFile", str(editor_log)],
            "Player package does not match the approved build-only packet")
    method = D3D12_BUILD_METHODS.get(launch.get("sceneProfile"))
    if method:
        argv = editor["argv"]
        require(all(argv.count(flag) == 1 for flag in ("-batchmode", "-nographics", "-executeMethod")) and
                argv[argv.index("-executeMethod") + 1:][:1] == [method],
                "Original editor command did not build the selected fixture in Null batch mode")
    drains = [editor[key] for key in ("naturalDrainSeconds", "drainSeconds") if key in editor]
    final = build["job_final"]
    require(drains and all(seconds == 630 for seconds in drains) and
            build["schema"] == "ugevr.job_phase_receipt.v1" and build["argv"] == editor["argv"] and
            build["root_image"] == editor["argv"][0] and build["cwd"] == editor["cwd"] == str(project) and
            build["timeout_seconds"] == editor["rootSeconds"] == 1800 and
            build["drain_grace_seconds"] == 630 and
            type(build["exit_code"]) is int and build["exit_code"] == 0 and
            type(build["root_pid"]) is int and build["root_pid"] > 0 and
            all(build[key] is True for key in ("root_in_private_job", "drained_cleanly", "clean_pass")) and
            all(build[key] is False for key in ("timed_out", "terminated_on_timeout", "terminated_stragglers")) and
            set(final) == {"active", "total", "terminated", "pids"} and
            all(type(final[key]) is int for key in ("active", "total", "terminated")) and
            final["active"] == final["terminated"] == 0 and final["total"] > 0 and final["pids"] == [] and
            datetime.fromisoformat(build["started_at"]) < datetime.fromisoformat(build["finished_at"]),
            "Sealed build Job was not a natural completion of the approved exact editor command")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--packet", type=Path, required=True)
    parser.add_argument("--packet-sha256", required=True)
    parser.add_argument("--activation", type=Path)
    parser.add_argument("--activation-sha256")
    options = parser.parse_args()
    packet = read_pin(exact_x(options.packet), options.packet_sha256)
    runtime, scope, _ = static_inputs(packet, fresh=True)
    if not options.activation:
        print(json.dumps({"offlineInputsVerified": True, "runtimeStarted": False, "scope": str(scope)}))
        return
    launch = read_pin(exact_x(options.activation), options.activation_sha256 or "")
    require(launch["runtimePacketSha256"] == options.packet_sha256 and
            launch["bootstrapSha256"] == file_sha(Path(__file__)) and
            launch["jobSha256"] == file_sha(Path(__file__).with_name("scene_job.py")),
            "Independent activation does not authorize these inputs")
    player = exact_x(launch["player"])
    require(player.parent.name == "Player" and file_sha(player) == launch["playerSha256"],
            "Player executable pin changed")
    package = read_pin(exact_x(launch["package"]), launch["packageSha256"])
    require(package["sourceDirty"] is False and manifest_files(player.parent) == package["player"],
            "Actual player package does not match its seal")
    out = Path(launch["evidence"])
    require(out.is_absolute() and out.name not in {".", ".."} and not out.exists() and
            out.parent == exact_x(out.parent), "Expected fresh X evidence directory")
    build_packet = read_pin(exact_x(launch["buildOnlyPacket"]), launch["buildOnlyPacketSha256"])
    scene, expected = validate_scene(packet, runtime, launch, player, out, package["player"])
    build_job = exact_x(launch["buildJob"])
    build = read_pin(build_job, launch["buildJobSha256"])
    validate_build(launch, build_packet, build, package, player)
    originals = {
        "package.json": (exact_x(launch["package"]), launch["packageSha256"]),
        "build-job.json": (build_job, launch["buildJobSha256"]),
    }
    for name in ("TEMP", "TMP"):
        require(exact_x(os.environ[name]).is_dir(), f"{name} must be an existing X directory")
    # Record signals without an asynchronous exception between a launch and its custody guard.
    for signum in (signal.SIGINT, signal.SIGBREAK):
        signal.signal(signum, note_interrupt)
    if launch["sceneProfile"] == "il2cpp-d3d11":
        if __package__:
            from .scene_finalize import admit_installation
        else:
            from scene_finalize import admit_installation
        originals["installed-steamvr-baseline.json"] = admit_installation(launch, packet, runtime)
    check_active()
    execute(packet, runtime, scope, out, player, package, originals, scene, expected)


if __name__ == "__main__":
    main()
