import unittest
import tempfile
from pathlib import Path

from verify import (
    IMGUI_TRACE, IMGUI_ORDINARY, IMGUI_PRIVATE, verify_cooperative_imgui,
    ACCENT, BACKGROUNDS, CYAN, GREEN, HEIGHT, OWNED_TRACE, WHITE, WIDTH, YELLOW,
    check_display_frames, check_hud_presentation, check_owned_trace, check_screen_camera_capture, inspect_eye,
)


class OracleChecks(unittest.TestCase):
    def test_cooperative_imgui_refuses_pixel_and_receipt_corruption(self):
        def image(color, x, y, width, height):
            data = bytearray(64 * 48 * 4)
            for row in range(y, y + height):
                start = (row * 64 + x) * 4
                data[start:start + width * 4] = bytes(color) * width
            return bytes(data)

        ordinary = image((0, 0, 255, 255), 4, 4, 8, 8)
        private = image((0, 255, 0, 255), 16, 12, 32, 24)
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            for names, pixels in ((IMGUI_ORDINARY, ordinary), (IMGUI_PRIVATE, private)):
                for name in names:
                    (root / (name + ".rgba")).write_bytes(pixels)
            trace = root / "imgui-trace.txt"
            trace.write_text(IMGUI_TRACE)
            released = root / "released.txt"
            released.write_text("released\n")
            verify_cooperative_imgui(root)
            for name, sample, offset, leak in (
                    ("private", private, (4 * 64 + 4) * 4, b"\0\0\xff\xff"),
                    ("ordinary-after-fault", ordinary, 0, b"\xff\0\0\xff"),
                    ("ordinary-matrix-canary", ordinary, (4 * 64 + 4) * 4, bytes(4)),
                    ("private-recovered", private, 0, b"\xff\0\0\xff")):
                with self.subTest(name=name):
                    file = root / (name + ".rgba")
                    file.write_bytes(sample[:offset] + leak + sample[offset + 4:])
                    with self.assertRaises(ValueError):
                        verify_cooperative_imgui(root)
                    file.write_bytes(sample)
            for omitted in ("desktop-repaint-positive\n", "fault-discarded 2\n",
                            "active-target-srgb-culling-restored\n"):
                trace.write_text(IMGUI_TRACE.replace(omitted, ""))
                with self.assertRaises(ValueError):
                    verify_cooperative_imgui(root)
            trace.write_text(IMGUI_TRACE)
            (root / "private-fault.rgba").write_bytes(private)
            with self.assertRaises(ValueError):
                verify_cooperative_imgui(root)
            (root / "private-fault.rgba").unlink()
            released.unlink()
            with self.assertRaises(ValueError):
                verify_cooperative_imgui(root)

    def test_display_replay_requires_world_hud_and_correct_eye_pair(self):
        def frame(*markers):
            pixels = bytearray(WIDTH * HEIGHT * 3)
            for color, x, y, width, height in markers:
                for row in range(y, y + height):
                    start = (row * WIDTH + x) * 3
                    pixels[start:start + width * 3] = color * width
            return bytes(pixels)

        images = {"mono.rgb": frame((GREEN, 520, 330, 60, 60), (CYAN, 205, 245, 60, 60))}
        for eye, shift in ((0, 0), (1, -173)):
            stereo = frame((GREEN, 510, 200, 35, 35), (CYAN, 220 + eye, 190, 50, 45))
            flat = frame((GREEN, 540 + shift, 310, 27, 20), (CYAN, 399 + shift, 281, 27, 20))
            images.update({
                f"stereo-{eye}.rgb": stereo,
                f"hud-hidden-{eye}.rgb": frame((CYAN, 220 + eye, 190, 50, 45)),
                f"flat-{eye}.rgb": flat,
                f"stereo-moved-{eye}.rgb": frame((GREEN, 510, 200, 35, 35), (CYAN, 210 + eye, 190, 50, 45)),
                f"flat-moved-{eye}.rgb": flat,
                f"returned-{eye}.rgb": stereo,
            })
        check_display_frames(images.__getitem__)
        hidden = images["hud-hidden-0.rgb"]
        interior = (200 * WIDTH + 230) * 3
        same_bounds_hole = hidden[:interior] + b"\0\0\0" + hidden[interior + 3:]
        outside = (120 * WIDTH + 110) * 3
        world_color_change = hidden[:outside] + bytes((255, 0, 0)) + hidden[outside + 3:]
        for name, value, failure in (
            ("hud-hidden-0.rgb", frame((YELLOW, 250, 200, 20, 20)), "Unrelated display HUD"),
            ("hud-hidden-0.rgb", frame(), "World UI changed"),
            ("hud-hidden-0.rgb", same_bounds_hole, "World UI changed"),
            ("hud-hidden-0.rgb", world_color_change, "outside the captured HUD footprint"),
            ("returned-0.rgb", frame(), "Returned stereo differs"),
        ):
            with self.subTest(name=name, failure=failure):
                altered = dict(images, **{name: value})
                with self.assertRaisesRegex(ValueError, failure):
                    check_display_frames(altered.__getitem__)
        images["flat-0.rgb"] = images["flat-moved-0.rgb"] = images["flat-1.rgb"]
        with self.assertRaisesRegex(ValueError, "Wrong flat marker projection|escaped horizontal"):
            check_display_frames(images.__getitem__)

    def test_hud_presentation_distinguishes_borrow_blend_and_world(self):
        magenta = bytes((255, 0, 255))

        def rectangle(image, x, y, width, height, color):
            result = bytearray(image)
            for row in range(y, y + height):
                offset = (row * WIDTH + x) * 3
                result[offset:offset + 3 * width] = color * width
            return bytes(result)

        images = {}
        black = bytes(WIDTH * HEIGHT * 3)
        for eye, center in ((0, 489), (1, 311)):
            scene = rectangle(black, 700, 475, 35, 30, magenta)
            opening = rectangle(scene, 80 + eye, 220, 40, 35, CYAN)
            moved = rectangle(scene, 25 + eye, 220, 40, 35, CYAN)
            green = rectangle(opening, center - 26, 280, 53, 40, GREEN)
            overlay = rectangle(moved, center - 26, 280, 53, 40, GREEN)
            half = rectangle(moved, center - 26, 280, 53, 40, bytes((0, 128, 0)))
            for label, image in {
                "ordinary-open": opening, "ordinary-moved": moved,
                "fixed-open": green, "fixed-moved": rectangle(moved, center - 106, 280, 53, 40, GREEN),
                "follow-open": green, "follow-moved": overlay, "follow-half": half, "follow-zero": moved,
            }.items():
                images[f"{label}-{eye}.rgb"] = image
        check_hud_presentation(images.__getitem__)
        for name, image, failure in (
            ("ordinary-moved-0.rgb", rectangle(images["ordinary-moved-0.rgb"], 12, 12, 5, 5,
                                                bytes((0, 0, 255))), "IMGUI marker leaked"),
            ("ordinary-open-0.rgb", images["follow-open-0.rgb"], "leaked"),
            ("fixed-moved-0.rgb", images["follow-moved-0.rgb"], "eye geometry"),
            ("follow-moved-1.rgb", images["follow-moved-0.rgb"], "eye geometry"),
            ("follow-half-1.rgb", images["follow-moved-1.rgb"], "half-opacity"),
            ("follow-zero-0.rgb", images["follow-half-0.rgb"], "Zero-opacity"),
            ("follow-moved-1.rgb", rectangle(images["follow-moved-1.rgb"], 35, 230, 1, 1, bytes(3)),
             "world UI changed"),
            ("fixed-open-0.rgb", rectangle(images["fixed-open-0.rgb"], 710, 480, 1, 1, bytes(3)),
             "Camera or world UI changed"),
        ):
            with self.subTest(name=name, failure=failure), self.assertRaisesRegex(ValueError, failure):
                check_hud_presentation(dict(images, **{name: image}).__getitem__)

    def test_screen_camera_capture_requires_isolated_rgb_and_alpha(self):
        def rectangle(pixel):
            pixels = bytearray(256 * 192 * 4)
            for y in range(64, 128):
                start = (y * 256 + 96) * 4
                pixels[start:start + 64 * 4] = pixel * 64
            return bytes(pixels)

        def replace(image, offset, pixel):
            return image[:offset] + pixel + image[offset + len(pixel):]

        images = {
            "opaque.rgba": rectangle(bytes((255, 0, 0, 255))),
            "half.rgba": rectangle(bytes((128, 0, 0, 128))),
        }
        for eye in range(2):
            scene = replace(bytes(WIDTH * HEIGHT * 3), 6 + 3 * eye, CYAN)
            scene = replace(scene, 30 + 3 * eye, bytes((255, 0, 255)))
            images[f"ordinary-before-{eye}.rgb"] = images[f"ordinary-after-{eye}.rgb"] = scene
        check_screen_camera_capture(images.__getitem__)
        interior = (100 * 256 + 120) * 4
        for name, offset, wrong, error in (
            ("half.rgba", interior, bytes((128, 0, 0, 64)), "half-alpha"),
            ("half.rgba", interior, bytes((128, 0, 0, 255)), "half-alpha"),
            ("half.rgba", interior, bytes((255, 0, 0, 128)), "half-alpha"),
            ("opaque.rgba", interior, bytes(4), "opaque HUD interior"),
            ("opaque.rgba", 0, bytes((0, 255, 255, 255)), "scene leaked"),
            ("ordinary-before-1.rgb", 0, bytes((255, 0, 0)), "leaked into ordinary"),
            ("ordinary-after-0.rgb", 6, bytes(3), "differed after"),
        ):
            with self.subTest(name=name, error=error), self.assertRaisesRegex(ValueError, error):
                altered = dict(images, **{name: replace(images[name], offset, wrong)})
                check_screen_camera_capture(altered.__getitem__)

    def test_owned_trace_requires_session_commit_and_gameplay_isolation(self):
        status = "panel_placement: 'head-follow'\n"
        check_owned_trace(OWNED_TRACE, status)
        for changed in (
            OWNED_TRACE.replace("owned-applied None None head-follow", "owned-applied None None fixed"),
            OWNED_TRACE.replace("owned-loss None None fixed", "owned-loss None None head-follow"),
            OWNED_TRACE.replace("owned-open-held PreviewFixed Fixed fixed 0 2",
                                "owned-open-held PreviewFixed Fixed fixed 1 2"),
            OWNED_TRACE.replace("owned-open-held PreviewFixed Fixed fixed 0 2",
                                "owned-open-held PreviewFixed Fixed fixed 0 1"),
        ):
            with self.assertRaisesRegex(ValueError, "trace mismatch"):
                check_owned_trace(changed, status)
        with self.assertRaisesRegex(ValueError, "heartbeat mismatch"):
            check_owned_trace(OWNED_TRACE, "panel_placement: 'fixed'\n")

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
