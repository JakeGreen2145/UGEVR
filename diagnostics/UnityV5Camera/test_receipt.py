import sys
from pathlib import Path
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "UnityV5Player"))
import observe


def sample():
    lines = ["Initialize engine version: 2019.4.31f1 (bd5abf232a62)", "Version: Direct3D 12"]
    for n, t, done in [(1, 123456789, 0), (2, 134567900, 0), (3, 145679011, 0), (3, 145679011, 1)]:
        prefix = "pass draws=6 restored=1" if done else "pair"
        suffix = "" if done else f" managed=1,{n},{t},42,1"
        lines.append(f"UGEVR_CAMERA {prefix} route=GL issuer=12 epoch=1 boot=24 render=24 marker={24*done} "
                     f"callbacks={n} invalid=0 left=128x64,27,1 right=128x64,27,1 before={n} submitted={n+1} "
                     f"completed={n+1} take=3 privateFence=1 matched=8192,8192 drained={done} xr=scripted "
                     f"generation=1 number={n} time={t} revision=42 epochXR=1 phase=7 projection=1 closed={done}{suffix}")
    return lines


class CameraChecks(unittest.TestCase):
    def test_complete(self):
        log = "\n".join(sample())
        self.assertEqual(observe.verify(log, camera=True)["draws"], 6)
        with self.assertRaises(ValueError):
            observe.verify(log, scripted=True)

    def test_drift(self):
        log = "\n".join(sample())
        for old, new in [("render=24", "render=25"), ("before=2", "before=1"), ("matched=8192", "matched=8191"),
                         ("privateFence=1", "privateFence=0"), ("projection=1", "projection=0"), ("closed=1", "closed=0"),
                         ("restored=1", "restored=0"), ("draws=6", "draws=5"), ("marker=24", "marker=0"),
                         ("134567900", "123456789"), ("revision=42", "revision=43"), ("epochXR=1", "epochXR=2"),
                         ("managed=1,2", "managed=1,1"), ("completed=3", "completed=2"), ("callbacks=2", "callbacks=1")]:
            with self.subTest(old=old), self.assertRaises(ValueError):
                observe.verify(log.replace(old, new, 1), camera=True)

    def test_order(self):
        a, b, one, two, three, end = sample()
        for lines in [[one, two, end], [one, two, two, end], [two, one, three, end], [one, two, three, end, end]]:
            with self.assertRaises(ValueError):
                observe.verify("\n".join([a, b] + lines), camera=True)


if __name__ == "__main__":
    unittest.main()
