import copy
import importlib.util
from pathlib import Path
import unittest


spec = importlib.util.spec_from_file_location(
    "turning_verify", Path(__file__).resolve().parents[2] / "diagnostics/Turning/verify.py")
verify = importlib.util.module_from_spec(spec)
spec.loader.exec_module(verify)


def xyz(x, y, z):
    return dict(x=x, y=y, z=z)


def nominal():
    zero, forward, right = xyz(0, 0, 0), xyz(0, 0, 1), xyz(1, 0, 0)
    head, remote = xyz(1, 1.6, 0), xyz(12, 0, 0)
    rows = []
    body, heading, view, anchor, writes = zero, forward, zero, zero, 0
    # Independent idealized observations, never evidence of a Unity run.
    for step, status in (
        ("game-default", "GameOwned"), ("smooth-neutral", "Idle"), ("roomscale-seed", "Idle"),
        ("clear", "Applied"),
        ("duplicate", "Duplicate"), ("stale", "Unavailable"), ("held-after-stale", "WaitingForNeutral"),
        ("remote", "GameOwned"), ("invalid-neutral", "Idle"), ("invalid-head", "Unavailable"),
        ("held-after-invalid", "WaitingForNeutral"), ("snap-neutral", "Idle"), ("blocked", "Applied"),
        ("wall-open-held", "WaitingForNeutral"), ("tracking-loss", "Unavailable"),
        ("held-after-loss", "WaitingForNeutral"), ("old-source", "Unavailable"),
        ("held-after-rebind", "WaitingForNeutral"), ("fresh-neutral", "Idle"), ("reverse", "Applied"),
    ):
        if step in ("smooth-neutral", "snap-neutral"):
            body, heading, view, anchor, writes = zero, forward, zero, zero, 0
        before, forward_before = body, heading
        view_before, anchor_before = view, anchor
        head_before = xyz(.75, 1.6, 0) if step in ("smooth-neutral", "roomscale-seed") else head
        head_after = head
        contact = "Contact" if step in ("snap-neutral", "blocked") else "Clear"
        phase, invalidated = "", ""
        if step == "game-default":
            heading, head_after = right, xyz(0, 1.6, -1)
        if step in ("smooth-neutral", "snap-neutral"):
            phase = "Baseline"
        if step == "smooth-neutral":
            head_after = head_before
        if step == "roomscale-seed":
            body, view, phase = xyz(.25, 0, 0), xyz(-.25, 0, 0), "Swept"
        if step == "wall-open-held":
            phase = "Stationary"
        if step in ("clear", "blocked", "reverse"):
            body, heading = {
                "clear": (xyz(1.25, 0, 1), right),
                "blocked": (xyz(1, 0, .35), right),
                "reverse": (xyz(0, 0, -.65), forward),
            }[step]
            writes += 1
            phase, invalidated = "Baseline", "Unavailable"
        if step == "clear":
            view, anchor = xyz(0, 0, .25), xyz(-.25, 0, -.25)
        rows.append(dict(step=step, status=status, before=before, after=body,
                         headBefore=head_before, headAfter=head_after, forwardBefore=forward_before,
                         forwardAfter=heading, remoteBefore=remote, remoteAfter=remote,
                         remoteForwardBefore=forward, remoteForwardAfter=forward,
                         unity="2019.4.31f1", graphics="Null", batch=True, gameYawWrites=1,
                         yawWrites=writes, pivotWrites=writes, anchorWrites=writes, rebases=writes,
                         contactBefore=contact, contactAfter=contact, invalidated=invalidated, roomscale=phase,
                         viewBefore=view_before, viewAfter=view, anchorBefore=anchor_before, anchorAfter=anchor))
    return copy.deepcopy(rows)


class ReceiptChecks(unittest.TestCase):
    def test_idealized_trace(self):
        verify.verify(nominal())

    def test_corrupted_observations(self):
        for step, field, value in (
            ("clear", "headAfter", xyz(1, 1.6, .5)),
            ("clear", "forwardAfter", xyz(0, 0, 1)),
            ("clear", "gameYawWrites", 2),
            ("clear", "anchorAfter", xyz(0, 0, 0)),
            ("clear", "viewAfter", xyz(-.25, 0, 0)),
            ("roomscale-seed", "viewAfter", xyz(0, 0, 0)),
            ("blocked", "after", xyz(1, 0, 1)),
            ("blocked", "invalidated", "Contact"),
            ("blocked", "contactAfter", "Clear"),
            ("wall-open-held", "roomscale", "Swept"),
            ("wall-open-held", "after", xyz(1, 0, 1)),
            ("duplicate", "yawWrites", 2),
            ("stale", "status", "Applied"),
            ("remote", "remoteForwardAfter", xyz(1, 0, 0)),
            ("invalid-head", "anchorWrites", 2),
            ("held-after-loss", "status", "Applied"),
            ("old-source", "status", "Idle"),
            ("held-after-rebind", "status", "Applied"),
            ("reverse", "headAfter", xyz(float("nan"), 1.6, 0)),
            ("reverse", "graphics", "Direct3D11"),
        ):
            with self.subTest(step=step, field=field):
                rows = nominal()
                next(row for row in rows if row["step"] == step)[field] = value
                with self.assertRaises(ValueError):
                    verify.verify(rows)

    def test_incomplete_receipt(self):
        with self.assertRaises(ValueError):
            verify.verify(nominal()[:-1])


if __name__ == "__main__":
    unittest.main()
