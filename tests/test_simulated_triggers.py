"""The diagnostic driver needs both legacy axis values and click bindings."""
import json
from datetime import datetime, timezone
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

from PIL import Image
from diagnostics.verify_outer_menu import check_menu_frame, check_receiver


class SimulatedTriggers(unittest.TestCase):
    def test_menu_checkpoint_rejects_wrong_selection_before_another_pulse(self):
        with tempfile.TemporaryDirectory() as tmp, patch(
                "diagnostics.verify_outer_menu.check_pair", return_value=0) as pair:
            folder = Path(tmp)
            images = folder / "UnityVR-evidence"
            images.mkdir()
            for label in ("down", "confirm"):
                (folder / f"{label}.frame").write_text("42")
            image = Image.new("RGB", (939, 939))
            path = images / "eye-0-42.png"
            image.save(path)
            with self.assertRaisesRegex(ValueError, "Expected Options"):
                check_menu_frame(folder, "down", .875)
            image.paste("white", (145, 497, 200, 510))
            image.save(path)
            check_menu_frame(folder, "down", .875)
            with self.assertRaisesRegex(ValueError, "Expected Gameplay"):
                check_menu_frame(folder, "confirm", .875)
            image.paste("white", (106, 232, 292, 275))
            image.save(path)
            with self.assertRaisesRegex(ValueError, "Expected Options"):
                check_menu_frame(folder, "down", .875)
            image.paste("black", (145, 497, 200, 510))
            image.save(path)
            check_menu_frame(folder, "confirm", .875)
            self.assertEqual(pair.call_count, 5)

    def test_each_hand_has_its_own_trigger_and_click(self):
        path = (Path(__file__).resolve().parents[1] /
                "diagnostics/test-hmd-driver/driver/resources/input/legacy.json")
        sources = json.loads(path.read_bytes())["bindings"]["/actions/legacy"]["sources"]
        for side in ("left", "right"):
            with self.subTest(side=side):
                buttons = [s["inputs"]["click"]["output"] for s in sources
                           if s["path"] == f"/user/hand/{side}/input/a"]
                self.assertEqual(buttons, [f"/actions/legacy/in/{side}_a_press"])
                bindings = [source for source in sources if source["path"] == f"/user/hand/{side}/input/trigger"]
                self.assertEqual(len(bindings), 2)
                by_mode = {source["mode"]: source for source in bindings}
                prefix = f"/actions/legacy/in/{side}_axis1_"
                self.assertEqual(by_mode["trigger"]["inputs"]["pull"]["output"], prefix + "value")
                self.assertEqual(by_mode["button"]["inputs"]["click"]["output"], prefix + "press")
                thresholds = by_mode["button"]["parameters"]
                self.assertLess(float(thresholds["click_deactivate_threshold"]),
                                float(thresholds["click_activate_threshold"]))

    def test_receiver_requires_release_and_reports_cold_snapshots(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        folder = Path(tmp.name)

        def stamp(t):
            return datetime.fromtimestamp(t, timezone.utc).isoformat()

        def snapshot(t, down, modifier):
            hands = []
            for side, mask, axis in (("left", int(down) << 33, int(down)), ("right", modifier, 0)):
                hands.append(dict(role=side.title()+"Hand", serial=dict(value="unityvr-diagnostic-"+side),
                                  connected=True, poseValid=True, stateAvailable=True, axis1Type=dict(value=3),
                                  axes=[[0, 0], [axis, 0]], pressed=str(mask)))
            return dict(status="observed", timestamp=stamp(t), controllers=hands, inputAvailable=True,
                        focusProcessBefore=42, focusProcessAfter=42, expectedScenePid=42)

        for label, t, modifier in (("modified", 1, 2), ("cancel", 5, 0)):
            pulse = dict(timestamp=stamp(t), command=f"0 1650 0 0 0 0 0 0 {modifier//2} 1")
            (folder / f"{label}-pulse.json").write_text(json.dumps(pulse))
            (folder / f"{label}-snapshot.json").write_text(json.dumps(snapshot(t+.5, not modifier, modifier)))
        rows = [dict(type="begin", expectedScenePid=42, expectedProcessStartUtcTicks=123)]
        for i in range(80):
            t = i / 10
            down = 1 <= t < 2.65 or 5 <= t < 6.65
            rows.append(dict(type="sample", sequence=i, timestamp=stamp(t), status="observed",
                             processStartBefore=123, processStartAfter=123, inputAvailableBefore=True,
                             inputAvailableAfter=True, snapshot=snapshot(t, down, 2 if down and t < 3 else 0)))
        rows.append(dict(type="end", samples=80, shutdownConfirmed=True))

        def verify():
            (folder / "back-window.jsonl").write_text("\n".join(map(json.dumps, rows)))
            return check_receiver(folder, dict(pid=42, start="123"))

        evidence = verify()
        self.assertFalse(evidence["modified"]["snapshot_matches_hold"])
        self.assertTrue(evidence["cancel"]["snapshot_matches_hold"])
        rows[71]["snapshot"] = snapshot(7, True, 0)
        with self.assertRaisesRegex(ValueError, "Unexpected cancel input"):
            verify()
