"""No editor, runtime or hardware required."""
import json
from pathlib import Path
import tempfile
import unittest

from diagnostics.UnityV7Queue import observe as o

LOG = """Initialize engine version: 6000.0.64f1 (abcdef123456)
Version: Direct3D 12 [level 12.1]
V7_QUEUE state=2 issuer=10 boot=11 bind=12 submit=12 marker=11 first=71 events=3 resets=0 luid=0000000000000001 device=0000000000000002 queue=0000000000000003 pixels=91,91
"""


class Checks(unittest.TestCase):
    def test_receipt(self):
        self.assertEqual(o.verify(LOG)["events"], [71, 72])
        for old, new in (("6000.0", "6000.1"), ("Direct3D 12", "Direct3D 11"),
                         ("state=2", "state=-1"), ("issuer=10", "issuer=12"), ("bind=12", "bind=11"),
                         ("marker=11", "marker=12"), ("first=71", "first=2147483647"),
                         ("resets=0", "resets=1"), ("events=3", "events=2"), ("91,91", "91,90"),
                         ("0001 ", "0000 "), ("0003 ", "0002 "), ("V7_QUEUE", "MISSING")):
            with self.subTest(old=old), self.assertRaises(ValueError):
                o.verify(LOG.replace(old, new))
        for extra in ("V7_QUEUE unresolved", "NullReferenceException: bad", LOG.splitlines()[-1]):
            with self.assertRaises(ValueError):
                o.verify(LOG + extra)

    def test_replay(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            base = root / "Project/Player"
            plugin = "V7Queue_Data/Plugins/x86_64/" + o.DLL
            for path in ("V7Queue.exe", "UnityPlayer.dll", "V7Queue_Data/Managed/Assembly-CSharp.dll", plugin):
                (base / path).parent.mkdir(parents=True, exist_ok=True)
                (base / path).write_bytes(b"fixture")
            files = {name: o.digest(base / plugin) for name in o.FILES}
            for src in o.SOURCES:
                files[src] = o.digest(o.HERE / Path(src).name)
            pin = o.save(root / "preflight.json", dict(editor=str(o.EDITOR), editorHash="a"*64, inputs=files))
            for name, argv in o.commands(root).items():
                log = root / (name + ".log")
                log.write_text(LOG)
                request = o.save(root / (name + "-request.json"), argv + ["-logFile", str(log)])
                key = o.save(root / (name + "-exit.json"), dict(exit=0, request=request, log=o.digest(log)))
                if name == "editor":
                    build = o.save(root / "build.json", dict(preflight=pin, files=o.inventory(base), editor=key))
                else:
                    o.save(root / "run.json", dict(build=build, player=key))
            self.assertEqual(o.replay(root, pin)["pixels"], [91, 91])
            with self.assertRaises(ValueError):
                o.replay(root, "f"*64)
            (base / o.DLL.upper()).write_bytes(b"fixture")
            with self.assertRaises(ValueError):
                o.player(root, files[o.PLUGIN])
            (base / o.DLL.upper()).unlink()
            for name in ("editor-request.json", "player.log", "build.json", "player-exit.json"):
                path = root / name
                data = path.read_bytes()
                path.write_bytes(data + b" ")
                with self.assertRaises(ValueError):
                    o.replay(root, pin)
                path.write_bytes(data)
            receipt = json.loads((root / "player-exit.json").read_bytes())
            for code in (False, 1, "0"):
                receipt["exit"] = code
                path = root / "player-exit.json"
                path.write_text(json.dumps(receipt))
                (root / "run.json").write_text(json.dumps(dict(build=build, player=o.digest(path))))
                with self.assertRaises(ValueError):
                    o.replay(root, pin)
