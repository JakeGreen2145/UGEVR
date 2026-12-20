from hashlib import sha256
import unittest

from diagnostics.UnityLocalInput.verify import verify


def trace():
    rows = ["Unity initialization"]
    for user, device, phases in ((7, 41, (5, 7, 8)), (9, 42, (14,))):
        rows.append(f"LOCAL_INPUT paired user={user} device={device} peerUser=3 peerDevice=20 scheme=OwnedGamepad")
        for phase in phases:
            if phase == 7:
                values = [("Throttle", 0, 0), ("Move", 0, 0), ("Release", 0, 0), ("Look", 0, 0)]
            else:
                values = [("Look", 0, -0.5), ("Interact", 1, 0), ("Move", 0.5, 0), ("Throttle", 0.4, 0)]
            start = len(rows)
            for action, x, y in values:
                rows.append(f"LOCAL_INPUT receipt user={user} device={device} phase={phase} frame={100+phase} "
                            f"update=Dynamic updateCount={200+phase} action={action} x={x} y={y}")
            if phase == 7:
                rows.append("LOCAL_INPUT receipt user=3 device=20 phase=7 frame=107 update=Dynamic "
                            "updateCount=207 action=Move x=1 y=0")
            rows[start:start] = [line.replace(" receipt ", " callback ") for line in reversed(rows[start:])]
        rows.append("LOCAL_INPUT revoked owned_device_and_layout_removed;current=prior_restored;"
                    "addFailures=0;removeFailures=0;layoutRegisters=1;layoutRemoves=1")
    rows.append("LOCAL_INPUT passed local=16 peer=1 dynamic=true")
    return rows


def replay(rows, suffix="", code=0):
    data = "".join(line + suffix + "\r\n" for line in rows).encode()
    return verify(data, sha256(data).hexdigest(), code)


class LocalInputReplay(unittest.TestCase):
    def test_two_pairings_one_peer(self):
        for suffix in ("", " "):
            result = replay(trace(), suffix)
            self.assertEqual(result["localUsers"], [7, 9])
            self.assertEqual(result["localDevices"], [41, 42])
            self.assertEqual(result["peerDevice"], 20)
            self.assertEqual(result["callbacks"], 17)
            self.assertEqual([b["phase"] for b in result["batches"]], [5, 7, 8, 14])

    def test_recipient_cannot_replace_callback(self):
        rows = trace()
        for token in (" callback ", " receipt "):
            i = next(i for i, line in enumerate(rows) if token in line and "Throttle" in line)
            for old, new in (("user=7", "user=3"), ("device=41", "device=20"),
                             ("x=0.4", "x=0.4001"), ("updateCount=205", "updateCount=206")):
                self.assertIn(old, rows[i])
                with self.subTest(token=token, old=old), self.assertRaises(ValueError):
                    replay(rows[:i] + [rows[i].replace(old, new)] + rows[i+1:])
        with self.assertRaises(ValueError):
            replay([line for line in rows if " callback " not in line])

    def test_bound_bytes_and_exit(self):
        with self.assertRaises(ValueError):
            verify("\n".join(trace()).encode(), "0" * 64, 0)
        with self.assertRaises(ValueError):
            replay(trace(), code=1)

    def test_no_receipt_is_optional_or_repeatable(self):
        lines = trace()
        for i in range(1, len(lines)):
            with self.subTest(i=i), self.assertRaises(ValueError):
                replay(lines[:i] + lines[i+1:])
            with self.subTest(i=i), self.assertRaises(ValueError):
                replay(lines[:i+1] + lines[i:])

    def test_repin_semantic_failures(self):
        data = "\n".join(trace())
        for old, new in (
            ("user=9", "user=7"), ("device=42", "device=41"), ("peerDevice=20", "peerDevice=41"),
            ("peerUser=3", "peerUser=6"), ("user=3 device=20", "user=7 device=41"),
            ("Dynamic", "Fixed"), ("frame=105", "frame=106"), ("phase=5", "phase=6"),
            ("updateCount=207", "updateCount=208"), ("x=0.4", "x=1"), ("y=-0.5", "y=0.5"),
            ("Interact", "Release"), ("Release", "Interact"), ("layoutRemoves=1", "layoutRemoves=0"),
            ("prior_restored", "external_current_preserved"), ("x=1", "x=NaN"),
        ):
            self.assertIn(old, data)
            with self.subTest(old=old), self.assertRaises(ValueError):
                replay(data.replace(old, new, 1).splitlines())
        with self.assertRaises(ValueError):
            replay(data.replace("frame=114", "frame=109").splitlines())
        for extra in ("LOCAL_FEEDBACK passed", "System.InvalidOperationException: cleanup", trace()[8]):
            with self.subTest(extra=extra), self.assertRaises(ValueError):
                replay(trace() + [extra])
