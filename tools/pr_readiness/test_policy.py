import dataclasses
import hashlib
import json
from pathlib import Path
import sys
from types import SimpleNamespace
import unittest
from unittest.mock import patch

from . import policy, replay

HEAD = "dd199f914683a4f89f8061af29945fe66d351fd1"
BASE = "39fb02d3c9ff05be1689d62a2a51de481f588c30"
DOC = "c722c65fbc54d0cb3d68d609547fc4a27039d7f3"
PARENT = "b358eba1d7142d4d252ebceb129dde0660e99674"


def digest(body):
    return hashlib.sha256(json.dumps(body, sort_keys=True, separators=(",", ":")).encode()).hexdigest()


def fixture_verify(receipt, expected, *, trusted, revoked):
    return (all(receipt[k] == v for k, v in expected.items())
            and trusted.get(digest(receipt)) == (1, 2, 3) and digest(receipt) not in revoked)


class Shadow(unittest.TestCase):
    def setUp(self):
        self.subject = policy.Subject(245, HEAD, BASE, {"fixture": BASE})
        self.paths = ["src/TrackingMath.cs"]
        self.results = dict.fromkeys([*replay.COMMANDS, "links"], True)
        self.proofs = {}
        self.trusted = {}
        self.revoked = set()
        for kind, scope in (("desktop", "controlled"), ("review", "review")):
            body = dict(version=1, **dataclasses.asdict(self.subject), kind=kind, scope=scope,
                        request_sha256="a"*64, attempt=1, evidence_sha256=["b"*64],
                        cleanup=kind == "desktop", profiles=[], verdict="passed",
                        app_id=1, installation_id=2, repository_id=3)
            self.proofs[kind] = policy.Proof(BASE, "a"*64, 1, scope, body)
            self.trusted[digest(body)] = (1, 2, 3)
        # Exercise the real publisher when integrated. The standalone branch has no
        # trust provider and uses a test double only inside this fixture.
        try:
            from tools.validation_queue.publisher import verify
        except ModuleNotFoundError as error:
            if error.name != "tools.validation_queue.publisher":
                raise
            stub = SimpleNamespace(verify=fixture_verify)
            mock = patch.dict(sys.modules, {"tools.validation_queue.publisher": stub})
            mock.start()
            self.addCleanup(mock.stop)

    def report(self):
        return policy.evaluate(self.subject, self.paths, self.results, self.proofs,
                               trusted=self.trusted, revoked=self.revoked)

    def test_recent_changes(self):
        self.paths = policy.changes(BASE, HEAD)
        self.assertIn("diagnostics/UnityHeadContactGraphics/Stage.ps1", self.paths)
        self.assertTrue(self.report()["ready"])
        del self.proofs["desktop"]
        self.assertEqual(self.report()["reasons"], ["DESKTOP_REQUIRED"])
        self.paths = policy.changes(PARENT, DOC)
        self.assertEqual(self.paths, ["docs/openxr-edge-occlusion.md"])
        self.assertTrue(self.report()["ready"])
        self.assertNotIn("controller", self.report()["portable"])
        self.proofs.clear()
        self.assertEqual(self.report()["reasons"], ["REVIEW_REQUIRED"])

    def test_forward_docs_only_base(self):
        self.assertTrue(policy.compatible(PARENT, DOC, self.paths))
        self.assertFalse(policy.compatible(PARENT, DOC, ["docs/openxr-edge-occlusion.md"]))
        self.assertFalse(policy.compatible(DOC, PARENT, self.paths))
        self.assertFalse(policy.compatible(BASE, HEAD, self.paths))

    def test_shadow_base_exception_is_not_manual_parity(self):
        self.paths = ["docs/another.md"]
        self.subject = dataclasses.replace(self.subject, base=DOC)
        original = self.proofs["review"]
        body = dict(original.receipt, base=PARENT)
        self.proofs["review"] = dataclasses.replace(original, base=PARENT, receipt=body)
        self.trusted = {digest(body): (1, 2, 3)}
        report = self.report()
        self.assertTrue(report["ready"])
        self.assertEqual(report["base_comparisons"], {"review": dict(
            previous_base=PARENT, current_base=DOC, paths={"docs": ["docs/openxr-edge-occlusion.md"]},
            manual="rebind_required", shadow="base_compatible", parity=False)})
        self.revoked.add(digest(body))
        self.assertFalse(self.report()["ready"])

    def test_unsafe_names_block_even_with_good_proof(self):
        for path in ("docs/C:/absolute.md", "docs/control\n.md", "docs/../escape.md",
                     "/docs/abs.md", "docs/a\\b.md", "docs//b.md", "docs/./b.md",
                     "docs/a./b.md", "docs/a /b.md", "docs/nUl.md", "docs/com¹.txt/a.md",
                     "docs/data:stream.md", "docs/.GiT/a.md", "docs/x\x7f.md", "src/aux.cs",
                     "tools/pr_readiness/invalid?.py", "tests/a\t.cs", ".github/workflows/a*.yml"):
            with self.subTest(path=path):
                self.paths = ["docs/ordinary file.md", path]
                self.assertEqual(policy.category(path), "unknown")
                self.assertEqual(self.report()["reasons"], ["UNKNOWN_PATH"])
        self.assertEqual(policy.category("docs/ordinary file.md"), "docs")
        self.assertEqual(policy.category("diagnostics/UnityAlternatingEyes/README.md"), "runtime")
        with patch.object(policy, "changes", return_value=["docs/C:/absolute.md"]):
            self.assertFalse(policy.compatible(PARENT, DOC, []))

    def test_exact_subject(self):
        original = self.subject
        for change in (dict(pr=246), dict(head=DOC), dict(repo="other/fork"),
                       dict(dependencies={}), dict(base=HEAD)):
            with self.subTest(change=change):
                self.subject = dataclasses.replace(original, **change)
                self.assertFalse(self.report()["ready"])

    def test_revoked_tampered_and_stale(self):
        proof = self.proofs["review"]
        self.revoked.add(digest(proof.receipt))
        self.assertEqual(self.report()["review"], "invalid")
        self.revoked.clear()
        for change in (dict(attempt=2), dict(request_sha256="c"*64), dict(scope="controlled"),
                       dict(receipt={**proof.receipt, "evidence_sha256": ["c"*64]})):
            self.proofs["review"] = dataclasses.replace(proof, **change)
            self.assertEqual(self.report()["review"], "invalid")
        self.proofs["review"] = self.proofs["desktop"]
        self.assertFalse(self.report()["ready"])
        self.proofs["review"] = proof
        self.trusted.clear()
        self.assertFalse(self.report()["ready"])

    def test_scope_and_failure(self):
        self.paths = ["scripts/SmokeSaveIsolation.ps1", "docs/examples/Firewatch/a.cfg"]
        self.assertIn("saves", self.report()["portable"])
        for result in (False, None, "skipped", 1):
            self.results["saves"] = result
            self.assertEqual(self.report()["failed"], ["saves"])
        self.paths = ["docs/a.md", "unknown/code.cs", "tests/file.exe"]
        self.assertIn("UNKNOWN_PATH", self.report()["reasons"])
        self.paths = []
        self.assertFalse(self.report()["ready"])

    def test_dormant_aggregate(self):
        workflow = Path(".github/workflows/readiness.yml.example").read_text()
        self.assertEqual(workflow.count("name: UGEVR readiness"), 1)
        self.assertIn("if: " + "$" + "{{ always() }}", workflow)
        self.assertIn("persist-credentials: false", workflow)
        for forbidden in ("pull_request_target", "self-hosted", "secrets.", "paths:", "write"):
            self.assertNotIn(forbidden, workflow)
