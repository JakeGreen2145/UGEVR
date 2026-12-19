import json
from pathlib import Path
import tempfile
import unittest

import verify


class Controls(unittest.TestCase):
    def test_trace(self):
        rows = [verify.PREFIX + item for item in verify.EXPECTED]
        verify.trace("\n".join(rows), 0, 0)
        for i in range(len(rows)):
            for case in (rows[:i] + rows[i+1:], rows[:i] + [rows[i]] + rows[i:]):
                with self.assertRaises(ValueError):
                    verify.trace("\n".join(case), 0, 0)
        for case in (rows[::-1], rows + ["SIMULATED"], rows + ["InvalidOperationException: error"],
                     [line.replace("calls=1", "calls=2") for line in rows],
                     [line.replace("il2cpp", "mono") for line in rows]):
            with self.assertRaises(ValueError):
                verify.trace("\n".join(case), 0, 0)

    def test_exit(self):
        log = "\n".join(verify.PREFIX + item for item in verify.EXPECTED)
        for invalid in (None, False, "0", 1, -1):
            with self.assertRaises(ValueError):
                verify.trace(log, invalid, 0)
            with self.assertRaises(ValueError):
                verify.trace(log, 0, invalid)

    def test_inputs(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            for item in verify.FILES:
                path = root / "Player" / item
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_bytes(b"control")
            (root / "result.json").write_text(json.dumps(dict(
                before=verify.identities(root), buildExit=0, playerExit=0)))
            (root / "player.log").write_text("\n".join(verify.PREFIX + row for row in verify.EXPECTED))
            verify.replay(root)
            path.write_bytes(b"changed")
            with self.assertRaises(ValueError):
                verify.replay(root)


if __name__ == "__main__":
    unittest.main()
