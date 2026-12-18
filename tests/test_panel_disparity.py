"""Synthetic parallel stereo for the submitted panel offset check."""
import json
from pathlib import Path
import sys
import tempfile
import unittest

import numpy as np
from PIL import Image

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from diagnostics.verify_panel_disparity import verify


class PanelDisparity(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.folder = Path(tmp.name)
        self.rect = (80, 12, 60, 30)
        self.left = np.random.default_rng(71).integers(0, 256, (250, 250), dtype=np.uint8)
        self.right = np.roll(self.left, -4, axis=1)
        capture = dict(frame=1, gameFrame=22, eyeWidth=250, eyeHeight=250, unitsPerMeter=1,
                       eye0Position=[-.032, 0, 0], eye1Position=[.032, 0, 0],
                       eye0Rotation=[0, 0, 0, 1], eye1Rotation=[0, 0, 0, 1])
        (self.folder/'capture-1.json').write_text(json.dumps(capture))
        self.details = dict(gameFrame=22, applicationFocused=True,
                            projectionRaw=[dict(left=-1, right=1, top=-1, bottom=1)]*2,
                            overlayCapture=dict(planeDistance=2, selectedCount=1, depthSlice=True,
                                                restorationConflicts=0, unexpectedGeometryChanges=0))

    def check_pair(self, left, right):
        (self.folder/'capture-diagnostics-1.json').write_text(json.dumps(self.details))
        for side, eye in [('left', left), ('right', right)]:
            Image.fromarray(eye[::-1]).save(self.folder/f'compositor-{side}-1.bmp-submitted.bmp')
        return verify(self.folder, 1, self.rect)

    def test_known_panel(self):
        self.assertEqual(self.check_pair(self.left, self.right)['disparity'], 4)

    def test_invalid_pairs(self):
        blank = np.zeros_like(self.left)
        repeated = np.tile(self.left[:, :2], (1, 125))
        for label, left, right in [
                ('swapped', self.right, self.left), ('duplicated', self.left, self.left),
                ('vertical', self.left, np.roll(self.right, 1, axis=0)),
                ('wrong depth', self.left, np.roll(self.right, -3, axis=1)),
                ('blank', blank, blank), ('ambiguous', repeated, repeated)]:
            with self.subTest(label=label), self.assertRaises(ValueError):
                self.check_pair(left, right)

    def test_unfocused(self):
        self.details['applicationFocused'] = False
        with self.assertRaises(ValueError):
            self.check_pair(self.left, self.right)


if __name__ == '__main__':
    unittest.main()
