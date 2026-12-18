import unittest

from diagnostics.smoke_scenarios import check_callbacks


class SmokeCallbackChecks(unittest.TestCase):
    def setUp(self):
        # The controller serializes all fields as strings. The final injector
        # heartbeat uses native YAML integers and booleans.
        self.receipt = dict(
            run_id="b184dfe9-b5ea-4765-b14d-bb61943fca11", process_id="4321",
            injector_status="fresh", process_identity="matched",
            engine_callback_state="running", engine_callback_epoch="3", engine_thread_id="12",
            engine_update_count="2", engine_end_frame_count="1", submitted_pairs="1",
            engine_ready="true", runtime_ready="true", rendering_active="true")
        self.status = dict(
            run_id=self.receipt["run_id"], process_id=4321,
            engine_callback_state="stopped", engine_callback_epoch=3, engine_thread_id=12,
            engine_update_count=19, engine_end_frame_count=14, submitted_pairs=9,
            engine_ready=False, runtime_ready=False, rendering_active=False)

    def test_running_to_stopped_reports_independent_deltas(self):
        self.assertEqual(check_callbacks(self.receipt, self.status),
                         {"callbackUpdates": 17, "callbackEndFrames": 13})

    def test_legacy_needs_both_callback_groups_absent(self):
        fields = ("engine_callback_state", "engine_callback_epoch", "engine_thread_id",
                  "engine_update_count", "engine_end_frame_count")
        old_receipt = {k: v for k, v in self.receipt.items() if k not in fields}
        old_status = {k: v for k, v in self.status.items() if k not in fields}
        self.assertEqual(check_callbacks(old_receipt, old_status), {})
        for receipt, status in ((self.receipt, old_status), (old_receipt, self.status)):
            with self.assertRaises(ValueError):
                check_callbacks(receipt, status)
        for key in fields:
            with self.subTest(only_field=key), self.assertRaises(ValueError):
                check_callbacks({**old_receipt, key: self.receipt[key]}, old_status)

    def test_each_required_field_is_observable(self):
        for side, record in enumerate((self.receipt, self.status)):
            for key in record:
                pair = [self.receipt.copy(), self.status.copy()]
                del pair[side][key]
                with self.subTest(side=side, missing=key), self.assertRaises(ValueError):
                    check_callbacks(*pair)

    def test_refuses_wrong_identity_or_phase(self):
        for key, value in (("injector_status", "stale"), ("process_identity", "exited"),
                           ("engine_callback_state", "suspended"), ("engine_ready", "false"),
                           ("runtime_ready", "false"), ("rendering_active", "false")):
            with self.subTest(receipt=key), self.assertRaises(ValueError):
                check_callbacks({**self.receipt, key: value}, self.status)
        for key, value in (("run_id", "c8984d0f-ae33-42e1-850a-f5df45d51f94"), ("process_id", 4322),
                           ("engine_callback_epoch", 4), ("engine_thread_id", 13),
                           ("engine_callback_state", "running"), ("engine_callback_state", "suspended"),
                           ("engine_ready", True), ("runtime_ready", True), ("rendering_active", True)):
            with self.subTest(status=key, value=value), self.assertRaises(ValueError):
                check_callbacks(self.receipt, {**self.status, key: value})
        for key in ("engine_callback_epoch", "engine_thread_id"):
            with self.subTest(nonpositive=key), self.assertRaises(ValueError):
                check_callbacks({**self.receipt, key: "0"}, {**self.status, key: 0})

    def test_requires_startup_thresholds_and_strict_progress(self):
        for key in ("engine_update_count", "engine_end_frame_count", "submitted_pairs"):
            initial = int(self.receipt[key])
            with self.subTest(below_threshold=key), self.assertRaises(ValueError):
                check_callbacks({**self.receipt, key: str(initial - 1)}, self.status)
            for final in (initial, initial - 1):
                with self.subTest(counter=key, final=final), self.assertRaises(ValueError):
                    check_callbacks(self.receipt, {**self.status, key: final})

    def test_refuses_malformed_or_wrongly_typed_fields(self):
        for key, value in (("engine_update_count", "2.0"), ("engine_thread_id", 12),
                           ("engine_ready", True)):
            with self.subTest(receipt=key), self.assertRaises(ValueError):
                check_callbacks({**self.receipt, key: value}, self.status)
        for key, value in (("engine_update_count", "19"), ("engine_callback_epoch", 3.0),
                           ("engine_ready", 0), ("rendering_active", "false")):
            with self.subTest(status=key), self.assertRaises(ValueError):
                check_callbacks(self.receipt, {**self.status, key: value})
