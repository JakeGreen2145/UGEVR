"""Exercise saved renderer visibility against a disposable controller store and managed host."""

import json
from pathlib import Path
import subprocess
import tempfile
import unittest

from test_selectors import BUILD, DLL, GAME, encode


HOST = Path(__file__).resolve().parents[1] / "AuthoringOperations/bin/Release/net10.0/AuthoringOperations.dll"


class Visibility(unittest.TestCase):
    def test_saved_selection_reloads_and_requires_renewed_live_approval(self):
        with tempfile.TemporaryDirectory() as directory:
            work = Path(directory)
            proposal = work / "proposal.yaml"
            record_file = work / "reviewed.yaml"
            component_type = subprocess.check_output(["dotnet", HOST, "--visibility-type"], timeout=10).decode().strip()
            selection = dict(schema_version="1", game_id=GAME, build_sha256=BUILD, revision="0",
                             scene_name="Map", path_count="2", path_0="Rig", path_1="Body/Inner",
                             component_type=component_type)
            common = ("--storage-root", directory, "--game-id", GAME, "--build-sha256", BUILD)

            def cli(*args, ok=True):
                result = subprocess.run(["dotnet", DLL, "selector", *args, *common],
                                        capture_output=True, timeout=10)
                self.assertEqual(result.returncode, 0 if ok else 2, result.stdout + result.stderr)
                return result.stdout

            def save(selector, expected, ok=True):
                return cli("visibility", "save", "--selector-revision", str(selector),
                           "--expected-revision", str(expected), ok=ok)

            def update_selection(**changes):
                selection.update(changes)
                proposal.write_bytes(encode(selection))
                cli("save", "--input", str(proposal))

            def fields(content):
                return {k: json.loads(v) for k, v in
                        (line.split(":", 1) for line in content.decode().splitlines())}

            update_selection()
            save(2, 0, ok=False)
            saved = save(1, 0)
            save(1, 0, ok=False)
            update_selection(revision="1", path_1="Other")
            save(1, 1, ok=False)
            self.assertEqual(cli("visibility", "load"), saved)
            record_file.write_bytes(saved)
            subprocess.run(["dotnet", HOST, record_file], check=True, timeout=15)

            update_selection(revision="2", component_type="")
            save(3, 1, ok=False)
            self.assertEqual(cli("visibility", "load"), saved)
            removed = cli("visibility", "unsave", "--expected-revision", "1")
            tombstone = fields(removed)
            self.assertEqual((tombstone["revision"], tombstone["removed"]), ("2", "true"))
            cli("visibility", "unsave", "--expected-revision", "1", ok=False)
            self.assertEqual(cli("visibility", "load"), removed)
            primary = fields(cli("load"))
            self.assertEqual((primary["revision"], primary["path_1"], primary["component_type"]), ("3", "Other", ""))
