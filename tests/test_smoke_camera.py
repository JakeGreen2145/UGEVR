import json
from pathlib import Path
import tempfile
import unittest

from diagnostics.smoke_scenarios import check_input_lifecycle


class SmokeCameraChecks(unittest.TestCase):
    """Outer Wilds title-to-player handoff followed by shutdown or explicit tracking restart."""

    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.folder = Path(temporary.name)
        self.owner = dict(run_id="b184dfe9-b5ea-4765-b14d-bb61943fca11", process_id=4321)
        self.write("receipt.yaml", dict(
            run_id=self.owner["run_id"], process_id="4321", injector_status="fresh", process_identity="matched",
            engine_callback_state="running", engine_callback_epoch="1", engine_thread_id="12",
            engine_update_count="2", engine_end_frame_count="1", submitted_pairs="1",
            engine_ready="true", runtime_ready="true", rendering_active="true"))

    def write(self, name, data):
        (self.folder / name).write_text(json.dumps(data), encoding="utf8")

    @staticmethod
    def diagnostic(index, state, reason=""):
        line = ("INPUT_DIAGNOSTIC profile=outer-1.4.1-dual-hand-right-menu-trigger-south-analog-v1 "
                f"status={state} resumed={bool(index)} resumeCount={index} reason={reason}")
        if state == "complete":
            line += (" neutralReads=3 requiredNeutralReads=3 addAttempts=1 queues=20 appliedStateSamples=32 "
                     "releaseAttempts=1 neutralObserved=True removeAttempts=1 cleanup=owned_device_and_layout_removed;"
                     "current=not_required;addFailures=0;removeFailures=0;layoutRegisters=1;layoutRemoves=1")
        return line

    def prepare(self, tracking=False, waiting=True):
        self.tracking = tracking
        self.events = []

        def event(kind, value, ticks, pairs, generation=1, revision=0):
            self.events.append(dict(kind=kind, value=value, ticks=ticks, frame=pairs + 1,
                                    submitted_pairs=pairs, generation=generation, revision=revision))

        if waiting:
            event("input", "waiting", 0, 0)
        event("camera", "27860", 10, 0)
        event("input", "active", 2200, 30)
        event("session", "runtime_ready", 5000, 100)
        event("input", "releasing", 5001, 100)
        event("camera", "450678", 5100, 100)
        event("session", "rendering", 5200, 101)
        event("input", "waiting", 5201, 101)
        event("input", "active", 7200, 139)  # Exactly two seconds after restored rendering.
        self.log = ["CAMERA selected=Camera depth=0", self.diagnostic(0, "active"),
                    self.diagnostic(0, "releasing", "camera_lost"), "CAMERA selected=PlayerCamera depth=0",
                    self.diagnostic(0, "complete", "camera_lost"), self.diagnostic(1, "waiting_neutral"),
                    self.diagnostic(1, "active")]
        if tracking:
            event("input", "releasing", 8000, 150)
            event("input", "stopped", 8001, 150)
            event("input", "disabled", 9000, 160, 2)
            event("input", "waiting", 9100, 160, 3, 2)
            event("input", "active", 11400, 190, 3, 2)
            self.log.extend([self.diagnostic(1, "complete", "tracking_lost"), self.diagnostic(2, "active")])
            for phase, returned in (("lost", False), ("returned", True)):
                self.write(f"tracking-{phase}.yaml", dict(
                    **self.owner, acknowledged_revision=0, gameplay_input_state="stopped",
                    rendering_active=returned, submitted_pairs=160 if returned else 150,
                    last_error="" if returned else "tracking: HMD pose unavailable"))
            for label, state in (("disabled", "disabled"), ("enabled", "waiting"), ("resumed", "active")):
                self.write(f"{label}.txt", dict(
                    run_id=self.owner["run_id"], process_id="4321", injector_status="fresh",
                    operation_result="acknowledged", acknowledged_revision="1" if label == "disabled" else "2",
                    gameplay_input_state=state, submitted_pairs="190" if label == "resumed" else "160",
                    rendering_active="true" if label == "resumed" else "false"))
        generation, revision = (4, 2) if tracking else (2, 0)
        event("input", "releasing", 12000, 200, generation, revision)
        event("input", "disabled", 12001, 200, generation, revision)
        self.log.append(self.diagnostic(2 if tracking else 1, "complete", "session_disabled"))

    def audit(self, **timeline_changes):
        for sequence, event in enumerate(self.events, 1):
            event["sequence"] = sequence
        total = len(self.events)
        snapshot = dict(**self.owner, schema_version=1, capacity=128, clock="stopwatch", ticks_per_second=1000,
                        total=total, dropped=0, write_failures=0, events=self.events)
        self.write("injector-timeline.yaml", snapshot | timeline_changes)
        self.write("injector-status.yaml", dict(
            **self.owner, timeline_total=total, timeline_written=total, timeline_dropped=0, timeline_write_failures=0,
            engine_callback_state="stopped", engine_callback_epoch=1, engine_thread_id=12,
            engine_update_count=250, engine_end_frame_count=220, submitted_pairs=200,
            engine_ready=False, runtime_ready=False, rendering_active=False))
        (self.folder / "input-lifecycle.txt").write_text("\n".join(self.log), encoding="utf8")
        return check_input_lifecycle(self.folder, "OuterWilds", 4321, tracking_loss=self.tracking)

    def test_camera_recovery_precedes_optional_tracking_restart(self):
        for tracking in (False, True):
            for waiting in (False, True):
                with self.subTest(tracking=tracking, waiting=waiting):
                    self.prepare(tracking, waiting)
                    metrics = self.audit()
                    self.assertEqual(metrics["cameraRecoveryPairs"], 39)
                    self.assertEqual(metrics["inputAdmissions"], 3 if tracking else 2)
                    self.assertTrue(metrics["inputReleased"])
                    self.assertEqual(metrics.get("trackingRestartVerified", False), tracking)

    def test_refuses_unattributed_or_incomplete_recovery(self):
        self.prepare()
        for mismatch in (dict(process_id=4322), dict(run_id="foreign")):
            with self.subTest(mismatch=mismatch), self.assertRaises(ValueError):
                self.audit(**mismatch)
        for index, change in ((8, dict(revision=1)), (8, dict(generation=2)), (8, dict(submitted_pairs=101)),
                              (6, dict(submitted_pairs=100)), (5, dict(submitted_pairs=99)),
                              (8, dict(ticks=7199)), (6, dict(value="runtime_ready")), (7, dict(value="stopped")),
                              (-1, dict(value="active"))):
            self.prepare()
            self.events[index].update(change)
            with self.subTest(index=index, change=change), self.assertRaises(ValueError):
                self.audit()

    def test_each_camera_and_device_must_be_accounted_for(self):
        for index, old, new in ((0, "Camera depth", "PlayerCamera depth"), (3, "PlayerCamera", "Camera"),
                                (4, "camera_lost", "tracking_lost"), (4, "neutralObserved=True", "neutralObserved=False"),
                                (4, "layoutRemoves=1", "layoutRemoves=0"), (6, "resumeCount=1", "resumeCount=2"),
                                (-1, "session_disabled", "camera_lost"), (-1, "releaseAttempts=1", "releaseAttempts=0")):
            self.prepare()
            self.assertIn(old, self.log[index])
            self.log[index] = self.log[index].replace(old, new)
            with self.subTest(index=index, old=old), self.assertRaises(ValueError):
                self.audit()
        for index in (4, -1):
            self.prepare()
            self.log.pop(index)
            with self.subTest(missing=index), self.assertRaises(ValueError):
                self.audit()

    def test_camera_recovery_cannot_replace_explicit_tracking_restart(self):
        self.prepare(tracking=True)
        self.log[7] = self.diagnostic(1, "complete", "camera_lost")
        with self.assertRaises(ValueError):
            self.audit()
        self.prepare(tracking=True)
        resumed = json.loads((self.folder / "resumed.txt").read_text(encoding="utf8"))
        self.write("resumed.txt", resumed | dict(run_id="other"))
        with self.assertRaises(ValueError):
            self.audit()
