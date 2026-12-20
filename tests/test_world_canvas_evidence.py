from pathlib import Path
import tempfile
import unittest

from diagnostics.replay_world_canvas_evidence import FRAME_NAMES, ROUTE, replay


# Independently authored integer raster boxes. The translated right-eye
# marker intersects the left viewport edge.
BOXES = (((201, 255, 276, 311), (143, 255, 219, 311)),
         ((28, 255, 104, 311), (0, 255, 47, 311)))


def frame(box):
    image = bytearray(800 * 600 * 3)
    left, bottom, right, top = box
    for y in range(bottom, top):
        start = (y * 800 + left) * 3
        image[start:start + (right - left) * 3] = bytes((0, 255, 255)) * (right - left)
    return image


class WorldCanvasEvidenceChecks(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)
        (self.root / "route-trace.txt").write_text(ROUTE, encoding="utf-8")
        for name in FRAME_NAMES:
            eye = int(name[-5])
            moved = "open" not in name
            (self.root / name).write_bytes(frame(BOXES[eye][moved]))

    def test_ordinary_and_hud_variants_share_world_projection(self):
        result = replay(self.root)["frames"]
        self.assertEqual(set(result), FRAME_NAMES)
        self.assertEqual(result["ordinary-moved-1.rgb"]["bounds"], BOXES[1][1])
        self.assertEqual(result["ordinary-moved-1.rgb"]["cyan_pixels"], 2632)

    def test_wrong_eye_and_head_locked_marker_refused(self):
        path = self.root / "fixed-moved-0.rgb"
        for wrong in (BOXES[1][1], BOXES[0][0]):
            with self.subTest(bounds=wrong):
                path.write_bytes(frame(wrong))
                with self.assertRaisesRegex(ValueError, "projection differs"):
                    replay(self.root)

    def test_same_bounds_hole_refused(self):
        image = frame(BOXES[1][1])
        index = (260 * 800 + 10) * 3
        image[index:index + 3] = bytes(3)
        (self.root / "follow-half-1.rgb").write_bytes(image)
        with self.assertRaisesRegex(ValueError, "not solid"):
            replay(self.root)

    def test_within_raster_tolerance_mask_drift_refused(self):
        (self.root / "follow-half-1.rgb").write_bytes(frame((0, 255, 48, 311)))
        with self.assertRaisesRegex(ValueError, "mask changed"):
            replay(self.root)

    def test_zero_opacity_scene_drift_refused(self):
        image = frame(BOXES[0][1])
        image[0] = 255
        (self.root / "follow-zero-0.rgb").write_bytes(image)
        with self.assertRaisesRegex(ValueError, "zero-opacity eye differed"):
            replay(self.root)

    def test_missing_frame_or_wrong_route_refused(self):
        path = self.root / "fixed-moved-0.rgb"
        content = path.read_bytes()
        path.unlink()
        with self.assertRaisesRegex(ValueError, "inventory"):
            replay(self.root)
        path.write_bytes(content)
        (self.root / "route-trace.txt").write_text("synthetic\n", encoding="utf-8")
        with self.assertRaisesRegex(ValueError, "route"):
            replay(self.root)
