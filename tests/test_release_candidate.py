import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest
from unittest.mock import patch
from zipfile import ZipFile

from diagnostics.release_candidate import (BEPINEX, COMMITTED, FRONTEND, LOADER_FILES, PUBLIC, ROOT,
                                           encoded, loader_payload, pack, toolchain, verify)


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

    def test_exact_historical_and_full_unity_reference_inventory(self):
        provenance = json.loads((self.symbols / "provenance.json").read_bytes())
        historical = provenance["unitySha256"].copy()
        self.assertEqual(toolchain(provenance)["unitySha256"], historical)
        module = "UnityEngine.PhysicsModule.dll"
        full = dict(historical, **{module: "0c1b678ca171accaa7f0c9d2219f4ba073baba2c09f0e4114aaf81c4fdd4df6f"})
        marker = "unity-2019.4.31f1-full"
        current = dict(provenance, unityReferenceSet=marker, unitySha256=full)
        self.assertEqual(toolchain(current)["unitySha256"], full)
        for invalid in (
            dict(current, unitySha256=historical),
            dict(current, unitySha256=dict(full, **{module: "invalid"})),
            dict(current, unitySha256=dict(full, **{module: None})),
            dict(current, unitySha256=dict(full, **{"Unknown.dll": "3"*64})),
            dict(provenance, unitySha256=full),
            dict(current, unityReferenceSet="unknown"),
        ):
            with self.subTest(invalid=invalid), self.assertRaises(ValueError):
                toolchain(invalid)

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

    def test_opt_in_frontend_and_exact_controller_are_paired(self):
        public = self.artifacts / "public"
        manifest_path, private_path = public / "manifest.json", self.symbols / "manifest.json"
        provenance_path = self.symbols / "provenance.json"
        manifest = json.loads(manifest_path.read_bytes())
        private = json.loads(private_path.read_bytes())
        provenance = json.loads(provenance_path.read_bytes())
        for name in FRONTEND:
            content = name.encode()
            (public / name).write_bytes(content)
            manifest["sha256"][name] = provenance["outputSha256"][name] = digest(content)
        symbol = "UGEVR.Frontend.pdb"
        (self.symbols / symbol).write_bytes(b"frontend symbols")
        private["sha256"][symbol] = provenance["outputSha256"][symbol] = digest(b"frontend symbols")
        provenance["consoleFrontend"] = manifest["consoleFrontend"] = True
        provenance_path.write_bytes(encoded(provenance))
        private["sha256"]["provenance.json"] = digest(provenance_path.read_bytes())
        private_path.write_bytes(encoded(private))
        manifest["symbolManifestSha256"] = digest(private_path.read_bytes())
        manifest_path.write_bytes(encoded(manifest))
        with patch("diagnostics.release_candidate.loader_payload", return_value={name: b"loader" for name in LOADER_FILES}):
            result = pack(self.artifacts, digest(manifest_path.read_bytes()), self.loader,
                          "1.2.3-rc.2", self.destination)
        archive = self.destination / result["archive"]
        with ZipFile(archive) as bundle:
            self.assertTrue(set(FRONTEND.values()) <= set(bundle.namelist()))
            self.assertNotIn("controller/UGEVR.Frontend.pdb", bundle.namelist())
            self.assertNotIn("controller/UGEVR.Frontend.exe", bundle.namelist())
            self.assertNotIn("console frontend", json.loads(bundle.read("distribution.yaml"))["omissions"])
        detached = self.root / "detached"
        verify(archive, result["archiveSha256"], self.symbols, detached)
        self.assertEqual((detached / "controller/UGEVR.Controller.dll").read_bytes(),
                         (public / "UGEVR.Controller.dll").read_bytes())
        (self.symbols / symbol).write_bytes(b"wrong frontend symbols")
        with self.assertRaises(subprocess.CalledProcessError):
            verify(archive, result["archiveSha256"], self.symbols, self.root / "wrong-symbols")

    def test_export_distinguishes_regex_escapes_from_unc_paths(self):
        out = self.root / "build/out"
        out.mkdir(parents=True)
        for name in PUBLIC:
            shutil.copyfile(self.artifacts / "public" / name, out / name)
        for pdb in self.symbols.glob("*.pdb"):
            shutil.copyfile(pdb, out / pdb.name)
        (out / "UGEVR.Controller.exe").write_bytes(b"build-only fixture")
        provenance = json.loads((self.symbols / "provenance.json").read_bytes())

        def export(marker, destination):
            (out / "UnityVRInjector.dll").write_bytes(marker.encode("utf-16-le"))
            provenance["outputSha256"] = {p.name: digest(p.read_bytes()) for p in out.iterdir()}
            (out.parent / "provenance.json").write_bytes(encoded(provenance))
            return subprocess.run(
                ["powershell.exe", "-NoProfile", "-NonInteractive", "-File",
                 str(ROOT / "scripts/Contributor-Artifacts.ps1"), "-BuildDirectory", str(out.parent),
                 "-Destination", str(self.root / destination)], capture_output=True, text=True, timeout=20)

        escaped = export(r'[^"\\\x00-\x1f]', "regex-export")
        self.assertEqual(escaped.returncode, 0, escaped.stderr)
        unc = export(r"\\server\share\private", "unc-export")
        self.assertNotEqual(unc.returncode, 0)
        self.assertIn("Possible absolute Windows path", unc.stderr)

    def test_modified_contributor_manifest_refused(self):
        manifest = self.artifacts / "public/manifest.json"
        manifest.write_bytes(manifest.read_bytes() + b" ")
        with self.assertRaises(subprocess.CalledProcessError):
            pack(self.artifacts, self.pin, self.loader, "1.2.3-rc.1", self.destination)
        self.assertFalse(list(self.destination.glob("*.zip")))


if __name__ == "__main__":
    unittest.main()
