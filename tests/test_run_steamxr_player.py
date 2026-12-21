import unittest

from diagnostics.run_steamxr_player import component_passed


class SteamXRComponentTests(unittest.TestCase):
    def test_accepts_compound_submission_with_mirror_explicitly_unverified(self):
        receipt = dict(avg_ms=20, p50_ms=19, p95_ms=21, p99_ms=30, fps=50,
                       sample_count=89, basis="OpenXR predicted display cadence",
                       pose=True, recenter=True, stereoMirrorVerified=False)
        rows = [f"UGEVR_STEAMXR submit frame={i} session=7" for i in range(1, 91)]
        drain = "UGEVR_STEAMXR DRAINED submission and input telemetry; mirror not verified"
        log = "\n".join([*rows, drain])
        self.assertTrue(component_passed(receipt, log))
        self.assertFalse(component_passed({**receipt, "recenter": False}, log))
        self.assertFalse(component_passed({**receipt, "fps": float("nan")}, log))
        self.assertFalse(component_passed(receipt, "\n".join(rows)))
        self.assertFalse(component_passed(receipt, "\n".join([*rows[1:], drain])))
