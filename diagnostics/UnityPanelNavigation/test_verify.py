import unittest

from verify import ACCENT, BACKGROUNDS, HEIGHT, WHITE, WIDTH, inspect_eye


class OracleChecks(unittest.TestCase):
    def test_hidden_exact_and_changed_pixel(self):
        before = BACKGROUNDS[0] * (WIDTH * HEIGHT)
        inspect_eye(before, 0, "None", "Fixed")
        with self.assertRaisesRegex(ValueError, "Hidden frame"):
            inspect_eye(before[:-3] + b"bad", 0, "None", "Fixed")

    def test_paired_focus_and_swapped_eye(self):
        for eye, first, focus_x, preview_x in ((0, 373, 502, 386), (1, 187, 317, 201)):
            scene = bytearray(BACKGROUNDS[eye] * (WIDTH * HEIGHT))
            for y in range(270, 330):
                start = (y * WIDTH + first) * 3
                scene[start:start + 720] = bytes((24, 43, 63)) * 240
            for x, color in ((focus_x, WHITE), (preview_x, ACCENT)):
                start = (323 * WIDTH + x) * 3
                scene[start:start + 3] = color
                interior = (320 * WIDTH + x) * 3
                scene[interior:interior + 3] = bytes((14, 77, 87))
            inspect_eye(scene, eye, "PreviewFollow", "Fixed")
            with self.assertRaises(ValueError):
                inspect_eye(scene, 1 - eye, "PreviewFollow", "Fixed")
            with self.assertRaisesRegex(ValueError, "focus or preview"):
                inspect_eye(scene, eye, "PreviewFollow", "HeadFollow")
