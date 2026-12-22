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


def replace_submit(log, sequence, old, new):
    prefix = f"UGEVR_STEAMXR submit frame={sequence} ".encode()
    row = next(row for row in log.splitlines() if row.startswith(prefix))
    assert old in row
    return log.replace(row, row.replace(old, new, 1), 1)


class D3D12SteamXRReplay(unittest.TestCase):
    def test_typed_routes(self):
        for pipeline in ("Built-in", "URP", "HDRP"):
            with self.subTest(pipeline=pipeline):
                proof = replay(original(pipeline), pipeline)
                self.assertEqual(proof["frame_time"]["fps"], 50)
                self.assertFalse(proof["matrixQualified"])
                self.assertFalse(proof["stereoMirrorVerified"])

    def test_elapsed_receipts_use_managed_time_without_changing_predicted_cadence(self):
        log = original("URP")
        for n in range(1, 91):
            log = replace_submit(log, n, b"end=0", f"end=0 elapsedMs={n * 25:.6f}".encode())
        proof = replay(log, "URP")
        self.assertEqual(proof["frame_time"]["fps"], 50)
        self.assertEqual(proof["delivery_time"]["fps"], 40)
        self.assertEqual(proof["delivery_time"]["sample_count"], 89)
        for bad in (replace_submit(log, 2, b" elapsedMs=50.000000", b""),
                    replace_submit(log, 2, b"elapsedMs=50.000000", b"elapsedMs=25.000000")):
            with self.assertRaises(ValueError):
                replay(bad, "URP")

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

    def test_pipelined_urp_preserves_observed_statuses_and_requires_opt_in(self):
        log = replace_submit(original("URP"), 1, b"transfer=Complete", b"transfer=Queued")
        log = replace_submit(log, 89, b"transfer=Complete", b"transfer=Pending")
        with self.assertRaisesRegex(ValueError, "required boundary"):
            replay(log, "URP")
        proof = replay(log, "URP", allow_pipelined=True)
        self.assertEqual(proof["transferStatuses"], {"Queued": 1, "Pending": 1, "Complete": 88})
        self.assertFalse(proof["matrixQualified"])
        with self.assertRaisesRegex(ValueError, "requires the IL2CPP URP route"):
            replay(original("HDRP"), "HDRP", allow_pipelined=True)

    def test_pipelined_urp_requires_final_fence_and_graph_drain(self):
        log = replace_submit(original("URP"), 1, b"transfer=Complete", b"transfer=Queued")
        for status in (b"Queued", b"Pending"):
            with self.subTest(status=status), self.assertRaisesRegex(ValueError, "required boundary"):
                replay(replace_submit(log, 90, b"transfer=Complete", b"transfer=" + status),
                       "URP", allow_pipelined=True)
        for bad in (log.replace(DRAIN.encode(), b""), log + b"\n" + DRAIN.encode()):
            with self.subTest(drain=bad.count(DRAIN.encode())), self.assertRaises(ValueError):
                replay(bad, "URP", allow_pipelined=True)

    def test_pipelining_keeps_original_submit_identity_and_outcomes(self):
        log = replace_submit(original("URP"), 2, b"transfer=Complete", b"transfer=Pending")
        for old, new in ((b"nativeFrame=4", b"nativeFrame=3"), (b"display=40000000", b"display=20000000"),
                         (b"generation=3", b"generation=4"), (b"nativeFrame=4", b"nativeFrame=5"),
                         (b"release=0", b"release=-1"), (b"end=0", b"end=-1")):
            with self.subTest(field=old, replacement=new), self.assertRaises(ValueError):
                replay(replace_submit(log, 2, old, new), "URP", allow_pipelined=True)
