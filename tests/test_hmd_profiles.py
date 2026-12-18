import json
from pathlib import Path
import unittest
from copy import deepcopy

from diagnostics.hmd_profiles import load, verify


class ProfileChecks(unittest.TestCase):
    def setUp(self):
        self.rows, self.fingerprint = load()
        self.index = self.rows[3]
        self.records = json.loads((Path(__file__).parent / "fixtures/headset-profiles-v1.json").read_text())
        self.snapshot = self.records["index"]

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
