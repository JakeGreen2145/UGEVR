from pathlib import Path
from subprocess import CalledProcessError
import tempfile
import unittest
from unittest.mock import patch

from diagnostics.injected_stack import run


class StackAdmission(unittest.TestCase):
    def test_refusal_precedes_fixture_changes_and_launch(self):
        name = "unity-stack-" + "d"*32
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            player = root / "build" / name / "Player"
            player.mkdir(parents=True)
            (player / "Stack.exe").touch()
            probe = root / "probe.exe"
            probe.touch()
            with patch("diagnostics.injected_stack.ROOT", root), patch("diagnostics.injected_stack.PROBE", probe), \
                    patch("diagnostics.injected_stack.package_identity", return_value=({}, {})), \
                    patch("diagnostics.injected_stack.check_admission") as check, \
                    patch("diagnostics.injected_stack.subprocess.run") as launch:
                check.side_effect = CalledProcessError(1, "admission")
                with self.assertRaises(CalledProcessError):
                    run(name, root / "package", admission_hash="a"*64)
                self.assertFalse((player / "BepInEx").exists())
                launch.assert_not_called()
                check.assert_called_once_with(root / "evidence" / name, "a"*64)

                check.reset_mock(side_effect=True)
                check.side_effect = [None, CalledProcessError(1, "admission")]
                with self.assertRaises(CalledProcessError):
                    run(name, root / "package", admission_hash="a"*64)
                self.assertEqual(check.call_count, 2)
                launch.assert_not_called()


if __name__ == "__main__":
    unittest.main()
