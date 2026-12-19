import tempfile
import unittest
from pathlib import Path

from diagnostics.UnityRendererVisibility import replay


def paint(image, box, color):
    x0, x1, y0, y1 = box
    for y in range(y0, y1):
        start = (y * replay.WIDTH + x0) * 3
        image[start:start + (x1 - x0) * 3] = color * (x1 - x0)


def export_fixture(*, legacy=False):
    # Explicit pixel coordinates, independent of the replay's masks.
    black, blue, red, green = b"\0\0\0", b"\0\0\xff", b"\xff\0\0", b"\0\xff\0"
    colors = {}
    for name, background, x_body, x_sibling in (
        ("left", black, 32, 148), ("right", blue, 24, 140), ("additional", red, 28, 144),
    ):
        image = bytearray(background * (160 * 120))
        paint(image, (x_sibling - 9, x_sibling + 9, 49, 71), green)
        colors["hidden_" + name] = bytes(image)
        paint(image, (x_body - 9, x_body, 49, 71), green)
        paint(image, (x_body, x_body + 9, 49, 71), green if legacy else b"\0\xff\xff")
        colors["baseline_" + name] = bytes(image)
    del colors["hidden_additional"]
    full_light = bytes((170, 170, 170)) * (160 * 120)
    scene = bytearray(full_light)
    paint(scene, (89, 99, 54, 66), bytes((46, 46, 46)))
    shadow = bytes(scene)
    return colors | {
        "baseline_shadow": shadow, "control_shadow_off": full_light, "control_shadow_restored": shadow,
        "reload_fallback_left": colors["baseline_left"], "after_shadow": shadow,
        "after_additional": colors["baseline_additional"], "after_left": colors["baseline_left"],
        "fault_left": colors["hidden_left"], "fault_shadow": shadow,
        "fault_additional": colors["baseline_additional"], "fault_restored_left": colors["baseline_left"],
        "revoked_left": colors["baseline_left"],
    }


class VisibilityReplay(unittest.TestCase):
    def setUp(self):
        self.images = export_fixture()

    def test_replay_accepts_complete_captures_and_reads_no_changes(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            for name, image in self.images.items():
                (root / (name + ".rgb")).write_bytes(image)
            (root / "markers.txt").write_text("\n".join(replay.MARKERS) + "\n", encoding="ascii")
            original = {path.name: path.read_bytes() for path in root.iterdir()}
            replay.replay(root)
            self.assertEqual({path.name: path.read_bytes() for path in root.iterdir()}, original)

    def test_missing_or_invalid_pass_image(self):
        for name in ("hidden_left", "after_shadow", "after_additional", "control_shadow_off"):
            with self.subTest(name=name), self.assertRaisesRegex(ValueError, "missing or unexpected"):
                replay.verify({key: value for key, value in self.images.items() if key != name}, replay.MARKERS)
        with self.assertRaisesRegex(ValueError, "RGB24"):
            replay.verify(self.images | {"after_shadow": b""}, replay.MARKERS)

    def test_wrong_eye_or_changed_sibling(self):
        with self.assertRaisesRegex(ValueError, "right hidden image"):
            replay.verify(self.images | {"hidden_right": self.images["hidden_left"]}, replay.MARKERS)
        image = bytearray(self.images["hidden_left"])
        paint(image, (145, 151, 57, 63), b"\0\0\0")
        with self.assertRaisesRegex(ValueError, "left hidden image"):
            replay.verify(self.images | {"hidden_left": image}, replay.MARKERS)

    def test_legacy_pass_does_not_satisfy_two_slot_evidence(self):
        legacy = export_fixture(legacy=True)
        self.assertEqual(replay.verify(legacy, replay.LEGACY_MARKERS, legacy=True), {})
        with self.assertRaisesRegex(ValueError, "markers"):
            replay.verify(legacy, replay.LEGACY_MARKERS)
        with self.assertRaisesRegex(ValueError, "body slot 1"):
            replay.verify(legacy, replay.MARKERS)

    def test_measurable_shared_sibling_and_material_markers(self):
        self.assertEqual(replay.verify(self.images, replay.MARKERS),
                         {"left": 396, "right": 396, "additional": 396})
        inconsistent = {}
        for name in ("baseline_right", "hidden_right"):
            image = bytearray(self.images[name])
            paint(image, (131, 149, 49, 57), b"\0\0\xff")
            inconsistent[name] = image
        with self.assertRaisesRegex(ValueError, "insufficient visible green pixels"):
            replay.verify(self.images | inconsistent, replay.MARKERS)
        incomplete = tuple(marker for marker in replay.MARKERS if marker != "slots fault restored")
        with self.assertRaisesRegex(ValueError, "material markers"):
            replay.verify(self.images, incomplete)

    def test_shadow_off_control_must_change_selected_shadow(self):
        for altered in (
            {"control_shadow_off": self.images["baseline_shadow"]},
            {"baseline_shadow": self.images["control_shadow_off"]},
        ):
            with self.subTest(altered=tuple(altered)), self.assertRaisesRegex(ValueError, "sensitivity"):
                replay.verify(self.images | altered, replay.MARKERS)

    def test_lost_shadow_or_additional_output_after_color_scope(self):
        with self.assertRaisesRegex(ValueError, "after_shadow differs"):
            replay.verify(self.images | {"after_shadow": self.images["control_shadow_off"]}, replay.MARKERS)
        image = bytearray(self.images["baseline_additional"])
        paint(image, (19, 37, 49, 71), b"\xff\0\0")
        with self.assertRaisesRegex(ValueError, "after_additional differs"):
            replay.verify(self.images | {"after_additional": image}, replay.MARKERS)

    def test_fault_and_reload_cannot_claim_approval(self):
        for old, wrong in (("fault pair discarded", "pair complete"), ("reload refused", "reload approved")):
            markers = [wrong if item == old else item for item in replay.MARKERS]
            with self.subTest(old=old), self.assertRaisesRegex(ValueError, "markers"):
                replay.verify(self.images, markers)
        with self.assertRaisesRegex(ValueError, "fault_restored_left differs"):
            replay.verify(self.images | {"fault_restored_left": self.images["hidden_left"]}, replay.MARKERS)
