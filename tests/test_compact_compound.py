import os
from pathlib import Path
import stat
import tempfile
from types import SimpleNamespace
import unittest

from diagnostics.Unity6OpenVRFixture.compact_compound import file_bytes, linked


class CompoundEvidenceLinkTests(unittest.TestCase):
    def test_windows_reparse_attribute_is_refused_without_pathlib_junction_api(self):
        ordinary = SimpleNamespace(st_mode=stat.S_IFDIR, st_file_attributes=0)
        junction = SimpleNamespace(
            st_mode=stat.S_IFDIR,
            st_file_attributes=stat.FILE_ATTRIBUTE_REPARSE_POINT,
        )
        self.assertFalse(linked(ordinary))
        self.assertTrue(linked(junction))

    def test_file_bytes_refuses_multiple_links(self):
        with tempfile.TemporaryDirectory() as work:
            original = Path(work) / "eye.rgba"
            original.write_bytes(b"pixel")
            self.assertEqual(file_bytes(original, 5), b"pixel")
            os.link(original, Path(work) / "duplicate.rgba")
            with self.assertRaisesRegex(ValueError, "unexpected evidence file"):
                file_bytes(original, 5)


if __name__ == "__main__":
    unittest.main()
