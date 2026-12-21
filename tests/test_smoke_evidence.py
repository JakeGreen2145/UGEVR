import copy
from pathlib import Path
import tempfile
import unittest

from diagnostics.smoke_evidence import compare, evidence_identity, fingerprint, game_components, verify_game_components


class EvidenceTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        for name in ("Firewatch.exe", "UnityPlayer.dll", "Firewatch_Data/globalgamemanagers",
                     "Firewatch_Data/Managed/Assembly-CSharp.dll", "Firewatch_Data/Managed/UnityEngine.CoreModule.dll"):
            path = self.root/name
            path.parent.mkdir(exist_ok=True, parents=True)
            path.write_bytes(name.encode())
        self.receipt = dict(executable_sha256=game_components(self.root, "Firewatch")["Firewatch.exe"],
                            unity_version="2017.4.40f1", runtime="openvr", profile_game_id="steam:383870",
                            profile_global_revision="0", profile_personal_revision="1", shared_profile="absent",
                            requested_game_preset="firewatch-observed-menu-v1", requested_render_scale="1.25",
                            requested_render_preset="slice-copy-tilt-fov-v1", requested_Tracking_CameraSlot="2",
                            requested_Tracking_UnitsPerMeter="1.25", requested_Tracking_RetainGamePitchAndRoll="true",
                            requested_Tracking_CameraPreset1="0,50,0", requested_Tracking_CameraPreset2="40,0,-80",
                            requested_Tracking_CameraPreset3="-30,25,50")
        self.package = dict(manifestSha256="a"*64)
        self.options = dict(pause_comparison=True)
        self.baseline = self.report()

    def test_title_pin_checks_independent_staged_build_bytes(self):
        components = game_components(self.root, "Firewatch")
        pin = fingerprint(components)
        self.assertEqual(verify_game_components(self.root, "Firewatch", pin), components)
        with self.assertRaisesRegex(ValueError, "independently approved"):
            verify_game_components(self.root, "Firewatch", None)
        (self.root / "Firewatch_Data/Managed/Assembly-CSharp.dll").write_bytes(b"different build")
        with self.assertRaisesRegex(ValueError, "digest mismatch"):
            verify_game_components(self.root, "Firewatch", pin)

    def report(self):
        identity = evidence_identity("Firewatch", game_components(self.root, "Firewatch"), self.package,
                                     self.receipt, self.options)
        return dict(scenario="Firewatch", passed=True, runtimeStopped=True, copyRemoved=True,
                    worker=dict(scenario="Firewatch", passed=True, stage="done", restored=True,
                                livePayloadVerified=True, evidenceIdentity=identity, package=self.package.copy(),
                                metrics=dict(submittedPairs=7, inputReleased=True, maxCoverageDelta=.005,
                                             reticlePixels=dict(walk=[50,51], unpause=[52,53]))))

    def test_changed_components_profile_package_and_route_require_new_evidence(self):
        self.assertFalse(compare(self.baseline, self.report())["revalidationRequired"])
        (self.root/"UnityPlayer.dll").write_bytes(b"changed")
        self.assertEqual(compare(self.baseline, self.report())["changed"], ["components"])
        self.receipt["requested_Tracking_CameraSlot"] = "1"
        self.options["pause_comparison"] = False
        self.package["manifestSha256"] = "b"*64
        other = self.report()
        other["passed"] = False
        result = compare(self.baseline, other)
        self.assertEqual(result["changed"], ["components","package","profile","route"])
        self.assertTrue(result["revalidationRequired"])
        self.assertEqual(set(result["reference"].values()), {"experimental"})
        self.assertEqual(set(result["candidate"].values()), {"untested"})
        self.assertEqual(result["physical"], "untested")

    def test_headset_fingerprint_changes_require_revalidation(self):
        other = self.report()
        other["hmdProfile"] = "index"
        worker = other["worker"]
        with self.assertRaisesRegex(ValueError, "Headset"):
            compare(self.baseline, other)
        worker["headset"] = worker["evidenceIdentity"]["headset"] = dict(
            profile="index", package=self.package["manifestSha256"], fingerprint="b"*64)
        self.assertEqual(compare(self.baseline, other)["changed"], ["headset"])
        other["hmdProfile"] = "frame"
        with self.assertRaisesRegex(ValueError, "Headset"):
            compare(self.baseline, other)

    def test_pose_wait_changes_effective_profile_identity(self):
        self.receipt.update(requested_pose_completion_wait_ms="12", pose_completion_wait_ms="12",
                            pose_completion_wait_ms_source="personal")
        self.assertEqual(compare(self.baseline, self.report())["changed"], ["profile"])

    def test_spectator_requires_matching_startup_and_new_evidence(self):
        self.receipt.update(requested_spectator_mode="left-flipped", spectator_mode_source="personal")
        with self.assertRaisesRegex(ValueError, "Spectator startup"):
            self.report()
        self.receipt["spectator_mode"] = "left-flipped"
        self.assertEqual(compare(self.baseline, self.report())["changed"], ["profile"])

    def test_motion_is_part_of_profile_identity(self):
        self.receipt.update(requested_Tracking_BaseYHalfLifeMs="-1", base_motion_ms="0,-1,0,0")
        self.assertEqual(compare(self.baseline, self.report())["changed"], ["profile"])

    def test_no_inheritance_even_on_same_identity(self):
        other = copy.deepcopy(self.baseline)
        other["worker"]["metrics"] = dict(submittedPairs=1)
        evidence = compare(self.baseline, other)["candidate"]
        self.assertEqual(evidence, dict(stereo="experimental", inputRelease="untested", pausePanel="untested"))
        other["worker"]["restored"] = False
        self.assertEqual(set(compare(self.baseline, other)["candidate"].values()), {"untested"})

    def test_refuse_unbound_or_incomplete_evidence(self):
        other = self.report()
        other["worker"]["package"]["manifestSha256"] = "d"*64
        with self.assertRaises(ValueError):
            compare(self.baseline, other)
        del other["worker"]["evidenceIdentity"]
        with self.assertRaises(ValueError):
            compare(self.baseline, other)
        (self.root/"Firewatch.exe").write_bytes(b"replacement")
        with self.assertRaises(ValueError):
            self.report()
