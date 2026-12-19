import json
import subprocess
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

import observe

LOG = """Initialize engine version: 2019.4.31f1 (bd5abf232a62)
Version: Direct3D 12.0 [level 12.1]
UGEVR_V5 pass frames=4 cleanup=1 route=GL issuer=12 epoch=1 boot=24 render=24 marker=24 callbacks=1 invalid=0 left=13x7,28,1 right=13x7,28,1 before=2 submitted=8 completed=8 take=3 privateFence=1 matched=91,91 drained=1
"""


class ProbeTests(unittest.TestCase):
    def test_scripted_identity_and_cleanup(self):
        log = LOG.strip() + (" xr=scripted generation=1 number=1 time=123456789 revision=42 epochXR=1"
                             " phase=7 projection=1 closed=1 managed=1,1,123456789,42,1")
        self.assertEqual(observe.verify(log, True)["revision"], 42)
        with self.assertRaises(ValueError):
            observe.verify(log)
        with self.assertRaises(ValueError):
            observe.verify(LOG, True)
        for old, new in (("number=1", "number=2"), ("time=123456789", "time=3"), ("epoch=1", "epoch=2"),
                         ("revision=42", "revision=43"), ("phase=7", "phase=8"), ("projection=1", "projection=0"),
                         ("closed=1", "closed=0"), ("managed=1", "managed=2")):
            with self.subTest(old=old), self.assertRaises(ValueError):
                observe.verify(log.replace(old, new), True)

    def test_scripted_preflight_rejects_plain_copy(self):
        path = self.root / "preflight.json"
        info = json.loads(path.read_bytes())
        info["probe"] = "v5-scripted"
        prediction = self.root / observe.PREDICTION
        prediction.write_bytes((observe.HERE.parent / "UnityV5Scripted/Prediction.cs").read_bytes())
        info["inputs"][observe.PREDICTION] = observe.digest(prediction)
        path.unlink()
        sha = observe.save(path, info)
        with patch("subprocess.run", side_effect=self.fake_run):
            observe.observe(self.root, sha, self.editor)
        self.assertEqual(observe.replay(self.root, sha)["status"], "failed")

    def test_log(self):
        self.assertEqual(observe.verify(LOG)["submitted"], 8)
        self.assertEqual(observe.verify(LOG.replace(",28,", ",27,"))["format"], 27)
        for old, new in [
                ("Direct3D 12", "Direct3D 11"), ("bd5abf232a62", "other"), ("frames=4", "frames=121"),
                ("epoch=1", "epoch=0"), ("render=24", "render=25"), ("marker=24", "marker=0"),
                ("issuer=12", "issuer=24"), ("invalid=0", "invalid=1"), ("route=GL", "route=other"),
                ("callbacks=1", "callbacks=2"), ("right=13x7,28", "right=13x7,27"),
                ("before=2", "before=8"), ("submitted=8", "submitted=0"), ("completed=8", "completed=7"),
                ("completed=8", "completed=18446744073709551615"), ("take=3", "take=6"),
                ("privateFence=1", "privateFence=0"), ("matched=91,91", "matched=91,90"),
                ("drained=1", "drained=0"), ("cleanup=1", "cleanup=31"),
                ("pass", "refused"), ("pass", "pass\n"), ("UGEVR_V5", "unknown")]:
            with self.subTest(old=old), self.assertRaises(ValueError):
                observe.verify(LOG.replace(old, new))
        for extra in ("NullReferenceException: failed", "D3D12 ERROR: resource state", LOG.splitlines()[-1]):
            with self.assertRaises(ValueError):
                observe.verify(LOG + extra)

    def setUp(self):
        temp = TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.editor = self.root / "editor.exe"
        self.editor.write_bytes(b"editor")
        files = {}
        for name in (*observe.SOURCES, observe.PLUGIN, "Packages/manifest.json", "ProjectSettings/ProjectVersion.txt"):
            path = self.root / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes((observe.HERE / path.name).read_bytes() if name in observe.SOURCES else b"input")
            files[name] = observe.digest(path)
        self.sha = observe.save(self.root / "preflight.json", dict(editor=observe.VERSION,
            probe="v5-player", editorHash=observe.digest(self.editor), editorPath=str(self.editor),
            inputs=files, submitted=False))

    def fake_run(self, args, cwd, timeout):
        log = Path(args[-1])
        if log.name == "editor.log":
            for name in (observe.EXE, "UnityPlayer.dll", "UnityV5PlayerProbe_Data/Managed/Assembly-CSharp.dll",
                         "UnityV5PlayerProbe_Data/Plugins/x86_64/UgevrV5Player.dll"):
                path = self.root / "Player" / name
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_bytes(b"input")
            log.write_text("editor")
        else:
            log.write_text(LOG)
        return type("Result", (), dict(returncode=0))

    def test_preflight(self):
        with patch("subprocess.run") as run:
            for path in (self.root / "Assets/extra.cs", self.editor, self.root / observe.PLUGIN):
                original = path.read_bytes() if path.exists() else None
                path.write_bytes(b"changed")
                with self.assertRaises(ValueError):
                    observe.observe(self.root, self.sha, self.editor)
                if original is None:
                    path.unlink()
                else:
                    path.write_bytes(original)
            run.assert_not_called()

    def test_duplicate_before_launch(self):
        def duplicate(*args, **kwargs):
            result = self.fake_run(*args, **kwargs)
            (self.root / "Player/UGEVRV5PLAYER.dll").write_bytes(b"different")
            return result
        with patch("subprocess.run", side_effect=duplicate) as run:
            with self.assertRaisesRegex(ValueError, "plugin mismatch"):
                observe.observe(self.root, self.sha, self.editor)
            self.assertEqual(run.call_count, 1)

    def test_misplaced_before_launch(self):
        def misplaced(*args, **kwargs):
            result = self.fake_run(*args, **kwargs)
            player = self.root / "Player"
            other = player / "Other/Plugins/UgevrV5Player.dll"
            other.parent.mkdir(parents=True)
            (player / observe.PLAYER_PLUGIN).rename(other)
            return result
        with patch("subprocess.run", side_effect=misplaced) as run:
            with self.assertRaisesRegex(ValueError, "plugin mismatch"):
                observe.observe(self.root, self.sha, self.editor)
            self.assertEqual(run.call_count, 1)

    def test_replay_plugin_identity(self):
        with patch("subprocess.run", side_effect=self.fake_run):
            observe.observe(self.root, self.sha, self.editor)
        player = self.root / "Player"
        other = player / "unrelated/Plugins/UgevrV5Player.dll"
        other.parent.mkdir(parents=True)
        other.write_bytes(b"input")
        with self.assertRaisesRegex(ValueError, "plugin mismatch"):
            observe.replay(self.root, self.sha)
        (player / observe.PLAYER_PLUGIN).unlink()
        with self.assertRaisesRegex(ValueError, "plugin mismatch"):
            observe.replay(self.root, self.sha)

    def test_once_and_replay(self):
        with patch("subprocess.run", side_effect=self.fake_run) as run:
            observe.observe(self.root, self.sha, self.editor)
            with self.assertRaises(ValueError):
                observe.observe(self.root, self.sha, self.editor)
            self.assertEqual(run.call_count, 2)
        self.assertEqual(observe.replay(self.root, self.sha)["completed"], 8)
        with self.assertRaises(ValueError):
            observe.replay(self.root, "0" * 64)
        for name in ("editor-request.json", "editor.log", "player-request.json", "player.log",
                     "player-exit.json", "build.json", "Player/UnityPlayer.dll",
                     "Player/UnityV5PlayerProbe_Data/Plugins/x86_64/UgevrV5Player.dll"):
            path = self.root / name
            original = path.read_bytes()
            path.write_bytes(b"changed")
            with self.subTest(name=name), self.assertRaises(ValueError):
                observe.replay(self.root, self.sha)
            path.write_bytes(original)

    def test_failed_player_is_replayable(self):
        refusal = "UGEVR_V5 refused=Copy refused -5 boot=43368 render=43608 marker=43368 drained=1"

        def fail(args, cwd, timeout):
            if args[-1].endswith("editor.log"):
                return self.fake_run(args, cwd, timeout)
            Path(args[-1]).write_text(refusal)
            return subprocess.CompletedProcess(args, 1)

        with patch("subprocess.run", side_effect=fail):
            observe.observe(self.root, self.sha, self.editor)
        run = self.root / "run.json"
        saved = json.loads(run.read_bytes())
        result = observe.replay(self.root, self.sha)
        self.assertEqual((result["status"], result["exit"], result["observations"]), ("failed", 1, [refusal]))
        saved["outcome"]["status"] = "passed"
        run.write_text(json.dumps(saved))
        with self.assertRaisesRegex(ValueError, "outcome drift"):
            observe.replay(self.root, self.sha)
        run.unlink()
        self.assertEqual(observe.replay(self.root, self.sha, saved["build"], saved["player"]), result)
        self.assertFalse(run.exists())
        with self.assertRaisesRegex(ValueError, "Changed player-exit"):
            observe.replay(self.root, self.sha, saved["build"], "0" * 64)

    def test_nonzero_overrides_success_line(self):
        def fail(*args, **kwargs):
            result = self.fake_run(*args, **kwargs)
            if args[0][-1].endswith("player.log"):
                result.returncode = 2
            return result

        with patch("subprocess.run", side_effect=fail):
            observe.observe(self.root, self.sha, self.editor)
        self.assertEqual(observe.replay(self.root, self.sha)["status"], "failed")

    def test_editor_failure_stops_before_player(self):
        with patch("subprocess.run", return_value=subprocess.CompletedProcess([], 4)) as run:
            observe.observe(self.root, self.sha, self.editor)
            self.assertEqual(run.call_count, 1)
        result = observe.replay(self.root, self.sha)
        self.assertEqual((result["stage"], result["exit"], result["status"]), ("editor", 4, "failed"))

    def test_timeout_preserves_log(self):
        def timeout(args, cwd, timeout):
            if args[-1].endswith("editor.log"):
                return self.fake_run(args, cwd, timeout)
            Path(args[-1]).write_text(LOG)
            raise subprocess.TimeoutExpired(args, timeout)

        with patch("subprocess.run", side_effect=timeout):
            observe.observe(self.root, self.sha, self.editor)
        result = observe.replay(self.root, self.sha)
        self.assertTrue(result["timeout"])
        self.assertEqual(result["status"], "failed")
        (self.root / "player.log").write_text("drift")
        with self.assertRaisesRegex(ValueError, "Changed player.log"):
            observe.replay(self.root, self.sha)


if __name__ == "__main__":
    unittest.main()
