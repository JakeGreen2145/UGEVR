import json
from pathlib import Path
import tempfile
import unittest

from PIL import Image

from diagnostics.verify_simulated_desktop import desktop_samples, unity_screen_sizes


class DesktopSamples(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        self.session = dict(run="a", pid=77, game_preset="firewatch-v1", disabled=10)
        for i, (name, receipt, pairs) in enumerate((
                ("active", "receipt.yaml", 7), ("disabled", "disabled.txt", 10), ("resumed", "resumed.txt", 12))):
            record = dict(acknowledged_revision=str(i), submitted_pairs=str(pairs))
            (self.root / receipt).write_text(json.dumps(record))
            status = dict(run_id="a", process_id=77, acknowledged_revision=i, game_preset="firewatch-v1",
                          submitted_pairs=pairs, engine_ready=True, runtime_ready=True,
                          rendering_active=i != 1, gameplay_input_state="disabled" if i == 1 else "active",
                          last_error="", initialization_error="")
            (self.root / f"desktop-{name}.yaml").write_text(json.dumps(status))
            image = Image.new("RGB", (8, 8))
            image.putpixel((0, 0), (1 + i, 0, 0))
            image.save(self.root / f"desktop-{name}.png")

    def test_checkpoint_identity_and_state(self):
        samples = desktop_samples(self.root, self.session)
        self.assertEqual(samples["resumed"]["mean_absolute_rgb_delta"], [2 / 64, 0, 0])
        path = self.root / "desktop-disabled.yaml"
        status = json.loads(path.read_text())
        for key, value in (("run_id", "other"), ("process_id", 3), ("game_preset", None),
                           ("acknowledged_revision", 2), ("rendering_active", True),
                           ("gameplay_input_state", "releasing"), ("submitted_pairs", 11)):
            with self.subTest(key=key), self.assertRaises(ValueError):
                path.write_text(json.dumps({**status, key: value}))
                desktop_samples(self.root, self.session)

    def test_screen_diagnostics_must_match_the_captured_frames(self):
        folder = self.root / "UnityVR-evidence"
        folder.mkdir()
        (folder / "capture-8.json").write_text("{}")
        record = folder / "capture-diagnostics-8.json"
        record.write_text(json.dumps(dict(screenWidth=1280, screenHeight=720)))
        self.assertEqual(unity_screen_sizes(self.root, expected_pairs=1), [dict(size=(1280, 720), captures=1)])
        with self.assertRaisesRegex(ValueError, "stereo checkpoints"):
            unity_screen_sizes(self.root, expected_pairs=2)
        record.rename(folder / "capture-diagnostics-9.json")
        with self.assertRaisesRegex(ValueError, "stereo checkpoints"):
            unity_screen_sizes(self.root, expected_pairs=1)

    def test_unity_sizes_are_separate_from_desktop_images(self):
        self.assertEqual(unity_screen_sizes(self.root), [])
        folder = self.root / "UnityVR-evidence"
        folder.mkdir()
        for i, w in enumerate((1280, 3840, 1280)):
            path = folder / f"capture-diagnostics-{i}.json"
            path.write_text(json.dumps(dict(screenWidth=w, screenHeight=w * 9 // 16)))
        self.assertEqual(unity_screen_sizes(self.root), [
            dict(size=(1280, 720), captures=2), dict(size=(3840, 2160), captures=1)])
        path.write_text(json.dumps(dict(screenWidth=True, screenHeight=720)))
        with self.assertRaisesRegex(ValueError, "Invalid Unity"):
            unity_screen_sizes(self.root)

    def test_reject_blank_and_resized_windows(self):
        path = self.root / "desktop-resumed.png"
        image = Image.new("RGB", (16, 16))
        image.save(path)
        with self.assertRaisesRegex(ValueError, "uniform"):
            desktop_samples(self.root, self.session)
        image.putpixel((0, 0), (1, 0, 0))
        image.save(path)
        with self.assertRaisesRegex(ValueError, "dimensions"):
            desktop_samples(self.root, self.session)
