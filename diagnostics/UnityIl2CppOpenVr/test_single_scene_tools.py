"""Offline checks for the portable single-Scene gates and scoped capture cleanup."""
import ctypes as c
import os
from pathlib import Path
from types import SimpleNamespace
import sys
import tempfile
import time
import unittest
from unittest.mock import Mock, patch

sys.path.insert(0, str(Path(__file__).resolve().parent))
import scene_capture
import scene_job
import single_scene
from diagnostics.Unity6OpenVRFixture.verify_association import IL2CPP_PAYLOAD


class SceneProfileTest(unittest.TestCase):
    def test_inventory_reader_layout_before_runtime_access(self):
        scope = Path("X:/private") / ("openvr-" + "a0" * 16)

        def packet(base):
            return dict(scope=str(base), settings=str(base / "config/steamvr.vrsettings"),
                        logDirectory=str(base / "logs"), externalDriverDirectories=["X:/hmd/driver"])

        valid = packet(scope)
        self.assertEqual(single_scene.inventory_paths(valid), (
            scope / "config", scope / "logs/vrserver.txt", Path("X:/hmd/driver/bin/win64/driver_unityvrtest.dll")))
        invalid = [packet(scope.with_name(name)) for name in (
            "openvr-mono-scene-41748f56-r2", "openvr-integrated-a5cdfc5d", scope.name.upper(),
            scope.name[:-1], scope.name + "0", "openvr-" + "g"*32)]
        invalid.extend([dict(valid, settings=str(scope / "other/steamvr.vrsettings")),
                        dict(valid, settings=valid["settings"].upper()),
                        dict(valid, logDirectory="X:/other/logs"),
                        dict(valid, externalDriverDirectories=["X:/hmd/other"])])
        for item in invalid:
            with self.subTest(item=item), patch.object(single_scene, "check_space"), patch.object(
                    single_scene, "exact_x") as access, self.assertRaisesRegex(RuntimeError, "private openvr"):
                single_scene.static_inputs(item, fresh=True)
            access.assert_not_called()


    def check_profile(self, profile):
        exe, graphics, flag, bridge = single_scene.SCENE_PROFILES[profile]
        runtime = Path("X:/runtime")
        player = Path("X:/project/Player") / exe
        audit = Path("X:/audit")
        nonce = "1" * 32
        app_key = "system.generated." + exe.lower()
        api = player.parent / "Il2CppOpenVr_Data/Plugins/x86_64/openvr_api.dll"
        launch = dict(sceneProfile=profile, appKey=app_key, nonce=nonce,
                      playerArgv=[str(player), graphics, "-screen-fullscreen", "0", "-screen-width", "640",
                                  "-screen-height", "480", "-logFile", str(audit / "player.log"),
                                  flag, "-ugevr-openvr-nonce", nonce])
        manifest = {bridge: "a" * 64}
        if profile == "il2cpp-d3d11":
            manifest[api.relative_to(player.parent).as_posix()] = "a" * 64
        else:
            api = runtime / "bin/win64/openvr_api.dll"
            launch["runtimeApi"] = dict(path=str(api), sha256="a" * 64)
        packet = dict(fixtureExecutableName=exe, fixtureAppKey=app_key, checkedCore={
            "client": dict(path=str(runtime / "bin/vrclient_x64.dll"), sha256="a" * 64)})
        if profile in single_scene.D3D12_SCENE_PROFILES:
            packet["proposedSceneApi"] = launch["runtimeApi"]
        association = dict(observer=dict(path="X:/stage/ObserverHandoff.exe", sha256="a" * 64),
                           adapterLuid="0" * 15 + "1", controllerSha256="a" * 64, handoffSha256="a" * 64,
                           projection="X:/stage/projection.json", projectionSha256="a" * 64)
        il2cpp = profile in single_scene.IL2CPP_D3D12_PROFILES
        pipeline = single_scene.SRP_PROFILES.get(profile)
        inputs = dict(offlineObserver=association["observer"], scriptingBackend="IL2CPP" if il2cpp else "Mono",
                      pipeline=pipeline or "Built-in",
                      executeMethod=single_scene.D3D12_BUILD_METHODS.get(profile))
        if il2cpp or pipeline:
            launch.update(association=association, buildInputs="X:/project/build-inputs.json",
                          buildInputsSha256="a" * 64)
        if il2cpp:
            manifest.update(dict.fromkeys(IL2CPP_PAYLOAD, "a" * 64))
        projection = dict(width=32, height=32, formats={}, projected={})

        def read_pin(path, _):
            return inputs if path.name == "build-inputs.json" else projection

        with patch.object(single_scene, "exact_x", side_effect=Path), patch.object(
                single_scene, "file_sha", return_value="a" * 64), patch.object(
                single_scene, "read_pin", side_effect=read_pin):
            scene, modules = single_scene.validate_scene(packet, runtime, launch, player, audit, manifest)
            self.assertEqual(scene["playerArgv"], launch["playerArgv"])
            self.assertEqual(modules["openvr_api.dll"][0], api)
            wrong = dict(launch, appKey="system.generated.unrelated.exe")
            with self.assertRaisesRegex(RuntimeError, "AppKey"):
                single_scene.validate_scene(packet, runtime, wrong, player, audit, manifest)
            with self.assertRaisesRegex(RuntimeError, "literal argv"):
                sibling = dict(launch, playerArgv=[*launch["playerArgv"], "-ugevr-background"])
                single_scene.validate_scene(packet, runtime, sibling, player, audit, manifest)
            if profile in single_scene.D3D12_SCENE_PROFILES:
                with self.assertRaisesRegex(RuntimeError, "absolute approved"):
                    single_scene.validate_scene(packet, runtime, launch, player, audit,
                                                dict(manifest, **{"rogue/openvr_api.dll": "a" * 64}))
            if pipeline:
                self.assertEqual(scene["association"]["projection"], projection)
                inputs["pipeline"] = "HDRP" if pipeline == "URP" else "URP"
                with self.assertRaisesRegex(RuntimeError, "stage pipeline changed"):
                    single_scene.validate_scene(packet, runtime, launch, player, audit, manifest)
                inputs["pipeline"] = pipeline
                inputs["executeMethod"] = "BuildFixture.Build"
                with self.assertRaisesRegex(RuntimeError, "explicit AOT stage or SRP stage"):
                    single_scene.validate_scene(packet, runtime, launch, player, audit, manifest)
                inputs["executeMethod"] = single_scene.D3D12_BUILD_METHODS[profile]
            if pipeline == "URP":
                replacement = dict(path="X:/reseal/ObserverHandoff.exe", sha256="a" * 64)
                rebound = dict(launch, association=dict(association, observer=replacement))
                with self.assertRaisesRegex(RuntimeError, "original observer pin"):
                    single_scene.validate_scene(packet, runtime, rebound, player, audit, manifest)
                rebound["association"]["buildObserver"] = association["observer"]
                bound, _ = single_scene.validate_scene(packet, runtime, rebound, player, audit, manifest)
                self.assertEqual(bound["association"]["exe"], Path(replacement["path"]))
            if il2cpp:
                self.assertEqual(modules["gameassembly.dll"], (player.parent / IL2CPP_PAYLOAD[0], "a" * 64))
                self.assertEqual(scene["association"]["projection"], projection)
                for name in IL2CPP_PAYLOAD:
                    missing = {key: digest for key, digest in manifest.items() if key != name}
                    with self.subTest(missing=name), self.assertRaisesRegex(RuntimeError, "sealed AOT payload"):
                        single_scene.validate_scene(packet, runtime, launch, player, audit, missing)
                unauthenticated = {k: v for k, v in launch.items() if k != "association"}
                with self.assertRaisesRegex(RuntimeError, "independent association"):
                    single_scene.validate_scene(packet, runtime, unauthenticated, player, audit, manifest)
                with self.assertRaisesRegex(RuntimeError, "Mono Scene profile"):
                    single_scene.validate_scene(packet, runtime, dict(launch, sceneProfile="mono-d3d12"),
                                                player, audit, manifest)
                inputs["executeMethod"] = "BuildFixture.Build"
                with self.assertRaisesRegex(RuntimeError, "explicit AOT stage"):
                    single_scene.validate_scene(packet, runtime, launch, player, audit, manifest)

    def test_d3d11_and_d3d12_keep_different_loaders(self):
        self.check_profile("il2cpp-d3d11")
        self.check_profile("mono-d3d12")
        self.check_profile("il2cpp-d3d12")
        self.check_profile("mono-d3d12-urp")
        self.check_profile("il2cpp-d3d12-urp")
        self.check_profile("mono-d3d12-hdrp")
        self.check_profile("il2cpp-d3d12-hdrp")


class BuildBindingTest(unittest.TestCase):
    def test_observer_rebind_rejects_wrong_original_and_changed_binaries(self):
        original = dict(path="X:/stage/ObserverHandoff.exe", sha256="a" * 64)
        replacement = dict(path="X:/reseal/ObserverHandoff.exe", sha256="b" * 64)
        association = dict(buildObserver=original, observer=replacement)
        inputs = dict(offlineObserver=original)
        for profile, binding, changed, message in (
            ("il2cpp-d3d12", association, None, "original URP build observer"),
            ("il2cpp-d3d12-urp", dict(association, buildObserver=replacement), None, "original URP build observer"),
            ("mono-d3d12-urp", association, original, "Original URP build observer changed"),
            ("il2cpp-d3d12-urp", association, replacement, "Approved observer executable changed"),
        ):
            digests = {Path(pin["path"]): "c" * 64 if pin == changed else pin["sha256"]
                       for pin in (original, replacement)}
            with self.subTest(profile=profile, message=message), patch.object(
                    single_scene, "exact_x", side_effect=Path), patch.object(
                    single_scene, "file_sha", side_effect=digests.__getitem__), self.assertRaisesRegex(
                    RuntimeError, message):
                single_scene.validate_observer(profile, binding, inputs)

    def test_mono_editor_cwd_supplies_project_and_audit_holds_editor_log(self):
        project = Path("X:/stage")
        log = Path("X:/stage-audit/editor.log")
        player = project / "Player/D3D12OpenVRFixture.exe"
        editor = dict(cwd=str(project), argv=["Unity.exe", "-logFile", str(log)],
                      rootSeconds=1800, drainSeconds=630)
        packet = dict(editor=editor, source="source")
        launch = dict(buildInputs=str(project / "build-inputs.json"), editorLog=str(log))
        package = dict(source="source", inputs="a" * 64, editorLog="a" * 64)
        job = dict(schema="ugevr.job_phase_receipt.v1", argv=editor["argv"], cwd=str(project),
                   root_image="Unity.exe", timeout_seconds=1800, drain_grace_seconds=630,
                   exit_code=0, root_pid=1, root_in_private_job=True, drained_cleanly=True,
                   clean_pass=True, timed_out=False, terminated_on_timeout=False, terminated_stragglers=False,
                   job_final=dict(active=0, total=2, terminated=0, pids=[]),
                   started_at="2026-01-01T00:00:00+00:00", finished_at="2026-01-01T00:00:01+00:00")
        with patch.object(single_scene, "file_sha", return_value="a" * 64), \
                patch.object(single_scene, "exact_x", side_effect=Path):
            single_scene.validate_build(launch, packet, job, package, player)
            with self.assertRaisesRegex(RuntimeError, "approved build-only"):
                single_scene.validate_build(dict(launch, editorLog="X:/unbound.log"), packet, job, package, player)
            with self.assertRaisesRegex(RuntimeError, "natural completion"):
                single_scene.validate_build(launch, packet, dict(job, clean_pass=False), package, player)
            with self.assertRaisesRegex(RuntimeError, "natural completion"):
                conflicting = dict(packet, editor=dict(editor, naturalDrainSeconds=1))
                single_scene.validate_build(launch, conflicting, job, package, player)
            aot = dict(launch, sceneProfile="il2cpp-d3d12")
            with self.assertRaisesRegex(RuntimeError, "Null batch mode"):
                single_scene.validate_build(aot, packet, job, package, player)
            argv = [editor["argv"][0], "-batchmode", "-nographics", "-executeMethod",
                    "BuildFixture.BuildIl2Cpp", *editor["argv"][1:]]
            single_scene.validate_build(aot, dict(packet, editor=dict(editor, argv=argv)),
                                        dict(job, argv=argv), package, player)


class CapturePolicyTest(unittest.TestCase):
    def test_scope_names_are_route_specific(self):
        scene_capture.accepted_names("il2cpp-d3d11", {"1-4-L.bmp-submitted.bmp": {}})
        scene_capture.accepted_names("mono-d3d12", {"left.rgba": {}})
        for profile, name in (("il2cpp-d3d11", "../1-4-L.bmp"),
                              ("mono-d3d12", "scene.json"), ("mono-d3d12", "1-4-L.bmp")):
            with self.subTest(profile=profile, name=name), self.assertRaises(RuntimeError):
                scene_capture.accepted_names(profile, {name: {}})

    def test_rejects_changed_capture_map_before_deletion(self):
        disposition = {"eyes": {"left.rgba": {"sha256": "a" * 64}}}
        forged = {"dispositionSha256": "b" * 64, "eyes": {"left.rgba": {"sha256": "c" * 64}}}
        with patch.object(scene_capture, "original_inputs"), patch.object(scene_capture, "read_original_log"), \
                patch.object(scene_capture, "read_pin", return_value=forged), \
                patch.object(scene_capture, "capture_identity") as identify:
            with self.assertRaisesRegex(RuntimeError, "capture identities"):
                scene_capture.cleanup(Path("X:/audit"), disposition, "b" * 64, "d" * 64, verify_removed=False)
            identify.assert_not_called()

    def test_d3d12_same_client_requires_both_original_tags_and_submits(self):
        scene = dict(generation=1, frame=17, revision=1, present=10, width=6, height=4, pid=9,
                     priorPresent=8, afterCopies=10, afterRead=10, openingQpc=1, closingQpc=2,
                     qpcFrequency=1000, processCreated=123, leftFormat=28, rightFormat=87,
                     independentAssociation=False, consumerRetired=False)
        player = {"root_pid": 9, "root_created_filetime": 123}
        nonce = "0" * 32
        prefix = f"UGEVR_D3D12_SCENE submit nonce={nonce} generation=1 frame="
        log = "\n".join([f"{prefix}{frame} revision=1 status=Submitted transfer=Complete left=0 right=0"
                         for frame in (16, 17)] +
                        ["UGEVR_D3D12_FIXTURE SCENE_MIRROR_CAPTURED same-client only; consumer retirement unverified"])
        with tempfile.TemporaryDirectory() as folder:
            directory = Path(folder)
            raw = {}
            for eye, name in enumerate(("left.rgba", "right.rgba")):
                payload = bytearray(96)
                for band in range(3):
                    offset = (12 + 2 * band + 1) * 4
                    pixel = (1, 255, 19 - band, 255) if eye else (255, 1, 17 + band, 255)
                    payload[offset:offset + 4] = bytes(pixel)
                (directory / name).write_bytes(payload)
                raw[name] = scene_capture.capture_identity(directory / name)
            capture = scene_capture.scene_diagnostic(scene, log, player, raw, directory, nonce)
            self.assertTrue(capture["sameClientDiagnosticOnly"])
            with self.assertRaisesRegex(RuntimeError, "did not complete"):
                scene_capture.scene_diagnostic(scene, "UGEVR_D3D12_FIXTURE SCENE_SUBMIT_ONLY mirror refused",
                                               player, raw, directory, nonce)
            with self.assertRaisesRegex(RuntimeError, "complete same-client"):
                scene_capture.scene_diagnostic(dict(scene, priorPresent=0), log, player, raw, directory, nonce)
            with self.assertRaisesRegex(RuntimeError, "warmup"):
                scene_capture.scene_diagnostic(scene, log.split("\n", 1)[1], player, raw, directory, nonce)
            left = directory / "left.rgba"
            left.write_bytes(bytes(96))
            raw[left.name] = scene_capture.capture_identity(left)
            with self.assertRaisesRegex(RuntimeError, "marker band"):
                scene_capture.scene_diagnostic(scene, log, player, raw, directory, nonce)

    def test_hold_waits_for_durable_terminal_evidence(self):
        win = SimpleNamespace(accounting=lambda _: {"active": 0, "pids": []})
        writes = []

        def save(path, _):
            writes.append(path.name)
            if path.name.startswith("refusal-reconciled") and writes.count(path.name) == 1:
                raise OSError("temporary evidence sink failure")

        with patch.object(single_scene, "write_atomic_json", side_effect=save), \
                patch.object(single_scene.time, "sleep"), \
                patch.object(single_scene.shutil, "disk_usage", return_value=SimpleNamespace(free=100 << 30)), \
                patch.object(Path, "open", side_effect=OSError("telemetry unavailable")):
            single_scene.hold_owned_jobs(Path("X:/audit"), RuntimeError("refusal"), [("player", win, 1)])
        self.assertEqual(writes.count("refusal-reconciled-player.json"), 2)


@unittest.skipUnless(os.name == "nt", "requires Windows Toolhelp")
class ProcessSnapshotTest(unittest.TestCase):
    def test_snapshot_contains_current_process(self):
        self.assertIn((Path(sys.executable).name.lower(), os.getpid()), scene_job.process_snapshot())

    def test_invalid_snapshot_refuses_runtime_inventory(self):
        def fail_snapshot(*_):
            c.set_last_error(5)  # ERROR_ACCESS_DENIED
            return c.c_void_p(-1).value

        kernel = Mock()
        kernel.CreateToolhelp32Snapshot.side_effect = fail_snapshot
        with patch.object(scene_job.c, "WinDLL", return_value=kernel):
            with self.assertRaises(OSError) as failure:
                single_scene.runtime_processes()
        self.assertEqual(failure.exception.winerror, 5)
        kernel.CreateToolhelp32Snapshot.assert_called_once_with(2, 0)
        kernel.Process32FirstW.assert_not_called()
        kernel.CloseHandle.assert_not_called()

    def test_mid_enumeration_failure_discards_partial_inventory(self):
        def fail_next(*_):
            c.set_last_error(5)
            return 0

        kernel = Mock()
        kernel.CreateToolhelp32Snapshot.return_value = 42
        kernel.Process32FirstW.return_value = 1
        kernel.Process32NextW.side_effect = fail_next
        with patch.object(scene_job.c, "WinDLL", return_value=kernel):
            with self.assertRaises(OSError) as failure:
                single_scene.runtime_processes()
        self.assertEqual(failure.exception.winerror, 5)
        kernel.CloseHandle.assert_called_once_with(42)


class AtomicJobTest(unittest.TestCase):
    def test_scene_module_ack_requires_original_live_job_member(self):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "module-observed.txt"
            win = SimpleNamespace(WaitForSingleObject=lambda *_: 0,
                                  is_in_job=lambda *_: True, query_creation_filetime=lambda _: 456)
            args = (win, 1, 2, path, "a" * 32, 123, 456)
            self.assertFalse(single_scene.acknowledge_scene_modules(*args))
            self.assertFalse(path.exists())

            win.WaitForSingleObject = lambda *_: 258
            win.is_in_job = lambda *_: False
            with self.assertRaisesRegex(RuntimeError, "Scene identity changed"):
                single_scene.acknowledge_scene_modules(*args)
            self.assertFalse(path.exists())

            win.is_in_job = lambda *_: True
            win.query_creation_filetime = lambda _: 457
            with self.assertRaisesRegex(RuntimeError, "Scene identity changed"):
                single_scene.acknowledge_scene_modules(*args)
            self.assertFalse(path.exists())

            win.query_creation_filetime = lambda _: 456
            self.assertTrue(single_scene.acknowledge_scene_modules(*args))
            original = ("a" * 32 + " 123 456\n").encode("ascii")
            self.assertEqual(path.read_bytes(), original)
            with self.assertRaises(FileExistsError):
                single_scene.acknowledge_scene_modules(*args)
            self.assertEqual(path.read_bytes(), original)

    def test_inert_child_has_original_identity_and_naturally_drains(self):
        win = single_scene.Win32JobRunner()
        job = win.create_job()
        handle = None
        try:
            handle, pid = win.launch(job, [sys.executable, "-B", "-c", "import time; time.sleep(.5)"],
                                     Path(tempfile.gettempdir()))
            self.assertGreater(pid, 0)
            self.assertTrue(win.is_in_job(handle, job))
            self.assertEqual(Path(win.query_image(handle)), Path(sys.executable))
            self.assertTrue(win.query_creation_utc(handle))
            self.assertEqual(win.WaitForSingleObject(handle, 10000), 0)
            deadline = time.monotonic() + 5
            while win.accounting(job)["active"] and time.monotonic() < deadline:
                time.sleep(.05)
            final = win.accounting(job)
            self.assertEqual((final["active"], final["terminated"], final["pids"]), (0, 0, []))
        finally:
            if handle:
                win.CloseHandle(handle)
            win.CloseHandle(job)


if __name__ == "__main__":
    unittest.main()
