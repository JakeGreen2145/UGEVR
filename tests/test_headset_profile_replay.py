"""Synthetic retained evidence, including real read-only PowerShell inventory replay."""
import json
import os
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

from diagnostics import replay_headset_profiles as replay
from test_smoke_inventory import InventoryFixture, PREFIX, ROOT, write


@unittest.skipUnless(os.name == "nt", "Windows PowerShell evidence fixtures")
class HeadsetReplay(unittest.TestCase):
    def setUp(self):
        temporary = TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.repo = Path(temporary.name).resolve()
        self.root = self.repo / "evidence"
        self.probe = self.repo / "diagnostics/VRProbe/bin/Release/net10.0/VRProbe.exe"
        self.driver = self.repo / "diagnostics/test-hmd-driver/driver/bin/win64/driver_unityvrtest.dll"
        self.files = (self.driver, self.probe, self.probe.with_suffix(".dll"))
        write(self.files[0], "fixture")
        write(self.files[1], "probe apphost fixture")
        write(self.files[2], "probe assembly fixture")
        self.build = replay.reviewed_build(self.files)
        staged_chaperone = self.repo / "staged-chaperone"
        write(staged_chaperone, "private chaperone fixture")
        pins = dict.fromkeys(replay.STAGED_PATHS, "b" * 64)
        pins.update(zip(replay.STAGED_BUILD, self.build.values()))
        pins[replay.CHAPERONE] = replay.digest(staged_chaperone.read_bytes())
        for path in replay.PROFILE_DEFINITION:
            pins[path] = replay.digest((ROOT / path).read_bytes())
        self.manifest = self.repo / "staging.json"
        self.manifest.write_bytes(json.dumps(pins, separators=(",", ":")).encode("ascii"))
        self.input_hash = replay.digest(self.manifest.read_bytes())
        self.snapshots = json.loads((ROOT / "tests/fixtures/headset-profiles-v1.json").read_text())
        rows, self.fingerprint = replay.load()
        self.rows = {row["id"]: row for row in rows}
        self.fixtures = [self.make_run(index, profile) for index, profile in enumerate(replay.IDS, 1)]
        self.runs = [fixture.run for fixture in self.fixtures]

    def make_run(self, index, profile):
        f = InventoryFixture(self.repo, kind="openvr", profile=profile, index=index)
        f.pid = 100 + index
        f.boot_ticks = 1000 + index
        f.sample = {**self.snapshots[profile], "timestamp": "2026-12-19T03:09:48.500Z",
                    "controllerLayout": replay.HAND_LAYOUT}
        write(f.folder / "config/chaperone_info.vrchap", "private chaperone fixture")
        f.client = dict(pid=f.pid, startedUtc="2026-12-19T03:09:48.0000000Z",
                        exitedUtc="2026-12-19T03:09:49.0000000Z",
                        build="/".join(replay.reviewed_build(self.files).values()).upper(),
                        inputSha256=self.input_hash, chaperoneSha256=replay.digest(
                            (f.folder / "config/chaperone_info.vrchap").read_bytes()))
        f.connection = self.connect(f.pid)
        f.shutdown_log = self.connect(200 + index) + PREFIX + "Process 99: vrmonitor has initiated a quit all\n" + f.exit
        self.seal(f)
        return f

    def connect(self, pid, timestamp="Fri Dec 18 2026 22:09:48.200"):
        return f"{timestamp} [Info] - New Connect message from {self.probe} (VRApplication_Background) (Args: ) {pid} \n"

    def seal(self, f, *, client_log=None, final_suffix=None, extra_driver=""):
        def put(name, record):
            path = f.folder / name
            path.write_bytes(json.dumps(record, separators=(",", ":")).encode("utf8"))
            return replay.digest(path.read_bytes())

        admission = f.initial.encode("utf8")
        check = admission + (f.connection if client_log is None else client_log).encode("utf8")
        final = check + (extra_driver + (f.shutdown_log if final_suffix is None else final_suffix)).encode("utf8")
        f.log.write_bytes(final)
        identity = dict(run_id=f.run, profile=f.profile, session=f.run, monitor_pid=99,
                        start=replay.digest((f.folder / "start.log").read_bytes()),
                        registry=replay.digest((f.folder / "openvrpaths.vrpath").read_bytes()),
                        bootstrap=replay.digest((f.folder / "bootstrap-settings.json").read_bytes()),
                        driverHash=replay.digest(self.driver.read_bytes()), vrmonitor=dict(pid=99, started=str(f.boot_ticks)),
                        vrserver=dict(pid=88, started=str(f.boot_ticks)), vrcompositor=dict(pid=77, started=str(f.boot_ticks)),
                        logTimeZone="Eastern Standard Time")
        isolation = dict(run_id=f.run, profile=f.profile, session=f.run, server_pid=88,
                         config=str(f.folder / "config"), runtime=str(f.runtime), driver=str(self.driver),
                         server_log=str(f.log), server_log_sha256=replay.digest(final))
        snapshot_hash = put("probe.json", f.sample)
        f.client["snapshotSha256"] = snapshot_hash
        proof = dict(driverIsolation=isolation,
                     admission=put("driver-admission.json", dict(identity=identity, bytes=len(admission),
                                                                sha=replay.digest(admission))),
                     check=put("driver-check.json", dict(identity=identity, bytes=len(check), sha=replay.digest(check))),
                     shutdown=replay.digest((f.folder / "shutdown.json").read_bytes()),
                     receipt=snapshot_hash, probeClient=put("probe-client.json", f.client),
                     persistedSettings=replay.digest((f.folder / "config/steamvr.vrsettings").read_bytes()),
                     chaperone=replay.digest((f.folder / "config/chaperone_info.vrchap").read_bytes()))
        observed = replay.verify(self.rows[f.profile], self.fingerprint, self.snapshots[f.profile])
        put("receipt.json", dict(observed=observed, build=f.client["build"], stopped=True, elapsedMs=2000,
                                 driverIsolation=isolation, inventorySha256=put("steamvr-inventory.json", proof)))

    def audit(self, runs=None):
        return replay.replay_matrix(self.root, self.runs if runs is None else runs, self.files,
                                    self.input_hash, self.manifest)

    def one(self, fixture):
        return replay.replay_run(self.root, fixture.run, self.build, self.rows, self.fingerprint)

    def prepare_single(self):
        fixture = self.fixtures[0]
        pose = (self.repo / replay.DRIVER_ROOT / "pose.txt").as_posix().encode("ascii")
        self.driver.write_bytes(b"fixture " + pose + b"\0")
        pins = replay.decode(self.manifest.read_bytes())
        fixture.client["build"] = "/".join(replay.reviewed_build(self.files).values())
        fixture.sample.update(focusProcess=0, lastRenderer=0)
        for relative in pins:
            path = self.repo / relative
            if relative in replay.PROFILE_DEFINITION:
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_bytes((ROOT / relative).read_bytes())
            elif relative == replay.CHAPERONE:
                write(path, "private chaperone fixture")
            elif not path.exists():
                write(path, "stationary fixture input")
            pins[relative] = replay.digest(path.read_bytes())
        self.manifest.write_bytes(json.dumps(pins, separators=(",", ":")).encode("ascii"))
        self.input_hash = replay.digest(self.manifest.read_bytes())
        fixture.client["inputSha256"] = self.input_hash
        fixture.shutdown_log = PREFIX + "Process 99: vrmonitor has initiated a quit all\n" + fixture.exit
        self.seal(fixture)
        return fixture

    def test_single_profile_uses_audited_run_without_matrix_credit(self):
        fixture = self.prepare_single()
        result = replay.replay_single(self.root, fixture.run, fixture.profile, self.files, self.input_hash, self.manifest)
        self.assertTrue(result["passed"])
        self.assertEqual(result["scope"], "single-profile")
        self.assertEqual(result["profile"]["probePid"], fixture.pid)
        self.assertNotIn("profiles", result)
        with self.assertRaisesRegex(ValueError, "Expected five distinct"):
            self.audit([fixture.run])
        with self.assertRaisesRegex(ValueError, "requested headset profile"):
            replay.replay_single(self.root, fixture.run, "index", self.files, self.input_hash, self.manifest)

    def test_single_profile_refuses_additional_probe_or_nonzero_renderer(self):
        fixture = self.prepare_single()
        replay_one = lambda: replay.replay_single(self.root, fixture.run, fixture.profile, self.files, self.input_hash, self.manifest)
        self.seal(fixture, final_suffix=self.connect(fixture.pid + 20) + fixture.shutdown_log)
        with self.assertRaisesRegex(ValueError, "entire one-shot log"):
            replay_one()
        fixture.sample["lastRenderer"] = 12
        self.seal(fixture)
        with self.assertRaisesRegex(ValueError, "not idle"):
            replay_one()

    def test_single_profile_refuses_changed_stationary_inputs_and_unpinned_evidence(self):
        fixture = self.prepare_single()
        replay_one = lambda: replay.replay_single(self.root, fixture.run, fixture.profile, self.files, self.input_hash, self.manifest)
        with self.assertRaisesRegex(ValueError, "requires the retained staging manifest"):
            replay.replay_single(self.root, fixture.run, fixture.profile, self.files, None, None)
        other = self.repo / self.probe.name
        other.write_bytes(self.probe.read_bytes())
        with self.assertRaisesRegex(ValueError, "original checkout"):
            replay.replay_single(self.root, fixture.run, fixture.profile, (self.driver, other, self.files[2]),
                                 self.input_hash, self.manifest)
        pose = self.repo / replay.DRIVER_ROOT / "pose.txt"
        original_inventory = replay.replay_inventory

        def change_after_audit(*args):
            accepted = original_inventory(*args)
            pose.write_bytes(b"changed after audit")
            return accepted

        with patch.object(replay, "replay_inventory", side_effect=change_after_audit):
            with self.assertRaisesRegex(ValueError, "Changed stationary input: .*pose.txt"):
                replay_one()
        with self.assertRaisesRegex(ValueError, "Changed stationary input: .*pose.txt"):
            replay_one()

    def test_five_named_profiles_one_build(self):
        result = self.audit(list(reversed(self.runs)))
        self.assertTrue(result["passed"])
        self.assertEqual(list(result["profiles"]), replay.IDS)
        self.assertEqual(result["buildSha256"], self.build)

    def test_expected_pins_persisted_policy_and_chaperone(self):
        f = self.fixtures[0]
        with self.assertRaisesRegex(ValueError, "retained staging manifest"):
            replay.replay_matrix(self.root, self.runs, self.files, "b"*64)
        with self.assertRaisesRegex(ValueError, "staging manifest digest differs"):
            replay.replay_matrix(self.root, self.runs, self.files, "b"*64, self.manifest)
        for name in ("steamvr.vrsettings", "chaperone_info.vrchap"):
            path = f.folder / "config" / name
            original = path.read_bytes()
            try:
                path.write_bytes(original + b"changed")
                with self.assertRaisesRegex(ValueError, "pinned private profile configuration"):
                    self.one(f)
            finally:
                path.write_bytes(original)
        path = f.folder / "config/steamvr.vrsettings"
        config = replay.decode(path.read_bytes())
        config["driver_unityvrtest"]["simulateHands"] = False
        write(path, config)
        self.seal(f)
        with self.assertRaisesRegex(ValueError, "private configuration differs"):
            self.one(f)

    def test_resealed_chaperones_cannot_reuse_expected_pin(self):
        for f in self.fixtures:
            path = f.folder / "config/chaperone_info.vrchap"
            path.write_bytes(b"replacement shared by all five")
            f.client["chaperoneSha256"] = replay.digest(path.read_bytes())
            self.seal(f)
        with self.assertRaisesRegex(ValueError, "Private chaperone differs from staging manifest"):
            self.audit()

    def test_staged_profile_definition_must_match(self):
        pins = replay.decode(self.manifest.read_bytes())
        pins[replay.PROFILE_DEFINITION[0]] = "a" * 64
        self.manifest.write_bytes(json.dumps(pins, separators=(",", ":")).encode("ascii"))
        self.input_hash = replay.digest(self.manifest.read_bytes())
        with self.assertRaisesRegex(ValueError, "profile definition differs from staging manifest"):
            self.audit()

    def test_missing_duplicate_and_reused_client(self):
        for runs in (self.runs[:-1], self.runs[:-1] + self.runs[:1], self.runs[:-1] + ["smoke-" + "a" * 32]):
            with self.assertRaisesRegex(ValueError, "five distinct"):
                self.audit(runs)
        first, other = self.fixtures[:2]
        other.client["pid"] = first.pid
        other.connection = self.connect(first.pid)
        self.seal(other)
        with self.assertRaisesRegex(ValueError, "Reused accepted probe"):
            self.audit()
        other.profile = first.profile
        other.sample = first.sample.copy()
        settings = replay.decode((other.folder / "bootstrap-settings.json").read_bytes())
        settings["driver_unityvrtest"]["profileSlot"] = 1
        write(other.folder / "bootstrap-settings.json", settings)
        write(other.folder / "config/steamvr.vrsettings", settings)
        self.seal(other)
        with self.assertRaisesRegex(ValueError, "Duplicate headset profile"):
            self.audit()

    def test_reused_server_instance(self):
        first, other = self.fixtures[:2]
        other.boot_ticks = first.boot_ticks
        self.seal(other)
        with self.assertRaisesRegex(ValueError, "Reused server"):
            self.audit()

    def test_each_changed_build_file_refused(self):
        for file in self.files:
            with self.subTest(name=file.name):
                original = file.read_bytes()
                try:
                    file.write_bytes(original + b"changed")
                    with self.assertRaisesRegex(ValueError, "build differs from staging manifest"):
                        self.audit()
                finally:
                    file.write_bytes(original)

    def test_historical_and_partial_receipts(self):
        f = self.fixtures[0]
        receipt = replay.decode((f.folder / "receipt.json").read_bytes())
        del receipt["inventorySha256"]
        write(f.folder / "receipt.json", receipt)
        with self.assertRaisesRegex(ValueError, "Historical or partial"):
            self.one(f)
        self.seal(f)
        proof = replay.decode((f.folder / "steamvr-inventory.json").read_bytes())
        del proof["probeClient"]
        write(f.folder / "steamvr-inventory.json", proof)
        receipt["inventorySha256"] = replay.digest((f.folder / "steamvr-inventory.json").read_bytes())
        write(f.folder / "receipt.json", receipt)
        with self.assertRaisesRegex(ValueError, "no bound successful probe"):
            self.one(f)

    def test_tampering_and_recomputed_optics_input_lifetime(self):
        f = self.fixtures[0]
        write(f.folder / "probe.json", self.fixtures[1].sample)
        with self.assertRaisesRegex(ValueError, "Changed retained probe.json"):
            self.one(f)
        data = f.sample.copy()
        for key, value, message in (("width", 1, "Render aspect"), ("hands", ["unityvrtest", "slimevr"], "Controller roles"),
                                    ("controllerLayout", [], "controller layout"), ("timestamp", "2026-12-19T03:09:50Z", "lifetime")):
            with self.subTest(field=key):
                f.sample = {**data, key: value}
                self.seal(f)
                with self.assertRaisesRegex(ValueError, message):
                    self.one(f)

    def test_unrelated_or_out_of_window_resealed_connections(self):
        f = self.fixtures[0]
        for line, suffix in ((self.connect(904), f.shutdown_log), (f.connection.replace("VRProbe.exe", "Other.exe"), f.shutdown_log),
                             (self.connect(904), f.connection + f.shutdown_log), (f.connection * 2, f.shutdown_log)):
            self.seal(f, client_log=line, final_suffix=suffix)
            with self.assertRaisesRegex(ValueError, "accepted probe connection"):
                self.one(f)
        self.seal(f, client_log=self.connect(904) + f.connection)
        self.assertEqual(self.one(f)["probePid"], f.pid)

    def test_connection_must_be_during_probe_to_sample_interval(self):
        f = self.fixtures[0]
        for timestamp in ("Fri Dec 18 2026 22:09:47.999", "Fri Dec 18 2026 22:09:48.501"):
            with self.subTest(timestamp=timestamp):
                self.seal(f, client_log=self.connect(f.pid, timestamp))
                with self.assertRaisesRegex(ValueError, "outside the process-to-sample interval"):
                    self.one(f)
        for late_start in ("2026-12-19T03:09:48.2009000Z", "2026-12-19T03:09:48.2000001Z"):
            with self.subTest(started=late_start):
                f.client["startedUtc"] = late_start
                self.seal(f)
                with self.assertRaisesRegex(ValueError, "outside the process-to-sample interval"):
                    self.one(f)
        f.client["startedUtc"] = "2026-12-19T03:09:48.2000000Z"
        self.seal(f)
        self.assertEqual(self.one(f)["connectionUtc"], "2026-12-19T03:09:48.2000000Z")

    def test_ambiguous_invalid_and_malformed_local_connections(self):
        f = self.fixtures[0]
        for timestamp in ("Sun Nov  1 2026 01:30:00.000", "Sun Mar  8 2026 02:30:00.000"):
            with self.subTest(timestamp=timestamp):
                self.seal(f, client_log=self.connect(f.pid, timestamp))
                with self.assertRaisesRegex(ValueError, "Ambiguous or invalid profile connection local time"):
                    self.one(f)
        self.seal(f, client_log=self.connect(f.pid, "Mon Dec 18 2026 22:09:48.200"))
        with self.assertRaisesRegex(ValueError, "Invalid profile connection timestamp"):
            self.one(f)

    def test_final_inventory_and_shutdown_are_audited(self):
        f = self.fixtures[0]
        self.seal(f, extra_driver=PREFIX + "Loaded server driver SlimeVR (IServerTrackedDeviceProvider_004) from other\n")
        with self.assertRaisesRegex(ValueError, "Expected one server driver"):
            self.one(f)
        self.seal(f, final_suffix=f.shutdown_log.replace("Process 99:", "Process 19:"))
        with self.assertRaisesRegex(ValueError, "same-monitor shutdown"):
            self.one(f)
        self.seal(f, final_suffix=f.shutdown_log.removesuffix(f.exit))
        with self.assertRaisesRegex(ValueError, "Incomplete simulator inventory"):
            self.one(f)
        self.seal(f)
        with patch.object(replay, "replay_inventory", wraps=replay.replay_inventory) as audit:
            self.one(f)
            audit.assert_called_once()
