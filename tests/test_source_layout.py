"""Check public source references against Git, independent of local build outputs."""
import json
from pathlib import Path, PurePosixPath
import posixpath
import re
import subprocess
import unittest
from urllib.parse import unquote, urlsplit

ROOT = Path(__file__).resolve().parents[1]


class SourceLayout(unittest.TestCase):
    def test_documentation_links(self):
        paths = subprocess.check_output(["git", "ls-files", "-z"], cwd=ROOT).decode().split("\0")
        targets = set(paths) | {str(d) for name in paths for d in PurePosixPath(name).parents}
        for name in paths:
            if not name.endswith(".md"):
                continue
            for link in re.findall(r"\]\(\s*<?([^\s)#>]+)", (ROOT / name).read_text(encoding="utf-8-sig")):
                url = urlsplit(link)
                if not url.scheme and not url.netloc and url.path:
                    path = posixpath.normpath(posixpath.join(posixpath.dirname(name), unquote(url.path)))
                    self.assertIn(path, targets, f"{name} links to missing {link}")

    def test_sdk_pins(self):
        items = json.loads((ROOT / "vendor/vr-sdk.json").read_text(encoding="utf-8"))
        self.assertTrue(items)
        self.assertEqual(len(items), len({item["path"] for item in items}))
        for item in items:
            self.assertRegex(item["path"], r"^((openxr|win32)/)?\w+\.(h|cs|lib|dll)$")
            self.assertRegex(item["source"], r"^https://raw\.githubusercontent\.com/[^/]+/[^/]+/[0-9a-f]{40}/")
            self.assertRegex(item["sha256"], r"^[0-9a-f]{64}$")
