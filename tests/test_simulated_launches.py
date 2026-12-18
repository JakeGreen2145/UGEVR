"""Exercise the launch audit with disposable records, without SteamVR."""
import hashlib
import json
from pathlib import Path
import sys
import tempfile
import unittest
from zipfile import ZipFile

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from diagnostics.verify_simulated_launches import verify
from diagnostics.verify_simulated_gameplay import audit_timeline, client_budget, exception_context, frame_breakdown, history_summary, stationary_timing, sweep_timing, unity_exceptions, verdict


class GameplayLogs(unittest.TestCase):
    def test_cloud_guard_log_preserves_exception_and_requires_shutdown(self):
        from diagnostics.verify_simulated_gameplay import outer_cloud_guard
        begin = "OUTER_CLOUD_GUARD installed sha256=0ef96f7ff2c37ff95012bb881c760c28e0fa2f60731945c61b7cc6b30deace87"
        skip = "OUTER_CLOUD_GUARD skipped destroyed detached cloud"
        end = "OUTER_CLOUD_GUARD removed"
        self.assertIsNone(outer_cloud_guard("ordinary log"))
        self.assertEqual(outer_cloud_guard(begin+"\n"+end)["destroyed_cloud_skips"], 0)
        log = "\n".join([begin, skip, "NullReferenceException", end])
        self.assertEqual(outer_cloud_guard(log)["destroyed_cloud_skips"], 1)
        self.assertEqual(unity_exceptions(log), ["NullReferenceException"])
        for invalid in ([skip], [begin, skip], [end, begin], [begin, begin, end], [begin[:-1], end]):
            with self.assertRaises(ValueError):
                outer_cloud_guard("\n".join(invalid))

    def test_cleanup_after_exception_stays_within_camera_interval(self):
        log = "\n".join(["[Info] CAMERA selected=PlayerCamera depth=0", "NullReferenceException",
                         "Exception: second fault", "LOCATOR: References Cleared", "LOCATOR: References Cleared",
                         "NullReferenceException", "[Info] CAMERA selected=Camera depth=0", "LOCATOR: References Cleared"])
        events = exception_context(log)
        self.assertEqual([e["references_cleared_line"] for e in events], [None, None, 5])
        self.assertEqual([e["next_references_cleared_line"] for e in events], [4, 4, None])

    def test_scene_exception_preserves_order_and_excludes_paths(self):
        log = "\r\n".join(["[Info] CAMERA selected=PlayerCamera depth=0", "LOCATOR: References Cleared ",
                           "NullReferenceException", "  at (wrapper managed-to-native) UnityEngine.Component.get_gameObject(Component)",
                           "  at QuantumMoon.OnDisable () in private-path:1", "", "[Info] CAMERA selected=Camera depth=0",
                           "Exception: another fault"])
        first, second = exception_context(log)
        self.assertEqual(first["line"], 3)
        self.assertEqual(first["stack"], ["UnityEngine.Component.get_gameObject", "QuantumMoon.OnDisable"])
        self.assertEqual(first["previous_camera"]["name"], "PlayerCamera")
        self.assertEqual(first["references_cleared_line"], 2)
        self.assertEqual(first["next_camera"], dict(name="Camera", line=7))
        self.assertIsNone(second["references_cleared_line"])
        self.assertIsNone(second["next_camera"])
        self.assertEqual(second["stack"], [])


    def test_timeline_requires_matching_publication_and_order(self):
        with tempfile.TemporaryDirectory() as tmp:
            folder = Path(tmp)
            row = dict(run="abc", pid=42)
            self.assertIsNone(audit_timeline(folder, row))
            identity = dict(run_id="abc", process_id=42)
            status = dict(identity, timeline_total=130, timeline_written=130, timeline_dropped=2,
                          timeline_write_failures=1)
            (folder / "injector-status.yaml").write_text(json.dumps(status))
            with self.assertRaisesRegex(ValueError, "missing"):
                audit_timeline(folder, row)
            events = [dict(sequence=i, ticks=i, kind="camera", value="9", generation=1, frame=i,
                           submitted_pairs=i, revision=2) for i in range(3, 131)]
            events[-1].update(kind="exception", value="other")
            snapshot = dict(identity, schema_version=1, capacity=128, clock="stopwatch", ticks_per_second=1000,
                            total=130, dropped=2, write_failures=1, events=events)
            path = folder / "injector-timeline.yaml"
            path.write_text(json.dumps(snapshot))
            result = audit_timeline(folder, row)
            self.assertEqual(result["exceptions"], [dict(category="other", sequence=130, frame=130,
                             generation=1, submitted_pairs=130, revision=2, elapsed_ms=130,
                             preceding_retained_cameras=127)])
            for invalid in [dict(pid=43), dict(run="stale")]:
                with self.assertRaisesRegex(ValueError, "identity"):
                    audit_timeline(folder, dict(row, **invalid))
            for invalid in [dict(total=131), dict(dropped=1), dict(events=events[:-1]),
                            dict(events=list(reversed(events))), dict(write_failures=2)]:
                path.write_text(json.dumps(dict(snapshot, **invalid)))
                with self.assertRaises(ValueError):
                    audit_timeline(folder, row)

    def test_gameplay_and_timing_failures_are_independent(self):
        good = dict(strict_placement_passed=True, unhandled_exception=False, unity_exceptions=[], timing_passed=True)
        self.assertTrue(verdict([good], True)["passed"])
        self.assertIsNone(verdict([good], False)["timing_passed"])
        self.assertEqual(verdict([good, dict(good, timing_passed=False)], True),
                         dict(gameplay_passed=True, timing_passed=False, passed=False))
        for failure in [dict(strict_placement_passed=False), dict(unhandled_exception=True),
                        dict(timeline=dict(exceptions=[dict(category="other")])),
                        dict(unity_exceptions=["Error"]), dict(extension_failures=["depth"])]:
            self.assertEqual(verdict([good, dict(good, **failure)], True),
                             dict(gameplay_passed=False, timing_passed=True, passed=False))

    def test_compositor_samples_require_distinct_frames_and_receiver(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            frames = list(range(10, 17))
            for i, case in enumerate(("x", "y", "z", "yaw", "pitch", "roll", "reset")):
                folder = root / case
                folder.mkdir()
                (folder / "current-frame.txt").write_text(str(frames[i]))
                timing = dict(m_nFrameIndex=100+i, m_flTotalRenderGpuMs=10+i,
                              m_flClientFrameIntervalMs=20+i)
                sample = dict(focusProcess=23, lastRenderer=23, timingValid=True, timing=timing)
                path = folder / "runtime.json"
                path.write_text(json.dumps(sample))
            report = sweep_timing(root, frames, 23)
            self.assertEqual((report["median_gpu_ms"], report["median_client_interval_ms"]), (13, 23))
            with self.assertRaisesRegex(ValueError, "mismatch"):
                sweep_timing(root, frames[:-1], 23)
            path.write_text(json.dumps({**sample, "timing": {**timing, "m_flClientFrameIntervalMs": 0}}))
            incomplete = sweep_timing(root, frames, 23)
            self.assertFalse(incomplete["passed"] or incomplete["samples"]["reset"]["usable"])
            self.assertEqual(incomplete["usable_count"], 6)
            self.assertEqual(incomplete["median_client_interval_ms"], 22.5)
            for invalid in (dict(lastRenderer=42), dict(focusProcess=42), dict(timingValid=False),
                            dict(timing={**timing, "m_nFrameIndex": 100}),
                            dict(timing={**timing, "m_flTotalRenderGpuMs": float("nan")})):
                path.write_text(json.dumps({**sample, **invalid}))
                with self.assertRaisesRegex(ValueError, "timing"):
                    sweep_timing(root, frames, 23)

    def test_timing_event_offsets_and_compositor_only_records(self):
        frame = dict(m_nFrameIndex=7, m_flClientFrameIntervalMs=20, m_flSystemTimeInSeconds=88,
                     m_flWaitGetPosesCalledMs=-3, m_flNewPosesReadyMs=-1, m_flNewFrameReadyMs=15,
                     m_flSubmitFrameMs=0.03, m_nReprojectionFlags=2)
        zero = dict(frame, m_nFrameIndex=8, m_flClientFrameIntervalMs=0, m_flNewFrameReadyMs=0)
        reversed_events = dict(frame, m_nFrameIndex=9, m_flNewFrameReadyMs=-2)
        early = dict(frame, m_nFrameIndex=10, m_flNewPosesReadyMs=-7)
        report = frame_breakdown({7: frame, 8: zero, 9: reversed_events, 10: early})
        self.assertEqual(report["zero_interval_records"], [zero])
        self.assertEqual(report["events"], dict(usable=2, incomplete_indices=[8, 9], poses_ready_before_call=1,
                         median_ready_minus_call_ms=-1, median_call_to_second_submit_ms=18,
                         median_submit_call_ms=0.03, max_submit_call_ms=0.03,
                         call_to_second_submit_p95_ms=18, call_to_second_submit_over_budget=2,
                         after_both_p95_ms=17.9, after_both_over_budget=2))
        for invalid in (dict(m_nReprojectionFlags=True), dict(m_flSubmitFrameMs=-1),
                        dict(m_flNewFrameReadyMs=float("nan")), dict(m_flSystemTimeInSeconds=None)):
            with self.assertRaisesRegex(ValueError, "event timing"):
                frame_breakdown({7: {**frame, **invalid}})

    def test_client_budget_excludes_invalid_intervals(self):
        def budget(*times):
            return client_budget({i: dict(m_flClientFrameIntervalMs=t) for i, t in enumerate(times)})
        self.assertIsNone(budget(0)["p95_ms"])
        self.assertEqual(budget(8)["p95_ms"], 8)
        result = budget(20, 0, 1000 / 90, 10, 40)
        self.assertEqual((result["within_budget"], result["over_budget"]), (2, 2))
        self.assertAlmostEqual(result["p95_ms"], 37)

    def test_timing_history_keeps_original_zero_and_deduplicates_overlaps(self):
        def frame(i, ms=20):
            return dict(m_nFrameIndex=i, m_flClientFrameIntervalMs=ms, m_flTotalRenderGpuMs=18,
                        m_nNumFramePresents=1, m_nNumDroppedFrames=0, m_nNumMisPresented=0,
                        m_flPreSubmitGpuMs=10, m_flPostSubmitGpuMs=7, m_flCompositorRenderGpuMs=1)
        probes = [dict(timing=frame(5, 0), timingHistory=[frame(4), frame(5, 0)]),
                  dict(timing=frame(7), timingHistory=[frame(5, 0), frame(6), frame(7)]),
                  dict(timing=frame(9), timingHistory=[frame(5), frame(6), frame(7, 0), frame(9)])]
        report = history_summary(probes)
        self.assertEqual((report["revisited_frames"], report["missing_frames"]), (3, 1))
        self.assertEqual(report["zero_intervals"], [7])
        self.assertEqual(report["client_90hz"], dict(budget_ms=1000/90, within_budget=0, over_budget=2, p95_ms=20))
        self.assertEqual(report["comparisons"][0], dict(initial=frame(5, 0), later=frame(5)))
        self.assertFalse(report["passed"])
        probes[-1]["timingHistory"].insert(-1, frame(8))
        contiguous = history_summary(probes)
        self.assertTrue(contiguous["complete"])
        self.assertFalse(contiguous["passed"])
        probes[-1]["timingHistory"][2] = frame(7)
        self.assertTrue(history_summary(probes)["passed"])
        probes[-1]["timingHistory"].append(frame(9))
        with self.assertRaisesRegex(ValueError, "Unordered"):
            history_summary(probes)
        del probes[-1]["timingHistory"]
        with self.assertRaisesRegex(ValueError, "Incomplete"):
            history_summary(probes)

    def test_stationary_timing_is_optional_but_must_be_complete_and_still(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            self.assertEqual(stationary_timing(root, 23), {})
            for offset, label in ((0, "camp"), (15, "platform")):
                path = root / f"timing-{label}.json"
                records = [dict(valid=True, focusProcess=23, lastRenderer=23, timingValid=True,
                                serial="unityvr-diagnostic-simulated-hmd-001", transform=list(range(12)),
                                timing=dict(m_nFrameIndex=offset+i, m_flTotalRenderGpuMs=15+i,
                                            m_flClientFrameIntervalMs=20+i)) for i in range(15)]
                path.write_text(json.dumps(records))
            self.assertEqual(stationary_timing(root, 23)["platform"]["median_gpu_ms"], 22)
            with self.assertRaisesRegex(ValueError, "unexpected timing"):
                stationary_timing(root, 23, firewatch=True)
            for src, dst in (("camp", "continue"), ("platform", "walk")):
                (root / f"timing-{src}.json").rename(root / f"timing-{dst}.json")
            self.assertEqual(set(stationary_timing(root, 23, firewatch=True)), {"continue", "walk"})
            with self.assertRaisesRegex(ValueError, "Missing stationary history"):
                stationary_timing(root, 23, firewatch=True, require_history=True)
            for src, dst in (("continue", "camp"), ("walk", "platform")):
                (root / f"timing-{src}.json").rename(root / f"timing-{dst}.json")
            records[-1]["transform"][3] = 0
            path.write_text(json.dumps(records))
            with self.assertRaisesRegex(ValueError, "motion"):
                stationary_timing(root, 23)
            path.write_text(json.dumps(records[:-1]))
            with self.assertRaisesRegex(ValueError, "Incomplete"):
                stationary_timing(root, 23)

    def test_unity_exception_after_input_cleanup(self):
        log = ("cleanup=owned_device_and_layout_removed\nLOCATOR: References Cleared\n"
               "NullReferenceException: Object reference not set\n  at InteractZone.OnExit\n"
               "  UnityEngine.MissingReferenceException: lost object\n")
        self.assertEqual(unity_exceptions(log), ["NullReferenceException", "UnityEngine.MissingReferenceException"])
        bare = "NullReferenceException\r\n  at QuantumMoon.OnDisable ()\r\n  UnityEngine.MissingReferenceException  \n"
        self.assertEqual(unity_exceptions(bare), ["NullReferenceException", "UnityEngine.MissingReferenceException"])
        self.assertEqual(unity_exceptions("ExceptionCount=0\nException cleared\n"), [])
        self.assertEqual(unity_exceptions("status=active failureStage=none\ncaught Exception: detail"), [])


class LaunchAudit(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        root = Path(directory.name)
        self.archive = root / "test.zip"
        with ZipFile(self.archive, "w") as bundle:
            bundle.writestr("payload/plugin.dll", b"plugin")
        self.folders = [root / str(i) for i in range(6)]
        for i, folder in enumerate(self.folders):
            folder.mkdir()
            game = "A" if i < 3 else "B"
            active = dict(run_id=str(i), process_id=str(i+1), process_start_utc_ticks=str(i+10),
                          executable=f"C:/{game}/game{game}.exe", executable_sha256=game,
                          owned_process="true", last_error="", state="active", injector_status="fresh",
                          runtime="openvr", runtime_ready="true", engine_ready="true", process_alive="true",
                          injector_error="", initialization_error="", requested_render_scale="1",
                          render_scale="1", requested_render_preset="test", render_preset="test",
                          unity_version="2019", rendering_active="true", submitted_pairs="1",
                          acknowledged_revision="0")
            off = dict(active, rendering_active="false", operation_result="acknowledged",
                       submitted_pairs="4", acknowledged_revision="1")
            on = dict(off, acknowledged_revision="2")
            stop = dict(active, state="stopped", process_alive="false", exit_code="0",
                        cleanup_complete="true", deployment_restored="true", disable_result="acknowledged")
            probe = dict(serial="unityvr-diagnostic-simulated-hmd-001", valid=True, connected=True,
                         canRender=True, lastRenderer=i+1, focusProcess=i+1)
            entry = dict(relative_path="plugin.dll", deployed_sha256=hashlib.sha256(b"plugin").hexdigest(),
                         owned=True, restore_state="restored")
            deployment = dict(deployment_id=str(i), state="restored", game_root=f"C:/{game}", files=[entry])
            records = {"receipt.yaml": active, "disabled.txt": off, "enabled.txt": on,
                       "resumed.txt": dict(on, rendering_active="true", submitted_pairs="5"),
                       "stop.txt": stop, "deployment-receipt.yaml": deployment,
                       "probe-2.json": probe, "probe-3.json": probe}
            for name, record in records.items():
                (folder / name).write_text(json.dumps(record))

    def test_coverage(self):
        self.assertEqual(len(verify(self.archive, self.folders)["sessions"]), 6)
        for folders in (self.folders[:3], self.folders[:5], self.folders + self.folders[:1]):
            with self.assertRaises(ValueError):
                verify(self.archive, folders)

    def test_game_preset_is_acknowledged_and_counted_separately(self):
        for i, folder in enumerate(self.folders[:3]):
            for name in ("receipt.yaml", "disabled.txt", "enabled.txt", "resumed.txt", "stop.txt"):
                path = folder / name
                record = json.loads(path.read_text())
                record["requested_game_preset"] = "firewatch-v1"
                if name != "stop.txt":
                    record.update(game_preset="firewatch-v1", profile_game_id="steam:383870",
                                  Tracking_UnitsPerMeter="1.25", requested_Tracking_UnitsPerMeter="1.25",
                                  Tracking_RetainGamePitchAndRoll="true", requested_Tracking_RetainGamePitchAndRoll="true",
                                  Tracking_UnitsPerMeter_source="firewatch-v1",
                                  Tracking_RetainGamePitchAndRoll_source="firewatch-v1")
                path.write_text(json.dumps(record))
            if i < 2:
                with self.assertRaisesRegex(ValueError, "three distinct"):
                    verify(self.archive, self.folders)
        self.assertEqual(verify(self.archive, self.folders)["sessions"][0]["game_preset"], "firewatch-v1")
        path = self.folders[1] / "resumed.txt"
        record = json.loads(path.read_text())
        for change in (dict(Tracking_UnitsPerMeter_source="personal"), dict(profile_game_id="steam:753640")):
            path.write_text(json.dumps(dict(record, **change)))
            with self.assertRaisesRegex(ValueError, "tracking source"):
                verify(self.archive, self.folders)
        del record["game_preset"]
        path.write_text(json.dumps(record))
        with self.assertRaisesRegex(ValueError, "acknowledgement"):
            verify(self.archive, self.folders)

    def test_inconsistent_records(self):
        for name, change in [
            ("probe-2.json", dict(focusProcess=99)),
            ("disabled.txt", dict(process_id="55")),
            ("enabled.txt", dict(submitted_pairs="2")),
            ("resumed.txt", dict(submitted_pairs="4")),
            ("stop.txt", dict(deployment_restored="false")),
            ("deployment-receipt.yaml", dict(files=[])),
        ]:
            with self.subTest(name=name, change=change):
                path = self.folders[0] / name
                original = path.read_text()
                path.write_text(json.dumps(dict(json.loads(original), **change)))
                try:
                    with self.assertRaises(ValueError):
                        verify(self.archive, self.folders)
                finally:
                    path.write_text(original)

    def test_game_preset_with_layered_tracking_and_scale(self):
        for folder in self.folders[:3]:
            for name in ("receipt.yaml", "disabled.txt", "enabled.txt", "resumed.txt", "stop.txt"):
                path = folder / name
                record = json.loads(path.read_text())
                record.update(requested_game_preset="outer-wilds-v1", game_preset="outer-wilds-v1",
                              profile_game_id="steam:753640", profile_global_revision="0",
                              profile_personal_revision="2", render_scale_source="personal",
                              requested_Tracking_UnitsPerMeter="1", Tracking_UnitsPerMeter="1",
                              Tracking_UnitsPerMeter_source="personal",
                              requested_Tracking_RetainGamePitchAndRoll="true",
                              Tracking_RetainGamePitchAndRoll="true",
                              Tracking_RetainGamePitchAndRoll_source="outer-wilds-v1")
                path.write_text(json.dumps(record))
        verify(self.archive, self.folders)
        path = self.folders[0] / "resumed.txt"
        record = json.loads(path.read_text())
        for change in (dict(profile_global_revision="-1"), dict(profile_personal_revision="3"),
                       dict(profile_game_id="steam:383870"), dict(Tracking_UnitsPerMeter_source="built_in"),
                       dict(render_scale_source="session"), dict(requested_render_scale="0.75")):
            with self.subTest(change=change), self.assertRaises(ValueError):
                path.write_text(json.dumps(dict(record, **change)))
                verify(self.archive, self.folders)

    def test_profile_survives_resume(self):
        profile = dict(profile_game_id="steam:753640", requested_Tracking_UnitsPerMeter="0.1",
                       Tracking_UnitsPerMeter="0.100000001", Tracking_UnitsPerMeter_source="personal",
                       requested_Tracking_RetainGamePitchAndRoll="true",
                       Tracking_RetainGamePitchAndRoll="true", Tracking_RetainGamePitchAndRoll_source="session")
        for name in ("receipt.yaml", "disabled.txt", "enabled.txt", "resumed.txt"):
            path = self.folders[0] / name
            record = dict(json.loads(path.read_text()), **profile)
            path.write_text(json.dumps(record))
        result = verify(self.archive, self.folders)
        self.assertEqual(result["sessions"][0]["tracking"]["game_id"], "steam:753640")
        for change in (dict(Tracking_UnitsPerMeter="1"), dict(Tracking_RetainGamePitchAndRoll="false"),
                       dict(Tracking_UnitsPerMeter_source="global"), dict(profile_game_id="steam:383870"),
                       dict(Tracking_UnitsPerMeter=None)):
            with self.subTest(change=change), self.assertRaises(ValueError):
                path.write_text(json.dumps(dict(record, **change)))
                verify(self.archive, self.folders)

    def test_live_tracking_survives_resume(self):
        for name, ack in (("receipt.yaml", 0), ("disabled.txt", 4), ("enabled.txt", 5), ("resumed.txt", 5)):
            path = self.folders[0] / name
            record = dict(json.loads(path.read_text()), profile_game_id="steam:753640",
                          acknowledged_revision=str(ack))
            for key, value in (("Tracking_UnitsPerMeter", "1"), ("Tracking_RetainGamePitchAndRoll", "false")):
                record[key] = record["requested_" + key] = value
                record[key + "_source"] = "personal"
            if ack:
                record.update(tracking_revision="3", live_Tracking_UnitsPerMeter="0.625",
                              live_Tracking_RetainGamePitchAndRoll="true")
            path.write_text(json.dumps(record))
        self.assertEqual(verify(self.archive, self.folders)["sessions"][0]["live_tracking"],
                         dict(revision=3, units=.625, retain_tilt=True))
        for change in (dict(tracking_revision="6"), dict(tracking_revision="2"),
                       dict(live_Tracking_UnitsPerMeter="NaN"), dict(live_Tracking_UnitsPerMeter="1"),
                       dict(live_Tracking_RetainGamePitchAndRoll="false")):
            with self.subTest(change=change), self.assertRaises(ValueError):
                path.write_text(json.dumps(dict(record, **change)))
                verify(self.archive, self.folders)

    def test_camera_switch_and_resume(self):
        for name in ("receipt.yaml", "disabled.txt", "enabled.txt", "resumed.txt"):
            path = self.folders[0] / name
            record = dict(json.loads(path.read_text()), requested_Tracking_CameraSlot="1",
                          requested_Tracking_CameraPreset1="0,50,0", requested_Tracking_CameraPreset2="0,0,10",
                          requested_Tracking_CameraPreset3="-20,40,30", requested_camera_offset="1:0,50,0",
                          camera_shortcut_count="0" if name == "receipt.yaml" else "3",
                          camera_offset="1:0,50,0" if name == "receipt.yaml" else "3:-20,40,30")
            path.write_text(json.dumps(record))
        self.assertEqual(verify(self.archive, self.folders)["sessions"][0]["resumed_camera"], "3:-20,40,30")
        for change in (dict(camera_shortcut_count="0"), dict(camera_shortcut_count=None),
                       dict(camera_offset="0:0,0,0"), dict(camera_offset="3:0,0,0"),
                       dict(requested_Tracking_CameraPreset2="1,1,1"), dict(requested_Tracking_CameraSlot="4")):
            with self.subTest(change=change), self.assertRaises(ValueError):
                path.write_text(json.dumps(dict(record, **change)))
                verify(self.archive, self.folders)

    def test_wrong_build(self):
        with ZipFile(self.archive, "w") as bundle:
            bundle.writestr("payload/plugin.dll", b"other")
        with self.assertRaisesRegex(ValueError, "payload differs"):
            verify(self.archive, self.folders)


if __name__ == "__main__":
    unittest.main()
