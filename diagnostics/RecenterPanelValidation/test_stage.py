import io
import json
import tempfile
import unittest
from pathlib import Path
from zipfile import ZipFile

import stage


def make_archive(extra=None, unlisted=None):
    files = {f"payload/{name}": name.encode() for name in stage.REQUIRED}
    if extra:
        files["payload/"+extra] = b"unexpected"
    manifest = {"schema_version": 1, "game_payload": "payload", "source_dirty": False,
                "bepinex_disk_log_disabled": False,
                "files": [{"path": name, "sha256": stage.sha(data)} for name,data in files.items()]}
    if unlisted:
        files["payload/"+unlisted] = b"unlisted"
    buffer = io.BytesIO()
    with ZipFile(buffer, "w") as output:
        output.writestr("distribution.yaml", json.dumps(manifest))
        for name,data in files.items():
            output.writestr(name, data)
    return buffer.getvalue()


class Staging(unittest.TestCase):
    def setUp(self):
        self.root = tempfile.TemporaryDirectory()
        self.addCleanup(self.root.cleanup)
        self.project = Path(self.root.name)/"project"
        self.attempt = Path(self.root.name)/"attempt"
        assembly = self.project/"Player/PanelValidation_Data/Managed"
        assembly.mkdir(parents=True)
        (assembly/"Assembly-CSharp.dll").write_bytes(b"independent game")
        (self.project/"Player/PanelValidation.exe").write_bytes(b"player")
        (self.project/"PanelValidationHost.dll").write_bytes(b"sole controlled host")

    def stage(self, contents, digest=None):
        stage.stage(self.project, contents, digest or stage.sha(contents), self.attempt, "off")

    def test_exact_staged_hashes(self):
        self.stage(make_archive())
        hashes = json.loads((self.attempt/"hashes.json").read_text())["files"]
        self.assertEqual(hashes["PanelValidation_Data/Managed/Assembly-CSharp.dll"],
                         stage.sha(b"independent game"))
        self.assertEqual(hashes[stage.HOST], stage.sha(b"sole controlled host"))
        self.assertIn(b"EnableControlledRecenterPanel = false", (self.attempt/stage.CONFIG).read_bytes())

    def test_extra_plugin(self):
        with self.assertRaisesRegex(ValueError, "extra plugin"):
            self.stage(make_archive(extra="BepInEx/plugins/other.dll"))
        self.assertFalse(self.attempt.exists())

    def test_fixture_collision(self):
        for path in ("panelvalidation.EXE", "PanelValidation_Data/Managed/Assembly-CSharp.dll"):
            with self.subTest(path=path), self.assertRaisesRegex(ValueError, "file collision"):
                self.stage(make_archive(extra=path))
            self.assertFalse(self.attempt.exists())

    def test_manifest_and_archive_pin(self):
        with self.assertRaisesRegex(ValueError, "inventory"):
            self.stage(make_archive(unlisted="BepInEx/plugins/other.dll"))
        with self.assertRaisesRegex(ValueError, "SHA-256 mismatch"):
            self.stage(make_archive(), "0"*64)
        self.assertFalse(self.attempt.exists())


if __name__ == "__main__":
    unittest.main()
