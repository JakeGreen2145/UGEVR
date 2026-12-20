"""Exercise refusal and build evidence paths with inert files only."""
import tempfile
import hashlib
import unittest
from pathlib import Path
from unittest.mock import patch

import probe
import replay
import json


@patch("probe.subprocess.run")
class Evidence(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        self.editor = self.root / "Unity.exe"

    def test_missing_module(self, launch):
        with self.assertRaisesRegex(SystemExit, "Missing IL2CPP variation"):
            probe.build(self.root, self.editor)
        launch.assert_not_called()

    def test_verified_buffer_survives_path_replacement(self, launch):
        for name, raw in (("player.log", b"original"), ("build.json", b'{"original":true}')):
            path = self.root / name
            path.write_bytes(raw)
            expected = hashlib.sha256(raw).hexdigest()
            read = Path.read_bytes

            def replace(item):
                data = read(item)
                item.write_bytes(b"replacement")
                return data

            with patch.object(Path, "read_bytes", replace):
                self.assertEqual(replay.bound_bytes(path, expected, "changed"), raw)
            with self.assertRaisesRegex(SystemExit, "changed"):
                replay.bound_bytes(path, expected, "changed")
        launch.assert_not_called()

    def test_changed_player(self, launch):
        data = self.root / "Data"
        plugin = "Plugins/x86_64/" + probe.PLUGIN
        for path in (data / "PlaybackEngines/windowsstandalonesupport/Variations"
                     / "win64_nondevelopment_il2cpp/UnityPlayer.dll",
                     data / "il2cpp/build/deploy/net471/il2cpp.exe",
                     self.root / "Assets" / plugin, self.root / "editor.log"):
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(b"inert")
        probe.save(self.root / "inputs.json", dict(assets=probe.inventory(self.root / "Assets"), revision=probe.REVISION))
        player = self.root / "Player"
        for name in (probe.EXE, "UnityPlayer.dll", "GameAssembly.dll", "Il2CppCamera_Data/" + plugin,
                     "Il2CppCamera_Data/il2cpp_data/Metadata/global-metadata.dat"):
            path = player / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(b"inert")
        probe.build(self.root, self.editor)
        launch.assert_called_once()
        launch.reset_mock()
        before = probe.digest(self.root / "build.json")

        def replace_manifest(command, **kwargs):
            Path(command[-1]).write_text("untrusted")
            (self.root / "build.json").write_text("{}")
            return probe.subprocess.CompletedProcess(command, 0)

        manifest = (self.root / "build.json").read_bytes()
        launch.side_effect = replace_manifest
        with self.assertRaisesRegex(SystemExit, "Changed build manifest"):
            probe.run(self.root)
        receipt = next(self.root.glob("run-*/run.json"))
        self.assertEqual(json.loads(receipt.read_text())["build"], before)
        with self.assertRaisesRegex(SystemExit, "Changed build.json"):
            replay.replay(receipt.parent)
        (self.root / "build.json").write_bytes(manifest)
        launch.reset_mock()
        (player / "GameAssembly.dll").write_bytes(b"changed")
        with self.assertRaisesRegex(SystemExit, "Changed player"):
            probe.run(self.root)
        launch.assert_not_called()


class CallbackEvidence(unittest.TestCase):
    def setUp(self):
        source = {
            "Update": (" Snapshot_tAA L_9 = CameraScenario_Read_mAA(__this, NULL);\n" * 8 +
                       " StartupCamera_Disable_mAA(NULL);\n StartupCamera_Disable_mAA(NULL);\n"
                       """ bool L_65 = StartupCamera_Read_mAA((Snapshot_tAA *)(&V_4), NULL);
 if (L_65) { goto IL_0300; }
 }
IL_02ee:
 {
 IL2CPP_RUNTIME_CLASS_INIT(StartupCamera);
 int32_t L_66 = fields->get_Size_4();
 int32_t L_67 = StartupCamera_UgevrCameraV1_mAA(2, L_66, (Snapshot_tAA *)(&V_4), NULL);
 G_B26_0 = ((((int32_t)L_67) == ((int32_t)2))? 1 : 0);
 goto IL_0301;
 }
IL_0300:
 { G_B26_0 = 0; }
IL_0301:
 {
 CameraScenario_Require_mAA((bool)G_B26_0, drain);"""),
            "Boot": " StartupCamera_StartOwner_mAA(NULL);",
            "Report": " Debug_Log_mAA(message);",
            "Require": " if (!condition) fail();",
            "ScenarioRead": """ bool L_0 = StartupCamera_Read_mAA((Snapshot_tAA *)(&V_0), NULL);
 CameraScenario_Require_mAA(L_0, missing);
 Snapshot_tAA L_1 = V_0;
 int32_t L_2 = L_1.get_sequence_0();
 int32_t L_3 = __this->get_sequence_7();
 V_1 = ((int32_t)il2cpp_codegen_add((int32_t)L_3, (int32_t)1));
 int32_t L_4 = V_1;
 __this->set_sequence_7(L_4);
 int32_t L_5 = V_1;
 CameraScenario_Require_mAA((bool)((((int32_t)L_2) == ((int32_t)L_5))? 1 : 0), sequence);
 Debug_Log_mAA(message);""",
            "StartOwner": " int32_t L_7 = StartupCamera_UgevrCameraV1_mAA(0, size, sample);\n self->set_running_1((bool)1);",
            "Capture": " camera = Camera_get_main_mAA(NULL);",
            "LateUpdate": " sample = StartupCamera_Capture_mAA(__this, NULL);\n int32_t L_6 = StartupCamera_UgevrCameraV1_mAA(1, size, sample);",
            "Read": " int32_t L_9 = StartupCamera_UgevrCameraV1_mAA(2, size, sample);",
            "Disable": " Behaviour_set_enabled_mAA(L_0, (bool)0, NULL);\n Object_Destroy_mAA(root);",
            "OnDisable": (" __this->set_running_2((bool)0);\n owner->set_instance_3(NULL);\n"
                          """ __this->set_retained_4(NULL);
 int32_t L_2 = StartupCamera_UgevrCameraV1_mAA(3, size, sample);
 int32_t L_3 = L_2;
 RuntimeObject * L_4 = Box(Status_tAA_il2cpp_TypeInfo_var, &L_3);
 String_t* L_5 = String_Concat_mAA(prefix, L_4, NULL);
 StartupCamera_Report_mAA(L_5, NULL);"""),
            "UgevrCameraV1": (' il2cppPInvokeFunc = il2cpp_codegen_resolve_pinvoke<PInvokeFunc>('
                              'IL2CPP_NATIVE_STRING("UgevrCamera"), "UgevrCameraV1", IL2CPP_CALL_C, flags);\n'
                              ' int32_t returnValue = il2cppPInvokeFunc(___op0, ___size1, ___value2);'),
        }
        self.cpp = ""
        for name, body in source.items():
            signature = replay.METHODS[name]
            result = {"Read": "bool", "Capture": "Snapshot_tAA", "UgevrCameraV1": "int32_t"}.get(name, "void")
            if name == "ScenarioRead":
                result = "Snapshot_tAA"
            owner = "CameraScenario" if name in ("Update", "ScenarioRead", "Require") else "StartupCamera"
            method = "Read" if name == "ScenarioRead" else name
            self.cpp += (f"// {signature}\nIL2CPP_EXTERN_C IL2CPP_METHOD_ATTR {result} {owner}_{method}_mAA ()"
                         "\n{\n" + body + "\n}\n")
        self.trace = [probe.PREFIX + item for item in probe.EXPECTED]
        self.trace[2:2] = [f"UGEVR_SAMPLE {n} 1 42 1 0 0" for n in range(1, 9)]
        logger = "\nUnityEngine.Logger:Log(LogType, Object)\nUnityEngine.Debug:Log(Object)\n"
        stacks = ["Ugevr.Il2Cpp.StartupCamera:StartOwner()", "Ugevr.Il2Cpp.StartupCamera:LateUpdate()"]
        stacks += ["CameraScenario:Read()\nCameraScenario:Update()"] * 8
        stacks += ["Ugevr.Il2Cpp.StartupCamera:OnDisable()\nUgevr.Il2Cpp.StartupCamera:Disable()\nCameraScenario:Update()",
                   "CameraScenario:Update()"]
        self.trace = [event + logger + stack + "\n " for event, stack in zip(self.trace, stacks, strict=True)]

    def test_sample_attribution(self):
        trace = "\r\n".join(self.trace)
        result = replay.adapter_trace(trace)
        self.assertEqual(result["sequences"], list(range(1, 9)))
        self.assertEqual(result["pre_render_delivery"], "unknown")
        for before, after in (("StartupCamera:LateUpdate()", "StartupCamera:OnPreRender()"),
                              ("CameraScenario:Read()", "CameraScenario:Other()"),
                              ("CameraScenario:Update()", "CameraScenario:Update()\nOther:Callback()"),
                              ("CameraScenario:Read()\nCameraScenario:Update()", ""),
                              ("StartupCamera:OnDisable()", "StartupCamera:Disable()")):
            with self.subTest(before=before), self.assertRaisesRegex(SystemExit, "stack"):
                replay.adapter_trace(trace.replace(before, after, 1))

    def test_disconnected_sample_reader(self):
        for before, after in (("= CameraScenario_Read_mAA", "= CameraScenario_Read_mBB"),
                              ("= StartupCamera_Read_mAA", "= StartupCamera_Read_mBB"),
                              ("Require_mAA(L_0,", "Require_mAA(L_1,"),
                              ("L_1 = V_0;", "L_1 = V_3;"),
                              ("L_3, (int32_t)1", "L_3, (int32_t)2"),
                              ("L_2) ==", "L_3) =="), ("Debug_Log_mAA", "Other_mAA"),
                              (" Snapshot_tAA L_9", " StartupCamera_Disable_mAA(NULL);\n Snapshot_tAA L_9")):
            with self.subTest(before=before), self.assertRaises(SystemExit):
                replay.adapter_markers(self.cpp.replace(before, after, 1))

    def test_missing_or_disconnected_method(self):
        replay.adapter_markers(self.cpp)
        for before, after in (("::OnDisable()", "::OnDisable(int)"), ("::LateUpdate()", "::Unused()"),
                              ("StartOwner_mAA(NULL)", "StartOwner_mBB(NULL)"),
                              ("L_67) ==", "L_68) =="), ("== ((int32_t)2)", "== ((int32_t)0)"),
                              ("StartupCamera_Disable_mAA(NULL);", "Other_Disable_mAA(NULL);"),
                              ("_mAA(1, size", "_mAA(2, size"), ("_mAA(3, size", "_mAA(1, size"),
                              ("set_retained_4(NULL)", "set_retained_4(old)"),
                              ("(bool)0", "(bool)1"), ("UgevrCameraV1\"", "Other\""),
                              ("int32_t L_2 =", "// int32_t L_2 =")):
            with self.subTest(before=before), self.assertRaises(SystemExit):
                replay.adapter_markers(self.cpp.replace(before, after))
        with self.assertRaisesRegex(SystemExit, "ambiguous"):
            replay.adapter_markers(self.cpp * 2)

    def test_disconnected_teardown(self):
        for before, after in (("L_3 = L_2;", "L_3 = 0;"),
                              ("Report_mAA(L_5,", "Report_mAA(L_4,"),
                              ("if (L_65)", "if (!L_65)"),
                              ("goto IL_0300;", "goto IL_0301;"),
                              ("L_66, (Snapshot_tAA *)(&V_4)", "L_66, (Snapshot_tAA *)(&V_5)"),
                              ("? 1 : 0);\n goto", "? 0 : 1);\n goto"),
                              ("G_B26_0 = 0;", "G_B26_0 = 1;"),
                              ("(bool)G_B26_0, drain", "(bool)1, drain"),
                              (" StartupCamera_Disable_mAA(NULL);", " StartupCamera_Disable_mAA(NULL);\n" * 2),
                              (" int32_t L_2 = StartupCamera_UgevrCameraV1_mAA(3, size, sample);",
                               " int32_t L_2 = StartupCamera_UgevrCameraV1_mAA(3, size, sample);\n" * 2)):
            with self.subTest(before=before), self.assertRaises(SystemExit):
                replay.adapter_markers(self.cpp.replace(before, after, 1))

    def test_late_or_early_sample(self):
        replay.adapter_trace("\n".join(self.trace))
        for i, j in ((1, 2), (9, 10), (10, 11)):
            bad = self.trace.copy()
            bad[i], bad[j] = bad[j], bad[i]
            with self.assertRaisesRegex(SystemExit, "order"):
                replay.adapter_trace("\n".join(bad))

    def test_build_binding(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)

            def put(name, data):
                path = root / name
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_text(data, encoding="utf8")
                return probe.digest(path)

            link = ('<linker><assembly fullname="Assembly-CSharp">'
                    '<type fullname="Ugevr.Il2Cpp.StartupCamera" preserve="all"/>'
                    '<type fullname="Ugevr.Il2Cpp.Snapshot" preserve="all"/></assembly></linker>')
            settings = "\n  stripEngineCode: 1\n  managedStrippingLevel:\n    Standalone: 1\n"
            build = dict(settings={"ProjectSettings.asset": put("ProjectSettings/ProjectSettings.asset", settings)},
                         assets={"link.xml": put("Assets/link.xml", link)},
                         editor_log=put("editor.log", "Invoking UnityLinker -x=" + root.as_posix() + "/Assets/link.xml "),
                         player={replay.SOURCE: put("Player/" + replay.SOURCE, self.cpp),
                                 replay.MANAGED: put("Player/" + replay.MANAGED, "fixture")})
            trace = "\n".join(self.trace)
            core = replay.BACKUP + "il2cppOutput/UnityEngine.CoreModule.cpp"
            build["player"][core] = put("Player/" + core, "// no pre-render definition")
            result = replay.adapter_evidence(root, build, trace)
            self.assertEqual(result["generated_pre_render"], "not_observed")
            self.assertEqual(result["runtime"]["pre_render_delivery"], "unknown")
            put("Player/" + core, "// changed")
            with self.assertRaisesRegex(SystemExit, "changed"):
                replay.adapter_evidence(root, build, trace)
            put("Player/" + core, "// no pre-render definition")
            put("Player/" + replay.SOURCE, self.cpp + "\n")
            with self.assertRaisesRegex(SystemExit, "changed"):
                replay.adapter_evidence(root, build, trace)
            build["assets"]["link.xml"] = put("Assets/link.xml", link.replace("StartupCamera", "Other"))
            with self.assertRaisesRegex(SystemExit, "linker declarations"):
                replay.adapter_evidence(root, build, trace)
            del build["player"][replay.MANAGED]
            with self.assertRaisesRegex(SystemExit, "Missing retained"):
                replay.adapter_evidence(root, build, trace)


if __name__ == "__main__":
    unittest.main()
