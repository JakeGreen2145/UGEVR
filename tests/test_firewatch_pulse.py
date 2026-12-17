import json
from datetime import datetime, timezone
from pathlib import Path
import tempfile
import unittest

from diagnostics.verify_firewatch_pulse import check_pulse


class FirewatchPulseTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.folder = Path(tmp.name)

    def verify(self, label="menuDown", change=None, tap=220):
        def stamp(ms):
            return datetime.fromtimestamp(10 + ms / 1000, timezone.utc).isoformat()

        duration, y, a = {"menuDown": (tap, -.95, 0), "menuUp": (tap, .95, 0),
                          "confirmResume": (400, 0, 1)}[label]
        (self.folder / f"{label}-origin.txt").write_text(stamp(0))
        (self.folder / f"{label}-input.txt").write_text(f"111 {duration} 0 {y} 0 0 0 {a} 0 0")
        rows = [dict(type="begin", expectedScenePid=42, expectedProcessStartUtcTicks=123)]
        for i, ms in enumerate(range(-180, 820, 50)):
            down = 0 <= ms < duration
            hands = []
            for side in ("left", "right"):
                axis = y if down and side == "left" else 0
                mask = 128 if down and a and side == "right" else 0
                hands.append(dict(role=side.title()+"Hand", serial=dict(value="unityvr-diagnostic-"+side),
                                  connected=True, poseValid=True, stateAvailable=True, axis1Type=dict(value=3),
                                  axes=[[0, axis]] + [[0, 0]] * 4, pressed=str(mask)))
            snapshot = dict(status="observed", controllers=hands, inputAvailable=True,
                            focusProcessBefore=42, focusProcessAfter=42, expectedScenePid=42)
            if change:
                change(ms, snapshot)
            rows.append(dict(type="sample", sequence=i, timestamp=stamp(ms), status="observed",
                             processStartBefore=123, processStartAfter=123, inputAvailableBefore=True,
                             inputAvailableAfter=True, snapshot=snapshot))
        rows.append(dict(type="end", samples=len(rows)-1, shutdownConfirmed=True))
        (self.folder / f"{label}-window.jsonl").write_text("\n".join(map(json.dumps, rows)))
        return check_pulse(self.folder, label, 42, 123)

    def test_receipt(self):
        for label, count in (("menuDown", 4), ("menuUp", 4), ("confirmResume", 8)):
            self.assertEqual(self.verify(label), count)
        self.assertEqual(self.verify(tap=140), 3)
        for label in ("menuDown", "menuUp"):
            self.assertEqual(self.verify(label, tap=160), 3)
        with self.assertRaises(ValueError):
            self.verify(tap=180)

    def test_single_held_sample_still_fails(self):
        def single(ms, snapshot):
            if ms != 70:
                snapshot["controllers"][0]["axes"][0][1] = 0
        for duration in (140, 160):
            with self.assertRaisesRegex(ValueError, "Insufficient baseline, held or release"):
                self.verify("menuUp", single, duration)

    def test_reject_invalid_windows(self):
        for case in ("missed", "late", "wrong", "stale", "focus", "stuck"):
            def change(ms, snapshot):
                axis = snapshot["controllers"][0]["axes"][0]
                if case == "focus":
                    snapshot["focusProcessAfter"] = 43
                elif case == "missed":
                    axis[1] = 0
                elif case == "late":
                    axis[1] = -.95 if 220 <= ms < 320 else 0
                elif case == "wrong":
                    axis[1] *= -1
                elif (case == "stale" and ms < 0) or (case == "stuck" and ms >= 220):
                    axis[1] = -.95
            with self.subTest(case=case), self.assertRaises(ValueError):
                self.verify(change=change)
