"""Offline finalization controls. These tests never launch a runtime or player."""
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import scene_finalize as f


class FinalizerTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name).resolve() / "SteamVR"
        for name in f.CORE:
            path = self.root / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(name.encode())
        self.save = self.root / "tools/steamvr_environments/game/steamtours/SAVE/user"
        self.save.parent.mkdir(parents=True)
        self.save.write_bytes(b"placeholder")
        self.job = {"started_at": "2026-12-21T11:00:00Z", "finished_at": "2026-12-21T11:01:00Z"}

    def test_snapshot_reads_only_core_content(self):
        with patch.object(f, "file_sha", wraps=f.file_sha) as digest:
            before = f.snapshot(self.root)
        self.assertEqual({c.args[0].relative_to(self.root).as_posix() for c in digest.call_args_list}, set(f.CORE))
        self.assertEqual(before["saveAggregate"], dict(files=1, bytes=11))
        before["observedUtc"] = "2026-12-21T10:59:00Z"
        after = dict(before, observedUtc="2026-12-21T11:02:00Z")
        f.compare(before, after, self.job)
        for change in (dict(observedUtc=self.job["started_at"]), dict(core={}), dict(files=7),
                       dict(saveAggregate={}), dict(metadataSha256="f"*64)):
            with self.subTest(change=change), self.assertRaises(ValueError):
                f.compare(before, dict(after, **change), self.job)

    def test_existing_srp_original_is_never_overwritten(self):
        path = self.root / "srp-stage.json"
        f.keep(path, b"one")
        f.keep(path, b"one")
        with self.assertRaises(ValueError):
            f.keep(path, b"two")
        self.assertEqual(path.read_bytes(), b"one")

    def test_runtime_derived_from_original_scene(self):
        handoff = dict(nonce="a"*32, appKey=f.evidence.APP_KEY)
        original = dict(processes=dict(server=dict(pid=2), compositor=dict(pid=3)))
        modules = {key: dict(sha256="b"*64) for key in
                   ("openvr_api.dll", "unityvrrenderbridge.dll", "vrclient_x64.dll")}
        inventory = dict(serverPid=2, loadedDrivers=["unityvrtest"], serial=f.evidence.SERIAL,
                         gracefulExit=True, log="server", logSha256="D"*64, config="settings",
                         runtime="engine", driverPath="driver")
        report = dict(handoff, finalInventory=inventory, player=dict(pid=4, creationUtc="time", modules=modules))
        summary = f.runtime_summary(report, original, handoff, "c"*64)
        self.assertEqual(summary["serverLogSha256"], "d"*64)
        self.assertEqual((summary["compositorPid"], summary["playerPid"]), (3, 4))
        for change in (dict(loadedDrivers=["other"]), dict(serverPid=9), dict(gracefulExit=False)):
            with self.subTest(change=change), self.assertRaises(ValueError):
                f.runtime_summary(dict(report, finalInventory=dict(inventory, **change)), original, handoff, "c"*64)

    def test_other_profile_or_refused_supervisor_cannot_seal(self):
        with self.assertRaises(ValueError):
            f.finalize(self.root, dict(sceneProfile="mono-d3d12"), "", "", "")
        with patch.object(f, "exact_x", side_effect=lambda path: path), patch.object(
                f, "read_pin", return_value={"supervisorExit": 1}), self.assertRaises(ValueError):
            f.finalize(self.root, dict(sceneProfile="il2cpp-d3d11", evidence=str(self.root)), "", "", "")
        self.assertFalse((self.root / "receipt.json").exists())
