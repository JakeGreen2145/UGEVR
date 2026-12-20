from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

from ownership_replay import EXPECTED, verify


class OwnershipReplayTests(unittest.TestCase):
    def check_trace(self, lines, accepted):
        with TemporaryDirectory() as work:
            trace = Path(work) / "trace.log"
            trace.write_bytes(("\r\n".join(lines) + "\r\n").encode("ascii"))
            if accepted:
                verify(trace)
            else:
                with self.assertRaises(ValueError):
                    verify(trace)

    def test_exact_and_ordered(self):
        self.check_trace(("unrelated diagnostics", *EXPECTED), True)
        self.check_trace(EXPECTED[:-1], False)
        self.check_trace((*EXPECTED, EXPECTED[-1]), False)
        self.check_trace((*EXPECTED[:2], EXPECTED[3], EXPECTED[2], *EXPECTED[4:]), False)

    def test_wrong_material_and_detach_observations(self):
        for index, from_value, to_value in (
            (1, "draws=4", "draws=5"),
            (2, "foreign_preserved=1", "foreign_preserved=0"),
            (3, "owned_restored=2", "owned_restored=1"),
            (4, "fault_retained=1", "fault_retained=0"),
            (4, "retired=1", "retired=0"),
        ):
            with self.subTest(index=index, field=from_value):
                lines = list(EXPECTED)
                lines[index] = lines[index].replace(from_value, to_value)
                self.check_trace(lines, False)

    def test_rejects_unbounded_input_and_unknown_version(self):
        self.check_trace(("x" * 4097, *EXPECTED), False)
        self.check_trace(("diagnostics",) * 10000 + EXPECTED, False)
        self.check_trace((EXPECTED[0].replace("V1", "V2"), *EXPECTED[1:]), False)
