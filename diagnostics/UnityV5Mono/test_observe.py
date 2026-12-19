import subprocess
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

import observe as o


def evidence():
    lines = ["Initialize engine version: 2019.4.31f1 (bd5abf232a62)", "Version: Direct3D 12"]
    native = []
    for n in range(1, 49):
        time = 123456789 + (n-1)*11111111
        lines.append(f"UGEVR_MONO pair 1 {n} {time} 42 1")
        native.append(f"pair {n} {time} 8192 8192")
    return ("\n".join(lines + ["UGEVR_MONO pass draws=96 restored=1 closed=1"]),
            "\n".join(native + ["close CCLSI"]))


class Checks(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name).resolve()
        self.editor = self.root / "editor.exe"
        self.editor.write_bytes(b"editor")
        files = {}
        for name in [o.LOADER, "Overlay/" + o.PLUGIN, "Overlay/" + o.INJECTOR, "Overlay/winhttp.dll",
                     "Overlay/BepInEx/core/BepInEx.dll", "Overlay/doorstop_config.ini",
                     "Project/Assets/V5PlayerProbe.cs", "Project/Assets/Editor/BuildV5Player.cs"]:
            file = self.root / name
            file.parent.mkdir(parents=True, exist_ok=True)
            file.write_bytes((o.HERE / file.name).read_bytes() if name.endswith(".cs") else b"data")
            files[name] = o.digest(file)
        self.sha = o.save(self.root / "preflight.json", dict(profile="v5-mono", files=files,
                          editor=str(self.editor), editorHash=o.digest(self.editor)))
        self.code = 0
        self.shadow = False

    def simulate(self, args, cwd, timeout):
        log = Path(args[-1])
        if log.name == "editor.log":
            for key in ["V5Mono.exe", "UnityPlayer.dll", "V5Mono_Data/Managed/Assembly-CSharp.dll"]:
                file = cwd / "Player" / key
                file.parent.mkdir(parents=True, exist_ok=True)
                file.write_bytes(b"binary")
            if self.shadow:
                (cwd / "Player/UGEVRV5TRANSPORT.dll").write_bytes(b"wrong")
            log.write_text("build")
            return subprocess.CompletedProcess(args, 0)
        self.assertEqual(args[-4:-2], ["-ugevrOpenXRV5", str(self.root / o.LOADER)])
        managed, proof = evidence()
        if self.code:
            log.write_text("UGEVR_MONO refused=boot")
        else:
            log.write_text(managed)
            (self.root / o.PROOF).write_text(proof)
        return subprocess.CompletedProcess(args, self.code)

    def capture(self):
        with patch("subprocess.run", side_effect=self.simulate):
            o.observe(self.root, self.sha, self.editor)
        return o.replay(self.root, self.sha)

    def test_bound(self):
        self.assertEqual(self.capture()["pairs"], 48)
        with self.assertRaises(ValueError):
            self.capture()
        (self.root / o.PROOF).write_text("close CCLSI")
        with self.assertRaises(ValueError):
            o.replay(self.root, self.sha)

    def test_failed(self):
        self.code = 1
        self.assertEqual(self.capture()["observations"], ["UGEVR_MONO refused=boot"])

    def test_loader(self):
        (self.root / o.LOADER).write_bytes(b"other")
        with patch("subprocess.run") as run, self.assertRaises(ValueError):
            o.observe(self.root, self.sha, self.editor)
        run.assert_not_called()

    def test_shadow(self):
        self.shadow = True
        with self.assertRaises(ValueError):
            self.capture()
        self.assertFalse((self.root / "player-request.json").exists())

    def test_pairs(self):
        managed, native = evidence()
        for old, new in [("8192", "8191"), ("close CCLSI", "close CICLS"), ("123456789", "23"),
                         ("pair 2 ", "pair 1 ")]:
            with self.assertRaises(ValueError):
                o.verify(managed, native.replace(old, new, 1))
        for old, new in [("draws=96", "draws=94"), ("42 1", "43 1"), ("1 48 ", "1 47 "),
                         ("restored=1", "restored=0"), ("Direct3D 12", "Direct3D 11")]:
            with self.assertRaises(ValueError):
                o.verify(managed.replace(old, new, 1), native)


if __name__ == "__main__":
    unittest.main()
