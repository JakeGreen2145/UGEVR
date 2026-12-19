import hashlib
import json
from pathlib import Path
import tempfile
import unittest

import probe
from stored_probe import replay, verify_player_markers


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


class ResetReplay(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.logs = Path(folder.name)
        build = "a" * 64
        selected = probe.proposal(build, "1")
        canonical = "".join(f"{key}: {json.dumps(value)}\n" for key, value in sorted(selected.items()))
        selector_hash = hashlib.sha256(canonical.encode("utf-8")).hexdigest()
        snapshot = {key: value for key, value in selected.items() if key != "revision"}
        position = "0.5,0.25,0.125"
        rotation = "0,0,0.7071067811865476,0.7071067811865476"
        snapshot.update(kind="visual_attachment_snapshot", selector_revision="1", rule_revision="1",
                        calibration_revision="1", source="RightGrip", selector_sha256=selector_hash,
                        offset_world=position, rotation_xyzw=rotation)
        rule = dict(revision="1", source="RightGrip", selector_sha256=selector_hash)
        aim = dict(rule, source="RightAim", offset_world="-9,-8,-7")
        for name, fields in {
            "load": selected, "rule": rule,
            "calibration": dict(rule, offset_world=position, rotation_xyzw=rotation),
            "other-calibration": aim, "resolved": snapshot,
            "reset-resolved": snapshot, "reset-aim": aim,
        }.items():
            (self.logs / (name + ".yaml")).write_text(
                "".join(f"{key}: {json.dumps(value)}\n" for key, value in fields.items()), encoding="utf-8")
        self.run = dict(schema="stored-attachment-v2", exit=0,
                        hashes={"Assembly-CSharp.dll": build, "RebindingVisualAttachment.cs": "b" * 64,
                                "StoredAttachmentResetProbe.cs": "c" * 64},
                        controller={"UGEVR.Controller.dll": "d" * 64})
        self.write_receipt()
        (self.logs / "stored-context.txt").write_text(
            f"controller\nstore\n{probe.GAME}\n{build}\n{'d' * 64} UGEVR.Controller.dll\n")
        self.markers = [*PLAYER_MARKERS[:2], "STORED reset stale preview refused",
                        "STORED reset saved pose and restoration", "STORED reset saved records unchanged",
                        *PLAYER_MARKERS[2:]]
        self.write_markers()

        # Independent pixel oracle for the known orthographic fixture geometry.
        for name, box in {
            "before": (140, 110, 40, 20), "during0": (90, 60, 20, 40), "during1": (200, 170, 40, 20),
            "after0": (140, 110, 40, 20), "after1": (140, 110, 40, 20), "replacement": (140, 110, 40, 20),
            "reset-adjusted": (140, 150, 40, 20), "reset-baseline": (170, 90, 40, 20),
            "reset-saved": (190, 130, 20, 40), "reset-restored": (170, 90, 40, 20),
            "reset-fault-restored": (170, 90, 40, 20),
        }.items():
            x, y, width, height = box
            pixels = bytearray(320 * 240 * 3)
            for row in range(y, y + height):
                for column in range(x, x + width):
                    pixels[3 * (row * 320 + column) + 1] = 255
            (self.logs / (name + ".rgb")).write_bytes(pixels)

    def write_receipt(self):
        (self.logs / "run.json").write_text(json.dumps(self.run))

    def write_markers(self):
        (self.logs / "player.log").write_text("\n".join(line + " " for line in self.markers) + "\n")

    def test_all_reset_images_and_saved_records(self):
        result = replay(self.logs)
        self.assertTrue(result["passed"])
        images = result["images"]
        self.assertEqual(len(images), 11)
        self.assertNotEqual(images["reset-adjusted"], images["reset-saved"])
        self.assertEqual(images["reset-baseline"], images["reset-restored"])
        self.assertEqual(images["reset-baseline"], images["reset-fault-restored"])

    def test_legacy_receipt_cannot_accept_extra_reset_markers(self):
        self.run["schema"] = "stored-attachment-v1"
        self.write_receipt()
        with self.assertRaisesRegex(ValueError, "player markers"):
            replay(self.logs)
        self.markers = PLAYER_MARKERS
        self.write_markers()
        self.assertEqual(len(replay(self.logs)["images"]), 6)

    def test_reset_requires_stale_refusal_marker(self):
        self.markers.remove("STORED reset stale preview refused")
        self.write_markers()
        with self.assertRaisesRegex(ValueError, "player markers"):
            replay(self.logs)

    def test_reset_rejects_adjusted_image_in_saved_slot(self):
        (self.logs / "reset-saved.rgb").write_bytes((self.logs / "reset-adjusted.rgb").read_bytes())
        with self.assertRaisesRegex(ValueError, "unexpected RGB pixels in reset-saved"):
            replay(self.logs)

    def test_reset_rejects_pre_edit_pose_as_restoration(self):
        (self.logs / "reset-fault-restored.rgb").write_bytes((self.logs / "before.rgb").read_bytes())
        with self.assertRaisesRegex(ValueError, "unexpected RGB pixels in reset-fault-restored"):
            replay(self.logs)

    def test_reset_rejects_changed_personal_calibration(self):
        file = self.logs / "reset-aim.yaml"
        file.write_text(file.read_text().replace("-9,-8,-7", "0,0,0"))
        with self.assertRaisesRegex(ValueError, "reset saved records changed"):
            replay(self.logs)


if __name__ == "__main__":
    unittest.main()
