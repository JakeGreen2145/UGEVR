"""Offline finalization controls. These tests never launch a runtime or player."""
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parent))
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

    def test_admission_binds_installed_root_and_private_client(self):
        baseline = f.snapshot(self.root)
        client = baseline["core"]["bin/vrclient_x64.dll"]
        launch = dict(installedSteamvrRoot=str(self.root), installedSteamvrBaseline="baseline",
                      installedSteamvrBaselineSha256="a"*64, runtimeClientSha256=client)
        packet = dict(checkedCore=dict(client=dict(sha256=client)))
        with patch.object(f, "exact_x", side_effect=Path), patch.object(f, "read_pin", return_value=baseline):
            f.admit_installation(launch, packet, self.root.parent / "private")
            with self.assertRaises(ValueError):
                f.admit_installation(launch, packet, self.root)
            packet["checkedCore"]["client"]["sha256"] = "b"*64
            with self.assertRaises(ValueError):
                f.admit_installation(launch, packet, self.root.parent / "private")

    def test_retained_history_portable_round_trip(self):
        """Opt-in migration exercise. Synthetic additions exist only in a disposable test directory."""
        import json
        import os
        import shutil
        import subprocess
        import sys

        if not os.environ.get("UGEVR_TEST_HISTORY"):
            self.skipTest("Supply UGEVR_TEST_HISTORY and UGEVR_TEST_HISTORY_SHA256 to test a retained run")
        source = Path(os.environ["UGEVR_TEST_HISTORY"])
        receipt = f.read_pin(source / "receipt.json", os.environ["UGEVR_TEST_HISTORY_SHA256"])
        pipeline = receipt["route"]["pipeline"]
        root = self.root.parent / "synthetic-test-only"
        self.assertEqual(root.drive.lower(), "x:")
        root.mkdir()
        (root / "mirrors").mkdir()

        def read(name):
            return json.loads((root / name).read_bytes())

        def write(name, value):
            (root / name).write_text(json.dumps(value), encoding="utf-8")
            return f.file_sha(root / name)

        for name in receipt["pins"].keys() | {"handoff.json", "runtime-observations.json"}:
            if name != "runtime.json":
                shutil.copyfile(source / name, root / name)
        job = read("player-job.json")
        job["argv"][job["argv"].index("-logFile") + 1] = str(root / "player.log")
        write("player-job.json", job)
        profile = "il2cpp-d3d11"
        handoff = dict(read("handoff.json"), playerArgv=job["argv"], sceneProfile=profile)
        write("handoff.json", handoff)
        baseline = f.snapshot(self.root)
        baseline["core"]["bin/vrclient_x64.dll"] = receipt["runtimeClientSha256"]
        baseline["observedUtc"] = "2000-01-01T00:00:00Z"
        first = write("installed-steamvr-baseline.json", baseline)
        last = write("installed-steamvr-postflight.json", dict(baseline, observedUtc="2099-01-01T00:00:00Z"))
        metrics = read("mirror-metrics.json")
        eyes = {f"{c['generation']}-{c['frame']}-{side}.bmp{suffix}": dict(identity=[1,2,3,4], sha256="d"*64)
                for c in metrics["captures"] for side in "LR" for suffix in ("", "-submitted.bmp")}
        disposition = dict(sceneProfile=profile, writerAbsent=True, supervisorExit=0, eyes=eyes, pipeline=pipeline)
        for key, name in (("playerJob", "player-job.json"), ("runtimeJob", "runtime-job.json"),
                          ("runtimeAfter", "runtime-after.json"), ("handoff", "handoff.json"),
                          ("runtimeObservations", "runtime-observations.json"), ("playerLog", "player.log")):
            disposition[key + "Sha256"] = f.file_sha(root / name)
        disp = write("independent-player-disposition.json", disposition)
        compact = write("scene-capture-compact.json", dict(dispositionSha256=disp, sceneProfile=profile,
                                                            refusal=None, metrics=metrics, eyes=eyes))
        for name, original in eyes.items():
            for suffix in (".delete-intent.json", ".deleted.json"):
                write(name + suffix, dict(dispositionSha256=disp, compactSha256=compact, original=original))
        activation = dict(handoff, evidence=str(root), installedSteamvrRoot=str(self.root),
                          installedSteamvrBaselineSha256=first, runtimeClientSha256=receipt["runtimeClientSha256"],
                          packageSha256=receipt["pins"]["package.json"], buildJobSha256=receipt["pins"]["build-job.json"],
                          playerSha256=read("package.json")["player"][f.evidence.EXE])
        with patch.object(f.scene_capture, "runtime_processes", return_value=[]):
            result = f.finalize(root, activation, disp, compact, last)
        command = [sys.executable, "-B", "-m", "diagnostics.il2cpp_openvr_stack_evidence", "replay",
                   str(root), result["receiptSha256"], "--pipeline", pipeline]
        subprocess.run(command, cwd=Path(f.__file__).resolve().parents[2], check=True, stdout=subprocess.PIPE)
        changed = read("receipt.json")
        changed["pins"]["installed-steamvr-baseline.json"] = write(
            "installed-steamvr-baseline.json", dict(baseline, metadataSha256="a"*64))
        with self.assertRaisesRegex(ValueError, "Installed metadata"):
            f.evidence.verify_receipt(root, changed, pipeline)
