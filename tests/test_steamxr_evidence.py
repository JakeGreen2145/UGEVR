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
from diagnostics import steamxr_collector_evidence as collector
from diagnostics import v5_projection_evidence as v5


def sha(data):
    return hashlib.sha256(data).hexdigest()


def grid(eye, frame=7, predicted=77777777, generation=1):
    bits = hashlib.sha256(f"{generation}:{frame}:{predicted}:{eye}".encode()).digest()[:2]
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
            systemId=27, session=81, space=91, created=50, submitted=70, destroyed=100,
            projection=dict(swapchain=101, blend="OPAQUE", layers=1, views=["L", "R"], state="VISIBLE", shouldRender=True),
            calls=[[op, 0] for op in ("xrCreateInstance xrGetSystem xrGetD3D11GraphicsRequirementsKHR xrCreateSession "
                                      "xrEnumerateSwapchainFormats xrEnumerateSwapchainFormats xrBeginSession "
                                      "xrWaitFrame xrBeginFrame xrLocateViews xrEndFrame xrEndSession "
                                      "xrDestroySession xrDestroyInstance").split()])
        self.docs["support.json"] = dict(key=key, events=[
            dict(call="xrGetSystem", systemId=27, ticks=41, result=0, formFactor="HEAD_MOUNTED_DISPLAY"),
            dict(call="xrEnumerateViewConfigurations", systemId=27, ticks=42, result=0, capacity=0, count=2),
            dict(call="xrEnumerateViewConfigurations", systemId=27, ticks=43, result=0, capacity=2, count=2,
                 values=["PRIMARY_MONO", "PRIMARY_STEREO"]),
            dict(call="xrEnumerateViewConfigurationViews", systemId=27, ticks=44, result=0,
                 configuration="PRIMARY_STEREO", capacity=2, count=2, eyes=[
                     dict(recommended=[1024, 1200, 4], maximum=[2048, 2048, 4]),
                     dict(recommended=[1152, 1024, 1], maximum=[2048, 2048, 2])]),
            dict(call="xrEnumerateEnvironmentBlendModes", systemId=27, ticks=45, result=0,
                 configuration="PRIMARY_STEREO", capacity=0, count=2),
            dict(call="xrEnumerateEnvironmentBlendModes", systemId=27, ticks=46, result=0,
                 configuration="PRIMARY_STEREO", capacity=2, count=1, values=["OPAQUE"])])
        self.docs["graphics.json"] = dict(
            run=base.name, client=client, runtime=images["client"], generation=1, session=81,
            requirements=dict(call="xrGetD3D11GraphicsRequirementsKHR", result=0, ticks=47,
                              systemId=27, luid="0011223344556677", minimum=0xb000),
            binding=dict(api="d3d11", ticks=49, systemId=27, luid="0011223344556677",
                         level=0xb100, device=35, queue=None))
        self.docs["space.json"] = dict(
            key=key, create=dict(call="xrCreateReferenceSpace", session=81, space=91, ticks=51,
                                 result=0, type="LOCAL", position=[0, 0, 0], orientation=[0, 0, 0, 1]),
            changes=[], destroy=dict(call="xrDestroySpace", session=81, space=91, ticks=97, result=0))
        self.docs["lifecycle.json"] = dict(key=key, lostEvents=0, events=[
            dict(session=81, ticks=53, state="IDLE"),
            dict(session=81, ticks=54, state="READY"),
            dict(session=81, ticks=55, call="xrBeginSession", configuration="PRIMARY_STEREO", result=0),
            dict(session=81, ticks=56, state="SYNCHRONIZED"),
            dict(session=81, ticks=57, state="VISIBLE"),
            dict(session=81, ticks=93, state="SYNCHRONIZED"),
            dict(session=81, ticks=94, state="STOPPING"),
            dict(session=81, ticks=95, call="xrEndSession", result=0)])
        self.docs["frame.json"] = dict(key=key, events=[
            dict(call="xrWaitFrame", result=0, session=81, ticks=61,
                 predictedDisplayTime=77777777, shouldRender=True),
            dict(call="xrBeginFrame", result=0, session=81, ticks=62),
            dict(call="xrLocateViews", result=0, session=81, ticks=63, displayTime=77777777,
                 space=91, configuration="PRIMARY_STEREO", viewCount=2,
                 orientationValid=True, positionValid=True),
            dict(call="xrEndFrame", result=0, session=81, ticks=70, displayTime=77777777,
                 space=91, projectionSlices=[0, 1])])
        views = [
            dict(eye="L", position=[-0.032, 1.6, -0.1], orientation=[0, 0, 0, 1],
                 fov=[-0.85, 0.75, 0.8, -0.7]),
            dict(eye="R", position=[0.032, 1.6, -0.1], orientation=[0, 0, 0, 1],
                 fov=[-0.75, 0.85, 0.8, -0.7])]
        self.docs["views.json"] = dict(
            key=key, located=dict(session=81, space=91, displayTime=77777777, ticks=63, views=views),
            projected=dict(session=81, space=91, displayTime=77777777, ticks=70, views=views))
        self.docs["formats.json"] = dict(
            key=key, linearScene=True, query=dict(session=81, result=0, capacity=0, count=4),
            data=dict(session=81, result=0, capacity=4, count=3, values=[91, 29, 28]),
            create=dict(session=81, swapchain=101, ticks=52, format=28, result=0),
            transfer=dict(session=81, device=35, ticks=66, texture=303, storage=27,
                          sources=[27, 27], operation="copy"))

        def texture(identity, layers, flags):
            return dict(texture=identity, device=35, extent=[1024, 1024], storage=27,
                        arraySize=layers, mipLevels=1, samples=1, quality=0, usage="DEFAULT",
                        bindFlags=flags, cpuAccessFlags=0, miscFlags=0)

        self.docs["formats.json"]["resources"] = dict(
            producer=dict(key=key, session=81, encoding="LinearRGBA8", eyes=[401, 402]),
            write=dict(session=81, ticks=66, removedReason=0, left=texture(401, 1, 40),
                       right=texture(402, 1, 40), target=texture(303, 2, 32)))
        self.docs["color.json"] = dict(
            key=key, chain=dict(session=81, device=35, swapchain=101, created=52, destroyed=96,
                                extent=[1024, 1024], arraySize=2, textures=[301, 302, 303]),
            events=[
                dict(call="xrAcquireSwapchainImage", ticks=64, session=81, swapchain=101, index=2, result=0),
                dict(call="xrWaitSwapchainImage", ticks=65, session=81, swapchain=101, result=0),
                dict(call="WriteStereo", ticks=66, session=81, swapchain=101, texture=303,
                     slices=[0, 1], success=True),
                dict(call="xrReleaseSwapchainImage", ticks=67, session=81, swapchain=101, result=0)],
            projection=dict(session=81, ticks=70, subImages=[
                dict(swapchain=101, imageArrayIndex=i, offset=[0, 0], extent=[1024, 1024])
                for i in (0, 1)]))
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

    def surface(self, grids, pitch):
        # Deliberate row padding and non-black background catch flat-index
        # reads, origin flips or a one-pixel error at a cell boundary.
        pixels = bytearray([127]) * (pitch * 1024)
        for eye, origin in (("L", 0), ("R", 1024)):
            for n, rgb in enumerate(grids[eye]):
                x, y = (358, 460, 563, 665)[n % 4], (358, 460, 563, 665)[n // 4]
                at = y * pitch + 4 * (x + origin)
                pixels[at:at+4] = bytes([*rgb, 0])
        return bytes(pixels)

    def capture(self):
        pitch = 8448
        pixels = self.surface({eye: grid(eye) for eye in "LR"}, pitch)
        (self.base / "present.bgra").write_bytes(pixels)
        raw = (self.base / evidence.LOG).read_bytes()
        trace = self.docs["lineage.json"]
        client, server, comp = (trace[k] for k in ("client", "server", "compositor"))
        before, attached, submitted, after = copy.deepcopy(trace["checkpoints"])
        events = [
            before,
            dict(kind="spawn", ticks=31, client=client, argv=trace["argv"],
                 selection=trace["selection"], layers=[]),
            dict(kind="connected", ticks=40, client=client, server=server, channel=56),
            attached,
            dict(kind="present", ticks=80, compositor=comp, frameId=1200, format="BGRA8", luid="0011223344556677",
                 width=2048, height=1024, pitch=pitch, sha256=sha(pixels)),
            submitted,
            dict(kind="disconnected", ticks=110, client=client, server=server, channel=56),
            dict(kind="exit", ticks=120, client=client, exitCode=0),
            after,
            dict(kind="complete", ticks=140, lostEvents=0, selectionChanges=[],
                 servers=[server], bytes=len(raw), sha256=sha(raw)),
        ]
        for sequence, event in enumerate(events, 1):
            if "phase" in event:
                event["kind"] = event.pop("phase")
            event["sequence"] = sequence
        return dict(run=self.base.name, server=server, compositor=comp, events=events)

    def test_collect(self):
        pins = self.save(self.docs)
        journal = self.capture()
        key = self.docs["submission.json"]["key"]
        earlier = dict(key, frame=6, predictedDisplayTime=66666666)

        def verify(records, projections):
            data = json.dumps(records).encode()
            (self.base / "observer.json").write_bytes(data)
            return collector.verify_collection(self.base, pins, sha(data), projections)

        result = verify(journal, [earlier, key])
        self.assertEqual(key, result["key"])
        self.assertEqual(1200, result["compositorFrameId"])
        self.assertFalse(result["openXRBindingVerified"])
        for i, field, value, reason in (
            (0, "sha256", "f"*64, "prefix"), (1, "sequence", 1, "gap"),
            (2, "server", journal["compositor"], "IPC peer"),
            (3, "ticks", 40, "clock"), (4, "format", "RGBA8", "layout"),
            (4, "pitch", 8192, "surface"), (4, "compositor", journal["server"], "foreign"),
            (4, "luid", "1122334455667788", "presentation adapter"),
            (4, "ticks", 81, "disagreement"), (5, "pathsSha256", "e"*64, "selection"),
            (6, "channel", 57, "connection"), (7, "exitCode", 1, "scene failure"),
            (9, "lostEvents", 1, "gap"), (9, "selectionChanges", ["module"], "selection"),
        ):
            altered = copy.deepcopy(journal)
            altered["events"][i][field] = value
            with self.subTest(index=i, field=field), self.assertRaisesRegex(ValueError, reason):
                verify(altered, [key])
        with self.assertRaisesRegex(ValueError, "unsubmitted"):
            verify(journal, [earlier])
        with self.assertRaisesRegex(ValueError, "ownership"):
            verify(journal, [dict(earlier, generation=2), key])
        with self.assertRaisesRegex(ValueError, "stale"):
            verify(journal, [key, key])
        surface = bytearray((self.base / "present.bgra").read_bytes())
        # Replace just the right eye with a different projection. Updating
        # the capture pin must not make two individually valid eyes a pair.
        for n, rgb in enumerate(grid("R", 6, 66666666)):
            x, y = (358, 460, 563, 665)[n % 4], (358, 460, 563, 665)[n // 4]
            at = y * 8448 + 4 * (1024 + x)
            surface[at:at+3] = bytes(rgb)
        (self.base / "present.bgra").write_bytes(surface)
        journal["events"][4]["sha256"] = sha(surface)
        with self.assertRaisesRegex(ValueError, "unsubmitted"):
            verify(journal, [earlier, key])
        (self.base / "present.bgra").write_bytes(b"truncated")
        with self.assertRaisesRegex(ValueError, "present.bgra"):
            verify(journal, [key])

    def test_collector_failure_is_terminal(self):
        trace = self.docs["lineage.json"]
        sink = collector.SceneCollector(self.base.name, trace["server"], trace["compositor"])
        with self.assertRaisesRegex(ValueError, "unexpected scene event"):
            sink.observe(dict(sequence=1, kind="spawn"))
        with self.assertRaisesRegex(ValueError, "closed"):
            sink.observe(dict(sequence=1, kind="before"))
        with self.assertRaisesRegex(ValueError, "incomplete"):
            sink.finish([])

    def configure_v5(self):
        trace = self.docs["lineage.json"]
        old = trace["client"]["path"]
        exe = r"C:\fixture\V5Mono.exe"
        self.docs["submission.json"]["api"] = "d3d12"
        self.docs["submission.json"]["calls"][2][0] = "xrGetD3D12GraphicsRequirementsKHR"
        self.docs["submission.json"]["calls"].insert(11, ["xrRequestExitSession", 0])
        self.docs["submission.json"]["projection"]["state"] = "FOCUSED"
        self.docs["lifecycle.json"]["events"][5:5] = [
            dict(session=81, ticks=58, state="FOCUSED"),
            dict(session=81, ticks=91, call="xrRequestExitSession", result=0),
            dict(session=81, ticks=92, state="VISIBLE")]
        del self.docs["formats.json"]["resources"]
        self.docs["formats.json"]["linearScene"] = None
        self.docs["formats.json"]["transfer"].update(storage=28, sources=[28, 28])
        graphics = self.docs["graphics.json"]
        graphics["client"]["path"] = exe
        graphics["requirements"].update(call="xrGetD3D12GraphicsRequirementsKHR", minimum=0xb100)
        graphics["binding"].update(api="d3d12", queue=dict(type="DIRECT", owner=35, nodes=1, removedReason=0))
        for name in ("submission.json", "visibility.json", "frame.json", "views.json", "color.json", "lifecycle.json", "space.json", "support.json", "formats.json"):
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

    def test_v5_uses_its_own_client_and_switch(self):
        self.configure_v5()
        trace = self.docs["lineage.json"]
        pins = self.save(self.docs)
        data = json.dumps(self.capture()).encode()
        (self.base / "observer.json").write_bytes(data)
        result = collector.verify_collection(self.base, pins, sha(data), [self.docs["submission.json"]["key"]])
        self.assertEqual("d3d12", result["api"])
        trace["argv"][-4] = "-ugevrOpenXR"
        with self.assertRaisesRegex(ValueError, "unexpected arguments"):
            evidence.replay(self.base, self.save(self.docs))

    def test_v5_full_trace_one_presentation(self):
        self.configure_v5()
        pins = self.save(self.docs)
        journal = json.dumps(self.capture()).encode()
        (self.base / "observer.json").write_bytes(journal)
        client = self.docs["lineage.json"]["client"]
        luid = "0011223344556677"

        def row(n):
            time = n * 11111111
            codes = [sha(f"1:{n}:{time}:{eye}".encode())[:4] for eye in "LR"]
            return f"V5_EXTERNAL retired 1 1 1 {n} {time} {luid} {codes[0]} {codes[1]}"

        rows = [f"V5_EXTERNAL begin {self.base.name} 9500 30", *(row(n) for n in range(1, 49)),
                "V5_EXTERNAL xrRequestExitSession=0", "V5_EXTERNAL STOPPING xrEndSession=0",
                "V5_EXTERNAL closed 48 96"]

        def verify(lines, **overrides):
            data = "\n".join(lines).encode()
            (self.base / "player.log").write_bytes(data)
            args = dict(pins_sha256=pins, journal_sha256=sha(journal), player_sha256=sha(data),
                        client=client, luid=luid)
            return v5.verify_presentation(self.base, **dict(args, **overrides))

        result = verify(rows)
        self.assertEqual(48, result["retiredPairs"])
        self.assertEqual(7, result["key"]["frame"])
        self.assertEqual(1200, result["compositorFrameId"])
        self.assertFalse(result["openXRBindingVerified"])
        for inputs, reason in (
            (dict(player_sha256="f"*64), "player.log"),
            (dict(client=dict(client, sha256="f"*64)), "client"),
            (dict(client=dict(client, startTicks=31)), "client"),
            (dict(luid="1122334455667788"), "binding"),
        ):
            with self.subTest(reason=reason), self.assertRaisesRegex(ValueError, reason):
                verify(rows, **inputs)
        # Re-pin the log after each edit. Keep the selected pair valid except
        # for the final case, which supplies 48 valid but different projections.
        for changed, reason in (
            (rows[:48] + rows[49:], "incomplete"),
            (rows[:48] + [rows[47]] + rows[49:], "stale"),
            (rows[:48] + [rows[48].replace("1 1 1 ", "1 1 2 ")] + rows[49:], "stale"),
            (rows[:1] + [rows[1][:-9] + "0000 0000"] + rows[2:], "grid"),
            (rows[:-2] + ["V5_EXTERNAL STOPPING xrEndSession=-1", rows[-1]], "incomplete"),
            (rows + ["UGEVR_V5_MONO retained"], "player failure"),
            (rows[:7] + rows[8:49] + [row(49)] + rows[49:], "unsubmitted"),
        ):
            with self.subTest(reason=reason), self.assertRaisesRegex(ValueError, reason):
                verify(changed)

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
            ("submission calls 8 1", -1), ("submission calls", []), ("submission adapter", "0"*16),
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
        for name in ("lineage.json", "submission.json", "visibility.json", "graphics.json", "frame.json", "views.json", "color.json", "lifecycle.json", "space.json", "support.json", "formats.json"):
            with self.subTest(missing=name), self.assertRaisesRegex(ValueError, "evidence set"):
                evidence.replay(self.base, self.save({k: v for k, v in self.docs.items() if k != name}))

    def test_pinned_formats(self):
        for api, pin in (
            ("d3d11", "5cf007ca615003e804e3098d088a318ddf7747665557c6e1f1a0047fcbb36737"),
            ("d3d12", "ea3bb7786a0fe6137c4262c1162daf3546fdcc188a6cb127096924ffcebfe62f"),
        ):
            if api == "d3d12":
                self.configure_v5()
            pins = self.save(self.docs)
            result = evidence.replay(self.base, pins)
            self.assertEqual((api, pin, False),
                             (result["api"], result["formatsSha256"], result["openXRBindingVerified"]))
            docs = copy.deepcopy(self.docs)
            record = docs["formats.json"]
            for name in ("query", "data", "create", "transfer"):
                record[name]["session"] = 82
            (self.base / "formats.json").write_bytes(json.dumps(record).encode())
            with self.assertRaisesRegex(ValueError, "invalid evidence formats.json"):
                evidence.replay(self.base, pins)
            with self.assertRaisesRegex(ValueError, "format count query"):
                evidence.replay(self.base, self.save(docs))

    def test_d3d11_eye_identity(self):
        for left, right in ((401, 401), (303, 402), (401, 301)):
            # Re-pin both observations. Even an unselected runtime image
            # cannot serve as a private source.
            docs = copy.deepcopy(self.docs)
            resources = docs["formats.json"]["resources"]
            resources["producer"]["eyes"] = [left, right]
            resources["write"]["left"]["texture"] = left
            resources["write"]["right"]["texture"] = right
            with self.subTest(left=left, right=right), self.assertRaisesRegex(ValueError, "aliased"):
                evidence.replay(self.base, self.save(docs))
        docs = copy.deepcopy(self.docs)
        write = docs["formats.json"]["resources"]["write"]
        write["left"], write["right"] = write["right"], write["left"]
        with self.assertRaisesRegex(ValueError, "descriptor for left"):
            evidence.replay(self.base, self.save(docs))
        docs = copy.deepcopy(self.docs)
        docs["formats.json"]["resources"]["producer"]["key"]["frame"] = 6
        with self.assertRaisesRegex(ValueError, "producer frame"):
            evidence.replay(self.base, self.save(docs))
        del self.docs["formats.json"]["resources"]
        with self.assertRaisesRegex(ValueError, "unexpected receipt fields"):
            evidence.replay(self.base, self.save(self.docs))

    def test_rehashed_d3d11_descriptors(self):
        for role, change in (
            ("producer", dict(session=82)), ("producer", dict(encoding="Native")),
            ("producer", dict(eyes=[False, 402])), ("write", dict(removedReason=-1)),
            ("write", dict(ticks=65)), ("write", dict(session=82)),
            ("left", dict(arraySize=2)), ("left", dict(samples=4)), ("left", dict(bindFlags=8)),
            ("right", dict(mipLevels=2)), ("right", dict(quality=1)), ("right", dict(device=36)),
            ("right", dict(storage=28)), ("right", dict(extent=[1024, 1023])),
            ("target", dict(texture=302)), ("target", dict(device=36)), ("target", dict(arraySize=1)),
            ("target", dict(cpuAccessFlags=False)), ("target", dict(miscFlags=1)),
            ("target", dict(usage="STAGING")), ("target", dict(bindFlags=0)),
        ):
            with self.subTest(role=role, change=change), self.assertRaises(ValueError):
                docs = copy.deepcopy(self.docs)
                resources = docs["formats.json"]["resources"]
                row = resources[role] if role in resources else resources["write"][role]
                row.update(change)
                evidence.replay(self.base, self.save(docs))

    def test_d3d11_shader_reads_only_for_conversion(self):
        record = self.docs["formats.json"]
        for eye in ("left", "right"):
            record["resources"]["write"][eye]["bindFlags"] = 32
        self.assertTrue(evidence.replay(self.base, self.save(self.docs))["retainedEvidenceConsistent"])
        record["data"]["values"] = [29, 91, 87]
        record["create"]["format"] = 29
        record["transfer"]["operation"] = "linear-to-srgb"
        for eye in ("left", "right"):
            with self.subTest(eye=eye), self.assertRaisesRegex(ValueError, "bind flags"):
                docs = copy.deepcopy(self.docs)
                docs["formats.json"]["resources"]["write"][eye]["bindFlags"] = 40
                evidence.replay(self.base, self.save(docs))
        for eye in ("left", "right"):
            record["resources"]["write"][eye]["bindFlags"] = 40
        self.assertTrue(evidence.replay(self.base, self.save(self.docs))["retainedEvidenceConsistent"])

    def test_linear_color_fallback(self):
        for selected, other, storage in ((91, 29, 90), (29, 91, 29)):
            docs = copy.deepcopy(self.docs)
            record = docs["formats.json"]
            record["data"]["values"] = [87, selected, other]
            record["create"]["format"] = selected
            record["transfer"].update(storage=storage, operation="linear-to-srgb")
            record["resources"]["write"]["target"]["storage"] = storage
            self.assertTrue(evidence.replay(self.base, self.save(docs))["retainedEvidenceConsistent"])
            # A matching transfer does not excuse choosing the later fallback,
            # or converting when an exact format appears after the sRGB entries.
            for values in ([87, other, selected], [selected, other, 28]):
                record["data"]["values"] = values
                with self.assertRaisesRegex(ValueError, "negotiated color format"):
                    evidence.replay(self.base, self.save(docs))
            record["data"]["values"] = [87, selected, other]
            record["transfer"]["storage"] = 27 if selected == 91 else 90
            with self.assertRaisesRegex(ValueError, "destination storage"):
                evidence.replay(self.base, self.save(docs))
            record["linearScene"] = False
            with self.assertRaisesRegex(ValueError, "exact RGBA8"):
                evidence.replay(self.base, self.save(docs))

    def test_gamma_color_recovery(self):
        for selected, storage, operation in ((29, 27, "gamma-rgba-copy"), (91, 91, "gamma-bgra-pack")):
            with self.subTest(selected=selected):
                record = self.docs["formats.json"]
                record.update(linearScene=False, gammaScene=True)
                record["data"]["values"] = [87, selected, 91]
                record["create"]["format"] = selected
                record["transfer"].update(storage=storage, operation=operation)
                write = record["resources"]["write"]
                write["target"]["storage"] = storage
                for eye in ("left", "right"):
                    write[eye]["bindFlags"] = 40 if selected == 91 else 32
                pins, recovery = self.recovery()
                result = evidence.replay(self.base, pins, recovery_sha256=self.pin_recovery(recovery))
                self.assertEqual(result["recoveredSubmission"]["generation"], 2)
                resumed = recovery["resumed"]["formats"]
                resumed["transfer"]["operation"] = "linear-to-srgb"
                with self.assertRaisesRegex(ValueError, "color transfer"):
                    evidence.replay(self.base, pins, recovery_sha256=self.pin_recovery(recovery))
                del resumed["gammaScene"]
                with self.assertRaisesRegex(ValueError, "replaced recovery format"):
                    evidence.replay(self.base, pins, recovery_sha256=self.pin_recovery(recovery))
                if selected == 91:
                    write["right"]["bindFlags"] = 32
                    with self.assertRaisesRegex(ValueError, "bind flags"):
                        evidence.replay(self.base, self.save(self.docs))

    def test_rehashed_format_and_transfer(self):
        for part, change in (
            ("key", dict(frame=8)), ("query", dict(count=65537)), ("query", dict(result=False)),
            ("data", dict(count=2)), ("data", dict(capacity=3)), ("data", dict(count=5)),
            ("data", dict(values=[29, True, 28])), ("data", dict(values=[28.0, 29, 91])),
            ("data", dict(values=[87, 90, 27])), ("data", dict(result=-1)),
            ("create", dict(swapchain=102)), ("create", dict(ticks=53)), ("create", dict(result=1)),
            ("transfer", dict(device=36)), ("transfer", dict(texture=302)), ("transfer", dict(ticks=67)),
            ("transfer", dict(sources=[28, 27])), ("transfer", dict(storage=29)),
            ("transfer", dict(sources=[87, 87])), ("transfer", dict(operation="linear-to-srgb")),
        ):
            with self.subTest(part=part, change=change), self.assertRaises(ValueError):
                docs = copy.deepcopy(self.docs)
                docs["formats.json"][part].update(change)
                evidence.replay(self.base, self.save(docs))
        self.configure_v5()
        for change in (dict(storage=27), dict(sources=[27, 27])):
            docs = copy.deepcopy(self.docs)
            docs["formats.json"]["transfer"].update(change)
            with self.assertRaisesRegex(ValueError, "storage"):
                evidence.replay(self.base, self.save(docs))
        self.docs["formats.json"]["data"]["values"] = [87, 91, 29]
        with self.assertRaisesRegex(ValueError, "exact RGBA8"):
            evidence.replay(self.base, self.save(self.docs))
        self.docs["formats.json"]["linearScene"] = True
        with self.assertRaisesRegex(ValueError, "color route"):
            evidence.replay(self.base, self.save(self.docs))

    def test_pinned_stereo_support(self):
        for api, pin in (
            ("d3d11", "fc21292f3660e548b2ecd911d32f0edc07aab8c9880677ef0247cf1fb1a3a536"),
            ("d3d12", "e1ade7f20344ae46515f43774037bfa4be75cedce47ae7c1b242f14cb703a35f"),
        ):
            if api == "d3d12":
                self.configure_v5()
            pins = self.save(self.docs)
            result = evidence.replay(self.base, pins)
            self.assertEqual((api, pin, False),
                             (result["api"], result["supportSha256"], result["openXRBindingVerified"]))
            # A coherent enumeration for a different system still disagrees
            # with the later graphics requirements and session.
            docs = copy.deepcopy(self.docs)
            support = docs["support.json"]
            for event in support["events"]:
                event["systemId"] = 28
            (self.base / "support.json").write_bytes(json.dumps(support).encode())
            with self.assertRaisesRegex(ValueError, "invalid evidence support.json"):
                evidence.replay(self.base, pins)
            with self.assertRaisesRegex(ValueError, "support evidence for xrGetSystem"):
                evidence.replay(self.base, self.save(docs))

    def test_rehashed_support_queries(self):
        for index, change in (
            (0, dict(formFactor="HANDHELD_DISPLAY")), (0, dict(ticks=40)),
            (1, dict(count=65537)), (1, dict(count=0)), (2, dict(capacity=3)),
            (2, dict(values=["PRIMARY_MONO"], count=1)), (2, dict(result=False)),
            (3, dict(configuration="PRIMARY_MONO")), (3, dict(eyes=[])), (3, dict(count=1)),
            (4, dict(ticks=44)), (4, dict(systemId=28)), (5, dict(result=-1)),
            (5, dict(configuration="PRIMARY_MONO")), (5, dict(ticks=47)),
            (5, dict(values=["ADDITIVE", "OPAQUE"])),  # second slot outside returned count
            (5, dict(values=["ADDITIVE"])), (5, dict(count=3)),
        ):
            with self.subTest(index=index, change=change), self.assertRaises(ValueError):
                docs = copy.deepcopy(self.docs)
                docs["support.json"]["events"][index].update(change)
                evidence.replay(self.base, self.save(docs))
        docs = copy.deepcopy(self.docs)
        docs["submission.json"]["projection"]["blend"] = "ADDITIVE"
        with self.assertRaisesRegex(ValueError, "projection"):
            evidence.replay(self.base, self.save(docs))

    def test_stereo_recommendations_and_limits(self):
        for eye, field, value in (
            (0, "recommended", [0, 1200, 1]), (1, "recommended", [1152, 1024, True]),
            (0, "maximum", [1024, 1199, 4]), (1, "maximum", [1151, 1024, 2]),
            (0, "maximum", [2048, 2048, 3]), (1, "maximum", [2**32, 2048, 2]),
            (1, "recommended", [1024, 1024]), (0, "recommended", [1025, 1200, 1]),
            (1, "recommended", [1152, 1023, 1]),
        ):
            with self.subTest(eye=eye, field=field, value=value), self.assertRaises(ValueError):
                docs = copy.deepcopy(self.docs)
                docs["support.json"]["events"][3]["eyes"][eye][field] = value
                evidence.replay(self.base, self.save(docs))

        # The D3D cap applies independently of the other axis and does not
        # constrain the compositor's separate presentation surface.
        for eye in self.docs["support.json"]["events"][3]["eyes"]:
            eye["recommended"][0] = eye["maximum"][0] = 18000
        color = self.docs["color.json"]
        for width in (16384, 18000):
            color["chain"]["extent"][0] = width
            for role in ("left", "right", "target"):
                self.docs["formats.json"]["resources"]["write"][role]["extent"][0] = width
            for sub in color["projection"]["subImages"]:
                sub["extent"][0] = width
            if width == 16384:
                self.assertTrue(evidence.replay(self.base, self.save(self.docs))["retainedEvidenceConsistent"])
            else:
                with self.assertRaisesRegex(ValueError, "unsupported stereo extent"):
                    evidence.replay(self.base, self.save(self.docs))

    def recovery(self, focus=None):
        self.docs["space.json"]["changes"] = [
            dict(session=81, type="LOCAL", ticks=59, changeTime=88888888)]
        if focus is not None:
            # Leave an observer tick between the first witness and boundary.
            history = self.docs["lifecycle.json"]["events"]
            edge = dict(session=81, ticks=71, state=focus)
            if focus == "VISIBLE":
                self.docs["submission.json"]["projection"]["state"] = "FOCUSED"
                history[5:5] = [dict(session=81, ticks=58, state="FOCUSED"), edge]
            else:
                history[5:5] = [edge, dict(session=81, ticks=92, state="VISIBLE")]
            self.docs["submission.json"]["submitted"] = 69
            self.docs["frame.json"]["events"][-1]["ticks"] = 69
            self.docs["views.json"]["projected"]["ticks"] = 69
            self.docs["color.json"]["projection"]["ticks"] = 69
        self.docs["visibility.json"]["ticks"] = 71 if focus is None else 70
        pins = self.save(self.docs)
        submit = self.docs["submission.json"]
        old = submit["key"]
        boundary = dict(key=dict(old, frame=8, predictedDisplayTime=88888888), outcome="Skipped", events=[
            dict(session=81, ticks=72, call="xrWaitFrame", result=0,
                 shouldRender=True, predictedDisplayTime=88888888),
            dict(session=81, ticks=73, call="xrBeginFrame", result=0),
            dict(session=81, ticks=74, call="xrEndFrame", result=0, displayTime=88888888, layers=0)])
        stale = dict(session=81, ticks=75, generation=1, frame=9, outcome="Stale", events=[])
        fresh = dict(old, frame=9, generation=2, predictedDisplayTime=99999999)
        resumed = dict(submitted=85, projection=submit["projection"])
        for name in ("frame", "views", "color", "formats"):
            resumed[name] = copy.deepcopy(self.docs[name + ".json"])
            resumed[name]["key"] = fresh.copy()
        wait, begin, locate, end = resumed["frame"]["events"]
        wait.update(ticks=76, predictedDisplayTime=99999999)
        begin["ticks"] = 77
        locate.update(ticks=78, displayTime=99999999)
        end.update(ticks=85, displayTime=99999999)
        for name, ticks in (("located", 78), ("projected", 85)):
            view = resumed["views"][name]
            view.update(ticks=ticks, displayTime=99999999)
            for eye in view["views"]:
                eye["position"][1] = 1.4
        color = resumed["color"]
        for event in color["events"]:
            event["ticks"] += 15
        color["events"][0]["index"] = 1
        color["events"][2]["texture"] = 302
        color["projection"]["ticks"] = 85
        formats = resumed["formats"]
        formats["transfer"].update(ticks=color["events"][2]["ticks"], texture=302)
        formats["resources"]["producer"]["key"] = fresh.copy()
        write = formats["resources"]["write"]
        write["ticks"] = color["events"][2]["ticks"]
        write["target"]["texture"] = 302
        record = dict(pinsSha256=pins, lostEvents=0, boundary=boundary, stale=stale, resumed=resumed)
        if focus is not None:
            record["focusChange"] = edge.copy()
            resumed["projection"] = dict(submit["projection"], state=focus)
        return pins, record

    def pin_recovery(self, record):
        data = json.dumps(record).encode()
        (self.base / "recovery.json").write_bytes(data)
        return sha(data)

    def capture_recovery(self, focus=None):
        pins, record = self.recovery(focus)
        recovery_pin = self.pin_recovery(record)
        journal = self.capture()
        events = journal["events"]
        events[4]["ticks"] = self.docs["visibility.json"]["ticks"]
        grids = {eye: grid(eye, 9, 99999999, 2) for eye in "LR"}
        pixels = self.surface(grids, 8192)
        (self.base / "recovered.bgra").write_bytes(pixels)
        events.insert(5, dict(events[4], kind="recovered", frameId=1203, ticks=86,
                              pitch=8192, sha256=sha(pixels)))
        for sequence, event in enumerate(events, 1):
            event["sequence"] = sequence
        old = self.docs["submission.json"]["key"]
        fresh = record["resumed"]["frame"]["key"]
        projections = [dict(old, frame=6, predictedDisplayTime=66666666), old, fresh,
                       dict(fresh, frame=10, predictedDisplayTime=111111110)]

        def verify(observer, frames, pin=recovery_pin):
            data = json.dumps(observer).encode()
            (self.base / "observer.json").write_bytes(data)
            return collector.verify_collection(self.base, pins, sha(data), frames, recovery_sha256=pin)

        return journal, projections, verify

    def test_recovery_focus_handoff(self):
        baseline = copy.deepcopy(self.docs)
        for state in ("FOCUSED", "VISIBLE"):
            with self.subTest(resumed=state):
                self.docs = copy.deepcopy(baseline)
                journal, frames, verify = self.capture_recovery(state)
                result = verify(journal, frames)
                self.assertEqual(result["recoveredSubmission"], frames[2])
                self.assertEqual(result["recoveredCompositorFrameId"], 1203)
                self.assertFalse(result["openXRBindingVerified"])

    def test_rehashed_focus_handoff(self):
        _, record = self.recovery("FOCUSED")
        for patch, reason in (
            (dict(ticks=70), "session event order"),
            (dict(ticks=72), "boundary chronology"),
            (dict(session=82), "session transition"),
            (dict(state="VISIBLE"), "session transition"),
            (dict(state="SYNCHRONIZED"), "session transition"),
            (dict(state="LOSS_PENDING"), "session transition"),
        ):
            docs, changed = copy.deepcopy((self.docs, record))
            docs["lifecycle.json"]["events"][5].update(patch)
            changed["focusChange"].update(patch)
            pins = changed["pinsSha256"] = self.save(docs)
            with self.subTest(patch=patch), self.assertRaisesRegex(ValueError, reason):
                evidence.replay(self.base, pins, recovery_sha256=self.pin_recovery(changed))

        pins = self.save(self.docs)
        for case in ("missing", "null", "mismatch", "stale projection"):
            changed = copy.deepcopy(record)
            if case == "missing":
                del changed["focusChange"]
            elif case == "null":
                changed["focusChange"] = None
            elif case == "mismatch":
                changed["focusChange"]["ticks"] = 72
            else:
                changed["resumed"]["projection"]["state"] = "VISIBLE"
            with self.subTest(case=case), self.assertRaises(ValueError):
                evidence.replay(self.base, pins, recovery_sha256=self.pin_recovery(changed))

        for at in (5, 6):
            docs = copy.deepcopy(self.docs)
            del docs["lifecycle.json"]["events"][at]
            pins = record["pinsSha256"] = self.save(docs)
            with self.subTest(missing=at), self.assertRaisesRegex(ValueError, "session history"):
                evidence.replay(self.base, pins, recovery_sha256=self.pin_recovery(record))

    def test_focus_must_hold_through_recovered_submission(self):
        _, record = self.recovery("FOCUSED")
        for tick in (73, 78, 85):
            docs = copy.deepcopy(self.docs)
            docs["lifecycle.json"]["events"][6]["ticks"] = tick
            pins = record["pinsSha256"] = self.save(docs)
            with self.subTest(tick=tick), self.assertRaisesRegex(ValueError, "outside visible"):
                evidence.replay(self.base, pins, recovery_sha256=self.pin_recovery(record))

    def test_early_focus_drop_requires_explicit_recovery_edge(self):
        pins, record = self.recovery("VISIBLE")
        del record["focusChange"]
        record["resumed"]["projection"]["state"] = "FOCUSED"
        with self.assertRaisesRegex(ValueError, "outside visible"):
            evidence.replay(self.base, pins, recovery_sha256=self.pin_recovery(record))

    def test_first_presentation_must_precede_visibility_loss(self):
        for ticks in (71, 80):
            self.docs["lifecycle.json"]["events"][5]["ticks"] = ticks
            with self.subTest(ticks=ticks), self.assertRaisesRegex(ValueError, "session event order"):
                evidence.replay(self.base, self.save(self.docs))

    def end_trace(self, recovering=True):
        recovery_pin = None
        if recovering:
            journal, _, _ = self.capture_recovery("FOCUSED")
            recovery_pin = sha((self.base / "recovery.json").read_bytes())
        else:
            self.save(self.docs)
            journal = self.capture()
        pins = sha((self.base / "pins.json").read_bytes())
        data = json.dumps(journal).encode()
        (self.base / "observer.json").write_bytes(data)
        history = self.docs["lifecycle.json"]["events"]
        trace = dict(pinsSha256=pins, journalSha256=sha(data), recoverySha256=recovery_pin,
                     lostEvents=0, begin=history[2], end=history[-1], calls=[])
        ticks = (58, 69, 74, 85, 89) if recovering else (58, 70, 74, 85, 89)
        for number, tick in enumerate(ticks, 6):
            display = number * 11111111
            key = dict(self.docs["submission.json"]["key"], frame=number,
                       generation=2 if recovering and number >= 9 else 1, predictedDisplayTime=display)
            layers = [] if recovering and number == 8 else [
                dict(space=91, swapchain=101, slices=[0, 1], type="PROJECTION")]
            trace["calls"].append(dict(call="xrEndFrame", session=81, key=key, ticks=tick,
                                       result=0, displayTime=display, blend="OPAQUE", layers=layers))

        def verify(record, first=6, last=10, pin=None, cycles_pin=None, images_pin=None, renders_pin=None):
            raw = json.dumps(record).encode()
            (self.base / "end-frames.json").write_bytes(raw)
            return collector.verify_d3d11_trace(
                self.base, pins_sha256=pins, journal_sha256=sha(data), trace_sha256=pin or sha(raw),
                first_frame=first, last_frame=last, recovery_sha256=recovery_pin, cycles_sha256=cycles_pin,
                images_sha256=images_pin, renders_sha256=renders_pin)

        return trace, verify

    def frame_cycles(self, recovering=True):
        trace, replay = self.end_trace(recovering)
        calls = trace["calls"]
        del calls[0]  # independently bounded interval 7..10
        for i in (1, 3):
            calls[i]["layers"] = []

        def empty(row, start, render):
            time = row["displayTime"]
            return dict(key=row["key"].copy(), outcome="Skipped", events=[
                dict(session=81, ticks=start, call="xrWaitFrame", result=0,
                     predictedDisplayTime=time, shouldRender=render),
                dict(session=81, ticks=start+1, call="xrBeginFrame", result=0),
                dict(session=81, ticks=row["ticks"], call="xrEndFrame", result=0,
                     displayTime=time, layers=0)])

        selected = dict(copy.deepcopy(self.docs["frame.json"]), outcome="Submitted")
        later = copy.deepcopy(selected)
        later["key"] = calls[2]["key"].copy()
        for event, tick in zip(later["events"], (76, 77, 78, 85)):
            event["ticks"] = tick
            for field in ("displayTime", "predictedDisplayTime"):
                if field in event:
                    event[field] = 99999999
        packet = dict(endFramesSha256=sha(json.dumps(trace).encode()), lostEvents=0,
                      cycles=[selected, empty(calls[1], 72, recovering), later, empty(calls[3], 87, False)])

        def verify(data, pin=None, images_pin=None, renders_pin=None):
            encoded = json.dumps(data).encode()
            (self.base / "frame-cycles.json").write_bytes(encoded)
            return replay(trace, first=7, cycles_pin=pin or sha(encoded), images_pin=images_pin, renders_pin=renders_pin)

        return packet, verify

    @staticmethod
    def choose_target(image, index):
        texture = (301, 302, 303)[index]
        image["events"][0]["index"] = index
        image["events"][2]["texture"] = texture
        image["transfer"]["texture"] = texture
        image["resources"]["write"]["target"]["texture"] = texture

    def image_series(self, recovering=False):
        packet, replay = self.frame_cycles(recovering)
        frames = packet["cycles"]
        color, formats = self.docs["color.json"], self.docs["formats.json"]
        first = copy.deepcopy(dict(key=color["key"], events=color["events"], projection=color["projection"],
                                   transfer=formats["transfer"], resources=formats["resources"]))
        later = copy.deepcopy(first)
        later["key"] = frames[2]["key"].copy()
        later["resources"]["producer"]["key"] = later["key"].copy()
        for event in later["events"]:
            event["ticks"] += 15
        later["transfer"]["ticks"] = later["resources"]["write"]["ticks"] = later["events"][2]["ticks"]
        later["projection"]["ticks"] = 85
        if recovering:
            self.choose_target(later, 1)
        images = [first, dict(key=frames[1]["key"], events=[]),
                  later, dict(key=frames[3]["key"], events=[])]
        series = dict(frameCyclesSha256=sha(json.dumps(packet).encode()), lostEvents=0, images=images)

        def verify(data, pin=None, renders_pin=None):
            raw = json.dumps(data).encode()
            (self.base / "image-series.json").write_bytes(raw)
            return replay(packet, images_pin=pin or sha(raw), renders_pin=renders_pin)

        return series, verify

    def render_series(self, recovering=False):
        # Reserve a separate tick for the borrowed Render return before each copy.
        events = self.docs["color.json"]["events"]
        events[2]["ticks"], events[3]["ticks"] = 67, 68
        self.docs["formats.json"]["transfer"]["ticks"] = 67
        self.docs["formats.json"]["resources"]["write"]["ticks"] = 67
        images, replay = self.image_series(recovering)
        renders = []
        for i, image in enumerate(images["images"]):
            key = image["key"]
            if i in (1, 3):
                renders.append(dict(key=key.copy(), calls=[]))
                continue
            record = copy.deepcopy(self.docs["views.json"])
            record["key"] = key.copy()
            if i == 2:
                for stage, ticks in (("located", 78), ("projected", 85)):
                    record[stage].update(ticks=ticks, displayTime=99999999)
                    for eye in record[stage]["views"]:
                        eye["position"][1] = 1.4
            frame = dict(generation=2 if recovering and i else 1, number=7+i,
                         displayTime=99999999 if i else 77777777)
            record["calls"] = [dict(call="StereoSource::Render", ticks=81 if i else 66,
                                    frame=frame, views=copy.deepcopy(record["located"]["views"]),
                                    eyes=[401, 402])]
            renders.append(record)
        series = dict(imageSeriesSha256=sha(json.dumps(images).encode()), lostEvents=0, renders=renders)

        def verify(data, pin=None):
            raw = json.dumps(data).encode()
            (self.base / "render-series.json").write_bytes(raw)
            return replay(images, renders_pin=pin or sha(raw))

        return series, verify

    def test_stereo_render_series(self):
        for recovering in (False, True):
            series, verify = self.render_series(recovering)
            result = verify(series)
            self.assertEqual(result["renderSeriesSha256"], sha(json.dumps(series).encode()))
            self.assertEqual((result["stereoRenders"], result["stereoWrites"]), (2, 2))
            self.assertFalse(result["openXRBindingVerified"])
            with self.assertRaisesRegex(ValueError, "render-series.json"):
                verify(series, pin="0"*64)

    def test_render_series_requires_each_image_cycle(self):
        trace, end_only = self.end_trace(False)
        with self.assertRaisesRegex(ValueError, "requires image series"):
            end_only(trace, renders_pin="f"*64)
        series, verify = self.render_series(True)
        rows = series["renders"]
        for field, value in (("imageSeriesSha256", "0"*64), ("lostEvents", False),
                             ("renders", rows[:-1]), ("renders", rows[::-1])):
            with self.subTest(field=field), self.assertRaises(ValueError):
                verify(dict(series, **{field: value}))
        for i, count in ((0, 0), (1, 1), (2, 2), (3, 1)):
            changed = copy.deepcopy(series)
            changed["renders"][i]["calls"] = rows[0]["calls"] * count
            with self.subTest(index=i), self.assertRaisesRegex(ValueError, "render call count|render on skipped"):
                verify(changed)

    def test_repinned_render_return(self):
        series, verify = self.render_series(True)
        call = series["renders"][2]["calls"][0]
        for patch in (dict(ticks=80), dict(ticks=82), dict(ticks=True), dict(eyes=[402, 401]),
                      dict(eyes=[401, 302]), dict(eyes=[401, 401]), dict(call="WriteStereo"),
                      dict(frame=dict(call["frame"], generation=1)),
                      dict(frame=dict(call["frame"], number=8)),
                      dict(frame=dict(call["frame"], displayTime=88888888))):
            changed = copy.deepcopy(series)
            changed["renders"][2]["calls"][0].update(patch)
            with self.subTest(patch=patch), self.assertRaises(ValueError):
                verify(changed)
        for i in (0, 2):
            changed = copy.deepcopy(series)
            row = changed["renders"][i]
            for views in (row["located"]["views"], row["calls"][0]["views"], row["projected"]["views"]):
                views[0]["position"][1] = 1.7
            with self.subTest(witness=i), self.assertRaisesRegex(ValueError, "different (selected|resumed) views"):
                verify(changed)

    def test_unwitnessed_render_geometry(self):
        series, verify = self.render_series()
        for stage in ("located", "render", "projected"):
            for field in ("position", "orientation", "fov"):
                changed = copy.deepcopy(series)
                row = changed["renders"][2]
                sample = row["calls"][0] if stage == "render" else row[stage]
                sample["views"][1][field][0] += 0.01
                with self.subTest(stage=stage, field=field), self.assertRaises(ValueError):
                    verify(changed)
        for field, value in (("space", 92), ("session", 82), ("displayTime", 77777777), ("ticks", 63)):
            changed = copy.deepcopy(series)
            changed["renders"][2]["located"][field] = value
            with self.subTest(field=field), self.assertRaisesRegex(ValueError, "located view"):
                verify(changed)

    def test_serial_color_reuse_and_recovery(self):
        for recovering in (False, True):
            series, verify = self.image_series(recovering)
            result = verify(series)
            self.assertEqual(result["imageSeriesSha256"], sha(json.dumps(series).encode()))
            self.assertEqual(result["stereoWrites"], 2)
            self.assertEqual(result["distinctTargets"], 2 if recovering else 1)
            self.assertFalse(result["openXRBindingVerified"])
            with self.assertRaisesRegex(ValueError, "image-series.json"):
                verify(series, pin="0"*64)

    def test_image_series_requires_complete_cycles(self):
        trace, end_only = self.end_trace(False)
        with self.assertRaisesRegex(ValueError, "requires frame cycles"):
            end_only(trace, images_pin="f"*64)
        series, verify = self.image_series(True)
        images = series["images"]
        for field, value in (("lostEvents", False), ("frameCyclesSha256", "f"*64),
                             ("images", images[:-1]), ("images", images + images[:1]),
                             ("images", list(reversed(images)))):
            with self.subTest(field=field), self.assertRaises(ValueError):
                verify(dict(series, **{field: value}))
        for i in (1, 3):
            changed = copy.deepcopy(series)
            changed["images"][i]["events"] = images[0]["events"][:1]
            with self.subTest(skip=i), self.assertRaisesRegex(ValueError, "image work on skipped"):
                verify(changed)

    def test_repinned_serial_image_ownership(self):
        series, verify = self.image_series()
        for i, patch in (
            (0, dict(ticks=78)), (0, dict(index=1)), (0, dict(session=82)),
            (1, dict(result=1)), (1, dict(call="xrAcquireSwapchainImage")),
            (2, dict(ticks=80)), (2, dict(texture=302)), (2, dict(slices=[1, 0])),
            (3, dict(ticks=85)), (3, dict(swapchain=102)), (3, dict(result=False)),
        ):
            changed = copy.deepcopy(series)
            changed["images"][2]["events"][i].update(patch)
            with self.subTest(event=i, patch=patch), self.assertRaises(ValueError):
                verify(changed)
        for i in range(4):
            changed = copy.deepcopy(series)
            del changed["images"][2]["events"][i]
            with self.subTest(missing=i), self.assertRaisesRegex(ValueError, "event count"):
                verify(changed)

    def test_reused_descriptors_and_witness_agreement(self):
        series, verify = self.image_series()
        later = series["images"][2]
        for name, patch in (("producer", dict(key=series["images"][0]["key"])),
                            ("write", dict(removedReason=-1))):
            changed = copy.deepcopy(series)
            changed["images"][2]["resources"][name].update(patch)
            with self.subTest(record=name), self.assertRaises(ValueError):
                verify(changed)
        for role in ("left", "right"):
            changed = copy.deepcopy(series)
            changed["images"][2]["resources"]["write"][role]["bindFlags"] = 32
            with self.subTest(role=role), self.assertRaisesRegex(ValueError, "changed texture descriptor"):
                verify(changed)
        # Typed and typeless are both individually legal for an RGBA8 copy.
        # One live texture identity cannot switch between them on reacquisition.
        later["transfer"]["storage"] = 28
        later["resources"]["write"]["target"]["storage"] = 28
        with self.assertRaisesRegex(ValueError, "changed texture descriptor"):
            verify(series)
        self.choose_target(later, 0)
        self.assertEqual(verify(series)["distinctTargets"], 2)
        series, verify = self.image_series(True)
        for i in (0, 2):
            changed = copy.deepcopy(series)
            self.choose_target(changed["images"][i], 0)
            with self.subTest(witness=i), self.assertRaisesRegex(ValueError, "different witnessed color"):
                verify(changed)

    def test_frame_cycle_inventory(self):
        for recovering in (False, True):
            with self.subTest(recovering=recovering):
                packet, verify = self.frame_cycles(recovering)
                result = verify(packet)
                self.assertEqual(result["frameCyclesSha256"], sha(json.dumps(packet).encode()))
                self.assertEqual(result["endFrameCount"], 4)
                self.assertEqual(result["projectionCount"], 2)
                self.assertEqual(result["runtimeSkips"], 1 if recovering else 2)
                self.assertEqual(result["key"]["frame"], 7)
                if recovering:
                    self.assertEqual(result["recoveredSubmission"]["frame"], 9)
                with self.assertRaisesRegex(ValueError, "frame-cycles.json"):
                    verify(packet, pin="f" * 64)

    def test_repinned_cycle_obligations(self):
        packet, verify = self.frame_cycles()
        cycles = packet["cycles"]
        for field, value in (("lostEvents", False), ("endFramesSha256", "0" * 64),
                             ("cycles", cycles[:-1]), ("cycles", cycles + [cycles[-1]]),
                             ("cycles", list(reversed(cycles)))):
            with self.subTest(field=field), self.assertRaises(ValueError):
                verify(dict(packet, **{field: value}))
        for index, event, patch in (
            (0, 0, dict(ticks=60)), (0, 1, dict(result=1)),
            (1, 0, dict(shouldRender=False)), (1, 0, dict(ticks=71)),
            (1, 1, dict(session=82)), (1, 2, dict(layers=1)),
            (2, 0, dict(ticks=75)), (2, 2, dict(positionValid=False)),
            (3, 0, dict(ticks=85)), (3, 0, dict(shouldRender=True)),
            (3, 0, dict(shouldRender=0)), (3, 0, dict(predictedDisplayTime=99999999)),
            (3, 1, dict(result=-1)), (3, 1, dict(call="xrWaitFrame")),
            (3, 2, dict(displayTime=99999999)), (3, 2, dict(ticks=90)),
        ):
            changed = copy.deepcopy(packet)
            changed["cycles"][index]["events"][event].update(patch)
            with self.subTest(index=index, event=event, patch=patch), self.assertRaises(ValueError):
                verify(changed)
        for i in range(4):
            changed = copy.deepcopy(packet)
            del changed["cycles"][i]["events"][1]
            with self.subTest(missing_begin=i), self.assertRaises(ValueError):
                verify(changed)

    def test_unwitnessed_cycle_and_legacy_limits(self):
        packet, verify = self.frame_cycles(False)
        for event, patch in ((0, dict(shouldRender=False)), (2, dict(space=92)),
                             (2, dict(viewCount=1)), (3, dict(projectionSlices=[1, 0]))):
            changed = copy.deepcopy(packet)
            changed["cycles"][2]["events"][event].update(patch)
            with self.subTest(patch=patch), self.assertRaises(ValueError):
                verify(changed)
        # An empty end by itself is insufficient to establish a runtime skip.
        trace, replay = self.end_trace(False)
        trace["calls"][-1]["layers"] = []
        with self.assertRaisesRegex(ValueError, "end trace call"):
            replay(trace)

    def test_pinned_end_traces(self):
        for recovering in (False, True):
            with self.subTest(recovering=recovering):
                trace, verify = self.end_trace(recovering)
                result = verify(trace)
                self.assertEqual(sha(json.dumps(trace).encode()), result["endFramesSha256"])
                self.assertEqual(result["endFrameCount"], 5)
                self.assertEqual(result["projectionCount"], 4 if recovering else 5)
                self.assertEqual(result["key"], trace["calls"][1]["key"])
                if recovering:
                    self.assertEqual(result["recoveredSubmission"], trace["calls"][3]["key"])
                self.assertFalse(result["openXRBindingVerified"])
                with self.assertRaisesRegex(ValueError, "end-frames.json"):
                    verify(trace, pin="f" * 64)

    def test_end_trace_inventory(self):
        trace, verify = self.end_trace()
        for index in range(5):
            altered = copy.deepcopy(trace)
            del altered["calls"][index]
            with self.subTest(missing=index), self.assertRaisesRegex(ValueError, "count"):
                verify(altered)
        with self.assertRaisesRegex(ValueError, "identity"):
            verify(trace, first=5, last=9)
        with self.assertRaisesRegex(ValueError, "outside trace"):
            verify(dict(trace, calls=trace["calls"][:3]), last=8)
        for field, value in (("pinsSha256", "f"*64), ("journalSha256", "f"*64),
                             ("recoverySha256", None), ("lostEvents", False),
                             ("begin", dict(trace["begin"], session=82)),
                             ("end", dict(trace["end"], ticks=96))):
            with self.subTest(field=field), self.assertRaises(ValueError):
                verify(dict(trace, **{field: value}))

    def test_repinned_end_calls(self):
        trace, verify = self.end_trace()
        calls = trace["calls"]
        layer = calls[0]["layers"][0]
        for index, patch in (
            (0, dict(ticks=61)), (0, dict(session=82)), (0, dict(result=False)),
            (0, dict(key=dict(calls[0]["key"], startTicks=31))),
            (1, dict(ticks=70)), (1, dict(key=dict(calls[1]["key"], predictedDisplayTime=77777778))),
            (2, dict(layers=[layer])), (2, dict(ticks=73)),
            (2, dict(key=dict(calls[2]["key"], generation=2))),
            (3, dict(ticks=86)), (3, dict(key=dict(calls[3]["key"], generation=1))),
            (3, dict(displayTime=88888888)), (4, dict(ticks=85)), (4, dict(ticks=93)),
            (4, dict(key=calls[3]["key"])), (4, dict(result=1)), (4, dict(blend="ADDITIVE")),
            (4, dict(layers=[])), (4, dict(layers=[dict(layer, space=92)])),
            (4, dict(layers=[dict(layer, swapchain=102)])), (4, dict(layers=[dict(layer, slices=[1, 0])])),
        ):
            changed = copy.deepcopy(trace)
            changed["calls"][index].update(patch)
            with self.subTest(index=index, patch=patch), self.assertRaises(ValueError):
                verify(changed)

    def test_end_trace_preserves_unwitnessed_collision(self):
        trace, verify = self.end_trace()
        # Frame 6 left collides with frame 9 right. Supplying only the
        # selected and resumed projections would hide this ambiguity.
        earlier = trace["calls"][0]
        earlier["displayTime"] = earlier["key"]["predictedDisplayTime"] = 66068061
        with self.assertRaisesRegex(ValueError, "ambiguous"):
            verify(trace)

    def test_end_trace_requires_recovery_after_change(self):
        self.docs["space.json"]["changes"] = [
            dict(session=81, type="LOCAL", ticks=59, changeTime=88888888)]
        trace, verify = self.end_trace(False)
        with self.assertRaisesRegex(ValueError, "unhandled LOCAL"):
            verify(trace)

    def test_two_observed_presentations(self):
        journal, frames, verify = self.capture_recovery()
        result = verify(journal, frames)
        self.assertEqual((result["key"], result["recoveredSubmission"]), tuple(frames[1:3]))
        self.assertEqual((result["compositorFrameId"], result["recoveredCompositorFrameId"]), (1200, 1203))
        self.assertEqual(result["recoveredPresentationTicks"], 86)
        self.assertFalse(result["openXRBindingVerified"])
        with self.assertRaisesRegex(ValueError, "wrong observer journal"):
            verify(journal, frames, None)
        with self.assertRaisesRegex(ValueError, "recovery.json"):
            verify(journal, frames, "0" * 64)
        with self.assertRaisesRegex(ValueError, "wrong observer journal"):
            verify(dict(journal, events=journal["events"][:5] + journal["events"][6:]), frames)
        with self.assertRaisesRegex(ValueError, "ownership"):
            collector.identify(frames, self.docs["visibility.json"]["eyes"])

    def test_repinned_recovery_journal(self):
        journal, frames, verify = self.capture_recovery()
        for field, value, reason in (
            ("sequence", 5, "gap"), ("kind", "present", "unexpected scene"),
            ("frameId", 1200, "stale compositor"), ("frameId", True, "integer"),
            ("ticks", 85, "outside visible"), ("ticks", 90, "clock"),
            ("compositor", journal["server"], "foreign compositor"),
            ("luid", "1122334455667788", "adapter"), ("pitch", 8448, "surface"),
            ("sha256", journal["events"][4]["sha256"], "recovered.bgra"),
        ):
            changed = copy.deepcopy(journal)
            changed["events"][5][field] = value
            with self.subTest(field=field, value=value), self.assertRaisesRegex(ValueError, reason):
                verify(changed, frames)
        self.docs["lifecycle.json"]["events"][5]["ticks"] = 86
        journal, frames, verify = self.capture_recovery()
        with self.assertRaisesRegex(ValueError, "outside visible"):
            verify(journal, frames)

    def test_recovery_projection_list(self):
        journal, frames, verify = self.capture_recovery()
        earlier, old, fresh, later = frames
        # This earlier left eye and the recovered right eye both encode 0x3f4f.
        collision = dict(earlier, predictedDisplayTime=66068061)
        self.assertEqual(grid("L", 6, 66068061), grid("R", 9, 99999999, 2))
        for reason, changed in (
            ("ambiguous", [collision, old, fresh, later]),
            ("ownership", [earlier, old, later]),
            ("ownership", [old, dict(old, frame=8, predictedDisplayTime=88888888), fresh]),
            ("ownership", [old, fresh, dict(later, generation=3)]),
            ("ownership", [old, dict(fresh, startTicks=31)]),
            ("unsubmitted", [earlier, old]),
        ):
            with self.subTest(frames=changed), self.assertRaisesRegex(ValueError, reason):
                verify(journal, changed)

    def test_repinned_recovery_pixels(self):
        journal, frames, verify = self.capture_recovery()
        fresh = {eye: grid(eye, 9, 99999999, 2) for eye in "LR"}
        for label, grids in (
            ("stale", {eye: grid(eye) for eye in "LR"}),
            ("mixed", dict(fresh, R=grid("R"))),
            ("swapped", dict(L=fresh["R"], R=fresh["L"])),
            ("later", {eye: grid(eye, 10, 111111110, 2) for eye in "LR"}),
        ):
            pixels = self.surface(grids, 8192)
            (self.base / "recovered.bgra").write_bytes(pixels)
            journal["events"][5]["sha256"] = sha(pixels)
            with self.subTest(label=label), self.assertRaisesRegex(ValueError, "wrong recovery|unsubmitted"):
                verify(journal, frames)

    def test_local_recovery(self):
        pins, record = self.recovery()
        pin = self.pin_recovery(record)
        self.assertNotIn("recoveredSubmission", evidence.replay(self.base, pins))
        result = evidence.replay(self.base, pins, recovery_sha256=pin)
        self.assertEqual(result["key"], self.docs["visibility.json"]["key"])
        self.assertEqual(result["recoveredSubmission"],
                         dict(result["key"], generation=2, frame=9, predictedDisplayTime=99999999))
        self.assertEqual(result["recoverySha256"], pin)
        self.assertFalse(result["openXRBindingVerified"])
        (self.base / "recovery.json").write_bytes(b"{}")
        with self.assertRaisesRegex(ValueError, "recovery.json"):
            evidence.replay(self.base, pins, recovery_sha256=pin)

    def test_local_recovery_requires_effective_change(self):
        _, record = self.recovery()
        changes = self.docs["space.json"]["changes"]
        changes[0]["changeTime"] += 1
        for events, reason in ((changes, "early LOCAL"), ([], "no pending")):
            self.docs["space.json"]["changes"] = events
            pins = record["pinsSha256"] = self.save(self.docs)
            with self.assertRaisesRegex(ValueError, reason):
                evidence.replay(self.base, pins, recovery_sha256=self.pin_recovery(record))

    def test_recovery_requires_continuous_visibility(self):
        _, record = self.recovery()
        self.docs["lifecycle.json"]["events"][5]["ticks"] = 84
        pins = record["pinsSha256"] = self.save(self.docs)
        with self.assertRaisesRegex(ValueError, "outside visible interval"):
            evidence.replay(self.base, pins, recovery_sha256=self.pin_recovery(record))

    def test_repinned_recovery(self):
        pins, record = self.recovery()
        cases = {
            "pinsSha256": "0" * 64, "lostEvents": False,
            "boundary.key.generation": 2, "boundary.key.frame": 9,
            "boundary.events.0.shouldRender": False, "boundary.events.0.ticks": 71,
            "boundary.events.1.session": 82, "boundary.events.2.layers": 1,
            "boundary.events.2.result": -1, "boundary.outcome": "Submitted",
            "boundary.events": record["boundary"]["events"] + [record["resumed"]["color"]["events"][0]],
            "stale.generation": 2, "stale.frame": 8, "stale.ticks": 74, "stale.outcome": "Skipped",
            "stale.events": [record["resumed"]["frame"]["events"][0]],
            "resumed.submitted": 90, "resumed.projection.blend": "ADDITIVE",
            "resumed.frame.key.generation": 3, "resumed.frame.key.predictedDisplayTime": 88888888,
            "resumed.frame.key.epoch": 1, "resumed.frame.events.0.ticks": 75,
            "resumed.frame.events.2.space": 92, "resumed.frame.events.3.session": 82,
            "resumed.views.projected.views.0.position.1": 1.6, "resumed.views.key.generation": 1,
            "resumed.color.chain.textures.0": 304, "resumed.color.events.3.ticks": 85,
            "resumed.color.events.0.index": 2, "resumed.color.projection.subImages.1.imageArrayIndex": 0,
            "resumed.formats.data.values.0": 87, "resumed.formats.transfer.device": 36,
            "resumed.formats.resources.producer.key": self.docs["submission.json"]["key"],
            "resumed.formats.resources.write.target.texture": 303,
        }
        for path, value in cases.items():
            with self.subTest(path=path), self.assertRaises(ValueError):
                changed = copy.deepcopy(record)
                node = changed
                *parents, leaf = path.split(".")
                for part in parents:
                    node = node[int(part) if isinstance(node, list) else part]
                node[int(leaf) if isinstance(node, list) else leaf] = value
                evidence.replay(self.base, pins, recovery_sha256=self.pin_recovery(changed))

    def test_pinned_local_space(self):
        for api, pin in (
            ("d3d11", "2b1486aa7c998c393c8a9ae888255c98d22444fe3ff19d7af92e18f52cdfa040"),
            ("d3d12", "510c13d8e4aec81b1ca5fa5ba466500802b3c349b390b9aa84d9b237d10883db"),
        ):
            if api == "d3d12":
                self.configure_v5()
            pins = self.save(self.docs)
            result = evidence.replay(self.base, pins)
            self.assertEqual((api, pin, False),
                             (result["api"], result["spaceSha256"], result["openXRBindingVerified"]))
            # Recycle the numeric space ID under a different session.
            docs = copy.deepcopy(self.docs)
            space = docs["space.json"]
            space["create"]["session"] = space["destroy"]["session"] = 82
            (self.base / "space.json").write_bytes(json.dumps(space).encode())
            with self.assertRaisesRegex(ValueError, "invalid evidence space.json"):
                evidence.replay(self.base, pins)
            with self.assertRaisesRegex(ValueError, "LOCAL creation"):
                evidence.replay(self.base, self.save(docs))

    def test_rehashed_local_lifetime(self):
        for stage, field, value in (
            ("key", "generation", 2), ("create", "space", 92), ("create", "result", False),
            ("create", "type", "STAGE"), ("create", "position", [0, 1, 0]),
            ("create", "orientation", [0, 0, 1, 0]), ("create", "ticks", 50),
            ("create", "ticks", 52), ("destroy", "ticks", 96), ("destroy", "ticks", 100),
            ("destroy", "result", -1), ("destroy", "session", 82), ("destroy", "space", 92),
        ):
            with self.subTest(stage=stage, field=field, value=value), self.assertRaises(ValueError):
                docs = copy.deepcopy(self.docs)
                docs["space.json"][stage][field] = value
                evidence.replay(self.base, self.save(docs))
        for field, tick in (("created", 53), ("destroyed", 95)):
            docs = copy.deepcopy(self.docs)
            docs["color.json"]["chain"][field] = tick
            if field == "created":
                # Keep the format observation consistent to isolate lifetime order.
                docs["formats.json"]["create"]["ticks"] = tick
            with self.assertRaisesRegex(ValueError, "reference space lifetime"):
                evidence.replay(self.base, self.save(docs))

    def test_local_change_boundary(self):
        # Signed XrTime is independent of the poll observer's ticks.
        pending = dict(session=81, type="LOCAL", ticks=59, changeTime=77777778)
        self.docs["space.json"]["changes"] = [pending]
        result = evidence.replay(self.base, self.save(self.docs))
        self.assertEqual(77777777, result["key"]["predictedDisplayTime"])
        for change in (dict(changeTime=77777777), dict(changeTime=77777776),
                       dict(changeTime=True), dict(ticks=52), dict(ticks=57), dict(ticks=61),
                       dict(session=82), dict(type="VIEW")):
            with self.subTest(change=change), self.assertRaises(ValueError):
                docs = copy.deepcopy(self.docs)
                docs["space.json"]["changes"][0].update(change)
                evidence.replay(self.base, self.save(docs))
        docs = copy.deepcopy(self.docs)
        docs["space.json"]["changes"].append(dict(pending, ticks=60, changeTime=88888888))
        with self.assertRaisesRegex(ValueError, "overlapping LOCAL"):
            evidence.replay(self.base, self.save(docs))
        self.configure_v5()
        with self.assertRaisesRegex(ValueError, "D3D12 LOCAL retirement"):
            evidence.replay(self.base, self.save(self.docs))

    def test_pinned_session_history(self):
        for api, pin in (
            ("d3d11", "8b4c9cafc0d7b2badc161b8bd667885652a3b1a7095984bbc60a745ca73487a1"),
            ("d3d12", "2d747942c4c144c42be7852022dcef698f43e252cc6b096f0f5180820e88a2f7"),
        ):
            if api == "d3d12":
                self.configure_v5()
            pins = self.save(self.docs)
            result = evidence.replay(self.base, pins)
            self.assertEqual((api, pin, False),
                             (result["api"], result["lifecycleSha256"], result["openXRBindingVerified"]))

            # Retain valid frame, graphics, color and presentation evidence.
            # Substitute a different session's entire history, then re-pin it.
            docs = copy.deepcopy(self.docs)
            history = docs["lifecycle.json"]
            for event in history["events"]:
                event["session"] = 82
            (self.base / "lifecycle.json").write_bytes(json.dumps(history).encode())
            with self.assertRaisesRegex(ValueError, "invalid evidence lifecycle.json"):
                evidence.replay(self.base, pins)
            with self.assertRaisesRegex(ValueError, "session transition"):
                evidence.replay(self.base, self.save(docs))

    def test_rehashed_session_transitions(self):
        for index, field, value in (
            (0, "ticks", 50), (1, "state", "LOSS_PENDING"), (1, "session", 82),
            (2, "ticks", 52), (2, "result", False), (2, "configuration", "PRIMARY_MONO"),
            (3, "state", "VISIBLE"), (4, "ticks", 61), (4, "state", "SYNCHRONIZED"),
            (5, "ticks", 70), (6, "state", "EXITING"), (7, "result", -1),
            (7, "ticks", 100), (7, "session", 82),
        ):
            with self.subTest(index=index, field=field, value=value), self.assertRaisesRegex(
                    ValueError, "session"):
                docs = copy.deepcopy(self.docs)
                docs["lifecycle.json"]["events"][index][field] = value
                evidence.replay(self.base, self.save(docs))
        for lost in (1, False):
            docs = copy.deepcopy(self.docs)
            docs["lifecycle.json"]["lostEvents"] = lost
            with self.assertRaisesRegex(ValueError, "session event loss"):
                evidence.replay(self.base, self.save(docs))
        docs = copy.deepcopy(self.docs)
        docs["lifecycle.json"]["key"]["generation"] = 2
        with self.assertRaisesRegex(ValueError, "different lifecycle frame"):
            evidence.replay(self.base, self.save(docs))
        docs = copy.deepcopy(self.docs)
        docs["submission.json"]["projection"]["state"] = "FOCUSED"
        with self.assertRaisesRegex(ValueError, "session history"):
            evidence.replay(self.base, self.save(docs))
        # A visibility interruption inside the selected frame cannot be
        # hidden by returning to VISIBLE before the projection.
        docs = copy.deepcopy(self.docs)
        docs["lifecycle.json"]["events"][5:5] = [
            dict(session=81, ticks=68, state="SYNCHRONIZED"),
            dict(session=81, ticks=69, state="VISIBLE")]
        with self.assertRaisesRegex(ValueError, "session history"):
            evidence.replay(self.base, self.save(docs))

    def test_v5_exit_request_requires_both_observations(self):
        self.configure_v5()
        for index in (5, 6, 7, 9, 10):
            with self.subTest(missing=index), self.assertRaisesRegex(ValueError, "session history"):
                docs = copy.deepcopy(self.docs)
                del docs["lifecycle.json"]["events"][index]
                evidence.replay(self.base, self.save(docs))
        for change in (dict(result=3), dict(session=82), dict(ticks=70), dict(ticks=94)):
            with self.subTest(change=change), self.assertRaisesRegex(ValueError, "session"):
                docs = copy.deepcopy(self.docs)
                docs["lifecycle.json"]["events"][6].update(change)
                evidence.replay(self.base, self.save(docs))
        del self.docs["submission.json"]["calls"][11]
        with self.assertRaisesRegex(ValueError, "session lifecycle"):
            evidence.replay(self.base, self.save(self.docs))

    def test_pinned_frame_and_cross_session_splice(self):
        # Fixed reviewed fixture bytes, independent of the per-test pins writer.
        for api, expected in (
            ("d3d11", "fd4d9c3b4d09b248f29db80349dc26032696fd0117e46fb8104f7bb0c75dc869"),
            ("d3d12", "b6cc1bed2f1b843406c7495daad00045679d60109a1dbcd75167e79e6c95d954"),
        ):
            if api == "d3d12":
                self.configure_v5()
            pins = self.save(self.docs)
            self.assertEqual(sha((self.base / "frame.json").read_bytes()), expected)
            result = evidence.replay(self.base, pins)
            self.assertEqual((api, 81, 7, 77777777, expected),
                             (result["api"], result["session"], result["key"]["frame"],
                              result["key"]["predictedDisplayTime"], result["frameSha256"]))
            self.assertFalse(result["openXRBindingVerified"])

            # Identical client, generation, time, key and pixels. Swap every
            # native frame event, then also forge the submission's session.
            other = copy.deepcopy(self.docs)
            for event in other["frame.json"]["events"]:
                event["session"] = 82
            (self.base / "frame.json").write_bytes(json.dumps(other["frame.json"]).encode())
            with self.assertRaisesRegex(ValueError, "invalid evidence frame.json"):
                evidence.replay(self.base, pins)
            with self.assertRaisesRegex(ValueError, "frame evidence for xrWaitFrame"):
                evidence.replay(self.base, self.save(other))
            other["submission.json"]["session"] = 82
            with self.assertRaisesRegex(ValueError, "different created session"):
                evidence.replay(self.base, self.save(other))

    def test_pinned_projection_views(self):
        for api, pin in (
            ("d3d11", "c88b68281290a16c6dea84c543b9196cab265fabf352d857181f5c242fff446c"),
            ("d3d12", "20e06f33274cd8c3b4daadef6961a25375c0b435d5556b7ca4aad2fc92f4cae3"),
        ):
            if api == "d3d12":
                self.configure_v5()
            pins = self.save(self.docs)
            self.assertEqual(sha((self.base / "views.json").read_bytes()), pin)
            result = evidence.replay(self.base, pins)
            self.assertEqual((api, pin, False),
                             (result["api"], result["viewsSha256"], result["openXRBindingVerified"]))
            for stage in ("projected", "located"):
                other = copy.deepcopy(self.docs)
                other["views.json"][stage]["session"] = 82
                with self.assertRaisesRegex(ValueError, stage + " view session"):
                    evidence.replay(self.base, self.save(other))

    def test_pinned_color_image_and_session(self):
        for api, pin in (
            ("d3d11", "99921d7da38ae69e2ccba1053dd0844d32c5290fa8d6e3c7c0070fe2dae6357b"),
            ("d3d12", "b1d0d1746fc6a9b233620085621a0f454a7b8e8e0f42d2fca642e4380041c1a6"),
        ):
            if api == "d3d12":
                self.configure_v5()
            pins = self.save(self.docs)
            result = evidence.replay(self.base, pins)
            self.assertEqual((api, pin, False),
                             (result["api"], result["colorSha256"], result["openXRBindingVerified"]))

            # Another session reuses the same numeric resource IDs and pixels.
            docs = copy.deepcopy(self.docs)
            color = docs["color.json"]
            for row in [color["chain"], *color["events"], color["projection"]]:
                row["session"] = 82
            (self.base / "color.json").write_bytes(json.dumps(color).encode())
            with self.assertRaisesRegex(ValueError, "invalid evidence color.json"):
                evidence.replay(self.base, pins)
            with self.assertRaisesRegex(ValueError, "color session"):
                evidence.replay(self.base, self.save(docs))

    def test_rehashed_color_ownership(self):
        for path, value in (
            ("key frame", 8), ("chain device", 36), ("chain created", 61),
            ("chain destroyed", 70), ("chain destroyed", 100), ("chain arraySize", 1),
            ("chain textures", [301, 303, 303]), ("chain textures", []),
            ("chain textures 2", 304), ("chain extent 0", 0),
            ("events 0 index", 3), ("events 0 index", 1), ("events 0 index", True),
            ("events 0 result", 3), ("events 0 ticks", 63), ("events 1 result", 1),
            ("events 1 session", 82), ("events 2 ticks", 65), ("events 2 texture", 302),
            ("events 2 slices", [1, 0]), ("events 2 success", 1), ("events 3 result", False),
            ("events 3 swapchain", 102), ("events 3 ticks", 70), ("projection ticks", 69),
            ("projection subImages 0 offset", [1, 0]), ("projection subImages 1 extent", [512, 1024]),
            ("projection subImages 1 imageArrayIndex", 0), ("projection subImages 0 swapchain", 102),
        ):
            with self.subTest(path=path, value=value), self.assertRaises(ValueError):
                docs = copy.deepcopy(self.docs)
                target = docs["color.json"]
                *parents, field = [int(k) if k.isdigit() else k for k in path.split()]
                for k in parents:
                    target = target[k]
                target[field] = value
                evidence.replay(self.base, self.save(docs))

        for count in (3, 5):
            docs = copy.deepcopy(self.docs)
            events = docs["color.json"]["events"]
            docs["color.json"]["events"] = (events + events[:1])[:count]
            with self.assertRaisesRegex(ValueError, "color event count"):
                evidence.replay(self.base, self.save(docs))
        docs = copy.deepcopy(self.docs)
        docs["submission.json"]["projection"]["swapchain"] = 102
        with self.assertRaisesRegex(ValueError, "submitted color swapchain"):
            evidence.replay(self.base, self.save(docs))

    def test_rehashed_projection_views(self):
        for path, value in (
            ("key frame", 6), ("located ticks", 62), ("projected displayTime", 77777778),
            ("located space", 92), ("projected views 0 eye", "R"),
            ("projected views 1 fov 0", -0.85), ("located views 0 position 0", 0.032),
            ("located views 1 orientation", [0, 1, 0, 0]), ("projected views", []),
        ):
            with self.subTest(path=path):
                docs = copy.deepcopy(self.docs)
                target = docs["views.json"]
                *parents, field = [int(k) if k.isdigit() else k for k in path.split()]
                for k in parents:
                    target = target[k]
                target[field] = value
                with self.assertRaises(ValueError):
                    evidence.replay(self.base, self.save(docs))

        # Matching both observations is insufficient for malformed geometry.
        for field, values in (("orientation", [0, 0, 0, 0]), ("position", [True, 0, 0]),
                              ("position", [1e39, 0, 0]), ("fov", [0, 0, 1, -1]),
                              ("fov", [-1, 1, -1, 1]), ("fov", [-2, 1, 1, -1])):
            with self.subTest(field=field, values=values):
                docs = copy.deepcopy(self.docs)
                for stage in ("located", "projected"):
                    docs["views.json"][stage]["views"][0][field] = values
                with self.assertRaises(ValueError):
                    evidence.replay(self.base, self.save(docs))

    def test_rehashed_frame_events(self):
        for index, field, value in (
            (0, "ticks", 60), (0, "shouldRender", 1), (0, "predictedDisplayTime", 77777778),
            (1, "session", 82), (1, "result", False), (1, "ticks", 61),
            (2, "call", "xrBeginFrame"), (2, "session", 82), (2, "result", -1),
            (2, "displayTime", 77777776), (2, "configuration", "PRIMARY_MONO"),
            (2, "orientationValid", False), (2, "positionValid", False), (2, "viewCount", 1),
            (2, "space", 92), (3, "space", 92), (3, "ticks", 71), (3, "session", 82),
            (3, "displayTime", 77777778), (3, "projectionSlices", [1, 0]),
        ):
            with self.subTest(index=index, field=field), self.assertRaisesRegex(ValueError, "frame"):
                docs = copy.deepcopy(self.docs)
                docs["frame.json"]["events"][index][field] = value
                evidence.replay(self.base, self.save(docs))
        docs = copy.deepcopy(self.docs)
        docs["frame.json"]["key"]["epoch"] = 1
        with self.assertRaisesRegex(ValueError, "different native frame"):
            evidence.replay(self.base, self.save(docs))
        docs = copy.deepcopy(self.docs)
        del docs["frame.json"]["events"][2]
        with self.assertRaisesRegex(ValueError, "frame event count"):
            evidence.replay(self.base, self.save(docs))

    def test_graphics_pin_and_query_order(self):
        pins = self.save(self.docs)
        (self.base / "graphics.json").write_bytes(b"{}")
        with self.assertRaisesRegex(ValueError, "graphics.json"):
            evidence.replay(self.base, pins)
        calls = self.docs["submission.json"]["calls"]
        calls[2], calls[3] = calls[3], calls[2]
        with self.assertRaisesRegex(ValueError, "session lifecycle"):
            evidence.replay(self.base, self.save(self.docs))

    def test_graphics_observations(self):
        for api in ("d3d11", "d3d12"):
            if api == "d3d12":
                self.configure_v5()
            wrong = "d3d12" if api == "d3d11" else "d3d11"
            for section, field, value in [
                ("requirements", "call", "xrGet" + wrong.upper() + "GraphicsRequirementsKHR"),
                ("requirements", "result", False), ("requirements", "result", -1),
                ("requirements", "systemId", 28), ("binding", "systemId", 28),
                ("requirements", "ticks", 40), ("requirements", "ticks", 49),
                ("binding", "ticks", 51), ("binding", "api", wrong),
                ("requirements", "luid", "0011223344556678"),
                ("binding", "luid", "1011223344556677"),
                ("requirements", "minimum", 0xc000), ("binding", "level", 0xffff),
                ("binding", "level", float(0xb100)), ("binding", "device", 0),
                ("client", "startTicks", 31), ("runtime", "sha256", "0"*64),
                (None, "generation", 2), (None, "run", "openvr-" + "b"*32),
                ("binding", "queue", {} if api == "d3d11" else None),
            ]:
                with self.subTest(api=api, section=section, field=field, value=value):
                    docs = copy.deepcopy(self.docs)
                    record = docs["graphics.json"]
                    (record[section] if section else record)[field] = value
                    with self.assertRaises(ValueError):
                        evidence.replay(self.base, self.save(docs))
        for field, value in (("type", "COPY"), ("owner", 36), ("nodes", True), ("removedReason", -1)):
            with self.subTest(field=field), self.assertRaisesRegex(ValueError, "graphics queue"):
                docs = copy.deepcopy(self.docs)
                docs["graphics.json"]["binding"]["queue"][field] = value
                evidence.replay(self.base, self.save(docs))
        docs = copy.deepcopy(self.docs)
        del docs["submission.json"]["calls"][2]
        with self.assertRaisesRegex(ValueError, "session lifecycle"):
            evidence.replay(self.base, self.save(docs))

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
