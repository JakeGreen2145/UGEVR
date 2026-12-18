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
            data = dict(frame=index, gameFrame=tick+4, generation=(1,1,3)[index], eyeViews=[view,view])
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
