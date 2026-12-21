"""Filesystem fault injection. No user profile, game, or SteamVR access."""
from contextlib import nullcontext
import hashlib
import json
import os
from pathlib import Path
import shutil
import sys
import subprocess
import tempfile
import unittest
from unittest.mock import patch

from diagnostics import smoke_saves as saves


RUN = "smoke-" + "a"*32


class DisposablePreflightChecks(unittest.TestCase):
    SID = "S-1-5-21-1-2-3-1002"
    PERSONAL = "S-1-5-21-1-2-3-1001"

    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name).resolve()
        self.low = self.root / "Users/Test/AppData/LocalLow"
        self.publisher = self.low / "CampoSanto"
        self.publisher.mkdir(parents=True)
        self.seed = self.root / "approved/saves"
        self.seed.mkdir(parents=True)
        (self.seed / "slot").write_bytes(b"staged fixture")
        self.approval_path = self.root / "approved/allow.json"
        self.approval = dict(purpose="firewatch-disposable-profile-preflight", sid=self.SID,
                             personal_sids=[self.PERSONAL], local_low=str(self.low), seed=str(self.seed))
        fixture = (*saves.FIXTURES["Firewatch"][:2], saves.digest(saves.inventory(self.seed)))
        for patcher in (patch.dict(saves.FIXTURES, Firewatch=fixture),
                        patch.object(saves, "local_low", return_value=self.low),
                        patch.object(saves, "effective_windows_sid", return_value=self.SID)):
            patcher.start()
            self.addCleanup(patcher.stop)

    def preflight(self):
        raw = json.dumps(self.approval).encode()
        self.approval_path.write_bytes(raw)
        return saves.disposable_firewatch_preflight(self.approval_path, hashlib.sha256(raw).hexdigest())

    def test_reads_only_approved_seed_even_without_live_game_directory(self):
        inventory = saves.inventory
        with patch.object(saves, "inventory", wraps=inventory) as read_inventory:
            result = self.preflight()
        read_inventory.assert_called_once_with(self.seed)
        self.assertEqual(result["scope"], "profile-and-staged-seed-only")
        self.assertFalse((self.publisher / "Firewatch").exists())

    def test_refuses_personal_wrong_account_and_wrong_known_folder_without_seed_read(self):
        self.low.with_name("other").mkdir()
        for actual, excluded, low, error in (
                (self.PERSONAL, [self.PERSONAL], self.low, "outside approval"),
                (self.SID, [self.SID], self.low, "personal"),
                (self.SID, [self.PERSONAL], self.low.with_name("other"), "Known Folder"),
                (self.SID, [self.PERSONAL, self.PERSONAL], self.low, "explicit personal SID")):
            with self.subTest(actual=actual, excluded=excluded, low=low), \
                    patch.object(saves, "effective_windows_sid", return_value=actual), \
                    patch.object(saves, "inventory") as inventory:
                self.approval.update(personal_sids=excluded, local_low=str(low))
                with self.assertRaisesRegex(ValueError, error):
                    self.preflight()
                inventory.assert_not_called()

    def test_outer_wilds_requires_its_own_approval_and_seed(self):
        purpose = "outer-wilds-disposable-profile-preflight"
        outer_seed = self.seed.with_name("SteamSaves")
        outer_seed.mkdir()
        (outer_seed / "slot").write_bytes(b"staged Outer Wilds fixture")
        fixture = (*saves.FIXTURES["OuterWilds"][:2], saves.digest(saves.inventory(outer_seed)))
        self.approval["seed"] = str(outer_seed)

        def run():
            raw = json.dumps(self.approval).encode()
            self.approval_path.write_bytes(raw)
            return saves.disposable_profile_preflight(purpose, self.approval_path, hashlib.sha256(raw).hexdigest())

        with patch.object(saves, "inventory") as read:
            with self.assertRaisesRegex(ValueError, "Wrong approval scope"):
                run()
            read.assert_not_called()
        self.approval["purpose"] = purpose
        with patch.dict(saves.FIXTURES, OuterWilds=fixture), patch.object(saves, "inventory", wraps=saves.inventory) as read:
            self.assertEqual(run()["fixture"], fixture[2])
            read.assert_called_once_with(outer_seed)
            self.approval["seed"] = str(self.seed)
            with self.assertRaisesRegex(ValueError, "Unverified disposable fixture"):
                run()
            read.assert_called_once_with(outer_seed)

    def test_refuses_stale_transaction_before_seed_read(self):
        pending = self.publisher / ".ugevr-smoke-pending"
        pending.mkdir()
        marker = pending / "owner.json"
        marker.write_bytes(b"preserve this journal")
        with patch.object(saves, "inventory") as inventory, self.assertRaisesRegex(ValueError, "Pending"):
            self.preflight()
        inventory.assert_not_called()
        self.assertEqual(marker.read_bytes(), b"preserve this journal")

    def test_refuses_seed_under_profiles_and_modified_seed(self):
        excluded = self.root / "Users/Sibling/fixture/saves"
        excluded.mkdir(parents=True)
        self.approval["seed"] = str(excluded)
        with patch.object(saves, "inventory") as inventory, self.assertRaisesRegex(ValueError, "outside the profile"):
            self.preflight()
        inventory.assert_not_called()
        self.approval["seed"] = str(self.seed)
        (self.seed / "slot").write_bytes(b"changed")
        with self.assertRaisesRegex(ValueError, "Unverified disposable fixture"):
            self.preflight()

    def test_refuses_approval_in_sibling_profile_before_read(self):
        path = self.root / "Users/Sibling/approval.json"
        path.parent.mkdir()
        path.touch()
        with patch.object(Path, "read_bytes") as read:
            with self.assertRaisesRegex(ValueError, "outside the profile"):
                saves.disposable_firewatch_preflight(path, "0" * 64)
        read.assert_not_called()

    def test_refuses_canonical_identity_mismatch_before_content_reads(self):
        self.approval_path.touch()
        resolve = Path.resolve
        cases = (
            (self.approval_path, self.root / "Users/Sibling/approval.json", "approval"),
            (self.seed, Path("Q:/approved/saves"), "seed"),
            (self.low, self.root / "Users/Sibling/AppData/LocalLow", "profile"),
        )
        for original, alias, phase in cases:
            def resolve_identity(path, *args, **kwargs):
                return alias if path == original else resolve(path, *args, **kwargs)

            with self.subTest(phase=phase), patch.object(Path, "resolve", resolve_identity), \
                    patch.object(saves, "inventory") as inventory:
                with self.assertRaisesRegex(ValueError, "alias or ambiguous volume"):
                    if phase == "seed":
                        self.preflight()
                    else:
                        with patch.object(Path, "read_bytes", side_effect=AssertionError("approval bytes read")):
                            saves.disposable_firewatch_preflight(self.approval_path, "0" * 64)
                inventory.assert_not_called()

    def test_refuses_unsupported_windows_spellings_before_metadata(self):
        if os.name != "nt":
            self.skipTest("Windows path grammar")
        for raw in (
                r"\server\share\approval.json", r"\\?\C:\stage\approval.json",
                r"\\.\C:\stage\approval.json", r"C:stage\approval.json",
                r"C:\stage\..\approval.json", r"C:\stage\.\approval.json",
                r"C:\stage\approval.json:stream", r"C:\stage\approval.json.",
                r"C:\stage \approval.json", r"C:\stage\AUX.txt",
                r"C:\STAGIN~1\approval.json", "C:\\"):
            with self.subTest(raw=raw), patch.object(saves, "directory") as inspect_dir:
                with self.assertRaisesRegex(ValueError, "plain absolute|Unsupported Windows"):
                    saves.canonical_profile_path(raw, file=True)
                inspect_dir.assert_not_called()

    def test_refuses_unpinned_or_ambiguous_approval(self):
        approval = json.dumps(self.approval).encode()
        ambiguous = approval[:-1] + b', "sid": "another"}'
        for raw, digest, error in ((approval, "0" * 64, "digest mismatch"),
                                   (ambiguous, hashlib.sha256(ambiguous).hexdigest(), "Ambiguous")):
            self.approval_path.write_bytes(raw)
            with patch.object(saves, "inventory") as inventory, self.assertRaisesRegex(ValueError, error):
                saves.disposable_firewatch_preflight(self.approval_path, digest)
            inventory.assert_not_called()


class RestoreProofChecks(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.base = Path(temp.name).resolve()
        self.phase = self.base / "save-restore-prelaunch"
        self.attempt = self.base / "save-restore-worker-attempt"
        self.session = self.base / "session"

    def test_affirmative_prelaunch_and_contradictory_phase(self):
        with self.assertRaisesRegex(ValueError, "Missing original controller session"):
            saves.restore_proof(self.base, "Firewatch")
        self.phase.write_bytes(b"Firewatch")
        self.assertIsNone(saves.restore_proof(self.base, "Firewatch"))
        self.session.mkdir()
        with self.assertRaisesRegex(ValueError, "conflicts"):
            saves.restore_proof(self.base, "Firewatch")
        self.attempt.write_bytes(b"Firewatch")
        with self.assertRaisesRegex(ValueError, "restore phase"):
            saves.restore_proof(self.base, "Firewatch")

    # Synthetic records emitted by controller/UGEVR.Controller/Protocol.cs FlatYaml.Write.
    LAUNCH = r"""run_id: "synthetic-run"
state: "active"
owned_process: "true"
executable: "C:\\UGEVR Synthetic\\Firewatch\\Firewatch.exe"
executable_sha256: "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
process_id: "123"
process_start_utc_ticks: "638000000000000000"
live_Tracking_UnitsPerMeter: "1.25"
live_Tracking_RetainGamePitchAndRoll: "true"
"""
    STOP = r"""run_id: "synthetic-run"
state: "stopped"
owned_process: "true"
executable: "C:\\UGEVR Synthetic\\Firewatch\\Firewatch.exe"
executable_sha256: "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
process_id: "123"
process_start_utc_ticks: "638000000000000000"
live_Tracking_UnitsPerMeter: "1.25"
live_Tracking_RetainGamePitchAndRoll: "true"
process_alive: "false"
cleanup_complete: "true"
deployment_restored: "true"
"""

    def write_wire(self, path, data):
        actual = json.dumps(str(self.base / "Firewatch/Firewatch.exe"))
        original = json.dumps(r"C:\UGEVR Synthetic\Firewatch\Firewatch.exe")
        self.assertIn(original, data)
        path.write_text(data.replace(original, actual), encoding="utf8")

    def test_legacy_and_attempted_restore_require_exact_terminal_receipt(self):
        self.session.mkdir()
        self.write_wire(self.session / "receipt.yaml", self.LAUNCH)
        for source in (self.session / "stop.txt", self.base / "timeout-stop.yaml"):
            with self.assertRaisesRegex(ValueError, "exact player exit"):
                saves.restore_proof(self.base, "Firewatch")
            for wire in (self.STOP.replace('638000000000000000', '638000000000000001'),
                         self.STOP.replace('process_alive: "false"', 'process_alive: "true"')):
                self.write_wire(source, wire)
                with self.assertRaisesRegex(ValueError, "exact player exit"):
                    saves.restore_proof(self.base, "Firewatch")
            self.write_wire(source, self.STOP)
            self.assertEqual(saves.restore_proof(self.base, "Firewatch"), 123)
            self.attempt.write_bytes(b"Firewatch")
            self.assertEqual(saves.restore_proof(self.base, "Firewatch"), 123)
            source.unlink()
        for wire in (self.LAUNCH.replace('process_id: "123"', 'process_id: "2147483648"'),
                     self.LAUNCH.replace('process_id: "123"', 'process_id: 123'),
                     self.LAUNCH + 'process_id: "123"\n'):
            self.write_wire(self.session / "receipt.yaml", wire)
            with self.assertRaises(ValueError):
                saves.restore_proof(self.base, "Firewatch")

    @unittest.skipUnless(os.name == "nt", "Windows restore operation")
    def test_restore_operation_checks_proof_and_process_scope_before_opening_account(self):
        self.attempt.write_bytes(b"Firewatch")
        self.session.mkdir()
        launch = self.session / "receipt.yaml"
        stop = self.session / "stop.txt"
        self.write_wire(launch, self.LAUNCH)
        evidence = self.base / "test-repo/evidence"
        evidence.mkdir(parents=True)
        scope = evidence / RUN
        scope.mkdir()
        self.attempt.rename(scope / self.attempt.name)
        self.session.rename(scope / self.session.name)
        self.base = scope
        launch = scope / "session/receipt.yaml"
        stop = scope / "session/stop.txt"
        self.write_wire(launch, self.LAUNCH)
        own = dict(ProcessId=os.getpid(), Name="python.exe", CommandLine=RUN)
        cases = (
            (False, [own], "exact player exit"),
            (True, [], "scope unavailable"),
            (True, [own, dict(ProcessId=123, Name="unrecognized.exe", CommandLine="fixture")], "occupied"),
            (True, [own, dict(ProcessId=124, Name="python.exe", CommandLine=RUN)], "occupied"),
            (True, [own, dict(ProcessId=124, Name="powershell.exe", CommandLine=None)], "uncertain"),
            (True, [own], None),
        )
        for have_stop, rows, error in cases:
            if have_stop:
                self.write_wire(stop, self.STOP)
            with self.subTest(error=error), patch.object(saves, "__file__", str(self.base.parents[1] / "diagnostics/smoke_saves.py")), \
                    patch.object(saves, "save_phase_mutex", side_effect=nullcontext), \
                    patch.object(saves, "windows_processes", return_value=rows), patch.object(saves, "account") as account:
                if error:
                    with self.assertRaisesRegex(ValueError, error):
                        saves.main("restore", "Firewatch", RUN)
                    account.assert_not_called()
                else:
                    self.assertIs(saves.main("restore", "Firewatch", RUN), account.return_value.restore.return_value)
                    account.return_value.restore.assert_called_once_with(RUN)


class SaveChecks(unittest.TestCase):
    def fixture(self, game="Firewatch"):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        root = Path(temp.name)
        guard = saves.SaveIsolation(root / "LocalLow", root / "fixtures", game)
        guard.seed.mkdir(parents=True)
        (guard.seed / "slot").mkdir()
        (guard.seed / "slot" / "save").write_bytes(b"verified")
        (guard.seed / "empty").mkdir()
        guard.pin = saves.digest(saves.inventory(guard.seed))
        shutil.copytree(guard.seed, guard.live / guard.name)
        (guard.live / "private").write_bytes(b"original only")
        return guard

    def test_disposable_copy_has_distinct_identity_and_original_returns(self):
        for game in saves.FIXTURES:
            guard = self.fixture(game)
            original = saves.directory(guard.live)
            file = guard.live / guard.name / "slot" / "save"
            identity = file.stat().st_ino
            self.assertTrue(guard.prepare(RUN)["isolated"])
            self.assertNotEqual(file.stat().st_ino, identity)
            self.assertFalse((guard.live / "private").exists())
            self.assertTrue(guard.restore(RUN)["restored"])
            self.assertEqual(saves.directory(guard.live), original)
            self.assertEqual(file.stat().st_ino, identity)
            self.assertEqual((guard.live / "private").read_bytes(), b"original only")
            self.assertFalse(guard.pending.exists())

    def test_reject_unverified_account_or_seed_before_swap(self):
        for seed in (True, False):
            guard = self.fixture()
            original = saves.directory(guard.live)
            root = guard.seed if seed else guard.live / guard.name
            (root / "new").write_text("foreign")
            with self.assertRaises(ValueError):
                guard.prepare(RUN)
            self.assertEqual(saves.directory(guard.live), original)
            self.assertFalse(guard.pending.exists())

    def test_inventory_changes_fail_after_restoring_originals_and_retain_copy(self):
        for action in ("add", "remove", "modify", "rename", "directory", "hidden"):
            with self.subTest(action=action):
                guard = self.fixture()
                before = saves.inventory(guard.live)
                guard.prepare(RUN)
                file = guard.live / guard.name / "slot" / "save"
                if action == "add":
                    file.with_name("new").write_text("extra")
                elif action == "remove":
                    file.unlink()
                elif action == "modify":
                    file.write_text("changed!")
                elif action == "rename":
                    file.rename(file.with_name("moved"))
                elif action == "directory":
                    (file.parent / "new").mkdir()
                else:
                    extra = file.with_name(".hidden")
                    extra.touch()
                    if os.name == "nt":
                        subprocess.run(["attrib", "+H", str(extra)], check=True)
                with self.assertRaisesRegex(ValueError, "Originals restored"):
                    guard.restore(RUN)
                self.assertEqual(saves.inventory(guard.live), before)
                self.assertTrue((guard.live.parent / (".ugevr-retained-" + RUN) / "disposable").is_dir())

    def test_recover_after_each_swap_boundary(self):
        for stop_at in range(1, 7):
            with self.subTest(stop_at=stop_at):
                guard = self.fixture()
                original = saves.directory(guard.live)
                real_move = saves.move
                count = 0

                def interrupt(*args):
                    nonlocal count
                    real_move(*args)
                    count += 1
                    if count == stop_at:
                        raise KeyboardInterrupt

                with patch.object(saves, "move", interrupt), self.assertRaises(KeyboardInterrupt):
                    guard.prepare(RUN)
                    guard.restore(RUN)
                if guard.pending.exists():
                    with self.assertRaisesRegex(ValueError, "Pending"):
                        guard.preflight()
                    with self.assertRaisesRegex(ValueError, "owner mismatch"):
                        guard.restore("smoke-" + "b"*32)
                    guard.restore(RUN)
                self.assertEqual(saves.directory(guard.live), original)
                guard.preflight()

    def test_worker_rechecks_save_ownership_and_bytes_before_launch(self):
        guard = self.fixture()
        with self.assertRaises(FileNotFoundError):
            guard.verify(RUN)
        receipt = guard.prepare(RUN)
        self.assertEqual(receipt, guard.verify(RUN))
        with self.assertRaisesRegex(ValueError, "owner mismatch"):
            guard.verify("smoke-" + "b"*32)
        (guard.live / guard.name / "new").touch()
        with self.assertRaisesRegex(ValueError, "verification failed"):
            guard.verify(RUN)

    @unittest.skipUnless(os.name == "nt", "Windows PowerShell")
    def test_powershell_preparation_and_interrupted_run_recovery(self):
        guard = self.fixture()
        root = guard.seed.parents[1]
        repo = Path(__file__).resolve().parents[1]
        scripts = root / "scripts"
        scripts.mkdir()
        for name in ("SmokeSaveIsolation.ps1", "Restore-SmokeSaves.ps1"):
            # Keep the disposable harness independent of any live scenario.
            source = (repo / "scripts" / name).read_text()
            (scripts / name).write_text(source.replace("UGEVR-Smoke", "UGEVR-Smoke-" + root.name))
        # No alternate account path is exposed by the production CLI.
        source = Path(saves.__file__).read_text()
        source = source[:source.index("def local_low()")] + (
            f"def account(game):\n    guard = SaveIsolation(Path({str(root / 'LocalLow')!r}), "
            f"Path({str(root / 'fixtures')!r}), game)\n    guard.pin = {guard.pin!r}\n    return guard\n\n"
        ) + source[source.index("def restore_proof("):source.index("def account(")] + source[source.index("def main("):]
        source = source.replace("UGEVR-Smoke-SaveOperation", "UGEVR-Smoke-SaveOperation-" + root.name)
        # Keep the real census encoding but query only these two synthetic processes.
        source = source.replace(
            "Get-CimInstance Win32_Process |",
            'Get-CimInstance Win32_Process -Filter \\"ProcessId={os.getpid()} OR ProcessId={os.getppid()}\\" |'
        ).replace(
            '        "$rows=@(Get-CimInstance',
            '        f"$rows=@(Get-CimInstance'
        )
        source = source.replace(
            "    return json.loads(result.stdout)",
            """    rows = json.loads(result.stdout)
    if os.environ.get("TEST_BLOCK_RESTORE"):
        command = os.environ["TEST_BLOCK_RESTORE"]
        if os.environ.get("TEST_COPY_PARENT"):
            command = next(row["CommandLine"] for row in rows if row["ProcessId"] == os.getppid())
        rows.append(dict(ProcessId=0, Name="powershell.exe", CommandLine=command))
    return rows"""
        )
        (root / "diagnostics").mkdir()
        (root / "diagnostics/smoke_saves.py").write_text(source)

        def ps(command):
            return subprocess.run(["powershell.exe", "-NoProfile", "-Command",
                                   "$ErrorActionPreference='Stop'; function Get-Process {}; "
                                   "function Get-CimInstance { [pscustomobject]@{ProcessId=$PID;Name='powershell.exe'} }; "
                                   ". ./scripts/SmokeSaveIsolation.ps1; " + command],
                                  cwd=root, capture_output=True, text=True, timeout=30)

        command = f"Invoke-SmokeSaveIsolation -Action prepare -Game Firewatch -Run {RUN}"
        blocked = ps("function Get-Process { 'busy' }; " + command)
        self.assertNotEqual(blocked.returncode, 0)
        self.assertFalse(guard.pending.exists())
        result = ps(command)
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertTrue(guard.verify(RUN)["isolated"])
        recovery = f"& ./scripts/Restore-SmokeSaves.ps1 -Game Firewatch -Run {RUN}"
        original_before = saves.inventory(guard.pending)
        self.assertNotEqual(ps(recovery).returncode, 0)
        self.assertEqual(saves.inventory(guard.pending), original_before)
        evidence = root / "evidence" / RUN
        evidence.mkdir(parents=True)
        (evidence / "save-restore-prelaunch").write_bytes(b"Firewatch")
        blocked = ps(f"$env:TEST_BLOCK_RESTORE='{RUN}'; " + recovery)
        self.assertNotEqual(blocked.returncode, 0)
        self.assertTrue(guard.pending.exists())
        blocked = subprocess.run([sys.executable, "-B", "diagnostics/smoke_saves.py", "restore", "Firewatch", RUN],
                                 cwd=root, env=dict(os.environ, TEST_BLOCK_RESTORE=RUN),
                                 capture_output=True, text=True, timeout=20)
        self.assertNotEqual(blocked.returncode, 0)
        self.assertEqual(saves.inventory(guard.pending), original_before)
        # An automatic launcher holding the phase mutex excludes a concurrent direct reader.
        phase = "Local\\UGEVR-Smoke-SaveOperation-" + root.name
        interleave = ps(f"$m = [Threading.Mutex]::new($false, '{phase}'); "
                        "$null = $m.WaitOne(0); try { "
                        f"& python -B diagnostics/smoke_saves.py restore Firewatch {RUN}; exit $LASTEXITCODE"
                        " } finally { $m.ReleaseMutex(); $m.Dispose() }")
        self.assertNotEqual(interleave.returncode, 0)
        self.assertIn("save operation is active", interleave.stdout)
        self.assertEqual(saves.inventory(guard.pending), original_before)

        manual = ["powershell.exe", "-NoProfile", "-File", "scripts/Restore-SmokeSaves.ps1",
                  "-Game", "Firewatch", "-Run", RUN]
        manual_env = dict(os.environ, PSExecutionPolicyPreference="Bypass")
        another = subprocess.run(manual, cwd=root, env=dict(manual_env, TEST_BLOCK_RESTORE=RUN, TEST_COPY_PARENT="1"),
                                 capture_output=True, text=True, timeout=30)
        self.assertNotEqual(another.returncode, 0)
        self.assertIn("scope occupied", another.stderr)
        self.assertEqual(saves.inventory(guard.pending), original_before)
        result = subprocess.run(manual, cwd=root, env=manual_env, capture_output=True, text=True, timeout=30)
        self.assertEqual(result.returncode, 0, result.stderr + result.stdout)
        self.assertTrue((guard.live / "private").exists())
        guard.preflight()
        second_run = "smoke-" + "b"*32
        guard.prepare(second_run)
        second_evidence = root / "evidence" / second_run
        second_evidence.mkdir()
        (second_evidence / "save-restore-prelaunch").write_bytes(b"Firewatch")
        direct = subprocess.run([sys.executable, "-B", "diagnostics/smoke_saves.py", "restore", "Firewatch", second_run],
                                cwd=root, capture_output=True, text=True, timeout=20)
        self.assertEqual(direct.returncode, 0, direct.stderr + direct.stdout)
        self.assertTrue(json.loads(direct.stdout)["restored"])
        guard.preflight()

    def test_unknown_replacement_preserved(self):
        guard = self.fixture()
        guard.prepare(RUN)
        guard.live.rename(guard.live.with_name("elsewhere"))
        guard.live.mkdir()
        with self.assertRaisesRegex(ValueError, "Unowned"):
            guard.restore(RUN)
        self.assertTrue(guard.live.is_dir())
        self.assertTrue((guard.original / "private").exists())

    def test_original_inventory_tamper_blocks_further_runs(self):
        guard = self.fixture()
        guard.prepare(RUN)
        (guard.original / "new").touch()
        with self.assertRaisesRegex(ValueError, "Original data inventory changed"):
            guard.restore(RUN)
        self.assertTrue(guard.pending.exists())
        self.assertTrue((guard.live / "new").exists())

    def test_hard_link_rejected(self):
        guard = self.fixture()
        os.link(guard.live / "private", guard.live / "other")
        with self.assertRaisesRegex(ValueError, "hard link"):
            guard.prepare(RUN)

    @unittest.skipUnless(os.name == "nt", "Windows junction")
    def test_redirected_seed_refused(self):
        guard = self.fixture()
        target = guard.seed.with_name("other")
        guard.seed.rename(target)
        subprocess.run(["powershell.exe", "-NoProfile", "-Command",
                        "New-Item -ItemType Junction -Path $env:LINK -Target $env:TARGET | Out-Null"],
                       env=dict(os.environ, LINK=str(guard.seed), TARGET=str(target)), check=True)
        with self.assertRaisesRegex(ValueError, "Links"):
            guard.prepare(RUN)
