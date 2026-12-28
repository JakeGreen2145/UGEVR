"""Unit tests for tools/gpu_run.py self-verifying GPU runner."""

from __future__ import annotations

import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

from tools import gpu_run


def _init_clean_repo(path: Path) -> str:
    path.mkdir(parents=True, exist_ok=True)
    subprocess.run(["git", "init", "-q"], cwd=str(path), check=True)
    subprocess.run(["git", "config", "user.email", "test@example.com"], cwd=str(path), check=True)
    subprocess.run(["git", "config", "user.name", "Test User"], cwd=str(path), check=True)
    (path / "README.md").write_text("test\n", encoding="utf-8")
    subprocess.run(["git", "add", "README.md"], cwd=str(path), check=True)
    subprocess.run(["git", "commit", "-q", "-m", "init"], cwd=str(path), check=True)
    return subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=str(path), text=True).strip()


class GpuRunTests(unittest.TestCase):
    def setUp(self):
        self._tmp = tempfile.TemporaryDirectory()
        self.root = Path(self._tmp.name)
        self.repo = self.root / "repo"
        self.head = _init_clean_repo(self.repo)
        self.queue_path = self.root / "queue.json"
        self.game_copy = self.root / "clean-game-copy"
        self.game_copy.mkdir()

    def tearDown(self):
        self._tmp.cleanup()

    def test_clean_game_copy_rejects_steamapps_common_and_missing_dir(self):
        steam_dir = self.root / "SteamLibrary" / "steamapps" / "common" / "Firewatch"
        steam_dir.mkdir(parents=True)
        ok, msg = gpu_run.check_clean_game_copy(steam_dir)
        self.assertFalse(ok)
        self.assertIn("steamapps", msg.lower())

        ok_missing, _ = gpu_run.check_clean_game_copy(self.root / "does-not-exist")
        self.assertFalse(ok_missing)

        ok_clean, _ = gpu_run.check_clean_game_copy(self.game_copy)
        self.assertTrue(ok_clean)

    def test_isolated_saves_restores_original_bytes_after_mutation_and_exception(self):
        save_dir = self.root / "saves"
        save_dir.mkdir()
        (save_dir / "slot1.sav").write_bytes(b"original-save-payload")
        (save_dir / "sub").mkdir()
        (save_dir / "sub" / "meta.json").write_text('{"slot":1}\n', encoding="utf-8")

        with self.assertRaises(RuntimeError):
            with gpu_run.isolated_saves(save_dir) as state:
                # Inside isolation, original files were cleared
                self.assertEqual(list(save_dir.iterdir()), [])
                (save_dir / "slot1.sav").write_bytes(b"corrupted-by-test")
                (save_dir / "new_junk.sav").write_bytes(b"junk")
                raise RuntimeError("simulated crash")

        self.assertTrue(state["restored"])
        self.assertEqual((save_dir / "slot1.sav").read_bytes(), b"original-save-payload")
        self.assertEqual((save_dir / "sub" / "meta.json").read_text(encoding="utf-8"), '{"slot":1}\n')
        self.assertFalse((save_dir / "new_junk.sav").exists())

    def test_purge_raw_dumps_removes_raw_files_and_keeps_summaries(self):
        art = self.root / "artifacts"
        (art / "nested").mkdir(parents=True)
        (art / "compositor-left-1.bmp").write_bytes(b"B" * 128)
        (art / "nested" / "frame.depth").write_bytes(b"D" * 64)
        (art / "nested" / "dump.raw").write_bytes(b"R" * 32)
        (art / "metrics.json").write_text('{"fps": 90}\n', encoding="utf-8")
        (art / "eye-0-1.png").write_bytes(b"PNG")

        purged = gpu_run.purge_raw_dumps(art)
        self.assertEqual(purged["files"], 3)
        self.assertEqual(purged["bytes"], 224)
        self.assertTrue((art / "metrics.json").is_file())
        self.assertTrue((art / "eye-0-1.png").is_file())
        self.assertFalse((art / "compositor-left-1.bmp").exists())

    def test_end_to_end_self_verifying_gpu_run_happy_path(self):
        save_dir = self.root / "saves"
        save_dir.mkdir()
        (save_dir / "profile.sav").write_bytes(b"precious-user-save")
        art = self.root / "artifacts"
        art.mkdir()
        metrics_file = art / "metrics.json"

        script = (
            "from pathlib import Path; import json; "
            f"Path({str(save_dir / 'profile.sav')!r}).write_bytes(b'mutated'); "
            f"Path({str(art / 'raw-frame.bmp')!r}).write_bytes(b'X' * 500); "
            f"Path({str(metrics_file)!r}).write_text(json.dumps({{'fps': 90.0}}), encoding='utf-8')"
        )
        report = gpu_run.run_gpu_job(
            repo=self.repo,
            command=[sys.executable, "-c", script],
            request_id="gpu-happy-1",
            kind="gameplay",
            game_dir=self.game_copy,
            save_dir=save_dir,
            artifact_dir=art,
            metrics_json=metrics_file,
            queue_path=self.queue_path,
        )

        self.assertTrue(report["ok"], report)
        self.assertEqual(report["status"], "passed")
        self.assertEqual(report["queue_action"], "complete")
        self.assertFalse(report["lease_held"])
        self.assertEqual(report["metrics"], {"fps": 90.0})
        self.assertTrue(report["safety_rails"]["clean_game_copy"])
        self.assertTrue(report["safety_rails"]["save_restored"])
        self.assertTrue(report["safety_rails"]["teardown_ok"])
        self.assertEqual(report["safety_rails"]["raw_purged"]["files"], 1)
        self.assertEqual(report["safety_rails"]["raw_purged"]["bytes"], 500)
        # Original save is intact and raw BMP is gone
        self.assertEqual((save_dir / "profile.sav").read_bytes(), b"precious-user-save")
        self.assertFalse((art / "raw-frame.bmp").exists())
        # Queue lease is released
        queue_state = json.loads(self.queue_path.read_text(encoding="utf-8"))
        self.assertIsNone(queue_state["lease"])
        self.assertEqual(queue_state["requests"]["gpu-happy-1"]["status"], "passed")
        md = gpu_run.format_markdown(report)
        self.assertIn("Self-Verifying GPU Run: **PASS**", md)

    def test_preflight_steamapps_rejection_never_touches_queue(self):
        steam_dir = self.root / "steamapps" / "common" / "Game"
        steam_dir.mkdir(parents=True)
        report = gpu_run.run_gpu_job(
            repo=self.repo,
            command=[sys.executable, "-c", "print('should not run')"],
            request_id="gpu-blocked-1",
            game_dir=steam_dir,
            queue_path=self.queue_path,
        )
        self.assertFalse(report["ok"])
        self.assertEqual(report["status"], "preflight_failed")
        self.assertFalse(self.queue_path.exists())

    def test_failing_command_records_fail_restores_saves_and_releases_lease(self):
        save_dir = self.root / "saves"
        save_dir.mkdir()
        (save_dir / "user.sav").write_bytes(b"keep-me")

        report = gpu_run.run_gpu_job(
            repo=self.repo,
            command=[sys.executable, "-c", "import sys; sys.exit(3)"],
            request_id="gpu-fail-1",
            game_dir=self.game_copy,
            save_dir=save_dir,
            queue_path=self.queue_path,
        )
        self.assertFalse(report["ok"])
        self.assertEqual(report["status"], "failed")
        self.assertEqual(report["exit_code"], 3)
        self.assertEqual(report["queue_action"], "fail")
        self.assertFalse(report["lease_held"])
        self.assertTrue(report["safety_rails"]["save_restored"])
        self.assertEqual((save_dir / "user.sav").read_bytes(), b"keep-me")
        queue_state = json.loads(self.queue_path.read_text(encoding="utf-8"))
        self.assertIsNone(queue_state["lease"])

    def test_timeout_terminates_process_tree_and_fails_cleanly(self):
        report = gpu_run.run_gpu_job(
            repo=self.repo,
            command=[sys.executable, "-c", "import time; time.sleep(30)"],
            request_id="gpu-timeout-1",
            timeout_s=1,
            queue_path=self.queue_path,
        )
        self.assertFalse(report["ok"])
        self.assertTrue(report["safety_rails"]["teardown_ok"])
        self.assertFalse(report["lease_held"])
        self.assertTrue(any("timed out" in e for e in report["errors"]))

    def test_initial_backup_failure_never_clears_live_saves(self):
        from unittest import mock

        save_dir = self.root / "saves"
        save_dir.mkdir()
        (save_dir / "precious.sav").write_bytes(b"untouched-original")

        with mock.patch.object(gpu_run, "_copy_tree_contents", side_effect=OSError("disk full")):
            with self.assertRaises(OSError):
                with gpu_run.isolated_saves(save_dir):
                    pass

        self.assertEqual((save_dir / "precious.sav").read_bytes(), b"untouched-original")

    def test_failed_or_blocked_restore_preserves_backup_directory(self):
        import shutil

        save_dir = self.root / "saves"
        save_dir.mkdir()
        (save_dir / "slot1.sav").write_bytes(b"original-bytes")

        with gpu_run.isolated_saves(save_dir) as state:
            (save_dir / "slot1.sav").write_bytes(b"disposable-run")
            state["block_restore_reason"] = "stray processes remain: Game.exe"

        self.assertFalse(state["restored"])
        self.assertIn("stray processes remain", state["error"])
        preserved = state.get("backup_preserved")
        self.assertIsNotNone(preserved)
        preserved_path = Path(preserved)
        try:
            self.assertTrue((preserved_path / "original" / "slot1.sav").is_file())
            self.assertEqual(
                (preserved_path / "original" / "slot1.sav").read_bytes(),
                b"original-bytes",
            )
        finally:
            shutil.rmtree(preserved_path, ignore_errors=True)

    def test_stray_process_check_runs_before_save_restoration(self):
        import shutil
        from unittest import mock

        save_dir = self.root / "saves"
        save_dir.mkdir()
        (save_dir / "profile.sav").write_bytes(b"original-profile")

        with mock.patch.object(gpu_run, "find_stray_processes", return_value=["StrayGame.exe"]):
            report = gpu_run.run_gpu_job(
                repo=self.repo,
                command=[sys.executable, "-c", "print('done')"],
                request_id="gpu-stray-1",
                game_dir=self.game_copy,
                save_dir=save_dir,
                watch_processes=["StrayGame.exe"],
                queue_path=self.queue_path,
            )

        self.assertFalse(report["ok"])
        self.assertEqual(report["safety_rails"]["stray_processes"], ["StrayGame.exe"])
        self.assertFalse(report["safety_rails"]["save_restored"])
        preserved = report["safety_rails"].get("backup_preserved")
        self.assertIsNotNone(preserved)
        preserved_path = Path(preserved)
        try:
            self.assertEqual(
                (preserved_path / "original" / "profile.sav").read_bytes(),
                b"original-profile",
            )
        finally:
            shutil.rmtree(preserved_path, ignore_errors=True)

    def test_find_stray_processes_raises_on_nonzero_exit(self):
        from unittest import mock

        fake_proc = subprocess.CompletedProcess(args=["tasklist"], returncode=1, stdout="", stderr="access denied")
        with mock.patch.object(subprocess, "run", return_value=fake_proc):
            with self.assertRaises(OSError):
                gpu_run.find_stray_processes(["Firewatch.exe"])

    def test_require_explicit_allow_blocks_restore_and_preserves_backup_on_keyboard_interrupt(self):
        import shutil

        save_dir = self.root / "saves"
        save_dir.mkdir()
        (save_dir / "slot1.sav").write_bytes(b"original-interrupt-safe")

        state_holder: dict = {}
        with self.assertRaises(KeyboardInterrupt):
            with gpu_run.isolated_saves(save_dir, require_explicit_allow=True) as state:
                state_holder = state
                (save_dir / "slot1.sav").write_bytes(b"in-flight-write")
                raise KeyboardInterrupt("simulated interrupt")

        self.assertFalse(state_holder["restored"])
        self.assertEqual((save_dir / "slot1.sav").read_bytes(), b"in-flight-write")
        preserved = state_holder.get("backup_preserved")
        self.assertIsNotNone(preserved)
        preserved_path = Path(preserved)
        try:
            self.assertEqual(
                (preserved_path / "original" / "slot1.sav").read_bytes(),
                b"original-interrupt-safe",
            )
        finally:
            shutil.rmtree(preserved_path, ignore_errors=True)

    def test_process_inventory_failure_blocks_save_restore_and_preserves_backup(self):
        import shutil
        from unittest import mock

        save_dir = self.root / "saves"
        save_dir.mkdir()
        (save_dir / "profile.sav").write_bytes(b"original-profile-2")

        with mock.patch.object(gpu_run, "find_stray_processes", side_effect=OSError("tasklist failed")):
            report = gpu_run.run_gpu_job(
                repo=self.repo,
                command=[sys.executable, "-c", "print('ok')"],
                request_id="gpu-inv-fail-1",
                game_dir=self.game_copy,
                save_dir=save_dir,
                watch_processes=["Game.exe"],
                queue_path=self.queue_path,
            )

        self.assertFalse(report["ok"])
        self.assertFalse(report["safety_rails"]["save_restored"])
        self.assertTrue(any("tasklist failed" in e for e in report["errors"]))
        preserved = report["safety_rails"].get("backup_preserved")
        self.assertIsNotNone(preserved)
        preserved_path = Path(preserved)
        try:
            self.assertEqual(
                (preserved_path / "original" / "profile.sav").read_bytes(),
                b"original-profile-2",
            )
        finally:
            shutil.rmtree(preserved_path, ignore_errors=True)

    def test_extract_frame_time_baseline_from_json_and_logs(self):
        art = self.root / "ft-artifacts"
        art.mkdir()
        (art / "frame-time-baseline.json").write_text(
            json.dumps({
                "avg_ms": 11.11,
                "fps": 90.01,
                "p50_ms": 11.05,
                "p95_ms": 12.20,
                "p99_ms": 13.45,
                "sample_count": 300,
                "total_samples": 1200,
                "vr_pairs_fps": 45.0, "vr_pair_avg_ms": 22.22, "vr_pair_samples": 150,
            }),
            encoding="utf-8",
        )
        extracted = gpu_run.extract_frame_time_baseline(artifact_dir=art)
        self.assertIsNotNone(extracted)
        self.assertEqual(extracted["fps"], 90.01)
        self.assertEqual(extracted["avg_ms"], 11.11)
        self.assertEqual(extracted["p50_ms"], 11.05)
        self.assertEqual(extracted["p95_ms"], 12.2)
        self.assertEqual(extracted["p99_ms"], 13.45)
        self.assertEqual(extracted["sample_count"], 300)
        summary = gpu_run.format_frame_time_summary(extracted)
        self.assertEqual(
            summary,
            "90.01 FPS | avg 11.11 / p50 11.05 / p95 12.20 / p99 13.45 ms (300 samples)",
        )

        # Log fallback picks the latest FRAME_TIME_BASELINE line
        log_text = (
            "[Info   : Unity] FRAME_TIME_BASELINE sample_count=60 fps=60.00 avg_ms=16.67 p50_ms=16.50 p95_ms=18.00 p99_ms=19.50\n"
            "[Info   : Unity] FRAME_TIME_BASELINE sample_count=240 total_samples=300 fps=89.50 avg_ms=11.17 p50_ms=11.10 p95_ms=11.90 p99_ms=12.80 "
            "vr_pairs_fps=44.75 vr_pair_avg_ms=22.35 vr_pair_p50_ms=22.20 vr_pair_p95_ms=23.80 vr_pair_samples=120\n"
        )
        parsed = gpu_run.parse_frame_time_log(log_text, source="LogOutput.log")
        self.assertIsNotNone(parsed)
        self.assertEqual(parsed["sample_count"], 240)
        self.assertEqual(parsed["total_samples"], 300)
        self.assertEqual(parsed["fps"], 89.5)
        self.assertEqual(parsed["p99_ms"], 12.8)

    def test_gpu_run_exports_env_path_and_formats_frame_time_in_markdown(self):
        art = self.root / "ft-run-artifacts"
        art.mkdir()
        script = (
            "import os, json; from pathlib import Path; "
            "p = Path(os.environ['UGEVR_FRAME_TIME_METRICS_PATH']); "
            "p.write_text(json.dumps({"
            "'fps': 72.0, 'avg_ms': 13.89, 'p50_ms': 13.80, 'p95_ms': 14.50, 'p99_ms': 15.25, 'sample_count': 180"
            "}), encoding='utf-8')"
        )
        report = gpu_run.run_gpu_job(
            repo=self.repo,
            command=[sys.executable, "-c", script],
            request_id="gpu-ft-1",
            game_dir=self.game_copy,
            artifact_dir=art,
            queue_path=self.queue_path,
        )
        self.assertTrue(report["ok"], report)
        self.assertIsNotNone(report["frame_time"])
        self.assertEqual(report["frame_time"]["fps"], 72.0)
        self.assertEqual(report["frame_time"]["p95_ms"], 14.5)
        md = gpu_run.format_markdown(report)
        self.assertIn(
            "72.00 FPS | avg 13.89 / p50 13.80 / p95 14.50 / p99 15.25 ms (180 samples)",
            md,
        )

    def test_openvr_cadence_and_budget_from_retained_rows(self):
        # Original warmup rows 1, 14, and 15 from the #1075 simulator log.
        rows = [
            'UGEVR_D3D12_BUDGET generation=3 frame=1 warmupSpacingFloorMs=0 priorOutcomeToPoseCallMs=-1.000 waitGetPosesMs=0.340 poseReturnToOutcomeMs=724.307 compositorIndex=910 compositorSample=0 preSubmitGpuMs=-1.000 compositorGpuMs=-1.000 totalRenderGpuMs=-1.000 compositorSubmitCpuMs=-1.000',
            'UGEVR_D3D12_BUDGET generation=3 frame=14 warmupSpacingFloorMs=33 priorOutcomeToPoseCallMs=35.435 waitGetPosesMs=0.028 poseReturnToOutcomeMs=22.948 compositorIndex=924 compositorSample=1 preSubmitGpuMs=12.860 compositorGpuMs=1.501 totalRenderGpuMs=14.387 compositorSubmitCpuMs=0.449',
            'UGEVR_D3D12_BUDGET generation=3 frame=15 warmupSpacingFloorMs=33 priorOutcomeToPoseCallMs=35.455 waitGetPosesMs=0.028 poseReturnToOutcomeMs=24.152 compositorIndex=925 compositorSample=1 preSubmitGpuMs=17.660 compositorGpuMs=0.203 totalRenderGpuMs=17.888 compositorSubmitCpuMs=0.477',

        ]
        art = self.root / "openvr-receipts"
        art.mkdir()
        metrics = art / "metrics.json"
        log = art / "player.log"
        data = {"basis": "focused compositor sample intervals", "fps": 17.069033, "sample_count": 11}
        script = (
            "from pathlib import Path; "
            f"Path({str(metrics)!r}).write_text({json.dumps(data)!r}, encoding='utf-8'); "
            f"Path({str(log)!r}).write_text({chr(10).join(rows)!r}, encoding='utf-8')"
        )

        def run(request, command):
            return gpu_run.run_gpu_job(
                repo=self.repo, command=[sys.executable, "-c", command], request_id=request,
                queue_path=self.queue_path, artifact_dir=art, metrics_json=metrics,
            )

        report = run("gpu-openvr-budget", script)
        self.assertTrue(report["ok"], report)
        self.assertEqual(report["frame_time"]["basis"], data["basis"])
        budget = report["openvr_budget"]
        self.assertEqual(budget["warmupSpacingFloorMs"], {"median_ms": 33.0, "samples": 2})
        self.assertEqual(budget["waitGetPosesMs"], {"median_ms": 0.028, "samples": 3})
        self.assertEqual(budget["priorOutcomeToPoseCallMs"], {"median_ms": 35.445, "samples": 2})
        self.assertEqual(budget["preSubmitGpuMs"], {"median_ms": 15.26, "samples": 2})
        summary = gpu_run.format_markdown(report)
        self.assertIn("Paced fixture cadence (focused compositor sample intervals): `17.07 FPS", summary)
        self.assertIn("WaitGetPoses 0.028 ms (n=3)", summary)
        self.assertIn("Historical OpenVR timing, may overlap host intervals (medians): pre-submit GPU 15.260 ms (n=2)", summary)
        stale = run("gpu-openvr-stale-budget", "pass")
        self.assertTrue(stale["ok"], stale)
        self.assertNotIn("openvr_budget", stale)

    def test_non_finite_sample_count_never_strands_gpu_lease(self):
        art = self.root / "ft-nonfinite"
        art.mkdir()
        metrics_file = art / "metrics.json"
        # JSON allows 1e999 in Python's json.loads (parsed as float('inf')).
        metrics_file.write_text(
            '{"fps": 90.0, "avg_ms": 11.11, "p50_ms": 11.0, "p95_ms": 12.0, "p99_ms": 13.0, "sample_count": 1e999}',
            encoding="utf-8",
        )
        self.assertIsNone(gpu_run._as_int(float("inf")))
        self.assertIsNone(gpu_run._as_int(float("nan")))
        self.assertIsNone(gpu_run._as_int(1e999))

        report = gpu_run.run_gpu_job(
            repo=self.repo,
            command=[sys.executable, "-c", "print('ok')"],
            request_id="gpu-nonfinite-1",
            game_dir=self.game_copy,
            artifact_dir=art,
            metrics_json=metrics_file,
            queue_path=self.queue_path,
        )
        self.assertTrue(report["ok"], report)
        self.assertFalse(report["lease_held"])
        self.assertIsNotNone(report["frame_time"])
        self.assertIsNone(report["frame_time"]["sample_count"])
        queue_state = json.loads(self.queue_path.read_text(encoding="utf-8"))
        self.assertIsNone(queue_state["lease"])

    def test_reused_artifact_dir_ignores_stale_baseline_and_prefers_current_run(self):
        art = self.root / "ft-reused"
        art.mkdir()
        # Pre-existing stale baseline and log from an earlier run in the same directory.
        (art / "frame-time-baseline.json").write_text(
            json.dumps({
                "fps": 30.0, "avg_ms": 33.33, "p50_ms": 33.0, "p95_ms": 35.0, "p99_ms": 40.0, "sample_count": 50,
            }),
            encoding="utf-8",
        )
        (art / "LogOutput.log").write_text(
            "FRAME_TIME_BASELINE sample_count=50 fps=30.00 avg_ms=33.33 p50_ms=33.00 p95_ms=35.00 p99_ms=40.00\n",
            encoding="utf-8",
        )

        # Case 1: New run emits no frame-time data -> must NOT attribute stale 30 FPS.
        report_none = gpu_run.run_gpu_job(
            repo=self.repo,
            command=[sys.executable, "-c", "print('no metrics')"],
            request_id="gpu-reused-none",
            game_dir=self.game_copy,
            artifact_dir=art,
            queue_path=self.queue_path,
        )
        self.assertTrue(report_none["ok"], report_none)
        self.assertIsNone(report_none["frame_time"])

        # Case 2: New run emits current stdout FRAME_TIME_BASELINE -> must attribute 90 FPS, not stale 30 FPS.
        report_stdout = gpu_run.run_gpu_job(
            repo=self.repo,
            command=[
                sys.executable,
                "-c",
                "print('FRAME_TIME_BASELINE sample_count=120 fps=90.00 avg_ms=11.11 p50_ms=11.00 p95_ms=11.90 p99_ms=12.50')",
            ],
            request_id="gpu-reused-stdout",
            game_dir=self.game_copy,
            artifact_dir=art,
            queue_path=self.queue_path,
        )
        self.assertTrue(report_stdout["ok"], report_stdout)
        self.assertIsNotNone(report_stdout["frame_time"])
        self.assertEqual(report_stdout["frame_time"]["fps"], 90.0)
        self.assertEqual(report_stdout["frame_time"]["source"], "stdout")

        # Case 3: New run appends an unrelated line to the pre-existing log file -> must NOT attribute old 30 FPS.
        log_path = art / "LogOutput.log"
        report_append_noise = gpu_run.run_gpu_job(
            repo=self.repo,
            command=[
                sys.executable,
                "-c",
                f"open({str(log_path)!r}, 'a', encoding='utf-8').write('unrelated runtime line\\n')",
            ],
            request_id="gpu-reused-append-noise",
            game_dir=self.game_copy,
            artifact_dir=art,
            queue_path=self.queue_path,
        )
        self.assertTrue(report_append_noise["ok"], report_append_noise)
        self.assertIsNone(report_append_noise["frame_time"])

        # Case 4: New run appends a fresh FRAME_TIME_BASELINE to the same log file -> must attribute 120 FPS.
        report_append_fresh = gpu_run.run_gpu_job(
            repo=self.repo,
            command=[
                sys.executable,
                "-c",
                f"open({str(log_path)!r}, 'a', encoding='utf-8').write("
                "'FRAME_TIME_BASELINE sample_count=240 fps=120.00 avg_ms=8.33 p50_ms=8.30 p95_ms=8.90 p99_ms=9.40\\n')",
            ],
            request_id="gpu-reused-append-fresh",
            game_dir=self.game_copy,
            artifact_dir=art,
            queue_path=self.queue_path,
        )
        self.assertTrue(report_append_fresh["ok"], report_append_fresh)
        self.assertIsNotNone(report_append_fresh["frame_time"])
        self.assertEqual(report_append_fresh["frame_time"]["fps"], 120.0)

        # Case 5: New run replaces (rewrites) the log file with a longer file whose baseline is near offset 0
        # -> prefix SHA-256 mismatch forces scanning from offset 0 and attributes 144 FPS.
        padding = "x" * (log_path.stat().st_size + 256)
        report_replaced = gpu_run.run_gpu_job(
            repo=self.repo,
            command=[
                sys.executable,
                "-c",
                f"open({str(log_path)!r}, 'w', encoding='utf-8').write("
                "'FRAME_TIME_BASELINE sample_count=300 fps=144.00 avg_ms=6.94 p50_ms=6.90 p95_ms=7.20 p99_ms=7.60\\n' + "
                f"{padding!r} + '\\n')",
            ],
            request_id="gpu-reused-replaced",
            game_dir=self.game_copy,
            artifact_dir=art,
            queue_path=self.queue_path,
        )
        self.assertTrue(report_replaced["ok"], report_replaced)
        self.assertIsNotNone(report_replaced["frame_time"])
        self.assertEqual(report_replaced["frame_time"]["fps"], 144.0)


if __name__ == "__main__":
    unittest.main()
