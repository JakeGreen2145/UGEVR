import os
from pathlib import Path
import struct
import tempfile
import time
import unittest
import uuid

from diagnostics.bitmap_storage import bitmap_root
from diagnostics.prune_bitmaps import KEEP, MIN_AGE, prune


class BitmapStorageTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name) / "evidence"
        self.raw = Path(tmp.name) / "raw"
        self.now = time.time() + MIN_AGE * 3

    def run_files(self, name, external=False, age=5):
        session = self.root / "batch" / name
        images = session / "UnityVR-evidence"
        images.mkdir(parents=True)
        key = str(uuid.uuid4())
        fields = (f'run_id: "{key}"\nstate: "stopped"\nowned_process: "true"\n'
                  'process_id: "99"\nprocess_start_utc_ticks: "1234"\n'
                  'cleanup_complete: "true"\ndeployment_restored: "true"\n')
        (session / "session.yaml").write_text(fields)
        (session / "stop.txt").write_text(fields + 'process_alive: "false"\n', encoding="utf-16")
        if external:
            (self.raw / key).mkdir(parents=True)
            (images / "raw-bmp-directory.txt").write_text(str(self.raw / key))
        for item in ("capture-1.json", "eye-0-1.png", "eye-1-1.png", "other.bmp", "log.txt"):
            (images / item).write_text("protected")
        path = bitmap_root(images) / "compositor-left-1.bmp-submitted.bmp"
        path.write_bytes(struct.pack("<2sI4xIIiiHHI", b"BM", 58, 54, 40, 1, -1, 1, 32, 0) + bytes(24))
        path.with_name(path.name + ".txt").write_text("width=1 height=1 format=27 arraySize=1 mipLevels=1 sampleCount=1\n")
        for p in (path, session / "session.yaml", session / "stop.txt"):
            stamp = self.now - age * MIN_AGE
            os.utime(p, (stamp, stamp))
        return session, path

    def test_prune_only_old_generated_bitmaps(self):
        old = [self.run_files("local"), self.run_files("external", True)]
        # The recent session below occupies one of the KEEP slots.
        protected = [self.run_files(str(i), i % 2, 2)[1] for i in range(KEEP - 1)]
        for label in ("active", "pin", "bad", "link", "mismatch", "recent", "unknown"):
            session, image = self.run_files(label, True, 0 if label == "recent" else 6)
            protected.append(image)
            if label == "active":
                (session / "stop.txt").unlink()
            elif label == "pin":
                (session / "KEEP_RAW").touch()
            elif label == "bad":
                image.write_bytes(bytes(58))
            elif label == "link":
                os.link(image, session / "reference")
            elif label == "mismatch":
                (session / "session.yaml").write_text('state: "active"')
            elif label == "unknown":
                (session / "UnityVR-evidence/raw-bmp-directory.txt").write_text(str(self.root))
        preview = prune([self.root], self.raw, now=self.now)
        self.assertEqual(preview["files"], 2)
        self.assertTrue(all(p.exists() for _, p in old))
        before = {p for p in self.root.parent.rglob("*") if p.is_file()}
        result = prune([self.root], self.raw, apply=True, now=self.now)
        self.assertEqual(result["files"], 2)
        self.assertTrue(all(p.exists() for p in protected))
        self.assertEqual(before - {p for p in before if p.exists()}, {p for _, p in old})
        self.assertEqual(prune([self.root], self.raw, True, self.now)["files"], 0)

    def test_no_fallback_from_unavailable_pointer(self):
        session, image = self.run_files("external", True)
        folder = session / "UnityVR-evidence"
        marker = folder / "raw-bmp-directory.txt"
        marker.write_text(str(self.raw / "offline"))
        self.assertFalse(bitmap_root(folder).exists())
        marker.write_text("../unsafe")
        with self.assertRaises(ValueError):
            bitmap_root(folder)
