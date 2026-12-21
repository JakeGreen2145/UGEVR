import copy
import struct
import unittest

from diagnostics import il2cpp_openvr_stack_evidence as evidence


NONCE = "15" * 16
ROWS = [f"host unity=2019.4.31f1 backend=IL2CPP pipeline=Built-in api=D3D11 runtime=OpenVR nonce={NONCE}"]
for generation, revision in ((1, 1), (2, 3)):
    for frame in range(3 * generation - 2, 3 * generation + 1):
        ROWS.append(f"pair generation={generation} frame={frame} revision={revision} left=0 right=0")
    ROWS += [f"mirror generation={generation} frame={frame} revision={revision} ticket={generation}",
             f"drain generation={generation} frame={frame} revision={revision + 1}"]
ROWS.append("closed restored=yes")


def trace(rows=ROWS):
    return "\n".join(evidence.PREFIX + row for row in rows)


def bitmap(frame, side, size, center):
    green = round(255 * (.1 + .14 * (frame - 1)))
    bgra = bytes((10, green, 230, 255) if side == "L" else (230, green, 10, 255))
    rgb = bytearray(bgra * (size * size))
    for y in range(size * 44 // 100, size * 56 // 100):
        for x in range(size * (center - 7) // 100, size * (center + 7) // 100):
            start = 4 * (y * size + x)
            rgb[start:start + 4] = b"\xff" * 4
    return (struct.pack("<2sIII", b"BM", 54 + len(rgb), 0, 54) +
            struct.pack("<IiiHHI", 40, size, -size, 1, 32, 0) + bytes(20) + rgb)


def sample(frame, side, width, center=None):
    return evidence.sample_bmp(bitmap(frame, side, width, (53 if side == "L" else 47) if center is None else center))


def fixture():
    expected = evidence.records(trace(), NONCE)
    captures = [dict(row, eyes={side: {"submitted": sample(row["frame"], side, 100),
                                       "mirror": sample(row["frame"], side, 200)} for side in ("L", "R")})
                for row in expected]
    return expected, captures


class Il2CppOpenVrEvidence(unittest.TestCase):
    def test_exact_two_generation_trace(self):
        expected, captures = fixture()
        self.assertEqual(evidence.pixels(captures, expected)["pairs"], 2)
        self.assertEqual([row["frame"] for row in expected], [3, 6])

    def test_missing_stale_reordered_and_scripted_trace(self):
        for rows in (ROWS[:-1], ROWS[:5] + ROWS[6:], ROWS[:2] + [ROWS[1]] + ROWS[3:],
                     [ROWS[0].replace("OpenVR", "OpenXR")] + ROWS[1:],
                     [ROWS[0].replace("IL2CPP", "Mono")] + ROWS[1:],
                     ROWS[:6] + [ROWS[6].replace("revision=3", "revision=1")] + ROWS[7:]):
            with self.subTest(rows=rows), self.assertRaises(ValueError):
                evidence.records(trace(rows), NONCE)

    def test_stale_swapped_intervening_and_flat_mirrors(self):
        expected, captures = fixture()
        for frame, side, center in ((2, "L", 53), (4, "L", 53), (3, "R", 53), (3, "L", 47)):
            with self.subTest(frame=frame, side=side, center=center), self.assertRaises(ValueError):
                changed = copy.deepcopy(captures)
                changed[0]["eyes"]["L"]["mirror"] = sample(frame, side, 200, center)
                evidence.pixels(changed, expected)

    def test_malformed_and_absent_marker(self):
        valid = bitmap(3, "L", 100, 53)
        for raw in (valid[:-4], valid[:22] + struct.pack("<i", 100) + valid[26:],
                    valid[:54] + valid[54:58] * 10000):
            with self.subTest(length=len(raw)), self.assertRaises(ValueError):
                evidence.sample_bmp(raw)

    def test_exact_server_route(self):
        runtime = dict(provider="unityvrtest", serial=evidence.SERIAL, appKey=evidence.APP_KEY,
                       preLaunchInventory=True, runtimeStopped=True, scopeBefore=[], scopeAfter=[],
                       originalSteamUntouched=True, serverPid=12, compositorPid=23)
        exe = r"X:\project\Player\Il2CppOpenVr.exe"
        prefix = " [Info] - Active HMD set to unityvrtest." + evidence.SERIAL
        client = f" [Info] - AppInfoManager.ProcessConnected BEGIN 34 {exe} 1 {evidence.APP_KEY}"
        suffix = " [Info] - [vrserver] Graceful exit"
        def log(record):
            return ("\n".join((prefix, record, suffix)) + "\n").encode()
        evidence.verify_inventory(runtime, 34, exe, log(client))
        for wrong in (client.replace(" 34 ", " 35 "), client.replace(evidence.APP_KEY, "system.generated.stack.exe"),
                      client.replace(exe, r"X:\other\Il2CppOpenVr.exe"), client + "\n" + client):
            with self.subTest(wrong=wrong), self.assertRaises(ValueError):
                evidence.verify_inventory(runtime, 34, exe, log(wrong))


if __name__ == "__main__":
    unittest.main()
