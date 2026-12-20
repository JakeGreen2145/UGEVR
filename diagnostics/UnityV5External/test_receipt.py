import copy
import hashlib
import json
from pathlib import Path
import tempfile
import unittest

from tests import test_steamxr_evidence as fixtures

from . import receipt


class External(unittest.TestCase):
    peer = dict(run="openvr-" + "1" * 32, pid=123, start_ticks=456, luid="0123456789abcdef")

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

    def retained(self):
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
        pins = case.save(case.docs)
        journal = case.capture()
        for event in journal["events"]:
            if event["kind"] in ("disconnected", "exit", "complete"):
                event["ticks"] += 100
        present = journal["events"][4]
        expected = copy.deepcopy({k: v for k, v in present.items() if k not in ("kind", "sequence")})
        luid = expected["luid"]
        lines = [f"V5_EXTERNAL begin {case.base.name} 9500 30"]
        for n in range(1, 49):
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
