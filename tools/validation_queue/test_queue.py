"""Offline end-to-end tests using disposable Git repositories and queue files."""
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
from tempfile import TemporaryDirectory
import unittest
from argparse import Namespace
from datetime import datetime, timedelta, timezone
from unittest.mock import Mock, patch

if __package__:
    from .validation_queue import (
        BOOT_RELEASE_COMMAND, BOOT_RELEASE_GATES, canonical_digest, execute, fresh, verify_boot_release,
    )
else:
    from validation_queue import (
        BOOT_RELEASE_COMMAND, BOOT_RELEASE_GATES, canonical_digest, execute, fresh, verify_boot_release,
    )

ROOT = Path(__file__).resolve().parent
CLI = ROOT / "validation_queue.py"
WINDOWS_AUDIT = unittest.skipUnless(os.name == "nt", "SteamVR log auditor uses Windows paths")


class QueueTests(unittest.TestCase):
    def setUp(self):
        temporary = TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        directory = Path(temporary.name)
        self.queue = directory / "shared" / "queue.json"
        self.repo = directory / "checkout"
        self.repo.mkdir()
        self.git("init", "-q")
        self.commit()
        self.head = self.git("rev-parse", "HEAD")
        self.payload = directory / "input.json"
        self.evidence = directory / "receipt.json"
        self.evidence.write_text("{}", encoding="utf-8")
        self.smoke_root = directory / "smoke-evidence"
        self.smoke_root.mkdir()
        # Keep queue admission tests independent of the smoke verifier's own driver-log fixtures.
        tool_root = directory / "tool"
        tool_dir = tool_root / "tools" / "validation_queue"
        tool_dir.mkdir(parents=True)
        self.queue_cli = tool_dir / CLI.name
        shutil.copyfile(CLI, self.queue_cli)
        diagnostics = tool_root / "diagnostics"
        diagnostics.mkdir()
        (diagnostics / "smoke_inventory.py").write_text(
            "import json\n\n"
            "def driver_isolation(root, run, profile):\n"
            "    retained = json.loads((root / run / 'driver-check.json').read_text())\n"
            "    return retained.get(profile)\n", encoding="utf-8")

    def git(self, *args):
        return subprocess.check_output(
            ["git", "-C", str(self.repo), *args], text=True).strip()

    def commit(self):
        self.git("-c", "user.name=Queue Tests", "-c", "user.email=queue@example.invalid",
                 "commit", "--allow-empty", "--no-gpg-sign", "-qm", "fixture")

    def launch(self, *args):
        if args[0] == "attest-gameplay":
            args = (*args, "--smoke-evidence-root", self.smoke_root)
        return subprocess.Popen([sys.executable, str(self.queue_cli), "--queue", str(self.queue),
                                 *map(str, args)], stdout=subprocess.PIPE,
                                stderr=subprocess.PIPE, text=True)

    def collect(self, process, code):
        out, err = process.communicate(timeout=20)
        self.assertEqual(process.returncode, code, (out, err))
        return json.loads(out)

    def cli(self, *args, code=0):
        return self.collect(self.launch(*args), code)

    def save(self, payload):
        self.payload.write_text(json.dumps(payload), encoding="utf-8")
        return self.payload

    def spec(self, identifier, **updates):
        return {"id": identifier, "title": identifier, "commit": self.head,
                "kind": "controlled", "expected_runtime": {
                    "target": "offline fixture", "estimated_seconds": None},
                "priority": 1, "prerequisites": [], "acceptance_criteria": ["check fixture"],
                **updates}

    def enqueue(self, identifier, **updates):
        return self.cli("enqueue", self.save(self.spec(identifier, **updates)))

    def claim(self, identifier):
        return self.cli("claim", "--repo", self.repo, "--worker", "test", "--id", identifier)

    def passed(self):
        return {"summary": "checked", "evidence_paths": [str(self.evidence)]}

    def preparation(self, staging_gates=(), **updates):
        return {
            "commit": self.head, "owner": "fixture owner", "commands": ["documented fixture command"],
            "inputs": [{"path": str(self.evidence), "sha256": hashlib.sha256(self.evidence.read_bytes()).hexdigest()}],
            "staging_gates": list(staging_gates), "expires_at": None, **updates,
        }

    def test_readiness_distinguishes_preparation_authorization_and_jit(self):
        gate = {"type": "gate", "commit": self.head, "description": "fixture"}
        self.enqueue("staged", prerequisites=[{**gate, "id": "fixture"}, {**gate, "id": "authorization"}])
        self.cli("record-preparation", "staged", self.save(self.preparation(["fixture"])))
        result = self.cli("readiness")
        self.assertEqual(result["blocked"][0]["id"], "staged")
        self.assertEqual(result["counts"]["runnable"], 0)
        self.cli("verify-gate", "authorization", "--commit", self.head, "--evidence", self.evidence)
        self.assertEqual(self.cli("readiness")["preparing"][0]["id"], "staged")
        self.cli("verify-gate", "fixture", "--commit", self.head, "--evidence", self.evidence)
        ready = self.cli("readiness")["ready"][0]
        self.assertEqual(ready["preparation"]["owner"], "fixture owner")
        self.assertEqual(ready["jit"]["status"], "required_at_claim")
        self.assertEqual(self.claim("staged")["block_reasons"], [{"code": "jit_confirmation_required"}])
        original = self.evidence.read_bytes()
        self.evidence.write_text("changed")
        args = ("claim", "--id", "staged", "--repo", self.repo, "--worker", "validator", "--jit-confirmed")
        self.assertEqual(self.cli(*args)["block_reasons"], [{"code": "preparation_input_changed"}])
        self.evidence.write_bytes(original)
        claim = self.cli(*args)
        self.assertTrue(claim["claimed"])
        self.enqueue("other")
        view = self.cli("readiness")
        self.assertEqual(view["running"][0]["jit"]["status"], "recorded")
        self.assertEqual(view["counts"], {"blocked": 0, "preparing": 0, "ready": 1, "running": 1, "runnable": 0})
        self.assertNotIn(claim["token"], json.dumps(view))

    def test_jit_confirmation_cannot_fall_through_to_another_request(self):
        self.enqueue("first", priority=100)
        self.enqueue("second", priority=50)
        first_input = self.evidence.with_name("first-input.txt")
        first_input.write_bytes(b"first fixture")
        self.cli("record-preparation", "first", self.save(self.preparation(inputs=[{
            "path": str(first_input), "sha256": hashlib.sha256(first_input.read_bytes()).hexdigest(),
        }])))
        self.cli("record-preparation", "second", self.save(self.preparation()))
        self.assertEqual(self.cli("next")["item"]["request"]["id"], "first")
        first_input.write_bytes(b"changed")
        claim = ("claim", "--repo", self.repo, "--worker", "validator", "--jit-confirmed")
        self.cli(*claim, code=1)
        refused = self.cli(*claim, "--id", "first")
        self.assertEqual(refused["block_reasons"], [{"code": "preparation_input_changed"}])
        listing = self.cli("list")
        self.assertIsNone(listing["lease"])
        second = next(item for item in listing["items"] if item["request"]["id"] == "second")
        self.assertTrue(second["ready"])
        self.assertEqual(second["attempts"], [])

    def test_direct_admission_is_ready_only_and_revocable_before_claim(self):
        gate = {"type": "gate", "id": "fixture", "commit": self.head, "description": "verified fixture"}
        self.enqueue("direct", prerequisites=[gate])
        spec = self.cli("inspect", "direct")["item"]["request"]
        state = fresh()
        authority = Mock(return_value={"test_id": "gpu-fixture", "authority_sha256": "a" * 64})
        submission = Namespace(command="admit", authority=authority,
                               file=self.save({"request": spec, "preparation": self.preparation()}))
        with self.assertRaisesRegex(ValueError, "not ready.*gate_unverified"):
            execute(state, submission)
        self.assertEqual(state["requests"], {})
        state["gates"][self.head] = {"fixture": {"verified": True}}
        self.assertTrue(execute(state, submission)["created"])
        self.assertFalse(execute(state, submission)["created"])
        claim = Namespace(command="claim", authority=authority, id="direct", repo=self.repo,
                          worker="validator", jit_confirmed=True)
        authority.side_effect = ValueError("authorization revoked")
        with self.assertRaisesRegex(ValueError, "revoked"):
            execute(state, claim)
        self.assertIsNone(state["lease"])
        authority.side_effect = None
        self.assertTrue(execute(state, claim)["claimed"])
        self.assertEqual(state["lease"]["id"], "direct")

    def test_authority_can_expire_during_admission_and_claim_verification(self):
        checked = "2026-01-01T00:00:00+00:00"
        valid_at = "2026-01-01T00:00:05+00:00"
        elapsed = "2026-01-01T00:02:01+00:00"
        for expiry, message in (("2026-01-01T00:01:00+00:00", "not current"),
                                ("2026-01-01T00:05:00+00:00", "stale")):
            with self.subTest(message=message):
                binding = {"test_id": "gpu-fixture", "authority_sha256": "a" * 64,
                           "issued_at": checked, "expires_at": expiry}
                state = fresh()
                clock = Mock(return_value=valid_at)
                digest_check = execute.__globals__["check_preparation_inputs"]

                def slow_hash(preparation):
                    verified = digest_check(preparation)
                    clock.return_value = elapsed
                    return verified

                def slow_authority(*_):
                    clock.return_value = elapsed
                    return binding

                submit = Namespace(command="admit", authority=Mock(return_value=binding),
                                   authority_checked_at=checked,
                                   file=self.save({"request": self.spec("direct"), "preparation": self.preparation()}))
                with patch.dict(execute.__globals__, {"timestamp": clock, "check_preparation_inputs": slow_hash}):
                    with self.assertRaisesRegex(ValueError, message):
                        execute(state, submit)
                self.assertEqual(state, fresh())

                clock.return_value = valid_at
                with patch.dict(execute.__globals__, {"timestamp": clock}):
                    self.assertTrue(execute(state, submit)["created"])
                    claim = Namespace(command="claim", authority=slow_authority, id="direct", repo=self.repo,
                                      worker="validator", jit_confirmed=True,
                                      authority_checked_at="2026-01-01T00:00:00.100000+00:00")
                    with self.assertRaisesRegex(ValueError, message):
                        execute(state, claim)
                self.assertIsNone(state["lease"])
                self.assertEqual(state["requests"]["direct"]["attempts"], [])

    def test_direct_admission_refuses_mode_change_even_with_replacement_ref(self):
        path = "diagnostics/UnityAttachment/StoredAttachmentProbe.cs"
        source = self.repo / path
        source.parent.mkdir(parents=True)
        source.write_text("synthetic source", encoding="utf-8")
        self.git("add", path)
        self.commit()
        base = self.git("rev-parse", "HEAD")
        blob = self.git("rev-parse", f"HEAD:{path}")
        self.git("update-index", "--cacheinfo", f"120000,{blob},{path}")
        self.commit()
        head = self.git("rev-parse", "HEAD")
        self.git("replace", head, base)

        cli = self.repo / "tools" / "validation_queue" / CLI.name
        cli.parent.mkdir(parents=True)
        shutil.copyfile(CLI, cli)
        local = self.queue.parent / "local"
        registry = local / "UGEVR" / "validation-queue"
        authority = registry / "admission"
        authority.mkdir(parents=True)
        spec = self.spec("changed-mode", commit=head)
        preparation = self.preparation(commit=head)
        (authority / "policy.json").write_text(json.dumps({"base": base, "catalog_sha256": "a" * 64}))
        approval = {
            "subject": {"head": head, "base": base, "paths": [path], "dependencies": {}},
            "plan_sha256": "b" * 64, "test_id": "stored-attachment-d3d11",
            "request_sha256": canonical_digest(spec), "preparation_sha256": canonical_digest(preparation),
            "attempt": 1, "issued_at": "2000-01-01T00:00:00+00:00", "expires_at": "2999-01-01T00:00:00+00:00",
            "author": "author", "reviewer": "reviewer", "review_sha256": canonical_digest({
                "actor": "reviewer", "decision": "approved", "plan_sha256": "b" * 64}),
            **self.admission_sources(),
        }
        (authority / "changed-mode.json").write_text(json.dumps(approval))
        submission = self.save({"request": spec, "preparation": preparation})
        env = {**os.environ, "LOCALAPPDATA": str(local)}
        deposit = subprocess.check_output([sys.executable, "-B", str(cli), "submit", str(submission)],
                                          env=env, text=True, timeout=20)
        pin = json.loads(deposit)["submission_sha256"]
        result = subprocess.run([sys.executable, "-B", str(cli), "admit", "changed-mode",
                                 "--submission-sha256", pin, "--admission-sha256", canonical_digest(approval),
                                 "--authority-checked-at", datetime.now(timezone.utc).isoformat()],
                                env=env, check=False, capture_output=True, text=True, timeout=20)
        self.assertEqual(result.returncode, 1, (result.stdout, result.stderr))
        self.assertIn("symlink, gitlink or unsupported mode", json.loads(result.stdout)["error"])
        self.assertFalse((registry / "queue.json").exists())

    def admission_sources(self):
        return {key: {"thread_id": actor, "item_id": key, "message_id": f"message-{key}",
                      "recipient_thread_id": "dispatcher", "updated_at": "2000-01-01T00:00:00+00:00",
                      "message_sha256": "d" * 64}
                for key, actor in (("assignment_source", "steward"), ("review_source", "reviewer"),
                                   ("approval_source", "approver"))}

    def test_direct_admission_with_integrated_catalog(self):
        from tools.pr_readiness import routing

        tracked = ROOT.parent / "pr_readiness"
        policy = self.repo / "tools" / "pr_readiness"
        policy.mkdir(parents=True)
        for name in ("routing.py", "policy.py", "single_app.py", "catalog.json", "trial_exclusions.json"):
            shutil.copyfile(tracked / name, policy / name)
        cli = policy.parent / "validation_queue" / CLI.name
        cli.parent.mkdir()
        shutil.copyfile(CLI, cli)
        shutil.copytree(ROOT / "publisher", cli.parent / "publisher",
                        ignore=shutil.ignore_patterns("__pycache__"))
        source = self.repo / "diagnostics" / "UnityAttachment" / "StoredAttachmentProbe.cs"
        source.parent.mkdir(parents=True)
        source.write_text("// synthetic base", encoding="ascii")
        self.git("add", ".")
        self.commit()
        base = self.git("rev-parse", "HEAD")
        source.write_text("// synthetic change", encoding="ascii")
        self.git("add", source.relative_to(self.repo).as_posix())
        self.commit()
        head = self.git("rev-parse", "HEAD")

        local = self.queue.parent / "local"
        authority = local / "UGEVR" / "validation-queue" / "admission"
        authority.mkdir(parents=True)
        subject = {"repo": "JakeGreen2145/UGEVR", "pr": 9999, "head": head, "base": base,
                   "head_ref": "worker/offline-probe", "paths": [source.relative_to(self.repo).as_posix()],
                   "dependencies": {}}
        plan = routing.plan(subject)
        spec = self.spec("interop", commit=head)
        preparation = self.preparation(commit=head)
        submission = self.save({"request": spec, "preparation": preparation})
        approval = {"subject": subject, "plan_sha256": canonical_digest(plan),
                    "test_id": "stored-attachment-d3d11", "request_sha256": canonical_digest(spec),
                    "preparation_sha256": canonical_digest(preparation), "attempt": 1,
                    "issued_at": "2000-01-01T00:00:00+00:00", "expires_at": "2999-01-01T00:00:00+00:00",
                    "author": "author", "reviewer": "reviewer", "review_sha256": canonical_digest({
                        "actor": "reviewer", "decision": "approved", "plan_sha256": canonical_digest(plan)}),
                    **self.admission_sources()}
        (authority / "policy.json").write_text(json.dumps({"base": base, "catalog_sha256": plan["catalog_sha256"]}))
        record = authority / "interop.json"
        env = {**os.environ, "LOCALAPPDATA": str(local)}

        def call(*args, code=0):
            result = subprocess.run([sys.executable, "-B", str(cli), *map(str, args)], env=env,
                                    check=False, capture_output=True, text=True, timeout=20)
            self.assertEqual(result.returncode, code, (result.stdout, result.stderr))
            return json.loads(result.stdout)

        pending = call("submit", submission)
        self.assertFalse(pending["ready"])
        self.assertFalse((authority.parent / "queue.json").exists())
        admit = ("admit", "interop", "--submission-sha256", pending["submission_sha256"])

        def trust(value=approval, checked_at=None):
            return ("--admission-sha256", canonical_digest(value), "--authority-checked-at",
                    checked_at or datetime.now(timezone.utc).isoformat())

        self.assertIn("authorization", call(*admit, *trust(), code=1)["error"])
        wrong = {**approval, "test_id": "head-contact"}
        record.write_text(json.dumps(wrong))
        self.assertIn("out-of-band pin", call(*admit, *trust(), code=1)["error"])
        self.assertIn("catalog test", call(*admit, *trust(wrong), code=1)["error"])
        wrong_source = {**approval, "review_source": {**approval["review_source"], "thread_id": "author"}}
        record.write_text(json.dumps(wrong_source))
        self.assertIn("exact reviewer", call(*admit, *trust(wrong_source), code=1)["error"])
        wrong_review = {**approval, "review_sha256": "f" * 64}
        record.write_text(json.dumps(wrong_review))
        self.assertIn("review projection", call(*admit, *trust(wrong_review), code=1)["error"])
        current = datetime.now(timezone.utc)
        newer_grant = {**approval, "issued_at": current.isoformat()}
        record.write_text(json.dumps(newer_grant))
        self.assertIn("predates the grant", call(*admit, *trust(newer_grant, (current - timedelta(seconds=30)).isoformat()),
                                                code=1)["error"])
        record.write_text(json.dumps(approval))
        self.assertIn("stale", call(*admit, *trust(checked_at="2000-01-01T00:00:00+00:00"), code=1)["error"])
        exclusions = policy / "trial_exclusions.json"
        original = exclusions.read_bytes()
        exclusions.write_bytes(original + b" ")
        self.assertIn("deployed policy differs", call(*admit, *trust(), code=1)["error"])
        exclusions.write_bytes(original)
        admission_check = trust()
        self.assertTrue(call(*admit, *admission_check)["created"])
        claim = ("claim", "--id", "interop", "--repo", self.repo, "--worker", "offline", "--jit-confirmed")
        self.assertIn("new original authority observation", call(*claim, *admission_check, code=1)["error"])
        record.write_text(json.dumps({**approval, "review_sha256": "f" * 64}))
        self.assertIn("out-of-band pin", call(*claim, *trust(), code=1)["error"])
        record.unlink()
        self.assertIn("authorization", call(*claim, *trust(), code=1)["error"])
        self.assertIsNone(call("list")["lease"])
        record.write_text(json.dumps(approval))
        leased = call(*claim, *trust())
        self.assertTrue(leased["claimed"])
        self.assertEqual(call("list")["lease"]["id"], "interop")
        receipt = self.save(self.passed())
        call("complete", "interop", "--token", leased["token"], "--result", receipt)
        self.assertFalse(call(*claim, *trust())["claimed"])
        self.assertIsNone(call("list")["lease"])
        self.assertIn("fresh reviewed ID", call("retry", "interop", "--reason", "offline control", code=1)["error"])

    def test_boot_release_admission_and_claim(self):
        policy = self.repo / "tools" / "pr_readiness"
        policy.mkdir(parents=True)
        for name in ("routing.py", "policy.py", "single_app.py", "catalog.json", "trial_exclusions.json"):
            shutil.copyfile(ROOT.parent / "pr_readiness" / name, policy / name)
        cli = self.repo / "tools" / "validation_queue" / CLI.name
        cli.parent.mkdir()
        shutil.copyfile(CLI, cli)
        shutil.copytree(ROOT / "publisher", cli.parent / "publisher",
                        ignore=shutil.ignore_patterns("__pycache__"))
        self.git("add", ".")
        self.commit()
        trunk = self.git("branch", "--show-current")
        self.git("checkout", "-qb", "fixture-review")
        runner = self.repo / "scripts" / "Invoke-IsolatedBootCheck.ps1"
        runner.parent.mkdir()
        runner.write_text("throw 'synthetic fixture must never execute'", encoding="ascii")
        self.git("add", ".")
        self.commit()
        unmerged = self.git("rev-parse", "HEAD")
        self.git("checkout", "-q", trunk)
        self.git("-c", "user.name=Queue Tests", "-c", "user.email=queue@example.invalid",
                 "merge", "--no-ff", "--no-gpg-sign", "-qm", "fixture merge", unmerged)
        head = self.git("rev-parse", "HEAD")
        self.commit()
        base = self.git("rev-parse", "HEAD")
        tree = self.git("rev-parse", f"{head}^{{tree}}")
        self.git("checkout", "-q", "--detach", head)
        identifier = f"isolated-boot-{head[:7]}"
        spec = self.spec(identifier, commit=head, kind="simulated", prerequisites=[
            {"type": "gate", "id": gate, "commit": head, "description": "fixture"}
            for gate in sorted(BOOT_RELEASE_GATES)])
        prep = self.preparation(["boot-fixture"], commit=head, owner="author", commands=[BOOT_RELEASE_COMMAND])
        catalog = canonical_digest(json.loads((policy / "catalog.json").read_bytes()))
        local = self.queue.parent / "boot-local"
        authority = local / "UGEVR" / "validation-queue" / "admission"
        authority.mkdir(parents=True)
        (authority / "policy.json").write_text(json.dumps({"base": base, "catalog_sha256": catalog}))
        record = authority / f"{identifier}.json"
        now = datetime.now(timezone.utc)
        approval = {"subject": {"scope": "isolated-boot-release", "head": head, "base": base, "tree": tree},
                    "test_id": "isolated-boot", "attempt": 1, "author": "author", "reviewer": "reviewer",
                    "dispatcher": "dispatcher", "validator": "validator",
                    "issued_at": (now - timedelta(minutes=1)).isoformat(),
                    "expires_at": (now + timedelta(minutes=4)).isoformat(), **self.admission_sources()}

        def bind(value, submitted_spec=spec, preparation=prep):
            req = canonical_digest(submitted_spec)
            pins = canonical_digest(preparation)
            plan = canonical_digest({"subject": value["subject"], "catalog_sha256": catalog,
                                     "test_id": "isolated-boot", "resource": "singleton",
                                     "command": BOOT_RELEASE_COMMAND, "request_sha256": req,
                                     "preparation_sha256": pins})
            return {**value, "request_sha256": req, "preparation_sha256": pins, "plan_sha256": plan,
                    "review_sha256": canonical_digest({"actor": "reviewer", "decision": "approved",
                                                       "plan_sha256": plan})}

        def call(*args, code=0):
            result = subprocess.run([sys.executable, "-B", str(cli), *map(str, args)],
                                    env={**os.environ, "LOCALAPPDATA": str(local)}, capture_output=True,
                                    text=True, timeout=20)
            self.assertEqual(result.returncode, code, (result.stdout, result.stderr))
            return json.loads(result.stdout)

        pending = call("submit", self.save({"request": spec, "preparation": prep}))
        admit = ("admit", identifier, "--submission-sha256", pending["submission_sha256"])

        def trust(value, at=None):
            return ("--admission-sha256", canonical_digest(value), "--authority-checked-at",
                    at or datetime.now(timezone.utc).isoformat())

        approval = bind(approval)
        catalog_object = json.loads((policy / "catalog.json").read_bytes())
        deployment = {"base": base, "catalog_sha256": catalog}
        wrong_prep = {**prep, "commands": [BOOT_RELEASE_COMMAND + " -extra"]}
        with self.assertRaisesRegex(ValueError, "fixed boot scope"):
            verify_boot_release(bind(approval, preparation=wrong_prep), spec, wrong_prep,
                                deployment, catalog_object, Mock())
        with self.assertRaisesRegex(ValueError, "exact merge tree"):
            verify_boot_release(approval, spec, prep, deployment, catalog_object, Mock(return_value=b""))
        self.assertIn("authorization", call(*admit, *trust(approval), code=1)["error"])
        for changed, expected in (
            ({"subject": {**approval["subject"], "tree": "a" * 40}}, "exact merge tree"),
            ({"dispatcher": "author"}, "distinct author"),
            ({"validator": "reviewer"}, "distinct author"),
            ({"test_id": "firewatch-mono-calibration"}, "exact simulated boot"),
            ({"attempt": 2}, "one fresh attempt"),
            ({"approval_source": approval["review_source"]}, "distinct original sources"),
            ({"expires_at": now.isoformat()}, "not current"),
        ):
            with self.subTest(changed=changed):
                wrong = bind({**approval, **changed})
                record.write_text(json.dumps(wrong), encoding="utf-8")
                self.assertIn(expected, call(*admit, *trust(wrong), code=1)["error"])
        wrong = bind(approval, preparation={**prep, "commands": [BOOT_RELEASE_COMMAND + " -extra"]})
        record.write_text(json.dumps(wrong), encoding="utf-8")
        self.assertIn("preparation differs", call(*admit, *trust(wrong), code=1)["error"])
        record.write_text(json.dumps(approval), encoding="utf-8")
        original_cli = cli.read_bytes()
        cli.write_bytes(original_cli + b"\n# changed protected fixture\n")
        self.assertIn("deployed policy differs", call(*admit, *trust(approval), code=1)["error"])
        cli.write_bytes(original_cli)
        self.assertIn("not ready", call(*admit, *trust(approval), code=1)["error"])
        for gate in BOOT_RELEASE_GATES:
            call("verify-gate", gate, "--commit", head, "--evidence", self.evidence)
        admission_check = trust(approval)
        self.assertTrue(call(*admit, *admission_check)["created"])
        claim = ("claim", "--id", identifier, "--repo", self.repo, "--jit-confirmed")
        self.assertIn("assigned validator", call(*claim, "--worker", "other", *trust(approval), code=1)["error"])
        claim += ("--worker", "validator")
        self.assertIn("new original authority observation", call(*claim, *admission_check, code=1)["error"])
        record.unlink()
        self.assertIn("authorization", call(*claim, *trust(approval), code=1)["error"])
        self.assertIsNone(call("list")["lease"])
        record.write_text(json.dumps(approval), encoding="utf-8")
        call("revoke-gate", "steamvr-hold-release", "--commit", head, "--reason", "offline revocation")
        self.assertFalse(call(*claim, *trust(approval))["claimed"])
        self.assertIsNone(call("list")["lease"])
        call("verify-gate", "steamvr-hold-release", "--commit", head, "--evidence", self.evidence)
        self.evidence.write_text("changed staged input", encoding="utf-8")
        changed_input = call(*claim, *trust(approval))
        self.assertFalse(changed_input["claimed"])
        self.assertEqual(changed_input["block_reasons"][0]["code"], "preparation_input_changed")
        self.evidence.write_text("{}", encoding="utf-8")
        # A foreign lease must block before authority can reserve this attempt.
        registry = authority.parent / "queue.json"
        state = json.loads(registry.read_bytes())
        occupied = {**state, "lease": {"id": "other-job", "worker": "other-validator", "token": "fixture",
                                       "claimed_at": now.isoformat(), "repository": {}, "attempt": 1}}
        registry.write_text(json.dumps(occupied), encoding="utf-8")
        busy = call(*claim, *trust(approval))
        self.assertFalse(busy["claimed"])
        self.assertIn("runtime_leased", [reason["code"] for reason in busy["block_reasons"]])
        self.assertEqual(json.loads(registry.read_bytes())["lease"], occupied["lease"])
        registry.write_text(json.dumps(state), encoding="utf-8")
        leased = call(*claim, *trust(approval))
        self.assertTrue(leased["claimed"])
        self.assertFalse(call(*claim, *trust(approval))["claimed"])
        self.assertEqual(call("list")["lease"]["attempt"], 1)
        call("complete", identifier, "--token", leased["token"], "--result", self.save(self.passed()))
        self.assertFalse(call(*claim, *trust(approval))["claimed"])
        self.assertIsNone(call("list")["lease"])
        self.assertIn("fresh reviewed ID", call("retry", identifier, "--reason", "offline", code=1)["error"])

    def test_preparation_expiry_and_commit_are_bound(self):
        self.enqueue("pinned")
        wrong = self.preparation(commit="0" * 40)
        self.cli("record-preparation", "pinned", self.save(wrong), code=1)
        expired = self.preparation(expires_at="2000-01-01T00:00:00+00:00")
        self.cli("record-preparation", "pinned", self.save(expired), code=1)
        fresh = self.preparation(expires_at="2999-01-01T00:00:00+00:00")
        self.cli("record-preparation", "pinned", self.save(fresh))
        registry = json.loads(self.queue.read_text())
        registry["preparations"]["pinned"]["expires_at"] = expired["expires_at"]
        self.queue.write_text(json.dumps(registry))
        self.assertEqual(self.cli("readiness")["preparing"][0]["block_reasons"],
                         [{"code": "preparation_expired"}])
        self.assertIsNone(self.cli("next")["item"])
        self.assertEqual(self.claim("pinned")["block_reasons"], [{"code": "preparation_expired"}])

    def test_historical_and_blocked_seeds(self):
        self.cli("init")
        self.cli("init")
        seed = ROOT / "seeds" / "hosted-il2cpp-history.json"
        recorded = self.cli("import-history", seed)
        self.assertTrue(recorded["created"])
        self.assertEqual(recorded["item"]["attempts"], [])
        self.assertEqual(recorded["item"]["result"]["source"], "historical_import")
        self.assertFalse(self.cli("import-history", seed)["created"])
        legacy = json.loads(seed.read_text())
        legacy.pop("outcome")
        self.assertFalse(self.cli("import-history", self.save(legacy))["created"])
        item = self.cli("enqueue", ROOT / "seeds" / "d3d12-v5-blocked.json")["item"]
        self.assertEqual([reason["code"] for reason in item["block_reasons"]],
                         ["gate_unverified", "gate_unverified"])
        self.assertIsNone(self.cli("next")["item"])
        self.cli("retire", item["request"]["id"], "--reason", "Review moved to a new SHA")
        self.assertEqual(self.cli("inspect", item["request"]["id"])["item"]["status"], "retired")

    def test_failed_history_persists_and_never_unlocks_dependents(self):
        seed = ROOT / "seeds" / "d3d12-v5-failed-history.json"
        archived = self.cli("import-history", seed)["item"]
        spec = archived["request"]
        self.assertEqual(archived["status"], "failed")
        self.assertEqual(archived["attempts"], [])
        self.assertIn("Zero submissions", archived["result"]["summary"])
        self.assertFalse(self.cli("import-history", seed)["created"])
        self.cli("retry", spec["id"], "--reason", "new trial", code=1)
        prerequisite = {"type": "request", "id": spec["id"], "commit": spec["commit"],
                        "description": "requires a passing player run"}
        dependent = self.enqueue("dependent", prerequisites=[prerequisite])["item"]
        self.assertEqual(dependent["block_reasons"][0]["code"], "dependency_not_passed")
        self.assertIsNone(self.cli("next")["item"])
        self.assertEqual(self.cli("inspect", spec["id"])["item"], archived)
        missing_outcome = {"request": self.spec("unknown-history"), "result": self.passed()}
        self.cli("import-history", self.save(missing_outcome), code=1)

    def test_priority_identity_and_exact_prerequisites(self):
        gate = {"type": "gate", "id": "review", "commit": self.head, "description": "SHA review"}
        self.enqueue("first")
        self.enqueue("second")
        self.enqueue("gated", prerequisites=[gate], priority=20)
        self.assertFalse(self.enqueue("first")["created"])
        self.cli("enqueue", self.save(self.spec("first", priority=2)), code=1)
        self.cli("enqueue", self.save(self.spec("short", commit="1234567")), code=1)
        self.assertEqual(self.cli("next")["item"]["request"]["id"], "first")
        self.cli("verify-gate", "review", "--commit", "a" * 40, "--evidence", self.evidence)
        self.assertEqual(self.cli("next")["item"]["request"]["id"], "first")
        self.cli("verify-gate", "review", "--commit", self.head, "--evidence", self.evidence)
        self.assertEqual(self.cli("next")["item"]["request"]["id"], "gated")
        dependent = {**gate, "type": "request", "id": "gated"}
        self.enqueue("dependent", prerequisites=[dependent], priority=30)
        claim = self.claim("gated")
        self.cli("revoke-gate", "review", "--commit", self.head, "--reason", "Approval revoked")
        receipt = self.save(self.passed())
        self.cli("complete", "gated", "--token", claim["token"], "--result", receipt, code=1)
        self.cli("verify-gate", "review", "--commit", self.head, "--evidence", self.evidence)
        self.cli("complete", "gated", "--token", claim["token"], "--result", receipt)
        self.assertEqual(self.cli("next")["item"]["request"]["id"], "dependent")

    def test_concurrent_workers_and_interrupted_recovery(self):
        self.enqueue("alpha")
        self.enqueue("beta")
        workers = [self.launch("claim", "--repo", self.repo, "--worker", name)
                   for name in ("one", "two")]
        results = [self.collect(process, 0) for process in workers]
        self.assertEqual(sum(entry["claimed"] for entry in results), 1)
        active = self.cli("list")["lease"]
        self.assertNotIn("token", active)
        self.assertEqual(active["id"], "alpha")
        receipt = self.save(self.passed())
        self.cli("fail", "alpha", "--token", "wrong", "--result", receipt, code=1)
        self.cli("recover", "alpha", "--attempt", 1, "--reason", "worker crash", code=1)
        self.cli("recover", "alpha", "--attempt", 1, "--reason", "worker crash", "--cleanup-confirmed")
        self.assertEqual(self.cli("next")["item"]["request"]["id"], "beta")
        self.cli("retry", "alpha", "--reason", "Coordinator approved another attempt")
        new = self.claim("alpha")
        self.cli("recover", "alpha", "--attempt", 1, "--reason", "stale", "--cleanup-confirmed", code=1)
        entry = self.cli("fail", "alpha", "--token", new["token"], "--result", receipt)["item"]
        self.assertEqual([attempt["status"] for attempt in entry["attempts"]],
                         ["interrupted", "failed"])

    def test_parallel_enqueues_do_not_drop_records(self):
        payloads = []
        for i in range(8):
            identifier = f"job-{i}"
            payload = self.payload.with_name(f"{identifier}.json")
            payload.write_text(json.dumps(self.spec(identifier)), encoding="utf-8")
            payloads.append(payload)
        writers = [self.launch("enqueue", payload) for payload in payloads]
        for process in writers:
            self.assertTrue(self.collect(process, 0)["created"])
        self.assertEqual(len(json.loads(self.queue.read_text())["requests"]), len(payloads))

    def test_stale_checkout_and_physical_deferral(self):
        self.enqueue("physical", kind="physical", priority=900)
        self.enqueue("pending")
        self.enqueue("running", priority=2)
        self.assertFalse(self.claim("physical")["claimed"])
        running = self.claim("running")
        self.commit()
        receipt = self.save(self.passed())
        self.cli("complete", "running", "--token", running["token"], "--result", receipt, code=1)
        self.cli("fail", "running", "--token", running["token"], "--result", receipt)
        stale = self.claim("pending")
        self.assertFalse(stale["claimed"])
        self.assertEqual(stale["block_reasons"][0]["code"], "stale_commit")

    def gameplay_fixture(self, identifier):
        gate = {"type": "gate", "id": "save-isolation", "commit": self.head, "description": "Isolated saves"}
        spec = self.spec(identifier, kind="gameplay", prerequisites=[gate])
        request_file = self.payload.with_name(f"{identifier}-request.json")
        request_file.write_text(json.dumps(spec), encoding="utf-8")
        matrix = self.payload.with_name(f"{identifier}-matrix.json")
        profiles = {}
        for pid, name in enumerate(("quest3", "quest2", "quest3s", "index", "frame"), start=9208):
            receipt = self.evidence.with_name(f"{identifier}-{name}.json")
            run = "smoke-" + hashlib.sha256(f"{identifier}-{name}".encode()).hexdigest()[:32]
            binding = self.simulator_fixture(run, name, pid)
            self.write_gameplay_replay(receipt, binding)
            profiles[name] = {"run_id": run, "status": "passed", "save_isolation_verified": True,
                              "replay_receipt": str(receipt),
                              "driver_isolation": binding}
        matrix.write_text(json.dumps({"scope": "simulated_gameplay_matrix", "replayPassed": True,
                                      "runs": {name: entry["run_id"] for name, entry in profiles.items()},
                                      "saveIsolationVerified": dict.fromkeys(profiles, True)}),
                          encoding="utf-8")
        return spec, request_file, matrix, {**self.passed(), "profiles": profiles}

    def write_gameplay_replay(self, path, binding):
        path.write_text(json.dumps({"replayPassed": True, "saveIsolationVerified": True,
                                    "driverIsolation": binding}), encoding="utf-8")

    def simulator_fixture(self, run, profile, pid):
        session_id = "openvr-" + hashlib.sha256(run.encode()).hexdigest()[:32]
        session = self.payload.parent / session_id
        config = session / "config"
        config.mkdir(parents=True)
        log = session / "logs" / "vrserver.txt"
        log.parent.mkdir()
        runtime = r"C:\SteamVR"
        driver = r"C:\fixture\driver\bin\win64\driver_unityvrtest.dll"
        prefix = "Fri Dec 18 2026 22:09:47.967 [Info] - "
        records = [
            f"vrserver 2.19.7 startup with PID={pid}, config={config}, runtime={runtime}, arch=win64",
            "Driver 'unityvrtest' started activation of tracked device with serial number "
            "'unityvr-diagnostic-simulated-hmd-001'",
            f"Loaded server driver unityvrtest (IServerTrackedDeviceProvider_004) from {driver}",
            "Active HMD set to unityvrtest.unityvr-diagnostic-simulated-hmd-001",
            "[vrserver] Graceful exit",
        ]
        log.write_text("".join(prefix + line + "\n" for line in records), encoding="utf-8")
        binding = {"run_id": run, "profile": profile, "session": session_id, "server_pid": pid,
                   "config": str(config), "runtime": runtime, "driver": driver, "server_log": str(log),
                   "server_log_sha256": hashlib.sha256(log.read_bytes()).hexdigest()}
        run_dir = self.smoke_root / run
        for name in ("report.json", "session/receipt.yaml", "session/injector-status.yaml", "session/stop.txt",
                     "start.log", "shutdown.json", "driver-admission.json", "steamvr-inventory.json"):
            receipt = run_dir / name
            receipt.parent.mkdir(parents=True, exist_ok=True)
            receipt.write_text("{}", encoding="utf-8")
        (run_dir / "driver-check.json").write_text(json.dumps({profile: binding}), encoding="utf-8")
        for name in ("openvrpaths.vrpath", "bootstrap-settings.json"):
            (session / name).write_text("{}", encoding="utf-8")
        return binding

    @WINDOWS_AUDIT
    def test_gameplay_requires_digest_bound_coordinator_attestation(self):
        self.cli("enqueue", self.save(self.spec("gameplay", kind="gameplay")), code=1)
        _, request_file, matrix, payload = self.gameplay_fixture("gameplay")
        self.cli("enqueue", request_file)
        self.cli("verify-gate", "save-isolation", "--commit", self.head, "--evidence", self.evidence)
        token = self.claim("gameplay")["token"]
        complete = ("complete", "gameplay", "--token", token, "--result", self.payload)
        attest = ("attest-gameplay", request_file, "--result", self.payload, "--matrix", matrix, "--attempt", 1)
        self.save(payload)
        self.cli(*complete, code=1)
        profiles = payload["profiles"]
        index = Path(profiles["index"]["replay_receipt"])
        frame = Path(profiles["frame"]["replay_receipt"])
        original = index.read_bytes()
        index.write_bytes(b"")
        self.cli(*attest, code=1)
        index.write_bytes(frame.read_bytes())
        self.cli(*attest, code=1)
        index.write_bytes(original)
        profiles["index"]["save_isolation_verified"] = False
        self.save(payload)
        self.cli(*attest, code=1)
        profiles["index"]["save_isolation_verified"] = True
        run_id = profiles["index"]["run_id"]
        profiles["index"]["run_id"] = "unrelated-run"
        self.save(payload)
        self.cli(*attest, code=1)
        profiles["index"]["run_id"] = run_id
        binding = profiles["index"].pop("driver_isolation")
        self.cli("attest-gameplay", request_file, "--result", self.save(payload), "--matrix", matrix,
                 "--attempt", 1, code=1)
        profiles["index"]["driver_isolation"] = {**binding, "session": "openvr-" + "0" * 32}
        self.write_gameplay_replay(index, profiles["index"]["driver_isolation"])
        self.save(payload)
        self.cli(*attest, code=1)
        profiles["index"]["driver_isolation"] = binding
        log = Path(binding["server_log"])
        original_log = log.read_bytes()
        original_sha = binding["server_log_sha256"]
        lines = original_log.splitlines(keepends=True)
        log.write_bytes(b"".join(lines[:3] + [lines[2].replace(b"unityvrtest", b"SlimeVR")] + lines[3:]))
        binding["server_log_sha256"] = hashlib.sha256(log.read_bytes()).hexdigest()
        self.write_gameplay_replay(index, binding)
        self.save(payload)
        refused = self.cli(*attest, code=1)
        self.assertIn("independent smoke inventory does not match", refused["error"])
        log.write_bytes(original_log)
        binding["server_log_sha256"] = original_sha
        index.write_bytes(original)
        self.save(payload)
        self.assertTrue(self.cli(*attest)["created"])
        self.assertFalse(self.cli(*attest)["created"])
        index.write_bytes(original + b" ")
        self.cli(*complete, code=1)
        index.write_bytes(original)
        matrix_bytes = matrix.read_bytes()
        matrix.write_bytes(matrix_bytes + b" ")
        self.cli(*complete, code=1)
        matrix.write_bytes(matrix_bytes)
        log.write_bytes(original_log + b"changed")
        self.cli(*complete, code=1)
        log.write_bytes(original_log)
        shutdown = self.smoke_root / run_id / "shutdown.json"
        shutdown.write_text('{"changed": true}', encoding="utf-8")
        self.cli(*complete, code=1)
        shutdown.write_text("{}", encoding="utf-8")
        item = self.cli(*complete)["item"]
        self.assertEqual(item["status"], "passed")
        self.assertEqual(item["result"]["gameplay_proof"]["request"]["commit"], self.head)
        other_request = request_file.with_name("other-sha.json")
        different_spec = json.loads(request_file.read_text())
        different_spec["commit"] = "a" * 40
        different_spec["id"] = "other-sha"
        other_request.write_text(json.dumps(different_spec), encoding="utf-8")
        self.cli("attest-gameplay", other_request, "--result", self.payload, "--matrix", matrix,
                 "--historical", code=1)

    @WINDOWS_AUDIT
    def test_retry_requires_new_gameplay_runs_and_current_attempt(self):
        _, request_file, matrix, payload = self.gameplay_fixture("retry-gameplay")
        self.cli("enqueue", request_file)
        self.cli("verify-gate", "save-isolation", "--commit", self.head, "--evidence", self.evidence)
        attest = ("attest-gameplay", request_file, "--result", self.save(payload), "--matrix", matrix)
        self.cli(*attest, "--attempt", 1, code=1)
        self.claim("retry-gameplay")
        self.cli(*attest, "--attempt", 1)
        self.cli("recover", "retry-gameplay", "--attempt", 1, "--reason", "worker stopped",
                 "--cleanup-confirmed")
        self.cli("retry", "retry-gameplay", "--reason", "fresh matrix authorized")
        token = self.claim("retry-gameplay")["token"]
        complete = ("complete", "retry-gameplay", "--token", token, "--result", self.payload)
        self.cli(*complete, code=1)
        self.cli(*attest, "--attempt", 1, code=1)
        self.cli(*attest, "--attempt", 2, code=1)
        self.assertEqual(self.cli("list")["lease"]["attempt"], 2)
        _, _, fresh_matrix, fresh_payload = self.gameplay_fixture("fresh")
        self.cli("attest-gameplay", request_file, "--result", self.save(fresh_payload),
                 "--matrix", fresh_matrix, "--attempt", 2)
        item = self.cli(*complete)["item"]
        self.assertEqual(item["result"]["gameplay_proof"]["scope"], {"source": "claim", "attempt": 2})
        self.assertEqual([attempt["status"] for attempt in item["attempts"]], ["interrupted", "passed"])

    @WINDOWS_AUDIT
    def test_historical_attestation_cannot_authorize_live_claim(self):
        _, request_file, matrix, payload = self.gameplay_fixture("preapproved")
        attest = ("attest-gameplay", request_file, "--result", self.save(payload), "--matrix", matrix)
        self.cli(*attest, "--historical")
        self.cli("enqueue", request_file)
        self.cli("verify-gate", "save-isolation", "--commit", self.head, "--evidence", self.evidence)
        token = self.claim("preapproved")["token"]
        self.cli("complete", "preapproved", "--token", token, "--result", self.payload, code=1)
        self.cli(*attest, "--attempt", 1, code=1)
        self.assertEqual(self.cli("list")["lease"]["id"], "preapproved")

    @WINDOWS_AUDIT
    def test_historical_gameplay_requires_same_proof(self):
        spec, request_file, matrix, payload = self.gameplay_fixture("archived-gameplay")
        history = {"request": spec, "outcome": "passed", "result": payload}
        self.cli("import-history", self.save(history), code=1)
        self.cli("attest-gameplay", request_file, "--result", self.save(payload), "--matrix", matrix,
                 "--historical")
        other_commit = "a" * 40
        wrong_spec = {**spec, "commit": other_commit,
                      "prerequisites": [{**gate, "commit": other_commit} for gate in spec["prerequisites"]]}
        self.cli("import-history", self.save({**history, "request": wrong_spec}), code=1)
        item = self.cli("import-history", self.save(history))["item"]
        self.assertEqual(item["status"], "passed")
        self.assertEqual(item["attempts"], [])
        self.assertEqual(item["result"]["gameplay_proof"]["request"], spec)
        dep = {"type": "request", "id": spec["id"], "commit": self.head, "description": "Isolated gameplay"}
        self.assertTrue(self.enqueue("dependent", prerequisites=[dep])["item"]["ready"])
        Path(payload["profiles"]["frame"]["driver_isolation"]["server_log"]).unlink()
        self.assertFalse(self.cli("inspect", "dependent")["item"]["ready"])

    @WINDOWS_AUDIT
    def test_distinct_clean_server_from_another_run_cannot_be_relabelled(self):
        spec, request_file, matrix, payload = self.gameplay_fixture("original")
        _, _, _, unrelated = self.gameplay_fixture("unrelated")
        profile = payload["profiles"]["index"]
        binding = {**unrelated["profiles"]["index"]["driver_isolation"], "run_id": profile["run_id"]}
        profile["driver_isolation"] = binding
        self.write_gameplay_replay(Path(profile["replay_receipt"]), binding)
        response = self.cli("attest-gameplay", request_file, "--result", self.save(payload), "--matrix", matrix,
                            "--historical", code=1)
        self.assertIn("independent smoke inventory does not match", response["error"])
        history = {"request": spec, "outcome": "passed", "result": payload}
        self.cli("import-history", self.save(history), code=1)

    def test_legacy_gameplay_pass_cannot_unlock_dependencies(self):
        gate = {"type": "gate", "id": "save-isolation", "commit": self.head, "description": "Isolated saves"}
        self.enqueue("legacy-gameplay", kind="gameplay", prerequisites=[gate])
        state = json.loads(self.queue.read_text())
        row = state["requests"]["legacy-gameplay"]
        row.update(status="passed", result={"gameplay_proof": {"scope": {"source": "historical_import"}}})
        self.queue.write_text(json.dumps(state))
        dep = {"type": "request", "id": "legacy-gameplay", "commit": self.head, "description": "Isolated gameplay"}
        self.assertFalse(self.enqueue("dependent", prerequisites=[dep])["item"]["ready"])


if __name__ == "__main__":
    unittest.main()
