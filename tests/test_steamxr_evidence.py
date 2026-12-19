"""Synthetic retained files only. The final driver inventory uses the actual offline script."""
import copy
import hashlib
import json
import os
from pathlib import Path
import subprocess
import tempfile
import unittest

from diagnostics import steamxr_evidence as evidence


def sha(data):
    return hashlib.sha256(data).hexdigest()


def grid(eye):
    bits = hashlib.sha256(f"1:7:77777777:{eye}".encode()).digest()[:2]
    return [[255 * int(bit)] * 3 for byte in bits for bit in format(byte, "08b")]


@unittest.skipUnless(os.name == "nt", "Windows retained path and inventory contract")
class SteamXREvidence(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        base = self.base = Path(temp.name) / ("openvr-" + "a" * 32)
        (base / "config").mkdir(parents=True)
        (base / "logs").mkdir()
        runtime = Path(r"C:\Program Files\SteamVR")
        driver = Path(r"C:\fixture\driver")
        paths = {k: str(runtime / v) for k, v in {
            "server": r"bin\win64\vrserver.exe", "compositor": r"bin\win64\vrcompositor.exe",
            "manifest": "steamxr_win64.json", "loader": r"bin\win64\openxr_loader.dll",
            "client": r"bin\vrclient_x64.dll", "driver": driver / r"bin\win64\driver_unityvrtest.dll",
            "monitor": r"bin\win64\vrmonitor.exe", "archive": r"C:\fixture\distribution.zip",
            "driverManifest": driver / "driver.vrdrivermanifest",
            "driverSettings": driver / r"resources\settings\default.vrsettings",
        }.items()}
        hashes = {k: evidence.VALVE.get(k, sha(k.encode())) for k in paths}
        self.docs = {
            "inputs.json": {"stage": "static-inputs", "runtimeIsolationVerified": False,
                            "loaderSigner": evidence.SIGNER, "files": paths, "sha256": hashes},
            "openvrpaths.vrpath": {"jsonid": "vrpathreg", "version": 1, "runtime": [str(runtime)],
                                   "config": [str(base / "config")], "log": [str(base / "logs")],
                                   "external_drivers": [str(driver)]},
        }
        server = dict(path=paths["server"], pid=9208, startTicks=10, sha256=hashes["server"])
        comp = dict(path=paths["compositor"], pid=9209, startTicks=12, sha256=hashes["compositor"])
        exe = r"C:\fixture\SteamXRSession.exe"
        client = dict(path=exe, pid=9500, startTicks=30, sha256=sha(b"client image"))
        app = "system.generated.steamxrsession.exe"
        self.lines = [
            [f"vrserver 2.19.7 startup with PID=9208, config={base / 'config'}, runtime={runtime}, arch=win64",
             "Driver 'unityvrtest' started activation of tracked device with serial number "
             "'unityvr-diagnostic-simulated-hmd-001'",
             f"Loaded server driver unityvrtest (IServerTrackedDeviceProvider_004) from {paths['driver']}",
             "Active HMD set to unityvrtest.unityvr-diagnostic-simulated-hmd-001"],
            [f'New Connect message from {exe} (VRApplication_Scene) (Args: -ugevrOpenXR "{paths["loader"]}") 9500 ',
             f"AppInfoManager.ProcessConnected BEGIN 9500 {exe} 1 {app}",
             f"SetApplicationPid appkey={app} pid=9500, external transition",
             f"SetApplicationPid: Setting app {app} PID to 9500",
             "AppInfoManager.ProcessConnected END"],
            ["session active"],
            ["Process 9500: SteamXRSession disconnected (Thread(0x00000125ABD7C060/0x000)",
             "AppInfoManager.ProcessDisconnected processid=9500 eLaunchingApp=LaunchingApp_None",
             f"AppInfoManager.ProcessDisconnected: Clearing application {app} PID was 9500",
             f"AppInfoManager.ProcessDisconnected: Clearing application {app} PID because 9500 has exited"],
            ["[vrserver] Graceful exit"],
        ]
        images = {k: dict(path=paths[k], sha256=hashes[k]) for k in ("loader", "client", "manifest", "driver")}
        checkpoints = []
        for phase, ticks in zip(("before", "attached", "submitted", "after"), (20, 60, 90, 130)):
            checkpoints.append(dict(phase=phase, ticks=ticks, server=server, compositor=comp,
                                    client=client if ticks in (60, 90) else None, images=images,
                                    pathsSha256=sha(json.dumps(self.docs["openvrpaths.vrpath"]).encode())))
        self.docs["lineage.json"] = dict(
            server=server, client=client, compositor=comp, servers=[server], layers=[], lostEvents=0,
            open=40, close=110, exited=120, exitCode=0, checkpoints=checkpoints, selectionChanges=[],
            connections=[dict(client=client, server=server, open=40, close=110)],
            argv=[exe, "-ugevrOpenXR", paths["loader"]],
            selection=dict(VR_CONFIG_PATH=str(base / "config"), VR_LOG_PATH=str(base / "logs"),
                           VR_PATHREG_OVERRIDE=str(base / "openvrpaths.vrpath"), VR_OVERRIDE=str(runtime),
                           XR_RUNTIME_JSON=paths["manifest"]))
        key = dict(run=base.name, pid=9500, startTicks=30, generation=1, revision=0, epoch=0,
                   frame=7, predictedDisplayTime=77777777, luid="0011223344556677")
        self.docs["submission.json"] = dict(
            key=key, api="d3d11", client=client, runtime=images["client"], adapter=key["luid"],
            created=50, submitted=70, destroyed=100,
            projection=dict(layers=1, views=["L", "R"], state="VISIBLE", shouldRender=True),
            calls=[[op, 0] for op in ("xrCreateInstance xrGetSystem xrCreateSession xrBeginSession "
                                      "xrWaitFrame xrBeginFrame xrEndFrame xrEndSession "
                                      "xrDestroySession xrDestroyInstance").split()])
        self.docs["visibility.json"] = dict(key=key, compositor=comp, source="compositor-stereo",
                                            ticks=80, eyes=dict(L=grid("L"), R=grid("R")))
        self.docs = json.loads(json.dumps(self.docs))  # independent snapshots for mutations

    def save(self, docs, *, update_prefixes=True):
        raw = b""
        for i, block in enumerate(self.lines):
            for line in block:
                raw += f"Fri Dec 18 2026 18:25:57.299 [Info] - {line}\r\n".encode()
            if i < 4 and update_prefixes and "lineage.json" in docs:
                docs["lineage.json"]["checkpoints"][i].update(bytes=len(raw), sha256=sha(raw))
        (self.base / evidence.LOG).write_bytes(raw)
        pins = {evidence.LOG: sha(raw)}
        for name, doc in docs.items():
            data = json.dumps(doc).encode()
            (self.base / name).write_bytes(data)
            pins[name] = sha(data)
        encoded = json.dumps(pins).encode()
        (self.base / "pins.json").write_bytes(encoded)
        return sha(encoded)

    def test_complete(self):
        result = evidence.replay(self.base, self.save(self.docs))
        self.assertTrue(result["retainedEvidenceConsistent"])
        self.assertFalse(result["openXRBindingVerified"])
        (self.base / "visibility.json").write_bytes(b"{}")
        with self.assertRaisesRegex(ValueError, "visibility.json"):
            evidence.replay(self.base, result["pinsSha256"])

    def test_v5_uses_its_own_client_and_switch(self):
        trace = self.docs["lineage.json"]
        old = trace["client"]["path"]
        exe = r"C:\fixture\V5Mono.exe"
        self.docs["submission.json"]["api"] = "d3d12"
        for name in ("submission.json", "visibility.json"):
            self.docs[name]["key"].update(revision=1, epoch=1)
        for proc in (trace["client"], trace["connections"][0]["client"],
                     trace["checkpoints"][1]["client"], trace["checkpoints"][2]["client"],
                     self.docs["submission.json"]["client"]):
            proc["path"] = exe
        trace["argv"] = [exe, "-force-d3d12", "-screen-fullscreen", "0", "-screen-width", "640",
                         "-screen-height", "480", "-v5ExternalRun", self.base.name, "-ugevrOpenXRV5",
                         trace["argv"][-1], "-logFile", str(self.base / "player.log")]
        for block in self.lines:
            for i, line in enumerate(block):
                block[i] = line.replace(old, exe).replace("SteamXRSession", "V5Mono").replace(
                    "steamxrsession.exe", "v5mono.exe")
        args = subprocess.list2cmdline(trace["argv"][1:])
        self.lines[1][0] = f"New Connect message from {exe} (VRApplication_Scene) (Args: {args}) 9500 "
        self.assertEqual("d3d12", evidence.replay(self.base, self.save(self.docs))["api"])
        trace["argv"][-4] = "-ugevrOpenXR"
        with self.assertRaisesRegex(ValueError, "unexpected arguments"):
            evidence.replay(self.base, self.save(self.docs))

    def test_boundaries_even_with_new_hashes(self):
        for path, value in [
            ("lineage servers", []), ("lineage servers", [{"pid": 9208}, {"pid": 9209}]),
            ("lineage connections", []), ("lineage connections 0 server pid", 777),
            ("lineage lostEvents", 1), ("lineage layers", ["overlay"]),
            ("lineage selectionChanges", ["manifest replaced"]),
            ("lineage checkpoints 1 server startTicks", 11),
            ("lineage checkpoints 2 client startTicks", 31),
            ("lineage checkpoints 1 images loader path", r"C:\other\openxr_loader.dll"),
            ("lineage checkpoints 2 images manifest sha256", "b"*64),
            ("lineage selection XR_RUNTIME_JSON", "other.json"), ("lineage exitCode", False),
            ("inputs sha256 manifest", "b"*64), ("lineage checkpoints 0 pathsSha256", "a"*64),
            ("submission calls 6 1", -1), ("submission calls", []), ("submission adapter", "0"*16),
            ("submission projection layers", 0), ("submission projection state", "SYNCHRONIZED"),
            ("submission submitted", 120), ("visibility source", "player"),
            ("visibility compositor pid", 9500), ("visibility ticks", 65),
            ("visibility key frame", 6), ("visibility eyes L", grid("R")),
            ("visibility eyes R 5", [128]*3), ("visibility eyes", {}),
        ]:
            with self.subTest(path=path, value=value):
                docs = copy.deepcopy(self.docs)
                root, *fields = path.split()
                node = docs[root + ".json"]
                for field in fields[:-1]:
                    node = node[int(field) if isinstance(node, list) else field]
                node[int(fields[-1]) if isinstance(node, list) else fields[-1]] = value
                with self.assertRaises(ValueError):
                    evidence.replay(self.base, self.save(docs))
        for name in ("lineage.json", "submission.json", "visibility.json"):
            with self.subTest(missing=name), self.assertRaisesRegex(ValueError, "evidence set"):
                evidence.replay(self.base, self.save({k: v for k, v in self.docs.items() if k != name}))

    def test_server_history(self):
        original = self.lines
        for block, row, replacement in (
            (1, 0, original[1][0].replace("Scene", "Background")),
            (1, 3, original[1][3].replace("9500", "9501")),
            (2, 0, original[1][0]), (2, 0, original[3][0]),
            (3, 2, original[3][2].replace("9500", "9501")),
            (3, 3, original[3][3].replace("9500", "9501")),
        ):
            self.lines = copy.deepcopy(original)
            self.lines[block][row] = replacement
            with self.subTest(line=replacement), self.assertRaisesRegex(ValueError, "ambiguous scene"):
                evidence.replay(self.base, self.save(self.docs))
        self.lines = original
        self.save(self.docs)
        self.lines[0][0] = self.lines[0][0].replace("PID=9208", "PID=9209")
        with self.assertRaisesRegex(ValueError, "changed prefix"):
            evidence.replay(self.base, self.save(self.docs, update_prefixes=False))
        self.lines[0][0] = self.lines[0][0].replace("PID=9209", "PID=9208")
        self.lines[2].append("Loaded server driver SlimeVR (IServerTrackedDeviceProvider_004) from other.dll")
        with self.assertRaises(subprocess.CalledProcessError):
            evidence.replay(self.base, self.save(self.docs))
