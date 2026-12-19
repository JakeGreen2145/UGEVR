import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

import prepare
from verify import verify


TRUTH = """HOST_TRUTH 8 108 1 10 11 707
HOST_TRUTH 13 113 1 10 12 707
HOST_TRUTH 18 118 2 10 23 707
HOST_TRUTH 23 123 0 10 0 0
HOST_TRUTH 28 128 1 10 12 707
HOST_TRUTH 38 138 3 11 37 707"""


def trace(gap=20, scene=30, shift=0, updates=range(1, 41)):
    lines = ["startup=LateUpdate"]
    for seq, update in enumerate(updates, 1):
        gen, camera, handle, x = (1, 1, 10, 11)
        if update >= scene:
            gen, camera, handle, x = (4, 3, 11, 37)
        elif update >= 25:
            gen, x = 3, 12
        elif update >= gap:
            gen, camera, handle, x = (2, 0, 0, 0)
        elif update >= 15:
            gen, camera, x = 2, 2, 23
        elif update >= 10:
            x = 12
        dead = int(update in (gap, scene))
        pose = f"{x} 2 -3 0 .707 0 .707" if camera else "0 0 0 0 0 0 0"
        lines.append(f"sample {seq} {100 + update + shift} {gen} {camera} {handle} {dead} {pose}")
    lines.append("cleanup=Ok read=Drained")
    return "\n".join("[Info] UGEVR_HOST " + line for line in lines)


class Hosted(unittest.TestCase):
    def test_evidence(self):
        for gap in (20, 21):
            for scene in (30, 31):
                self.assertEqual(verify(TRUTH, trace(gap, scene)), 40)
        log = trace()
        for old, new in [("sample 4 ", "sample 3 "), ("1 37", "0 37"), ("11 2", "11 9"),
                         ("Drained", "Ok"), ("0 0 1 0", "0 0 1 3"), ("3 11 1", "2 11 1"),
                         ("sample 13 113", "sample 13 112"), ("113 1 1 10 0 12", "113 1 1 10 0 11")]:
            with self.subTest(old=old), self.assertRaises(ValueError):
                verify(TRUTH, log.replace(old, new))

    def test_frame_identity(self):
        for log in [trace(shift=1), trace(shift=-1), trace(updates=range(1, 38)),
                    trace(updates=[8, 13, 18, 23, 28, 38]),
                    trace(updates=[u for u in range(1, 41) if u != 18])]:
            with self.assertRaises(ValueError):
                verify(TRUTH, log)
        with self.assertRaises(ValueError):
            verify(TRUTH.replace("23 123", "23 124"), trace())

    def test_cli_rejects_cache_inside_player_before_fetch(self):
        with tempfile.TemporaryDirectory() as folder, patch.object(prepare.subprocess, "run") as fetch:
            root = Path(folder)
            player = root / "Player"
            player.mkdir()
            for cache in (player, player / "HostedCamera_Data/cache", root / "alias/../Player/cache"):
                with self.subTest(cache=cache), self.assertRaisesRegex(SystemExit, "cache"):
                    prepare.main([str(root / "Copy"), "--player", str(player), "--cache", str(cache), "--fetch"])
                fetch.assert_not_called()
                self.assertEqual(list(root.rglob("*")), [player])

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
