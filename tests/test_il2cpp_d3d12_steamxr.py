import unittest

from diagnostics.Unity6MonoSteamXR.replay_il2cpp import DRAIN, HOST, replay


def original(pipeline):
    lines = [HOST.format(pipeline=pipeline)]
    for n in range(1, 91):
        display = n * 20_000_000
        if pipeline != "Built-in":
            lines.extend(f"UGEVR_STEAMXR_D3D12 eye pipeline={pipeline} generation=3 "
                         f"nativeFrame={n + 2} display={display} eye={eye} detached=yes" for eye in range(2))
        lines.append(f"UGEVR_STEAMXR submit frame={n} generation=3 display={display} width=512 height=512"
                     f" headX={int(n >= 10)} relativeX={int(10 <= n < 25)} trigger={int(25 <= n < 40)}"
                     f" active=1 moved={int(n >= 10)} recentered={int(n >= 25)} released={int(n >= 40)}"
                     f" nativeFrame={n + 2} format=29 positionTracked=1 transfer=Complete release=0 end=0")
    lines.append(DRAIN)
    return "\n".join(lines).encode()


class D3D12SteamXRReplay(unittest.TestCase):
    def test_typed_routes(self):
        for pipeline in ("Built-in", "URP", "HDRP"):
            with self.subTest(pipeline=pipeline):
                proof = replay(original(pipeline), pipeline)
                self.assertEqual(proof["frame_time"]["fps"], 50)
                self.assertFalse(proof["matrixQualified"])
                self.assertFalse(proof["stereoMirrorVerified"])

    def test_rejects_untracked_motion_recenter_and_stale_eye(self):
        log = original("URP")
        for n in (10, 24, 25):
            row = next(line for line in log.splitlines() if line.startswith(f"UGEVR_STEAMXR submit frame={n} ".encode()))
            with self.subTest(frame=n), self.assertRaises(ValueError):
                replay(log.replace(row, row.replace(b"positionTracked=1", b"positionTracked=0")), "URP")
        with self.assertRaisesRegex(ValueError, "typed SRP eyes"):
            replay(log.replace(b"nativeFrame=3 display=20000000 eye=1", b"nativeFrame=4 display=20000000 eye=1"), "URP")

    def test_rejects_wrong_backend_format_and_unfenced_projection(self):
        log = original("Built-in")
        for old, new in ((b"backend=IL2CPP", b"backend=Mono"), (b"api=D3D12", b"api=D3D11"),
                         (b"format=29", b"format=28"), (b"transfer=Complete", b"transfer=Pending"),
                         (b"release=0", b"release=-1"), (b"end=0", b"end=-1")):
            with self.subTest(field=old), self.assertRaises(ValueError):
                replay(log.replace(old, new, 1), "Built-in")

    def test_srp_failure_cannot_be_promoted_by_success_rows(self):
        log = original("HDRP").replace(DRAIN.encode(),
            b"UGEVR_STEAMXR_D3D12 SRP_RENDER_FAILED second eye failed\n" + DRAIN.encode())
        with self.assertRaisesRegex(ValueError, "player failed"):
            replay(log, "HDRP")
