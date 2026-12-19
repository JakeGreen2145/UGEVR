"""Exercise refusal and build evidence paths with inert files only."""
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

import probe
import replay
import json


@patch("probe.subprocess.run")
class Evidence(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        self.editor = self.root / "Unity.exe"

    def test_missing_module(self, launch):
        with self.assertRaisesRegex(SystemExit, "Missing IL2CPP variation"):
            probe.build(self.root, self.editor)
        launch.assert_not_called()

    def test_changed_player(self, launch):
        data = self.root / "Data"
        plugin = "Plugins/x86_64/" + probe.PLUGIN
        for path in (data / "PlaybackEngines/windowsstandalonesupport/Variations"
                     / "win64_nondevelopment_il2cpp/UnityPlayer.dll",
                     data / "il2cpp/build/deploy/net471/il2cpp.exe",
                     self.root / "Assets" / plugin, self.root / "editor.log"):
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(b"inert")
        probe.save(self.root / "inputs.json", dict(assets=probe.inventory(self.root / "Assets"), revision=probe.REVISION))
        player = self.root / "Player"
        for name in (probe.EXE, "UnityPlayer.dll", "GameAssembly.dll", "Il2CppCamera_Data/" + plugin,
                     "Il2CppCamera_Data/il2cpp_data/Metadata/global-metadata.dat"):
            path = player / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(b"inert")
        probe.build(self.root, self.editor)
        launch.assert_called_once()
        launch.reset_mock()
        before = probe.digest(self.root / "build.json")

        def replace_manifest(command, **kwargs):
            Path(command[-1]).write_text("untrusted")
            (self.root / "build.json").write_text("{}")
            return probe.subprocess.CompletedProcess(command, 0)

        manifest = (self.root / "build.json").read_bytes()
        launch.side_effect = replace_manifest
        with self.assertRaisesRegex(SystemExit, "Changed build manifest"):
            probe.run(self.root)
        receipt = next(self.root.glob("run-*/run.json"))
        self.assertEqual(json.loads(receipt.read_text())["build"], before)
        with self.assertRaisesRegex(SystemExit, "Changed build.json"):
            replay.replay(receipt.parent)
        (self.root / "build.json").write_bytes(manifest)
        launch.reset_mock()
        (player / "GameAssembly.dll").write_bytes(b"changed")
        with self.assertRaisesRegex(SystemExit, "Changed player"):
            probe.run(self.root)
        launch.assert_not_called()


if __name__ == "__main__":
    unittest.main()
