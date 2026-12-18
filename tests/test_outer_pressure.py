"""Recorded simulator pressure checks without a live SteamVR process."""
import json
from pathlib import Path
import tempfile
import unittest

import numpy as np
from PIL import Image

from diagnostics.verify_outer_world import check_title_return, check_extension, check_platform_prompt, check_pressure, sample_region, tip_measurement


class PressureChecks(unittest.TestCase):
    def test_title_return_requires_order_and_matching_title_in_both_eyes(self):
        frames = dict(expedition=1, away=2, pausedAgain=3, options=4, quitChoice=5,
                      quitPrompt=6, titleRequest=7, titleReturned=8)
        with tempfile.TemporaryDirectory() as tmp:
            folder = Path(tmp)
            self.assertEqual(check_title_return(folder, {"away": 2}), {})
            with self.assertRaisesRegex(ValueError, "Incomplete"):
                check_title_return(folder, {"titleReturned": 8})
            with self.assertRaisesRegex(ValueError, "Out-of-order"):
                check_title_return(folder, dict(frames, titleReturned=6))
            title = np.zeros((939, 939, 3), dtype=np.uint8)
            pause = title.copy()
            title[100:200, 100:240] = (255, 120, 30)
            pause[400:410, 450:495] = (255, 120, 30)
            for eye in (0, 1):
                for frame, image in ((1, title), (3, pause), (8, title)):
                    Image.fromarray(image).save(folder / f"eye-{eye}-{frame}.png")
            self.assertEqual(check_title_return(folder, frames)["titleReturned"], [14000, 14000])
            Image.fromarray(np.roll(title, 180, axis=1)).save(folder / "eye-1-8.png")
            with self.assertRaisesRegex(ValueError, "Different title image in eye 1"):
                check_title_return(folder, frames)

    def test_platform_prompt_requires_stereo_alignment_and_exit(self):
        with tempfile.TemporaryDirectory() as tmp:
            folder = Path(tmp)
            frames = dict(ramp=1, restored=2, away=3)
            blank = np.zeros((939, 939, 3), dtype=np.uint8)
            for eye in (0, 1):
                for frame in frames.values():
                    Image.fromarray(blank).save(folder / f"eye-{eye}-{frame}.png")
            label = blank.copy()
            label[466:476:4, 427:527] = 255
            Image.fromarray(label).save(folder / "eye-0-2.png")
            with self.assertRaisesRegex(ValueError, "eye 1"):
                check_platform_prompt(folder, frames)
            Image.fromarray(label).save(folder / "eye-1-2.png")
            with self.assertRaisesRegex(ValueError, "displaced"):
                check_platform_prompt(folder, frames)
            right = Image.fromarray(np.roll(label, -15, axis=1))
            right.save(folder / "eye-1-2.png")
            self.assertEqual(check_platform_prompt(folder, frames)["restored"], [300, 300])
            Image.fromarray(blank).save(folder / "before-ui-0-2.png")
            with self.assertRaisesRegex(ValueError, "Incomplete"):
                check_platform_prompt(folder, frames)
            right.save(folder / "before-ui-1-2.png")
            with self.assertRaisesRegex(ValueError, "eye 1"):
                check_platform_prompt(folder, frames, check_ui=True)
            Image.fromarray(blank).save(folder / "before-ui-1-2.png")
            self.assertEqual(check_platform_prompt(folder, frames, check_ui=True)["restored"], [300, 300])
            scene = blank.copy()
            scene[484, 450:469] = 255
            Image.fromarray(label | scene).save(folder / "eye-0-2.png")
            with self.assertRaisesRegex(ValueError, "displaced"):
                check_platform_prompt(folder, frames)
            Image.fromarray(scene).save(folder / "before-ui-0-2.png")
            self.assertEqual(check_platform_prompt(folder, frames)["restored"], [300, 300])
            right.save(folder / "eye-1-3.png")
            with self.assertRaisesRegex(ValueError, "away"):
                check_platform_prompt(folder, frames)

    @staticmethod
    def eye(x, size, y=320):
        pixels = np.zeros((939, 939, 3), dtype=np.uint8)
        pixels[y:y + size, x:x + size] = [15, 25, 65]
        return pixels

    def test_center_ray_crosses_opposite_sides_on_canted_display(self):
        image = np.zeros((939, 939, 3), np.uint8)
        # Horizontal shift = 469.5 * tan(5 degrees) = 41.08 pixels.
        image[469, [510, 428, 469], 0] = [1, 2, 3]
        for index, canted, expected in ((0, True, 1), (1, True, 2), (0, False, 3)):
            self.assertEqual(sample_region(image, index, canted, 469, 470, 469, 470)[0, 0, 0], expected)
        with self.assertRaisesRegex(ValueError, "outside eye"):
            sample_region(image, 0, True, 469, 470, 938, 939)

    def test_lower_scale_uses_the_same_rays_on_the_reference_grid(self):
        image = np.zeros((783, 783, 3), np.uint8)
        image[391, [425, 357, 391], 0] = [1, 2, 3]
        for index, canted, expected in ((0, True, 1), (1, True, 2), (0, False, 3)):
            self.assertEqual(sample_region(image, index, canted, 469, 470, 469, 470)[0, 0, 0], expected)
        with self.assertRaisesRegex(ValueError, "outside eye"):
            sample_region(image, 0, True, 469, 470, 938, 939)
        with self.assertRaisesRegex(ValueError, "view size"):
            sample_region(image[:-1], 0, True, 469, 470, 469, 470)

    def test_rectangular_target_uses_width_for_columns_and_height_for_rows(self):
        image = np.zeros((1225, 1103, 3), np.uint8)
        image[612, [599, 503, 551], 0] = [1, 2, 3]
        for index, canted, expected in ((0, True, 1), (1, True, 2), (0, False, 3)):
            result = sample_region(image, index, canted, 469, 470, 469, 470, expected_size=(1103, 1225))
            self.assertEqual(result[0, 0, 0], expected)
        image[305, 827, 1] = 4
        self.assertEqual(sample_region(image, 0, False, 234, 235, 704, 705,
                                       expected_size=(1103, 1225))[0, 0, 1], 4)
        for size in (None, (1225, 1103), (1103, 1224)):
            with self.assertRaisesRegex(ValueError, "view size"):
                sample_region(image, 0, True, 469, 470, 469, 470, expected_size=size)

    def test_vertical_motion_keeps_complete_tips_and_rejects_clipping(self):
        for y in (229, 413):
            self.assertEqual(tip_measurement(self.eye(650, 58, y), self.eye(630, 58, y))["areas_px"],
                             [58**2, 58**2])
        for y in (175, 460):
            with self.assertRaisesRegex(ValueError, "Ambiguous"):
                tip_measurement(self.eye(650, 58, y), self.eye(630, 58, y))

    def test_full_extension_near_left_edge_of_sample(self):
        result = tip_measurement(self.eye(567, 34), self.eye(554, 34))
        self.assertEqual(result["disparity_px"], 13)
        self.assertEqual(result["areas_px"], [34**2, 34**2])
        with self.assertRaisesRegex(ValueError, "Ambiguous"):
            tip_measurement(self.eye(534, 34), self.eye(520, 34))

    def test_stereo_tip_requires_matching_eyes(self):
        left = self.eye(650, 40)
        for invalid in (left, self.eye(630, 40, 330), self.eye(630, 20), self.eye(560, 0)):
            with self.assertRaises(ValueError):
                tip_measurement(left, invalid)

    def test_ignore_small_highlight_but_reject_second_candidate(self):
        left = self.eye(650, 40)
        right = self.eye(630, 40)
        left[270:280, 720:727] = [15, 25, 65]
        self.assertEqual(tip_measurement(left, right)["areas_px"], [1600, 1600])
        left[270:290, 720:740] = [15, 25, 65]
        with self.assertRaisesRegex(ValueError, "ambiguous"):
            tip_measurement(left, right)

    def test_extension_must_repeat_after_restart(self):
        with tempfile.TemporaryDirectory() as tmp:
            folder = Path(tmp)
            frames = dict(partialBefore=1, fullBefore=2, partial=3, full=4)
            for frame in frames.values():
                size, disparity = (48, 23) if frame % 2 else (24, 14)
                for eye in (0, 1):
                    Image.fromarray(self.eye(660 - eye * disparity, size)).save(folder / f"eye-{eye}-{frame}.png")
            self.assertEqual(check_extension(folder, frames)["full"]["disparity_px"], 14)
            for eye in (0, 1):
                Image.fromarray(self.eye(660 - eye * 23, 24)).save(folder / f"eye-{eye}-4.png")
            with self.assertRaisesRegex(ValueError, "No visible stick extension"):
                check_extension(folder, frames)
            frames.update(partialRepeat=5, fullRepeat=6)
            for eye in (0, 1):
                for source in (1, 2):
                    (folder / f"eye-{eye}-{source+4}.png").write_bytes((folder / f"eye-{eye}-{source}.png").read_bytes())
            failures = []
            result = check_extension(folder, frames, failures=failures)
            self.assertEqual(failures, ["After"])
            self.assertEqual(result["fullRepeat"]["disparity_px"], 14)
            with self.assertRaisesRegex(ValueError, "No visible stick extension"):
                check_extension(folder, frames)

    def test_pressure_requires_focus_timing_click_and_release(self):
        with tempfile.TemporaryDirectory() as tmp:
            folder = Path(tmp)
            (folder / "pulses.txt").write_text(
                "2026-12-16T12:00:00Z partial 500 2000 0 0 0 0 0.4 0 0 0\n"
                "2026-12-16T12:00:05Z full 5500 2000 0 0 0 0 1 0 0 0\n")
            labels = [("partial", .4), ("full", 1)]
            for label, pressure in labels:
                for suffix in ("held", "neutral"):
                    second = (5 if label == "full" else 0) + (1 if suffix == "held" else 3)
                    hands = []
                    for side in ("left", "right"):
                        value = pressure if side == "right" and suffix == "held" else 0
                        hands.append(dict(role=side.title()+"Hand", connected=True, poseValid=True,
                                          stateAvailable=True, axis1Type=dict(value=3),
                                          serial=dict(value="unityvr-diagnostic-"+side),
                                          pressed=str(1 << 33 if value == 1 else 0), axes=[[0, 0], [value, 0]]))
                    data = dict(timestamp=f"2026-12-16T12:00:{second:02d}Z", controllers=hands,
                                status="observed", inputAvailable=True, focusProcessBefore=42,
                                focusProcessAfter=42, expectedScenePid=42)
                    (folder / f"{label}-{suffix}.json").write_text(json.dumps(data))
            self.assertEqual(check_pressure(folder, 42, labels)["full"]["sample_seconds"], [1, 3])
            with tempfile.TemporaryDirectory() as trial:
                alternate = Path(trial)
                (alternate / "pulses.txt").write_text("2026-12-16T12:00:05Z loading 5500 2000 0 0 0 0 1 0 1 0\n")
                for suffix in ("held", "neutral"):
                    (alternate / f"loading-{suffix}.json").write_bytes((folder / f"full-{suffix}.json").read_bytes())
                confirm = [("loading", 1)]
                with self.assertRaisesRegex(ValueError, "button state"):
                    check_pressure(alternate, 42, confirm)
                held = alternate / "loading-held.json"
                capture = json.loads(held.read_text())
                capture["controllers"][1]["pressed"] = str((1 << 33) | 2)
                held.write_text(json.dumps(capture))
                self.assertEqual(check_pressure(alternate, 42, confirm)["loading"]["sample_seconds"], [1, 3])
                capture["controllers"][0]["pressed"] = "128"
                held.write_text(json.dumps(capture))
                with self.assertRaisesRegex(ValueError, "button state"):
                    check_pressure(alternate, 42, confirm)
            for label, field, value in [
                ("partial-held", "pressed", str(1 << 33)), ("full-held", "pressed", "0"),
                ("full-neutral", "axes", [[0, 0], [.2, 0]]), ("partial-held", "focusProcessAfter", 43),
                ("partial-neutral", "timestamp", "2026-12-16T12:00:01Z")]:
                path = folder / (label + ".json")
                original = path.read_text()
                sample = json.loads(original)
                target = sample if field in sample else sample["controllers"][1]
                target[field] = value
                path.write_text(json.dumps(sample))
                with self.subTest(label=label, field=field), self.assertRaises(ValueError):
                    check_pressure(folder, 42, labels)
                path.write_text(original)
