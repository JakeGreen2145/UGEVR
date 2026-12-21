import hashlib
import json
import math
from pathlib import Path
import shutil
import subprocess
from tempfile import TemporaryDirectory
import unittest
import numpy as np

from diagnostics.verify_root_eyes import check_root

from diagnostics.verify_firewatch_continue import (check_body_filter, check_handoff, check_menu_row, check_recenter_log,
                                                   check_release_readbacks, check_windowed_pause, movement)


class ContinueApprovalTests(unittest.TestCase):
    @unittest.skipUnless(shutil.which("powershell.exe"), "Windows PowerShell required")
    def test_inspected_frame_bytes_gate_confirm(self):
        script = Path(__file__).resolve().parents[1] / "scripts/Test-SimulatedFirewatchContinue.ps1"
        with TemporaryDirectory() as tmp:
            session = Path(tmp)
            images = session / "UnityVR-evidence"
            images.mkdir()
            (session / "session.yaml").write_text(
                'profile_game_id: "steam:383870"\nexecutable: "C:\\fixture\\Firewatch.exe"\n')
            (session / "prime.frame").write_text("7\n")
            (session / "pulses.txt").write_text("prime\n")
            log = session / "never-admitted.log"
            log.write_text("fixture controller is inactive")
            image = images / "eye-0-7.png"
            image.write_bytes(b"reviewed image")
            digest = hashlib.sha256(image.read_bytes()).hexdigest()
            command = ["powershell.exe", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass",
                       "-File", str(script), "-Controller", "unused", "-SessionDirectory", str(session),
                       "-GameLog", str(log), "-HighlightedContinueFrame", "7"]
            for supplied, payload, expected in (
                    (None, b"reviewed image", "frame SHA-256 is missing or differs"),
                    (digest, b"changed image", "frame SHA-256 is missing or differs"),
                    (digest, b"reviewed image", "Expected the initial controller admission")):
                with self.subTest(expected=expected, supplied=supplied):
                    image.write_bytes(payload)
                    args = [] if supplied is None else ["-HighlightedContinueSha256", supplied]
                    result = subprocess.run(command + args, capture_output=True, text=True, timeout=15)
                    self.assertNotEqual(result.returncode, 0)
                    self.assertIn(expected, result.stderr)
                    self.assertEqual((session / "pulses.txt").read_text(), "prime\n")


def sample(yaw, x=0, z=0):
    angle = math.radians(yaw) / 2
    return dict(basePosition=[x, 0, z], baseRotation=[0, math.sin(angle), 0, math.cos(angle)])


def diagnostic(count, reason=""):
    state = "complete" if reason else "active"
    cleanup = "owned_resources_removed" if reason else "owned_active"
    return ("REWIRED_DIAGNOSTIC profile=firewatch-2017-rewired-dual-sticks-declared-trigger-confirm-v1 "
            f"channelCount=6 status={state} resumeCount={count} reason={reason} neutralReads=3 "
            f"requiredNeutralReads=3 addAttempts=1 removeAttempts={int(bool(reason))} "
            f"cleanup={cleanup} failureStage=none")


class FirewatchContinueTests(unittest.TestCase):
    def test_body_filter_receipts_are_unique_and_camera_specific(self):
        with TemporaryDirectory() as directory:
            folder = Path(directory)
            images = folder/"UnityVR-evidence"
            images.mkdir()
            (folder/"prime.frame").write_text("10")
            for frame, camera in ((10, "Main Camera"), (20, "ActualCamera")):
                (images/f"capture-{frame}.json").write_text(json.dumps(
                    dict(frame=frame, gameFrame=frame+1, gameCameraRestored=True)))
                (images/f"capture-diagnostics-{frame}.json").write_text(json.dumps(
                    dict(gameFrame=frame+1, selectedCamera=camera)))
            title = "[Info] EYE_BODY_FILTER frame=10 status=camera_mismatch\n"
            play = "[Info] EYE_BODY_FILTER frame=20 status=restored_with_accessory\n"
            self.assertEqual(check_body_filter(folder, title+play), 1)
            for log in (play, title, title+play*2, play+title, title+play.replace("20", "21"),
                        title+play.replace("_with_accessory", ""), title+play.replace("status=", ""),
                        title.replace("camera_mismatch", "restored_with_accessory")+play):
                with self.subTest(log=log), self.assertRaises(ValueError):
                    check_body_filter(folder, log)
            for field, value in (("gameFrame", 19), ("selectedCamera", "Main Camera")):
                details = dict(gameFrame=21, selectedCamera="ActualCamera")
                details[field] = value
                (images/"capture-diagnostics-20.json").write_text(json.dumps(details))
                with self.assertRaises(ValueError):
                    check_body_filter(folder, title+play)

    def test_release_needs_distinct_enabled_neutral_samples_before_cleanup(self):
        def report(count):
            axes = " ".join(f"ownedRawAxis{i}=0" for i in range(9))
            actions = " ".join("systemRaw"+name+"=0" for name in
                               "LookX LookY ContextUse MoveX MoveY Confirm Pause UiX UiY".split())
            return (diagnostic(2)+" expiryRecovery=False\n"
                    f"REWIRED_READBACK samples={count} sampleAgeSeconds=0.25 readbackStatus=sampled "
                    "readbackFailedFields=0 readbackNonfiniteFields=0 ownedMapEnabled=true "
                    f"ownedControllerEnabled=true channelCount=9 {axes} {actions}\n")
        baseline = report(10).replace("systemRawPause=0", "systemRawPause=1")
        complete = diagnostic(2, "session_disabled")+"\n"
        self.assertEqual(check_release_readbacks(baseline+report(11)*2+report(12)+complete), 2)
        with self.assertRaisesRegex(ValueError, "two fresh"):
            check_release_readbacks(baseline+report(11)*3+complete+report(12))
        with self.assertRaisesRegex(ValueError, "regressed"):
            check_release_readbacks(baseline+report(11)+report(9))
        for field in ["ownedRawAxis0", "ownedRawAxis8", "systemRawMoveY", "systemRawPause", "systemRawUiX"]:
            with self.subTest(field=field), self.assertRaisesRegex(ValueError, field):
                check_release_readbacks(baseline+report(11)+report(12).replace(field+"=0", field+"=0.4"))
        for bad in ["ownedMapEnabled=true", "ownedControllerEnabled=true", "sampleAgeSeconds=0.25",
                    "readbackFailedFields=0", "readbackNonfiniteFields=0"]:
            with self.subTest(bad=bad), self.assertRaisesRegex(ValueError, "Unusable"):
                check_release_readbacks(baseline+report(11)+report(12).replace(bad, bad.split("=")[0]+"=2"))

    def test_menu_requires_exactly_one_row_in_each_direction(self):
        resume = np.zeros((650, 570), dtype=bool)
        resume[202:204, 210:350] = True
        save = np.roll(resume, 41, axis=0)
        load = np.roll(save, 41, axis=0)
        check_menu_row(resume, "pause")
        check_menu_row(save, "menuDown")
        check_menu_row(resume, "menuUp")
        for mask, label in ((load, "menuDown"), (resume, "menuDown"), (save, "menuUp"),
                            (save | resume, "pause"), (load, "menuUp")):
            with self.assertRaises(ValueError):
                check_menu_row(mask, label)

    def test_windowed_pause_requires_both_regions_and_resume(self):
        mask = np.zeros((650, 570), dtype=bool)
        mask[25:35, :195] = True
        mask[202:204, 210:350] = True
        mask[410:420, :350] = True
        check_windowed_pause(mask)
        for start, end in ((25, 35), (202, 204), (410, 420)):
            missing = mask.copy()
            missing[start:end] = False
            with self.assertRaises(ValueError):
                check_windowed_pause(missing)
        # Preserve the total bright count while moving the selection to Save.
        mask[243:245] = mask[202:204]
        mask[202:204] = False
        with self.assertRaisesRegex(ValueError, "Resume"):
            check_windowed_pause(mask)

    def test_root_eye_restoration_requires_each_eye_in_order(self):
        pair = "ROOT_EYE_RESTORED eye=0\nROOT_EYE_RESTORED eye=1\n"
        check_root(pair * 2, 2)
        for log in (pair, pair * 3, pair.replace("eye=1", "eye=0") * 2,
                    pair * 2 + "ROOT_EYE_SKIPPED", pair * 2 + "NullReferenceException: camera"):
            with self.assertRaises(ValueError):
                check_root(log, 2)

    def test_recenter_log_requires_two_ordered_gestures(self):
        first = "[Info] CAMERA_SHORTCUT count=1 recenter=position_and_yaw\n"
        second = first.replace("count=1", "count=2")
        check_recenter_log(first + second)
        for log in ("", first, second + first, first + first + second,
                    first + second.replace("position_and_yaw", "yaw")):
            with self.assertRaisesRegex(ValueError, "two position"):
                check_recenter_log(log)

    def test_turn_and_walk_in_local_space(self):
        result = movement(sample(-90), sample(-80), sample(-80, -1))
        self.assertAlmostEqual(result["turn_degrees"], 10)
        self.assertGreater(result["forward_units"], .98)
        for turn, walk in [(sample(-90), sample(-90, -1)), (sample(-80), sample(-80, 1)),
                           (sample(-80), sample(-80, 0, 1)), (sample(-80), sample(-60, -1))]:
            with self.assertRaises(ValueError):
                movement(sample(-90), turn, walk)

    def test_loading_camera_reselection_needs_interruption_and_fresh_admission(self):
        loading = "CAMERA selected=LoadingCamera depth=0"
        lines = ["CAMERA selected=Main Camera depth=-1", diagnostic(0), diagnostic(0, "menu_confirm"),
                 loading, loading, "CAMERA selected=ActualCamera depth=-1", diagnostic(1),
                 diagnostic(1, "session_disabled"), diagnostic(2), diagnostic(2, "session_disabled")]
        log = "\n".join(lines)
        rows = [dict(kind=kind, value=value, generation=1, revision=0, ticks=ticks, submitted_pairs=pairs)
                for kind, value, ticks, pairs in [
                    ("camera", "13830", 0, 121), ("input", "active", 2200, 336),
                    ("input", "waiting", 43888, 3389), ("camera", "9602", 43930, 3389),
                    ("session", "runtime_ready", 45695, 3436), ("camera", "9602", 45788, 3436),
                    ("session", "rendering", 45825, 3437), ("camera", "87812", 46721, 3462),
                    ("input", "active", 48963, 3559)]]
        timeline = dict(events=rows, ticks_per_second=1000)
        check_handoff(log, timeline=timeline)
        with self.assertRaises(ValueError):
            check_handoff(log)
        for index, change in ((2, dict(value="active")), (4, dict(value="rendering")),
                              (5, dict(value="2345")), (5, dict(generation=3)), (5, dict(revision=1)),
                              (6, dict(submitted_pairs=3436)), (8, dict(ticks=48720))):
            altered = rows.copy()
            altered[index] = rows[index] | change
            with self.subTest(index=index, change=change), self.assertRaises(ValueError):
                check_handoff(log, timeline=timeline | dict(events=altered))
        for invalid in (log.replace(loading, loading+"\n"+loading), log.replace("menu_confirm", "camera_lost"),
                        log.replace("resumeCount=1", "resumeCount=2")):
            with self.assertRaises(ValueError):
                check_handoff(invalid, timeline=timeline)

    def test_player_reselection_during_loading_requires_same_camera_and_resumed_rendering(self):
        # Quest 2 smoke de0065b0, controller handoff span. Times rounded to ms.
        lines = ["CAMERA selected=Main Camera depth=-1", diagnostic(0), diagnostic(0, "menu_confirm"),
                 *["CAMERA selected=LoadingCamera depth=0"]*2, *["CAMERA selected=ActualCamera depth=-1"]*2,
                 diagnostic(1), diagnostic(1, "session_disabled"), diagnostic(2), diagnostic(2, "session_disabled")]
        log = "\n".join(lines)
        rows = [dict(kind=kind, value=value, generation=1, revision=0, ticks=ticks, submitted_pairs=pairs)
                for kind, value, ticks, pairs in [
                    ("camera", "13830", 7711, 66), ("input", "active", 9929, 130),
                    ("input", "waiting", 46147, 1275), ("camera", "9602", 46187, 1275),
                    ("session", "runtime_ready", 47881, 1323), ("camera", "9602", 47957, 1323),
                    ("session", "rendering", 47991, 1324), ("camera", "87812", 48923, 1350),
                    ("session", "runtime_ready", 49024, 1350), ("camera", "87812", 49044, 1350),
                    ("session", "rendering", 49141, 1351), ("input", "active", 51262, 1416)]]
        timeline = dict(events=rows, ticks_per_second=1000)
        check_handoff(log, timeline=timeline)
        with self.assertRaises(ValueError):
            check_handoff(log)
        for index, change in ((8, dict(value="rendering")), (9, dict(value="87813")),
                              (9, dict(generation=2)), (10, dict(submitted_pairs=1350)),
                              (11, dict(ticks=51043)), (8, dict(kind="input", value="active"))):
            altered = rows.copy()
            altered[index] = rows[index] | change
            with self.subTest(index=index, change=change), self.assertRaises(ValueError):
                check_handoff(log, timeline=timeline | dict(events=altered))

    def test_handoff_requires_release_before_loading_and_clean_stop(self):
        lines = ["CAMERA selected=Main Camera depth=-1", diagnostic(0), diagnostic(0),
                 diagnostic(0, "menu_confirm"), "CAMERA selected=LoadingCamera depth=0",
                 "CAMERA selected=ActualCamera depth=-1", diagnostic(1),
                 diagnostic(1, "session_disabled"), diagnostic(2), diagnostic(2, "session_disabled")]
        log = "\n".join(lines)
        check_handoff(log)
        observed = log.replace("declared-trigger-confirm", "observed-trigger-axis1-confirm")
        check_handoff(observed, observed=True)
        seven = observed.replace("confirm-v1", "confirm-pause-v1").replace("channelCount=6", "channelCount=7")
        check_handoff(seven, pause=True)
        nine = seven.replace("pause-v1", "pause-menu-v1").replace("channelCount=7", "channelCount=9")
        check_handoff(nine, menu=True)
        dropout = nine.replace("reason=session_disabled", "reason=tracking_lost", 1)
        check_handoff(dropout, menu=True, tracking_loss=True)
        with self.assertRaises(ValueError):
            check_handoff(dropout, menu=True)
        with self.assertRaises(ValueError):
            check_handoff(nine, menu=True, tracking_loss=True)
        for wrong in (seven, nine.replace("channelCount=9", "channelCount=7"), observed):
            with self.assertRaises(ValueError):
                check_handoff(wrong, menu=True)
        with self.assertRaises(ValueError):
            check_handoff(observed, pause=True)
        with self.assertRaises(ValueError):
            check_handoff(seven, observed=True)
        with self.assertRaises(ValueError):
            check_handoff(observed)
        with self.assertRaises(ValueError):
            check_handoff(log, observed=True)
        pending = (diagnostic(0).replace("status=active", "status=waiting_neutral")
                   .replace("reason= ", "reason=neutral_pair_admission_pending ")
                   .replace("neutralReads=3", "neutralReads=1").replace("addAttempts=1", "addAttempts=0")
                   .replace("owned_active", "not_created") + " publicUpdateFeedsReturned=0 expiryRecovery=False")
        check_handoff("\n".join(lines[:1] + [pending] + lines[1:]))
        for bad in (pending.replace("addAttempts=0", "addAttempts=1"),
                    pending.replace("resumeCount=0", "resumeCount=1"),
                    pending.replace("publicUpdateFeedsReturned=0", "publicUpdateFeedsReturned=1"),
                    pending.replace("expiryRecovery=False", "expiryRecovery=True")):
            with self.assertRaises(ValueError):
                check_handoff("\n".join(lines[:1] + [bad] + lines[1:]))
        with self.assertRaises(ValueError):
            check_handoff("\n".join(lines[:2] + [pending] + lines[2:]))
        for invalid in (log.replace("neutralReads=3", "neutralReads=2", 1),
                        log.replace("owned_resources_removed", "cleanup_unconfirmed", 1),
                        log.replace("resumeCount=2", "resumeCount=1"),
                        "\n".join(lines[:3] + [lines[4], lines[3]] + lines[5:]),
                        "\n".join(lines[:-1] + [diagnostic(2, "source_expired_or_clock_invalid")])):
            with self.assertRaises(ValueError):
                check_handoff(invalid)
