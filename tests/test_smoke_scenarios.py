import hashlib
import json
from pathlib import Path
import shutil
import subprocess
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch
from zipfile import ZipFile

import numpy as np
from PIL import Image

from diagnostics.run_smoke import FILES, Smoke, check_deployed_files, hashes, package_identity
from diagnostics.replay_tracking import check as check_tracking_replay
from diagnostics.smoke_scenarios import (check_canvas_contexts, check_input_lifecycle, check_outer_release, check_outer_restart, check_placement,
                                         check_title, check_tracking_pause, firewatch, selected, verify_submissions, pose_wait_metrics,
                                         player_shutdown, verify_shutdown)
from diagnostics.verify_live_tracking import fixture_rotation


class SmokeChecks(unittest.TestCase):
    def test_outer_exit_exception_after_guard_removal_fails_shutdown(self):
        lines = ["OUTER_CLOUD_GUARD installed sha256=0ef96f7ff2c37ff95012bb881c760c28e0fa2f60731945c61b7cc6b30deace87",
                 "OUTER_CLOUD_GUARD removed", "LOCATOR: References Cleared"]
        clean = player_shutdown(lines, "OuterWilds")
        self.assertTrue(verify_shutdown(clean, "OuterWilds")["removed"])
        ordered = [lines[0], "OUTER_CLOUD_GUARD ordered quit disable", *lines[1:]]
        verify_shutdown(player_shutdown(ordered, "OuterWilds"), "OuterWilds", ordered=True)
        for invalid in (lines, ordered + [ordered[1]], [ordered[0], ordered[1], *ordered[1:]],
                        ordered + ["NullReferenceException"], [ordered[0], "OUTER_CLOUD_GUARD quit target unavailable", *lines[1:]]):
            with self.assertRaises(ValueError):
                verify_shutdown(player_shutdown(invalid, "OuterWilds"), "OuterWilds", ordered=True)
        fault = player_shutdown(lines + ["NullReferenceException\n", "  at QuantumMoon.OnDisable ()"], "OuterWilds")
        with self.assertRaisesRegex(ValueError, "NullReferenceException"):
            verify_shutdown(fault, "OuterWilds")
        with self.assertRaisesRegex(ValueError, "Unhandled Exception"):
            verify_shutdown(player_shutdown(["Unhandled Exception: details"], "Firewatch"), "Firewatch")
        for missing in (None, {}, dict(exception=None, cloudGuard=[]), player_shutdown(lines[:1], "OuterWilds")):
            with self.assertRaises(ValueError):
                verify_shutdown(missing, "OuterWilds")

    def test_pose_wait_application_and_cumulative_receipts(self):
        receipt = dict(requested_pose_completion_wait_ms="12", pose_completion_wait_ms="12")
        first = dict(poseCompletionWaitMs=12, poseWaitAttempts=3, poseWaitHits=2, poseWaitTotalMs=5.25,
                     poseRequestFrame=22, gameFrame=22)
        second = first | dict(poseWaitAttempts=4, poseWaitHits=3, poseWaitTotalMs=7, poseRequestFrame=44, gameFrame=45)
        self.assertEqual(pose_wait_metrics(receipt, [first, second])["sameTickPoses"], 1)
        self.assertEqual(pose_wait_metrics({}, [{}]), {})
        with self.assertRaisesRegex(ValueError, "startup"):
            pose_wait_metrics(dict(requested_pose_completion_wait_ms="12"), [first])
        for bad in ({}, second | dict(poseWaitHits=5), second | dict(poseWaitTotalMs=2),
                    second | dict(poseCompletionWaitMs=0)):
            with self.assertRaisesRegex(ValueError, "checkpoint"):
                pose_wait_metrics(receipt, [first, bad])

    def test_package_and_live_payload_identity(self):
        with TemporaryDirectory() as directory:
            package = Path(directory)/"test.package"
            for name in FILES:
                path = package/"payload"/name
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_bytes(name.encode())
            record = dict(game_payload="payload", source_revision="revision", source_dirty=False,
                          files=[dict(path=p.relative_to(package).as_posix(), sha256=h)
                                 for p, h in hashes(package/"payload"/n for n in FILES).items()])
            manifest = package/"distribution.yaml"
            manifest.write_text(json.dumps(record))
            identity, payload = package_identity(package)
            self.assertNotIn("archiveSha256", identity)
            self.assertEqual(len(payload), len(FILES))
            check_deployed_files(package/"payload", payload)
            archive = Path(directory)/"test.package.zip"
            with ZipFile(archive, "w") as bundle:
                for path in package.rglob("*"):
                    if path.is_file():
                        bundle.write(path, path.relative_to(package).as_posix())
            self.assertEqual(package_identity(package)[0]["archiveSha256"], hashes([archive])[archive])
            record["source_revision"] = "different"
            manifest.write_text(json.dumps(record))
            with self.assertRaisesRegex(ValueError, "ZIP"):
                package_identity(package)
            (package/"payload"/FILES[-1]).write_bytes(b"changed")
            with self.assertRaisesRegex(ValueError, "Live deployment"):
                check_deployed_files(package/"payload", payload)
            with self.assertRaisesRegex(ValueError, "manifest"):
                package_identity(package)

    def tracking_evidence(self):
        folder = self.run_case.folder
        identity = dict(run_id="test", process_id=123)
        paused = dict(**identity, rendering_active=False, runtime_ready=True, gameplay_input_state="disabled",
                      acknowledged_revision=0, submitted_pairs=70, last_error="tracking: VR paused")
        probe = dict(valid=True, connected=True, focusProcess=123, serial="unityvr-diagnostic-simulated-hmd-001")
        stopped = dict(kind="input", value="stopped", generation=1, ticks=200, revision=0, submitted_pairs=70)
        disabled = dict(stopped, value="disabled", generation=2, ticks=5205)
        rows = {"tracking-paused.yaml": paused, "tracking-returned.yaml": paused, "tracking-probe.json": probe,
                "injector-timeline.yaml": dict(ticks_per_second=1000, events=[stopped, disabled])}
        rows["tracking-request.txt"] = dict(**identity, injector_status="fresh", operation_result="pending",
            requested_revision=1, acknowledged_revision=0, submitted_pairs=70, gameplay_input_state="stopped")
        (folder/"input-lifecycle.txt").write_text("TRACKING_WAIT revision=1 recenter=position")
        for name in ("disabled", "enabled", "resumed"):
            rows[name+".txt"] = dict(**identity, injector_status="fresh", acknowledged_revision=0 if name == "disabled" else 2,
                                     rendering_active="true" if name == "resumed" else "false",
                                     submitted_pairs=71 if name == "resumed" else 70)
        for name, row in rows.items():
            (folder/name).write_text(json.dumps(row))
        return folder, rows, stopped, disabled

    def test_controller_disable_requires_supersession_drain_and_new_submissions(self):
        folder, rows, stopped, disabled = self.tracking_evidence()
        disabled["ticks"] = 1100
        rows["tracking-request.txt"].update(operation_result="superseded", acknowledged_revision=2,
                                             gameplay_input_state="disabled")
        rows["tracking-paused.yaml"].update(acknowledged_revision=2, last_error="")
        rows["disabled.txt"].update(acknowledged_revision=2, gameplay_input_state="disabled")
        rows["tracking-disable.txt"] = dict(rows["disabled.txt"], operation_result="acknowledged")
        rows["enabled.txt"].update(acknowledged_revision=3, pairs_at_ack=70, submitted_pairs=71,
                                   rendering_active="true", operation_result="acknowledged")
        rows["resumed.txt"].update(acknowledged_revision=3, submitted_pairs=72)
        for name, row in rows.items():
            (folder/name).write_text(json.dumps(row))
        self.assertAlmostEqual(check_tracking_pause(folder, "test", 123, 70, disable=True), .9)
        for name, change in (("tracking-request.txt", dict(operation_result="pending")),
                             ("tracking-request.txt", dict(pairs_at_ack=70)),
                             ("tracking-disable.txt", dict(operation_result="pending")),
                             ("tracking-disable.txt", dict(process_id=777)),
                             ("tracking-returned.yaml", dict(acknowledged_revision=1)),
                             ("enabled.txt", dict(pairs_at_ack=71)),
                             ("injector-timeline.yaml", dict(events=[stopped, dict(disabled, ticks=5300)]))):
            path = folder/name
            path.write_text(json.dumps(rows[name] | change))
            with self.subTest(name=name, change=change), self.assertRaises(ValueError):
                check_tracking_pause(folder, "test", 123, 70, disable=True)
            path.write_text(json.dumps(rows[name]))

    def test_f8_requires_early_disable_and_persistent_cancellation(self):
        folder, rows, stopped, disabled = self.tracking_evidence()
        with self.assertRaises(ValueError):
            check_tracking_pause(folder, "test", 123, 70, f8=True)
        rows["disabled.txt"]["cancelled_revision"] = "1"
        rows["tracking-paused.yaml"].update(cancelled_revision=1, last_error="command: F8 cancelled")
        disabled["ticks"] = 1800
        for name, row in rows.items():
            (folder/name).write_text(json.dumps(row))
        self.assertAlmostEqual(check_tracking_pause(folder, "test", 123, 70, f8=True), 1.6)
        for name, change in (("tracking-returned.yaml", dict(cancelled_revision=None)),
                             ("tracking-paused.yaml", dict(cancelled_revision=2)),
                             ("tracking-paused.yaml", dict(last_error="tracking: VR paused")),
                             ("injector-timeline.yaml", dict(events=[stopped, dict(disabled, ticks=5200)])),
                             ("disabled.txt", dict(cancelled_revision="2")),
                             ("enabled.txt", dict(cancelled_revision="1"))):
            path = folder/name
            path.write_text(json.dumps(rows[name] | change))
            with self.subTest(name=name, change=change), self.assertRaises(ValueError):
                check_tracking_pause(folder, "test", 123, 70, f8=True)
            path.write_text(json.dumps(rows[name]))

    def test_timeout_requires_stable_pause_until_manual_enable(self):
        folder, rows, stopped, disabled = self.tracking_evidence()
        self.assertAlmostEqual(check_tracking_pause(folder, "test", 123, 70), 5.005)
        for name, change in (("tracking-returned.yaml", dict(rendering_active=True)),
                             ("tracking-paused.yaml", dict(submitted_pairs=71)),
                             ("tracking-paused.yaml", dict(cancelled_revision=1)),
                             ("tracking-request.txt", dict(operation_result="acknowledged")),
                             ("enabled.txt", dict(acknowledged_revision=1)),
                             ("tracking-probe.json", dict(valid=False)), ("tracking-probe.json", dict(focusProcess=999)),
                             ("injector-timeline.yaml", dict(events=[stopped, dict(disabled, ticks=4200)])),
                             ("injector-timeline.yaml", dict(events=[stopped, dict(disabled, revision=1)])),
                             ("disabled.txt", dict(acknowledged_revision=1)),
                             ("resumed.txt", dict(submitted_pairs=70))):
            path = folder/name
            path.write_text(json.dumps(rows[name] | change))
            with self.subTest(name=name, change=change), self.assertRaises(ValueError):
                check_tracking_pause(folder, "test", 123, 70)
            path.write_text(json.dumps(rows[name]))

    @patch("diagnostics.smoke_scenarios.check_release_readbacks", return_value=3)
    @patch("diagnostics.smoke_scenarios.check_restart_inputs")
    @patch("diagnostics.smoke_scenarios.check_handoff")
    def test_tracking_return_requires_stopped_input_until_explicit_restart(self, handoff, restart, release):
        folder = self.run_case.folder
        identity = dict(run_id="test", process_id=123)
        (folder/"receipt.yaml").write_text(json.dumps(identity))
        for name in ("input-lifecycle.txt", "release-readback.txt"):
            (folder/name).touch()
        events = [dict(sequence=i, ticks=i, kind="input", value=state, generation=generation,
                       frame=i, submitted_pairs=i, revision=0)
                  for i, (generation, state) in enumerate(((1, "active"), (1, "waiting"), (1, "active"),
                    (1, "stopped"), (2, "disabled"), (3, "active"), (4, "disabled")), 1)]
        (folder/"injector-status.yaml").write_text(json.dumps(dict(**identity,
            timeline_total=len(events), timeline_written=len(events), timeline_dropped=0, timeline_write_failures=0)))
        timeline = dict(**identity, schema_version=1, capacity=128, clock="stopwatch", ticks_per_second=1,
                        total=len(events), dropped=0, write_failures=0, events=events)
        (folder/"injector-timeline.yaml").write_text(json.dumps(timeline))
        lost = dict(**identity, rendering_active=False, gameplay_input_state="stopped",
                    acknowledged_revision=0, submitted_pairs=4, last_error="tracking: HMD pose is invalid")
        (folder/"tracking-lost.yaml").write_text(json.dumps(lost))
        returned = dict(lost, rendering_active=True, submitted_pairs=5, last_error="")
        path = folder/"tracking-returned.yaml"
        path.write_text(json.dumps(returned))
        self.assertTrue(check_input_lifecycle(folder, "Firewatch", 123, tracking_loss=True)["trackingRestartVerified"])
        handoff.assert_called_once_with("", menu=True, tracking_loss=True, timeline=None)
        adapter = "ba2e41e7-eab2-413d-94f8-fc2fd48b7eaf"
        for observed in (None, "32876b2a-99ce-488b-81f0-4c3d3a386f12", adapter):
            if observed:
                timeline["adapter_mvid"] = observed
            (folder/"injector-timeline.yaml").write_text(json.dumps(timeline))
            if observed == adapter:
                metrics = check_input_lifecycle(folder, "Firewatch", 123, tracking_loss=True, expected_adapter=adapter)
                self.assertEqual(metrics["adapterMvid"], adapter)
            else:
                with self.assertRaisesRegex(ValueError, "module differs"):
                    check_input_lifecycle(folder, "Firewatch", 123, tracking_loss=True, expected_adapter=adapter)
        with self.assertRaises(ValueError):
            check_input_lifecycle(folder, "Firewatch", 123)
        for change in (dict(gameplay_input_state="active"), dict(submitted_pairs=4), dict(acknowledged_revision=2),
                       dict(run_id="other"), dict(process_id=456), dict(rendering_active=False)):
            path.write_text(json.dumps(returned | change))
            with self.subTest(change=change), self.assertRaises(ValueError):
                check_input_lifecycle(folder, "Firewatch", 123, tracking_loss=True)

    def setUp(self):
        temp = TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        base = Path(temp.name)
        self.run_case = Smoke("OuterWilds", base, base, base)
        self.run_case.folder.mkdir()
        self.run_case.pid = 123

    def test_worker_refuses_changed_title_before_save_access_or_launch(self):
        run = self.run_case
        run.expected_title_components = "a" * 64
        with patch("diagnostics.run_smoke.verify_game_components", side_effect=ValueError("digest mismatch")) as verify, \
                patch("diagnostics.run_smoke.smoke_saves.account") as account, patch.object(run, "command") as command:
            with self.assertRaisesRegex(ValueError, "digest mismatch"):
                run.launch({})
        verify.assert_called_once_with(run.root, run.game, run.expected_title_components)
        account.assert_not_called()
        command.assert_not_called()
        self.assertFalse(run.launch_attempted)

    def test_unknown_title_refuses_confirm(self):
        for fire, size in [(False, 783), (True, 1565)]:
            for eye in [0, 1]:
                with self.assertRaises(ValueError):
                    selected(np.zeros((size, size, 3), dtype=np.uint8), eye, fire)
                with self.assertRaises(ValueError):
                    selected(np.zeros((1, 1, 3), dtype=np.uint8), eye, fire)

    def test_equal_resolution_headsets_cannot_share_a_firewatch_mask(self):
        from diagnostics.smoke_scenarios import PROFILE_CONTINUE_MASKS
        title = np.zeros((2940, 2805, 3), dtype=np.uint8)
        desktop = (3840, 1440)
        headset = dict(profile="quest3s", target=[2244, 2352])
        with patch("diagnostics.smoke_scenarios.hashlib.sha256") as digest:
            digest.return_value.hexdigest.return_value = PROFILE_CONTINUE_MASKS["quest3s", (2805, 2940), desktop][0]
            selected(title, 0, True, desktop, headset)
            with self.assertRaisesRegex(ValueError, "Continue selection"):
                selected(title, 0, True, desktop, dict(headset, profile="quest2"))

    def test_firewatch_masks_are_bound_to_desktop_and_eye(self):
        title = np.zeros((1565, 1565, 3), dtype=np.uint8)
        from diagnostics.smoke_scenarios import CONTINUE_MASKS
        with patch("diagnostics.smoke_scenarios.hashlib.sha256") as digest:
            digest.return_value.hexdigest.return_value = CONTINUE_MASKS[3840, 1440][1]
            selected(title, 1, True, (3840, 1440))
            for eye, screen in ((0, (3840, 1440)), (1, (3840, 2160)), (1, (1920, 1080))):
                with self.assertRaisesRegex(ValueError, "Continue selection"):
                    selected(title, eye, True, screen)

    def test_outer_restart_requires_fresh_same_session_and_new_pairs(self):
        folder = self.run_case.folder
        row = dict(run_id="test", process_id="123", injector_status="fresh", operation_result="acknowledged",
                   acknowledged_revision="1", gameplay_input_state="disabled", rendering_active="false", submitted_pairs="42")
        (folder/"disabled.txt").write_text(json.dumps(row))
        row.update(acknowledged_revision="2", gameplay_input_state="waiting")
        (folder/"enabled.txt").write_text(json.dumps(row))
        row.update(gameplay_input_state="active", rendering_active="true", submitted_pairs="43")
        path = folder/"resumed.txt"
        path.write_text(json.dumps(row))
        check_outer_restart(folder, "test", 123)
        for bad in (dict(run_id="other"), dict(process_id="124"), dict(submitted_pairs="42"),
                    dict(gameplay_input_state="waiting"), dict(acknowledged_revision="1"),
                    dict(injector_status="stale"), dict(rendering_active="false")):
            path.write_text(json.dumps(row | bad))
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                check_outer_restart(folder, "test", 123)

    def test_controller_release_requires_terminal_neutral_and_single_cleanup(self):
        prefix = ("INPUT_DIAGNOSTIC profile=outer-1.4.1-dual-hand-right-menu-trigger-south-analog-v1 "
                  "resumeCount=0 resumed=False status=")
        complete = (prefix + "complete reason=session_disabled neutralObserved=True neutralReads=3 "
                    "requiredNeutralReads=3 addAttempts=1 releaseAttempts=1 removeAttempts=1 "
                    "queues=20 appliedStateSamples=32 cleanup=owned_device_and_layout_removed;"
                    "addFailures=0;removeFailures=0;layoutRegisters=1;layoutRemoves=1")
        log = "\n".join([prefix+"waiting_neutral", prefix+"active", prefix+"releasing", complete, complete])
        check_outer_release(log)
        first = log.replace("reason=session_disabled", "reason=tracking_lost")
        second = log.replace("resumeCount=0 resumed=False", "resumeCount=1 resumed=True")
        restarted = first + "\n" + second
        check_outer_release(restarted, tracking_loss=True)
        for invalid in (log, first, second, second+"\n"+first, restarted+"\n"+first,
                        restarted.replace("neutralObserved=True", "neutralObserved=False", 1),
                        restarted.replace("tracking_lost", "session_disabled"), first+"\n"+second.replace("layoutRemoves=1", "layoutRemoves=0")):
            with self.assertRaises(ValueError):
                check_outer_release(invalid, tracking_loss=True)
        with self.assertRaises(ValueError):
            check_outer_release(restarted)
        for key in ("appliedStateSamples=32", "queues=20", "releaseAttempts=1", "layoutRemoves=1",
                    "neutralObserved=True", "removeFailures=0", "removeAttempts=1", "resumeCount=0"):
            name, value = key.split("=")
            invalid = {"True": "False", "0": "1"}.get(value, "0")
            with self.subTest(key=key), self.assertRaises(ValueError):
                check_outer_release(log.replace(key, f"{name}={invalid}", 1))
        for bad in (complete, log+"\n"+prefix+"active", log.replace(complete, "")):
            with self.assertRaises(ValueError):
                check_outer_release(bad)

        folder = self.run_case.folder
        (folder/"input-lifecycle.txt").write_text(log)
        identity = dict(run_id="test", process_id=123)
        (folder/"receipt.yaml").write_text(json.dumps(identity))
        (folder/"injector-status.yaml").write_text(json.dumps(dict(
            **identity, timeline_total=4, timeline_written=4, timeline_dropped=0, timeline_write_failures=0)))
        events = [dict(sequence=i, ticks=i, kind="input", value=state, generation=1 if i<=2 else 2,
                       frame=i, submitted_pairs=i, revision=0)
                  for i, state in enumerate(("waiting", "active", "releasing", "disabled"), 1)]
        snapshot = dict(**identity, schema_version=1, capacity=128, clock="stopwatch", ticks_per_second=1,
                        total=4, dropped=0, write_failures=0, events=events)
        path = folder/"injector-timeline.yaml"
        path.write_text(json.dumps(snapshot))
        self.assertTrue(check_input_lifecycle(folder, "OuterWilds", 123)["inputReleased"])
        with self.assertRaisesRegex(ValueError, "receipt owner"):
            check_input_lifecycle(folder, "OuterWilds", 456)
        events[-1]["value"] = "active"
        path.write_text(json.dumps(snapshot))
        with self.assertRaisesRegex(ValueError, "lifecycle"):
            check_input_lifecycle(folder, "OuterWilds", 123)

    def test_quest2_expedition_requires_both_reviewed_eye_layouts(self):
        # Independent starts and bright pixel areas from the retained title.
        headset = dict(profile="quest2", target=[2244, 2352])
        layouts = (
            [(181,280), (221,144), (240,94), (253,161), (289,94), (302,100), (319,103),
             (334,103), (349,130), (368,51), (375,71), (390,51), (399,141), (422,154), (449,274)],
            [(159,279), (199,145), (218,94), (231,157), (266,95), (280,99), (297,103),
             (312,94), (327,128), (346,51), (353,68), (368,51), (377,141), (400,137), (427,270)])
        for eye, groups in enumerate(layouts):
            title = np.zeros((1470, 1403, 3), dtype=np.uint8)
            for x, count in groups:
                width, extra = divmod(count, 19)
                title[742:761, x:x+width] = 255
                title[742:742+extra, x+width] = 255
            selected(title, eye, False, (1280, 720), headset)
            with self.assertRaises(ValueError):
                selected(title, 1-eye, False, (1280, 720), headset)
            with self.assertRaisesRegex(ValueError, "Unreviewed"):
                selected(title, eye, False, (1280, 800), headset)
            title[:, groups[-1][0]:] = 0
            with self.assertRaises(ValueError):
                selected(title, eye, False, (1280, 720), headset)

    def test_index_expedition_requires_reviewed_profile_desktop_eye_and_arrows(self):
        # Synthetic blocks with the measured left-eye group starts and areas.
        headset = dict(profile="index", target=[1764, 1960])
        title = np.zeros((1225, 1103, 3), dtype=np.uint8)
        for x, count in [(213,140), (241,81), (254,58), (264,89), (289,58), (298,64),
                         (311,58), (321,58), (332,80), (346,29), (352,50), (362,30),
                         (369,86), (386,81), (406,163)]:
            title[618:633, x:x+count//15] = 255
            title[618:618+count%15, x+count//15] = 255
        selected(title, 0, False, (1280, 720), headset)
        for eye, desktop, profile in [(1, (1280, 720), headset), (0, (1280, 800), headset),
                                      (0, (1280, 720), dict(headset, profile="quest3"))]:
            with self.assertRaises(ValueError):
                selected(title, eye, False, desktop, profile)
        title[:, 406:] = 0
        with self.assertRaisesRegex(ValueError, "outline"):
            selected(title, 0, False, (1280, 720), headset)

    def test_outer_title_requires_arrows_and_text_in_the_selected_row(self):
        # Synthetic white pixel counts from the rejected right eye. No game assets.
        title = np.zeros((783, 783, 3), dtype=np.uint8)
        for x, count in [(30, 96), (56, 43), (67, 43), (76, 57), (98, 38), (107, 43),
                         (118, 38), (127, 37), (136, 38), (148, 20), (152, 36), (161, 16),
                         (167, 42), (181, 37), (197, 96)]:
            title[395:406, x:x+count//11] = 255
            title[395:395+count%11, x+count//11] = 255
        selected(title, 1, False)
        merged = title.copy()
        merged[395, 104:108] = 255
        with self.assertRaisesRegex(ValueError, "outline"):
            selected(merged, 1, False)
        for shifted in (np.roll(title, 16, axis=0), np.roll(title, 10, axis=1)):
            with self.assertRaises(ValueError):
                selected(shifted, 1, False)
        # Moving an arrow inside the same broad screen bin preserves its count.
        title[:, 10:27] = title[:, 30:47]
        title[:, 30:47] = 0
        with self.assertRaises(ValueError):
            selected(title, 1, False)

    @unittest.skipUnless(shutil.which("powershell.exe"), "Windows PowerShell required")
    def test_firewatch_forwards_digest_of_inspected_bytes_to_powershell(self):
        with TemporaryDirectory() as tmp:
            base = Path(tmp)
            run = Smoke("Firewatch", base, base, base)
            folder = run.folder
            images = folder / "UnityVR-evidence"
            images.mkdir(parents=True)
            (folder / "session.yaml").write_text(
                'profile_game_id: "steam:383870"\nexecutable: "C:\\fixture\\Firewatch.exe"\n')
            (folder / "prime.frame").write_text("7\n")
            (folder / "pulses.txt").write_text("prime\n")
            (images / "capture-diagnostics-7.json").write_text(json.dumps(
                dict(selectedCamera="Main Camera", applicationFocused=True)))
            run.log = folder / "test.log"
            run.log.write_text("fixture controller is inactive")
            left = images / "eye-0-7.png"
            Image.new("RGB", (2, 2), "black").save(left)
            Image.new("RGB", (2, 2), "black").save(images / "eye-1-7.png")
            inspected = left.read_bytes()
            digest = hashlib.sha256(inspected).hexdigest()

            def invoke(*argv, timeout):
                if "-HighlightedContinueFrame" not in argv:
                    return  # Priming evidence is supplied by this fixture.
                self.assertEqual(argv[argv.index("-HighlightedContinueSha256") + 1], digest)
                result = subprocess.run([argv[0], "-ExecutionPolicy", "Bypass", *map(str, argv[1:])],
                                        capture_output=True, text=True, timeout=15)
                self.assertNotEqual(result.returncode, 0)
                raise ValueError(result.stderr)

            for changed, error in ((False, "Expected the initial controller admission"),
                                   (True, "frame SHA-256 is missing or differs")):
                with self.subTest(changed=changed):
                    left.write_bytes(inspected)
                    with patch.object(run, "ready", side_effect=lambda: left.write_bytes(b"changed") if changed else None), \
                            patch.object(run, "command", side_effect=invoke) as command, \
                            patch("diagnostics.smoke_scenarios.selected") as selected_image:
                        with self.assertRaisesRegex(ValueError, error):
                            firewatch(run)
                    self.assertEqual(command.call_count, 2)
                    self.assertEqual(selected_image.call_count, 2)
                    self.assertEqual((folder / "pulses.txt").read_text(), "prime\n")

    def test_camera_and_focus_before_reading_menu(self):
        folder = self.run_case.folder
        (folder / "expedition.frame").write_text("12")
        images = folder / "UnityVR-evidence"
        images.mkdir()
        for camera, focus in [("PlayerCamera", True), ("Camera", False)]:
            (images / "capture-diagnostics-12.json").write_text(json.dumps(
                dict(selectedCamera=camera, applicationFocused=focus)))
            with self.assertRaisesRegex(ValueError, "focused title"):
                check_title(folder, False)

    def test_missing_ownership_never_stops(self):
        with patch.object(self.run_case, "command") as call:
            with self.assertRaises(RuntimeError):
                self.run_case.stop({})
            call.assert_not_called()

    @staticmethod
    def stereo_fixture(canted=True, ipd_mm=64):
        identity, zero = [0, 0, 0, 1], [0, 0, 0]
        data = dict(evidenceVersion=2, retainGameTilt=True, unitsPerMeter=1, baseRotation=identity,
                    headRotation=identity, originRotation=identity, basePosition=zero,
                    originPosition=zero, headPosition=zero, cameraOffsetMm=zero,
                    eyeViewReads=[1, 1], sliceViewReads=[1, 1], eyeViews=[], sliceBefore=[],
                    sliceViews=[], sliceProjections=[])
        details = dict(applicationFocused=True, overlayCapture=dict(depthSlice=True, planeDistance=2),
                       projectionRaw=[])
        eyes = []
        flip = np.diag([1, 1, -1])
        for i, sign in enumerate((-1, 1)):
            basis = fixture_rotation(i, canted)
            pos = np.array([sign*ipd_mm/2000, 0, 0])
            eyes.append(np.column_stack((flip @ basis @ flip, pos)).ravel().tolist())
            angle = np.deg2rad(sign*2.5) if canted else 0
            data[f"eye{i}Rotation"] = [0, np.sin(angle), 0, np.cos(angle)]
            data[f"eye{i}Position"] = pos.tolist()
            for key, center in (("eyeViews", pos), ("sliceBefore", pos/8+[0, 0, -8]),
                                ("sliceViews", pos/8+[0, 0, -8])):
                view = np.eye(4)
                view[:3, :3] = flip @ basis.T
                view[:3, 3] = -view[:3, :3] @ center
                data[key].append(view.tolist())
            projection = np.eye(4)
            projection[3] = [0, 0, -1, 0]
            details["projectionRaw"].append(dict(beforeRenderCallback=projection.tolist()))
            projection[2] = np.array([basis[2, 0], 0, -basis[2, 2], -.25]) * 120
            data["sliceProjections"].append(projection.tolist())
        return data, details, eyes

    def test_tracking_replay_checks_each_production_eye_against_recorded_views(self):
        data, _, eyes = self.stereo_fixture()
        inputs = dict(eyeToHead=eyes)
        head = dict(position=data["headPosition"], rotation=data["headRotation"])
        poses = [dict(position=data[f"eye{i}Position"], rotation=data[f"eye{i}Rotation"]) for i in range(2)]
        result = dict(head=head, eyes=poses)
        self.assertLess(check_tracking_replay(data, inputs, result), 1e-4)
        for bad in (dict(eyes=poses[::-1]), dict(eyes=poses[:1]),
                    dict(head=dict(head, position=[0, .001, 0])),
                    dict(eyes=[poses[0], dict(poses[1], rotation=head["rotation"])])):
            with self.subTest(bad=bad), self.assertRaises((ValueError, AssertionError)):
                check_tracking_replay(data, inputs, result | bad)
        data["eyeViews"][1][0][3] += .001
        with self.assertRaises(ValueError):
            check_tracking_replay(data, inputs, result)

    def test_outer_full_pressure_transform_miss_with_passing_view(self):
        fixture = Path(__file__).parent / "fixtures" / "outer-wilds-4863.json"
        record = json.loads(fixture.read_bytes())
        with self.assertRaises(ValueError) as failure:
            check_placement(record["capture"], {"applicationFocused": True}, record["eyes"])
        report = str(failure.exception)
        self.assertIn("Incorrect eye transform on axes [2]", report)
        self.assertIn("left z 0.024541 mm > 0.022998 mm", report)
        self.assertIn("pre-render view passed (0.000018 mm max)", report)
        self.assertIn("eyeHierarchy absent", report)

    def test_parallel_placement_requires_selected_headset_spacing_and_rotation(self):
        data, details, eyes = self.stereo_fixture(canted=False, ipd_mm=63)
        check_placement(data, details, eyes, dict(cant=0, ipdMm=63))
        for wrong in (dict(cant=0, ipdMm=64), dict(cant=5, ipdMm=63)):
            with self.assertRaisesRegex(ValueError, "Unexpected simulator eye geometry"):
                check_placement(data, details, eyes, wrong)

    def test_canted_placement_rejects_independent_pose_view_and_ui_errors(self):
        data, details, eyes = self.stereo_fixture()
        self.assertEqual(check_placement(data, details, eyes)[0], 0)
        data["eye1Position"][0] += .001
        with self.assertRaisesRegex(ValueError, "eye transform"):
            check_placement(data, details, eyes)
        data["eye1Position"][0] = .032
        data["eyeViews"][0][0][3] += .001
        with self.assertRaisesRegex(ValueError, "pre-render view"):
            check_placement(data, details, eyes)
        data["eyeViews"][0][0][3] -= .001
        data["sliceViews"][1][0][3] += .001
        with self.assertRaisesRegex(ValueError, "UI alignment"):
            check_placement(data, details, eyes)

    @staticmethod
    def canvas_fixture():
        def components(camera):
            return [dict(type="UnityEngine.UI.CanvasScaler", scaleFactor="1"),
                    dict(type="UnityEngine.UI.GraphicRaycaster", eventCamera=camera)]
        def eyes():
            return [[dict(name="Menu", engineUiContext=components("UGEVR overlay camera"))] for _ in range(2)]
        root = dict(name="Menu", originalEngineUiContext=components(None), restoredEngineUiContext=components(None))
        return dict(selectedCount=1, selectedRoots=[root], appliedEyes=eyes(), afterRenderEyes=eyes(),
                    protectedInactiveCanvasCount=1, inactiveCanvasValidationPasses=6,
                    protectedInactiveCanvases=[dict(instanceId=9, destroyed=False, activeAfterRestore=False, settingsRetained=True)],
                    unexpectedGeometryChanges=0)

    def test_protected_canvas_receipts(self):
        overlay = self.canvas_fixture()
        protected = overlay["protectedInactiveCanvases"]
        for change in (dict(inactiveCanvasValidationPasses=5), dict(protectedInactiveCanvasCount=0),
                       dict(protectedInactiveCanvasCount=2, protectedInactiveCanvases=protected*2)):
            with self.assertRaises(ValueError):
                check_canvas_contexts(overlay | change, 12)
        for field in ("destroyed", "activeAfterRestore", "settingsRetained"):
            bad = self.canvas_fixture()
            row = bad["protectedInactiveCanvases"][0]
            row[field] = not row[field]
            with self.assertRaises(ValueError):
                check_canvas_contexts(bad, 12)
        self.assertEqual(check_canvas_contexts(overlay | dict(protectedInactiveCanvasCount=0,
                                                              protectedInactiveCanvases=[]), 12), 1)

    def test_borrowed_and_restored_canvas_components(self):
        self.assertEqual(check_canvas_contexts(self.canvas_fixture(), 12), 1)
        for stage in ("appliedEyes", "afterRenderEyes"):
            for eye in range(2):
                overlay = self.canvas_fixture()
                overlay[stage][eye][0]["engineUiContext"][1]["eventCamera"] = None
                with self.assertRaisesRegex(ValueError, f"root 0 eye {eye}"):
                    check_canvas_contexts(overlay, 12)
        overlay = self.canvas_fixture()
        overlay["selectedRoots"][0]["restoredEngineUiContext"][0]["scaleFactor"] = "2"
        with self.assertRaisesRegex(ValueError, "not restored"):
            check_canvas_contexts(overlay, 12)
        overlay = self.canvas_fixture()
        overlay["afterRenderEyes"].pop()
        with self.assertRaisesRegex(ValueError, "Incomplete"):
            check_canvas_contexts(overlay, 12)
        overlay = self.canvas_fixture()
        for stage in ("appliedEyes", "afterRenderEyes"):
            for eye in overlay[stage]:
                eye[0]["engineUiContext"][0]["scaleFactor"] = "2"
        with self.assertRaisesRegex(ValueError, "Borrowed UI context"):
            check_canvas_contexts(overlay, 12)

    @patch("diagnostics.smoke_scenarios.check_placement", return_value=(.01, .02, .3))
    @patch("diagnostics.smoke_scenarios.completed_captures")
    @patch("diagnostics.smoke_scenarios.compare")
    def test_submission_audit(self, compare, completed, placement):
        folder = self.run_case.folder
        images = folder / "UnityVR-evidence"
        images.mkdir()
        (folder/"receipt.yaml").write_text("process_id: 123")
        probe = dict(valid=True, serial="unityvr-diagnostic-simulated-hmd-001",
                     focusProcess=123, lastRenderer=123, eyeToHead=[[1], [2]])
        for i in range(2):
            (folder/f"probe-smoke-{i}.json").write_text(json.dumps(probe))
        completed.return_value = []
        for frame, label in enumerate(("expedition", "walk", "roast", "partialBefore", "fullBefore"), 1):
            (folder / (label+".frame")).write_text(str(frame))
            completed.return_value.append(images / f"capture-{frame}.json")
            completed.return_value[-1].write_text("{}")
            (images / f"capture-diagnostics-{frame}.json").write_text(json.dumps({
                "overlayCapture": dict(self.canvas_fixture(), rectCount=frame)
            }))
        compare.return_value = {"eyes": {"left": {"changed_pixels": 1}, "right": {"changed_pixels": 2}}}
        self.assertEqual(verify_submissions(folder, "OuterWilds"), dict(submittedPairs=5, raycasterHandoffs=5, rectRange=[1, 5],
                         maxEyeAxisErrorMm=.01, maxViewAxisErrorMm=.02, maxSliceResidualUm=.3))
        self.assertEqual(placement.call_count, 5)
        for label, frame in (("partial", 4), ("full", 5)):
            (folder/f"{label}.frame").write_text(str(frame))
        for i, path in enumerate(completed.return_value):
            path.write_text(json.dumps(dict(generation=1 if i == 0 else 3)))
        self.assertEqual(verify_submissions(folder, "OuterWilds", tracking_loss=True)["submittedPairs"], 5)
        completed.return_value[-1].write_text('{"generation":1}')
        with self.assertRaisesRegex(ValueError, "Wrong restart generation at full"):
            verify_submissions(folder, "OuterWilds", tracking_loss=True)
        for changed in [dict(lastRenderer=124), dict(eyeToHead=[[2], [1]])]:
            (folder/"probe-smoke-1.json").write_text(json.dumps(probe | changed))
            with self.assertRaisesRegex(ValueError, "matching simulator probes"):
                verify_submissions(folder, "OuterWilds")
        (folder/"probe-smoke-1.json").write_text(json.dumps(probe))
        compare.return_value["eyes"]["right"]["changed_pixels"] = 0
        with self.assertRaisesRegex(ValueError, "No visible UI"):
            verify_submissions(folder, "OuterWilds")
        completed.return_value.pop()
        with self.assertRaisesRegex(ValueError, "capture sequence"):
            verify_submissions(folder, "OuterWilds")

    @patch("diagnostics.run_smoke.subprocess.run")
    def test_probe_without_arguments(self, call):
        call.return_value.returncode = 0
        call.return_value.stdout = b'{"valid":true}'
        self.assertEqual(json.loads(self.run_case.command("VRProbe.exe")), {"valid": True})

    def test_stop_requires_hashes_and_receipt(self):
        case = self.run_case
        (case.folder / "session.yaml").touch()
        target = case.base / "file"
        target.write_bytes(b"original")
        expected = hashes([target])
        receipt = dict(state="stopped", process_alive="false", deployment_restored="true",
                       cleanup_complete="false")
        with patch.object(case, "command", side_effect=lambda *a, **k: json.dumps(receipt)):
            with self.assertRaises(ValueError):
                case.stop(expected)
            receipt["cleanup_complete"] = "true"
            target.write_bytes(b"changed")
            with self.assertRaises(ValueError):
                case.stop(expected)
            self.assertFalse(case.details["restored"])
            target.write_bytes(b"original")
            case.stop(expected)
            self.assertTrue(case.details["restored"])

    @patch("diagnostics.run_smoke.time.sleep")
    def test_focus_and_progress_required(self, sleep):
        case = self.run_case
        status = case.folder / "injector-status.yaml"
        probe = dict(valid=True, serial="unityvr-diagnostic-simulated-hmd-001",
                     focusProcess=124, lastRenderer=123)
        def tick(_):
            status.write_text(json.dumps(dict(process_id=123, submitted_pairs=sleep.call_count,
                                              rendering_active=True)))
        sleep.side_effect = tick
        with patch.object(case, "command", side_effect=lambda *a, **k: json.dumps(probe)):
            with patch("diagnostics.run_smoke.time.monotonic", side_effect=[0, 1, 2, 50]):
                with self.assertRaises(TimeoutError):
                    case.ready()
            probe["focusProcess"] = 123
            case.ready()
        self.assertEqual(sleep.call_count, 4)
        self.assertEqual(len(list(case.folder.glob("probe-smoke-*.json"))), 2)
