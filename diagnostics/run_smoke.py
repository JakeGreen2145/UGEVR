"""Worker for Invoke-SimulatedSmoke.ps1. Requires a disposable fixture and isolated SteamVR."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import time
from uuid import UUID
from zipfile import ZipFile
import yaml

if __package__:
    from . import hmd_profiles, smoke_saves
    from .smoke_evidence import STANDARD_SWITCHES, evidence_identity, game_components
    from .smoke_scenarios import (check_input_lifecycle, firewatch, outer_wilds, player_shutdown,
                                 require, verify_shutdown, verify_submissions)
    from .verify_firewatch_panel import check as check_panel
    from .verify_firewatch_continue import check_body_filter
    from .verify_simulated_launches import verify_restored_payload
else:
    import hmd_profiles, smoke_saves
    from smoke_evidence import STANDARD_SWITCHES, evidence_identity, game_components
    from smoke_scenarios import (check_input_lifecycle, firewatch, outer_wilds, player_shutdown,
                                 require, verify_shutdown, verify_submissions)
    from verify_firewatch_panel import check as check_panel
    from verify_firewatch_continue import check_body_filter
    from verify_simulated_launches import verify_restored_payload

ROOT = Path(__file__).resolve().parents[1]
PROBE = ROOT / "diagnostics/VRProbe/bin/Release/net10.0/VRProbe.exe"
ADAPTER = "BepInEx/plugins/UnityVRInjector/UnityVRInjector.dll"
FILES = ("BepInEx/config/BepInEx.cfg", ADAPTER, "UnityVRRenderBridge.dll")
GAMES = {"Firewatch": ("383870", "firewatch-observed-menu-v1", "1.25", 24, firewatch),
         "OuterWilds": ("753640", "outer-wilds-right-confirm-v1", "0.625", 42, outer_wilds)}


def hashes(paths):
    return {p: hashlib.sha256(p.read_bytes()).hexdigest() for p in paths}


def module_mvid(image):
    """Read CLI metadata from the exact hashed bytes without loading the assembly."""
    local = ROOT / ".local-tools/pwsh/pwsh.exe"
    command = """
        $ErrorActionPreference = 'Stop'
        $stream = [IO.MemoryStream]::new()
        [Console]::OpenStandardInput().CopyTo($stream)
        $stream.Position = 0
        $pe = [System.Reflection.PortableExecutable.PEReader]::new($stream)
        try {
            $metadata = [System.Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
            $metadata.GetGuid($metadata.GetModuleDefinition().Mvid).ToString('D')
        } finally { $pe.Dispose() }
    """
    try:
        result = subprocess.run([str(local) if local.is_file() else "pwsh", "-NoProfile", "-NonInteractive",
                                 "-Command", command], input=image, capture_output=True, check=True, timeout=10)
    except (OSError, subprocess.SubprocessError) as exc:
        raise ValueError("Cannot inspect packaged injector metadata with PowerShell 7") from exc
    return result.stdout.decode("ascii").strip()


def packaged_adapter(package, payload):
    image = (package / "payload" / ADAPTER).read_bytes()
    require(hashlib.sha256(image).hexdigest() == payload.get(ADAPTER), "Injector payload hash mismatch")
    value = module_mvid(image)
    identifier = UUID(value)
    require(value == str(identifier) and identifier.int != 0, "Invalid packaged injector module ID")
    return value


def package_identity(package, *, retain_manifest=None):
    manifest = (package/"distribution.yaml").read_bytes()
    record = yaml.safe_load(manifest)
    expected = {entry["path"]: entry["sha256"] for entry in record["files"]}
    require(len(expected) == len(record["files"]) and record["game_payload"] == "payload",
            "Duplicate package entry or unexpected game payload")
    expected["distribution.yaml"] = hashlib.sha256(manifest).hexdigest()
    actual = hashes(p for p in package.rglob("*") if p.is_file())
    require({p.relative_to(package).as_posix(): digest for p, digest in actual.items()} == expected,
            "Extracted distribution differs from manifest")
    payload = {name[8:]: digest for name, digest in expected.items() if name.startswith("payload/")}
    require(all(name in payload for name in FILES), "Missing injector payload")
    identity = dict(sourceRevision=record["source_revision"], sourceDirty=record["source_dirty"],
                    manifestSha256=expected["distribution.yaml"], payloadFiles=len(payload))
    archive = package.with_name(package.name+".zip")
    if archive.is_file():
        with archive.open("rb") as stream, ZipFile(stream) as bundle:
            files = [item for item in bundle.infolist() if not item.is_dir()]
            require(len(files) == len(expected) and
                    {item.filename: hashlib.sha256(bundle.read(item)).hexdigest() for item in files} == expected,
                    "Distribution ZIP differs from extracted package")
            stream.seek(0)
            identity["archiveSha256"] = hashlib.file_digest(stream, "sha256").hexdigest()
    if retain_manifest is not None:
        with retain_manifest.open("xb") as output:
            output.write(manifest)
    return identity, payload


def check_deployed_files(root, payload):
    for name, digest in payload.items():
        require(hashlib.sha256((root/name).read_bytes()).hexdigest() == digest,
                f"Live deployment differs from package at {name}")


def desktop_size(folder, resized):
    from PIL import Image
    labels = ["walk", "pause", "unpause"]
    if resized:
        labels.append("timed")
    sizes = set()
    for label in labels:
        with Image.open(folder/f"desktop-{label}.png") as window:
            sizes.add(window.size)
    require(len(sizes) == 1, "Desktop size changed between checkpoints")
    width, height = sizes.pop()
    require(not resized or (width, height) == (1280, 720), "Expected 1280x720 desktop")
    return f"{width}x{height}"


class Smoke:
    def __init__(self, game, base, package, store, pause_comparison=False, measure_timing=False,
                 resize_for_timing=False, test_tracking_loss=False, test_tracking_pause=False, test_tracking_f8=False,
                 test_tracking_disable=False, observe_outer_aa=False, hmd_profile=None, driver_admission=None):
        self.driver_admission = driver_admission
        self.launch_attempted = False
        self.hmd_profile = hmd_profile
        require(not observe_outer_aa or game == "OuterWilds", "Anti-aliasing observation requires Outer Wilds")
        self.observe_outer_aa = observe_outer_aa
        require(not test_tracking_disable or (test_tracking_pause and not test_tracking_f8),
                "Controller disable requires the long interruption without F8")
        self.test_tracking_disable = test_tracking_disable
        require(not test_tracking_f8 or test_tracking_pause, "F8 requires the long tracking interruption")
        self.test_tracking_f8 = test_tracking_f8
        require(not test_tracking_pause or (game == "Firewatch" and not test_tracking_loss),
                "Select tracking pause alone on Firewatch")
        self.test_tracking_pause = test_tracking_pause
        self.test_tracking_loss = test_tracking_loss or test_tracking_pause
        require(not resize_for_timing or (measure_timing and pause_comparison), "Resize requires pause comparison and timing")
        self.resize_for_timing = resize_for_timing
        self.measure_timing = measure_timing
        require(not pause_comparison or game == "Firewatch", "Pause comparison requires Firewatch")
        self.pause_comparison = pause_comparison
        self.game = game
        self.base = base
        self.folder = base / "session"
        self.root = base / game
        self.log = self.root / "test.log"
        self.package = package
        self.controller = package / "controller/UGEVR.Controller.exe"
        self.store = store
        self.app, self.preset, self.scale, self.delay, self.route = GAMES[game]
        self.details = {"scenario": game, "passed": False, "restored": False}
        self.probe_count = 0
        self.release_offset = None
        self.cleaning = False

    def check_cancel(self):
        if not self.cleaning and (self.base/"cancel-worker").exists():
            raise TimeoutError("Worker cancellation requested")

    def stage(self, name):
        self.check_cancel()
        self.details["stage"] = name
        try:
            pending = self.base/"worker-stage.tmp"
            pending.write_text(name, encoding="utf8")
            pending.replace(self.base/"worker-stage.txt")
        except OSError:
            if not self.cleaning:
                raise

    def command(self, *args, timeout=20):
        self.check_cancel()
        with (self.base/"worker.log").open("ab") as log:
            result = subprocess.run(list(map(str, args)), stdout=subprocess.PIPE, stderr=log,
                                    cwd=ROOT, timeout=timeout)
            log.write(result.stdout)
        require(result.returncode == 0, f"{Path(args[0]).name} exited {result.returncode}")
        return result.stdout.decode("utf-8-sig")

    def script(self, name, *args, timeout=35):
        self.stage(name)
        self.command("powershell.exe", "-NoProfile", "-File", ROOT/"scripts"/(name+".ps1"),
                     "-SessionDirectory", self.folder, *args, timeout=timeout)

    def ready(self):
        self.stage("focus")
        deadline = time.monotonic()+45
        previous = 0
        while time.monotonic() < deadline:
            self.check_cancel()
            time.sleep(1)
            try:
                status = yaml.safe_load((self.folder/"injector-status.yaml").read_bytes())
            except (FileNotFoundError, PermissionError):
                continue
            require(int(status["process_id"]) == self.pid, "Wrong status owner")
            count = int(status["submitted_pairs"])
            if count <= previous or not status["rendering_active"]:
                continue
            probe = json.loads(self.command(PROBE, timeout=6))
            if (probe.get("valid") and probe.get("serial") == "unityvr-diagnostic-simulated-hmd-001"
                    and probe.get("focusProcess") == probe.get("lastRenderer") == self.pid):
                if self.hmd_profile:
                    observed = hmd_profiles.game_probe(self.hmd_profile, self.details["package"]["manifestSha256"], probe)
                    require(self.details.setdefault("headset", observed) == observed, "Headset changed during gameplay")
                    self.details["evidenceIdentity"]["headset"] = observed
                self.probe_count += 1
                with (self.folder/f"probe-smoke-{self.probe_count}.json").open("x", encoding="utf8") as out:
                    json.dump(probe, out)
                if previous:
                    return
                previous = count
        raise TimeoutError("Expected advancing stereo frames and simulated focus")

    def desktop_mode(self, request, response):
        self.stage("desktop " + request)
        probe = self.root/"desktop-probe"
        (probe/request).touch(exist_ok=False)
        deadline = time.monotonic() + 10
        while time.monotonic() < deadline:
            self.check_cancel()
            if (probe/response).exists():
                mode = (probe/response).read_text()
                if mode:
                    original = (probe/"original").read_text()
                    self.details["desktopOriginal"] = original
                    self.details["desktop" + response.title()] = mode
                    require(mode == (original if request == "restore" else "1280x720 fullscreen=False"),
                            "Unexpected desktop mode")
                    return
            time.sleep(0.1)
        raise TimeoutError("Desktop mode timeout during " + request)

    def launch(self, payload):
        self.stage("fixture identity")
        components = game_components(self.root, self.game)
        args = ["launch", "--game-preset", self.preset, "--game-id", "steam:"+self.app,
                "--storage-root", self.store, "--wait-for-render", "true", "--exe", self.root/(self.game+".exe"),
                "--game-root", self.root, "--distribution-root", self.package/"payload",
                "--deployment-script", self.package/"scripts/Deploy-Session.ps1",
                "--session-dir", self.folder, "--steam-app-id", self.app, "--timeout-seconds", "120"]
        for path in FILES:
            args.extend(["--replace-path", path.replace("/", "\\")])
        for value in ["-force-d3d11", "-screen-fullscreen", "0", "-screen-width", "1280",
                      "-screen-height", "720", "-logFile", self.log]:
            args.extend(["--game-arg", value])
        self.stage("save isolation")
        self.details["saveIsolation"] = smoke_saves.account(self.game).verify(self.base.name)
        self.stage("driver admission")
        self.command("powershell.exe", "-NoProfile", "-File", ROOT/"scripts/SmokeDriverInventory.ps1",
                     "-Phase", "Check", "-RunDirectory", self.base, "-Headset", self.hmd_profile or "canted",
                     "-ExpectedHash", self.driver_admission)
        self.stage("launch")
        self.launch_attempted = True
        receipt = self.command(self.controller, *args, timeout=155)
        (self.folder/"receipt.yaml").write_text(receipt, encoding="utf8")
        record = yaml.safe_load(receipt)
        require(record["state"] == "active" and str(record["render_scale"]) == self.scale
                and record["render_scale_source"] == "personal", "Unexpected session or profile")
        self.pid = int(record["process_id"])
        require(Path(record["executable"]) == self.root/(self.game+".exe"), "Unexpected game executable")
        check_deployed_files(self.root, payload)
        self.details["livePayloadVerified"] = True
        self.details["deployedComponents"] = dict(
            runId=record["run_id"], processId=self.pid, processStartUtcTicks=int(record["process_start_utc_ticks"]),
            manifestSha256=self.details["package"]["manifestSha256"],
            playerSha256=components[self.game + ".exe"], injectorSha256=payload[ADAPTER],
            renderBridgeSha256=payload["UnityVRRenderBridge.dll"])
        options = {name: getattr(self, name) for name in STANDARD_SWITCHES}
        if self.hmd_profile:
            options["hmdProfile"] = self.hmd_profile
        if self.observe_outer_aa:
            options["observe_outer_aa"] = True
            self.details["observeOuterAA"] = True
        self.details["evidenceIdentity"] = evidence_identity(
            self.game, components, self.details["package"], record, options)
        self.ready()
        time.sleep(self.delay)
        self.ready()
        self.details["metrics"] = self.route(self)
        if self.measure_timing:
            self.ready()
            self.script("Measure-SimulatedTiming", "-Checkpoint", self.checkpoint, "-EyeTimingLog", self.log)
            if self.resize_for_timing:
                self.script("Save-SimulatedDesktop", "-Checkpoint", "timed")

    @property
    def checkpoint(self):
        return "walk" if self.game == "Firewatch" else "camp"

    def audit_timing(self):
        if __package__:
            from .smoke_timing import measure
        else:
            from smoke_timing import measure
        self.stage("timing audit")
        # Retain only the wall samples needed for replay after the disposable copy is removed.
        with self.log.open(encoding="utf8", errors="replace") as source, (
                self.folder/"pair-wall.txt").open("x", encoding="utf8") as target:
            for line in source:
                if "PAIR_WALL " in line:
                    target.write(line)
        timing = measure(self.folder, self.pid, self.checkpoint)
        self.details["metrics"]["timing"] = timing
        require(timing["valid"], "Invalid timing data, see timing report")

    def stop(self, baseline):
        if (self.folder/"session.yaml").exists():
            receipt = self.command(self.controller, "stop", "--session-dir", self.folder,
                                   "--timeout-seconds", "80", timeout=100)
            (self.folder/"stop.txt").write_text(receipt, encoding="utf8")
            record = yaml.safe_load(receipt)
            require(record["state"] == "stopped" and record["process_alive"] == "false"
                    and record["deployment_restored"] == record["cleanup_complete"] == "true",
                    "Controller shutdown incomplete")
        else:
            raise RuntimeError("Missing session ownership receipt")
        require(hashes(baseline) == baseline, "Deployment hash mismatch")
        self.details["restored"] = True

    def run(self):
        started = time.monotonic()
        try:
            self.stage("preflight")
            require(self.base.parent == ROOT/"evidence" and self.base.name.startswith("smoke-")
                    and not self.folder.exists() and not self.root.is_symlink()
                    and not self.root.is_junction(), "Expected fresh staged fixture")
            settings = json.loads((Path(os.environ["VR_CONFIG_PATH"])/"steamvr.vrsettings").read_bytes())
            require(settings["steamvr"]["forcedDriver"] == "unityvrtest"
                    and settings["driver_unityvrtest"]["simulateHands"], "Simulator required")
            driver = settings["driver_unityvrtest"]
            slot = hmd_profiles.IDS.index(self.hmd_profile)+1 if self.hmd_profile else 0
            require(driver.get("profileSlot", 0) == slot and driver.get("observedLayout") is True
                    and driver.get("cantedEyes") is (not slot), "Unexpected smoke headset settings")
            self.details["package"], payload = package_identity(
                self.package, retain_manifest=self.base / "distribution.yaml")
            baseline = hashes(self.root / p for p in FILES)
            config = self.root/"BepInEx/config/dev.codex.unityvrinjector.cfg"
            with config.open("x") as stream:
                if self.game == "OuterWilds":
                    stream.write("[Compatibility]\nOuterWildsDestroyedCloudGuard = true\n")
                    if self.hmd_profile:
                        stream.write("OuterWildsOrderedCloudShutdown = true\n")
                    if self.observe_outer_aa:
                        stream.write("OuterWildsSeparateTaaHistory = true\n")
                stream.write("[Diagnostics]\nCaptureImages = true\nCaptureBeforeUi = true\n")
                if self.game == "OuterWilds":
                    stream.write("CaptureEyeHierarchy = true\n")
                if self.measure_timing:
                    stream.write("MeasureEyeGpuTime = true\n")
                if self.pause_comparison:
                    stream.write("CaptureUncroppedUi = true\n")
                if self.game == "Firewatch":
                    stream.write("[Input]\nCaptureRewiredActionReadback = true\n")
            active = self.base/"worker-active"
            active.touch(exist_ok=False)
            try:
                self.launch(payload)
            finally:
                stage = self.details["stage"]
                self.cleaning = True
                try:
                    if self.resize_for_timing and (self.root/"desktop-probe/resize").exists():
                        self.desktop_mode("restore", "restored")
                finally:
                    self.stage("controller stop")
                    if self.launch_attempted or self.folder.exists():
                        self.stop(baseline)
                    else:
                        require(not self.folder.exists() and hashes(baseline) == baseline, "Unexpected deployment")
                        self.details["restored"] = True
                    active.unlink()
                    self.cleaning = False
                    self.details["stage"] = stage
            self.stage("deployment audit")
            launch = yaml.safe_load((self.folder/"receipt.yaml").read_bytes())
            verify_restored_payload(self.folder, launch, payload)
            self.stage("adapter identity audit")
            adapter = packaged_adapter(self.package, payload)
            self.stage("player shutdown audit")
            with self.log.open(encoding="utf8", errors="replace") as player:
                self.details["playerShutdown"] = player_shutdown(player, self.game)
            verify_shutdown(self.details["playerShutdown"], self.game, ordered=bool(self.hmd_profile))
            self.stage("input release audit")
            if self.release_offset is not None:
                with self.log.open("rb") as source, (self.folder/"release-readback.txt").open("xb") as target:
                    source.seek(self.release_offset)
                    for line in source:
                        if b"REWIRED_DIAGNOSTIC profile=" in line or b"REWIRED_READBACK samples=" in line:
                            target.write(line)
            with self.log.open(encoding="utf8", errors="replace") as source, (
                    self.folder/"input-lifecycle.txt").open("x", encoding="utf8") as target:
                for line in source:
                    if any(key in line for key in ("INPUT_DIAGNOSTIC profile=", "REWIRED_DIAGNOSTIC profile=",
                                                   "CAMERA selected=", "TRACKING_WAIT revision=", "EYE_BODY_FILTER ")):
                        target.write(line)
            self.details["metrics"].update(check_input_lifecycle(self.folder, self.game, self.pid,
                                                                expected_adapter=adapter,
                                                                tracking_loss=self.test_tracking_loss,
                                                                tracking_pause=self.test_tracking_pause,
                                                                tracking_f8=self.test_tracking_f8,
                                                                tracking_disable=self.test_tracking_disable))
            self.stage("submission audit")
            self.details["metrics"].update(verify_submissions(self.folder, self.game, self.pause_comparison,
                                                              tracking_loss=self.test_tracking_loss,
                                                              observe_aa=self.observe_outer_aa,
                                                              headset=self.details.get("headset")))
            if self.game == "Firewatch":
                self.details["metrics"]["bodyFilterRestorations"] = check_body_filter(
                    self.folder, (self.folder/"input-lifecycle.txt").read_text(encoding="utf8"))
            if self.measure_timing:
                self.audit_timing()
            if self.pause_comparison:
                self.stage("pause comparison")
                panel = check_panel(self.folder)
                self.details["metrics"]["desktopSize"] = desktop_size(self.folder, self.resize_for_timing)
                (self.base/"panel.json").write_text(json.dumps(panel), encoding="utf8")
                self.details["metrics"]["maxCoverageDelta"] = panel["maxCoverageDelta"]
                self.details["metrics"]["reticlePixels"] = panel["reticlePixels"]
            self.details.update(passed=True, stage="done")
        except Exception as exc:
            self.details["failure"] = str(exc)[:400]
        self.details["elapsedMs"] = round((time.monotonic()-started)*1000)
        (self.base/"result.json").write_text(json.dumps(self.details), encoding="utf8")
        return self.details["passed"]


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("game", choices=GAMES)
    parser.add_argument("--driver-admission", required=True)
    parser.add_argument("--hmd-profile", choices=hmd_profiles.IDS)
    parser.add_argument("--pause-comparison", action="store_true")
    parser.add_argument("--measure-timing", action="store_true")
    parser.add_argument("--observe-outer-aa", action="store_true")
    parser.add_argument("--resize-for-timing", action="store_true")
    parser.add_argument("--test-tracking-loss", action="store_true")
    parser.add_argument("--test-tracking-pause", action="store_true")
    parser.add_argument("--test-tracking-f8", action="store_true")
    parser.add_argument("--test-tracking-disable", action="store_true")
    for key in ("base", "package", "store"):
        parser.add_argument(key, type=Path)
    raise SystemExit(0 if Smoke(**vars(parser.parse_args())).run() else 1)
