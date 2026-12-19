"""Exercise the offline selector CLI against a temporary personal store."""
import hashlib
import json
import os
from pathlib import Path
import subprocess
import tempfile
import unittest

DLL = Path(__file__).resolve().parents[2] / "controller/UGEVR.Controller/bin/Release/net10.0/UGEVR.Controller.dll"
GAME = "steam:383870"
BUILD = "a" * 64


def encode(fields):
    return "".join(f"{k}: {json.dumps(v, ensure_ascii=False)}\n" for k, v in fields.items()).encode()


class Selectors(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.input = self.root / "input.yaml"
        self.personal = self.root / "games" / hashlib.sha256(GAME.encode()).hexdigest() / "personal"
        self.file = self.personal / "selectors" / (BUILD + ".yaml")
        self.row = dict(schema_version="1", game_id=GAME, build_sha256=BUILD, revision="0",
                        scene_name=" \u96ea\U0001f30d ", path_count="3", path_0="World",
                        path_1="", path_2='A/B: "#"\n\\', component_type="")

    def cli(self, action, *options, success=True):
        result = subprocess.run(["dotnet", str(DLL), "selector", action, "--storage-root",
                                 str(self.root), *options], capture_output=True, timeout=10)
        self.assertEqual(result.returncode, 0 if success else 2, result.stdout + result.stderr)
        fields = dict((key, json.loads(value)) for key, value in
                      (line.split(":", 1) for line in result.stdout.decode().splitlines()))
        if not success:
            self.assertIn("error", fields)
        return fields

    def save(self, data, success=True):
        self.input.write_bytes(data)
        return self.cli("save", "--game-id", GAME, "--build-sha256", BUILD,
                        "--input", str(self.input), success=success)

    def load(self, success=True, game=GAME, build=BUILD):
        return self.cli("load", "--game-id", game, "--build-sha256", build, success=success)

    def test_round_trip_and_stale_edit(self):
        self.personal.mkdir(parents=True)
        config = self.personal / "config.txt"
        config.write_bytes(b"untouched")
        saved = self.save(encode(self.row))
        self.assertEqual(self.load(), dict(self.row, revision="1"))
        updated = dict(saved, component_type="Game.Player, Assembly-CSharp")
        self.save(encode(updated))
        self.save(encode(saved), success=False)
        self.assertEqual(self.load(), dict(updated, revision="2"))
        self.assertEqual(config.read_bytes(), b"untouched")

    def test_missing_and_changed_identity(self):
        self.load(success=False)
        self.cli("load", "--game-id", GAME, success=False)
        self.cli("load", "--build-sha256", BUILD, success=False)
        self.assertFalse(self.personal.exists())
        saved = self.save(encode(self.row))
        self.load(success=False, game="steam:1")
        self.load(success=False, build="b" * 64)
        for key, value in [("game_id", "steam:1"), ("build_sha256", "b" * 64)]:
            changed = encode(dict(saved, **{key: value}))
            self.save(changed, success=False)
            self.file.write_bytes(changed)
            self.load(success=False)
            self.save(encode(saved), success=False)
            self.assertEqual(self.file.read_bytes(), changed)
            self.file.write_bytes(encode(saved))

    def test_invalid_input_preserves_selection(self):
        saved = self.save(encode(self.row))
        before = self.file.read_bytes()
        valid = encode(saved)
        cases = [valid + b'instance_id: "9"\n', valid + b'path_0: "other"\n',
                 valid + b'\xff', valid + b'#' * 65536, valid.replace(b'"World"', b'null'),
                 valid.replace(b'"World"', b'"\\uD800"')]
        for key in saved:
            cases.append(encode({k: v for k, v in saved.items() if k != key}))
        for key, value in [("schema_version", "2"), ("revision", "-1"), ("path_count", "0"),
                           ("revision", "1\0"), ("path_count", "03"),
                           ("scene_name", ""), ("component_type", "x" * 513),
                           ("path_2", "\U0001f30d" * 257), ("path_count", "33")]:
            cases.append(encode(dict(saved, **{key: value})))
        for index, data in enumerate(cases):
            with self.subTest(index=index):
                self.save(data, success=False)
                self.assertEqual(self.file.read_bytes(), before)

    @unittest.skipUnless(os.name == "nt", "Windows file sharing")
    def test_blocked_replacement_preserves_original_and_cleans_stage(self):
        saved = self.save(encode(self.row))
        original = self.file.read_bytes()
        with self.file.open("rb"):
            self.save(encode(dict(saved, scene_name="Changed")), success=False)
        self.assertEqual(self.file.read_bytes(), original)
        self.assertEqual(list(self.file.parent.glob("*.tmp")), [])

    def test_depth_and_encoded_byte_limit(self):
        full = dict(self.row, path_count="32", **{f"path_{i}": "a" * 512 for i in range(32)})
        saved = self.save(encode(full))
        self.assertEqual(self.load(), dict(full, revision="1"))
        expanded = encode(dict(saved, **{f"path_{i}": "\u96ea" * 512 for i in range(32)}))
        self.assertLess(len(expanded), 65536)
        self.assertIn("64 KiB", self.save(expanded, success=False)["error"])
        self.assertEqual(self.load(), saved)


if __name__ == "__main__":
    unittest.main()
