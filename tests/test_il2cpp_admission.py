"""Synthetic inputs only. Inspect emitted PE bytes without running the target."""
import hashlib
import json
from pathlib import Path
import struct
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

from test_inspect_cli import ROOT, build_managed, native, write

sys.path.insert(0, str(ROOT / "scripts"))
import inspect_il2cpp as audit
import il2cpp_declarations as declarations
from generated_core import ISSUE, INTERNAL, definitions, evidence

SOURCE = """
namespace UnityEngine {
    public class Camera {
        static Camera() { System.IO.File.WriteAllText("target-ran", "unexpected"); }
        public void Render() { throw new System.NotSupportedException("unstripping failed"); }
        public void CopyFrom(object other) {}
        public static Camera main { get { return null; } }
        public delegate void CameraCallback(Camera camera);
        public static CameraCallback onPreRender { get { throw new System.NotSupportedException(); } }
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
    def test_disposal_requires_the_exact_overload_and_true_argument(self):
        key = "UnityEngine.Rendering.CommandBuffer::Dispose"
        target = definition(key + "(System.Boolean)", "CommandBuffer_Dispose_mAB", "  release();")

        def marker(call, implementation=target):
            caller = definition(key + "()", "CommandBuffer_Dispose_mCD", "  " + call)
            return audit.disposal_call(definitions([caller, implementation], audit.SCHEDULER.values()))

        call = "CommandBuffer_Dispose_mAB(__this, (bool)1, /*hidden argument*/NULL);"
        self.assertEqual(marker(call), "direct_true_marker")
        self.assertEqual(marker(call, ""), "unresolved")
        self.assertEqual(marker(call, target + target), "unresolved")
        self.assertEqual(marker(call, target.replace("_mAB", "_mCD")), "unresolved")
        for negative in ("//" + call, '"' + call + '"', call.replace("mAB", "mBA"),
                         call.replace("__this", "other"), call.replace("(bool)1", "false"),
                         call.replace("(bool)1", "0"), call.replace("Dispose", "Release")):
            with self.subTest(call=negative):
                self.assertEqual(marker(negative), "not_observed")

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


def metadata_fixture(*, copy_type=101, repeat=False, owner=1, static=False,
                     callback_owner=101, child=3, field_type=999, invoke_arg=101, invoke_flags=6,
                     field_count=1, nested_count=1):
    # Independent byte layout. The type indices deliberately differ from row numbers.
    strings = bytearray(b"\0")

    def label(value):
        index = len(strings)
        strings.extend(value.encode() + b"\0")
        return index

    def typedef(ns, name, index, start, count, fields=0, nested=0, parent=-1):
        return struct.pack("<17i8H2I", label(name), label(ns), index, index+1, parent, -1, -1, -1,
                           1, 0, start, 0, 0, 0, 0, 0, 0, count, 0, fields, 0, nested, 0, 0, 0, 0, 0)

    def method(name, result, flags, n, first=0, parent=1):
        return struct.pack("<5iI4H", label(name), parent, result, first, -1, 0, flags, 0, 0, n)

    tables = [b""] * 32
    tables[5] = (method("get_main", 101, 22, 0) + method("CopyFrom", 51, 22 if static else 6, 1, parent=owner)
                 + method("FireOnPreRender", 51, 17, 1) + method("Render", 51, 6, 0) * (1 + repeat)
                 + method("add_sceneUnloaded", 51, 22, 1, 1, 2)
                 + method("Invoke", 51, invoke_flags, 1, 2, 3))
    tables[10] = struct.pack("<9i", 0, 0, copy_type, 0, 0, 777, 0, 0, invoke_arg)
    tables[11] = struct.pack("<3i", label("onPreRender"), field_type, 0) * field_count
    tables[15] = struct.pack("<i", child) * nested_count
    tables[19] = (typedef("System", "Void", 51, 0, 0)
                  + typedef("UnityEngine", "Camera", 101, 0, 4+repeat, field_count, nested_count)
                  + typedef("UnityEngine.SceneManagement", "SceneManager", 151, 4+repeat, 1)
                  + typedef("", "CameraCallback", 201, 5+repeat, 1, parent=callback_owner))
    tables[20] = (struct.pack("<10i", label("mscorlib.dll"), 0, 0, 1, 0, 0, 0, 0, 0, 0)
                  + struct.pack("<10i", label("UnityEngine.CoreModule.dll"), 1, 1, 3, 0, 0, 0, 0, 0, 0))
    tables[2] = strings
    raw = bytearray(264)
    struct.pack_into("<II", raw, 0, 0xfab11baf, 24)
    for i, table in enumerate(tables):
        struct.pack_into("<ii", raw, 8 + i * 8, len(raw), len(table))
        raw.extend(table)
    return bytes(raw)


class Declarations(unittest.TestCase):
    def test_camera_callback_identity(self):
        def observed(**kwargs):
            return declarations.inventory(metadata_fixture(**kwargs),
                                          ["UnityEngine.Camera UnityEngine.Camera::get_main()"])["camera_callback"]

        self.assertEqual(observed(field_type=201), dict(field_type="callback_by_value",
                         invoke=dict(state="declaration_match", visibility="public", static=False)))
        for field in (3, 101, 999):
            self.assertEqual(observed(field_type=field)["field_type"], "unknown")
        for count in (0, 2):
            self.assertEqual(observed(field_count=count, field_type=201)["field_type"], "unknown")
        self.assertEqual(observed(nested_count=0)["invoke"]["state"], "owner_not_observed")
        self.assertEqual(observed(invoke_arg=51)["invoke"]["state"], "not_observed")
        self.assertEqual(observed(invoke_arg=999)["invoke"]["state"], "shape_only")
        self.assertEqual(observed(invoke_flags=22)["invoke"]["state"], "not_observed")
        for case in (dict(child=0), dict(child=201), dict(callback_owner=1),
                     dict(nested_count=2), dict(field_type=-1)):
            with self.subTest(case=case), self.assertRaises(ValueError):
                observed(**case)

    def test_method_shapes_and_ranges(self):
        signatures = ["System.Void UnityEngine.Camera::CopyFrom(UnityEngine.Camera)",
                      "System.Void UnityEngine.Camera::Render()"]

        def states(**kwargs):
            rows = declarations.inventory(metadata_fixture(**kwargs), signatures)["methods"]
            return [row["state"] for row in rows]

        self.assertEqual(states(), ["declaration_match"] * 2)
        self.assertEqual(states(repeat=True)[1], "ambiguous")
        self.assertEqual(states(copy_type=999)[0], "shape_only")
        self.assertEqual(states(copy_type=51)[0], "not_observed")
        self.assertEqual(states(static=True)[0], "not_observed")
        raw = metadata_fixture()
        for invalid in (raw[:8], raw[:-1], metadata_fixture(owner=0), metadata_fixture(copy_type=-1)):
            with self.assertRaises(ValueError):
                declarations.inventory(invalid, signatures)
        for slot, start, length in [(2, -1, 8), (5, 264, 32), (19, 264, 1), (20, len(raw), 40)]:
            bad = bytearray(raw)
            struct.pack_into("<ii", bad, 8 + slot * 8, start, length)
            with self.assertRaises(ValueError):
                declarations.inventory(bad, signatures)

    def test_metadata_identity_and_unsupported_versions(self):
        with tempfile.TemporaryDirectory() as temp:
            exe = Path(temp) / "Sample.exe"
            path = exe.parent / "Sample_Data/il2cpp_data/Metadata/global-metadata.dat"
            raw = metadata_fixture()
            write(path, raw + b"x")
            version = dict(artifact="UnityPlayer.dll", source="pe_fixed_product_version",
                           family="2019.4.31", value="2019.4.31.23231")
            report = dict(unity=dict(version_family=version["family"], version_state="version_family_evidence",
                                     version_evidence=[version]),
                          artifacts=[dict(role="il2cpp_metadata_candidate", state="observed",
                                          sha256=hashlib.sha256(raw).hexdigest())],
                          engine_adapter=dict(il2_cpp=dict(metadata_header_version=24)))
            self.assertEqual(audit.declarations(report, exe)["state"], "identity_mismatch")
            with patch.object(audit, "local", side_effect=AssertionError("unexpected metadata access")):
                for value in ("2019.4.31.1", "2019.4.31", None):
                    version["value"] = value
                    self.assertEqual(audit.declarations(report, exe)["state"], "unsupported_layout")
                version["value"] = "2019.4.31.23231"
                report["unity"]["version_evidence"].append(dict(version, value="2019.4.31.2"))
                self.assertEqual(audit.declarations(report, exe)["state"], "unsupported_layout")
                report["unity"]["version_evidence"].pop()
            report["engine_adapter"]["il2_cpp"]["metadata_header_version"] = 27
            self.assertEqual(audit.declarations(report, exe)["state"], "unsupported_layout")
            report["artifacts"] = []
            self.assertEqual(audit.declarations(report, exe)["state"], "metadata_unavailable")


def compile_interop_runtime(root):
    runtime = build_managed(root / "runtime", "Il2CppInterop.Runtime", "1.0.0.0", "1.0", """
namespace Il2CppInterop.Runtime {
    public static class IL2CPP {
        public static void il2cpp_field_static_get_value() {}
        public static void il2cpp_field_static_set_value() {}
        public static void il2cpp_runtime_invoke() {}
    }
}""")
    (root / "Directory.Build.targets").write_text(
        '<Project><ItemGroup><Reference Include="Il2CppInterop.Runtime">'
        f'<HintPath>$(MSBuildThisFileDirectory){runtime.relative_to(root)}</HintPath>'
        '</Reference></ItemGroup></Project>')


def generated_capture(temp):
    """Return a synthetic CoreModule path and an isolated report writer."""
    player = Path(temp) / "Player"
    write(player / "Sample.exe", native())
    write(player / "UnityPlayer.dll", native(exports=["UnityMain"], version=(2019, 4, 31, 23231), dll=True))
    write(player / "GameAssembly.dll", native(exports=["il2cpp_domain_get", "il2cpp_runtime_invoke"], dll=True))
    write(player / "Sample_Data/il2cpp_data/Metadata/global-metadata.dat", metadata_fixture())
    cpp = player / "Sample_BackUpThisFolder_ButDontShipItWithYourGame/il2cppOutput/UnityEngine.CoreModule.cpp"

    def capture(name, code):
        write(cpp, code.encode())
        command = [sys.executable, "-I", "-B", ROOT / "scripts/inspect_il2cpp.py", "--game-exe",
                   player / "Sample.exe", "--player", player, "--capabilities"]
        path = Path(temp) / (name + ".json")
        path.write_bytes(subprocess.run(command, cwd=player, capture_output=True, check=True, timeout=45).stdout)
        return path

    return cpp, capture


def target_definition(signature):
    result, api = signature.split(" ")
    owner, method = api.split("(")[0].split("::")
    symbol = owner.rsplit(".", 1)[-1] + "_" + method.replace(".", "_") + "_mAB"
    body = (f'  _il2cpp_icall_func = ({symbol}_ftn)il2cpp_codegen_resolve_icall ("{api}");\n'
            '  _il2cpp_icall_func();')
    if api == "UnityEngine.Object::Destroy(UnityEngine.Object)" or "::.ctor(" in api:
        body = "  forward();"
    kind = {"System.Void": "void", "System.IntPtr": "intptr_t", "System.Boolean": "bool",
            "System.Int32": "int32_t", "UnityEngine.RenderTextureFormat": "int32_t",
            "UnityEngine.Rendering.TextureDimension": "int32_t", "UnityEngine.RenderTexture": "RenderTexture_t *"}[result]
    return (f"// {signature}\nIL2CPP_EXTERN_C IL2CPP_METHOD_ATTR {kind} {symbol} (void)\n"
            "{\n" + body + "\n}\n")


def resource_source():
    def api(signature):
        return signature.split(" ", 1)[1]

    targets = audit.RESOURCE_TARGETS
    fmt = ("// " + targets["format"] + "\nIL2CPP_EXTERN_C IL2CPP_METHOD_ATTR int32_t "
           "RenderTexture_GetCompatibleFormat_mAC (void)\n{\n  return convert();\n}\n")
    allocate = definition(api(audit.TARGET_SETUP["constructor"]), "RenderTexture__ctor_mAD", """
  int32_t L_0 = ___width0;
  int32_t L_1 = ___height1;
  int32_t L_2 = ___depth2;
  int32_t L_3 = ___format3;
  int32_t L_4 = ___readWrite4;
  int32_t L_5 = RenderTexture_GetCompatibleFormat_mAC(L_3, L_4, /*hidden argument*/NULL);
  RenderTexture__ctor_mAE(__this, L_0, L_1, L_2, L_5, NULL);""")
    forward = definition(api(targets["constructor"]), "RenderTexture__ctor_mAE",
                         "  RenderTexture_Internal_Create_mAB(__this, NULL);")
    destroy = definition(api(audit.EYE_STATE["destroy"]), "Object_Destroy_mAF", """
  V_0 = (0.0f);
  Object_tCA * L_0 = ___obj0;
  float L_1 = V_0;
  IL2CPP_RUNTIME_CLASS_INIT(Object_tCA_il2cpp_TypeInfo_var);
  Object_Destroy_mAB(L_0, L_1, NULL);""")
    return allocate + fmt + forward + target_definition(targets["create"]) + destroy + target_definition(targets["destroy"])


def buffer_source():
    def method(sig, symbol, code):
        return definition(sig.split(" ", 1)[1], "CommandBuffer_" + symbol, code)

    return "".join((
        target_definition(audit.BUFFER_TARGETS[audit.SCHEDULER["create"]]),
        method(audit.SCHEDULER["create"], "_ctor_mAC",
               "  intptr_t L_0 = CommandBuffer_InitBuffer_mAB(/*hidden argument*/NULL);\n"
               "  __this->set_m_Ptr_0((intptr_t)L_0);"),
        method(audit.SCHEDULER["dispose"], "Dispose_mAD",
               "  CommandBuffer_Dispose_mAE(__this, (bool)1, NULL);"),
        method(audit.BUFFER_LIFETIME["finalizer"], "Finalize_mAF",
               "  CommandBuffer_Dispose_mAE(__this, (bool)0, NULL);"),
        method(audit.SCHEDULER["dispose_bool"], "Dispose_mAE",
               "  CommandBuffer_ReleaseBuffer_mAB(__this, NULL);\n"
               "  __this->set_m_Ptr_0((intptr_t)(0));"),
        target_definition(audit.BUFFER_LIFETIME["release"]).replace(
            "_il2cpp_icall_func();", "_il2cpp_icall_func(__this);")))


def event_source():
    validate = target_definition(audit.EVENT_TARGETS["validate"]).replace(
        "_il2cpp_icall_func();", "bool retVal = _il2cpp_icall_func(__this, ___requiredFlags0, ___invalidFlags1);\n"
        "  return retVal;")
    record = definition(ISSUE, "CommandBuffer_IssuePluginEventAndData_mAC", """
  CommandBuffer_ValidateAgainstExecutionFlags_mAB(__this, 0, 2, /*hidden argument*/NULL);
  intptr_t L_4 = ___callback0;
  int32_t L_5 = ___eventID1;
  intptr_t L_6 = ___data2;
  CommandBuffer_IssuePluginEventAndDataInternal_mAB(__this, (intptr_t)L_4, L_5, (intptr_t)L_6, NULL);""")
    internal = target_definition("System.Void " + INTERNAL).replace(
        "_il2cpp_icall_func();", "_il2cpp_icall_func(__this, ___callback0, ___eventID1, ___data2);")
    execute = target_definition(audit.SCHEDULER["execute"]).replace(
        "_il2cpp_icall_func();", "_il2cpp_icall_func(___buffer0);")
    clear = target_definition(audit.EVENT_TARGETS["clear"]).replace(
        "_il2cpp_icall_func();", "_il2cpp_icall_func(__this);")
    return validate + record + internal + execute + clear


def callback_source():
    parts = []
    for api, (event, delegate) in audit.CALLBACKS.items():
        camera = event == "onPreRender"
        owner = "Camera" if camera else "SceneManager"
        typ = owner + "_tB2"
        kind = delegate + "_tA1"
        static = f"(({typ}_StaticFields*)il2cpp_codegen_static_fields_for({typ}_il2cpp_TypeInfo_var))"
        getter = static + "->get_" + event + "_2();"
        invoke = delegate + "_Invoke_mAC"
        hidden = "NULL" if camera else invoke + "_RuntimeMethod_var"
        args = {
            "onPreRender": ["Camera_tB2 * L_3 = ___cam0;"],
            "sceneUnloaded": ["Scene_tF1  L_3 = ___scene0;"],
            "activeSceneChanged": ["Scene_tF1  L_3 = ___previousActiveScene0;", "Scene_tF1  L_4 = ___newActiveScene1;"],
        }[event]
        extra = ", L_4" if len(args) == 2 else ""
        body = [f"{kind} * L_0 = {getter}", f"{kind} * L_2 = {getter}", *args, "NullCheck(L_2);",
                f"{invoke}(L_2, L_3{extra}, /*hidden argument*/{hidden});"]
        parts.append(definition(api, owner + "_" + api.split("::")[1].split("(")[0] + "_mAB",
                                "  " + "\n  ".join(body)))
        if camera:
            continue
        for op, method in (("add", "Combine"), ("remove", "Remove")):
            signature = audit.SCENE_ACCESSORS[event][op]
            parts.append(definition(signature.split(" ", 1)[1], f"SceneManager_{op}_{event}_mAF", f"""
  {kind} * L_0 = {getter}
  V_0 = L_0;
  {kind} * L_1 = V_0;
  V_1 = L_1;
  {kind} * L_2 = V_1;
  {kind} * L_3 = ___value0;
  Delegate_t * L_4 = Delegate_{method}_mA1(L_2, L_3, NULL);
  V_2 = (({kind} *)CastclassSealed((RuntimeObject*)L_4, {kind}_il2cpp_TypeInfo_var));
  IL2CPP_RUNTIME_CLASS_INIT({typ}_il2cpp_TypeInfo_var);
  {kind} * L_5 = V_2;
  {kind} * L_6 = V_1;
  {kind} * L_7 = InterlockedCompareExchangeImpl<{kind} *>(({kind} **)({static}->get_address_of_{event}_2()), L_5, L_6);"""))
    return "".join(parts)


def binding_source():
    parts = {}
    for key, symbol, result, parameters, call in (
            ("get", "RenderTexture_GetActive_mAA", "RenderTexture_tAB *", "", ""),
            ("set", "RenderTexture_SetActive_mBB", "void", "RenderTexture_tAB *", "___rt0"),
            ("read_target", "Camera_get_targetTexture_mCC", "RenderTexture_tAB *", "Camera_tCD *", "__this"),
            ("bind_target", "Camera_set_targetTexture_mDD", "void", "Camera_tCD *, RenderTexture_tAB *",
             "__this, ___value0")):
        signature = {**audit.ACTIVE_TARGETS, **audit.EYE_STATE}[key]
        api = signature.split(" ", 1)[1]
        invoke = f"_il2cpp_icall_func({call});"
        if result != "void":
            invoke = f"RenderTexture_tAB * retVal = {invoke}\n  return retVal;"
        parts[key] = f"""// {signature}
IL2CPP_EXTERN_C IL2CPP_METHOD_ATTR {result} {symbol} (void)
{{
  typedef {result} (*{symbol}_ftn) ({parameters});
  static {symbol}_ftn _il2cpp_icall_func;
  if (!_il2cpp_icall_func)
  _il2cpp_icall_func = ({symbol}_ftn)il2cpp_codegen_resolve_icall ("{api}");
  {invoke}
}}
"""
    parts["save_active"] = """// UnityEngine.RenderTexture UnityEngine.RenderTexture::get_active()
IL2CPP_EXTERN_C IL2CPP_METHOD_ATTR RenderTexture_tAB * RenderTexture_get_active_mEE (void)
{
  RenderTexture_tAB * V_0 = NULL;
  { RenderTexture_tAB * L_0 = RenderTexture_GetActive_mAA(NULL);
    V_0 = L_0; goto IL_0009; }
IL_0009:
  { RenderTexture_tAB * L_1 = V_0; return L_1; }
}
"""
    parts["restore_active"] = definition("UnityEngine.RenderTexture::set_active(UnityEngine.RenderTexture)",
                                         "RenderTexture_set_active_mFF", """
  { RenderTexture_tAB * L_0 = ___value0;
    RenderTexture_SetActive_mBB(L_0, NULL);
    return; }""")
    return parts


def object_source():
    def method(name, code, body):
        signature = audit.CAMERA_READ["equality"] if name == "equality" else audit.OBJECT_TARGETS[name]
        symbol = "Object_" + signature.split("::")[1].split("(")[0] + "_m" + code
        result = "intptr_t" if name == "pointer" else "bool"
        return f"// {signature}\nIL2CPP_EXTERN_C IL2CPP_METHOD_ATTR {result} {symbol} (void)\n{{\n{body}\n}}\n"

    return (method("equality", "A1", """
  { Object_tAC * L_0 = ___x0; Object_tAC * L_1 = ___y1;
    IL2CPP_RUNTIME_CLASS_INIT(Object_tAC_il2cpp_TypeInfo_var);
    bool L_2 = Object_CompareBaseObjects_mA2(L_0, L_1, NULL);
    V_0 = L_2; goto IL_000b; }
IL_000b: { bool L_3 = V_0; return L_3; }""") +
            method("compare", "A2", """
  { Object_tAC * L_0 = ___lhs0;
    V_0 = (bool)((((RuntimeObject*)(Object_tAC *)L_0) == ((RuntimeObject*)(RuntimeObject *)NULL))? 1 : 0);
    Object_tAC * L_1 = ___rhs1;
    V_1 = (bool)((((RuntimeObject*)(Object_tAC *)L_1) == ((RuntimeObject*)(RuntimeObject *)NULL))? 1 : 0);
    bool L_2 = V_1; bool L_3 = V_0; V_2 = (bool)((int32_t)((int32_t)L_2&(int32_t)L_3));
    bool L_4 = V_2; if (!L_4) { goto IL_0016; } }
  { V_3 = (bool)1; goto IL_0043; }
IL_0016:
  { bool L_5 = V_1; V_4 = L_5; bool L_6 = V_4; if (!L_6) { goto IL_0029; } }
  { Object_tAC * L_7 = ___lhs0;
    IL2CPP_RUNTIME_CLASS_INIT(Object_tAC_il2cpp_TypeInfo_var);
    bool L_8 = Object_IsNativeObjectAlive_mA3(L_7, NULL);
    V_3 = (bool)((((int32_t)L_8) == ((int32_t)0))? 1 : 0); goto IL_0043; }
IL_0029:
  { bool L_9 = V_0; V_5 = L_9; bool L_10 = V_5; if (!L_10) { goto IL_003c; } }
  { Object_tAC * L_11 = ___rhs1;
    IL2CPP_RUNTIME_CLASS_INIT(Object_tAC_il2cpp_TypeInfo_var);
    bool L_12 = Object_IsNativeObjectAlive_mA3(L_11, NULL);
    V_3 = (bool)((((int32_t)L_12) == ((int32_t)0))? 1 : 0); goto IL_0043; }
IL_003c:
  { Object_tAC * L_13 = ___lhs0; Object_tAC * L_14 = ___rhs1;
    V_3 = (bool)((((RuntimeObject*)(Object_tAC *)L_13) == ((RuntimeObject*)(Object_tAC *)L_14))? 1 : 0);
    goto IL_0043; }
IL_0043: { bool L_15 = V_3; return L_15; }""") +
            method("alive", "A3", """
  { Object_tAC * L_0 = ___o0; NullCheck(L_0);
    intptr_t L_1 = Object_GetCachedPtr_mA4(L_0, NULL);
    bool L_2 = IntPtr_op_Inequality_mBB((intptr_t)L_1, (intptr_t)(0), NULL);
    V_0 = L_2; goto IL_0014; }
IL_0014: { bool L_3 = V_0; return L_3; }""") +
            method("pointer", "A4", """
  intptr_t V_0; memset((&V_0), 0, sizeof(V_0));
  { intptr_t L_0 = __this->get_m_CachedPtr_0(); V_0 = (intptr_t)L_0; goto IL_000a; }
IL_000a: { intptr_t L_1 = V_0; return (intptr_t)L_1; }"""))


def camera_source():
    main = """// UnityEngine.Camera UnityEngine.Camera::get_main()
IL2CPP_EXTERN_C IL2CPP_METHOD_ATTR Camera_tAB * Camera_get_main_mAD (void)
{
  typedef Camera_tAB * (*Camera_get_main_mAD_ftn) ();
  static Camera_get_main_mAD_ftn _il2cpp_icall_func;
  if (!_il2cpp_icall_func)
  _il2cpp_icall_func = (Camera_get_main_mAD_ftn)il2cpp_codegen_resolve_icall ("UnityEngine.Camera::get_main()");
  Camera_tAB * retVal = _il2cpp_icall_func();
  return retVal;
}
"""
    for name, kind in (("position", "Vector3"), ("rotation", "Quaternion")):
        symbol = f"Transform_get_{name}_Injected_mCD"
        target = f"UnityEngine.Transform::get_{name}_Injected(UnityEngine.{kind}&)"
        main += f"""// UnityEngine.{kind} UnityEngine.Transform::get_{name}()
IL2CPP_EXTERN_C IL2CPP_METHOD_ATTR {kind}_tAC Transform_get_{name}_mEF (void)
{{
  {kind}_tAC  V_0;
  memset((&V_0), 0, sizeof(V_0));
  {{
    {symbol}(__this, ({kind}_tAC *)(&V_0), NULL);
    {kind}_tAC  L_0 = V_0;
    return L_0;
  }}
}}
"""
        main += definition(target, symbol, f"""
  typedef void (*{symbol}_ftn) (Transform_tAB *, {kind}_tAC *);
  static {symbol}_ftn _il2cpp_icall_func;
  if (!_il2cpp_icall_func)
  _il2cpp_icall_func = ({symbol}_ftn)il2cpp_codegen_resolve_icall ("{target}");
  _il2cpp_icall_func(__this, ___ret0);""")
    return main


class Admission(unittest.TestCase):
    def test_texture_binding_calls(self):
        parts = binding_source()
        source = "".join(parts.values())

        def read(text):
            keys = {*audit.EYE_STATE.values(), *audit.ACTIVE_TARGETS.values()}
            return audit.binding_observations(audit.definitions([text], keys))

        expected = dict.fromkeys(audit.BINDING_STEPS, "call_marker")
        expected.update(camera="same_type", texture="same_type")
        self.assertEqual(read(source)["calls"], expected)
        self.assertEqual(read(source.replace("_tAB", "_tFE").replace("_tCD", "_tDA"))["calls"], expected)
        for step, old, new in (
                ("read_target", "return retVal", "return NULL"),
                ("bind_target", "__this, ___value0", "___value0, __this"),
                ("get", "retVal = _il2cpp_icall_func()", "retVal = _il2cpp_icall_func(other)"),
                ("get", "RenderTexture_tAB * retVal", "RenderTexture_tDA * retVal"),
                ("get", "RenderTexture_tAB * retVal", "RT * retVal"),
                ("set", "(___rt0);", "(NULL);"),
                ("set", "(___rt0);", "(___rt0); _il2cpp_icall_func(other);"),
                ("save_active", "mAA(NULL)", "mAF(NULL)"),
                ("save_active", "return L_1", "return NULL"),
                ("restore_active", "L_0 = ___value0", "L_0 = NULL"),
                ("restore_active", "mBB(L_0, NULL)", "mBB(NULL, NULL)")):
            with self.subTest(step=step, change=new):
                changed = parts[step].replace(old, new)
                want = dict(expected, texture="unresolved")
                if step in ("bind_target", "read_target"):
                    want["camera"] = "unresolved"
                want[step] = "not_observed"
                self.assertEqual(read(source.replace(parts[step], changed))["calls"], want)
        for target, caller in (("get", "save_active"), ("set", "restore_active")):
            for replacement, state in (("", "not_observed"), (parts[target] * 2, "ambiguous")):
                view = read(source.replace(parts[target], replacement))
                self.assertEqual(view["bodies"][target], state)
                self.assertEqual(view["calls"], dict(expected, texture="unresolved",
                                                      **{target: "unresolved", caller: "unresolved"}))

    def test_texture_binding_reports(self):
        parts = binding_source()
        with tempfile.TemporaryDirectory() as temp:
            cpp, capture = generated_capture(temp)
            good = capture("good", "".join(parts.values()))
            parts["set"] = parts["set"].replace("_tAB", "_tAC")
            parts["bind_target"] = parts["bind_target"].replace("_tCD", "_tCE")
            other = capture("other", "".join(parts.values()))
            cpp.unlink()
            result = audit.compare_reports(good, other)
            self.assertEqual(result["method_changes"]["generated"]["changes"], [])
            self.assertEqual(result["binding_comparison"]["bodies"]["changes"], [])
            self.assertEqual(result["binding_comparison"]["calls"]["changes"], [
                dict(check=k, before="same_type", after="different_type") for k in ("camera", "texture")])
            self.assertEqual(result["before"]["texture_bindings"]["restored"], "unknown")
            self.assertFalse(result["launch_supported"])
            for fault in ("legacy", "incomplete", "absent", "unpaired", "conflict"):
                report = json.loads(good.read_bytes())
                facts = report["engine_adapter"]["il2_cpp"]
                group = facts["generated_bindings"]
                if fault == "legacy":
                    del facts["generated_bindings"]
                elif fault == "incomplete":
                    del group["calls"]["get"]
                elif fault == "absent":
                    group["bodies"]["set"] = "ambiguous"
                elif fault == "unpaired":
                    group["calls"]["save_active"] = "not_observed"
                else:
                    group["calls"]["camera"] = "different_type"
                other.write_text(json.dumps(report))
                if fault == "legacy":
                    row = audit.compare_reports(good, other)
                    self.assertEqual(row["after"]["texture_bindings"]["state"], "not_recorded")
                    self.assertEqual(row["binding_comparison"]["calls"]["compared"], 0)
                elif fault == "conflict":
                    with self.assertRaisesRegex(ValueError, "Conflicting texture bindings"):
                        audit.compare_reports(good, other)
                else:
                    with self.assertRaises(ValueError):
                        audit.compare_reports(other, other)

    def test_object_checks_operands(self):
        def read(text):
            keys = {audit.CAMERA_READ["equality"], *audit.OBJECT_TARGETS.values()}
            return audit.object_observations(audit.definitions([text], keys))

        source = object_source()
        expected = dict.fromkeys(audit.OBJECT_STEPS, "call_marker")
        self.assertEqual(read(source)["calls"], expected)
        self.assertEqual(read(source.replace("_tAC", "_tBD").replace("_mA3", "_mFF"))["calls"], expected)
        for step, old, new in (
                ("equality", "L_1 = ___y1", "L_1 = ___x0"),
                ("equality", "mA2(L_0, L_1", "mAF(L_0, L_1"),
                ("null_tests", "L_2&(int32_t)", "L_2|(int32_t)"),
                ("null_tests", "V_3 = (bool)1", "V_3 = (bool)0"),
                ("surviving_operand", "L_7 = ___lhs0", "L_7 = ___rhs1"),
                ("surviving_operand", "L_11 = ___rhs1", "L_11 = ___lhs0"),
                ("surviving_operand", "L_9 = V_0", "L_9 = V_1"),
                ("surviving_operand", "L_12) ==", "L_12) !="),
                ("surviving_operand", "mA3(L_7", "mAF(L_7"),
                ("reference_pair", "L_14 = ___rhs1", "L_14 = ___lhs0"),
                ("reference_pair", "return L_15", "return false"),
                ("nonzero_pointer", "IntPtr_op_Inequality", "IntPtr_op_Equality"),
                ("nonzero_pointer", "mA4(L_0", "mA4(other"),
                ("cached_field", "__this->", "other->"),
                ("cached_field", "return (intptr_t)L_1", "return 0")):
            with self.subTest(old=old):
                view = read(source.replace(old, new, 1))
                self.assertEqual(view["bodies"], dict.fromkeys(audit.OBJECT_TARGETS, "body_only"))
                self.assertEqual(view["calls"], dict(expected, **{step: "not_observed"}))
        self.assertEqual(set(read(source + source)["calls"].values()), {"unresolved"})
        missing = read(source.replace("::IsNativeObjectAlive(", "::other("))
        self.assertEqual(missing["calls"], dict(expected, surviving_operand="unresolved", nonzero_pointer="unresolved"))

    def test_object_checks_retained(self):
        source = object_source()
        with tempfile.TemporaryDirectory() as temp:
            cpp, capture = generated_capture(temp)
            good = capture("good", source)
            changed = capture("changed", source.replace("L_11 = ___rhs1", "L_11 = ___lhs0"))
            cpp.unlink()
            row = audit.compare_reports(good, changed)
            self.assertEqual(row["method_changes"]["generated"]["changes"], [])
            self.assertEqual(row["object_comparison"]["bodies"]["changes"], [])
            self.assertEqual(row["object_comparison"]["calls"]["changes"], [
                dict(check="surviving_operand", before="call_marker", after="not_observed")])
            self.assertEqual(row["before"]["object_checks"]["object_alive"], "unknown")
            self.assertFalse(row["launch_supported"])
            for fault in ("legacy", "missing", "empty", "invented", "conflict"):
                report = json.loads(good.read_bytes())
                facts = report["engine_adapter"]["il2_cpp"]
                raw = facts["generated_object_checks"]
                if fault == "legacy":
                    del facts["generated_object_checks"]
                elif fault == "missing":
                    del raw["calls"]["reference_pair"]
                elif fault == "empty":
                    raw["bodies"]["alive"] = "empty_body"
                elif fault == "invented":
                    raw["calls"]["cached_field"] = "alive"
                else:
                    raw["calls"]["cached_field"] = "not_observed"
                changed.write_text(json.dumps(report))
                if fault == "legacy":
                    summary = audit.compare_reports(good, changed)
                    self.assertEqual(summary["after"]["object_checks"]["state"], "not_recorded")
                    self.assertEqual(summary["object_comparison"]["calls"]["compared"], 0)
                elif fault == "conflict":
                    with self.assertRaisesRegex(ValueError, "Conflicting object checks"):
                        audit.compare_reports(good, changed)
                else:
                    with self.assertRaises(ValueError):
                        audit.compare_reports(changed, changed)

    def test_camera_paths_operands(self):
        def read(source):
            return audit.camera_paths(audit.definitions([source], set(audit.CAMERA_READ.values())))

        source = camera_source()
        expected = {k: "same_type" if k.endswith(".pair") else "call_marker" for k in audit.POSE_CHECKS}
        self.assertEqual(read(source), expected)
        self.assertEqual(read(source.replace("_tAC", "_tFA")), expected)
        for key, old, new in (
                ("main.return", "return retVal;", "return NULL;"),
                ("main.return", "retVal = _il2cpp_icall_func();", "retVal = _il2cpp_icall_func(other);"),
                ("position.return", "_mCD(__this,", "_mCD(other,"),
                ("position.return", "(&V_0), NULL", "(&V_1), NULL"),
                ("position.return", "L_0 = V_0;", "L_0 = V_1;"),
                ("position.return", "return L_0;", "return other;"),
                ("position.output", "(__this, ___ret0);", "(__this, other);"),
                ("position.output", "(__this, ___ret0);", "(other, ___ret0);"),
                ("rotation.output", "Transform_tAB *, Quaternion_tAC", "Transform_tAB *, Vector3_tAC"),
                ("rotation.output", "Quaternion_tAC *);", "Quaternion_tAC);"),
                ("position.output", "(__this, ___ret0);", "(__this, ___ret0); _il2cpp_icall_func(other);")):
            with self.subTest(change=new):
                want = dict(expected, **{key: "not_observed"})
                if key != "main.return":
                    want[key.split(".")[0] + ".pair"] = "unresolved"
                self.assertEqual(read(source.replace(old, new, 1)), want)
        self.assertEqual(set(read(source + source).values()), {"unresolved"})
        missing = read(source.replace("::get_rotation_Injected(", "::other("))
        self.assertEqual({v for k, v in missing.items() if k.startswith("rotation.")}, {"unresolved"})

    def test_camera_paths_retained(self):
        source = camera_source()
        with tempfile.TemporaryDirectory() as temp:
            cpp, capture = generated_capture(temp)
            good = capture("good", source)
            bad = capture("bad", source.replace("Quaternion_tAC *);", "Quaternion_tDD *);")
                          .replace("return retVal;", "return NULL;").replace("L_0 = V_0;", "L_0 = other;", 1))
            cpp.unlink()
            result = audit.compare_reports(good, bad)
            self.assertEqual(result["method_changes"]["generated"]["changes"], [])
            self.assertEqual(result["method_changes"]["targets"]["changes"], [])
            self.assertEqual(result["camera_path_comparison"]["compared"], 7)
            self.assertEqual(result["camera_path_comparison"]["changes"], [
                dict(check="main.return", before="call_marker", after="not_observed"),
                dict(check="position.pair", before="same_type", after="unresolved"),
                dict(check="position.return", before="call_marker", after="not_observed"),
                dict(check="rotation.pair", before="same_type", after="different_type")])
            self.assertEqual(result["before"]["camera_read"]["same_frame_pose"], "unknown")
            self.assertFalse(result["launch_supported"])
            for fault in ("missing", "mixed", "invented", "conflict", "legacy"):
                report = json.loads(good.read_bytes())
                facts = report["engine_adapter"]["il2_cpp"]
                paths = facts["generated_camera_paths"]
                if fault == "legacy":
                    del facts["generated_camera_paths"]
                elif fault == "missing":
                    del paths["rotation.return"]
                elif fault == "mixed":
                    paths["rotation.output"] = "not_observed"
                elif fault == "invented":
                    paths["rotation.pair"] = "executed"
                else:
                    paths["rotation.pair"] = "different_type"
                bad.write_text(json.dumps(report))
                if fault == "legacy":
                    row = audit.compare_reports(good, bad)
                    self.assertEqual(row["after"]["camera_paths"]["state"], "not_recorded")
                    self.assertEqual(row["camera_path_comparison"]["compared"], 0)
                elif fault == "conflict":
                    with self.assertRaisesRegex(ValueError, "Conflicting camera paths"):
                        audit.compare_reports(good, bad)
                else:
                    with self.assertRaises(ValueError):
                        audit.compare_reports(bad, bad)

    def test_callback_path_operands(self):
        source = callback_source()
        def paths(code):
            return audit.callback_paths(audit.definitions([code], set().union(*audit.CALLBACK_CHECKS.values())))

        for key, old, new in (
                ("onPreRender.invoke", "___cam0", "other"),
                ("onPreRender.invoke", "CameraCallback_Invoke_mAC(L_2", "CameraCallback_Invoke_mAC(L_0"),
                ("sceneUnloaded.invoke", "___scene0", "other"),
                ("activeSceneChanged.invoke", "___newActiveScene1", "___previousActiveScene0"),
                ("activeSceneChanged.invoke", "UnityAction_2_Invoke_mAC_Runtime", "UnityAction_1_Invoke_mAC_Runtime"),
                ("sceneUnloaded.add", "V_1 = L_1;", "V_1 = other;"),
                ("sceneUnloaded.add", "___value0", "other"),
                ("sceneUnloaded.remove", "Delegate_Remove", "Delegate_Combine"),
                ("activeSceneChanged.add", "get_address_of_activeSceneChanged_2", "get_address_of_sceneUnloaded_2")):
            with self.subTest(change=old):
                self.assertEqual(paths(source.replace(old, new, 1))[key], "not_observed")
        self.assertEqual(set(paths(source + source).values()), {"unresolved"})
        split = paths(source.replace("get_sceneUnloaded_2", "get_sceneUnloaded_3", 1))
        self.assertEqual(split["sceneUnloaded.invoke"], "not_observed")
        self.assertEqual(split["sceneUnloaded.add"], "unresolved")

    def test_callback_path_retained(self):
        source = callback_source()
        with tempfile.TemporaryDirectory() as temp:
            cpp, capture = generated_capture(temp)
            good = capture("good", source)
            changed = capture("changed", source.replace("L_3, L_4,", "L_4, L_3,").replace(
                "get_address_of_sceneUnloaded_2", "get_address_of_sceneUnloaded_9", 1))
            cpp.unlink()
            result = audit.compare_reports(good, changed)
            view = result["before"]["callback_paths"]
            self.assertEqual(sorted(view["checks"].values()), ["call_marker"] * 3 + ["field_marker"] * 4)
            self.assertEqual((view["delivery"], view["removal"]), ("unknown", "unknown"))
            self.assertEqual(result["dispatch_comparison"]["changes"], {})
            self.assertEqual(result["method_changes"]["generated"]["changes"], [])
            self.assertEqual(result["callback_path_comparison"]["changes"], [
                dict(check="activeSceneChanged.invoke", before="call_marker", after="not_observed"),
                dict(check="sceneUnloaded.add", before="field_marker", after="not_observed")])
            self.assertFalse(result["launch_supported"])
            for fault in ("missing", "unknown", "unresolved", "conflict", "legacy"):
                report = json.loads(good.read_bytes())
                facts = report["engine_adapter"]["il2_cpp"]
                checks = facts["generated_callback_paths"]
                if fault == "legacy":
                    del facts["generated_callback_paths"]
                elif fault == "missing":
                    del checks["sceneUnloaded.add"]
                elif fault == "unresolved":
                    checks["sceneUnloaded.add"] = "unresolved"
                else:
                    checks["sceneUnloaded.add"] = "call_marker" if fault == "unknown" else "not_observed"
                changed.write_text(json.dumps(report))
                if fault == "legacy":
                    row = audit.compare_reports(good, changed)
                    self.assertEqual(row["after"]["callback_paths"]["state"], "not_recorded")
                    self.assertEqual(row["callback_path_comparison"]["compared"], 0)
                elif fault == "unresolved":
                    with self.assertRaises(ValueError):
                        audit.compare_reports(changed, changed)
                else:
                    with self.assertRaises(ValueError):
                        audit.compare_reports(good, changed)

    def test_event_argument_changes_with_unchanged_dispatch_markers(self):
        source = event_source()
        clear = "_il2cpp_icall_func(__this);"
        with tempfile.TemporaryDirectory() as temp:
            cpp, capture = generated_capture(temp)
            good = capture("good", source)
            for step, old, new in (
                    ("record_arguments", "(intptr_t)L_4, L_5, (intptr_t)L_6", "(intptr_t)L_6, L_5, (intptr_t)L_4"),
                    ("record_arguments", "L_5 = ___eventID1", "L_5 = 0"),
                    ("record_arguments", "__this, 0, 2", "__this, 2, 0"),
                    ("validate_flags", "___requiredFlags0, ___invalidFlags1", "___invalidFlags1, ___requiredFlags0"),
                    ("validate_flags", "return retVal;", "return true;"),
                    ("issue_arguments", "___callback0, ___eventID1, ___data2", "___data2, ___eventID1, ___callback0"),
                    ("execute_buffer", "(___buffer0);", "(other);"),
                    ("clear_receiver", clear, "_il2cpp_icall_func(other);"),
                    ("clear_receiver", clear, clear + "\n  _il2cpp_icall_func (other);")):
                with self.subTest(step=step, change=new):
                    other = capture("other", source.replace(old, new))
                    cpp.unlink()
                    result = audit.compare_reports(good, other)
                    view = result["before"]["render_events"]
                    self.assertEqual(view["calls"], dict.fromkeys(audit.EVENT_STEPS, "call_marker"))
                    self.assertEqual(view["bodies"], dict.fromkeys(audit.EVENT_TARGETS, "engine_dispatch_marker"))
                    self.assertEqual(result["method_changes"]["generated"]["changes"], [])
                    self.assertEqual(result["method_changes"]["targets"]["changes"], [])
                    self.assertEqual(result["event_comparison"]["bodies"]["changes"], [])
                    self.assertEqual(result["event_comparison"]["calls"]["changes"],
                                     [dict(check=step, before="call_marker", after="not_observed")])
                    self.assertEqual((view["delivered"], view["cleared"]), ("unknown", "unknown"))
                    self.assertFalse(result["launch_supported"])

    def test_event_dependencies_and_retained_reader(self):
        source = event_source()
        with tempfile.TemporaryDirectory() as temp:
            _, capture = generated_capture(temp)
            good = capture("good", source)
            duplicate = capture("duplicate", source + target_definition(audit.EVENT_TARGETS["validate"]))
            missing = capture("missing", source.replace("CommandBuffer::Clear()", "CommandBuffer::Clear(int)"))
            view = audit.compare_reports(good, duplicate)["after"]["render_events"]
            self.assertEqual(view["bodies"]["validate"], "ambiguous")
            self.assertEqual(view["calls"]["validate_flags"], "unresolved")
            self.assertEqual(view["calls"]["record_arguments"], "unresolved")
            self.assertEqual(view["calls"]["issue_arguments"], "call_marker")
            view = audit.compare_reports(good, missing)["after"]["render_events"]
            self.assertEqual(view["bodies"]["clear"], "not_observed")
            self.assertEqual(view["calls"]["clear_receiver"], "unresolved")
            other = Path(temp) / "changed.json"
            for fault in ("incomplete", "unknown", "inconsistent", "missing", "conflict"):
                report = json.loads(good.read_bytes())
                facts = report["engine_adapter"]["il2_cpp"]
                raw = facts["generated_render_events"]
                if fault == "incomplete":
                    del raw["calls"]["execute_buffer"]
                elif fault == "unknown":
                    raw["calls"]["issue_arguments"] = "invoked"
                elif fault == "inconsistent":
                    raw["bodies"]["validate"] = "body_only"
                elif fault == "missing":
                    raw["bodies"]["clear"] = "not_observed"
                else:
                    raw["calls"]["execute_buffer"] = "not_observed"
                other.write_text(json.dumps(report))
                with self.subTest(fault=fault), self.assertRaises(ValueError):
                    audit.compare_reports(good, other)
            del facts["generated_render_events"]
            other.write_text(json.dumps(report))
            legacy = audit.compare_reports(good, other)
            self.assertEqual(legacy["after"]["render_events"]["state"], "not_recorded")
            self.assertEqual(legacy["event_comparison"]["calls"]["compared"], 0)

    def test_buffer_lifetime_changes_with_stable_method_markers(self):
        source = buffer_source()
        release = "  CommandBuffer_ReleaseBuffer_mAB(__this, NULL);"
        clear = "  __this->set_m_Ptr_0((intptr_t)(0));"
        with tempfile.TemporaryDirectory() as temp:
            cpp, capture = generated_capture(temp)
            good = capture("good", source)
            for step, old, new in (
                    ("store_pointer", "(intptr_t)L_0", "(intptr_t)L_1"),
                    ("store_pointer", "__this->set_m_Ptr_0((intptr_t)L_0)", "other->set_m_Ptr_0((intptr_t)L_0)"),
                    ("finalize_false", "(bool)0", "(bool)1"),
                    ("release_and_clear", release, release.replace("__this", "other")),
                    ("release_and_clear", release, release + "\n" + release.replace("mAB(", "mAB (")),
                    ("release_and_clear", release + "\n" + clear, clear + "\n" + release),
                    ("release_and_clear", clear, "  // " + clear),
                    ("release_receiver", "_il2cpp_icall_func(__this);", "_il2cpp_icall_func(other);")):
                with self.subTest(step=step, change=new):
                    other = capture("other", source.replace(old, new))
                    cpp.unlink()
                    result = audit.compare_reports(good, other)
                    view = result["before"]["buffer_lifetime"]
                    self.assertEqual(view["calls"], dict.fromkeys(audit.BUFFER_STEPS, "call_marker"))
                    self.assertEqual(view["bodies"], dict(release="engine_dispatch_marker", finalizer="body_only"))
                    self.assertEqual((view["pointer_cleared"], view["native_release"]), ("unknown", "unknown"))
                    self.assertEqual(result["method_changes"]["generated"]["changes"], [])
                    self.assertEqual(result["buffer_comparison"]["bodies"]["changes"], [])
                    self.assertEqual(result["buffer_comparison"]["calls"]["changes"],
                                     [dict(check=step, before="call_marker", after="not_observed")])
                    self.assertEqual(result["after"]["command_buffer"]["dispose_call"], "direct_true_marker")
                    self.assertFalse(result["launch_supported"])

    def test_buffer_release_retention_and_legacy_reports(self):
        source = buffer_source()
        with tempfile.TemporaryDirectory() as temp:
            _, capture = generated_capture(temp)
            good = capture("good", source)
            for code, expected in ((source + target_definition(audit.BUFFER_LIFETIME["release"]), "ambiguous"),
                                   (source.replace("::ReleaseBuffer()", "::Clear()"), "not_observed")):
                other = capture("other", code)
                result = audit.compare_reports(good, other)
                view = result["after"]["buffer_lifetime"]
                self.assertEqual(view["bodies"]["release"], expected)
                self.assertEqual(view["calls"]["release_and_clear"], "unresolved")
                self.assertEqual(view["calls"]["release_receiver"], "unresolved")
            for fault in ("conflict", "partial", "invalid", "no_dispatch", "missing", "empty"):
                report = json.loads(good.read_bytes())
                facts = report["engine_adapter"]["il2_cpp"]
                raw = facts["generated_buffer_lifetime"]
                if fault == "partial":
                    del raw["calls"]["store_pointer"]
                elif fault == "invalid":
                    raw["calls"]["release_receiver"] = "released"
                elif fault == "no_dispatch":
                    raw["bodies"]["release"] = "body_only"
                elif fault == "missing":
                    raw["bodies"]["release"] = "not_observed"
                elif fault == "empty":
                    raw["bodies"]["finalizer"] = "empty_body"
                else:
                    raw["calls"]["finalize_false"] = "not_observed"
                other.write_text(json.dumps(report))
                with self.subTest(fault=fault), self.assertRaises(ValueError):
                    audit.compare_reports(good, other)
            del facts["generated_buffer_lifetime"]
            other.write_text(json.dumps(report))
            legacy = audit.compare_reports(good, other)
            self.assertEqual(legacy["after"]["buffer_lifetime"]["state"], "not_recorded")
            self.assertEqual(legacy["buffer_comparison"]["calls"]["compared"], 0)

    def test_resource_argument_and_receiver_changes(self):
        source = resource_source()
        with tempfile.TemporaryDirectory() as temp:
            cpp, capture = generated_capture(temp)
            good = capture("valid", source)
            for edge, old, new in (
                    ("convert_and_construct", "L_3, L_4", "L_4, L_3"),
                    ("convert_and_construct", "L_2, L_5", "L_2, L_3"),
                    ("convert_and_construct", "_mAE(__this", "_mAD(__this"),
                    ("create_this", "_mAB(__this", "_mAB(other"),
                    ("create_this", "  RenderTexture_Internal_Create_mAB(", "  // RenderTexture_Internal_Create_mAB("),
                    ("destroy_zero", "0.0f", "1.0f"),
                    ("destroy_zero", "___obj0", "___other0"),
                    ("destroy_zero", "L_0, L_1, NULL", "L_0, V_0, NULL")):
                with self.subTest(edge=edge, new=new):
                    changed = capture("changed", source.replace(old, new))
                    cpp.unlink()
                    result = audit.compare_reports(good, changed)
                    before = result["before"]["resource_lifecycle"]
                    self.assertEqual(before["calls"], dict.fromkeys(audit.RESOURCE_EDGES, "call_marker"))
                    self.assertEqual(before["bodies"], dict(format="body_only", constructor="body_only",
                                                           create="engine_dispatch_marker", destroy="engine_dispatch_marker"))
                    self.assertEqual(result["method_changes"]["generated"]["changes"], [])
                    self.assertEqual(result["resource_comparison"]["calls"]["changes"],
                                     [dict(check=edge, before="call_marker", after="not_observed")])
                    self.assertEqual((before["allocated"], before["destroyed"]), ("unknown", "unknown"))
                    self.assertFalse(result["launch_supported"])

    def test_resource_target_ambiguity_and_replay(self):
        with tempfile.TemporaryDirectory() as temp:
            _, capture = generated_capture(temp)
            full = resource_source()
            good = capture("good", full)
            target = target_definition(audit.RESOURCE_TARGETS["destroy"])
            for code, body in ((full + target, "ambiguous"), (full.replace(target, ""), "not_observed")):
                changed = capture("changed", code)
                result = audit.compare_reports(good, changed)
                view = result["after"]["resource_lifecycle"]
                self.assertEqual(view["calls"]["destroy_zero"], "unresolved")
                self.assertEqual(view["bodies"]["destroy"], body)
                self.assertEqual(result["resource_comparison"]["bodies"]["changes"],
                                 [dict(check="destroy", before="engine_dispatch_marker", after=body)])
            for fault in ("incomplete", "invented", "missing", "conflict", "empty"):
                report = json.loads(good.read_bytes())
                facts = report["engine_adapter"]["il2_cpp"]
                evidence = facts["generated_resources"]
                if fault == "incomplete":
                    del evidence["calls"]["create_this"]
                elif fault == "invented":
                    evidence["calls"]["destroy_zero"] = "executed"
                elif fault == "missing":
                    evidence["bodies"]["format"] = "not_observed"
                elif fault == "empty":
                    evidence["bodies"]["constructor"] = "empty_body"
                else:
                    evidence["calls"]["create_this"] = "not_observed"
                changed.write_text(json.dumps(report))
                with self.subTest(fault=fault), self.assertRaises(ValueError):
                    audit.compare_reports(good, changed)
            del facts["generated_resources"]
            changed.write_text(json.dumps(report))
            legacy = audit.compare_reports(good, changed)
            self.assertEqual(legacy["after"]["resource_lifecycle"]["state"], "not_recorded")
            self.assertEqual(legacy["resource_comparison"]["calls"]["compared"], 0)

    def test_target_allocation_setup_and_readback(self):
        source = """
using static Il2CppInterop.Runtime.IL2CPP;
namespace UnityEngine.Rendering { public enum TextureDimension { Tex2D } }
namespace UnityEngine {
    public enum RenderTextureFormat { ARGB32 }
    public enum RenderTextureReadWrite { Linear }
    public enum HideFlags { HideAndDontSave }
    public static class SystemInfo {
        public static int maxTextureSize { get { il2cpp_runtime_invoke(); return 1; } }
    }
    public class Object {
        public HideFlags hideFlags { set { il2cpp_runtime_invoke(); } }
    }
    public class Texture : Object {
        public System.IntPtr GetNativeTexturePtr() { il2cpp_runtime_invoke(); return default; }
    }
    public class RenderTexture : Texture {
        public RenderTexture(int w, int h, int d, RenderTextureFormat format, RenderTextureReadWrite rw) {
            il2cpp_runtime_invoke();
        }
        public bool Create() { il2cpp_runtime_invoke(); return true; }
        public bool IsCreated() { il2cpp_runtime_invoke(); return true; }
        public int width { get { il2cpp_runtime_invoke(); return 1; } }
        public int height { get { il2cpp_runtime_invoke(); return 1; } }
        public int depth { get { il2cpp_runtime_invoke(); return 24; } }
        public RenderTextureFormat format { get { il2cpp_runtime_invoke(); return default; } }
        public Rendering.TextureDimension dimension { get { il2cpp_runtime_invoke(); return default; } }
        public bool sRGB { get { il2cpp_runtime_invoke(); return false; } }
        public int antiAliasing {
            get { il2cpp_runtime_invoke(); return 1; }
            set { il2cpp_runtime_invoke(); }
        }
        public bool useMipMap {
            get { il2cpp_runtime_invoke(); return false; }
            set { SET_MIPS }
        }
    }
}"""
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            cpp, capture = generated_capture(root)
            compile_interop_runtime(root)
            parts = {k: target_definition(v) for k, v in audit.TARGET_SETUP.items()}
            parts["created"] = target_definition(audit.EYE_STATE["created"])
            parts["pointer"] = target_definition(audit.EYE_DRAW["pointer"])
            full = "".join(parts.values())
            for name, code in (("other", source.replace("RenderTextureReadWrite rw", "int rw")
                                       .replace("SET_MIPS", "throw new System.NotSupportedException();")),
                               ("good", source.replace("SET_MIPS", "il2cpp_runtime_invoke();"))):
                dll = build_managed(root / name, "UnityEngine.CoreModule", "1.0.0.0", "1.0", code)
                write(root / "Player/BepInEx/interop/UnityEngine.CoreModule.dll", dll.read_bytes())
                capture(name, full)
            good = root / "good.json"
            result = audit.compare_reports(root / "other.json", good)
            first, second = (result[side]["target_allocation"] for side in ("before", "after"))
            self.assertEqual(first["missing_wrapper_markers"], ["constructor", "set_mips"])
            self.assertEqual(first["wrappers"]["constructor"], "not_observed")
            self.assertEqual(first["wrappers"]["set_mips"], "throwing_stub")
            self.assertEqual(first["generated"], second["generated"])
            self.assertEqual(len(second["wrappers"]), 16)
            self.assertEqual(second["missing_wrapper_markers"], [])
            self.assertEqual(second["missing_generated_markers"], [])
            self.assertEqual((second["allocated"], second["linear_argb32"]), ("unknown", "unknown"))
            self.assertFalse(result["launch_supported"])
            for key, replacement, marker in (
                    ("constructor", parts["constructor"].replace("UnityEngine.RenderTextureReadWrite", "System.Int32"),
                     "not_observed"),
                    ("srgb", parts["srgb"] * 2, "ambiguous"),
                    ("get_samples", parts["get_samples"].replace("_il2cpp_icall_func();", ""), "body_only")):
                with self.subTest(key=key):
                    changed = capture(key, full.replace(parts[key], replacement))
                    cpp.unlink()
                    compared = audit.compare_reports(good, changed)
                    self.assertEqual(compared["unchanged"], 42)
                    view = compared["after"]["target_allocation"]
                    self.assertEqual(view["missing_generated_markers"], [key])
                    self.assertEqual(view["generated"][key], marker)
            report = json.loads(good.read_bytes())
            facts = report["engine_adapter"]["il2_cpp"]
            self.assertEqual(facts["capability_evidence"].pop("target_allocation"), second)
            rows = audit.target_rows(facts)
            rows["create"]["generated_cpp"] = "not_observed"
            changed.write_text(json.dumps(report))
            with self.assertRaisesRegex(ValueError, "Conflicting eye target"):
                audit.compare_reports(good, changed)
            del rows["create"]["generated_cpp"]
            changed.write_text(json.dumps(report))
            with self.assertRaisesRegex(ValueError, "Invalid or incomplete"):
                audit.compare_reports(good, changed)
            for key in audit.TARGET_SETUP:
                rows[key].pop("generated_cpp", None)
            del facts["generated_resources"]
            changed.write_text(json.dumps(report))
            comparison = audit.compare_reports(good, changed)
            self.assertEqual(comparison["method_changes"]["generated"], dict(
                compared=26, not_compared=sorted(audit.TARGET_SETUP.values()), changes=[]))
            legacy = comparison["after"]["target_allocation"]
            self.assertEqual(legacy["missing_generated_markers"], list(audit.TARGET_SETUP))
            self.assertEqual(legacy["generated"]["created"], "engine_dispatch_marker")
            self.assertEqual(legacy["generated"]["constructor"], "not_recorded")

    def test_eye_target_wrappers_and_generated_cleanup(self):
        source = """
using static Il2CppInterop.Runtime.IL2CPP;
namespace UnityEngine {
    public class Camera {
        public void CopyFrom(Camera source) { il2cpp_runtime_invoke(); }
        public void Render() { il2cpp_runtime_invoke(); }
        public RenderTexture targetTexture {
            get { il2cpp_runtime_invoke(); return null; }
            set { il2cpp_runtime_invoke(); }
        }
    }
    public class Texture {
        public System.IntPtr GetNativeTexturePtr() { il2cpp_runtime_invoke(); return default; }
    }
    public class RenderTexture : Texture {
        public static RenderTexture active {
            get { il2cpp_runtime_invoke(); return null; }
            set { RESTORE }
        }
        public bool IsCreated() { il2cpp_runtime_invoke(); return true; }
        public void Release() { il2cpp_runtime_invoke(); }
    }
    public class Object {
        public static void Destroy(Object obj) { il2cpp_runtime_invoke(); }
    }
}"""
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            cpp, capture = generated_capture(root)
            compile_interop_runtime(root)
            core = root / "Player/BepInEx/interop/UnityEngine.CoreModule.dll"
            parts = {k: target_definition(v) for k, v in {**audit.EYE_DRAW, **audit.EYE_STATE}.items()}
            full = "".join(parts.values())
            for name, statement in (("stub", "throw new System.NotSupportedException();"),
                                    ("good", "il2cpp_runtime_invoke();")):
                dll = build_managed(root / name, "UnityEngine.CoreModule", "1.0.0.0", "1.0",
                                    source.replace("RESTORE", statement))
                write(core, dll.read_bytes())
                capture(name, full)
            good = root / "good.json"
            result = audit.compare_reports(root / "stub.json", good)
            first, second = (result[side]["eye_target"] for side in ("before", "after"))
            self.assertEqual(first["missing_wrapper_markers"], ["restore_active"])
            self.assertEqual(first["wrappers"]["restore_active"], "throwing_stub")
            self.assertEqual(first["generated"], second["generated"])
            self.assertEqual(second["missing_wrapper_markers"], [])
            self.assertEqual(second["missing_generated_markers"], [])
            self.assertTrue(all(second[k] == "unknown" for k in ("rendered", "restored", "released")))
            self.assertFalse(result["launch_supported"])
            for key, replacement, marker in (
                    ("restore_active", "", "not_observed"),
                    ("release", parts["release"] * 2, "ambiguous"),
                    ("bind_target", parts["bind_target"].replace("_il2cpp_icall_func();", ""), "body_only"),
                    ("destroy", parts["destroy"].replace("(UnityEngine.Object)", "(UnityEngine.Object,System.Single)"),
                     "not_observed")):
                with self.subTest(key=key):
                    other = capture(key, full.replace(parts[key], replacement))
                    cpp.unlink()
                    compared = audit.compare_reports(good, other)
                    self.assertEqual(compared["unchanged"], 42)
                    view = compared["after"]["eye_target"]
                    self.assertEqual(view["missing_generated_markers"], [key])
                    self.assertEqual(view["generated"][key], marker)

            report = json.loads(good.read_bytes())
            facts = report["engine_adapter"]["il2_cpp"]
            self.assertEqual(facts["capability_evidence"].pop("eye_target"), second)
            rows = list(audit.target_rows(facts).values())
            rows[0]["generated_cpp"] = "empty_body"
            other.write_text(json.dumps(report))
            with self.assertRaisesRegex(ValueError, "Conflicting eye target"):
                audit.compare_reports(good, other)
            del rows[0]["generated_cpp"]
            other.write_text(json.dumps(report))
            with self.assertRaisesRegex(ValueError, "Invalid or incomplete"):
                audit.compare_reports(good, other)
            for row in rows[1:]:
                del row["generated_cpp"]
            del facts["generated_resources"]
            del facts["generated_bindings"]
            other.write_text(json.dumps(report))
            comparison = audit.compare_reports(good, other)
            self.assertEqual(comparison["method_changes"]["generated"]["compared"], 19)
            legacy = comparison["after"]["eye_target"]
            self.assertEqual(legacy["missing_generated_markers"], list(audit.EYE_STATE))
            self.assertEqual(legacy["generated"]["restore_active"], "not_recorded")

    def test_retained_camera_reads_and_wrapper_gaps(self):
        for name in ("camera", "graphics"):
            facts = json.loads((ROOT / "tests/fixtures/Il2CppAdmission" / (name + ".json")).read_bytes())
            view = audit.camera_read_evidence(facts, "inspected")
            self.assertEqual(view["missing_wrapper_markers"], [])
            self.assertEqual(view["missing_generated_markers"], [])
            self.assertEqual(view["injected"], dict(position="not_recorded", rotation="not_recorded"))
            self.assertEqual((view["camera_identity"], view["same_frame_pose"]), ("unknown", "unknown"))
            for key, gap in (("rotation", "throwing_stub"), ("equality", "no_il_body")):
                row = next(r for r in facts["interop_methods"] if r["signature"] == audit.CAMERA_READ[key])
                row["body"] = gap
            partial = audit.camera_read_evidence(facts, "inspected")
            self.assertEqual(partial["missing_wrapper_markers"], ["equality", "rotation"])
            self.assertEqual(partial["generated"], view["generated"])

    def test_injected_pose_targets_and_links(self):
        def pair(name, result, code):
            symbol = f"Transform_get_{name}_Injected_m{code}"
            target = f"UnityEngine.Transform::get_{name}_Injected(UnityEngine.{result}&)"
            impl = definition(target, symbol,
                              f'  _il2cpp_icall_func = ({symbol}_ftn)il2cpp_codegen_resolve_icall ("{target}");\n'
                              '  _il2cpp_icall_func(__this, ret);')
            caller = (f"// UnityEngine.{result} UnityEngine.Transform::get_{name}()\n"
                      f"IL2CPP_EXTERN_C IL2CPP_METHOD_ATTR {result}_t Transform_get_{name}_m{code} (void)\n"
                      "{\n  " + symbol + "(__this, &V_0, NULL);\n  return V_0;\n}\n")
            return caller, impl

        pos, vector = pair("position", "Vector3", "AB")
        rot, quat = pair("rotation", "Quaternion", "CD")
        with tempfile.TemporaryDirectory() as temp:
            cpp, capture = generated_capture(temp)
            good = capture("good", pos + vector + rot + quat)
            report = json.loads(good.read_bytes())
            facts = report["engine_adapter"]["il2_cpp"]
            first = facts["capability_evidence"]["camera_read"]
            self.assertEqual(first["missing_wrapper_markers"], list(audit.CAMERA_READ))
            self.assertEqual(first["missing_generated_markers"], ["main", "equality"])
            for name, tail, target in (
                    ("wrong_link", rot.replace("Injected_mCD", "Injected_mCA") + quat, "engine_dispatch_marker"),
                    ("missing", rot, "not_observed"), ("duplicate", rot + quat + quat, "ambiguous"),
                    ("wrong_type", rot + quat.replace("Quaternion&", "Vector3&"), "not_observed")):
                with self.subTest(case=name):
                    other = capture(name, pos + vector + tail)
                    cpp.unlink()
                    result = audit.compare_reports(good, other)
                    self.assertEqual(result["before"]["camera_read"], first)
                    after = result["after"]["camera_read"]
                    self.assertEqual(after["missing_generated_markers"], ["main", "equality", "rotation"])
                    self.assertEqual(after["injected"], dict(position="engine_dispatch_marker", rotation=target))
                    changes = result["method_changes"]["targets"]
                    self.assertEqual(changes["compared"], 4)
                    self.assertEqual(changes["changes"], [] if name == "wrong_link" else [
                        dict(signature=audit.POSE_TARGETS[audit.CAMERA_READ["rotation"]],
                             before="engine_dispatch_marker", after=target)])
                    self.assertFalse(result["launch_supported"])
            row = next(r for r in facts["interop_methods"] if r["signature"] == audit.CAMERA_READ["rotation"])
            row["generated_injected_body"] = "not_observed"
            other.write_text(json.dumps(report))
            with self.assertRaises(ValueError):
                audit.compare_reports(good, other)
            del row["generated_injected_body"]
            # Reports predating injected body observations also predate path checks.
            del facts["generated_camera_paths"]
            other.write_text(json.dumps(report))
            legacy = audit.compare_reports(good, other)["after"]["camera_read"]
            self.assertEqual(legacy["injected"]["rotation"], "not_recorded")
            row["generated_cpp"] = "body_only"
            other.write_text(json.dumps(report))
            with self.assertRaisesRegex(ValueError, "Conflicting camera"):
                audit.compare_reports(good, other)

    def test_retained_scheduler_bodies_do_not_prove_disposal(self):
        # Exercise the historical rows only. Neither snapshot recorded the call.
        for name in ("camera", "graphics"):
            facts = json.loads((ROOT / "tests/fixtures/Il2CppAdmission" / (name + ".json")).read_bytes())
            buffer = audit.command_buffer_evidence(facts, "inspected")
            self.assertEqual(buffer["targets"], dict.fromkeys(audit.BUFFER_TARGETS.values(), "not_recorded"))
            self.assertEqual(buffer["dispose_call"], "not_recorded")
            self.assertEqual((buffer["execution"], buffer["release"]), ("unknown", "unknown"))
            if name == "graphics":
                self.assertEqual(buffer["missing_wrapper_markers"], [])
                self.assertEqual(buffer["missing_generated_markers"], ["dispose_call"])
            else:
                self.assertIn("dispose_bool", buffer["missing_wrapper_markers"])
                self.assertEqual(buffer["generated"]["dispose_bool"], "not_observed")
                self.assertIn("record", buffer["missing_generated_markers"])

    def test_named_target_changes_with_equal_counts(self):
        with tempfile.TemporaryDirectory() as temp:
            cpp, capture = generated_capture(temp)
            getter, setter = (audit.TARGET_SETUP[k] for k in ("get_mips", "set_mips"))
            before = capture("read", target_definition(getter))
            after = capture("write", target_definition(setter))
            cpp.unlink()
            changes = audit.compare_reports(before, after)["method_changes"]
            self.assertEqual(changes["wrappers"], dict(compared=42, not_compared=[], changes=[]))
            self.assertEqual(changes["generated"], dict(compared=40, not_compared=[], changes=[
                dict(signature=getter, before="engine_dispatch_marker", after="not_observed"),
                dict(signature=setter, before="not_observed", after="engine_dispatch_marker")]))
            reverse = audit.compare_reports(after, before)["method_changes"]["generated"]
            self.assertEqual(reverse["changes"], [dict(signature=c["signature"], before=c["after"], after=c["before"])
                                                  for c in changes["generated"]["changes"]])

    def test_retained_group_membership_is_exact(self):
        with tempfile.TemporaryDirectory() as temp:
            _, capture = generated_capture(temp)
            path = capture("members", target_definition(audit.EYE_DRAW["pointer"]))
            report = json.loads(path.read_bytes())
            groups = report["engine_adapter"]["il2_cpp"]["hosted_capabilities"]
            scheduler = groups["render_scheduler"]["required_methods"]
            scene = groups["scene_callbacks"]["required_methods"]
            scheduler.reverse()
            path.write_text(json.dumps(report))
            self.assertEqual(audit.compare_reports(path, path)["unchanged"], 42)
            scheduler[0], scene[0] = scene[0], scheduler[0]
            path.write_text(json.dumps(report))
            with self.assertRaisesRegex(ValueError, "Invalid or incomplete"):
                audit.compare_reports(path, path)

    def test_scheduler_targets_independent_of_public_links(self):
        init, record = (audit.BUFFER_TARGETS[audit.SCHEDULER[k]] for k in ("create", "record"))
        ctor = definition("UnityEngine.Rendering.CommandBuffer::.ctor()", "CommandBuffer__ctor_mAB",
                          "  intptr_t L_0 = CommandBuffer_InitBuffer_mAB(NULL);")
        initializer = target_definition(init)
        issue = definition(ISSUE, "CommandBuffer_IssuePluginEventAndData_mCD",
                           "  CommandBuffer_IssuePluginEventAndDataInternal_mAB();")
        internal = target_definition(record)
        with tempfile.TemporaryDirectory() as temp:
            cpp, capture = generated_capture(temp)
            good = capture("good", ctor + initializer + issue + internal)
            broken = capture("broken", ctor.replace("InitBuffer_mAB", "InitBuffer_mFF") + initializer + issue + internal * 2)
            missing = capture("missing", ctor + issue)
            cpp.unlink()
            result = audit.compare_reports(good, broken)
            self.assertEqual(result["before"]["command_buffer"]["targets"],
                             {init: "engine_dispatch_marker", record: "engine_dispatch_marker"})
            self.assertEqual(result["method_changes"]["targets"]["changes"], [
                dict(signature=record, before="engine_dispatch_marker", after="ambiguous")])
            self.assertEqual(len(result["method_changes"]["generated"]["changes"]), 2)
            result = audit.compare_reports(broken, missing)
            self.assertEqual(result["method_changes"]["generated"]["changes"], [])
            self.assertEqual(result["method_changes"]["targets"]["changes"], [
                dict(signature=init, before="engine_dispatch_marker", after="not_observed"),
                dict(signature=record, before="ambiguous", after="not_observed")])
            self.assertEqual(result["after"]["command_buffer"]["execution"], "unknown")
            self.assertFalse(result["launch_supported"])

    def test_scheduler_target_report_integrity(self):
        with tempfile.TemporaryDirectory() as temp:
            _, capture = generated_capture(temp)
            source = capture("original", target_definition(audit.EYE_DRAW["pointer"]))
            changed = Path(temp) / "changed.json"
            report = json.loads(source.read_bytes())
            rows = {row["signature"]: row for row in report["engine_adapter"]["il2_cpp"]["interop_methods"]}
            create = rows[audit.SCHEDULER["create"]]
            for field, value in (("generated_cpp", "engine_dispatch_marker"),
                                 ("generated_target_body", "invalid"), ("generated_target_body", "body_only")):
                original = create[field]
                create[field] = value
                changed.write_text(json.dumps(report))
                with self.subTest(field=field, value=value), self.assertRaises(ValueError):
                    audit.compare_reports(source, changed)
                create[field] = original
            del create["generated_target_body"]
            changed.write_text(json.dumps(report))
            with self.assertRaisesRegex(ValueError, "Invalid or incomplete"):
                audit.compare_reports(source, changed)
            del rows[audit.SCHEDULER["record"]]["generated_target_body"]
            changed.write_text(json.dumps(report))
            targets = audit.compare_reports(source, changed)["method_changes"]["targets"]
            self.assertEqual(targets, dict(compared=2, not_compared=sorted(audit.BUFFER_TARGETS.values()), changes=[]))

    def test_compare_disposal_with_unchanged_bodies(self):
        with tempfile.TemporaryDirectory() as temp:
            cpp, capture = generated_capture(temp)
            key = "UnityEngine.Rendering.CommandBuffer::Dispose"

            def disposal(arg):
                code = definition(key + "()", "CommandBuffer_Dispose_mCD",
                                  f"  CommandBuffer_Dispose_mAB(__this, {arg}, NULL);")
                code += definition(key + "(System.Boolean)", "CommandBuffer_Dispose_mAB", "  release();")
                return capture(arg, code)

            before, after = disposal("true"), disposal("false")
            cpp.unlink()
            result = audit.compare_reports(before, after)
            first, second = (result[side]["command_buffer"] for side in ("before", "after"))
            self.assertEqual(first["generated"], second["generated"])
            self.assertEqual(first["dispose_call"], "direct_true_marker")
            self.assertEqual(result["method_changes"]["dispose_call"],
                             dict(compared=True, before="direct_true_marker", after="not_observed"))
            self.assertEqual(second["dispose_call"], "not_observed")
            self.assertIn("dispose_call", second["missing_generated_markers"])
            self.assertEqual(first["missing_wrapper_markers"], list(audit.SCHEDULER))
            self.assertFalse(result["launch_supported"])
            report = json.loads(before.read_bytes())
            facts = report["engine_adapter"]["il2_cpp"]
            self.assertEqual(facts["capability_evidence"]["command_buffer"], first)
            row = next(r for r in facts["interop_methods"] if r["signature"] == audit.SCHEDULER["dispose"])
            row["generated_dispose_call"] = "not_observed"
            after.write_text(json.dumps(report))
            with self.assertRaisesRegex(ValueError, "Conflicting command buffer"):
                audit.compare_reports(before, after)
            del row["generated_dispose_call"]
            after.write_text(json.dumps(report))
            legacy = audit.compare_reports(before, after)
            self.assertEqual(legacy["after"]["command_buffer"]["dispose_call"], "not_recorded")
            self.assertFalse(legacy["method_changes"]["dispose_call"]["compared"])

    def test_retained_scene_lifecycle(self):
        # Original cooperative snapshots predate the report pairing gate.
        # Exercise only the row join, without qualifying them as new reports.
        for name in ("camera", "graphics"):
            facts = json.loads((ROOT / "tests/fixtures/Il2CppAdmission" / (name + ".json")).read_bytes())
            rows = facts["interop_methods"]
            methods = {row["signature"]: row["body"] for row in rows}
            generated = {row["signature"]: row["generated_cpp"] for row in rows}
            markers = {event: generated["System.Void " + api] for api, (event, _) in audit.CALLBACKS.items()}
            lifecycle = audit.scene_lifecycle(methods, generated, dict(state="inspected", markers=markers))
            for event in ("sceneUnloaded", "activeSceneChanged"):
                self.assertEqual(markers[event], "callback_dispatch_marker")
                expected = (["wrapper_add", "generated_add", "wrapper_remove", "generated_remove"]
                            if name == "camera" else [])
                self.assertEqual(lifecycle[event]["missing_observations"], expected)
                self.assertEqual(lifecycle[event]["removal"], "unknown")
                self.assertEqual(lifecycle[event]["delivery"], "unknown")

    def test_generated_dispatch_changes_without_wrappers(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            player = root / "Player"
            write(player / "Sample.exe", native())
            write(player / "UnityPlayer.dll", native(exports=["UnityMain"], version=(2019, 4, 31, 23231), dll=True))
            write(player / "GameAssembly.dll", native(exports=["il2cpp_domain_get", "il2cpp_runtime_invoke"], dll=True))
            write(player / "Sample_Data/il2cpp_data/Metadata/global-metadata.dat", metadata_fixture())
            cpp = player / "Sample_BackUpThisFolder_ButDontShipItWithYourGame/il2cppOutput/UnityEngine.CoreModule.cpp"
            script = [sys.executable, "-I", "-B", ROOT / "scripts/inspect_il2cpp.py"]
            scene = "UnityEngine.SceneManagement.Scene"
            source = (
                definition("UnityEngine.Camera::FireOnPreRender(UnityEngine.Camera)", "Camera_FireOnPreRender_mAB",
                           "  ptr->get_onPreRender_1();\n  CameraCallback_Invoke_mAA();")
                + definition(f"{scene}Manager::Internal_SceneUnloaded({scene})", "SceneManager_Internal_SceneUnloaded_mBC",
                             "  ptr->get_sceneUnloaded_2();\n  UnityAction_1_Invoke_mBB();")
                + definition(f"{scene}Manager::Internal_ActiveSceneChanged({scene},{scene})",
                             "SceneManager_Internal_ActiveSceneChanged_mCD",
                             "  ptr->get_activeSceneChanged_3();\n  UnityAction_2_Invoke_mCC();"))

            def capture(name, text):
                write(cpp, text.encode())
                result = subprocess.run(script + ["--game-exe", player / "Sample.exe", "--player", player],
                                        cwd=root, capture_output=True, check=True, timeout=45)
                path = root / name
                path.write_bytes(result.stdout)
                return path

            before = capture("before.json", source)
            after = capture("after.json", source.replace("CameraCallback_Invoke", "Other_Invoke")
                            .replace("get_sceneUnloaded", "get_unrelated"))
            cpp.unlink()
            output = subprocess.run(script + ["--compare-reports", before, after], cwd=root,
                                    capture_output=True, check=True, timeout=10)
            result = json.loads(output.stdout)
            self.assertNotIn(str(root.name), output.stdout.decode())
            self.assertEqual(result["unchanged"], 42)
            self.assertEqual(result["wrapper_relation"], "both_absent")
            change = dict(before="callback_dispatch_marker", after="body_only")
            self.assertEqual(result["dispatch_comparison"], dict(source_relation="different_hashes",
                             changes=dict(onPreRender=change, sceneUnloaded=change)))
            self.assertEqual(result["after"]["generated_dispatch"]["markers"]["activeSceneChanged"],
                             "callback_dispatch_marker")
            self.assertEqual(result["callback_delivery"], "unknown")
            self.assertFalse(result["launch_supported"])
            self.assertIn("generated_dispatch", result["after"]["scene_lifecycle"]["sceneUnloaded"]["missing_observations"])
            self.assertEqual(audit.compare_reports(before, before)["dispatch_comparison"],
                             dict(source_relation="same_hashes", changes={}))
            for fault in ("contradiction", "unsupported", "unpaired", "legacy", "fragment", "no_hashes"):
                report = json.loads(before.read_bytes())
                facts = report["engine_adapter"]["il2_cpp"]
                saved = facts["offline_evidence"]
                if fault == "contradiction":
                    row = next(r for r in facts["interop_methods"] if "::FireOnPreRender(" in r["signature"])
                    row["generated_cpp"] = "not_observed"
                elif fault == "unsupported":
                    report["unity"]["version_family"] = "2020.3.12"
                elif fault == "unpaired":
                    saved["source_pairing"] = "not_supplied"
                elif fault == "legacy":
                    del saved["source_reader"]
                else:
                    saved["generated_sha256"] = {} if fault == "no_hashes" else {"UnityEngine.CoreModule2.cpp": "a"*64}
                    saved["identity_sha256"] = audit.identity_digest({k: saved[k] for k in (
                        "inputs_sha256", "player_sha256", "generated_sha256", "core_wrapper_sha256")})
                after.write_text(json.dumps(report))
                if fault == "legacy":
                    legacy = audit.compare_reports(before, after)
                    self.assertEqual(legacy["after"]["generated_dispatch"]["state"], "unverified_reader")
                    self.assertEqual(legacy["after"]["eye_target"]["generated"], {})
                    self.assertEqual(legacy["after"]["command_buffer"]["generated"], {})
                    self.assertEqual(legacy["after"]["command_buffer"]["dispose_call"], "not_recorded")
                    self.assertEqual(legacy["dispatch_comparison"], dict(source_relation="not_comparable", changes={}))
                    self.assertEqual(legacy["method_changes"]["generated"]["compared"], 0)
                else:
                    with self.subTest(fault=fault), self.assertRaises(ValueError):
                        audit.compare_reports(before, after)

    def test_disco_record_refuses_unattributed_capabilities(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            selected = root / "Synthetic.exe"
            write(selected, native())
            write(root / "UnityPlayer.dll", native(exports=["UnityMain"], version=(2020, 3, 12, 45766), dll=True))
            write(root / "GameAssembly.dll", native(exports=["il2cpp_domain_get", "il2cpp_runtime_invoke"], dll=True))
            write(root / "Synthetic_Data/il2cpp_data/Metadata/global-metadata.dat", struct.pack("<II", 0xfab11baf, 27))
            report = audit.enrich(audit.inspect(selected), selected, None)
            identity = report["engine_adapter"]["il2_cpp"]["offline_evidence"]["identity_sha256"]
            for path in (selected, root / "UnityPlayer.dll", root / "GameAssembly.dll",
                         root / "Synthetic_Data/il2cpp_data/Metadata/global-metadata.dat"):
                path.unlink()
            file = root / "retained.json"

            def record_bytes(value):
                raw = json.dumps(value).encode()
                file.write_bytes(raw)
                return hashlib.sha256(raw).hexdigest()

            pin = record_bytes(report)
            with self.assertRaisesRegex(ValueError, "exact retained Disco"):
                audit.report_snapshot(file, disco=True)
            with (patch.object(audit, "DISCO_BUILD_SHA256", identity),
                  patch.object(audit, "DISCO_REPORT_SHA256", pin)):
                record = audit.report_snapshot(file, disco=True)
                self.assertFalse(record["launch_supported"])
                self.assertNotIn(str(root), json.dumps(record))
                rows = [api for group in record["groups"].values() for api in group["required"]]
                self.assertEqual(len({row["signature"] for row in rows}), 42)
                self.assertTrue(all(row["wrapper_body"] == "unknown" and row["native_implementation"] == "unobserved"
                                    for row in rows))
                self.assertEqual(record["camera_fallback"], "no_validated_alternative")
                self.assertEqual(record["optional_cooperative_legacy_input"]["fallback"], "disabled")
                self.assertEqual(len(record["optional_cooperative_legacy_input"]["alternatives"]), 2)
                with self.assertRaisesRegex(ValueError, "exact retained Disco"):
                    file.write_bytes(file.read_bytes() + b" ")
                    audit.report_snapshot(file, disco=True)

            report["unity"]["version_evidence"][0]["value"] = "2020.3.12.45767"
            wrong_revision_pin = record_bytes(report)
            with (patch.object(audit, "DISCO_BUILD_SHA256", identity),
                  patch.object(audit, "DISCO_REPORT_SHA256", wrong_revision_pin),
                  self.assertRaises(ValueError)):
                audit.report_snapshot(file, disco=True)
            cmd = [sys.executable, "-I", "-B", ROOT / "scripts/inspect_il2cpp.py",
                   "--disco-capabilities-report", file, "--player", root]
            result = subprocess.run(cmd, capture_output=True, timeout=10)
            self.assertEqual(result.returncode, 2)
            self.assertIn(b"Report-only commands cannot inspect player inputs", result.stderr)

    def test_report_only_refusals(self):
        with tempfile.TemporaryDirectory() as folder:
            file = Path(folder) / "report.json"
            for data in (b'{"a":1,"a":2}', b'NaN', b'[]', b'[' * 2000, b'x' * (audit.REPORT_LIMIT + 1)):
                file.write_bytes(data)
                with self.assertRaises(ValueError):
                    audit.compare_reports(file, file)
            with self.assertRaises(ValueError):
                audit.compare_reports(file.parent, file)

    def compare_snapshots(self, folder, bare, wrapped):
        first, second = folder / "before.json", folder / "after.json"
        first.write_bytes(bare)
        second.write_bytes(wrapped)
        cmd = [sys.executable, "-I", "-B", ROOT / "scripts/inspect_il2cpp.py", "--compare-reports", first, second]
        result = subprocess.run(cmd, capture_output=True, timeout=10, check=True)
        summary = json.loads(result.stdout)
        self.assertNotIn(folder.name, result.stdout.decode())
        self.assertEqual(summary["before"]["bodies"], {"unknown": 42})
        self.assertEqual(summary["wrapper_relation"], "added")
        self.assertEqual(summary["dispatch_comparison"], dict(source_relation="not_comparable", changes={}))
        self.assertEqual(summary["before"]["core_wrapper_identity"], "unavailable")
        self.assertEqual(summary["after"]["core_wrapper_identity"], "name_match")
        self.assertEqual(audit.compare_reports(second, first)["wrapper_relation"], "removed")
        self.assertEqual(audit.compare_reports(first, first)["wrapper_relation"], "both_absent")
        self.assertEqual(summary["after"]["finding"], "wrapper_gap")
        self.assertEqual(summary["after"]["report_sha256"], hashlib.sha256(wrapped).hexdigest())
        self.assertEqual(summary["unchanged"], 0)
        self.assertEqual(len({c["signature"] for c in summary["method_changes"]["wrappers"]["changes"]}), 42)
        generated = summary["method_changes"]["generated"]
        self.assertEqual((generated["compared"], len(generated["not_compared"]), generated["changes"]), (0, 40, []))
        self.assertIn(dict(before="unknown", after="throwing_stub", count=2), summary["transitions"])
        self.assertEqual(summary["wrapper_provenance"], "unverified")
        self.assertFalse(summary["launch_supported"])
        for extra in (["--game-exe", folder / "Sample.exe"], ["--declarations"], ["--player", folder]):
            refused = subprocess.run(cmd + extra, capture_output=True, timeout=10)
            self.assertEqual((refused.returncode, refused.stdout), (2, b""))
        with patch.object(audit, "inspect", side_effect=AssertionError("No player access")):
            self.assertEqual(audit.compare_reports(first, first)["unchanged"], 42)
            self.assertEqual(audit.compare_reports(first, second), summary)
        for role in audit.PLAYER:
            report = json.loads(wrapped)
            item = next(a for a in report["artifacts"] if a["role"] == role)
            item["sha256"] = "a" * 64
            ev = report["engine_adapter"]["il2_cpp"]["offline_evidence"]
            ev["player_sha256"][role] = item["sha256"]
            ev["identity_sha256"] = audit.identity_digest({k: ev[k] for k in (
                "inputs_sha256", "player_sha256", "generated_sha256", "core_wrapper_sha256")})
            second.write_text(json.dumps(report))
            with self.assertRaisesRegex(ValueError, role):
                audit.compare_reports(first, second)
        for fault in ("duplicate", "missing", "length", "hash", "wrapper", "body", "signature"):
            report = json.loads(wrapped)
            facts = report["engine_adapter"]["il2_cpp"]
            item = next(a for a in report["artifacts"] if a["role"] == "il2cpp_metadata_candidate")
            if fault == "duplicate":
                report["artifacts"].append(item)
            elif fault == "missing":
                report["artifacts"].remove(item)
            elif fault == "length":
                item["length"] += 1
            elif fault == "hash":
                facts["offline_evidence"]["identity_sha256"] = "0" * 64
            elif fault == "wrapper":
                facts["offline_evidence"]["core_wrapper_sha256"] = None
            else:
                facts["interop_methods"][0][fault] = "unrecognized"
            second.write_text(json.dumps(report))
            with self.subTest(fault=fault), self.assertRaises(ValueError):
                audit.compare_reports(first, second)

    def test_wrapper_rows_do_not_establish_native_support(self):
        first = dict(signature="A", body="runtime_invoke_marker")
        second = dict(signature="B", body="unknown")
        facts = dict(interop_methods=[first], missing_loader_files=[], unverified_loader_files=["example"],
                     hosted_capabilities={"group": dict(required_methods=[first.copy(), second])})
        report = dict(engine_adapter=dict(il2_cpp=facts),
                      artifacts=[dict(role="interop_wrapper_candidate", state="observed",
                                      pe=dict(managed=dict(assembly_name="UnityEngine.CoreModule")))])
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

    def test_callback_pairs_with_equal_body_counts(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            player = root / "Sample"
            write(player / "Sample.exe", native())
            write(player / "UnityPlayer.dll", native(exports=["UnityMain"], version=(2020, 3, 12, 45766), dll=True))
            write(player / "GameAssembly.dll", native(exports=["il2cpp_domain_get", "il2cpp_runtime_invoke"], dll=True))
            write(player / "Sample_Data/il2cpp_data/Metadata/global-metadata.dat", struct.pack("<II", 0xfab11baf, 27))
            compile_interop_runtime(root)
            source = """
using static Il2CppInterop.Runtime.IL2CPP;
using UnityEngine.Events;
namespace UnityEngine {
    public class Camera {
        public delegate void CameraCallback(Camera cam);
        public static CameraCallback onPreRender {
            get { il2cpp_field_static_get_value(); return null; }
            set { il2cpp_field_static_set_value(); }
        }
    }
}
namespace UnityEngine.Events {
    public delegate void UnityAction<T>(T a);
    public delegate void UnityAction<T,U>(T a, U b);
}
namespace UnityEngine.SceneManagement {
    public struct Scene {}
    public static class SceneManager {
        public static event UnityAction<Scene> sceneUnloaded {
            add { il2cpp_runtime_invoke(); } remove { UNLOAD }
        }
        public static event UnityAction<Scene, Scene> activeSceneChanged {
            add { il2cpp_runtime_invoke(); } remove { CHANGE }
        }
    }
}"""
            wrappers = {}

            def inspect_wrapper(gap, assembly="UnityEngine.CoreModule"):
                wrapper = build_managed(root / (assembly + gap), assembly, "1.0.0.0", "1.0",
                                        source.replace(gap, "throw new System.NotSupportedException();")
                                        .replace("UNLOAD", "il2cpp_runtime_invoke();")
                                        .replace("CHANGE", "il2cpp_runtime_invoke();"))
                wrappers[assembly, gap] = wrapper
                write(player / "BepInEx/interop/UnityEngine.CoreModule.dll", wrapper.read_bytes())
                result = subprocess.run([sys.executable, "-I", "-B", ROOT / "scripts/inspect_il2cpp.py",
                                         "--game-exe", player / "Sample.exe", "--capabilities", "--declarations"],
                                        cwd=player, capture_output=True, check=True, timeout=45)
                return json.loads(result.stdout)

            reports = []
            for gap in ("CHANGE", "UNLOAD"):
                report = inspect_wrapper(gap)
                facts = report["engine_adapter"]["il2_cpp"]
                self.assertFalse(facts["launch_supported"])
                self.assertEqual(facts["declarations"]["state"], "unsupported_layout")
                evidence = facts["capability_evidence"]
                self.assertEqual(evidence["core_wrapper_identity"], "name_match")
                self.assertEqual(evidence["callback_delivery"], "unknown")
                self.assertIn("source_evidence", evidence["scene_lifecycle"]["sceneUnloaded"]["missing_observations"])
                self.assertEqual(evidence["callback_pairs"]["onPreRender"], dict(
                    state="paired_markers", get="static_field_marker", set="static_field_marker"))
                # The retained reader must derive its own result from the signature rows.
                evidence["callback_pairs"] = {}
                reports.append(root / (gap + ".json"))
                reports[-1].write_text(json.dumps(report))
            comparison = audit.compare_reports(*reports)
            self.assertEqual(comparison["wrapper_relation"], "different_hash")
            self.assertEqual(comparison["before"]["bodies"], comparison["after"]["bodies"])
            self.assertEqual(comparison["method_changes"]["wrappers"]["changes"], [
                dict(signature=audit.SCENE_ACCESSORS["activeSceneChanged"]["remove"],
                     before="throwing_stub", after="runtime_invoke_marker"),
                dict(signature=audit.SCENE_ACCESSORS["sceneUnloaded"]["remove"],
                     before="runtime_invoke_marker", after="throwing_stub")])
            for side, gap, intact in (("before", "activeSceneChanged", "sceneUnloaded"),
                                      ("after", "sceneUnloaded", "activeSceneChanged")):
                pairs = comparison[side]["callback_pairs"]
                self.assertEqual(pairs[gap], dict(state="wrapper_gap", add="runtime_invoke_marker",
                                                  remove="throwing_stub"))
                self.assertEqual(pairs[intact]["state"], "paired_markers")
            retained = root / "retained.json"
            retained.write_bytes(reports[-1].read_bytes())
            self.assertEqual(audit.compare_reports(retained, reports[-1])["wrapper_relation"], "same_hash")
            artifact = next(a for a in report["artifacts"] if a["role"] == "interop_wrapper_candidate")
            artifact["length"] += 1
            reports[-1].write_text(json.dumps(report))
            with self.assertRaisesRegex(ValueError, "same wrapper"):
                audit.compare_reports(retained, reports[-1])
            artifact["length"] -= 1
            for row in facts["interop_methods"]:
                if row["signature"] == audit.PRE_RENDER_SET:
                    row["body"] = "unknown_il"
            reports[-1].write_text(json.dumps(report))
            with self.assertRaisesRegex(ValueError, "same wrapper"):
                audit.compare_reports(retained, reports[-1])
            camera = audit.compare_reports(*reports)["after"]["callback_pairs"]["onPreRender"]
            self.assertEqual(camera["state"], "inconclusive")
            # Same source and destination filename, different managed assembly name.
            other = inspect_wrapper("UNLOAD", "Other.CoreModule")
            other_facts = other["engine_adapter"]["il2_cpp"]
            evidence = other_facts["capability_evidence"]
            self.assertEqual(evidence["core_wrapper_identity"], "name_mismatch")
            self.assertEqual(evidence["finding"], "dependency_unavailable")
            self.assertIn("different assembly", evidence["next_step"])
            self.assertEqual(evidence["unknown_signatures"], 42)
            self.assertFalse(other_facts["launch_supported"])
            reports[-1].write_text(json.dumps(other))
            compared = audit.compare_reports(retained, reports[-1])
            self.assertEqual(compared["after"]["core_wrapper_identity"], "name_mismatch")
            self.assertTrue(all(p["state"] == "unavailable" for p in compared["after"]["callback_pairs"].values()))
            getter = next(row for row in other_facts["interop_methods"] if row["signature"] == audit.PRE_RENDER_GET)
            getter["body"] = "static_field_marker"
            reports[-1].write_text(json.dumps(other))
            with self.assertRaisesRegex(ValueError, "Invalid or incomplete"):
                audit.compare_reports(retained, reports[-1])

            # Reuse the compiled wrapper with an intact unload pair and a throwing
            # active-scene remover. Supply actual synthetic C++ rows for both.
            write(player / "UnityPlayer.dll", native(exports=["UnityMain"], version=(2019, 4, 31, 23231), dll=True))
            write(player / "Sample_Data/il2cpp_data/Metadata/global-metadata.dat", metadata_fixture())
            write(player / "BepInEx/interop/UnityEngine.CoreModule.dll",
                  wrappers["UnityEngine.CoreModule", "CHANGE"].read_bytes())
            self.check_scene_sources(root, player)

    def check_scene_sources(self, root, player):
        cpp = player / "Sample_BackUpThisFolder_ButDontShipItWithYourGame/il2cppOutput/UnityEngine.CoreModule.cpp"
        scene = "UnityEngine.SceneManagement.Scene"
        text = ""
        for event, dispatch, args, delegate in (
                ("sceneUnloaded", "Internal_SceneUnloaded", scene, "UnityAction_1"),
                ("activeSceneChanged", "Internal_ActiveSceneChanged", f"{scene},{scene}", "UnityAction_2")):
            text += definition(f"{scene}Manager::{dispatch}({args})", "SceneManager_" + dispatch + "_mAB",
                               f"  ptr->get_{event}_1();\n  {delegate}_Invoke_mFA();")
            for op in ("add", "remove"):
                method = op + "_" + event
                callback = "UnityEngine.Events.UnityAction`" + delegate[-1] + "<" + args + ">"
                text += definition(f"{scene}Manager::{method}({callback})", "SceneManager_" + method + "_mBC",
                                   "  " + method + "_helper();")

        def capture(name, source):
            write(cpp, source.encode())
            result = subprocess.run([sys.executable, "-I", "-B", ROOT / "scripts/inspect_il2cpp.py",
                                     "--game-exe", player / "Sample.exe", "--player", player, "--capabilities"],
                                    cwd=root, capture_output=True, check=True, timeout=45)
            report = json.loads(result.stdout)
            path = root / name
            path.write_bytes(result.stdout)
            return path, report["engine_adapter"]["il2_cpp"]["capability_evidence"]["scene_lifecycle"]

        before, good = capture("good.json", text)
        self.assertEqual(good["sceneUnloaded"]["missing_observations"], [])
        self.assertEqual(good["activeSceneChanged"]["missing_observations"], ["wrapper_remove"])
        after, bad = capture("bad.json", text.replace("remove_sceneUnloaded_helper();", ""))
        self.assertEqual(bad["sceneUnloaded"]["missing_observations"], ["generated_remove"])
        self.assertEqual(bad["sceneUnloaded"]["generated_accessors"]["remove"], "empty_body")
        result = audit.compare_reports(before, after)
        self.assertEqual(result["unchanged"], 42)
        self.assertEqual(result["dispatch_comparison"]["changes"], {})
        self.assertEqual(result["after"]["scene_lifecycle"], bad)
        report = json.loads(before.read_bytes())
        rows = report["engine_adapter"]["il2_cpp"]["interop_methods"]
        next(row for row in rows if "::remove_sceneUnloaded(" in row["signature"])["generated_cpp"] = "ambiguous"
        after.write_text(json.dumps(report))
        with self.assertRaisesRegex(ValueError, "Conflicting scene accessors"):
            audit.compare_reports(before, after)

    def test_partial_camera_wrappers(self):
        for setter, state in (("not_observed", "wrapper_gap"), ("ambiguous", "wrapper_gap"),
                              ("no_il_body", "wrapper_gap"), ("unknown_il", "inconclusive"),
                              ("runtime_invoke_marker", "inconclusive"), ("unknown", "inconclusive")):
            pairs = audit.callback_pairs({audit.PRE_RENDER_GET: "static_field_marker", audit.PRE_RENDER_SET: setter})
            self.assertEqual(pairs["onPreRender"]["state"], state, setter)
            self.assertEqual(pairs["sceneUnloaded"]["state"], "unavailable")

    def test_offline_cli(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            wrapper = build_managed(root / "wrapper", "UnityEngine.CoreModule", "1.0.0.0", "1.0", SOURCE)
            original, staged = root / "Original", root / "Prepared"
            for folder in (original, staged):
                write(folder / "Sample.exe", native())
                write(folder / "UnityPlayer.dll", native(exports=["UnityMain"], version=(2019, 4, 31, 23231), dll=True))
                write(folder / "GameAssembly.dll", native(exports=["il2cpp_domain_get", "il2cpp_runtime_invoke"], dll=True))
                write(folder / "Sample_Data/il2cpp_data/Metadata/global-metadata.dat", metadata_fixture())
            core = staged / "BepInEx/interop/UnityEngine.CoreModule.dll"
            write(core, wrapper.read_bytes())
            cpp = (original / "Sample_BackUpThisFolder_ButDontShipItWithYourGame/il2cppOutput"
                   / "UnityEngine.CoreModule.cpp")
            write(cpp, (definition("UnityEngine.Camera::Render()", "Camera_Render_mFA", "  return;") +
                        definition("UnityEngine.Camera::FireOnPreRender(UnityEngine.Camera)",
                                   "Camera_FireOnPreRender_mAB",
                                   "  ptr->get_onPreRender_1();\n  CameraCallback_Invoke_mAA();")).encode())

            def run(*args, ok=True, capture=False):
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
                if capture:
                    return result.stdout
                return facts

            def snapshot():
                return {p: p.read_bytes() for folder in (original, staged) for p in folder.rglob("*") if p.is_file()}

            before = snapshot()
            without = run()
            detailed = run("--declarations")
            inventory = detailed.pop("declarations")
            self.assertEqual(detailed, without)
            self.assertEqual(inventory["state"], "inspected")
            self.assertEqual(inventory["on_pre_render_field"], "name_observed")
            callback = inventory["camera_callback"]
            self.assertEqual(callback["invoke"]["state"], "declaration_match")
            self.assertEqual(callback["field_type"], "unknown")
            self.assertEqual(callback["getter_wrapper"], "throwing_stub")
            self.assertEqual(callback["setter_wrapper"], "not_observed")
            self.assertEqual(callback["generated_dispatch"], "not_supplied")
            retained = run("--player", original, "--declarations")["declarations"]
            self.assertEqual(retained["camera_callback"], dict(callback, generated_dispatch="callback_dispatch_marker"))
            self.assertEqual(retained["callback_delivery"], "unknown")
            self.assertEqual(inventory["stripping"], "unknown")
            self.assertEqual(len(inventory["methods"]), 21)
            rows = {m["signature"].split("::")[1].split("(")[0]: m for m in inventory["methods"]}
            self.assertEqual(rows["Render"]["state"], "declaration_match")
            self.assertEqual(rows["get_main"]["visibility"], "public")
            self.assertEqual(rows["FireOnPreRender"]["visibility"], "private")
            self.assertEqual(rows["get_onPreRender"]["state"], "field_projection")
            self.assertEqual(rows["add_sceneUnloaded"]["state"], "shape_only")
            player_module = staged / "UnityPlayer.dll"
            approved = player_module.read_bytes()
            try:
                write(player_module, native(exports=["UnityMain"], version=(2019, 4, 31, 1), dll=True))
                self.assertEqual(run("--declarations")["declarations"]["state"], "unsupported_layout")
            finally:
                write(player_module, approved)
            wrapped = run(capture=True)
            core.unlink()
            try:
                self.compare_snapshots(root, run(capture=True), wrapped)
                no_wrapper = run("--declarations")
                self.assertEqual(no_wrapper["declarations"], dict(inventory, camera_callback=dict(
                    callback, getter_wrapper="unknown", setter_wrapper="unknown")))
                self.assertTrue(all(m["body"] == "unknown" for m in no_wrapper["interop_methods"]))
            finally:
                write(core, wrapper.read_bytes())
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
            # Reuse the parseable positive control with the 2018 native version.
            # Version 24 and matching hashes alone must never select the 2019 layout.
            for version, reason, metadata in [
                    (None, "player_version_unknown", metadata_fixture()),
                    ((2018, 4, 24, 47605), "unsupported_unity_version", metadata_fixture()),
                    ((2020, 3, 12, 45766), "unsupported_unity_version", struct.pack("<II", 0xfab11baf, 27))]:
                for folder in (original, staged):
                    write(folder / "UnityPlayer.dll", native(exports=["UnityMain"], version=version, dll=True))
                    write(folder / "Sample_Data/il2cpp_data/Metadata/global-metadata.dat", metadata)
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
                if version:
                    # Neither version is qualified by the readable wrapper.
                    combined = run("--player", original, "--declarations")
                    unqualified = combined.pop("declarations")
                    self.assertEqual(combined, skipped)
                    self.assertEqual(unqualified, dict(
                        state="unsupported_layout", metadata_sha256=hashlib.sha256(metadata).hexdigest(),
                        stripping="unknown", bodies="unknown", callability="unknown",
                        callback_delivery="unknown"))
                    self.assertTrue(any(row["body"] == "throwing_stub" for row in combined["interop_methods"]))
                self.assertEqual(before, snapshot())
            core.unlink()
            self.assertEqual(run("--declarations")["declarations"]["state"], "unsupported_layout")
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
