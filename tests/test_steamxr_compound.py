import unittest

from diagnostics.UnityDirectSimulator.verify_steamxr_compound import replay


def original(pipeline):
    rows = [f"UGEVR_STEAMXR route={pipeline} backend=IL2CPP api=D3D11"]
    for seq in range(1, 91):
        display = seq * 100000
        if pipeline != "Built-in":
            rows.extend(f"UGEVR_DIRECT_SIMULATOR eye pipeline={pipeline} generation=1 seq={seq} "
                        f"display={display} eye={eye} detached=yes" for eye in (0, 1))
        rows.append(f"UGEVR_STEAMXR submit frame={seq} session=21 swapchain=15 image={seq % 3} display={display}"
                    f" width=512 height=512 headX={1 if seq >= 10 else 0} relativeX={1 if 10 <= seq < 25 else 0}"
                    f" trigger={1 if 25 <= seq < 40 else 0} active=1 moved={int(seq >= 10)}"
                    f" recentered={int(seq >= 25)} released={int(seq >= 40)} elapsedMs={seq * 20:.6f} format=28"
                    " positionTracked=1")
    rows.append("UGEVR_STEAMXR DRAINED submission and input telemetry; mirror not verified")
    return "\n".join(rows).encode()


class SteamXRCompoundControls(unittest.TestCase):
    def test_all_routes_keep_application_scope(self):
        for pipeline in ("Built-in", "URP", "HDRP"):
            result = replay(original(pipeline), pipeline)
            self.assertFalse(result["matrixQualified"])
            self.assertEqual(result["frame_time"]["fps"], 50)
            self.assertEqual(result["frame_time"]["sample_count"], 89)

    def test_rejected_mixed_frame_or_action(self):
        raw = original("HDRP")
        for old, new in (
            (b"backend=IL2CPP", b"backend=Mono"),
            (b"display=100000 eye=1", b"display=200000 eye=1"),
            (b"eye=0 detached=yes", b"eye=0 detached=no"),
            (b"trigger=1 active=1 moved=1 recentered=1", b"trigger=0 active=1 moved=1 recentered=1"),
            (b"elapsedMs=40.000000", b"elapsedMs=20.000000"),
            (b"format=28", b"format=29"),
            (b"DRAINED submission", b"HELD submission"),
        ):
            with self.subTest(old=old), self.assertRaises(ValueError):
                replay(raw.replace(old, new, 1), "HDRP")
        with self.assertRaises(ValueError):
            replay(raw.replace(b"released=1", b"released=0"), "HDRP")

    def test_typed_warmup_does_not_count_as_a_scored_submission(self):
        rows = original("URP").splitlines()
        for i, row in enumerate(rows):
            if row.startswith(b"UGEVR_DIRECT_SIMULATOR eye "):
                prefix, frame = row.split(b"seq=", 1)
                number, rest = frame.split(b" ", 1)
                rows[i] = prefix + b"seq=" + str(int(number) + 1).encode() + b" " + rest
        warm = b"UGEVR_DIRECT_SIMULATOR eye pipeline=URP generation=1 seq=1 display=50000 eye="
        rows[1:1] = [warm + b"0 detached=yes", warm + b"1 detached=yes",
                     b"UGEVR_STEAMXR state=4 xrBeginSession=0"]
        self.assertEqual(replay(b"\n".join(rows), "URP")["applicationProjectionCount"], 90)

    def test_accepts_original_unity_log_line_suffix(self):
        log = b"\r\n".join(line + b" " for line in original("HDRP").splitlines())
        self.assertEqual(replay(log, "HDRP")["applicationProjectionCount"], 90)

    def test_requires_original_tracking_for_translation_and_recenter(self):
        raw = original("URP")
        for seq, reason in ((10, "tracked head translation"), (24, "tracked move and trigger edge"),
                            (25, "tracked move and trigger edge")):
            with self.subTest(seq=seq), self.assertRaisesRegex(ValueError, reason):
                row = next(line for line in raw.splitlines() if line.startswith(f"UGEVR_STEAMXR submit frame={seq} ".encode()))
                replay(raw.replace(row, row.replace(b"positionTracked=1", b"positionTracked=0")), "URP")

    def test_uses_first_tracked_position_for_translation(self):
        raw = original("Built-in")
        first = next(line for line in raw.splitlines() if line.startswith(b"UGEVR_STEAMXR submit frame=1 "))
        raw = raw.replace(first, first.replace(b"headX=0", b"headX=1").replace(b"positionTracked=1", b"positionTracked=0"))
        self.assertEqual(replay(raw, "Built-in")["applicationProjectionCount"], 90)
        self.assertRaisesRegex(ValueError, "tracked head translation",
                               replay, raw.replace(b"headX=0", b"headX=1"), "Built-in")
