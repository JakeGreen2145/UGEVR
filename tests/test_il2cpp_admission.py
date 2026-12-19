"""Synthetic inputs only. Inspect emitted PE bytes without running the target."""
import hashlib
import json
from pathlib import Path
import struct
import subprocess
import sys
import tempfile
import unittest

from test_inspect_cli import ROOT, build_managed, native, write

sys.path.insert(0, str(ROOT / "scripts"))
import inspect_il2cpp as audit
from generated_core import ISSUE, INTERNAL, definitions, evidence

SOURCE = """
namespace UnityEngine {
    public class Camera {
        static Camera() { System.IO.File.WriteAllText("target-ran", "unexpected"); }
        public void Render() { throw new System.NotSupportedException("unstripping failed"); }
        public void CopyFrom(object other) {}
        public static Camera main { get { return null; } }
        public static void FireOnPreRender(Camera cam) {
            if (cam == null) throw new System.ArgumentNullException();
        }
    }
}
"""


def definition(api, symbol, body):
    return (f"// System.Void {api}\nIL2CPP_EXTERN_C IL2CPP_METHOD_ATTR void {symbol} (void)\n"
            "{\n" + body + "\n}\n")


class Generated(unittest.TestCase):
    def test_managed_evidence_cannot_select_source_reader(self):
        version = dict(artifact="Managed/UnityEngine.CoreModule.dll", source="managed_version_attribute",
                       family="2019.4.31")
        unity = dict(version_state="version_family_evidence", version_family=version["family"],
                     version_evidence=[version])
        self.assertEqual(audit.reader_eligibility(dict(unity=unity)), "player_version_unknown")
        unity["version_state"] = "conflicting_version_evidence"
        self.assertEqual(audit.reader_eligibility(dict(unity=unity)), "conflicting_versions")

    def test_only_linked_engine_call_counts(self):
        key = "System.Void " + ISSUE
        target = "CommandBuffer_IssuePluginEventAndDataInternal_mAA"
        call = definition(ISSUE, "CommandBuffer_IssuePluginEventAndData_mBB", f"    {target}();")
        resolve = f'    _il2cpp_icall_func = ({target}_ftn)il2cpp_codegen_resolve_icall ("{INTERNAL}");'
        impl = definition(INTERNAL, target, resolve + "\n    _il2cpp_icall_func();")

        def result(*parts):
            return evidence(definitions(parts, [key]), key)

        self.assertEqual(result(call, impl), "engine_dispatch_marker")
        self.assertEqual(result(call, impl, impl), "body_only")
        self.assertEqual(result(call.replace("_mAA", "_mCC"), impl), "body_only")
        self.assertEqual(result(call, impl.replace(resolve, "//" + resolve)), "body_only")
        self.assertEqual(result(call, impl.replace(INTERNAL, ISSUE)), "body_only")
        self.assertEqual(result(call, impl.replace("_il2cpp_icall_func();", "")), "body_only")
        self.assertEqual(result(call, call, impl), "ambiguous")
        self.assertEqual(result(call[:-2], "}\n", impl), "not_observed")

    def test_callback_requires_field_and_invocation_in_body(self):
        api = "UnityEngine.Camera::FireOnPreRender(UnityEngine.Camera)"
        key = "System.Void " + api
        source = definition(api, "Camera_FireOnPreRender_mAB",
                            "  ptr->get_onPreRender_1();\n  CameraCallback_Invoke_mAA();")

        def result(text):
            return evidence(definitions([text], [key]), key)

        self.assertEqual(result(source), "callback_dispatch_marker")
        self.assertEqual(result(source.replace("onPreRender", "onPostRender")), "body_only")
        self.assertEqual(result(source.replace("Invoke", "Other")), "body_only")
        self.assertEqual(result(source.replace("void Camera_", "int Camera_")), "not_observed")

    def test_source_limits(self):
        with tempfile.TemporaryDirectory() as temp:
            path = Path(temp) / "UnityEngine.CoreModule1.cpp"
            path.touch()
            with self.assertRaisesRegex(ValueError, "discontinuous"):
                list(audit.sources(path.parent, {}))
            path = path.rename(path.with_name("UnityEngine.CoreModule.cpp"))
            with path.open("wb") as stream:
                stream.truncate(16 * 1024 * 1024 + 1)
            with self.assertRaisesRegex(ValueError, "size limit"):
                list(audit.sources(path.parent, {}))


class Manifests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.exe = Path(temp.name) / "Sample.exe"
        self.assemblies = self.exe.parent / "Sample_Data/ScriptingAssemblies.json"
        self.startup = self.assemblies.with_name("RuntimeInitializeOnLoads.json")

    def test_exact_join_and_independent_evidence(self):
        xr = "Unity.XR.OpenXR"
        hdrp = "Unity.RenderPipelines.HighDefinition.Runtime"
        private = "PrivateExample"
        missing = audit.shipped_manifests(self.exe)
        self.assertEqual([missing[k]["state"] for k in ("assemblies", "startup")], ["missing"] * 2)
        self.assertIsNone(missing["matched"])
        raw = json.dumps(dict(names=[k + ".dll" for k in (xr, hdrp, private)], types=[2, 2, 2])).encode("utf-8-sig")
        write(self.assemblies, raw)
        partial = audit.shipped_manifests(self.exe)
        self.assertEqual(partial["signals"][xr], dict(listed=True, startup_records=None))
        self.assertEqual(partial["assemblies"]["sha256"], hashlib.sha256(raw).hexdigest())
        rows = [hdrp, hdrp, private.lower(), private + ".dll", "Unity.XR.Management"]
        write(self.startup, json.dumps(dict(root=[dict(assemblyName=n) for n in rows])).encode())
        result = audit.shipped_manifests(self.exe)
        self.assertEqual((result["matched"], result["unmatched"]), (2, 3))
        self.assertEqual(result["signals"][hdrp]["startup_records"], 2)
        self.assertEqual(result["signals"][xr]["startup_records"], 0)
        self.assertEqual(result["signals"]["Unity.XR.Management"], dict(listed=False, startup_records=1))
        self.assertEqual((result["active_pipeline"], result["active_xr"]), ("unknown", "unknown"))
        self.assertNotIn(private.lower(), json.dumps(result).lower())
        self.assemblies.unlink()
        partial = audit.shipped_manifests(self.exe)
        self.assertEqual(partial["signals"][hdrp], dict(listed=None, startup_records=2))
        self.assertIsNone(partial["unmatched"])

    def test_refuse_malformed_and_oversize(self):
        write(self.startup, b'{"root":[]}')
        for raw in (b'\xff', b'[]', b'{"names":[]}', b'{"names":[],"types":[1]}',
                    b'{"names":["x.dll","x.dll"],"types":[1,2]}', b'{"names":[null],"types":[1]}',
                    b'{"names":[],"names":[],"types":[]}', b'{"names":[],"types":[],"x":NaN}'):
            write(self.assemblies, raw)
            evidence = audit.shipped_manifests(self.exe)
            self.assertEqual(evidence["assemblies"]["state"], "malformed", raw)
            self.assertEqual(evidence["startup"]["count"], 0)
            self.assertIsNone(evidence["matched"])
        write(self.assemblies, b'{"names":[],"types":[]}'.ljust(65536))
        for raw in (b'{}', b'{"root":{}}', b'{"root":[{}]}', b'{"root":[{"assemblyName":1}]}',
                    b'{"root":[{"assemblyName":" "}]}', b'[' * 2000):
            write(self.startup, raw)
            evidence = audit.shipped_manifests(self.exe)
            self.assertEqual(evidence["startup"]["state"], "malformed")
            self.assertEqual(evidence["assemblies"]["state"], "observed")
        write(self.startup, b'{"root":[]}'.ljust(65537))
        self.assertEqual(audit.shipped_manifests(self.exe)["startup"], {"state": "refused"})
        self.startup.unlink()
        self.startup.mkdir()
        self.assertEqual(audit.shipped_manifests(self.exe)["startup"], {"state": "refused"})


class Admission(unittest.TestCase):
    def test_wrapper_rows_do_not_establish_native_support(self):
        first = dict(signature="A", body="runtime_invoke_marker")
        second = dict(signature="B", body="unknown")
        facts = dict(interop_methods=[first], missing_loader_files=[], unverified_loader_files=["example"],
                     hosted_capabilities={"group": dict(required_methods=[first.copy(), second])})
        report = dict(engine_adapter=dict(il2_cpp=facts),
                      artifacts=[dict(role="interop_wrapper_candidate", state="observed")])
        partial = audit.capability_evidence(report)
        self.assertEqual(partial["finding"], "incomplete_wrapper_evidence")
        self.assertEqual((partial["unknown_signatures"], partial["unique_signatures"]), (1, 2))
        second["body"] = "other_il"
        observed = audit.capability_evidence(report)
        self.assertEqual(observed["finding"], "wrapper_rows_observed")
        self.assertEqual(observed["unverified_loader_files"], 1)
        self.assertEqual(observed["native_callability"], "unknown")
        first["body"] = "ambiguous"
        with self.assertRaisesRegex(ValueError, "Conflicting"):
            audit.capability_evidence(report)

    def test_offline_cli(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            wrapper = build_managed(root / "wrapper", "UnityEngine.CoreModule", "1.0.0.0", "1.0", SOURCE)
            original, staged = root / "Original", root / "Prepared"
            for folder in (original, staged):
                write(folder / "Sample.exe", native())
                write(folder / "UnityPlayer.dll", native(exports=["UnityMain"], version=(2019, 4, 31, 1), dll=True))
                write(folder / "GameAssembly.dll", native(exports=["il2cpp_domain_get", "il2cpp_runtime_invoke"], dll=True))
                write(folder / "Sample_Data/il2cpp_data/Metadata/global-metadata.dat", struct.pack("<II", 0xfab11baf, 24))
            core = staged / "BepInEx/interop/UnityEngine.CoreModule.dll"
            write(core, wrapper.read_bytes())
            cpp = (original / "Sample_BackUpThisFolder_ButDontShipItWithYourGame/il2cppOutput"
                   / "UnityEngine.CoreModule.cpp")
            write(cpp, definition("UnityEngine.Camera::Render()", "Camera_Render_mFA", "  return;").encode())

            def run(*args, ok=True):
                result = subprocess.run([sys.executable, "-I", ROOT / "scripts/inspect_il2cpp.py",
                                         "--game-exe", staged / "Sample.exe", *args],
                                        cwd=staged, capture_output=True, timeout=45)
                if not ok:
                    self.assertNotEqual(result.returncode, 0)
                    self.assertFalse(result.stdout)
                    return result.stderr
                self.assertEqual(result.returncode, 0, result.stderr)
                adapter = json.loads(result.stdout)["engine_adapter"]
                self.assertEqual(adapter["route"], "il2cpp_host_unavailable")
                facts = adapter["il2_cpp"]
                self.assertFalse(facts["launch_supported"])
                self.assertFalse(facts["offline_evidence"]["loader_pins_matched"])
                return facts

            def snapshot():
                return {p: p.read_bytes() for folder in (original, staged) for p in folder.rglob("*") if p.is_file()}

            before = snapshot()
            without = run()
            self.assertTrue(all(m["generated_cpp"] == "not_supplied" for m in without["interop_methods"]))
            self.assertEqual(without["offline_evidence"]["source_reader"],
                             dict(format="unity_2019_coremodule", eligibility="eligible", result="not_supplied"))
            facts = run("--player", original)
            self.assertEqual(facts["offline_evidence"]["source_reader"]["result"], "inspected")
            methods = {m["signature"].split("::")[1]: m for m in facts["interop_methods"]}
            self.assertEqual(methods["Render()"]["body"], "throwing_stub")
            self.assertEqual(methods["Render()"]["generated_cpp"], "body_only")
            self.assertEqual(methods["Render()"]["observation"], "wrapper_gap")
            self.assertEqual(methods["CopyFrom(UnityEngine.Camera)"]["body"], "not_observed")
            self.assertEqual(methods["FireOnPreRender(UnityEngine.Camera)"]["body"], "other_il")
            self.assertEqual(before, snapshot())
            old = facts["offline_evidence"]["identity_sha256"]
            detailed = run("--player", original, "--capabilities")
            summary = detailed.pop("capability_evidence")
            self.assertEqual(detailed, facts)
            self.assertEqual(summary["finding"], "wrapper_gap")
            self.assertEqual(summary["stripping"], "unknown")
            self.assertIn(methods["Render()"]["signature"], summary["wrapper_gaps"]["throwing_stub"])
            self.assertIn(methods["CopyFrom(UnityEngine.Camera)"]["signature"], summary["wrapper_gaps"]["not_observed"])
            self.assertGreater(summary["missing_loader_files"], 0)
            self.assertIsNotNone(old)
            cpp.write_bytes(cpp.read_bytes() + b"\n")
            self.assertNotEqual(old, run("--player", original)["offline_evidence"]["identity_sha256"])
            cpp.unlink()
            self.assertIn(b"Missing or discontinuous", run("--player", original, ok=False))

            # Invalid UTF-8 must never enter the 2019 parser for an ineligible build.
            cpp.write_bytes(b"\xff")
            conflict = original / "Sample_Data/Managed/UnityEngine.CoreModule.dll"
            write(conflict, wrapper.read_bytes())
            original_only = run("--player", original)
            self.assertEqual(original_only["offline_evidence"]["source_reader"],
                             dict(format="unity_2019_coremodule", eligibility="conflicting_versions",
                                  result="not_inspected"))
            conflict.unlink()
            for version, reason in [(None, "player_version_unknown"),
                                    ((2020, 3, 12, 45766), "unsupported_unity_version")]:
                for folder in (original, staged):
                    write(folder / "UnityPlayer.dll", native(exports=["UnityMain"], version=version, dll=True))
                    if version:
                        write(folder / "Sample_Data/il2cpp_data/Metadata/global-metadata.dat",
                              struct.pack("<II", 0xfab11baf, 27))
                before = snapshot()
                without = run()
                skipped = run("--player", original)
                offline = skipped["offline_evidence"]
                self.assertEqual(offline["source_reader"],
                                 dict(format="unity_2019_coremodule", eligibility=reason, result="not_inspected"))
                self.assertEqual(offline["source_pairing"], "four_player_hashes_matched")
                self.assertEqual(offline["generated_sha256"], {})
                self.assertEqual(offline["stripping"], "unknown")
                self.assertEqual(offline["identity_sha256"], without["offline_evidence"]["identity_sha256"])
                self.assertEqual(without["offline_evidence"]["source_reader"]["result"], "not_supplied")
                self.assertEqual(without["offline_evidence"]["source_reader"]["eligibility"], reason)
                self.assertEqual(skipped["hosted_capabilities"], without["hosted_capabilities"])
                self.assertEqual(skipped["interop_methods"],
                                 [dict(m, generated_cpp="not_inspected") for m in without["interop_methods"]])
                self.assertEqual(before, snapshot())
            core.unlink()
            bare = run("--player", original)
            write(original / "Sample_Data/RuntimeInitializeOnLoads.json", b'{"root":[]}')
            write(staged / "Sample_Data/ScriptingAssemblies.json", b'{"names":["A.dll"],"types":[1]}')
            compared = run("--player", original, "--manifests", "--capabilities")
            summary = compared.pop("capability_evidence")
            self.assertEqual(summary["finding"], "dependency_unavailable")
            self.assertEqual(summary["core_wrapper_state"], "absent")
            self.assertEqual(summary["unique_signatures"], 42)
            self.assertEqual(summary["unknown_signatures"], 42)
            self.assertEqual(summary["wrapper_gaps"], {})
            self.assertEqual(summary["stripping"], "unknown")
            manifests = compared.pop("shipped_manifests")
            self.assertEqual(manifests["startup"]["state"], "missing")
            self.assertEqual(manifests["assemblies"]["count"], 1)
            self.assertEqual(compared, bare)
            write(core, b"invalid")
            invalid = run("--capabilities")["capability_evidence"]
            self.assertEqual(invalid["finding"], "dependency_unavailable")
            self.assertNotEqual(invalid["core_wrapper_state"], "absent")
            self.assertEqual(invalid["wrapper_gaps"], {})
            self.assertTrue(all(m["body"] == m["observation"] == "unknown" and
                                m["generated_cpp"] == "not_inspected" for m in bare["interop_methods"]))
            write(original / "GameAssembly.dll", native(dll=True))
            self.assertIn(b"mismatched", run("--player", original, ok=False))


if __name__ == "__main__":
    unittest.main()
