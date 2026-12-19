from pathlib import Path
import subprocess
import unittest
from unittest.mock import patch

import check_offline


class OfflineChecks(unittest.TestCase):
    def test_empty_zero_exit_build_is_rejected(self):
        empty_build = subprocess.CompletedProcess(["dotnet", "build"], 0, stdout="")
        with patch.object(check_offline.subprocess, "run", return_value=empty_build):
            with patch.object(Path, "glob", return_value=iter(())):
                with self.assertRaisesRegex(RuntimeError, "Missing fresh compiled output"):
                    check_offline.compile_references("dotnet", Path("empty-build"))
