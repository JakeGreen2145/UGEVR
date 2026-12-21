import hashlib
import json
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

from diagnostics.compatibility_matrix import inventory, read_candidate, TEARDOWN_WARNING


class StackInventory(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        root = Path(temp.name)
        self.run = root / ("unity-stack-" + "a"*32)
        self.session = self.run / "session"
        self.session.mkdir(parents=True)
        self.package = root / "package"
        self.identity = dict(sourceDirty=False, manifestSha256="b"*64, sourceRevision="a"*40, payloadFiles=26)
        self.candidate = dict(backend="Mono", pipeline="URP", runtime="OpenVR", graphics="D3D11",
                              unity="2019.4.31f1", playerSha256="c"*64, adapterInputsSha256="d"*64,
                              overlay=False, temporal=False, poseWait=False, package=self.identity.copy())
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

    def write_fixture(self):
        for path, value in [(self.run/"result.json", self.result), (self.run/"launch.yaml", self.receipt),
                            (self.run/"stop.yaml", self.stop), (self.run/"shutdown.json", dict(GracefulExit=True)),
                            (self.session/"receipt.yaml", self.receipt), (self.session/"injector-status.yaml", self.status)]:
            path.write_text(json.dumps(value))
        for i in range(3):
            (self.session/f"probe-stack-{i}.json").write_text(json.dumps(self.probe))
        (self.run/"player.log").write_text(self.log)

    def report(self, copies=1):
        self.write_fixture()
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

    def test_exact_replay_preserves_history(self):
        self.write_fixture()
        inputs = [(self.run, self.package)]
        history = inventory(inputs)
        self.assertNotIn("revalidation", history)
        report = inventory(inputs, self.candidate)
        self.assertEqual(report.pop("revalidation"), dict(candidate=self.candidate, state="controlled-replay",
                         simulatorOnlyQualified=False,
                         comparisons=[dict(run=self.run.name, state="controlled-replay", changedFields=[],
                                           simulatorOnlyQualified=False)]))
        self.assertEqual(report, history)

    def test_revalidation_triggers(self):
        self.write_fixture()
        changes = dict(backend="IL2CPP", pipeline="HDRP", runtime="OpenXR", graphics="D3D12",
                       playerSha256="e"*64, adapterInputsSha256="f"*64, unity="2021.3.1f1",
                       overlay=True, temporal=True, poseWait=True)
        packages = dict(sourceRevision="b"*40, sourceDirty=True, manifestSha256="e"*64,
                        payloadFiles=27, archiveSha256="f"*64)
        changes.update({"package."+k: v for k, v in packages.items()})
        for key, value in changes.items():
            with self.subTest(key=key):
                candidate = dict(self.candidate, package=self.identity.copy())
                if key.startswith("package."):
                    candidate["package"][key.split(".")[1]] = value
                else:
                    candidate[key] = value
                report = inventory([(self.run, self.package)], candidate)
                result = report["revalidation"]
                self.assertEqual(result["state"], "invalidated")
                self.assertEqual(result["comparisons"], [dict(run=self.run.name, state="invalidated",
                                                              changedFields=[key], simulatorOnlyQualified=False)])
                observed, = [cell for cell in report["cells"] if cell["runs"]]
                self.assertEqual(observed["evidence"], "controlled-replay")
                self.assertEqual(observed["runs"][0]["package"], self.identity)

    def test_mixed_history_requires_one_complete_match(self):
        original = dict(self.candidate, run="one")
        other = dict(original, run="two", playerSha256="e"*64, adapterInputsSha256="f"*64)
        inputs = [(Path(name), self.package) for name in ("one", "two")]
        with patch("diagnostics.compatibility_matrix.replay", side_effect=[original, other]*2):
            result = inventory(inputs, self.candidate)["revalidation"]
            self.assertEqual(result["state"], "controlled-replay")
            self.assertEqual([c["state"] for c in result["comparisons"]], ["controlled-replay", "invalidated"])
            mixed = dict(self.candidate, playerSha256=other["playerSha256"])
            self.assertEqual(inventory(inputs, mixed)["revalidation"]["state"], "invalidated")

    def test_missing_and_invalid_evidence(self):
        report = inventory([], self.candidate)
        self.assertEqual(report["revalidation"]["state"], "unverified")
        self.assertTrue(all(cell["evidence"] == "unverified" for cell in report["cells"]))
        for change in [dict(backend="unknown"), dict(temporal=0), dict(playerSha256=""),
                       dict(package={}), dict(package=dict(self.identity, sourceDirty=0)), dict(profile="other")]:
            with self.subTest(change=change), self.assertRaises(ValueError):
                inventory([], dict(self.candidate, **change))
        self.write_fixture()
        self.verify.side_effect = ValueError("bad capture")
        with self.assertRaisesRegex(ValueError, "bad capture"):
            inventory([(self.run, self.package)], self.candidate)

    def test_candidate_file_refuses_conflicting_identity_fields(self):
        path = self.run / "candidate.yaml"
        valid = json.dumps(self.candidate)
        path.write_text(valid)
        self.assertEqual(read_candidate(path), self.candidate)
        for original, duplicate in [('{"backend"', '{"graphics":"D3D12","backend"'),
                                    ('{"sourceDirty"', '{"sourceDirty":true,"sourceDirty"')]:
            with self.subTest(field=original):
                path.write_text(valid.replace(original, duplicate))
                with self.assertRaisesRegex(ValueError, "Duplicate"):
                    read_candidate(path)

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

    def test_authored_pipeline_isolated_from_injector_candidates(self):
        self.write_fixture()
        seal = "e"*64
        result = dict(backend="IL2CPP", pipeline="URP", runtime="OpenVR", graphics="D3D11",
                      simulatorOnlyQualified=True, source="f"*40)
        with patch("diagnostics.il2cpp_openvr_stack_evidence.replay", return_value=result) as check:
            report = inventory([(self.run, self.package)], self.candidate,
                               il2cpp_stacks=[("URP", self.run, seal)])
            check.assert_called_once_with(self.run, receipt_sha256=seal, pipeline="URP")
        self.assertEqual(len(report["cells"]), 24)
        self.assertEqual([c["runs"][0]["run"] for c in report["cells"] if c["runs"]],
                         [self.run.name, seal])
        self.assertEqual([c["run"] for c in report["revalidation"]["comparisons"]], [self.run.name])
        cell, = [c for c in report["cells"] if c["backend"] == "IL2CPP" and c["simulatorOnlyQualified"]]
        self.assertEqual((cell["pipeline"], cell["graphics"], cell["runtime"]), ("URP", "D3D11", "OpenVR"))

    def test_authored_refuses_route_confusion_or_duplicate_receipt(self):
        inputs = [("HDRP", self.run, "1"*64)]
        result = dict(backend="IL2CPP", pipeline="HDRP", runtime="OpenVR", graphics="D3D11",
                      simulatorOnlyQualified=True)
        with patch("diagnostics.il2cpp_openvr_stack_evidence.replay") as check:
            for delta in [dict(backend="Mono"), dict(pipeline="URP"), dict(runtime="OpenXR"),
                          dict(graphics="D3D12"), dict(simulatorOnlyQualified=False)]:
                check.return_value = dict(result, **delta)
                with self.subTest(delta=delta), self.assertRaisesRegex(ValueError, "route or qualification"):
                    inventory([], il2cpp_stacks=inputs)
            check.return_value = result
            with self.assertRaisesRegex(ValueError, "Duplicate IL2CPP"):
                inventory([], il2cpp_stacks=inputs*2)

    def test_authored_requires_independent_seal_and_matching_pipeline(self):
        directory = self.run
        receipt = directory / "receipt.json"
        receipt.write_bytes(b"{}")
        with self.assertRaises(ValueError):
            inventory([], il2cpp_stacks=[("Built-in", directory, "bad")])
        with self.assertRaises(ValueError):
            inventory([], il2cpp_stacks=[("Built-in", directory, "0"*64)])
        data = dict(route=dict(backend="IL2CPP", pipeline="HDRP", runtime="OpenVR",
                               graphics="D3D11", unity="2019.4.31f1"), source="a"*40,
                    nonce="", project="", pins={}, editorPath="", runtimeClientSha256="")
        receipt.write_bytes(json.dumps(data).encode())
        seal = hashlib.sha256(receipt.read_bytes()).hexdigest()
        with self.assertRaisesRegex(ValueError, "Unsupported IL2CPP evidence route"):
            inventory([], il2cpp_stacks=[("URP", directory, seal)])
