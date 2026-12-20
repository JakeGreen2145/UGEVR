import copy
import hashlib
import json
from pathlib import Path
import tempfile
import unittest
import zipfile

from tests import test_steamxr_evidence as fixtures

from . import receipt


class External(unittest.TestCase):
    peer = dict(run="openvr-" + "1" * 32, pid=123, start_ticks=456, luid="0123456789abcdef")

    def package(self, executable=b"V5Mono.exe"):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        root = Path(tmp.name).resolve()
        player = root / "Player"
        clean = root / "clean.json"
        archive = root / "Overlay.zip"

        def put(name, data):
            path = player / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(data)
        for name in ("V5Mono.exe", "UnityPlayer.dll", "V5Mono_Data/Managed/Assembly-CSharp.dll",
                     "V5Mono_Data/boot.config"):
            put(name, executable if name == "V5Mono.exe" else name.encode())
        clean.write_bytes(json.dumps(receipt.file_inventory(player)).encode())
        overlay = {name: name.encode() for name in (
            "V5Mono_Data/Plugins/x86_64/UgevrV5Transport.dll",
            "BepInEx/plugins/UnityVRInjector/UnityVRInjector.dll", "winhttp.dll",
            "doorstop_config.ini", "BepInEx/core/BepInEx.dll", "BepInEx/core/0Harmony.dll")}
        for name, data in overlay.items():
            put(name, data)

        def pack(files):
            with zipfile.ZipFile(archive, "w") as package:
                for name, data in files.items():
                    package.writestr(name, data)
            return fixtures.sha(archive.read_bytes())

        args = dict(clean_manifest=clean, clean_sha256=fixtures.sha(clean.read_bytes()),
                    archive=archive, overlay_sha256=pack(overlay))
        return player, args, overlay, pack

    def test_composed_player(self):
        player, args, overlay, pack = self.package()
        result = receipt.verify_player_files(player, **args)
        self.assertEqual(result["files"], 10)
        self.assertEqual(result["playerSha256"], fixtures.sha(b"V5Mono.exe"))
        for name in ("V5Mono.exe", "V5Mono_Data/boot.config", "BepInEx/core/0Harmony.dll",
                     "doorstop_config.ini", receipt.PLUGIN, receipt.INJECTOR):
            path = player / name
            original = path.read_bytes()
            for data in (None, b"changed"):
                if data is None:
                    path.unlink()
                else:
                    path.write_bytes(data)
                with self.subTest(file=name, data=data), self.assertRaisesRegex(ValueError, "mismatch"):
                    receipt.verify_player_files(player, **args)
                path.write_bytes(original)
        extra = player / "sidecar.dll"
        extra.write_bytes(b"extra")
        with self.assertRaisesRegex(ValueError, "mismatch"):
            receipt.verify_player_files(player, **args)
        extra.unlink()
        extra.hardlink_to(player / "UnityPlayer.dll")
        with self.assertRaisesRegex(ValueError, "non-private"):
            receipt.verify_player_files(player, **args)
        extra.unlink()
        # Even the same bytes cannot come from both approved sources.
        args["overlay_sha256"] = pack({**overlay, "V5Mono_Data/BOOT.config": b"V5Mono_Data/boot.config"})
        with self.assertRaisesRegex(ValueError, "overlapping"):
            receipt.verify_player_files(player, **args)

    def test_overlay_identity(self):
        player, args, overlay, pack = self.package()
        for field in ("overlay_sha256", "clean_sha256"):
            with self.subTest(field=field), self.assertRaisesRegex(ValueError, "invalid evidence"):
                receipt.verify_player_files(player, **dict(args, **{field: "0"*64}))
        for path, reason in (
            ("V5Mono_Data/Plugins/x86_64/ugevrv5transport.dll", "duplicate overlay"),
            ("BepInEx/core/../alias", "noncanonical"),
            ("BepInEx/plugins/extra.dll", "unexpected player plugin"),
            ("plugins/UnityVRInjector.dll", "unexpected location"),
            ("x/OpenXR_Loader.dll", "bundled runtime"),
            ("nested/UnityVRRenderBridge.dll", "bundled runtime"),
            ("V5Mono.exe", "unexpected location"),
            ("winhttp.dll", "missing or empty"),
        ):
            pin = pack({**overlay, path: b""})
            with self.subTest(path=path), self.assertRaisesRegex(ValueError, reason):
                receipt.overlay_inventory(args["archive"], pin)
        clean = args["clean_manifest"]
        inventory = json.loads(clean.read_bytes())
        for path, reason in (("Plugins/custom.dll", "unexpected player plugin"),
                             ("plugins/WarpHost.dll", "bundled runtime"),
                             ("BepInEx/core/alt.dll", "unexpected player plugin")):
            clean.write_bytes(json.dumps({**inventory, path: fixtures.sha(b"x")}).encode())
            with self.subTest(path=path), self.assertRaisesRegex(ValueError, reason):
                receipt.verify_player_files(player, **dict(args, clean_sha256=fixtures.sha(clean.read_bytes()),
                                                          overlay_sha256=pack(overlay)))

    def test_arguments(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp).resolve()
            session = root / self.peer["run"]
            session.mkdir()
            player = root / "Player/V5Mono.exe"
            player.parent.mkdir()
            player.write_bytes(b"player")
            loader = root / "openxr_loader.dll"
            loader.write_bytes(b"fixture")
            digest = hashlib.sha256(b"fixture").hexdigest()
            argv = receipt.commands(session, player, loader, digest)
            self.assertEqual(argv[8:], ["-v5ExternalRun", session.name, "-ugevrOpenXRV5", str(loader),
                                       "-logFile", str(session / "player.log")])
            with self.assertRaises(ValueError):
                receipt.commands(session, player, loader, "0" * 64)
            shadow = player.parent / loader.name
            shadow.write_bytes(loader.read_bytes())
            with self.assertRaises(ValueError):
                receipt.commands(session, player, shadow, digest)
            with self.assertRaises(ValueError):
                receipt.commands(session, player, loader, digest)
            shadow.unlink()
            (session / "player.log").touch()
            with self.assertRaises(ValueError):
                receipt.commands(session, player, loader, digest)

    def setUp(self):
        rows = ["V5_EXTERNAL begin " + self.peer["run"] + " 123 456"]
        for frame in range(1, 49):
            def code(eye):
                data = ("7:%d:%d:%s" % (frame, frame * 100, eye)).encode()
                return int.from_bytes(hashlib.sha256(data).digest()[:2], "big")
            l, r = code("L"), code("R")
            rows.append(f"V5_EXTERNAL retired 7 1 9 {frame} {frame*100} 0123456789abcdef {l:04x} {r:04x}")
        self.log = "\n".join(rows + ["V5_EXTERNAL xrRequestExitSession=0", "V5_EXTERNAL STOPPING xrEndSession=0",
                                    "V5_EXTERNAL closed 48 96"])
        self.eyes = {eye: [[223 if c == "1" else 32] * 3 for c in format(code(eye), "016b")] for eye in "LR"}

    def test_binding(self):
        for field in ("closed 48 96", "xrRequestExitSession=0", "STOPPING xrEndSession=0"):
            with self.assertRaises(ValueError):
                receipt.submitted(self.log.replace(field, "unresolved retirement"), **self.peer)
        for old, new in (("7 1 9 2 200", "7 1 9 1 100"), ("7 1 9", "7 1 8"),
                         ("48 96", "47 94"), ("retired", "rejected")):
            with self.assertRaises(ValueError):
                receipt.submitted(self.log.replace(old, new, 1), **self.peer)
        for key, value in (("luid", "1123456789abcdef"), ("start_ticks", 457), ("pid", 124)):
            with self.assertRaises(ValueError):
                receipt.submitted(self.log, **dict(self.peer, **{key: value}))

    def test_stereo_join(self):
        projections = receipt.submitted(self.log, **self.peer)
        self.assertEqual(len(projections), 48)
        witness = dict(key=projections[-1], eyes=self.eyes)
        self.assertEqual(receipt.match_witness(projections, witness)["frame"], 48)
        with self.assertRaises(ValueError):
            receipt.match_witness(projections + [projections[-1]], witness)
        for bad in (dict(key=projections[0]), dict(key=dict(witness["key"], revision=True)),
                    dict(eyes={"R": self.eyes["L"], "L": self.eyes["R"]}),
                    dict(eyes=dict(self.eyes, L=[[127]*3]*16))):
            with self.assertRaises(ValueError):
                receipt.match_witness(projections, dict(witness, **bad))

    def retained(self, *, series=False, frames=range(1, 49)):
        case = fixtures.SteamXREvidence()
        self.addCleanup(case.doCleanups)
        case.setUp()
        case.configure_v5()
        # Leave room for the 41 returns after the selected presentation.
        trace = case.docs["lineage.json"]
        trace["close"] = trace["connections"][0]["close"] = 210
        trace["exited"] = 220
        trace["checkpoints"][-1]["ticks"] = 230
        case.docs["submission.json"]["destroyed"] = 200
        if series:
            # Expand the native interval without changing process identities,
            # predicted display times or the shared collector fixture.
            def expand(row):
                for field in ("ticks", "created", "submitted", "destroyed", "close", "exited"):
                    if field in row and type(row[field]) is int and row[field] >= 50:
                        row[field] *= 100
                return row
            case.docs = json.loads(json.dumps(case.docs), object_hook=expand)
        pins = case.save(case.docs)
        journal = case.capture()
        for event in journal["events"]:
            if event["kind"] in ("disconnected", "exit", "complete"):
                event["ticks"] += 100
            if series and event["kind"] in ("present", "disconnected", "exit", "complete"):
                event["ticks"] *= 100
        present = journal["events"][4]
        expected = copy.deepcopy({k: v for k, v in present.items() if k not in ("kind", "sequence")})
        luid = expected["luid"]
        lines = [f"V5_EXTERNAL begin {case.base.name} 9500 30"]
        for n in frames:
            t = n * 11111111
            codes = [fixtures.sha(f"1:{n}:{t}:{eye}".encode())[:4] for eye in "LR"]
            lines.append(f"V5_EXTERNAL retired 1 1 1 {n} {t} {luid} {codes[0]} {codes[1]}")
        lines += ["V5_EXTERNAL xrRequestExitSession=0", "V5_EXTERNAL STOPPING xrEndSession=0",
                  "V5_EXTERNAL closed 48 96"]
        log = "\n".join(lines).encode()
        (case.base / "player.log").write_bytes(log)

        args = dict(pins_sha256=pins, player_sha256=fixtures.sha(log),
                    client=case.docs["lineage.json"]["client"], luid=luid)
        return case.base, journal, expected, args

    def test_producer_boundary(self):
        base, journal, expected, args = self.retained()
        present = journal["events"][4]

        def compare(producer=expected):
            raw = json.dumps(journal).encode()
            (base / "observer.json").write_bytes(raw)
            return receipt.compare_presentation(base, journal_sha256=fixtures.sha(raw),
                                                expected_present=producer, **args)

        result = compare()
        self.assertEqual((48, 7, 1200), (result["retiredPairs"], result["key"]["frame"],
                                       result["compositorFrameId"]))
        self.assertEqual(result["surfaceSha256"], expected["sha256"])
        self.assertFalse(result["openXRBindingVerified"])
        self.assertFalse(result["producerProvenanceVerified"])
        for change in (dict(frameId=7), dict(frameId=1200.0), dict(ticks=81), dict(pitch=8192),
                       dict(luid="1111222233334444"), dict(compositor=dict(expected["compositor"], pid=123))):
            with self.subTest(change=change), self.assertRaisesRegex(ValueError, "producer"):
                compare(dict(expected, **change))
        # A complete client log and visibility summary cannot replace the original event.
        journal["events"].remove(present)
        with self.assertRaisesRegex(ValueError, "one presentation"):
            compare()
        journal["events"].insert(4, present)
        # Change an unsampled corner and re-pin the observer, preserving every grid cell.
        path = base / "present.bgra"
        data = bytearray(path.read_bytes())
        data[0] ^= 1
        path.write_bytes(data)
        present["sha256"] = fixtures.sha(data)
        with self.assertRaisesRegex(ValueError, "producer and observer disagree"):
            compare()

    def test_grid_interiors(self):
        base, journal, expected, args = self.retained()
        path = base / "present.bgra"
        pitch = expected["pitch"]
        pixels = bytearray(path.read_bytes())

        def check():
            # Even a newly agreed full-surface digest cannot establish cell coverage.
            path.write_bytes(pixels)
            expected["sha256"] = journal["events"][4]["sha256"] = fixtures.sha(pixels)
            raw = json.dumps(journal).encode()
            (base / "observer.json").write_bytes(raw)
            return receipt.compare_grid_interiors(base, journal_sha256=fixtures.sha(raw),
                                                  expected_present=expected, **args)

        # The shared fixture contains exactly 16 isolated center samples per eye.
        with self.assertRaisesRegex(ValueError, "L cell 0 interior"):
            check()

        # Independently rasterize whole cells from the shader's pixel-center rule.
        # Leave alpha and row padding unrelated to the marker.
        for eye, origin in (("L", 0), ("R", 1024)):
            grid = fixtures.grid(eye)
            for y in range(307, 717):
                cy = (10 * y + 5) // 1024 - 3
                for x in range(307, 717):
                    cx = (10 * x + 5) // 1024 - 3
                    index = cy * 4 + cx
                    b = 223 if grid[index][0] else 32
                    pos = y * pitch + (origin + x) * 4
                    pixels[pos:pos+4] = bytes((b, b, b, (x + y) % 256))
            # Preserve the exact original observer samples, including RGB intensity.
            for i, color in enumerate(grid):
                x = (358, 460, 563, 665)[i % 4]
                y = (358, 460, 563, 665)[i // 4]
                pos = y * pitch + (origin + x) * 4
                pixels[pos:pos+3] = bytes(color)
        result = check()
        self.assertEqual(result["interiorPixels"], {"L": 17424, "R": 17424})
        self.assertFalse(result["producerProvenanceVerified"])
        # Change one channel at opposite patch corners without touching any center.
        for eye, x, y, channel in (("L", 342, 342, 2), ("R", 1024 + 681, 681, 0)):
            pos = y * pitch + x * 4 + channel
            original = pixels[pos]
            pixels[pos] = 33 if original == 32 else 222
            with self.subTest(eye=eye), self.assertRaisesRegex(ValueError, eye + " cell .* interior"):
                check()
            pixels[pos] = original

    def test_latest_return(self):
        base, journal, expected, args = self.retained()
        raw = json.dumps(journal).encode()
        (base / "observer.json").write_bytes(raw)
        args.update(journal_sha256=fixtures.sha(raw), expected_present=expected)
        keys = receipt.submitted((base / "player.log").read_text(), run=base.name, pid=9500,
                                 start_ticks=30, luid=args["luid"])
        rows = [dict(key=k, ticks=64+i if i < 7 else 74+i, xrEndFrame=0) for i, k in enumerate(keys)]

        def check(returns, **changes):
            trace = dict(clock="observer-ticks", journalSha256=args["journal_sha256"],
                         lostEvents=0, returns=returns)
            trace.update(changes)
            data = json.dumps(trace).encode()
            (base / "projection-returns.json").write_bytes(data)
            return receipt.correlate_latest(base, trace_sha256=fixtures.sha(data), **args)

        result = check(rows)
        self.assertEqual((7, 70, 80, 1200), (result["key"]["frame"], result["lastCompletedTicks"],
                                           result["presentTicks"], result["compositorFrameId"]))
        self.assertFalse(result["clockProvenanceVerified"])
        # Pixels and selected native call still agree. A newer successful
        # projection already returned, so the stronger timing claim fails.
        for index, delta, reason in (
            (7, dict(ticks=79), "different latest"), (7, dict(ticks=80), "ambiguous"),
            (6, dict(ticks=71), "submission tick"), (4, dict(ticks=67), "ambiguous"),
            (47, dict(ticks=200), "ambiguous"), (0, dict(xrEndFrame=False), "projection failed"),
            (10, dict(key=keys[11]), "different projection sequence")):
            bad = rows.copy()
            bad[index] = dict(rows[index], **delta)
            with self.subTest(index=index, delta=delta), self.assertRaisesRegex(ValueError, reason):
                check(bad)
        for changes in (dict(clock="XrTime"), dict(lostEvents=1), dict(journalSha256="0"*64)):
            with self.assertRaises(ValueError):
                check(rows, **changes)
        with self.assertRaisesRegex(ValueError, "missing projection"):
            check(rows[:-1])
        with self.assertRaisesRegex(ValueError, "projection-returns.json"):
            receipt.correlate_latest(base, trace_sha256=result["projectionReturnsSha256"], **args)

    def transfer_capture(self, *, series=False, frames=range(1, 49)):
        base, journal, expected, args = self.retained(series=series, frames=frames)
        raw = json.dumps(journal).encode()
        (base / "observer.json").write_bytes(raw)
        binding = dict(session=81, device=35, queue=41, unityFence=42, privateFence=43)
        args.update(journal_sha256=fixtures.sha(raw), expected_present=expected,
                    expected_binding=binding.copy())
        pairs = []
        for n, frame in enumerate(frames, 1):
            key = dict(run=base.name, pid=9500, startTicks=30, generation=1, revision=1, epoch=1,
                       frame=frame, predictedDisplayTime=frame * 11111111, luid=args["luid"])
            # Unity can advance beyond a ticket before collection and between offers.
            eyes = [500+n*2, 501+n*2]
            pairs.append(dict(key=key, events=[
                dict(op="stage", device=35, fence=42, before=n*10, ticket=n*10+2, outputs=eyes),
                dict(op="collect", fence=42, completed=n*10+5),
                dict(op="copy", queue=41, inputs=eyes.copy(), texture=301+(n+1)%3, slices=[0, 1]),
                dict(op="signal", queue=41, fence=43, value=n, result=0),
                dict(op="retire", fence=43, completed=n, removedReason=0),
            ]))
        trace = dict(journalSha256=args["journal_sha256"], playerSha256=args["player_sha256"],
                     lostEvents=0, binding=binding, pairs=pairs)

        def verify(data, **change):
            raw = json.dumps(data).encode()
            (base / "transfers.json").write_bytes(raw)
            options = dict(args, transfer_sha256=fixtures.sha(raw))
            options.update(change)
            return receipt.verify_transfers(base, **options)
        if series:
            return base, args, trace
        return trace, verify

    def test_transfer_chain(self):
        trace, verify = self.transfer_capture()
        result = verify(trace)
        self.assertEqual((48, 485, 7), (result["retiredTransfers"], result["lastUnityCompletion"],
                                        result["key"]["frame"]))
        self.assertFalse(result["transferProvenanceVerified"])
        self.assertFalse(result["producerProvenanceVerified"])
        self.assertFalse(result["openXRBindingVerified"])
        with self.assertRaisesRegex(ValueError, "transfers.json"):
            verify(dict(trace, lostEvents=1), transfer_sha256=result["transfersSha256"])
        for changes, reason in (
            (dict(journalSha256="0"*64), "different observation"),
            (dict(playerSha256="0"*64), "different player"),
            (dict(lostEvents=False), "incomplete transfer"),
            (dict(pairs=trace["pairs"][:-1]), "transfer count"),
            (dict(binding=dict(trace["binding"], queue=47)), "different transfer binding"),
        ):
            with self.subTest(reason=reason), self.assertRaisesRegex(ValueError, reason):
                verify(dict(trace, **changes))
        for changes, reason in ((dict(session=82), "transfer session"), (dict(device=36), "transfer device"),
                                (dict(privateFence=42), "aliased object"), (dict(queue=301), "aliased object")):
            bad = dict(trace["binding"], **changes)
            with self.subTest(binding=bad), self.assertRaisesRegex(ValueError, reason):
                verify(dict(trace, binding=bad), expected_binding=bad)

    def test_transfer_refusals(self):
        trace, verify = self.transfer_capture()
        # Re-pin every mutation without changing the independent visible pixels.
        for n, index, change, reason in (
            (1, 0, dict(ticket=10), "Unity fence"),
            (48, 0, dict(before=474), "Unity fence"),
            (48, 1, dict(completed=481), "Unity fence"),
            (48, 1, dict(completed=2**64-1), "invalid integer"),
            (48, 1, dict(fence=43), "transfer sequence"),
            (7, 0, dict(outputs=[301, 515]), "aliased staging"),
            (7, 0, dict(outputs=[514, 514]), "aliased staging"),
            (7, 2, dict(texture=302), "different selected"),
            (48, 2, dict(texture=304), "foreign swapchain"),
            (7, 2, dict(inputs=[515, 514]), "transfer sequence"),
            (7, 2, dict(inputs=[512, 513]), "transfer sequence"),
            (7, 2, dict(slices=[0, 0]), "transfer sequence"),
            (48, 2, dict(queue=49), "transfer sequence"),
            (48, 3, dict(queue=49), "transfer sequence"),
            (48, 3, dict(result=-1), "transfer sequence"),
            (48, 3, dict(value=47), "transfer sequence"),
            (48, 4, dict(completed=47), "transfer sequence"),
            (48, 4, dict(completed=49), "transfer sequence"),
            (48, 4, dict(removedReason=-1), "transfer sequence"),
            (1, 4, dict(completed=True), "transfer sequence"),
        ):
            bad = copy.deepcopy(trace)
            bad["pairs"][n-1]["events"][index].update(change)
            with self.subTest(pair=n, event=index, change=change), self.assertRaisesRegex(ValueError, reason):
                verify(bad)
        bad = copy.deepcopy(trace)
        bad["pairs"][-1]["key"]["epoch"] += 1
        with self.assertRaisesRegex(ValueError, "different transfer keys"):
            verify(bad)
        events = trace["pairs"][0]["events"]
        events[2], events[1] = events[1], events[2]
        with self.assertRaisesRegex(ValueError, "unexpected receipt fields"):
            verify(trace)

    def image_capture(self, *, projections=False, frames=range(1, 49)):
        base, args, transfer = self.transfer_capture(series=True, frames=frames)

        def store(name, obj):
            data = json.dumps(obj).encode()
            (base / name).write_bytes(data)
            return fixtures.sha(data)

        returns, images = [], []
        for n, pair in enumerate(transfer["pairs"], 1):
            tick = 5900 + 20 * (n - 1) if n < 7 else 8100 + 20 * (n - 8)
            if projections and n < 7:
                # Fit the first six complete frames between attachment and frame 7.
                tick = 6010 + 13 * (n - 1)
            times = [6400, 6500, 6600, 6700, 7000] if n == 7 else list(range(tick, tick + 5))
            acquire, wait, write, release, end = times
            index = (n + 1) % 3
            binding = dict(session=81, swapchain=101)
            images.append(dict(key=pair["key"].copy(), events=[
                dict(call="xrAcquireSwapchainImage", ticks=acquire, index=index, result=0, **binding),
                dict(call="xrWaitSwapchainImage", ticks=wait, result=0, **binding),
                dict(call="WriteStereo", ticks=write, texture=301 + index, slices=[0, 1], success=True, **binding),
                dict(call="xrReleaseSwapchainImage", ticks=release, result=0, **binding)],
                retirement=dict(op="retire", fence=43, completed=n, removedReason=0, ticks=end+1)))
            returns.append(dict(key=pair["key"].copy(), ticks=end, xrEndFrame=0))
        trace = dict(clock="observer-ticks", journalSha256=args["journal_sha256"], lostEvents=0,
                     returns=returns)
        record = dict(clock="observer-ticks", pinsSha256=args["pins_sha256"], lostEvents=0,
                      images=images, transfersSha256=store("transfers.json", transfer),
                      projectionReturnsSha256=store("projection-returns.json", trace))

        if projections:
            args.update(trace_sha256=record["projectionReturnsSha256"],
                        transfer_sha256=record["transfersSha256"],
                        lifetime_sha256=store("image-lifetimes.json", record))
            return base, args, images, returns, store

        def verify(history, **changes):
            options = dict(args, trace_sha256=record["projectionReturnsSha256"],
                           transfer_sha256=record["transfersSha256"],
                           lifetime_sha256=store("image-lifetimes.json", history))
            options.update(changes)
            return receipt.verify_image_lifetimes(base, **options)
        return record, verify

    def test_image_lifetimes(self):
        record, verify = self.image_capture()
        result = verify(record)
        self.assertEqual((48, 8905, 7), (result["retiredImages"], result["lastRetirementTicks"],
                                        result["key"]["frame"]))
        for field in ("imageProvenanceVerified", "clockProvenanceVerified",
                      "transferProvenanceVerified", "producerProvenanceVerified"):
            self.assertFalse(result[field])

        with self.assertRaisesRegex(ValueError, "image-lifetimes.json"):
            verify(dict(record, lostEvents=1), lifetime_sha256=result["imageLifetimesSha256"])
        for change, reason in (
            (dict(clock="XrTime"), "image clock"),
            (dict(lostEvents=False), "incomplete image"),
            (dict(images=record["images"][:-1]), "history count"),
            (dict(pinsSha256="0"*64), "history input"),
            (dict(transfersSha256="0"*64), "history input"),
            (dict(projectionReturnsSha256="0"*64), "history input"),
        ):
            with self.subTest(change=list(change)), self.assertRaisesRegex(ValueError, reason):
                verify(dict(record, **change))

    def test_image_acquisition(self):
        record, verify = self.image_capture()
        # Re-pin the image record only. All 48 transfers, returns and selected
        # pixels stay valid, including when a different valid index is supplied.
        for n, event, change, reason in (
            (1, 0, dict(index=0), "outside acquired image"),
            (2, 0, dict(index=True), "invalid integer"),
            (3, 0, dict(index=3), "invalid integer"),
            (4, 0, dict(session=82), "xrAcquire"),
            (7, 0, dict(ticks=6401), "selected acquisition"),
            (11, 1, dict(result=1), "xrWait"),
            (12, 1, dict(index=1), "xrWait"),
            (21, 2, dict(texture=303), "WriteStereo"),
            (22, 2, dict(slices=[1, 0]), "WriteStereo"),
            (23, 2, dict(success=1), "WriteStereo"),
            (47, 3, dict(swapchain=102), "xrRelease"),
            (48, 3, dict(result=-1), "xrRelease"),
        ):
            bad = copy.deepcopy(record)
            bad["images"][n-1]["events"][event].update(change)
            with self.subTest(pair=n, change=change), self.assertRaisesRegex(ValueError, reason):
                verify(bad)
        bad = copy.deepcopy(record)
        bad["images"][15]["events"].pop()
        with self.assertRaisesRegex(ValueError, "image event count"):
            verify(bad)
        bad = copy.deepcopy(record)
        bad["images"][12]["key"]["epoch"] += 1
        with self.assertRaisesRegex(ValueError, "different image key"):
            verify(bad)

    def test_image_retirement(self):
        record, verify = self.image_capture()
        for n, change, reason in (
            (1, dict(ticks=5904), "retirement order"),  # tied with projection return
            (1, dict(ticks=5920), "operation order"),   # tied with next acquire
            (6, dict(ticks=6100), "pending at frame wait"),
            (9, dict(completed=8), "different image retirement"),
            (10, dict(fence=42), "different image retirement"),
            (47, dict(removedReason=-1), "different image retirement"),
            (48, dict(ticks=9100), "retirement order"),  # exit already requested
        ):
            bad = copy.deepcopy(record)
            bad["images"][n-1]["retirement"].update(change)
            with self.subTest(pair=n, change=change), self.assertRaisesRegex(ValueError, reason):
                verify(bad)
        for event, tick in ((0, 5800), (1, 5900), (2, 5903), (3, 5904)):
            bad = copy.deepcopy(record)
            bad["images"][0]["events"][event]["ticks"] = tick
            with self.subTest(event=event), self.assertRaisesRegex(ValueError, "operation order"):
                verify(bad)

    def projection_capture(self, *, nested=False, frames=range(1, 49), callbacks=False):
        base, args, images, returns, store = self.image_capture(projections=True, frames=frames)

        def read(name):
            return json.loads((base / name).read_bytes())

        selected = dict(frame=read("frame.json"), views=read("views.json"),
                        projection=read("color.json")["projection"], layer=read("submission.json")["projection"])
        rows = []
        for image, returned in zip(images, returns):
            row = copy.deepcopy(selected)
            rows.append(row)
            key = image["key"]
            if key == selected["frame"]["key"]:
                continue
            row["frame"]["key"] = key.copy()
            row["views"]["key"] = key.copy()
            acquire = image["events"][0]["ticks"]
            wait, begin, locate, end = row["frame"]["events"]
            # Reserve four callback ticks between locate and acquisition.
            wait_tick = acquire - (7 if callbacks else 3)
            wait.update(ticks=wait_tick, predictedDisplayTime=key["predictedDisplayTime"])
            begin.update(ticks=wait_tick+1)
            locate.update(ticks=wait_tick+2, displayTime=key["predictedDisplayTime"])
            end.update(ticks=returned["ticks"], displayTime=key["predictedDisplayTime"])
            row["projection"]["ticks"] = end["ticks"]
            for name, event in (("located", locate), ("projected", end)):
                sample = row["views"][name]
                sample.update(ticks=event["ticks"], displayTime=event["displayTime"])
                # Valid motion and asymmetric frusta must survive the join.
                for view in sample["views"]:
                    view["position"][2] += key["frame"] / 1000
                    view["fov"][0] -= key["frame"] / 10000
        series = dict(clock="observer-ticks", imageLifetimesSha256=args["lifetime_sha256"],
                      lostEvents=0, projections=rows)

        if nested:
            args["series_sha256"] = store("projection-series.json", series)
            return base, args, store, read

        def verify(data, pin=None):
            digest = store("projection-series.json", data)
            return receipt.verify_projection_series(base, series_sha256=pin or digest, **args)
        return series, verify

    def test_projection_series(self):
        series, verify = self.projection_capture()
        result = verify(series)
        self.assertEqual((48, 48, 48, 7), (result["checkedProjections"], result["retiredImages"],
                                           result["retiredTransfers"], result["key"]["frame"]))
        self.assertFalse(result["projectionProvenanceVerified"])
        self.assertFalse(result["openXRBindingVerified"])
        with self.assertRaisesRegex(ValueError, "projection-series.json"):
            verify(dict(series, lostEvents=1), result["projectionSeriesSha256"])

        for changes, reason in (
            (dict(clock="XrTime"), "projection clock"),
            (dict(imageLifetimesSha256="0"*64), "different image history"),
            (dict(lostEvents=False), "incomplete projection"),
            (dict(projections=series["projections"][:-1]), "series count"),
        ):
            with self.subTest(field=list(changes)), self.assertRaisesRegex(ValueError, reason):
                verify(dict(series, **changes))
        rows = series["projections"]
        with self.assertRaisesRegex(ValueError, "different native frame"):
            verify(dict(series, projections=[rows[1], *rows[1:]]))

    def test_projection_timing(self):
        series, verify = self.projection_capture()
        # Change only the new history. All 48 image acquisitions and fence
        # observations remain valid in the independently pinned records.
        for n, event, change, reason in (
            (1, 0, dict(ticks=6000), "frame event order"),  # tied with attachment
            (2, 0, dict(ticks=6015), "frame event order"),  # preceding retirement
            (3, 0, dict(shouldRender=False), "xrWaitFrame"),
            (4, 0, dict(predictedDisplayTime=33333333), "xrWaitFrame"),
            (5, 1, dict(result=1), "xrBeginFrame"),
            (6, 2, dict(space=92), "xrLocateViews"),
            (7, 0, dict(ticks=6101), "different selected frame"),
            (8, 2, dict(orientationValid=False), "xrLocateViews"),
            (29, 3, dict(session=82), "xrEndFrame"),
            (47, 3, dict(projectionSlices=[1, 0]), "xrEndFrame"),
            (48, 3, dict(ticks=8903), "end frame timestamp"),
        ):
            bad = copy.deepcopy(series)
            bad["projections"][n-1]["frame"]["events"][event].update(change)
            with self.subTest(pair=n, change=change), self.assertRaisesRegex(ValueError, reason):
                verify(bad)
        last = series["projections"][-1]
        last["frame"]["events"][2]["ticks"] = last["views"]["located"]["ticks"] = 8900
        with self.assertRaisesRegex(ValueError, "color event order"):
            verify(series)  # locate tied with acquire

    def test_projection_geometry(self):
        series, verify = self.projection_capture()
        for n, stages, change, reason in (
            (1, ("projected",), dict(position=[0, 0, 0]), "changed projection views"),
            (7, ("located", "projected"), dict(position=[0, 0, 0]), "different selected views"),
            (8, ("located", "projected"), dict(orientation=[0, 0, 0, 0]), "view quaternion"),
            (31, ("located", "projected"), dict(fov=[0.8, -0.7, 0.8, -0.7]), "view frustum"),
            (47, ("projected",), dict(eye="L"), "view order"),
        ):
            bad = copy.deepcopy(series)
            for stage in stages:
                bad["projections"][n-1]["views"][stage]["views"][1].update(change)
            with self.subTest(pair=n, change=change), self.assertRaisesRegex(ValueError, reason):
                verify(bad)
        for change in (dict(offset=[1, 0]), dict(extent=[1024, 1023]),
                       dict(imageArrayIndex=0), dict(swapchain=102)):
            bad = copy.deepcopy(series)
            bad["projections"][-1]["projection"]["subImages"][1].update(change)
            with self.subTest(change=change), self.assertRaisesRegex(ValueError, "color projection"):
                verify(bad)
        for change in (dict(layers=True), dict(blend="ALPHA_BLEND"), dict(views=["R", "L"])):
            bad = copy.deepcopy(series)
            bad["projections"][15]["layer"].update(change)
            with self.subTest(change=change), self.assertRaisesRegex(ValueError, "changed projection layer"):
                verify(bad)

    def prediction_capture(self, contiguous=False):
        numbers = range(1, 49) if contiguous else [*range(1, 8), *range(10, 51)]
        base, args, store, read = self.projection_capture(nested=True, frames=numbers)
        frames = [p["frame"] for p in read("projection-series.json")["projections"]]
        images = read("image-lifetimes.json")["images"]
        gaps = []
        if not contiguous:
            for n, ticks in ((8, 7100), (9, 7200)):
                time = n * 11111111
                key = dict(frames[6]["key"], frame=n, predictedDisplayTime=time)
                events = [dict(call="xrWaitFrame", predictedDisplayTime=time, shouldRender=n == 9),
                          dict(call="xrBeginFrame")]
                if n == 9:
                    events.append(dict(call="xrLocateViews", configuration="PRIMARY_STEREO",
                                       displayTime=time, space=frames[6]["events"][2]["space"],
                                       viewCount=2, positionValid=False, orientationValid=True))
                events.append(dict(call="xrEndFrame", displayTime=time, layers=0))
                gaps.append(dict(key=key, fence=43, completed=7, events=[
                    dict(e, ticks=ticks+i, session=81, result=0) for i, e in enumerate(events)]))
        history = dict(clock="observer-ticks", projectionSeriesSha256=args["series_sha256"],
                       lostEvents=0, zeroLayerFrames=gaps)

        def verify(data, last=numbers[-1]):
            pin = store("prediction-history.json", data)
            return receipt.verify_prediction_history(base, history_sha256=pin, expected_last_frame=last, **args)

        def check(rows):
            return receipt._prediction_gaps(frames, images, rows, 6000, numbers[-1])
        return history, verify, check

    def test_prediction_history(self):
        for contiguous in (True, False):
            history, verify, _ = self.prediction_capture(contiguous)
            result = verify(history)
            self.assertEqual((result["checkedPredictions"], result["skipped"], result["viewsUnavailable"]),
                             (48, 0, 0) if contiguous else (50, 1, 1))
            self.assertEqual(result["retiredTransfers"], 48)
            self.assertFalse(result["predictionProvenanceVerified"])
        for change in (dict(lostEvents=1), dict(projectionSeriesSha256="0"*64),
                       dict(clock="other"), dict(zeroLayerFrames=[])):
            with self.subTest(change=change), self.assertRaises(ValueError):
                verify(dict(history, **change))
        with self.assertRaisesRegex(ValueError, "final prediction"):
            verify(dict(history, zeroLayerFrames=history["zeroLayerFrames"]*2), last=52)
        history["zeroLayerFrames"][1]["completed"] = 9
        with self.assertRaisesRegex(ValueError, "transfer on zero-layer"):
            verify(history)

    def test_prediction_order(self):
        history, _, check = self.prediction_capture()
        gaps = history["zeroLayerFrames"]
        for mutate in (
            lambda rows: rows.reverse(),
            lambda rows: rows[1]["key"].update(frame=8),
            lambda rows: rows[0]["key"].update(epoch=2),
            lambda rows: rows[0]["key"].update(luid="0000000000000001"),
            lambda rows: rows[0]["key"].update(predictedDisplayTime=77777777),
            lambda rows: rows[0].update(fence=42),
            lambda rows: rows[0].update(completed=6),
            lambda rows: rows[0]["events"][0].update(ticks=7001),
            lambda rows: rows[0]["events"][-1].update(ticks=7200),
            lambda rows: rows[1]["events"][-1].update(ticks=8097),
        ):
            rows = copy.deepcopy(gaps)
            mutate(rows)
            with self.assertRaises(ValueError):
                check(rows)

    def test_prediction_dispositions(self):
        history, _, check = self.prediction_capture()
        gaps = history["zeroLayerFrames"]
        for valid in (dict(viewCount=1, positionValid=True), dict(orientationValid=False, positionValid=True)):
            rows = copy.deepcopy(gaps)
            rows[1]["events"][2].update(valid)
            self.assertEqual(check(rows), (1, 1))
        for index, event, change in (
            (0, 0, dict(shouldRender=True)), (1, 0, dict(shouldRender=False)),
            (0, 1, dict(session=82)), (1, 1, dict(result=9)),
            (1, 2, dict(positionValid=True)), (1, 2, dict(viewCount=3)),
            (1, 2, dict(positionValid=0)), (1, 2, dict(space=99)),
            (1, 2, dict(result=-1)), (1, 2, dict(displayTime=77777777)),
            (0, -1, dict(layers=False)), (1, -1, dict(layers=1)),
            (1, -1, dict(result=1)), (0, -1, dict(projectionSlices=[0, 1])),
        ):
            rows = copy.deepcopy(gaps)
            rows[index]["events"][event].update(change)
            with self.subTest(change=change), self.assertRaises(ValueError):
                check(rows)
        gaps[1]["events"].insert(3, dict(call="xrAcquireSwapchainImage"))
        with self.assertRaisesRegex(ValueError, "event count"):
            check(gaps)

    def resource_capture(self, *, callbacks=False):
        # Prediction numbers can jump without consuming any callback serial.
        frames = [*range(1, 8), *range(10, 51)] if callbacks else range(1, 49)
        base, args, store, read = self.projection_capture(nested=True, callbacks=callbacks, frames=frames)
        transfer = read("transfers.json")
        chain = read("color.json")["chain"]
        formats = read("formats.json")
        desc = dict(device=35, dimension="TEXTURE2D", extent=[1024, 1024], storage=28,
                    arraySize=1, mipLevels=1, samples=1, quality=0, layout="UNKNOWN",
                    flags="ALLOW_RENDER_TARGET")
        history = dict(projectionSeriesSha256=args["series_sha256"], lostEvents=0,
                       eyes=[dict(desc, texture=t, view=28) for t in (401, 402)],
                       swapchain=[dict(desc, texture=t, arraySize=2) for t in (301, 302, 303)],
                       pairs=[])
        for n, pair in enumerate(transfer["pairs"], 1):
            left, right = 500+2*n, 501+2*n
            target = 301+(n+1)%3
            staging = [dict(desc, texture=t, flags="NONE", heap="DEFAULT", committed=True, initial="COPY_DEST")
                       for t in (left, right)]
            unity = dict(fence=42, ticket=n*10+2, states=[
                dict(texture=t, expected="COPY_SOURCE", current="COPY_SOURCE") for t in (401, 402)],
                commands=[
                    dict(op="CopyResource", source=401, target=left),
                    dict(op="transition", texture=left, subresource=0, before="COPY_DEST", after="COPY_SOURCE"),
                    dict(op="CopyResource", source=402, target=right),
                    dict(op="transition", texture=right, subresource=0, before="COPY_DEST", after="COPY_SOURCE")])
            private = dict(queue=41, fence=43, value=n, commands=[
                dict(op="transition", texture=target, subresource="ALL", before="RENDER_TARGET", after="COPY_DEST"),
                dict(op="CopyTextureRegion", source=left, sourceSlice=0, target=target,
                     targetSlice=0, offset=[0, 0, 0], box=None),
                dict(op="CopyTextureRegion", source=right, sourceSlice=0, target=target,
                     targetSlice=1, offset=[0, 0, 0], box=None),
                dict(op="transition", texture=target, subresource="ALL", before="COPY_DEST", after="RENDER_TARGET")])
            history["pairs"].append(dict(key=pair["key"].copy(), staging=staging, unity=unity, private=private))

        if callbacks:
            args.update(resource_sha256=store("resource-history.json", history), expected_eyes=[401, 402])
            return base, args, store, read

        def verify(data, pin=None):
            digest = store("resource-history.json", data)
            return receipt.verify_resource_history(base, resource_sha256=pin or digest,
                                                   expected_eyes=[401, 402], **args)

        def check(data, eyes=None):
            receipt._check_resources(data, [401, 402] if eyes is None else eyes, chain, formats, transfer)
        return history, transfer, verify, check

    def test_resource_history(self):
        history, _, verify, _ = self.resource_capture()
        for storage in (28, 27):
            for eye in history["eyes"]:
                eye["storage"] = storage
            result = verify(history)
            self.assertEqual((48, 48, 7), (result["checkedResourcePairs"], result["checkedProjections"],
                                           result["key"]["frame"]))
            self.assertFalse(result["resourceProvenanceVerified"])
            self.assertFalse(result["openXRBindingVerified"])
        with self.assertRaisesRegex(ValueError, "resource-history.json"):
            verify(dict(history, lostEvents=1), result["resourceHistorySha256"])
        for change, reason in ((dict(lostEvents=False), "incomplete resource"),
                               (dict(projectionSeriesSha256="0"*64), "different projection series"),
                               (dict(pairs=history["pairs"][:-1]), "resource pair count")):
            with self.subTest(field=list(change)), self.assertRaisesRegex(ValueError, reason):
                verify(dict(history, **change))
        history["pairs"][-1]["private"]["commands"].pop()
        with self.assertRaisesRegex(ValueError, "private copy commands"):
            verify(history)  # valid new digest, missing final restoration

    def test_resource_ownership(self):
        history, trace, _, check = self.resource_capture()
        check(history)
        for eyes in ([401, 401], [41, 402], [401, 301], [402, 401], [True, 402]):
            with self.subTest(eyes=eyes), self.assertRaises(ValueError):
                check(history, eyes)
        for group, change in (
            ("eyes", dict(view=29)), ("eyes", dict(storage=27)), ("eyes", dict(samples=4)),
            ("eyes", dict(mipLevels=2)), ("eyes", dict(device=36)), ("eyes", dict(quality=True)),
            ("swapchain", dict(extent=[1023, 1024])), ("swapchain", dict(arraySize=1)),
            ("swapchain", dict(storage=27)), ("swapchain", dict(layout="ROW_MAJOR")),
            ("staging", dict(flags="ALLOW_RENDER_TARGET")), ("staging", dict(heap="UPLOAD")),
            ("staging", dict(committed=False)),
            ("staging", dict(initial="COPY_SOURCE")), ("staging", dict(texture=403)),
        ):
            bad = copy.deepcopy(history)
            rows = bad["pairs"][0]["staging"] if group == "staging" else bad[group]
            rows[1].update(change)
            with self.subTest(group=group, change=change), self.assertRaisesRegex(ValueError, "descriptor"):
                check(bad)
        # Reuse across *different* frames passes the older per-pair identity check.
        for other in (401, 502):
            last = trace["pairs"][-1]["events"]
            last[0]["outputs"][0] = last[2]["inputs"][0] = other
            bad = copy.deepcopy(history)
            pair = bad["pairs"][-1]
            pair["staging"][0]["texture"] = other
            pair["unity"]["commands"][0]["target"] = other
            pair["unity"]["commands"][1]["texture"] = other
            pair["private"]["commands"][1]["source"] = other
            with self.assertRaisesRegex(ValueError, "reused staging allocation"):
                check(bad)

    def test_resource_commands(self):
        history, _, _, check = self.resource_capture()
        for phase, index, change in (
            ("unity", 0, dict(source=402)), ("unity", 1, dict(before="COMMON")),
            ("unity", 2, dict(op="ResolveSubresource")), ("unity", 3, dict(subresource=1)),
            ("private", 0, dict(subresource=0)), ("private", 1, dict(targetSlice=1)),
            ("private", 1, dict(sourceSlice=False)), ("private", 2, dict(offset=[0, 1, 0])),
            ("private", 2, dict(box=[0, 0, 0, 1, 1, 1])), ("private", 2, dict(target=303)),
            ("private", 3, dict(after="COMMON")),
        ):
            bad = copy.deepcopy(history)
            bad["pairs"][-1][phase]["commands"][index].update(change)
            with self.subTest(phase=phase, change=change), self.assertRaisesRegex(ValueError, "commands"):
                check(bad)
        for phase, change in (("unity", dict(ticket=11)), ("unity", dict(fence=43)),
                              ("private", dict(queue=42)), ("private", dict(value=True))):
            bad = copy.deepcopy(history)
            bad["pairs"][0][phase].update(change)
            with self.assertRaisesRegex(ValueError, "commands"):
                check(bad)
        bad = copy.deepcopy(history)
        bad["pairs"][6]["unity"]["states"][1]["current"] = "RENDER_TARGET"
        with self.assertRaisesRegex(ValueError, "Unity staging commands"):
            check(bad)
        history["pairs"][2]["key"]["revision"] += 1
        with self.assertRaisesRegex(ValueError, "resource frame identity"):
            check(history)

    def callback_capture(self):
        base, args, store, read = self.resource_capture(callbacks=True)
        projections = read("projection-series.json")["projections"]
        images = read("image-lifetimes.json")["images"]
        trace = read("transfers.json")
        dispatch = dict(issuer=100, renderer=200, reservedId=3010)
        rows = []
        for n, image in enumerate(images, 1):
            tick = image["events"][0]["ticks"]
            rows.append(dict(key=image["key"].copy(), events=[
                dict(op="V5Schedule", thread=100, ticks=tick-4, eyes=[401, 402], serial=n, token=n),
                dict(op="Copy", thread=200, ticks=tick-3, serial=n, eventId=3010, token=n),
                dict(op="ExecuteCommandList", thread=200, ticks=tick-2, fence=42, before=n*10, ticket=n*10+2),
                dict(op="V5Take", thread=100, ticks=tick-1, token=n, fence=42, completed=n*10+5,
                     outputs=[500+n*2, 501+n*2], result="Ready")],
                retired=dict(thread=100, fence=43, completed=n, ticks=image["retirement"]["ticks"])))
        history = dict(resourceHistorySha256=args["resource_sha256"], clock="observer-ticks",
                       lostEvents=0, dispatch=dispatch.copy(), pairs=rows, boot=[
            dict(op="issueBoot", thread=100, ticks=31, id=0),
            dict(op="Boot", thread=200, ticks=32, reservedId=3010, epoch=1),
            dict(op="V5Initialized", thread=100, ticks=33, epoch=1, result=1)], close=[
            dict(op="issueMarker", thread=100, ticks=20001, id=0, session=81),
            dict(op="Marker", thread=200, ticks=20002, id=0, drained=True, unregistered=True),
            dict(op="V5Close", thread=100, ticks=20003, result=1, detached=[401, 402]),
            dict(op="Release", thread=100, ticks=20004, texture=401),
            dict(op="Release", thread=100, ticks=20005, texture=402)])

        def verify(data):
            return receipt.verify_callback_history(base, callback_sha256=store("callback-history.json", data),
                                                   expected_dispatch=dispatch, **args)

        def check(data, binding=dispatch):
            receipt._check_callbacks(data, binding, args["expected_eyes"], read("submission.json"),
                                     read("lineage.json"), projections, images, trace)
        return history, verify, check

    def test_callback_history(self):
        history, verify, check = self.callback_capture()
        result = verify(history)
        self.assertEqual((48, True, False), (result["checkedCallbacks"], result["markerDrained"],
                                            result["callbackProvenanceVerified"]))
        for patch in (dict(resourceHistorySha256="0"*64), dict(clock="other"), dict(lostEvents=False),
                      dict(dispatch=dict(history["dispatch"], renderer=201))):
            with self.subTest(patch=patch), self.assertRaises(ValueError):
                verify(dict(history, **patch))
        for patch in (dict(issuer=200), dict(renderer=True), dict(reservedId=-1)):
            binding = dict(history["dispatch"], **patch)
            with self.subTest(binding=binding), self.assertRaises(ValueError):
                check(dict(history, dispatch=binding), binding)
        with self.assertRaisesRegex(ValueError, "pair count"):
            check(dict(history, pairs=history["pairs"][:-1]))

    def test_callback_handoff(self):
        history, _, check = self.callback_capture()
        for event, patch in (
            (0, dict(thread=200)), (0, dict(eyes=[402, 401])), (0, dict(ticks=6300)),
            (1, dict(serial=6)), (1, dict(token=6)), (1, dict(thread=100)), (1, dict(eventId=7)),
            (2, dict(ticket=82)), (2, dict(before=69)), (2, dict(thread=100)),
            (3, dict(ticks=6400)), (3, dict(fence=43)), (3, dict(completed=71)),
            (3, dict(outputs=[516, 517])), (3, dict(result="Pending")),
        ):
            data = copy.deepcopy(history)
            data["pairs"][6]["events"][event].update(patch)
            with self.subTest(event=event, patch=patch), self.assertRaises(ValueError):
                check(data)
        later = copy.deepcopy(history)
        later["pairs"][7]["events"][1]["serial"] = later["pairs"][7]["key"]["frame"]
        with self.assertRaisesRegex(ValueError, "callback mismatch Copy"):
            check(later)
        for mutate in (lambda row: row["events"].insert(2, row["events"][1]),
                       lambda row: row["events"].pop(1),
                       lambda row: row["key"].update(epoch=2),
                       lambda row: row["retired"].update(ticks=7000),
                       lambda row: row["retired"].update(fence=42),
                       lambda row: row["retired"].update(completed=6)):
            data = copy.deepcopy(history)
            mutate(data["pairs"][6])
            with self.assertRaises(ValueError):
                check(data)

    def test_callback_close(self):
        history, verify, check = self.callback_capture()
        for phase, index, patch in (
            ("boot", 0, dict(ticks=30)), ("boot", 1, dict(epoch=2)), ("boot", 2, dict(result=0)),
            ("close", 0, dict(ticks=20000)), ("close", 0, dict(session=82)),
            ("close", 1, dict(thread=100)), ("close", 1, dict(id=48)),
            ("close", 1, dict(unregistered=False)), ("close", 2, dict(result=0)),
            ("close", 2, dict(detached=[401])), ("close", 3, dict(ticks=20003)),
            ("close", 4, dict(texture=401)), ("close", 4, dict(ticks=22000)),
        ):
            data = copy.deepcopy(history)
            data[phase][index].update(patch)
            with self.subTest(phase=phase, patch=patch), self.assertRaises(ValueError):
                check(data)
        history["close"][1]["drained"] = False
        with self.assertRaisesRegex(ValueError, "callback mismatch Marker"):
            verify(history)

    def module_capture(self):
        base, journal, expected, args = self.retained()
        player, package, overlay, _ = self.package(b"client image")
        receipt.verify_player_files(player, **package)
        raw = json.dumps(journal).encode()
        (base / "observer.json").write_bytes(raw)
        args.update(journal_sha256=fixtures.sha(raw), expected_present=expected, **package)
        lineage = json.loads((base / "lineage.json").read_bytes())
        images = lineage["checkpoints"][1]["images"]
        history = dict(client=args["client"].copy(), pinsSha256=args["pins_sha256"],
                       cleanSha256=args["clean_sha256"], overlaySha256=args["overlay_sha256"],
                       lostEvents=0, conflicts=[], events=[
            dict(role="injector", ticks=31,
                 path=r"C:\fixture\BepInEx\plugins\UnityVRInjector\UnityVRInjector.dll",
                 sha256=fixtures.sha(overlay[receipt.INJECTOR])),
            dict(role="transport", ticks=32,
                 path=r"C:\fixture\V5Mono_Data\Plugins\x86_64\UgevrV5Transport.dll",
                 sha256=fixtures.sha(overlay[receipt.PLUGIN])),
            dict(op="beforeOpen", ticks=33, manifest=images["manifest"], layers=[], preloaded=[],
                 unityXR=False, pipeline="BuiltIn", api="D3D12", colorSpace="Linear"),
            dict(op="LoadLibraryExW", ticks=34, handle=73, flags=2304, image=images["loader"]),
            dict(op="xrGetInstanceProcAddr", ticks=35, handle=73, instance=0,
                 name="xrEnumerateInstanceExtensionProperties", result=0),
            dict(op="runtimeMapped", ticks=36, image=images["client"]),
            dict(op="xrCreateInstance", ticks=39, instance=120, result=0),
            dict(op="xrCreateSession", ticks=50, instance=120, session=81, result=0),
            dict(op="xrDestroyInstance", ticks=201, instance=120, result=0),
            dict(op="FreeLibrary", ticks=202, handle=73, success=True),
        ])
        return base, args, history

    def test_module_history(self):
        base, args, history = self.module_capture()

        def verify(**changes):
            data = json.dumps(history).encode()
            (base / "v5-modules.json").write_bytes(data)
            options = dict(args, history_sha256=fixtures.sha(data))
            options.update(changes)
            return receipt.verify_module_history(base, **options)

        result = verify()
        self.assertEqual((48, 7), (result["retiredPairs"], result["key"]["frame"]))
        for field in ("moduleProvenanceVerified", "producerProvenanceVerified", "openXRBindingVerified"):
            self.assertFalse(result[field])
        # A new digest cannot repair a changed module on the same exact presentation.
        history["events"][1]["sha256"] = "f"*64
        with self.assertRaisesRegex(ValueError, "v5-modules.json"):
            verify(history_sha256=result["moduleHistorySha256"])
        with self.assertRaisesRegex(ValueError, "loaded V5 image"):
            verify()
        _, other, _, _ = self.package(b"different executable")
        history["cleanSha256"] = other["clean_sha256"]
        with self.assertRaisesRegex(ValueError, "different executable"):
            verify(**other)

    def test_module_lifetime(self):
        base, args, history = self.module_capture()
        lineage = json.loads((base / "lineage.json").read_bytes())
        submit = json.loads((base / "submission.json").read_bytes())
        support = json.loads((base / "support.json").read_bytes())
        clean = json.loads(args["clean_manifest"].read_bytes())
        overlay = receipt.overlay_inventory(args["archive"], args["overlay_sha256"])

        def check(record):
            receipt._check_modules(record, lineage, submit, support, clean, overlay, args["pins_sha256"],
                                   args["clean_sha256"], args["overlay_sha256"])

        events = history["events"]
        events[0], events[1] = dict(events[1], ticks=31), dict(events[0], ticks=32)
        check(history)
        # No ordering between the IPC open and xrCreateInstance return is assumed.
        # The runtime image must already be mapped when the peer opens.
        early_peer = copy.deepcopy(lineage)
        early_peer["open"] = events[5]["ticks"]
        with self.assertRaisesRegex(ValueError, "module lifetime"):
            receipt._check_modules(history, early_peer, submit, support, clean, overlay, args["pins_sha256"],
                                   args["clean_sha256"], args["overlay_sha256"])
        for change, reason in (
            (dict(client=dict(args["client"], startTicks=29)), "module process"),
            (dict(pinsSha256="0"*64), "module session"),
            (dict(overlaySha256="1"*64), "different overlay"),
            (dict(cleanSha256="2"*64), "different clean build"),
            (dict(lostEvents=False), "observation gap"),
            (dict(conflicts=["loader replaced"]), "competing runtime"),
            (dict(events=events[:-1]), "event count"),
        ):
            with self.subTest(reason=reason), self.assertRaisesRegex(ValueError, reason):
                check(dict(history, **change))
        for index, change, reason in (
            (0, dict(ticks=30), "event order"),
            (1, dict(role="transport"), "duplicate"),
            (1, dict(path=r"C:\shadow\UnityVRInjector.dll"), "loaded V5 image"),
            (2, dict(unityXR=True), "admission"),
            (2, dict(pipeline="URP"), "admission"),
            (2, dict(pipeline="HDRP"), "admission"),
            (2, dict(colorSpace="Gamma"), "admission"),
            (2, dict(preloaded=["openxr_loader.dll"]), "admission"),
            (2, dict(layers=["overlay"]), "admission"),
            (2, dict(manifest=events[3]["image"]), "admission"),
            (3, dict(flags=0), "loader mapping"),
            (3, dict(image=events[5]["image"]), "loader mapping"),
            (4, dict(ticks=34), "event order"),
            (4, dict(handle=74), "first OpenXR"),
            (4, dict(instance=False), "first OpenXR"),
            (4, dict(name="xrCreateInstance"), "first OpenXR"),
            (5, dict(image=events[3]["image"]), "runtime mapping"),
            (5, dict(ticks=40), "event order"),
            (6, dict(ticks=41), "module lifetime"),
            (6, dict(result=-1), "instance creation"),
            (7, dict(instance=121), "different instance"),
            (7, dict(session=82), "different instance"),
            (7, dict(ticks=49), "different instance"),
            (8, dict(instance=121), "instance destruction"),
            (8, dict(ticks=200), "module lifetime"),
            (8, dict(result=-1), "instance destruction"),
            (9, dict(success=1), "loader release"),
            (9, dict(handle=75), "loader release"),
            (9, dict(ticks=220), "event order"),
        ):
            bad = copy.deepcopy(history)
            bad["events"][index].update(change)
            with self.subTest(event=index, change=change), self.assertRaisesRegex(ValueError, reason):
                check(bad)
