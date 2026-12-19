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

    def test_mono_log_suffix(self):
        padded = [row + " " for row in self.rows]
        self.check(padded)
        for i, row in enumerate(self.rows):
            mixed = self.rows.copy()
            mixed[i] = padded[i]
            self.check(mixed)
            for suffix in ("  ", "\t", "\t ", " \t", "\u00a0", "\v", " extra"):
                with self.subTest(index=i, suffix=suffix), self.assertRaises(ValueError):
                    mixed[i] = row + suffix
                    self.check(mixed)

    def test_padded_marker_integrity(self):
        rows = [row + " " for row in self.rows]
        for before, after in (("approval=unused", "approval=granted"),
                              ("first=unique approval", "first=unique  approval"),
                              ("unused=destroyed", "unused=live"),
                              ("stale=refused", "stale=accepted"),
                              ("calls=1", "calls=2")):
            with self.subTest(change=after), self.assertRaises(ValueError):
                self.check([row.replace(before, after) for row in rows])
        for changed in (rows[::-1], rows[1:], rows + rows[-1:]):
            with self.assertRaises(ValueError):
                self.check(changed)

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
