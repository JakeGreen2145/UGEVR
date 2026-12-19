import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

import prepare
from verify import verify


class Hosted(unittest.TestCase):
    def test_evidence(self):
        truth = """HOST_TRUTH 8 1 10 11 707
HOST_TRUTH 13 1 10 12 707
HOST_TRUTH 18 2 10 23 707
HOST_TRUTH 23 0 10 0 0
HOST_TRUTH 28 1 10 12 707
HOST_TRUTH 38 3 11 37 707"""
        trace = """startup=LateUpdate
sample 1 1 1 10 0 11 2 -3 0 .707 0 .707
sample 2 1 1 10 0 12 2 -3 0 .707 0 .707
sample 3 2 2 10 0 23 2 -3 0 .707 0 .707
sample 4 2 0 0 1 0 0 0 0 0 0 0
sample 5 3 1 10 0 12 2 -3 0 .707 0 .707
sample 6 4 3 11 1 37 2 -3 0 .707 0 .707
cleanup=Ok read=Drained"""
        log = "\n".join("[Info] UGEVR_HOST " + line for line in trace.splitlines())
        self.assertEqual(verify(truth, log), 6)
        for old, new in [("sample 4", "sample 3"), ("1 37", "0 37"), ("11 2", "11 9"),
                         ("Drained", "Ok"), ("0 0 1 0", "0 0 1 3"), ("3 11 1", "2 11 1")]:
            with self.assertRaises(ValueError):
                verify(truth, log.replace(old, new))

    def test_stage(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            source = root / "Player"
            data = source / "HostedCamera_Data"
            meta = data / "il2cpp_data/Metadata/global-metadata.dat"
            meta.parent.mkdir(parents=True)
            meta.write_bytes(b"metadata")
            (data / "globalgamemanagers").write_bytes(b"2019.4.31f1\0")
            for name in ("HostedCamera.exe", "GameAssembly.dll", "UnityPlayer.dll"):
                (source / name).write_bytes(b"MZ" + bytes(58) + b"\x40\0\0\0PE\0\0\x64\x86")
            dest = root / "Copy"
            proxy = source / "winhttp.dll"
            proxy.touch()
            with self.assertRaises(SystemExit):
                prepare.stage(source, dest, root)
            proxy.unlink()
            with patch.object(prepare, "build", lambda out, _: (out / "bundle").mkdir(parents=True)):
                prepare.stage(source, dest, root)
                self.assertEqual((dest / meta.relative_to(source)).read_bytes(), b"metadata")
                with self.assertRaises(SystemExit):
                    prepare.stage(source, dest, root)
                with self.assertRaises(SystemExit):
                    prepare.stage(source, source, root)


if __name__ == "__main__":
    unittest.main()
