import hashlib
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

from diagnostics import run_smoke


class SmokeAdapterChecks(unittest.TestCase):
    adapter = "BepInEx/plugins/UnityVRInjector/UnityVRInjector.dll"
    mvid = "32876b2a-99ce-488b-81f0-4c3d3a386f12"
    empty = "00000000-0000-0000-0000-000000000000"

    def setUp(self):
        temporary = TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.package = Path(temporary.name) / "distribution"
        self.dll = self.package / "payload" / self.adapter
        self.dll.parent.mkdir(parents=True)
        content = b"synthetic adapter bytes"
        self.dll.write_bytes(content)
        self.payload = {self.adapter: hashlib.sha256(content).hexdigest()}
        reader = patch.object(run_smoke, "module_mvid", return_value=self.mvid)
        self.read_mvid = reader.start()
        self.addCleanup(reader.stop)

    def test_reads_mvid_from_verified_package_bytes(self):
        result = run_smoke.packaged_adapter(self.package, self.payload)
        self.assertEqual(result, self.mvid)
        self.read_mvid.assert_called_once_with(self.dll.read_bytes())

    def test_rejects_malformed_zero_and_noncanonical_module_ids(self):
        for value in ("", "bad-guid", self.empty, self.mvid.upper(), self.mvid.replace("-", ""),
                      "{" + self.mvid + "}"):
            with self.subTest(mvid=value), self.assertRaises(ValueError):
                self.read_mvid.return_value = value
                run_smoke.packaged_adapter(self.package, self.payload)

    def test_metadata_reader_failure_rejects_package(self):
        self.read_mvid.side_effect = ValueError("Unreadable module metadata")
        with self.assertRaises(ValueError):
            run_smoke.packaged_adapter(self.package, self.payload)

    def test_requires_payload_hash_at_the_exact_relative_path(self):
        digest = self.payload[self.adapter]
        for payload in ({}, {"payload/" + self.adapter: digest}, {self.adapter: None},
                        {self.adapter: ""}, {self.adapter: "0" * 64}):
            with self.subTest(payload=payload), self.assertRaises(ValueError):
                run_smoke.packaged_adapter(self.package, payload)
        self.read_mvid.assert_not_called()

    def test_rehashes_dll_even_if_metadata_matches(self):
        self.dll.write_bytes(b"changed after package verification")
        with self.assertRaises(ValueError):
            run_smoke.packaged_adapter(self.package, self.payload)
        self.read_mvid.assert_not_called()
