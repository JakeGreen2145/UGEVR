import json
import os
from pathlib import Path
from subprocess import CalledProcessError
import tempfile
import unittest
from unittest.mock import patch

from diagnostics.injected_stack import run
from diagnostics.stack_inventory_producer import publish
from diagnostics.stack_inventory_proof import verify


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


@unittest.skipUnless(os.name == "nt", "Windows PowerShell fixtures")
class SharedStackInventory(unittest.TestCase):
    def test_shared_phases_publish_consumer_compatible_proof(self):
        from test_smoke_inventory import InventoryFixture, PREFIX, write

        with tempfile.TemporaryDirectory() as directory:
            fixture = InventoryFixture(Path(directory), kind="unity-stack", profile="canted", game="Stack")
            receipt = fixture.folder / "session/receipt.yaml"
            launch_bytes = receipt.read_bytes()
            launch = json.loads(launch_bytes)
            (fixture.folder / "launch.yaml").write_bytes(launch_bytes)
            write(fixture.folder / "result.json", dict(run=fixture.run, restored=True))
            fixture.scene += (
                PREFIX + f"AppInfoManager.ProcessConnected BEGIN 101 {launch['executable']}"
                " 1 system.generated.stack.exe\n"
            )
            digest = fixture.phase("Admit")
            fixture.phase("Check", digest)
            # Exercise the same post-player, pre-shutdown check as the wrapper.
            write(fixture.log, fixture.initial + fixture.scene)
            fixture.phase("Check", digest)
            write(fixture.log, fixture.initial + fixture.scene + fixture.exit)
            completed = fixture.phase("Complete", digest)
            write(fixture.folder / "stack-completed-inventory.json", completed)
            publish(fixture.folder)
            shutdown = json.loads((fixture.folder / "shutdown.json").read_bytes())
            self.assertTrue(verify(fixture.folder, launch, launch_bytes, shutdown)[0])


if __name__ == "__main__":
    unittest.main()
