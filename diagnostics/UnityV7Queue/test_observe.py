"""No editor, runtime or hardware required."""
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

from diagnostics.UnityV7Queue import observe as o

LOG = """Initialize engine version: 6000.0.64f1 (abcdef123456)
GfxDevice: creating device client; kGfxThreadingModeThreaded
Version: Direct3D 12 [level 12.1]
V7_HOST version=6000.0.64f1 editor=False api=Direct3D12 graphicsMultiThreaded=True renderingThreadingMode=MultiThreaded pointerBytes=8 receiptBytes=64 accepted=True
V7_QUEUE state=2 issuer=10 boot=11 bind=12 submit=12 marker=11 first=71 events=3 resets=0 luid=0000000000000001 device=0000000000000002 queue=0000000000000003 pixels=91,91
"""


class Checks(unittest.TestCase):
    def test_config_is_not_runtime(self):
        for config in ("gfx-threading-mode=6", "gfx-threading-mode=2", "gfx-enable-gfx-jobs=0"):
            o.check_boot(config)
        for bad in ("gfx-enable-gfx-jobs=1", "gfx-enable-native-gfx-jobs = 1",
                    "gfx-enable-gfx-jobs=0\ngfx-enable-gfx-jobs=1",
                    "gfx-threading-mode=6\ngfx-threading-mode=2", "gfx-threading-mode=1"):
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                o.check_boot(bad)
        startup = LOG.splitlines()[1]
        for bad in ("", startup + "\n" + startup, startup.replace("Threaded", "SplitJobs"),
                    startup.replace("Threaded", "NonThreaded"), startup.replace("Threaded", "Unknown")):
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                o.verify(LOG.replace(startup, bad))
        with self.assertRaises(ValueError):
            o.verify(LOG.replace(startup, "") + startup)

    def test_host(self):
        for old, new in (("version=6000", "version=5000"), ("editor=False", "editor=True"),
                         ("Direct3D12", "Direct3D11"), ("graphicsMultiThreaded=True", "graphicsMultiThreaded=False"),
                         ("Mode=MultiThreaded", "Mode=NativeGraphicsJobsSplitThreading"),
                         ("pointerBytes=8", "pointerBytes=4"), ("receiptBytes=64", "receiptBytes=60"),
                         ("accepted=True", "accepted=False"), (o.HOST, "")):
            with self.subTest(old=old), self.assertRaises(ValueError):
                o.verify(LOG.replace(old, new))
        for bad in (LOG + o.HOST, LOG.replace(o.HOST, "") + o.HOST, LOG + "GfxDevice: kGfxThreadingModeSplitJobs",
                    LOG.split(o.HOST)[0] + "V7_QUEUE incompatible host"):
            with self.assertRaises(ValueError):
                o.verify(bad)
        for bad in ("", "V7_BUILD graphicsJobs=True MTRendering=True", "V7_BUILD graphicsJobs=False MTRendering=False"):
            with self.assertRaises(ValueError):
                o.check_build(bad)

    def test_replaced_editor_log_stops_before_player(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            log = root / "editor.log"
            log.write_text("V7_BUILD graphicsJobs=True MTRendering=True")
            o.save(root / "editor-exit.json", dict(exit=0, log=o.digest(log)))
            log.write_text("V7_BUILD graphicsJobs=False MTRendering=True")
            with patch.object(o, "preflight"), patch.object(o, "inputs", return_value=({}, "", False)), \
                    patch.object(o, "run_once") as capture:
                with self.assertRaisesRegex(ValueError, "Changed editor.log"):
                    o.observe(root, "unused")
                capture.assert_called_once_with(root, "editor", o.commands(root)["editor"], root / "Project", 240)
            self.assertFalse((root / "build.json").exists())

    def test_targets(self):
        line = ("V7_TARGETS left=0000000000000004 right=0000000000000005 "
                "before=7 value=8 completed=9 released=True")
        offer = "V7_OFFER left=0000000000000004 right=0000000000000005"
        good = LOG.replace("V7_QUEUE", offer + "\n" + line + "\nV7_QUEUE").replace("events=3", "events=4")
        self.assertEqual(o.verify(good, True)["frameFence"], [7, 8, 9])
        self.assertEqual(o.commands(Path("."), True)["player"], o.commands(Path("."))["player"] + ["-v7-targets"])
        with self.assertRaises(ValueError):
            o.verify(good)
        with self.assertRaises(ValueError):
            o.verify(LOG, True)
        for old, new in ((offer, ""), (offer, offer.replace("0004", "0006")), (line, ""), (line, line + "\n" + line), ("events=4", "events=3"),
                         ("0004 ", "0005 "), ("0005 ", "0000 "), ("before=7", "before=8"),
                         ("value=8", "value=0"), ("completed=9", "completed=7"),
                         ("completed=9", "completed=18446744073709551615"), ("released=True", "released=False")):
            with self.subTest(old=old), self.assertRaises(ValueError):
                o.verify(good.replace(old, new), True)

    def series_log(self):
        prefix, queue = LOG.rsplit("V7_QUEUE", 1)
        rows = []
        for i in range(6):
            eyes = f"left={4+i//3*2:016x} right={5+i//3*2:016x}"
            rows.extend(["V7_OFFER " + eyes, f"V7_SERIES frame={i+1} generation={1+i//3}",
                         f"V7_TARGETS {eyes} before={3*i} value={3*i+1} completed={3*i+2} released={i in (2, 5)}",
                         "V7_QUEUE" + (queue if i else queue.replace("events=3", "events=4")).strip("\n")])
        return prefix + "\n".join(rows)

    def test_series(self):
        good = self.series_log()
        self.assertEqual(o.verify(good, "series")["pairs"], 6)
        self.assertEqual(o.commands(Path("."), "series")["player"][-1], "-v7-series")
        with self.assertRaises(ValueError):
            o.verify(good, True)
        for bad in (good.replace("frame=2", "frame=1"), good.replace("before=9", "before=7"),
                    good.replace("released=True", "released=False", 1), good.replace("0006 ", "0004 "),
                    good.replace("0005 ", "0009 ", 2), good.replace("0003 pixels", "0009 pixels", 1),
                    good.replace("91,91", "90,91", 1), good + "\n" + good.splitlines()[-1], good[:-20]):
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                o.verify(bad, "series")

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

    def test_series_replay(self):
        self.roundtrip("series")

    def test_target_replay(self):
        self.roundtrip(True)

    def test_replay(self):
        self.roundtrip(False)

    def roundtrip(self, targets):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            base = root / "Project/Player"
            plugin = "V7Queue_Data/Plugins/x86_64/" + o.DLL
            for path in ("V7Queue.exe", "UnityPlayer.dll", "V7Queue_Data/Managed/Assembly-CSharp.dll", plugin):
                (base / path).parent.mkdir(parents=True, exist_ok=True)
                (base / path).write_bytes(b"fixture")
            boot = base / "V7Queue_Data/boot.config"
            boot.write_text("gfx-enable-gfx-jobs=1\ngfx-threading-mode=6\n")
            with self.assertRaisesRegex(ValueError, "Graphics Jobs enable flag not off"):
                o.player(root, o.digest(base / plugin))
            boot.write_text("gfx-threading-mode=6\n")
            files = {name: o.digest(base / plugin) for name in o.FILES}
            for src in o.SOURCES:
                files[src] = o.digest(o.HERE / Path(src).name)
            pin = o.save(root / "preflight.json", dict(targets=targets is True, series=targets == "series",
                                                       editor=str(o.EDITOR), editorHash="a"*64, inputs=files))
            player_log = LOG
            if targets == "series":
                player_log = self.series_log()
            elif targets:
                player_log = LOG.replace("events=3", "events=4").replace("V7_QUEUE",
                    "V7_OFFER left=0000000000000004 right=0000000000000005\n"
                    "V7_TARGETS left=0000000000000004 right=0000000000000005 "
                    "before=7 value=8 completed=9 released=True\nV7_QUEUE")
            for name, argv in o.commands(root, targets).items():
                log = root / (name + ".log")
                log.write_text(player_log if name == "player" else "V7_BUILD graphicsJobs=False MTRendering=True")
                request = o.save(root / (name + "-request.json"), argv + ["-logFile", str(log)])
                key = o.save(root / (name + "-exit.json"), dict(exit=0, request=request, log=o.digest(log)))
                if name == "editor":
                    build = o.save(root / "build.json", dict(preflight=pin, files=o.inventory(base), editor=key))
                else:
                    o.save(root / "run.json", dict(build=build, player=key))
            result = o.replay(root, pin)
            if targets == "series":
                self.assertEqual(result["releases"], [3, 6])
                for extra in (dict(targets=True), dict(series=1)):
                    with tempfile.TemporaryDirectory() as variant:
                        base_info = json.loads((root / "preflight.json").read_bytes())
                        other = o.save(Path(variant) / "preflight.json", base_info | extra)
                        with self.assertRaisesRegex(ValueError, "Conflicting profiles"):
                            o.inputs(Path(variant), other)
            else:
                self.assertEqual(result["pixels"], [91, 91])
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
