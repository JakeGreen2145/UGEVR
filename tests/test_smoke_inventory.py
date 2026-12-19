"""Synthetic receipts and process objects only. Never start or query SteamVR."""
import json
import os
from pathlib import Path
import shutil
import subprocess
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

from diagnostics.run_smoke import Smoke
from diagnostics.smoke_inventory import driver_isolation


ROOT = Path(__file__).resolve().parents[1]
PREFIX = "Fri Dec 18 2026 22:09:47.967 [Info] - "


def write(path, obj):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(obj if isinstance(obj, str) else json.dumps(obj), encoding="utf8")


class InventoryFixture:
    def __init__(self, repo, kind="smoke", profile="quest3", index=1, game="Firewatch"):
        self.repo = repo
        self.root = repo/"evidence"
        self.session = self.root/f"openvr-{index:032x}"
        self.folder = self.session if kind == "openvr" else self.root/f"{kind}-{index:032x}"
        self.run = self.folder.name
        self.profile = profile
        self.log = self.session/"logs/vrserver.txt"
        self.runtime = repo/"runtime"
        self.script = repo/"scripts/SmokeDriverInventory.ps1"
        for name in ("scripts/SmokeDriverInventory.ps1", "scripts/Assert-SteamVRDriverInventory.ps1",
                     "scripts/IsolatedSteamVRDriverSettings.ps1", "diagnostics/test-hmd-driver/profiles.json",
                     "diagnostics/RecenterPanelValidation/SimulatorPreflight.ps1",
                     "diagnostics/RecenterPanelValidation/StableSettings.ps1",
                     "diagnostics/smoke_inventory.py", "diagnostics/support_bundle.py", "diagnostics/smoke_evidence.py"):
            (repo/name).parent.mkdir(parents=True, exist_ok=True)
            shutil.copy(ROOT/name, repo/name)
        config = self.session/"config"
        driver = repo/"diagnostics/test-hmd-driver/driver"
        dll = driver/"bin/win64/driver_unityvrtest.dll"
        write(dll, "fixture")
        write(self.runtime/"drivers/null/driver.vrdrivermanifest", dict(name="null"))
        write(self.session/"openvrpaths.vrpath", dict(jsonid="vrpathreg", version=1, runtime=[str(self.runtime)],
              external_drivers=[str(driver)], config=[str(config)], log=[str(self.log.parent)]))
        test = dict(enable=True, simulateHands=kind != "unity-stack", observedLayout=kind == "smoke",
                    cantedEyes=profile == "canted")
        if profile != "canted":
            test["profileSlot"] = ["quest3", "quest2", "quest3s", "index", "frame"].index(profile)+1
        settings = dict(steamvr=dict(forcedDriver="unityvrtest", requireHmd=True, neverKillProcesses=True,
                                    activateMultipleDrivers=False), driver_unityvrtest=test, driver_null=dict(enable=False))
        write(self.session/"bootstrap-settings.json", settings)
        write(config/"steamvr.vrsettings", settings)
        write(self.folder/"start.log", f"Isolated OpenVR settings for this shell and its children in {self.session}\n"
              "Started isolated monitor PID 99 with SteamVR thread watchdogs suppressed for this test.\n")
        write(self.folder/"shutdown.json", dict(GracefulExit=True, RecoveredMonitor=False, ServerLog=str(self.log)))
        self.initial = "".join(PREFIX + line + "\n" for line in [
            f"vrserver 2.19.7 startup with PID=88, config={config}, runtime={self.runtime}, arch=win64",
            "Driver 'unityvrtest' started activation of tracked device with serial number 'unityvr-diagnostic-simulated-hmd-001'",
            f"Loaded server driver unityvrtest (IServerTrackedDeviceProvider_004) from {dll}",
            "Active HMD set to unityvrtest.unityvr-diagnostic-simulated-hmd-001",
            "New Connect message from vrmonitor.exe (VRApplication_VRMonitor) (Args: ) 99"])
        write(self.log, self.initial)
        exe = self.folder/game/(game+".exe")
        self.scene = PREFIX+f"New Connect message from {exe} (VRApplication_Scene) (Args: -force-d3d11) 101 \n"
        self.exit = PREFIX+"[vrserver] Graceful exit\n"
        launch = dict(run_id="example", process_id="101", executable=str(exe), process_start_utc_ticks="123",
                      executable_sha256="d"*64, owned_process="true", state="active")
        write(self.folder/"session/receipt.yaml", launch)
        write(self.folder/"session/injector-status.yaml", dict(run_id="example", process_id=101))
        write(self.folder/"session/stop.txt", dict(launch, state="stopped", process_alive="false", last_error="",
                                                  deployment_restored="true", cleanup_complete="true"))
        write(self.folder/"probe.json", {})
        headset = dict(profile=profile, fingerprint="d"*64, package="e"*64)
        self.report = dict(runtimeStopped=True, scenario=game, worker={})
        if profile != "canted":
            self.report.update(hmdProfile=profile, worker=dict(headset=headset, evidenceIdentity=dict(headset=headset),
                               package=dict(manifestSha256=headset["package"])))
        write(self.folder/"report.json", self.report)

    def phase(self, phase, digest="unused", boot=None):
        command = r"""
        $ErrorActionPreference='Stop'
        function Get-Process($Name,$ErrorAction) {
            $ids=@{vrserver=88;vrmonitor=99;vrcompositor=77}
            [pscustomobject]@{Id=$ids[$Name];StartTime=[datetime]'2099-01-01'
                Path=(Join-Path $env:VR_OVERRIDE "bin\win64\$Name.exe")}
        }
        $options=@{}
        if ($env:MOCK_BOOT) {
            . "$env:RUN_FOLDER/../../diagnostics/RecenterPanelValidation/SimulatorPreflight.ps1"
            $policy=Get-PanelSimulatorConfig (Split-Path (Split-Path $env:RUN_FOLDER)) @{
                Paths=$env:VR_PATHREG_OVERRIDE;Config=$env:VR_CONFIG_PATH;Logs=$env:VR_LOG_PATH;Runtime=$env:VR_OVERRIDE
            }
            $ticks=([datetime]'2099-01-01').ToUniversalTime().Ticks
            $core=@(@{ProcessName='vrserver';Id=88;Ticks=$ticks},@{ProcessName='vrcompositor';Id=77;Ticks=$ticks})
            if ($env:MOCK_BOOT -eq 'partial') { $core=@() }
            [AppDomain]::CurrentDomain.SetData('fixture',@{Policy=$policy;Core=$core;MonitorId=99;MonitorTicks=$ticks})
            $options.RefusalBoot=@{Key='fixture'}
        }
        & $env:CHECKER -RunDirectory $env:RUN_FOLDER -Phase $env:PHASE -Headset $env:HEADSET -ExpectedHash $env:DIGEST @options |
            ConvertTo-Json -Depth 6 -Compress
        """
        env = dict(os.environ, CHECKER=str(self.script), RUN_FOLDER=str(self.folder), PHASE=phase, MOCK_BOOT=boot or "",
                   HEADSET=self.profile, DIGEST=digest, VR_PATHREG_OVERRIDE=str(self.session/"openvrpaths.vrpath"),
                   VR_OVERRIDE=str(self.runtime), VR_CONFIG_PATH=str(self.session/"config"), VR_LOG_PATH=str(self.log.parent))
        result = subprocess.run(["powershell.exe", "-NoProfile", "-Command", command], env=env,
                                capture_output=True, timeout=15)
        if result.returncode:
            raise ValueError(result.stderr.decode(errors="replace"))
        return json.loads(result.stdout) if result.stdout.strip() else None

    def complete(self):
        self.report["inventoryRequired"] = True
        digest = self.phase("Admit")
        self.phase("Check", digest)
        write(self.log, self.initial+self.scene+self.exit)
        self.report.update(self.phase("Complete", digest))
        write(self.folder/"report.json", self.report)
        return self.report["driverIsolation"]


@unittest.skipUnless(os.name == "nt", "Windows PowerShell fixtures")
class SmokeInventory(unittest.TestCase):
    def setUp(self):
        tmp = TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.repo = Path(tmp.name)

    def test_complete_and_replay(self):
        f = InventoryFixture(self.repo)
        self.assertIsNone(driver_isolation(f.root, f.run, f.profile))
        proof = f.complete()
        self.assertEqual(driver_isolation(f.root, f.run, f.profile), proof)
        self.assertEqual(proof["server_pid"], 88)
        stripped = dict(f.report)
        del stripped["driverIsolation"], stripped["inventorySha256"], stripped["inventoryRequired"]
        write(f.folder/"report.json", stripped)
        with self.assertRaisesRegex(ValueError, "Missing required"):
            driver_isolation(f.root, f.run, f.profile)
        write(f.folder/"report.json", f.report)
        write(f.log, f.initial+f.scene+f.exit+"\n")
        with self.assertRaises(ValueError):
            driver_isolation(f.root, f.run, f.profile)

    def test_each_current_marker_prevents_historical_fallback(self):
        f = InventoryFixture(self.repo)
        for key in ("inventoryRequired", "inventoryFailure", "driverIsolation", "inventorySha256"):
            with self.subTest(key=key):
                write(f.folder/"report.json", {**f.report, key: None})
                with self.assertRaisesRegex(ValueError, "Missing required"):
                    driver_isolation(f.root, f.run, f.profile)
        write(f.folder/"report.json", f.report)
        for name in ("driver-admission.json", "driver-check.json", "steamvr-inventory.json"):
            with self.subTest(name=name):
                write(f.folder/name, {})
                with self.assertRaisesRegex(ValueError, "Missing required"):
                    driver_isolation(f.root, f.run, f.profile)
                (f.folder/name).unlink()
        self.assertIsNone(driver_isolation(f.root, f.run, f.profile))

    def test_worker_refusal_prevents_controller_launch(self):
        worker = Smoke("Firewatch", self.repo, self.repo, self.repo, driver_admission="a"*64)
        with (patch("diagnostics.run_smoke.game_components"), patch("diagnostics.run_smoke.smoke_saves.account"),
              patch.object(worker, "command", side_effect=ValueError("refused")) as command):
            with self.assertRaisesRegex(ValueError, "refused"):
                worker.launch({})
            command.assert_called_once()
            self.assertIn("Check", command.call_args.args)
            self.assertFalse(worker.launch_attempted)

    def test_before_stop_rechecks_without_moving_the_player_boundary(self):
        f = InventoryFixture(self.repo)
        with self.assertRaisesRegex(ValueError, "Unpinned boot"):
            f.phase("Admit", boot="partial")
        digest = f.phase("Admit", boot="original")
        with self.assertRaises(ValueError):
            f.phase("BeforeStop", digest)
        f.phase("Check", digest)
        checkpoint = (f.folder/"driver-check.json").read_bytes()
        write(f.log, f.initial+f.scene)
        f.phase("BeforeStop", digest)
        self.assertEqual(checkpoint, (f.folder/"driver-check.json").read_bytes())
        write(f.log, f.initial+f.scene+PREFIX+"Loaded server driver SlimeVR (IServerTrackedDeviceProvider_004) from other\n")
        with self.assertRaisesRegex(ValueError, "Expected one server driver"):
            f.phase("BeforeStop", digest)
        write(f.log, f.initial.replace("22:09", "22:10")+f.scene)
        with self.assertRaisesRegex(ValueError, "replaced after admission"):
            f.phase("BeforeStop", digest)
        write(f.log, f.initial+f.scene+f.exit)
        self.assertEqual(f.phase("Complete", digest)["driverIsolation"]["profile"], "quest3")

    def test_refusals(self):
        f = InventoryFixture(self.repo)
        mixed = PREFIX+"Loaded server driver SlimeVR (IServerTrackedDeviceProvider_004) from other\n"
        write(f.log, f.initial+mixed)
        with self.assertRaisesRegex(ValueError, "Expected one server driver"):
            f.phase("Admit")
        write(f.log, f.initial)
        digest = f.phase("Admit")
        with self.assertRaisesRegex(ValueError, "Admission changed"):
            f.phase("Check", "a"*64)
        f.phase("Check", digest)
        for text, reason in [(f.initial+f.scene+mixed, "Expected one server driver"),
                             (f.initial+f.scene.replace("101 ", "102 "), "owned player"),
                             (f.initial.replace("22:09", "22:10")+f.scene, "replaced after admission")]:
            write(f.log, text+f.exit)
            with self.assertRaisesRegex(ValueError, reason):
                f.phase("Complete", digest)

    def test_other_routes(self):
        for kind, profile in (("unity-stack", "canted"), ("openvr", "index"), ("smoke", "canted")):
            with self.subTest(kind=kind):
                f = InventoryFixture(self.repo/kind, kind, profile)
                if kind == "openvr":
                    write(f.folder/"probe-client.json", dict(pid=101))
                self.assertEqual(f.complete()["profile"], profile)
                self.assertEqual(json.loads(f.phase("Replay", f.report["inventorySha256"])), f.report["driverIsolation"])
                if kind == "openvr":
                    write(f.folder/"probe-client.json", dict(pid=102))
                    with self.assertRaisesRegex(ValueError, "Inventory proof mismatch"):
                        f.phase("Replay", f.report["inventorySha256"])
