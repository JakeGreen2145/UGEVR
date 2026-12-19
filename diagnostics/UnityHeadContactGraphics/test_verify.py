import unittest

from verify import HEIGHT, WIDTH, verify_pixels


def chart():
    row = bytes((184, 72, 44)) * (WIDTH // 2) + bytes((48, 132, 200)) * (WIDTH // 2)
    return row * HEIGHT


def contact_eye():
    raw = chart()
    world = bytes(len(raw))
    final = bytearray(world)
    # Left-eye integer footprint for the full-contact pose.
    x0, x1, y0, y1 = 56, 373, 79, 177
    row = bytes((255, 203, 93)) * 210 + bytes((24, 43, 63)) * (x1 - x0 - 210)
    for y in range(y0, y1):
        start = (y * WIDTH + x0) * 3
        final[start:start + len(row)] = row
    return raw, world, bytes(final)


class PixelOracleTests(unittest.TestCase):
    def test_panel_survives_full_opacity_only_at_expected_eye(self):
        images = contact_eye()
        verify_pixels(images, "full", 0, .48, 1, "pressed")
        with self.assertRaisesRegex(ValueError, "panel bounds"):
            verify_pixels(images, "swapped", 1, .48, 1, "pressed")
        raw, world, final = images
        with self.assertRaisesRegex(ValueError, "coverage"):
            verify_pixels((raw, world, world), "occluded", 0, .48, 1, "pressed")
        with self.assertRaisesRegex(ValueError, "opacity"):
            verify_pixels((raw, raw, final), "no fade", 0, .48, 1, "pressed")
        with self.assertRaisesRegex(ValueError, "button fill"):
            verify_pixels(images, "wrong action", 0, .48, 1, "hover")

    def test_separation_restores_world_and_closed_panel_leaves_no_pixels(self):
        raw = chart()
        verify_pixels((raw, raw, raw), "separated", 0, 0, 0, "hidden")
        with self.assertRaisesRegex(ValueError, "opacity"):
            verify_pixels((raw, bytes(len(raw)), raw), "stale fade", 0, 0, 0, "hidden")
        with self.assertRaisesRegex(ValueError, "unexpected panel"):
            verify_pixels((raw, raw, contact_eye()[2]), "stale panel", 0, 0, 0, "hidden")


if __name__ == "__main__":
    unittest.main()
