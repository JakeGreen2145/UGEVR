import hashlib
import json
from pathlib import Path
import tempfile
import unittest

import verify


class Controls(unittest.TestCase):
    def test_late_replay_with_independent_pins(self):
        events = list(verify.EXPECTED[:2])
        for generation, instance, start in ((1, -32, 4), (2, -44, 12)):
            phases = ("waiting" if generation == 1 else "stale-refused", "read0", "read37", "silent", "silent")
            for i, phase in enumerate(phases):
                events.append(f"late={5*(generation-1)+1+i} frame={start+i} thread=3 generation={generation} "
                              f"instance={instance} phase={phase} reads={min(i, 2)}")
            events.append(f"retired={generation} unloads=1 destroyed=true stale=refused calls=1")
        events.append("complete")
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            for item in verify.FILES:
                path = root / "Player" / item
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_bytes(item.encode())
            before = verify.identities(root)
            result = root / "result.json"
            result.write_text(json.dumps(dict(before=before, buildExit=0, playerExit=0)))
            log = root / "player.log"

            def pin(rows):
                raw = "\r\n".join(verify.PREFIX + line for line in rows).encode()
                log.write_bytes(raw)
                return verify.inventory_digest(before), hashlib.sha256(raw).hexdigest()

            pins = pin(events)
            verify.replay(root, pins)
            with self.assertRaises(ValueError):
                verify.replay(root)
            log.write_bytes(log.read_bytes() + b"\n")
            with self.assertRaisesRegex(ValueError, "pin mismatch"):
                verify.replay(root, pins)
            # Re-pin every malformed trace so the semantic check has to reject it.
            for old, new in (("late=10", "late=9"), ("frame=5", "frame=7"), ("thread=3", "thread=9"),
                             ("generation=2", "generation=1"), ("instance=-32", "instance=0"),
                             ("instance=-44", "instance=-32"), ("phase=read37", "phase=read0"),
                             ("stale-refused", "waiting"), ("silent", "read37"), ("reads=2", "reads=3"),
                             ("unloads=1", "unloads=2"), ("calls=1", "calls=0"), ("destroyed=true", "destroyed=false")):
                changed = "\n".join(events).replace(old, new, 1).splitlines()
                with self.subTest(fault=old), self.assertRaises(ValueError):
                    verify.replay(root, pin(changed))
            for rows in (events[:-1], events[:5] + events[6:], events + ["complete"], verify.EXPECTED,
                         [line.replace("-44", "-32") for line in events],
                         [line.replace("frame=1", "frame=91") for line in events]):
                with self.assertRaises(ValueError):
                    verify.replay(root, pin(rows))
            pin(events)
            path.write_bytes(b"changed")
            result.write_text(json.dumps(dict(before=verify.identities(root), buildExit=0, playerExit=0)))
            with self.assertRaisesRegex(ValueError, "pin mismatch"):
                verify.replay(root, pins)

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
