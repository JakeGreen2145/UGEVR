"""Filesystem fault injection. No user profile, game, or SteamVR access."""
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest
from unittest.mock import patch

from diagnostics import smoke_saves as saves


RUN = "smoke-" + "a"*32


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
        ) + source[source.index("def main("):]
        (root / "diagnostics").mkdir()
        (root / "diagnostics/smoke_saves.py").write_text(source)

        def ps(command):
            return subprocess.run(["powershell.exe", "-NoProfile", "-Command",
                                   "$ErrorActionPreference='Stop'; function Get-Process {}; "
                                   "function Get-CimInstance {}; . ./scripts/SmokeSaveIsolation.ps1; " + command],
                                  cwd=root, capture_output=True, text=True, timeout=30)

        command = f"Invoke-SmokeSaveIsolation -Action prepare -Game Firewatch -Run {RUN}"
        blocked = ps("function Get-Process { 'busy' }; " + command)
        self.assertNotEqual(blocked.returncode, 0)
        self.assertFalse(guard.pending.exists())
        result = ps(command)
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertTrue(guard.verify(RUN)["isolated"])
        recovery = f"& ./scripts/Restore-SmokeSaves.ps1 -Game Firewatch -Run {RUN}"
        blocked = ps("function Get-CimInstance { [pscustomobject]@{ProcessId=0;Name='python.exe';"
                     f"CommandLine='{RUN}'" + "} }; " + recovery)
        self.assertNotEqual(blocked.returncode, 0)
        self.assertTrue(guard.pending.exists())
        result = ps(recovery)
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertTrue((guard.live / "private").exists())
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
