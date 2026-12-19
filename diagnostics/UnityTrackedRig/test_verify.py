import json
from pathlib import Path
import tempfile
import unittest

import verify


class Controls(unittest.TestCase):
    il2cpp = False
    backend_files = ("Rig_Data/Managed/Assembly-CSharp.dll", "Rig_Data/Managed/UGEVR.Pose.dll")

    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)
        for name in ("Player/Rig.exe", "Player/UnityPlayer.dll", *("Player/" + n for n in self.backend_files),
                     "Player/Rig_Data/Plugins/UGEVR.OpenXR.dll",
                     "Assets/Plugins/x86_64/UGEVR.OpenXR.dll"):
            path = self.root / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(b"fixture")
        self.result = dict(before=verify.identities(self.root, il2cpp=self.il2cpp), buildExit=0, playerExit=0)
        self.rows = [verify.PREFIX + event for event in verify.EVENTS]
        if self.il2cpp:
            self.rows.insert(0, "UGEVR_RIG backend=il2cpp windows=x64 unity=2019.4.31f1")
        self.check(self.rows)

    def check(self, rows):
        (self.root / "result.json").write_text(json.dumps(self.result))
        (self.root / "player.log").write_text("\n".join(rows))
        verify.replay(self.root, il2cpp=self.il2cpp)

    def test_backend(self):
        with self.assertRaises(ValueError):
            verify.replay(self.root, il2cpp=not self.il2cpp)
        mixed = self.root / "Player" / ("Rig_Data/Managed/UGEVR.Pose.dll" if self.il2cpp else "GameAssembly.dll")
        mixed.parent.mkdir(parents=True, exist_ok=True)
        mixed.touch()
        with self.assertRaises(ValueError):
            verify.identities(self.root, il2cpp=self.il2cpp)

    def test_trace(self):
        rows = [row + " " for row in self.rows]
        self.check(rows)
        for i, row in enumerate(rows):
            for replacement in ([], [row, row], [row + " "], [row + "\t"]):
                with self.assertRaises(ValueError):
                    self.check(rows[:i] + replacement + rows[i+1:])
        for bad in (rows[::-1], rows + ["SIMULATED"], rows + ["InvalidOperationException: failure"],
                    [row.replace("callbacks=2", "callbacks=3") for row in rows],
                    [row.replace("retired=expired", "retired=accepted") for row in rows]):
            with self.assertRaises(ValueError):
                self.check(bad)

    def test_exits(self):
        for field in ("playerExit", "buildExit"):
            for bad in (1, None, False, "0"):
                self.result[field] = bad
                with self.assertRaises(ValueError):
                    self.check(self.rows)
            self.result[field] = 0

    def test_inputs(self):
        for name in self.result["before"]:
            path = self.root / "Player" / name
            path.write_bytes(b"changed")
            with self.assertRaises(ValueError):
                self.check(self.rows)
            path.write_bytes(b"fixture")
        (self.root / "Player/Rig_Data/Plugins/openvr_api.dll").touch()
        with self.assertRaises(ValueError):
            self.check(self.rows)


class Il2CppControls(Controls):
    il2cpp = True
    backend_files = ("GameAssembly.dll", "Rig_Data/il2cpp_data/Metadata/global-metadata.dat")

    def test_missing_aot_inputs(self):
        for name in self.backend_files:
            path = self.root / "Player" / name
            path.unlink()
            with self.assertRaises(ValueError):
                verify.identities(self.root, il2cpp=True)
            path.write_bytes(b"fixture")


if __name__ == "__main__":
    unittest.main()
