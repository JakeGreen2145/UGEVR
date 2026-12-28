"""Check the notices shipped with UGEVR."""
from pathlib import Path
import unittest


class DistributionDocs(unittest.TestCase):
    def test_distribution_notice_carries_project_license(self):
        root = Path(__file__).resolve().parents[1]
        license_text = (root / "LICENSE").read_text(encoding="utf-8").strip()
        notices = (root / "THIRD_PARTY_NOTICES.md").read_text(encoding="utf-8")
        self.assertTrue(license_text)
        self.assertIn(license_text, notices)
