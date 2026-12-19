import dataclasses
from pathlib import Path
import unittest
from unittest.mock import patch

from tools.validation_queue.publisher import digest

from . import policy, replay

HEAD = "dd199f914683a4f89f8061af29945fe66d351fd1"
BASE = "39fb02d3c9ff05be1689d62a2a51de481f588c30"
DOC = "c722c65fbc54d0cb3d68d609547fc4a27039d7f3"
PARENT = "b358eba1d7142d4d252ebceb129dde0660e99674"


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
        self.assertTrue(policy.compare_base_reuse(PARENT, DOC, self.paths))
        self.assertFalse(policy.compare_base_reuse(PARENT, DOC, ["docs/openxr-edge-occlusion.md"]))
        self.assertFalse(policy.compare_base_reuse(DOC, PARENT, self.paths))
        self.assertFalse(policy.compare_base_reuse(BASE, HEAD, self.paths))

    def test_recorded_shadow_divergence_now_requires_rebind(self):
        old = "5657675a0c35259326fbef2553ea21386c6e49df"
        current = "da706ed6982aabd3ff8318c7d1f366ff2b416d39"
        self.subject = dataclasses.replace(self.subject, base=current)
        for kind, proof in self.proofs.items():
            receipt = dict(proof.receipt, base=old)
            self.proofs[kind] = dataclasses.replace(proof, base=old, receipt=receipt)
            self.trusted[digest(receipt)] = (1, 2, 3)
        context = policy.compare_base_reuse(old, current, self.paths)
        self.assertEqual(context["paths"], {"docs": ["docs/isolated-boot-check.md"]})
        report = self.report()
        self.assertFalse(report["ready"])
        self.assertEqual(report["reasons"], ["REBIND_REQUIRED"])
        self.assertEqual(report["desktop"], "rebind_required")
        self.assertEqual(report["review"], "rebind_required")

    def test_docs_drift_requires_rebind_even_after_optional_comparison(self):
        self.paths = ["docs/another.md"]
        self.subject = dataclasses.replace(self.subject, base=DOC)
        original = self.proofs["review"]
        body = dict(original.receipt, base=PARENT)
        self.proofs["review"] = dataclasses.replace(original, base=PARENT, receipt=body)
        self.trusted = {digest(body): (1, 2, 3)}
        with patch.object(policy, "git", side_effect=AssertionError):
            report = self.report()
        self.assertFalse(report["ready"])
        self.assertEqual(report["reasons"], ["REBIND_REQUIRED"])
        self.assertEqual(report["review"], "rebind_required")
        self.assertEqual(policy.compare_base_reuse(PARENT, DOC, self.paths), dict(
            previous_base=PARENT, current_base=DOC, paths={"docs": ["docs/openxr-edge-occlusion.md"]},
            authoritative=False, rebind_required=True))
        self.assertEqual(self.report(), report)
        self.assertIsNone(policy.compare_base_reuse(PARENT, DOC, ["unknown/new"]))

    def test_fresh_authorities_can_reattest_unchanged_desktop_artifacts(self):
        self.subject = dataclasses.replace(self.subject, base=PARENT)
        for kind, proof in self.proofs.items():
            old = dict(proof.receipt, base=PARENT)
            self.proofs[kind] = dataclasses.replace(proof, base=PARENT, receipt=old)
            self.trusted[digest(old)] = (1, 2, 3)
        self.assertTrue(self.report()["ready"])
        self.subject = dataclasses.replace(self.subject, base=DOC)
        self.assertEqual(self.report()["desktop"], "rebind_required")
        self.assertEqual(self.report()["review"], "rebind_required")

        prior = self.proofs["desktop"]
        self.proofs["desktop"] = dataclasses.replace(prior, base=DOC)
        self.assertEqual(self.report()["desktop"], "invalid")  # Relabelled request only.
        fresh = dict(prior.receipt, base=DOC)
        self.proofs["desktop"] = dataclasses.replace(prior, base=DOC, receipt=fresh)
        self.assertEqual(self.report()["desktop"], "invalid")  # No independent pin.
        self.trusted[digest(fresh)] = (1, 2, 3)
        self.assertEqual(self.report()["desktop"], "passed")
        self.assertFalse(self.report()["ready"])  # Review still stale.

        review = self.proofs["review"]
        approved = dict(review.receipt, base=DOC, attempt=2, request_sha256="d"*64,
                        evidence_sha256=["e"*64])
        self.proofs["review"] = policy.Proof(DOC, "d"*64, 2, "review", approved)
        self.trusted[digest(approved)] = (1, 2, 3)
        self.assertTrue(self.report()["ready"])
        self.assertTrue(self.report()["ready"])  # Same fresh receipt, no extra run.
        self.revoked.add(digest(fresh))
        self.assertFalse(self.report()["ready"])
        self.revoked.clear()
        self.subject = dataclasses.replace(self.subject, dependencies={"fixture": HEAD})
        self.assertEqual(self.report()["desktop"], "invalid")
        self.assertEqual(self.report()["review"], "invalid")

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
            self.assertFalse(policy.compare_base_reuse(PARENT, DOC, ['docs/other.md']))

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
