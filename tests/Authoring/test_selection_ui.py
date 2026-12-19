"""Use real browser serialization and the Release frontend/controller in disposable stores."""
import json
from pathlib import Path
import subprocess
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[2]
BIN = ROOT / "frontend/UGEVR.Frontend/bin/Release/net10.0"
BROWSER = ROOT / "tests/Authoring/bin/Release/net10.0/Authoring.dll"


class Selection(unittest.TestCase):
    def test_snapshot_to_saved_selection(self):
        with tempfile.TemporaryDirectory() as tmp:
            snapshot = Path(tmp) / "rows.yaml"
            store = Path(tmp) / "private store"
            subprocess.run(["dotnet", BROWSER, snapshot], check=True, timeout=10)
            rows = json.loads(snapshot.read_text())
            identity = ["--storage-root", store, "--game-id", rows[0][1], "--build-sha256", rows[0][2]]

            def select(reply, expected=0, revision="0"):
                proc = subprocess.run([BIN / "UGEVR.Frontend.exe", "select-object", *identity,
                                       "--snapshot", snapshot, "--expected-revision", revision, "--filter", "A/B"],
                                      input=reply, capture_output=True, text=True, timeout=12)
                self.assertEqual(proc.returncode, expected, proc.stdout + proc.stderr)
                return proc.stdout

            self.assertIn("A/B", select("5\ncancel\n"))
            select("1\nSAVE 1\n", 2)
            snapshot.write_text(json.dumps([*rows, rows[5]]))
            self.assertIn("ambiguous", select("5\nSAVE 5\n", 2))
            snapshot.write_text(json.dumps([["ugevr-objects-v1", rows[0][1], "b"*64], *rows[1:]]))
            select("5\nSAVE 5\n", 2)
            self.assertFalse(store.exists())
            snapshot.write_text(json.dumps(rows))
            self.assertIn("Saved selector revision", select("5\nSAVE 5\n"))
            select("3\nSAVE 3\n", 2)
            cli = [BIN / "UGEVR.Controller.exe", "selector", "load", *identity]
            result = subprocess.check_output(cli, text=True, timeout=10)
            self.assertIn('path_1: "A/B"', result)
            self.assertIn('component_type: ' + json.dumps(rows[5][1]), result)
            self.assertIn('revision: "1"', result)
            select("3\nSAVE 3\n", revision="1")
            updated = subprocess.check_output(cli, text=True, timeout=10)
            self.assertIn('component_type: ""', updated)
            self.assertIn('revision: "2"', updated)


if __name__ == "__main__":
    unittest.main()
