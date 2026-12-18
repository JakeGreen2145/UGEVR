import json
from pathlib import Path
import unittest
from copy import deepcopy

from diagnostics.hmd_profiles import load, verify, game_probe, game_audit, eye_size


class ProfileChecks(unittest.TestCase):
    def setUp(self):
        self.rows, self.fingerprint = load()
        self.index = self.rows[3]
        self.records = json.loads((Path(__file__).parent / "fixtures/headset-profiles-v1.json").read_text())
        self.snapshot = self.records["index"]

    def test_game_requires_profile_layout_and_package_consistency(self):
        layout = [dict(model=f"Oculus Quest2 ({side} Controller)", axes=[2, 3, 3])
                  for side in ("Left", "Right")]
        data = dict(self.snapshot, controllerLayout=layout)
        observed = game_probe("index", "one", data)
        self.assertEqual(eye_size(observed, "1.25"), (2205, 2450))
        game_audit("index", "one", [data]*4, observed)
        with self.assertRaisesRegex(ValueError, "Identity"):
            game_probe("quest3", "one", data)
        with self.assertRaisesRegex(ValueError, "controller layout"):
            game_probe("index", "one", dict(data, controllerLayout=layout[::-1]))
        for profile, package, probes, expected in [
            ("index", "two", [data]*4, observed), ("index", "one", [data]*3, observed),
            (None, None, [data]*4, None), ("index", "one", [data]*3+[dict(data, model="old")], observed)
        ]:
            with self.subTest(profile=profile, package=package), self.assertRaises(ValueError):
                game_audit(profile, package, probes, expected)

    def test_observed_matrix(self):
        for row in self.rows:
            with self.subTest(profile=row["id"]):
                verify(row, self.fingerprint, self.records[row["id"]])

    def test_reject_mismatched_runtime(self):
        for key, value in (("refreshHz", 90), ("model", "Valve Index HMD"),
                           ("serial", "other"), ("hands", ["unityvrtest", ""]),
                           ("width", 1960), ("connected", False), ("valid", False),
                           ("viewports", self.snapshot["viewports"][::-1]),
                           ("eyeToHead", self.snapshot["eyeToHead"][::-1])):
            with self.subTest(key=key), self.assertRaises(ValueError):
                verify(self.index, self.fingerprint, dict(self.snapshot, **{key: value}))

    def test_reject_mismatched_projection_and_stale_build(self):
        data = deepcopy(self.snapshot)
        data["projectionRaw"][1]["bottom"] = 0.5
        with self.assertRaisesRegex(ValueError, "Projection"):
            verify(self.index, self.fingerprint, data)
        with self.assertRaisesRegex(ValueError, "Identity"):
            verify(self.index, "stale", self.snapshot)
