import hashlib
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch
from zipfile import ZipFile

from diagnostics.release_readiness import report
from diagnostics.run_smoke import FILES


class ReleaseReadiness(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.files = {f"payload/{name}": b"fixture" for name in FILES}
        self.archive = self.root / "candidate.zip"

    def write_zip(self, changes=None, declared=None, comment=b""):
        files = {**self.files, **(changes or {})}
        hashes = self.files if declared is None else declared
        manifest = dict(schema_version=1, game_payload="payload", source_revision="a"*40,
                        source_dirty=False, files=[
                            dict(path=name, sha256=hashlib.sha256(data).hexdigest())
                            for name, data in hashes.items()])
        with ZipFile(self.archive, "w") as bundle:
            for name, data in files.items():
                bundle.writestr(name, data)
            bundle.writestr("distribution.yaml", json.dumps(manifest))
            bundle.comment = comment
        return hashlib.sha256(self.archive.read_bytes()).hexdigest()

    def test_absent_evidence(self):
        result = report(self.archive, self.write_zip(), [])
        self.assertEqual(len(result["cells"]), 24)
        self.assertTrue(all(cell["evidence"] == "unverified" for cell in result["cells"]))
        self.assertEqual(set(result["componentSha256"]), set(self.files))
        self.assertNotIn(str(self.root), json.dumps(result))

    def test_change_and_unsafe_members_refused(self):
        sha = self.write_zip()
        with self.assertRaisesRegex(ValueError, "trusted pin"):
            report(self.archive, "b"*64, [])
        for change, message in [
            ({"payload/UnityVRRenderBridge.dll": b"changed"}, "component hashes"),
            ({"extra.txt": b"extra"}, "membership"),
            ({"../extra.txt": b"extra"}, "Unsafe"),
            ({"payload/unityvrrenderbridge.dll": b"extra"}, "Duplicate"),
        ]:
            with self.subTest(change=change), self.assertRaisesRegex(ValueError, message):
                report(self.archive, self.write_zip(change), [])
        self.assertNotEqual(sha, self.write_zip(comment=b"repacked"))

    def test_archive_rewrite_after_hash_uses_pinned_snapshot(self):
        sha = self.write_zip()
        replacement = {"payload/UnityVRRenderBridge.dll": b"replacement"}
        real_digest = hashlib.file_digest

        def digest_then_rewrite(*args):
            digest = real_digest(*args)
            if digest.hexdigest() == sha:
                self.write_zip(replacement, declared={**self.files, **replacement})
            return digest

        with patch("diagnostics.release_readiness.hashlib.file_digest", side_effect=digest_then_rewrite):
            result = report(self.archive, sha, [])
        self.assertNotEqual(hashlib.sha256(self.archive.read_bytes()).hexdigest(), sha)
        self.assertEqual(result["package"]["archiveSha256"], sha)
        self.assertEqual(result["componentSha256"]["payload/UnityVRRenderBridge.dll"],
                         hashlib.sha256(b"fixture").hexdigest())

    def test_exact_replay_and_repack(self):
        sha = self.write_zip()
        package = report(self.archive, sha, [])["package"]
        row = dict(run="unity-stack-" + "a"*32, pipeline="URP", unity="2019.4.31f1",
                   playerSha256="c"*64, adapterInputsSha256="d"*64,
                   overlay=False, temporal=False, poseWait=False, package=package,
                   pairs=3, teardownDiagnostic=True)
        with patch("diagnostics.compatibility_matrix.replay", return_value=row) as replay:
            stack = [(self.root / row["run"], self.root / "package")]
            historical = report(self.archive, sha, stack)
            row["simulatorOnlyQualified"] = True
            exact = report(self.archive, sha, stack)
            changed = report(self.archive, self.write_zip(comment=b"repacked"), stack)
        replay.assert_called_with(*stack[0])
        positive, = [c for c in exact["cells"] if c["evidence"] == "controlled-replay"]
        stale, = [c for c in changed["cells"] if c["evidence"] == "invalidated"]
        self.assertEqual(positive["pipeline"], "URP")
        self.assertTrue(positive["simulatorOnlyQualified"])
        self.assertFalse(any(c["simulatorOnlyQualified"] for c in historical["cells"]))
        self.assertTrue(all(c["evidence"] == "unverified" for c in historical["cells"]))
        self.assertFalse(stale["simulatorOnlyQualified"])
        self.assertEqual(stale["runs"][0]["changedFields"], ["package.archiveSha256"])


if __name__ == "__main__":
    unittest.main()
