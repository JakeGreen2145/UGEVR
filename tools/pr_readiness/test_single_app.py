"""Synthetic authenticated observations only. No live decisions, tokens or API calls."""
from copy import deepcopy
from dataclasses import asdict, replace
import hashlib
import json
import unittest

from tools.validation_queue.publisher import digest
from . import policy, single_app as app


def encode(value):
    return json.dumps(value, sort_keys=True, separators=(",", ":")).encode("ascii")


def fixture(trial=True, runtime=False, *, overrides=None, artifact=None, nested=None):
    subject = (policy.Subject(288, app.TRIAL_HEAD, app.TRIAL_BASE, {}) if trial else
               policy.Subject(300, "a"*40, "b"*40, {"gate": "c"*40}))
    subject = replace(subject, **(overrides or {}))
    observed = dict(owner="JakeGreen2145", owner_id=35708120, repo=policy.REPO,
                    repository_id=1417766717, head_repository_id=1417766717,
                    app_id=6294629, client_id="Iv23liAYPoChhSonbv8J", installation_id=194743160,
                    bot="ugevr-reviewer[bot]", bot_id=370965156, app_permissions=dict(app.GRANTS),
                    installation_permissions=dict(app.GRANTS), repository_ids=[1417766717],
                    pr=subject.pr, head=subject.head, base=subject.base,
                    base_ref="main", state="open", draft=False)
    if trial:
        observed.update(base_ref="coordinate/review-trial-base", head_ref="trial/app-review-canary",
                        added=[app.TRIAL_PATH], auto_merge=False)
    else:
        observed.update(head_ref="worker/product")
    grants = {op: dict(issuance_id=i, repository_ids=[1417766717],
                       permissions={"metadata": "read", perm if trial else "checks": "write"})
              for i, (op, (_, _, perm)) in enumerate(app.OPERATIONS.items(), 1)}
    paths = [app.TRIAL_PATH] if trial else ["src/A.cs" if runtime else "docs/other.md"]
    roles = dict(app.TRIAL_ROLES) if trial else dict(author="alice", reviewer="bob", validator="eve")
    evidence = [artifact or (app.TRIAL_FILE if trial else "e"*64)]
    scope = "controlled" if runtime else "portable"
    desktop, trusted = None, {}
    if runtime:
        receipt = dict(**asdict(subject), version=1, kind="desktop", scope=scope,
                       request_sha256="d"*64, attempt=1, evidence_sha256=[nested or "f"*64],
                       cleanup=True, profiles=[], verdict="passed", app_id=6294629,
                       installation_id=194743160, repository_id=1417766717)
        desktop = policy.Proof(subject.base, "d"*64, 1, scope, receipt)
        trusted[digest(receipt)] = app.IDENTITY
        evidence.append(digest(receipt))
    current = dict(**asdict(subject), scope=scope, evidence_sha256=sorted(evidence))
    decisions, pins = {}, {}
    for op, (role, verdict, _) in app.OPERATIONS.items():
        record = dict(version=1, operation=op, actor=roles[role], decision=verdict,
                      assignment=roles, binding=current, issued_at=100, expires_at=1000)
        decisions[op], pins[op] = encode(record), digest(record)
    return dict(subject=subject, paths=paths, enabled=True, trial=trial, observed=observed,
                head_ref=observed["head_ref"],
                grants=grants, assignment=roles, decisions=decisions, pins=pins, scope=scope,
                results={"exact_file": True} if trial else dict.fromkeys(policy.plan(paths)[1], True),
                portable_sha256=evidence[0], desktop=desktop, trusted=trusted, revoked=set(),
                checked_at=120, now=150)


class SingleApp(unittest.TestCase):
    def blocked(self, kwargs):
        self.assertFalse(app.evaluate(**kwargs)["ready"])

    def test_trial_identifiers_block_individually_after_full_reprojection(self):
        # Every fixture rebuilds both decisions, issuer observations and pins.
        # Only one field at a time comes from a trial. All paths and refs are ordinary.
        self.assertTrue(app.evaluate(**fixture(False))["ready"])
        for pr in (288, 299, 306):
            with self.subTest(pr=pr):
                self.blocked(fixture(False, overrides=dict(pr=pr)))
        for head in ("c5942118a8d1641d68d4958a0de84795f9ea84f8",
                     "f72aa4324dfca0ca92d3cfead9233dcbbf2fd317",
                     "6c007709b29cc64b5b84dfad1b720a7bf4fc5f1f",
                     "4330f95469209c092518945518ba5c06d79a99db"):
            with self.subTest(head=head):
                self.blocked(fixture(False, overrides=dict(head=head)))
                self.blocked(fixture(False, overrides=dict(base=head)))
                self.blocked(fixture(False, overrides=dict(dependencies={"gate": head})))
        for value in ("7e621a40c91c89c4c3542414967e979dcb00b34307c2e8f1bb84929072d41508",
                      "a10274d0104eee72ea0725402ca7c5ad3345514d49c6bbf04dd0dfcc1503bfa4",
                      "dfbdb77d1bdaaf524f978aff817d46597a8d1ce17b86d52d3dccf437d688ecca",
                      "378742827f695f3a7d3f210e18e82325abd6ef111e1194b98cbcd328a46d3409",
                      "1e1948f76aaac58c40f6ba9a496069297de76b070ddc535de2deac1ddc71e002",
                      "da0952f413c8805914cff625b619506afde56f46277bae0c7601b63e41fa5969",
                      "7eb5b0f5a93b7610acb234ad738e19a571d51cc566720bce74bb212bd7b7623f"):
            with self.subTest(value=value):
                self.blocked(fixture(False, artifact=value))
                self.blocked(fixture(False, True, nested=value))

    def test_production_requires_exact_ordinary_branch_and_no_trial_files(self):
        args = fixture(False)
        self.blocked(dict(args, head_ref=None))
        self.blocked(dict(args, head_ref="worker/other"))
        del args["observed"]["head_ref"]
        self.blocked(args)
        for branch in ("trial/app-review-canary", "trial/app-gate-v2", "trial/two-check-proof-v1",
                       "TRIAL/future", "coordinate/review-trial-base", "refs/heads/trial/test",
                       "main", "", "worker//other", "worker/../test", "worker/test.lock"):
            args = fixture(False)
            args["observed"]["head_ref"] = args["head_ref"] = branch
            self.blocked(args)
        args = fixture(False)
        for path in ("docs/agents/review-trial.md", "docs/agents/review-trial-two-check.md",
                     "docs/agents/Review-Trial-next.md"):
            self.blocked(dict(args, paths=[path]))
        self.blocked(dict(args, results={"exact_file": True}))
        self.blocked(dict(args, results=dict(args["results"], exact_file=True)))
        self.blocked(dict(args, observed=dict(args["observed"], base_ref="coordinate/review-trial-base")))

    def test_trial_and_production_isolation(self):
        trial = fixture()
        self.assertTrue(app.evaluate(**trial)["ready"])
        self.assertEqual(app.evaluate(**trial)["required_checks"], {})
        for change in (dict(enabled=False), dict(enabled=1), dict(trial=False), dict(results={}),
                       dict(paths=["docs/other.md"]), dict(portable_sha256="a"*64),
                       dict(assignment=dict(trial["assignment"], author="other")),
                       dict(subject=replace(trial["subject"], pr=289)), dict(pins={}), dict(decisions={})):
            self.blocked({**trial, **change})
        prod = fixture(False)
        report = app.evaluate(**prod)
        self.assertTrue(report["ready"])
        self.assertEqual(report["required_checks"], {"review": "UGEVR / independent review",
                                                    "check": "UGEVR / validation"})
        self.blocked({**prod, "results": {}})
        self.blocked({**prod, "paths": ["unknown/x"]})

    def test_issuer_fork_permissions_and_separation(self):
        for key, bad in dict(owner="another", owner_id=1, repo="other/UGEVR", repository_id=2,
                             head_repository_id=9, app_id=8, bot_id=9, bot="another", client_id="x",
                             installation_id=9, app_permissions={**app.GRANTS, "contents": "write"},
                             installation_permissions={}, repository_ids=[app.REPOSITORY, 1],
                             pr=1, head="a"*40, base="b"*40, base_ref="main", head_ref="other",
                             state="closed", draft=0, auto_merge=True, added=[]).items():
            with self.subTest(key=key):
                args = fixture()
                args["observed"][key] = bad
                self.blocked(args)
        for change in (dict(permissions=app.GRANTS), dict(issuance_id=1),
                       dict(repository_ids=[1]), dict(extra=True)):
            args = fixture()
            args["grants"]["check"].update(change)
            self.blocked(args)

    def test_even_repinned_decisions_must_match(self):
        args = fixture(False)
        for op in ("review", "check"):
            record = json.loads(args["decisions"][op])
            for change in (dict(actor="alice"), dict(actor="other"), dict(version=True),
                           dict(decision="skipped"), dict(extra=True), dict(issued_at=151),
                           dict(expires_at=150), dict(expires_at=1001), dict(issued_at=True),
                           dict(operation="merge"), dict(assignment=dict(args["assignment"], author="x"))):
                self.reject_repinned(args, op, encode({**record, **change}))
            for key, value in dict(repo="fork/UGEVR", pr=True, head="f"*40, base="c"*40,
                                   dependencies={}, scope="gameplay", evidence_sha256=[]).items():
                self.reject_repinned(args, op, encode(dict(record, binding={**record["binding"], key: value})))
            raw = args["decisions"][op]
            for bad in (b'{"version":1,' + raw[1:], raw+b" ", b"\xff", b"[]"*33000, b"null"):
                self.reject_repinned(args, op, bad)

    def reject_repinned(self, args, op, raw):
        changed = deepcopy(args)
        changed["decisions"][op] = raw
        changed["pins"][op] = hashlib.sha256(raw).hexdigest()
        self.blocked(changed)

    def test_aliases_and_self_approval_even_with_matching_records(self):
        for role, actor in (("reviewer", "alice"), ("validator", "alice"), ("validator", "bob"),
                            ("reviewer", "370965156"), ("reviewer", "jakegreen2145"),
                            ("validator", "Bob"), ("author", "6294629")):
            args = fixture(False)
            args["assignment"][role] = actor
            for op, (assigned, _, _) in app.OPERATIONS.items():
                data = json.loads(args["decisions"][op])
                data.update(assignment=args["assignment"], actor=args["assignment"][assigned])
                args["decisions"][op], args["pins"][op] = encode(data), digest(data)
            self.blocked(args)

    def test_revocations_and_staleness(self):
        args = fixture()
        for item in (*args["pins"].values(), digest(args["assignment"]), app.TRIAL_FILE, "bad"):
            self.blocked({**args, "revoked": {item}})
        for change in (dict(checked_at=89), dict(checked_at=151), dict(checked_at=True),
                       dict(now=1000, checked_at=1000), dict(revoked=None), dict(pins={"review": "a"*64})):
            self.blocked({**args, **change})

    def test_two_production_check_readbacks_require_current_decisions(self):
        args = fixture(False, True)
        checks = {op: dict(name=name, app_id=6294629, installation_id=194743160,
                           repository_id=1417766717, head_sha=args["subject"].head,
                           status="completed", conclusion="success", external_id=args["pins"][op])
                  for op, name in app.REQUIRED_CHECKS.items()}
        self.assertTrue(app.matches_required_checks(checks, **args))
        self.assertFalse(app.matches_required_checks(checks, **fixture()))
        self.assertFalse(app.matches_required_checks({"review": checks["review"]}, **args))
        for key, bad in dict(name="UGEVR readiness", app_id=1, installation_id=2,
                             repository_id=3, head_sha="d"*40, status="queued",
                             conclusion="skipped", external_id=args["pins"]["review"]).items():
            changed = deepcopy(checks)
            changed["check"][key] = bad
            self.assertFalse(app.matches_required_checks(changed, **args))
        args["revoked"].add(args["pins"]["review"])
        self.assertFalse(app.matches_required_checks(checks, **args))

    def test_runtime_rechecks_queue_and_rejects_receipt_only_bypass(self):
        args = fixture(False, True)
        self.assertTrue(app.evaluate(**args)["ready"])
        desktop = args["desktop"]
        for change in (dict(desktop=None), dict(desktop=replace(desktop, base="d"*40)),
                       dict(revoked={"f"*64}), dict(revoked=set(args["trusted"])),
                       dict(trusted={}), dict(scope="simulated"),
                       dict(subject=replace(args["subject"], dependencies={}))):
            self.blocked({**args, **change})
        legacy = policy.evaluate(args["subject"], args["paths"], args["results"], {"desktop": desktop},
                                 trusted=args["trusted"], revoked=set())
        self.assertIn("INDEPENDENT_DECISIONS_REQUIRED", legacy["reasons"])
        desktop.receipt["cleanup"] = False
        self.blocked(args)
