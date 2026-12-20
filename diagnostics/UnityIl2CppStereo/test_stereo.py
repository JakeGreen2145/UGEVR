import json
import os
import sys
import tempfile
from pathlib import Path
import unittest
import stereo

LEGACY = """UGEVR_IL2CPP startup=windows_x64_2019.4.31f1 native=callable late_attach=no render=no unload=no
AOT_STEREO marker=Unlit/Color supported=yes
AOT_STEREO bound=d3d11 pipeline=builtin
UGEVR_IL2CPP wrappers=camera_main,object_equality,world_pose aot=observed callback=LateUpdate
AOT_STEREO scheduler=IssuePluginEventAndData,ExecuteCommandBuffer
AOT_STEREO pair=1 generation=1 frame=2 time=11111111 restored=yes
AOT_STEREO pair=2 generation=1 frame=3 time=22222222 restored=yes
AOT_STEREO pair=3 generation=1 frame=4 time=33333333 restored=yes
AOT_STEREO pair=4 generation=1 frame=5 time=44444444 restored=yes
AOT_STEREO pair=5 generation=1 frame=6 time=55555555 restored=yes
AOT_STEREO pair=6 generation=1 frame=7 time=66666666 restored=yes
AOT_STEREO pair=7 generation=1 frame=8 time=77777777 restored=yes
AOT_STEREO pair=8 generation=1 frame=9 time=88888888 restored=yes
AOT_STEREO cleanup phase=Drained tick=10 failedCall=none loaderError=0 failure=-2147483648 restart=None reason=0 outcome=Skipped finished=10 color=0 space=0 session=0 instance=0
AOT_STEREO submitted=8 valid=8 time=88888888 error=0
UGEVR_IL2CPP cleanup=Ok
AOT_STEREO restored=yes stopped=yes passes=23
"""


SWITCH = "AOT_STEREO replacement=2 stale=refused retired=restored"
TRACE = LEGACY.replace("AOT_STEREO pair=5", SWITCH + "\nAOT_STEREO pair=5")
for pair in range(1, 9):
    stamp = "time=" + str(pair * 11111111) + " restored=yes"
    TRACE = TRACE.replace(stamp, stamp.replace(" restored", " camera=" + ("1" if pair <= 4 else "2") + " restored"))


UNLOAD = "AOT_STEREO scene=unloaded camera=absent old=invalid"
RESUME = "AOT_STEREO scene=loaded camera=2 late=refused"
CLOSED = "AOT_STEREO scene=drained late=refused"
SCENE = TRACE.replace(SWITCH, UNLOAD + "\n" + RESUME).replace("AOT_STEREO submitted=", CLOSED + "\nAOT_STEREO submitted=")
STEADY = LEGACY.replace(" restored=yes", " camera=1 restored=yes", 8)
OBSERVATIONS = """AOT_STEREO prerender=filtered camera=48 frame=7 witness=1 observed=1 accepted=0
AOT_STEREO prerender=accepted camera=-15 frame=7 witness=1 observed=1 accepted=1
AOT_STEREO prerender=unsubscribed
AOT_STEREO prerender=silent camera=-15 frame=8 witness=1 observed=0 accepted=0
AOT_STEREO prerender=silent camera=-15 frame=9 witness=1 observed=0 accepted=0
"""
PRE_RENDER = STEADY.replace("AOT_STEREO scheduler=", OBSERVATIONS + "AOT_STEREO scheduler=")
LOCAL = STEADY[:STEADY.index("AOT_STEREO pair=2")] + """AOT_STEREO local=changed generation=2 frame=4 stale=refused
AOT_STEREO pair=2 generation=2 frame=4 time=33333333 camera=1 restored=yes
AOT_STEREO pair=3 generation=2 frame=5 time=44444444 camera=1 restored=yes
AOT_STEREO pair=4 generation=2 frame=6 time=55555555 camera=1 restored=yes
AOT_STEREO pair=5 generation=2 frame=7 time=66666666 camera=1 restored=yes
AOT_STEREO pair=6 generation=2 frame=8 time=77777777 camera=1 restored=yes
AOT_STEREO pair=7 generation=2 frame=9 time=88888888 camera=1 restored=yes
AOT_STEREO pair=8 generation=2 frame=10 time=99999999 camera=1 restored=yes
AOT_STEREO cleanup phase=Drained tick=11 failedCall=none loaderError=0 failure=-2147483648 restart=None reason=0 outcome=Skipped finished=11 color=0 space=0 session=0 instance=0
AOT_STEREO local=drained events=1 empty=1
AOT_STEREO submitted=8 valid=8 time=99999999 error=0
UGEVR_IL2CPP cleanup=Ok
AOT_STEREO restored=yes stopped=yes passes=12
"""


class StereoChecks(unittest.TestCase):
    def test_pre_render_proof(self):
        result = stereo.verify(PRE_RENDER, stereo.PRE_RENDER)
        self.assertEqual(result["pre_render"], dict(target=-15, distractor=48, frame=7, silent_frames=[8, 9]))
        rows = OBSERVATIONS.splitlines(keepends=True)
        for old, new in (("camera=48", "camera=-15"), ("camera=48", "camera=0"),
                         ("camera=48", "camera=2147483648"), ("frame=7", "frame=6"),
                         ("frame=9", "frame=8"), ("frame=9", "frame=10"),
                         ("camera=-15 frame=9", "camera=48 frame=9"),
                         ("accepted=0", "accepted=1"), ("observed=1", "observed=0"),
                         ("accepted=1", "accepted=0"), ("observed=0", "observed=1"),
                         ("frame=8 witness=1", "frame=8 witness=0"),
                         (rows[2], ""), (rows[1], rows[1] * 2), (rows[3], ""),
                         (rows[2] + rows[3], rows[3] + rows[2]),
                         ("passes=23", "passes=13"), ("instance=0", "instance=1"), ("valid=8", "valid=0")):
            with self.subTest(old=old, new=new), self.assertRaises(SystemExit):
                stereo.verify(PRE_RENDER.replace(old, new, 1), stereo.PRE_RENDER)

    def test_scene_unload(self):
        self.assertTrue(stereo.verify(SCENE, stereo.SCENE)["scene_change"])
        for before, after in [(UNLOAD, ""), (RESUME, ""), (CLOSED, ""), ("old=invalid", "old=valid"),
                              ("late=refused", "late=accepted"), ("camera=2 restored", "camera=1 restored"),
                              ("camera=absent", "camera=present"), ("passes=23", "passes=11"),
                              (UNLOAD, RESUME), ("tick=10", "tick=9")]:
            with self.subTest(before=before), self.assertRaises(SystemExit):
                stereo.verify(SCENE.replace(before, after, 1), stereo.SCENE)

    def test_local_boundary(self):
        self.assertEqual(stereo.verify(LOCAL, stereo.LOCAL)["tick"], 11)
        for before, after in [
                ("pair=2 generation=2", "pair=2 generation=1"), ("time=33333333", "time=22222222"),
                ("frame=4 time", "frame=3 time"), ("camera=1", "camera=2"),
                ("stale=refused", "stale=accepted"), ("restored=yes", "restored=no"),
                ("events=1", "events=2"), ("empty=1", "empty=0"), ("valid=8", "valid=7"),
                ("tick=11", "tick=10"), ("finished=11", "finished=10"), ("Skipped", "Submitted"),
                ("session=0", "session=-1"), ("passes=12", "passes=11")]:
            with self.subTest(before=before), self.assertRaises(SystemExit):
                stereo.verify(LOCAL.replace(before, after, 1), stereo.LOCAL)

    def test_distinct_scenarios(self):
        traces = {stereo.SCENE: SCENE, stereo.LOCAL: LOCAL, stereo.STEADY: STEADY, stereo.SCENARIO: TRACE, None: LEGACY}
        traces[stereo.PRE_RENDER] = PRE_RENDER
        for mode, trace in traces.items():
            self.assertEqual(stereo.verify(trace, mode)["local_change"], mode == stereo.LOCAL)
            for other in traces:
                if other != mode:
                    with self.subTest(mode=mode, other=other), self.assertRaises(SystemExit):
                        stereo.verify(trace, other)

    def test_replacement(self):
        self.assertFalse(stereo.verify(LEGACY, scenario=None)["replacement"])
        self.assertTrue(stereo.verify(TRACE)["replacement"])
        for bad in (LEGACY, TRACE.replace(SWITCH, ""), TRACE.replace(SWITCH, SWITCH + "\n" + SWITCH),
                    TRACE.replace("camera=2", "camera=1", 1), TRACE.replace("camera=1", "camera=2", 1),
                    TRACE.replace("stale=refused", "stale=accepted"), TRACE.replace("retired=restored", "retired=lost")):
            with self.assertRaises(SystemExit):
                stereo.verify(bad)
        with self.assertRaises(SystemExit):
            stereo.verify(TRACE, scenario=None)

    def test_receipts(self):
        self.assertEqual(stereo.verify(TRACE)["passes"], 23)
        for old, new in [("pair=2", "pair=1"), ("frame=7", "frame=6"), ("generation=1", "generation=2"),
                         ("restored=yes", "restored=no"), ("valid=8", "valid=7"), ("44444444", "33333333"),
                         ("instance=0", "instance=-1"), ("cleanup=Ok", "cleanup=Error"), ("Skipped", "Submitted"),
                         ("ExecuteCommandBuffer", "missing"), ("passes=23", "passes=361"),
                         ("UGEVR_IL2CPP", "SIMULATED UGEVR_IL2CPP")]:
            with self.subTest(old=old), self.assertRaises(SystemExit):
                stereo.verify(TRACE.replace(old, new, 1))
        for extra in ["NullReferenceException: error", "AOT_STEREO failed=shader", TRACE]:
            with self.assertRaises(SystemExit):
                stereo.verify(TRACE + extra)

    def test_graphics(self):
        args = stereo.editor_command(Path("controlled"), Path("Unity.exe"))
        log = "Direct3D: Launched and connected shader compiler UnityShaderCompiler.exe"
        stereo.check_graphics(args, log)
        for command, text in [(args + ["-nographics"], log), (args, "NullGfxDevice:"),
                              (args, "Direct3D:"), (args, "NullGfxDevice: " + log)]:
            with self.assertRaises(SystemExit):
                stereo.check_graphics(command, text)
        with self.assertRaisesRegex(SystemExit, "unsupported"):
            stereo.verify("WARNING: Shader Unsupported: 'Unlit/Color' - All passes removed\n" + TRACE)

    def test_inspect_without_launch(self):
        for mode, trace, flag in [(stereo.SCENARIO, TRACE, None), (stereo.LOCAL, LOCAL, "-ugevrLocalChange"),
                                  (stereo.SCENE, SCENE, "-ugevrSceneChange"),
                                  (stereo.PRE_RENDER, PRE_RENDER, "-ugevrPreRender"),
                                  (stereo.STEADY, STEADY, "-ugevrSteady")]:
            with self.subTest(mode=mode):
                self.check_manifest(mode, trace, flag)

    def check_manifest(self, mode, trace, flag):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            player = root / "Player"
            plugin = "Plugins/x86_64/"
            assets = {}
            data = "Il2CppCamera_Data/"
            for name in [stereo.camera.EXE, "UnityPlayer.dll", "GameAssembly.dll",
                         data + "il2cpp_data/Metadata/global-metadata.dat",
                         *(data + plugin + dll for dll in stereo.PLUGINS)]:
                path = player / name
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_text(name)
                if name.startswith(data + plugin):
                    assets[name[len(data):]] = stereo.digest(path)
            stereo.save(root / "camera.json", {})
            stereo.save(root / "module.json", dict(variation={"UnityPlayer.dll": 1},
                                                     backend={"build/deploy/net471/il2cpp.exe": 1}))
            stereo.save(root / "inputs.json", dict(assets=assets, scenario=mode, revision=stereo.camera.REVISION,
                                                    camera=stereo.digest(root / "camera.json")))
            (root / "editor.log").write_text("Direct3D: Launched and connected shader compiler UnityShaderCompiler.exe")
            for name in assets:
                dest = root / "Assets" / name
                dest.parent.mkdir(parents=True, exist_ok=True)
                dest.write_bytes((player / data / name).read_bytes())
            for name in ("StereoMarker.mat", "Stereo.unity"):
                (root / "Assets" / name).write_text(name)
            if mode == stereo.SCENE:
                (root / "Assets/Next.unity").write_text("empty scene")
            stereo.save(root / "build.json", dict(inputs=stereo.digest(root / "inputs.json"),
                        module=stereo.digest(root / "module.json"), assets=stereo.inventory(root / "Assets"),
                        arguments=["-force-d3d11"],
                        editor_log=stereo.digest(root / "editor.log"), player=stereo.inventory(player)))
            if mode == stereo.SCENE:
                manifest = root / "build.json"
                saved_manifest = manifest.read_bytes()
                missing = json.loads(saved_manifest)
                del missing["assets"]["Next.unity"]
                manifest.write_text(json.dumps(missing))
                next_scene = root / "Assets/Next.unity"
                next_scene.unlink()
                with self.assertRaisesRegex(SystemExit, "Missing replacement scene"):
                    stereo.inspect(root)
                next_scene.write_text("empty scene")
                manifest.write_bytes(saved_manifest)
            evidence = root / "run"
            evidence.mkdir()
            log = evidence / "player.log"
            log.write_text(trace)
            stereo.save(evidence / "run.json", dict(build=stereo.inspect(root), exit=0,
                        arguments=stereo.command(root, evidence, mode), log=stereo.digest(log)))
            self.assertEqual(stereo.replay(evidence)["replacement"], mode in (stereo.SCENARIO, stereo.SCENE))
            receipt = evidence / "run.json"
            saved = receipt.read_bytes()
            if flag:
                self.assertEqual(json.loads(saved)["arguments"][-1], flag)
                receipt.write_text(json.dumps(dict(json.loads(saved), arguments=stereo.command(root, evidence))))
                with self.assertRaisesRegex(SystemExit, "Run association mismatch"):
                    stereo.replay(evidence)
            log.write_text(LEGACY)
            receipt.write_text(json.dumps(dict(json.loads(saved), log=stereo.digest(log))))
            with self.assertRaisesRegex(SystemExit, "pre-render" if mode == stereo.PRE_RENDER else "camera=1"):
                stereo.replay(evidence)
            log.write_text(trace)
            receipt.write_bytes(saved)
            with self.assertRaises(FileExistsError):
                stereo.run(root)
            from unittest.mock import patch
            manifest = root / "build.json"
            original = manifest.read_bytes()
            expected = stereo.digest(manifest)
            inventory = stereo.inventory

            def replace_manifest(path):
                manifest.write_bytes(original + b" ")
                return inventory(path)

            with patch.object(stereo, "inventory", replace_manifest):
                self.assertEqual(expected, stereo.inspect(root))
            with self.assertRaisesRegex(SystemExit, "Run association mismatch"):
                stereo.replay(evidence)
            manifest.write_bytes(original)
            marker = root / "Assets/StereoMarker.mat"
            marker.write_text("changed")
            with self.assertRaisesRegex(SystemExit, "Changed scene or material"):
                stereo.replay(evidence)
            marker.write_text(marker.name)
            (player / data / plugin / "UGEVR.OpenXR.dll").write_text("changed")
            with self.assertRaisesRegex(SystemExit, "Changed player"):
                stereo.replay(evidence)


if __name__ == "__main__":
    if sys.argv[1:] == ["--offline"]:
        result = unittest.main(argv=sys.argv[:1], exit=False).result
        if not result.testsRun or not result.wasSuccessful():
            sys.exit(1)
        editor = Path(os.environ["LOCALAPPDATA"]) / "UGEVR/Tools/2019.4.31f1-AOT/Editor/Unity.exe"
        with tempfile.TemporaryDirectory(prefix="stereo-") as folder:
            stereo.prepare(Path(folder), editor)
    else:
        unittest.main()
