from pathlib import Path
import subprocess
import unittest
from unittest.mock import patch

import check_offline


class OfflineChecks(unittest.TestCase):
    def test_empty_replay_suite_is_rejected(self):
        with patch.object(check_offline.unittest.defaultTestLoader, "discover",
                          return_value=unittest.TestSuite()) as discover:
            with self.assertRaisesRegex(RuntimeError, "test_verify.py"):
                check_offline.check_suite("test_verify.py")
        discover.assert_called_once_with(str(check_offline.HERE), pattern="test_verify.py")

    def test_empty_zero_exit_build_is_rejected(self):
        empty_build = subprocess.CompletedProcess(["dotnet", "build"], 0, stdout="")
        with patch.object(check_offline.subprocess, "run", return_value=empty_build):
            with patch.object(Path, "glob", return_value=iter(())):
                with self.assertRaisesRegex(RuntimeError, "Missing fresh compiled output"):
                    check_offline.compile_references("dotnet", Path("empty-build"))
