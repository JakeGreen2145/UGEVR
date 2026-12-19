import hashlib
from pathlib import Path
import tempfile
import unittest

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
