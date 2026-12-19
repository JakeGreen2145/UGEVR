import json
from pathlib import Path
import tempfile
import unittest

import verify


class Replay(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)
        for name in verify.FILES:
            path = self.root / "Player" / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(b"fixture")
        self.receipt = dict(before=verify.identities(self.root), buildExit=0, playerExit=0)
        self.rows = [verify.PREFIX + row for row in verify.EXPECTED]
        self.check(self.rows)

    def check(self, rows):
        (self.root / "result.json").write_text(json.dumps(self.receipt))
        (self.root / "player.log").write_text("\n".join(rows))
        verify.replay(self.root)

    def test_order(self):
        rows = self.rows
        for i in range(len(rows)):
            for changed in (rows[:i] + rows[i+1:], rows[:i] + [rows[i]] + rows[i:]):
                with self.assertRaises(ValueError):
                    self.check(changed)
        for changed in (rows[::-1], rows + ["UGEVR_DIAL complete"], rows + ["SIMULATED"],
                        rows + ["InvalidOperationException: failure"],
                        [row.replace("calls=1", "calls=2") for row in rows]):
            with self.assertRaises(ValueError):
                self.check(changed)

    def test_exits(self):
        for key in ("buildExit", "playerExit"):
            for code in (False, None, "0", 1):
                self.receipt[key] = code
                with self.assertRaises(ValueError):
                    self.check(self.rows)
            self.receipt[key] = 0

    def test_identity(self):
        player = self.root / "Player"
        for name in verify.FILES:
            (player / name).write_bytes(b"changed")
            with self.assertRaises(ValueError):
                self.check(self.rows)
            (player / name).write_bytes(b"fixture")
        (player / "GameAssembly.dll").touch()
        with self.assertRaises(ValueError):
            self.check(self.rows)


if __name__ == "__main__":
    unittest.main()
