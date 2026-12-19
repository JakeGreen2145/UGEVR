import unittest
if __package__:
    from .verify import expected, verify
else:
    from verify import expected, verify


class TraceTests(unittest.TestCase):
    def setUp(self):
        self.lines = [" ".join(map(str, row)) for row in expected()] + ["preserved 3 4"]

    def test_complete(self):
        self.assertEqual(verify(self.lines), len(self.lines) - 1)

    def test_corrupt_event(self):
        for prefix, index, value in [
            ("crop A down", 4, "160"), ("full D click", 5, "360"),
            ("crop B down", 8, "0"), ("crop C up", 9, "0"),
            ("edges D enter", 6, "nan"), ("drag A drag", 1, "B"),
            ("drag A drag", 10, "560"), ("drag B scroll", 15, "2"),
            ("focus-press A up", 2, "click"), ("owner-drag A end", 2, "drag"),
            ("preserved", 2, "3")
        ]:
            with self.subTest(prefix=prefix, index=index):
                bad = self.lines.copy()
                i = next(i for i, row in enumerate(bad) if row.startswith(prefix + " "))
                fields = bad[i].split()
                fields[index] = value
                bad[i] = " ".join(fields)
                with self.assertRaises(ValueError):
                    verify(bad)

    def test_extra_click_or_incomplete(self):
        for bad in [self.lines[:-1], self.lines[:20] + self.lines[21:],
                    self.lines[:-1] + [self.lines[4], self.lines[-1]]]:
            with self.assertRaises(ValueError):
                verify(bad)

    def test_missing_replacement_hit(self):
        # 0e029af emitted A exit without an event camera, then skipped both R events.
        failed = [line for line in self.lines if not line.startswith("replace R ")]
        self.assertEqual(len(failed), 150)
        with self.assertRaises(ValueError):
            verify(failed)
        for trace in (failed, self.lines):
            i = next(i for i, row in enumerate(trace) if row.startswith("replace A exit "))
            fields = trace[i].split()
            fields[8] = "0"
            trace[i] = " ".join(fields)
            with self.assertRaises(ValueError):
                verify(trace)


if __name__ == "__main__":
    unittest.main()
