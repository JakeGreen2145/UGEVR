"""CPU-only transfer tests. No graphics or device APIs."""
from contextlib import contextmanager
import hashlib
import unittest

from diagnostics.openxr_surface_evidence import FinalSurfaceCopy


class FinalSurface(unittest.TestCase):
    def setUp(self):
        self.owner = dict(pid=15, startTicks=123, path=r"C:\test\vrcompositor.exe", sha256="a"*64)
        self.frame = dict(compositor=self.owner, ticks=140, frameId=45, luid="0000000000bbbbbb",
                          width=2048, height=1024, format="BGRA8")
        self.released = 0

    def select(self):
        return FinalSurfaceCopy(self.owner, self.frame["luid"], 45, 140)

    @contextmanager
    def borrow(self, data, *, observed=None, pitch=8192, fail=False):
        try:
            yield (self.frame if observed is None else observed, pitch, data)
        finally:
            self.released += 1
            if isinstance(data, bytearray):
                data.clear()  # unmap immediately and detect leaked memoryviews
            if fail:
                raise RuntimeError("release not confirmed")

    def test_single_copy_before_reuse(self):
        # Distinct channels, eyes, and first/last rows. Padding must not leak.
        rows = [bytes((y % 251, 22, 33, 44))*1024 + bytes((55, 66, 77, y % 253))*1024
                for y in range(1024)]
        expected = b"".join(rows)
        padding = b"p"*256
        mapped = bytearray(b"".join(row + padding for row in rows))
        copy = self.select()
        event, pixels = copy.collect(self.borrow(mapped, pitch=8448))
        self.assertEqual(mapped, b"")
        self.assertIs(type(pixels), bytes)
        self.assertEqual(pixels, expected)
        self.assertEqual(event, dict(self.frame, kind="present", pitch=8192,
                                     sha256=hashlib.sha256(expected).hexdigest()))
        with self.assertRaisesRegex(ValueError, "consumed"):
            copy.collect(self.borrow(expected))
        self.assertEqual(self.released, 1)

    def test_refuse_retargeting(self):
        for change in (dict(compositor=dict(self.owner, startTicks=124)), dict(frameId=46),
                       dict(ticks=141), dict(luid="0000000000aaaaaa"), dict(format="RGBA8"),
                       dict(width=1024), dict(height=2048), dict(frameId=True)):
            with self.subTest(change=change):
                copy = self.select()
                with self.assertRaisesRegex(ValueError, "different final"):
                    copy.collect(self.borrow(b"", observed=dict(self.frame, **change)))
                with self.assertRaisesRegex(ValueError, "consumed"):
                    copy.collect(self.borrow(b""))
        self.assertEqual(self.released, 8)

    def test_refuse_malformed_or_uncertain_map(self):
        for pitch in (8191, 8193, 12292, False, 8192):
            with self.subTest(pitch=pitch), self.assertRaises(ValueError):
                self.select().collect(self.borrow(b"short", pitch=pitch))
        with memoryview(bytes(2 * 8192 * 1024))[::2] as strided:
            with self.assertRaisesRegex(ValueError, "invalid staging map"):
                self.select().collect(self.borrow(strided))
        copy = self.select()
        with self.assertRaisesRegex(RuntimeError, "release not confirmed"):
            copy.collect(self.borrow(bytearray(8192 * 1024), fail=True))
        with self.assertRaisesRegex(ValueError, "consumed"):
            copy.collect(self.borrow(b""))

    def test_suppressed_fault_cannot_produce_a_frame(self):
        @contextmanager
        def faulty():
            try:
                yield self.frame, 8192, b"short"
            except ValueError:
                pass
        with self.assertRaisesRegex(ValueError, "incomplete"):
            self.select().collect(faulty())

    def test_acquisition_failure_and_nested_selection(self):
        copy = self.select()

        class NotReady:
            def __enter__(source):
                with self.assertRaisesRegex(ValueError, "consumed"):
                    copy.collect(self.borrow(b""))
                raise RuntimeError("no completion")

            def __exit__(source, *args):
                self.fail("released without a map")

        with self.assertRaisesRegex(RuntimeError, "no completion"):
            copy.collect(NotReady())
        with self.assertRaisesRegex(ValueError, "consumed"):
            copy.collect(self.borrow(b""))
        self.assertEqual(self.released, 0)
