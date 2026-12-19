from unittest import TestCase
from unittest.mock import patch

from diagnostics.hmd_profiles import IDS
from diagnostics.smoke_evidence import STANDARD_SWITCHES, profile_hash, route_hash
from diagnostics.replay_smoke import replay_matrix, save_isolation


class ProfileMatrix(TestCase):
    def setUp(self):
        self.reports = {}
        self.receipt = dict(unity_version="2017.4.40f1", runtime="openvr")
        self.receipt.update(dict.fromkeys((
            "profile_game_id", "profile_global_revision", "profile_personal_revision", "shared_profile",
            "requested_game_preset", "requested_render_preset", "requested_render_scale",
            "requested_Tracking_UnitsPerMeter", "requested_Tracking_RetainGamePitchAndRoll",
            "requested_Tracking_CameraPreset1", "requested_Tracking_CameraPreset2",
            "requested_Tracking_CameraPreset3", "requested_Tracking_CameraSlot"), "1"))
        self.options = dict.fromkeys(STANDARD_SWITCHES, False)
        for profile in IDS:
            headset = dict(profile=profile, package="a"*64, fingerprint="b"*64)
            identity = dict(route=route_hash(self.receipt, dict(self.options, hmdProfile=profile)),
                            components="c"*64, profile=profile_hash(self.receipt), headset=headset)
            worker = dict(package=dict(manifestSha256=headset["package"]), evidenceIdentity=identity,
                          stage="done", passed=True, headset=headset)
            self.reports[profile] = dict(worker=worker, hmdProfile=profile, scenario="Firewatch", passed=True)

    def audit(self):
        with patch("diagnostics.replay_smoke.load_report", side_effect=lambda root, run: self.reports[run]), \
             patch("diagnostics.replay_smoke.session_records", return_value=(self.receipt, {})), \
             patch("diagnostics.replay_smoke.replay", side_effect=lambda run, package: dict(
                 replayPassed=True, originalPassed=True, driverIsolation=None,
                 saveIsolationVerified=run != "index", elapsedMs=20)) as replay:
            result = replay_matrix(IDS, "distribution")
            self.assertEqual(replay.call_count, 5)
            self.assertEqual(result["elapsedMs"], 100)
            self.assertEqual(result["driverIsolation"], dict.fromkeys(IDS))
            self.assertEqual(result["saveIsolationVerified"], {key: key != "index" for key in IDS})

    def test_complete_and_duplicate(self):
        self.audit()
        self.reports["index"] = self.reports["frame"]
        with self.assertRaisesRegex(ValueError, "duplicate"):
            self.audit()

    def test_mixed_distribution(self):
        worker = self.reports["quest3"]["worker"]
        worker["headset"]["package"] = worker["package"]["manifestSha256"] = "e"*64
        with self.assertRaisesRegex(ValueError, "Mixed"):
            self.audit()

    def test_one_timing_variant(self):
        self.reports["index"]["worker"]["evidenceIdentity"]["route"] = route_hash(
            self.receipt, dict(self.options, hmdProfile="index", measure_timing=True))
        with self.assertRaisesRegex(ValueError, "standard smoke route"):
            self.audit()

    def test_failed_original(self):
        self.reports["index"]["passed"] = False
        with self.assertRaisesRegex(ValueError, "Failed"):
            self.audit()

    def test_stale_profile_hash(self):
        self.receipt["requested_Tracking_CameraSlot"] = "2"
        with self.assertRaisesRegex(ValueError, "Profile differs"):
            self.audit()

    def test_save_receipts_bound_to_the_same_run_and_fixture(self):
        from diagnostics.smoke_saves import FIXTURES
        report = self.reports["index"]
        report["saveHashes"] = 3
        self.assertFalse(save_isolation("run", report))
        with patch.dict(report, saveFailure="inventory changed"), self.assertRaisesRegex(ValueError, "recovery"):
            save_isolation("run", report)
        identity = dict(run="run", fixture=FIXTURES["Firewatch"][2])
        report["saveIsolation"] = dict(identity, isolated=True)
        report["saveRecovery"] = dict(identity, restored=True, saveHashes=3)
        with self.assertRaisesRegex(ValueError, "isolation"):
            save_isolation("run", report)
        report["worker"]["saveIsolation"] = dict(identity, isolated=True)
        self.assertTrue(save_isolation("run", report))
        for key, value in dict(run="other", fixture="other", restored=False, saveHashes=4).items():
            with self.subTest(key=key), patch.dict(report["saveRecovery"], {key: value}):
                with self.assertRaisesRegex(ValueError, "recovery"):
                    save_isolation("run", report)
