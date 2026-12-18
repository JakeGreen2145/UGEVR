import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

from PIL import Image, ImageDraw

from diagnostics.injected_stack import verify


class StackAuditChecks(unittest.TestCase):
    def setUp(self):
        tmp = TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.folder = Path(tmp.name)
        self.images = self.folder/"UnityVR-evidence"
        self.images.mkdir()
        self.log = "VR_DISABLED camera restored; native references drained;\n"*2
        for index, tick in enumerate((1, 31, 62)):
            (self.folder/f"stack{index}.frame").write_text(str(index))
            self.log += f"STACK_FRAME {tick+4} {tick} SHSH True\n"
            view = [[1,0,0,0],[0,1,0,0],[0,0,-1,0],[0,0,0,1]]
            data = dict(earlyPose=True, frame=index, gameFrame=tick+4, generation=(1,1,3)[index], eyeViews=[view,view])
            (self.images/f"capture-{index}.json").write_text(json.dumps(data))
            image = Image.new("RGB", (256,256))
            draw = ImageDraw.Draw(image)
            x = (96,104,96)[index]
            draw.rectangle((x-8,120,x+7,135),fill="red")
            draw.rectangle((152,120,167,135),fill="lime")
            for eye in (0,1):
                image.save(self.images/f"eye-{eye}-{index}.png")
        # The simulator and submitted bitmap audit has its own recorded inputs.
        audit = patch("diagnostics.injected_stack.audit", return_value={
            "passed": True, "render_view": {"passed": True}, "stereo_pairs": 3})
        audit.start()
        self.addCleanup(audit.stop)

    def test_rejects_stale_generation_and_duplicate_callbacks(self):
        self.assertEqual(verify(self.folder, self.log)["movingPositions"], 2)
        for bad in (self.log.replace("SHSH", "SHSHH"), self.log.replace("True", "False"),
                    self.log.replace("35 31", "35 32"), self.log.split("\n",1)[1]):
            with self.assertRaises(ValueError):
                verify(self.folder, bad)
        path = self.images/"capture-2.json"
        path.write_text(json.dumps(json.loads(path.read_text()) | {"generation": 1}))
        with self.assertRaisesRegex(ValueError,"Stale pair"):
            verify(self.folder, self.log)

    def test_rejects_frozen_scene_and_foreign_layer(self):
        path = self.images/"eye-1-1.png"
        path.write_bytes((self.images/"eye-1-0.png").read_bytes())
        with self.assertRaisesRegex(ValueError,"image error"):
            verify(self.folder, self.log)
        Image.new("RGB",(256,256),"blue").save(path)
        with self.assertRaisesRegex(ValueError,"blue layer"):
            verify(self.folder, self.log)

    def test_hdrp_requires_stable_separate_cameras_replaced_after_restart(self):
        log = self.log.replace("SHSH", "BEBE") + "STACK_HD 5 -1 -2\nSTACK_HD 35 -1 -2\nSTACK_HD 66 -3 -4\n"
        self.assertEqual(verify(self.folder, log, hd=True)["pairs"], 3)
        for bad in (log.replace("-3 -4", "-1 -4"), log.replace("35 -1", "35 -3"),
                    log.replace("-1 -2", "-1 -1"), log.replace("STACK_HD 66", "STACK_HD 67")):
            with self.assertRaisesRegex(ValueError, "HDRP cameras"):
                verify(self.folder, bad, hd=True)

    def test_canted_taa_requires_continuous_rotation_and_clean_restart(self):
        log = self.log.split("STACK_FRAME")[0]
        for start, camera, texture in ((5, 10, 100), (66, 20, 200)):
            for offset in range(32):
                frame = start+offset+int(offset >= 31)
                if offset in (0, 31):
                    log += f"STACK_TAA_RESET {frame}\n"
                if offset == 7:
                    log += f"STACK_MOTION {frame} 0 0.00001\nSTACK_MOTION {frame} 1 0\n"
                a = texture+offset%2
                b = texture+1-offset%2
                log += (f"STACK_TAA {frame} {offset+1} {a} {b} {a+2} {b+2}\n"
                        f"STACK_HD {frame} {camera} {camera+1}\nSTACK_FRAME {frame} {frame-4} BEBE True\n")
        def replay(text):
            return verify(self.folder, text, hd=True, temporal=True)
        with self.assertRaisesRegex(ValueError, "Missing pose wait receipt"):
            verify(self.folder, log, hd=True, temporal=True, require_wait=True)
        metrics = replay(log)
        self.assertEqual(metrics["temporalPairsByGeneration"], [32, 32])
        self.assertEqual(metrics["longestHistoryPairs"], 31)
        for index in range(3):
            path = self.images/f"capture-{index}.json"
            data = json.loads(path.read_text())
            data.update(poseCompletionWaitMs=12, poseWaitAttempts=index+1, poseWaitHits=index, poseWaitTotalMs=3*(index+1))
            path.write_text(json.dumps(data))
        self.assertEqual(replay(log)["poseWaitAtLastCapture"]["meanMs"], 3)
        path.write_text(json.dumps(data | {"poseWaitHits": 4}))
        with self.assertRaisesRegex(ValueError, "pose wait receipt"):
            replay(log)
        path.write_text(json.dumps(data))
        self.assertEqual((metrics["gapResets"], metrics["continuousPairs"]), (2, 60))
        with self.assertRaisesRegex(ValueError, "reset cadence"):
            replay(log.replace("STACK_TAA_RESET 37", "MISSING 37"))
        with self.assertRaisesRegex(ValueError, "reset cadence"):
            replay(log + "STACK_TAA_RESET 15\n")
        for bad in (log.replace("STACK_MOTION 12", "MISSING 12"), log.replace("0.00001", "0.01")):
            with self.assertRaisesRegex(ValueError, "motion"):
                replay(bad)
        for bad in (log.replace("STACK_TAA 5 ", "MISSING 5 "), log.replace(" 100 101 102 103", " 100 101 102 101"),
                    log.replace(" 101 100 103 102", " 100 101 102 103"), log.replace("STACK_TAA 6 2", "STACK_TAA 6 3"),
                    log.replace(" 200 201 202 203", " 100 101 102 103")):
            with self.assertRaisesRegex(ValueError, "TAA"):
                replay(bad)
        path = self.images/"eye-1-1.png"
        for color, reason in (((0,0,0), "core missing"), ((150,0,0), "leaked")):
            with Image.open(path) as image:
                original = image.copy()
                image.putpixel((104 if color[0] == 0 else 120, 128), color)
                image.save(path)
            with self.assertRaisesRegex(ValueError, reason):
                replay(log)
            original.save(path)

    def test_submission_rate_excludes_restart_and_initial_pairs(self):
        from diagnostics.injected_stack import submission_rate
        path = self.folder/"injector-timeline.yaml"
        events = [dict(kind="session", value=state, ticks=t, submitted_pairs=p, generation=i)
                  for i, state, t, p in ((1, "rendering", 10, 1), (2, "runtime_ready", 30, 21),
                                        (3, "rendering", 300, 22), (4, "runtime_ready", 310, 47))]
        data = dict(clock="stopwatch", ticks_per_second=10, dropped=0, write_failures=0, events=events)
        path.write_text(json.dumps(data))
        self.assertEqual(submission_rate(path), dict(submittedDuringWindows=45, activeSeconds=3, submittedPairsPerSecond=15))
        events[1]["ticks"] = 9
        path.write_text(json.dumps(data))
        with self.assertRaisesRegex(ValueError, "interval"):
            submission_rate(path)

    def test_overlay_requires_one_complete_stack_per_eye(self):
        self.assertEqual(verify(self.folder, self.log.replace("SHSH", "BEHFBEHF"), True, True)["pairs"], 3)
        for order in ("BEBE", "BEHFBE", "BHFEBHFE", "BEHFHFBEHF"):
            with self.assertRaisesRegex(ValueError, "camera or restoration"):
                verify(self.folder, self.log.replace("SHSH", order), True, True)

    def test_universal_requires_one_begin_and_end_per_eye(self):
        self.assertEqual(verify(self.folder, self.log.replace("SHSH", "BEBE"), True)["pairs"], 3)
        for order in ("SHSH", "BBEE", "BEB", "BEBEBE"):
            with self.assertRaisesRegex(ValueError, "camera or restoration"):
                verify(self.folder, self.log.replace("SHSH", order), True)
