import json
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

from diagnostics.compatibility_matrix import inventory, TEARDOWN_WARNING


class StackInventory(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        root = Path(temp.name)
        self.run = root / ("unity-stack-" + "a"*32)
        self.session = self.run / "session"
        self.session.mkdir(parents=True)
        self.package = root / "package"
        self.identity = {"sourceDirty": False, "manifestSha256": "b"*64}
        self.result = dict(run=self.run.name, package=self.identity, runtimeStopped=True,
                           restored=True, metrics={}, universal=True)
        self.receipt = dict(process_id="8", run_id="fixture", state="active", runtime="openvr",
                            executable=f"C:/build/{self.run.name}/Player/Stack.exe",
                            unity_version="2019.4.31f1", executable_sha256="c"*64, adapter_inputs_sha256="d"*64)
        self.status = dict(self.receipt, process_id=8, engine_callback_state="stopped",
                           runtime_ready=False, rendering_active=False, last_error=TEARDOWN_WARNING)
        self.stop = dict(self.receipt, process_alive="false", cleanup_complete="true",
                         deployment_restored="true", exit_code="0", state="stopped")
        self.probe = dict(valid=True, connected=True, focusProcess=8, lastRenderer=8,
                          serial="unityvr-diagnostic-simulated-hmd-001")
        self.log = (f"Mono path[0] = 'C:/build/{self.run.name}/Player/Stack_Data/Managed'\n"
                    "Initialize engine version: 2019.4.31f1 (test)\nDirect3D:\n Version: Direct3D 11.0")
        for name, value in [("package_identity", (self.identity, {})), ("verify_restored_payload", None),
                            ("verify", dict(pairs=3, maxHorizontalErrorPx=.3))]:
            mock = patch("diagnostics.compatibility_matrix." + name, return_value=value)
            self.addCleanup(mock.stop)
            setattr(self, name, mock.start())

    def report(self, copies=1):
        for path, value in [(self.run/"result.json", self.result), (self.run/"launch.yaml", self.receipt),
                            (self.run/"stop.yaml", self.stop), (self.run/"shutdown.json", dict(GracefulExit=True)),
                            (self.session/"receipt.yaml", self.receipt), (self.session/"injector-status.yaml", self.status)]:
            path.write_text(json.dumps(value))
        for i in range(3):
            (self.session/f"probe-stack-{i}.json").write_text(json.dumps(self.probe))
        (self.run/"player.log").write_text(self.log)
        return inventory([(self.run, self.package)] * copies)["cells"]

    def test_scope(self):
        cells = self.report()
        self.assertEqual(len(cells), 24)
        self.assertEqual(len({tuple(c[k] for k in ("backend","pipeline","runtime","graphics")) for c in cells}), 24)
        observed, = [cell for cell in cells if cell["evidence"] != "unverified"]
        self.assertEqual([observed[k] for k in ("backend","pipeline","runtime","graphics")],
                         ["Mono", "URP", "OpenVR", "D3D11"])
        self.assertTrue(observed["runs"][0]["teardownDiagnostic"])
        self.verify.assert_called_once()
        self.verify_restored_payload.assert_called_once()
        with self.assertRaisesRegex(ValueError, "Duplicate"):
            self.report(2)

    def test_mismatched_receipts(self):
        for obj, key, val in [(self.stop,"run_id","other"), (self.status,"process_id",9),
                              (self.probe,"lastRenderer",99), (self.status,"runtime","openxr"),
                              (self.status,"last_error","unexpected failure"), (self.stop,"exit_code","1"),
                              (self.result,"package",{}), (self.result,"restored",1),
                              (self.result,"universal","false"), (self.result,"highDefinition",True)]:
            with self.subTest(key=key), patch.dict(obj, {key:val}), self.assertRaises(ValueError):
                self.report()
        self.log = self.log.replace("Direct3D 11", "Direct3D 12")
        with self.assertRaisesRegex(ValueError, "graphics"):
            self.report()
        self.verify.assert_not_called()
