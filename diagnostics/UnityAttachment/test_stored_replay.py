import unittest

from stored_probe import verify_player_markers


PLAYER_MARKERS = (
    "STORED poses and frame refusals",
    "STORED scene replacement and draw restoration",
    "STORED modified and removed rules refused",
    "ATTACH end 0",
)


class PlayerMarkers(unittest.TestCase):
    def test_unity_trailing_ascii_space(self):
        verify_player_markers("\r\n".join(line + " " for line in PLAYER_MARKERS) + "\r\n")

    def test_exact_markers(self):
        verify_player_markers("\n".join(PLAYER_MARKERS))

    def test_changed_or_incomplete_receipt(self):
        first, second, third, terminal = PLAYER_MARKERS
        for invalid in (
            (first, second, terminal),
            (second, first, third, terminal),
            (first, second, third, "ATTACH end 1"),
            (first, second, third, terminal, terminal),
            (first, second, third, terminal + "\t"),
            (first.replace("frame refusals", "frame  refusals"), second, third, terminal),
        ):
            with self.subTest(markers=invalid):
                with self.assertRaisesRegex(ValueError, "^player markers$"):
                    verify_player_markers("\n".join(invalid))


if __name__ == "__main__":
    unittest.main()
