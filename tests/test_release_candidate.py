import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest
from unittest.mock import patch
from zipfile import ZipFile

from diagnostics.release_candidate import (BEPINEX, COMMITTED, LOADER_FILES, PUBLIC, ROOT,
                                           encoded, loader_payload, pack, verify)


def digest(data):
    return hashlib.sha256(data).hexdigest()


@unittest.skipUnless(shutil.which("powershell.exe"), "Uses the contributor artifact verifier")
class Candidate(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.artifacts = self.root / "artifacts"
        public = self.artifacts / "public"
        self.symbols = self.artifacts / "private-symbols"
        public.mkdir(parents=True)
        self.symbols.mkdir()
        revision = subprocess.check_output(["git", "-C", str(ROOT), "rev-parse", "HEAD"], text=True).strip()
        for name in PUBLIC:
            (public / name).write_bytes(name.encode())
        for name in ("UnityVRInjector", "UnityVRRenderBridge", "UGEVR.Controller", "UGEVR.Pose", "PoseRegistration"):
            (self.symbols / (name + ".pdb")).write_bytes(name.encode())
        public_hashes = {p.name: digest(p.read_bytes()) for p in public.iterdir()}
        symbol_hashes = {p.name: digest(p.read_bytes()) for p in self.symbols.iterdir()}
        provenance = dict(revision=revision, bepInExSha256=BEPINEX, outputSha256={**public_hashes, **symbol_hashes},
                          dotnet="10.0.300", compiler="19.29.30143.0", unity="2019.4.31f1_bd5abf232a62",
                          windowsSdk="10.0.16299.0",
                          unitySha256={name: "1"*64 for name in ("UnityEngine.dll", "UnityEngine.CoreModule.dll",
                                                                  "UnityEngine.ImageConversionModule.dll", "UnityEngine.UIModule.dll")},
                          nuget103Sha256={name: "2"*64 for name in ("microsoft.netframework.referenceassemblies",
                                                                    "microsoft.netframework.referenceassemblies.net35")})
        (self.symbols / "provenance.json").write_bytes(encoded(provenance))
        symbol_hashes["provenance.json"] = digest(encoded(provenance))
        private = encoded(dict(schema=1, kind="private-symbols", revision=revision, sha256=symbol_hashes))
        (self.symbols / "manifest.json").write_bytes(private)
        raw = encoded(dict(schema=1, kind="contributor-build", revision=revision,
                           symbolManifestSha256=digest(private), sha256=public_hashes))
        (public / "manifest.json").write_bytes(raw)
        self.pin = digest(raw)
        self.loader = self.root / "loader.zip"
        self.loader.write_bytes(b"wrong archive")
        self.destination = self.root / "candidate"

    def test_loader_pin_refused(self):
        with self.assertRaisesRegex(ValueError, "BepInEx archive digest mismatch"):
            loader_payload(self.loader)

    def test_versioned_package_and_detached_verification(self):
        with patch("diagnostics.release_candidate.loader_payload", return_value={name: b"loader" for name in LOADER_FILES}):
            result = pack(self.artifacts, self.pin, self.loader, "1.2.3-rc.1", self.destination)
        archive = self.destination / result["archive"]
        with ZipFile(archive) as bundle:
            names = set(bundle.namelist())
            self.assertTrue(set(COMMITTED.values()) <= names)
            self.assertFalse(any(name.endswith(".pdb") for name in names))
            self.assertNotIn("controller/UGEVR.Controller.exe", names)
        with self.assertRaisesRegex(ValueError, "trusted pin"):
            verify(archive, "a"*64, self.symbols, self.root / "untrusted")
        self.assertFalse((self.root / "untrusted").exists())
        verify(archive, result["archiveSha256"], self.symbols, self.root / "detached")
        (self.symbols / "UnityVRInjector.pdb").write_bytes(b"wrong symbol")
        with self.assertRaises(subprocess.CalledProcessError):
            verify(archive, result["archiveSha256"], self.symbols, self.root / "wrong-symbols")
        self.assertFalse((self.root / "wrong-symbols").exists())

    def test_modified_contributor_manifest_refused(self):
        manifest = self.artifacts / "public/manifest.json"
        manifest.write_bytes(manifest.read_bytes() + b" ")
        with self.assertRaises(subprocess.CalledProcessError):
            pack(self.artifacts, self.pin, self.loader, "1.2.3-rc.1", self.destination)
        self.assertFalse(list(self.destination.glob("*.zip")))


if __name__ == "__main__":
    unittest.main()
