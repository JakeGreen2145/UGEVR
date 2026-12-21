import json
import unittest
from pathlib import Path, PureWindowsPath

from diagnostics.steamxr_child_environment import MANIFEST, readiness, staged_environment
from diagnostics.steamxr_evidence import VALVE


class SteamXrChildEnvironmentTests(unittest.TestCase):
    def setUp(self):
        self.scope = PureWindowsPath("X:/fixture/openvr-" + "a" * 32)
        self.provider = PureWindowsPath("X:/fixture/unityvrtest/driver")
        self.registry = {
            "runtime": [str(MANIFEST.parent)], "external_drivers": [str(self.provider)],
            "config": [str(self.scope / "config")], "log": [str(self.scope / "logs")],
            "jsonid": "vrpathreg", "version": 1,
        }
        self.manifest = json.dumps({
            "file_format_version": "1.0.0", "runtime": {
                "library_path": str(PureWindowsPath("bin/vrclient_x64.dll")),
                "VALVE_runtime_is_steamvr": True,
            },
        }).encode()

    def stage(self, parent):
        return staged_environment(
            parent, self.scope, json.dumps(self.registry).encode(), self.manifest, self.provider,
        )

    def test_player_and_launcher_require_the_same_valve_loader_digest(self):
        root = Path(__file__).resolve().parents[1]
        source = (root / "diagnostics/UnityDirectSimulator/DirectSimulatorEntry.cs").read_text(encoding="utf-8")
        self.assertIn(f'SteamLoaderDigest = "{VALVE["loader"].upper()}";', source)

    def test_child_only_exact_binding(self):
        parent = {"xr_runtime_json": "ambient", "XR_ENABLE_API_LAYERS": "ambient", "Vr_Override": "ambient", "PATH": "keep"}
        child = self.stage(parent)
        self.assertEqual(parent["xr_runtime_json"], "ambient")
        self.assertEqual(child["XR_RUNTIME_JSON"], str(MANIFEST))
        self.assertEqual(child["VR_CONFIG_PATH"], str(self.scope / "config"))
        self.assertEqual(child["PATH"], "keep")
        self.assertNotIn("XR_ENABLE_API_LAYERS", child)
        self.assertNotIn("Vr_Override", child)
        self.assertFalse(readiness()["startupAllowed"])

    def test_refuses_mixed_roots_and_second_provider(self):
        self.registry["runtime"] = ["X:/separate-provider-free-runtime"]
        with self.assertRaisesRegex(ValueError, "disagree"):
            self.stage({})
        self.registry["runtime"] = [str(MANIFEST.parent)]
        self.registry["external_drivers"].append("X:/second/driver")
        with self.assertRaisesRegex(ValueError, "disagree"):
            self.stage({})
