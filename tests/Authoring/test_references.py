"""Offline save, load, unsave and revision checks using the real controller."""
import hashlib
import json
from pathlib import Path
import subprocess
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[2]
CLI = ROOT / "controller/UGEVR.Controller/bin/Release/net10.0/UGEVR.Controller.dll"
GAME = "steam:383870"
BUILD = "a" * 64


class ReferenceStore(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory(prefix="ugevr-reference-")
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)
        self.input = self.root / "input.yaml"
        self.personal = self.root / "games" / hashlib.sha256(GAME.encode()).hexdigest() / "personal"
        self.file = self.personal / "references" / BUILD / "mesh-probe-anchor.yaml"
        self.record = dict(schema_version="1", kind="mesh_probe_anchor", game_id=GAME, build_sha256=BUILD,
                           revision="0", scene_name="Room", renderer_path_count="2",
                           renderer_path_0="Rig", renderer_path_1="Mesh", anchor_path_count="2",
                           anchor_path_0="Rig", anchor_path_1="Anchor/Left")

    def cli(self, action, *options, exit_code=0, build=BUILD):
        result = subprocess.run(["dotnet", CLI, "selector", "reference", action, "--storage-root", self.root,
                                 "--game-id", GAME, "--build-sha256", build, *options],
                                capture_output=True, timeout=15)
        self.assertEqual(result.returncode, exit_code, result.stdout + result.stderr)
        return {key: json.loads(value) for key, value in
                (line.split(":", 1) for line in result.stdout.decode().splitlines())}

    def save(self, record, exit_code=0):
        self.input.write_text("".join(f"{k}: {json.dumps(v)}\n" for k, v in record.items()), encoding="utf-8")
        return self.cli("save", "--input", self.input, exit_code=exit_code)

    def test_round_trip_unsave_tombstone_and_recreate(self):
        self.personal.mkdir(parents=True)
        unrelated = self.personal / "calibration.txt"
        unrelated.write_bytes(b"preserve")
        self.assertIn("error", self.cli("load", exit_code=2))
        self.assertEqual(self.save(self.record), dict(self.record, revision="1"))
        self.assertEqual(self.cli("load"), dict(self.record, revision="1"))
        self.assertIn("error", self.cli("load", build="b" * 64, exit_code=2))
        removed = self.cli("unsave", "--expected-revision", "1")
        self.assertEqual(removed, {**{key: self.record[key] for key in
                                     ("schema_version", "kind", "game_id", "build_sha256")},
                                   "revision": "2", "removed": "true"})
        self.assertEqual(self.cli("load"), removed)
        self.assertIn("error", self.cli("unsave", "--expected-revision", "2", exit_code=2))
        self.assertIn("error", self.save(dict(self.record, revision="1"), exit_code=2))
        self.assertEqual(self.save(dict(self.record, revision="2"))["revision"], "3")
        self.assertEqual(unrelated.read_bytes(), b"preserve")

    def test_invalid_or_stale_writes_do_not_modify_record(self):
        self.save(self.record)
        saved = self.file.read_bytes()
        for changes in ({"kind": "arbitrary_property"}, {"game_id": "steam:1"}, {"build_sha256": "b" * 64},
                        {"renderer_path_count": "1"}, {"anchor_path_2": "extra"},
                        {"revision": "00"}, {"revision": "0"}, {"instance_id": "123"}):
            with self.subTest(changes=changes):
                self.assertIn("error", self.save(dict(self.record, revision="1") | changes, exit_code=2))
                self.assertEqual(self.file.read_bytes(), saved)
        self.assertIn("error", self.cli("unsave", "--expected-revision", "2", exit_code=2))
        self.assertEqual(self.file.read_bytes(), saved)


if __name__ == "__main__":
    unittest.main()
