from pathlib import Path
import tempfile
import unittest

from diagnostics.compare_overlay_cost import settings, shadow_readbacks


class OverlayCostChecks(unittest.TestCase):
    def test_shadow_cap_requires_balanced_eye_readbacks(self):
        log = "EYE_SHADOW eye=0 applied=10.5 after=60\nEYE_SHADOW eye=1 applied=10.5 after=60"
        self.assertEqual(shadow_readbacks(log, 1, 12)["applied"], 2)
        self.assertEqual(shadow_readbacks(log.replace("10.5", "unchanged"), 1, 0)["applied"], 0)
        for invalid in [log.splitlines()[0], log.replace("eye=1", "eye=0"), log.replace("10.5", "11"),
                        log.replace("10.5", "unchanged"), log + "\nGame changed shadow distance"]:
            with self.assertRaises(ValueError):
                shadow_readbacks(invalid, 1, 12)

    def test_settings_require_observed_camera_state(self):
        with tempfile.TemporaryDirectory() as tmp:
            folder = Path(tmp)
            log = folder / "test.log"
            config = folder / "post-test.cfg"
            for enabled in (False, True):
                config.write_text(f"[UI]\nLightweightOverlayCamera = {enabled}\nFullViewCanvasName = Fade\n")
                prefix = f"OVERLAY_CAMERA lightweight={enabled} sceneDepth=3 sceneHdr=True sceneMsaa=True "
                inherited = "uiDepth=3 uiHdr=True uiMsaa=True"
                reduced = "uiDepth=0 uiHdr=False uiMsaa=False"
                log.write_text(prefix + (reduced if enabled else inherited))
                cfg, scene, ui = settings(folder, enabled)
                self.assertEqual(cfg["UI"], {"fullviewcanvasname": "Fade"})
                self.assertEqual(scene != ui, enabled)
                with self.assertRaisesRegex(ValueError, "configuration"):
                    settings(folder, not enabled)
                log.write_text(prefix + (inherited if enabled else reduced))
                with self.assertRaisesRegex(ValueError, "private camera"):
                    settings(folder, enabled)
