"""Synthetic authority and artifacts only. PR revisions are merge parent pairs."""
import hashlib
import json
import unittest
from copy import deepcopy
from dataclasses import replace
from pathlib import Path
from unittest.mock import patch

from . import PROFILES, REPO, digest, verify
from .shadow import FakeTransport, preview

PINS = (101, 102, 103)
REVISIONS = {
    245: ("dd199f914683a4f89f8061af29945fe66d351fd1", "aaea418df7040f826ad935ed34a6d37479141974"),
    247: ("c722c65fbc54d0cb3d68d609547fc4a27039d7f3", "1420ed4935fa99a5591d241bb88f96cab2d4ece1"),
}
SECRET = "C:/Users/PrivatePerson/logs/ghp_fake@example.com"


class Fixture:
    def __init__(self, scope="controlled", pr=245):
        head, base = REVISIONS[pr]
        self.blobs = {}
        self.artifacts = {}
        self.add(SECRET)
        self.binding = dict(repo=REPO, pr=pr, head=head, base=base, dependencies={"dep": base},
                            scope=scope, attempt=1, kind="review" if scope == "review" else "desktop",
                            request_sha256=digest("review request"))
        self.snapshot = dict(binding=self.binding, artifacts=self.artifacts, cleanup=scope != "review")
        if scope == "review":
            self.snapshot.update(actors=dict(author=1, implementer=2, reviewer=3), decision="approved")
            return
        deps = [dict(type="request", id="dep", commit=base, description="requires")]
        self.spec = dict(id="request", title=SECRET, kind=scope, commit=head, priority=1,
                         expected_runtime=dict(target="offline", estimated_seconds=None),
                         prerequisites=deps, acceptance_criteria=["test"])
        self.report = dict(evidence_paths=[SECRET], summary=SECRET, status="passed",
                           source="claim", recorded_at="2026-12-18T00:00:00Z")
        if scope == "gameplay":
            deps.append(dict(type="gate", id="save-isolation", commit=head, description="restore"))
            self.matrix()
        self.binding["request_sha256"] = digest(self.spec)
        self.last = dict(number=1, worker=SECRET, status="passed", repository=dict(head=head),
                         finished_at=self.report["recorded_at"], result=self.report)
        self.item = dict(request=self.spec, attempts=[self.last], result=self.report,
                         status="passed", block_reasons=[{"code": "passed"}])
        self.snapshot["item"] = self.item

    def add(self, ref):
        data = ref.encode()
        key = hashlib.sha256(data).hexdigest()
        self.blobs[key] = data
        self.artifacts[ref] = key
        return dict(path=ref, sha256=key)

    def matrix(self):
        proof = dict(request=self.spec, matrix=self.add("matrix"), profiles={}, smoke_evidence={},
                     scope=dict(source="claim", attempt=1))
        self.report.update(profiles={}, gameplay_proof=proof)
        for i, name in enumerate(PROFILES):
            run = f"smoke-{i:032x}"
            private = f"C:/private/openvr-{i:032x}"
            log = self.add(private + "/logs/vrserver.txt")
            driver = dict(profile=name, run_id=run, session=f"openvr-{i:032x}",
                          config=private + "/config",
                          server_log=log["path"], server_log_sha256=log["sha256"])
            replay = self.add(name + "-replay")
            proof["profiles"][name] = dict(replay, driver_isolation=driver, run_id=run)
            smoke = [self.add(f"C:/runs/{run}/{slot}") for slot in (
                "report.json", "session/receipt.yaml", "session/injector-status.yaml",
                "session/stop.txt", "start.log", "shutdown.json", "driver-admission.json",
                "driver-check.json", "steamvr-inventory.json")]
            smoke.extend(self.add(f"{private}/{slot}") for slot in (
                "openvrpaths.vrpath", "bootstrap-settings.json"))
            proof["smoke_evidence"][name] = smoke
            self.report["profiles"][name] = dict(run_id=run, status="passed", driver_isolation=driver,
                                                 save_isolation_verified=True, replay_receipt=replay["path"])

    def authority(self):
        ids = set(self.blobs)
        if self.binding["scope"] == "gameplay":
            for i in range(5):
                ids.update([f"smoke-{i:032x}", f"openvr-{i:032x}"])
        return FakeTransport(PINS, deepcopy(self.binding), digest(self.snapshot),
                             dict.fromkeys(ids, digest(self.binding)), frozenset(),
                             frozenset({("request", "dep", self.binding["base"]),
                                        ("gate", "save-isolation", self.binding["head"])}))

    def project(self, authority=None):
        return preview(self.snapshot, self.blobs, pinned=PINS, transport=authority or self.authority())


class TestPublisher(unittest.TestCase):
    def test_public_allowlist_and_no_path_resolution(self):
        for pr in REVISIONS:
            f = Fixture(pr=pr)
            with patch("builtins.open", side_effect=AssertionError), patch.object(
                    Path, "resolve", side_effect=AssertionError):
                receipt, check = f.project()
            self.assertEqual(check, {
                "name": "UGEVR shadow / controlled", "head_sha": REVISIONS[pr][0],
                "external_id": digest(receipt), "status": "completed", "conclusion": "success",
                "output": {"title": "Shadow verification passed",
                           "summary": "Offline projection only. No merge or runtime authorization."}})
            self.assertNotIn("PrivatePerson", json.dumps([receipt, check]))
            self.assertEqual(f.project(), (receipt, check))

    def test_current_identity_revocation_and_replay(self):
        f = Fixture()
        a = f.authority()
        receipt, _ = f.project()
        for identity in ((100, 102, 103), (101, 100, 103), (101, 102, 100)):
            self.assertIsNone(f.project(replace(a, identity=identity)))
        self.assertIsNone(f.project(replace(a, revoked=frozenset([digest(receipt)]))))
        self.assertIsNone(f.project(replace(a, owners={})))
        self.assertIsNone(f.project(replace(a, prerequisites=frozenset())))
        self.assertIsNone(f.project(replace(a, owners=dict.fromkeys(f.blobs, digest("another attempt")))))
        for field, value in dict(head="0"*40, base="1"*40, pr=247, repo="org/other", dependencies={},
                                 request_sha256="0"*64, scope="simulated", attempt=2).items():
            current = {**a.current, field: value}
            self.assertIsNone(f.project(replace(a, current=current)), field)
        f.report["summary"] = "edited"
        self.assertIsNone(f.project(a))
        f.blobs[next(iter(f.blobs))] = b"changed"
        self.assertIsNone(f.project())

    def test_independence(self):
        f = Fixture("review")
        self.assertEqual(f.project()[0]["kind"], "review")
        for actor in (1, 2, True, None):
            f.snapshot["actors"]["reviewer"] = actor
            self.assertIsNone(f.project())
        f.snapshot["actors"]["reviewer"] = 3
        f.snapshot["decision"] = "dismissed"
        self.assertIsNone(f.project())

    def test_queue_constraints_even_with_new_source_pin(self):
        for change in (
            lambda f: f.snapshot.pop("cleanup"),
            lambda f: f.snapshot.update(cleanup=False),
            lambda f: f.report.update(status="failed"),
            lambda f: f.last.update(result={}),
            lambda f: f.item.update(attempts=[]),
            lambda f: f.last.update(number=True),
            lambda f: f.item.update(block_reasons=[{"code": "gate_unverified"}]),
            lambda f: f.last["repository"].update(head="a"*40),
            lambda f: f.binding.update(dependencies={}),
            lambda f: f.spec.update(title="changed"),
            lambda f: f.report.update(evidence_paths=["../../outside"]),
            lambda f: f.report.update(source="historical_import"),
        ):
            f = Fixture()
            change(f)
            self.assertIsNone(f.project())
        self.assertIsNone(Fixture("physical").project())
        self.assertEqual(Fixture("simulated").project()[0]["scope"], "simulated")

    def test_actual_archives_cannot_supply_claims(self):
        for filename in ("hosted-il2cpp-history.json", "d3d12-v5-failed-history.json"):
            seed = json.loads((Path(__file__).parents[1] / "seeds" / filename).read_bytes())
            f = Fixture()
            f.binding.update(head=seed["request"]["commit"], request_sha256=digest(seed["request"]))
            f.item.update(request=seed["request"], result=seed["result"], attempts=[],
                          status=seed["outcome"], historical=seed)
            self.assertIsNone(f.project())

    def test_gameplay(self):
        f = Fixture("gameplay")
        self.assertEqual(f.project()[0]["profiles"], PROFILES)
        a = f.authority()
        self.assertIsNone(f.project(replace(a, prerequisites=frozenset({("request", "dep", f.binding["base"])}))))
        a.owners["openvr-"+"0"*32] = digest("another attempt")
        self.assertIsNone(f.project(a))
        for change in (
            lambda f: f.report["profiles"].pop("index"),
            lambda f: f.report["profiles"]["frame"].update(save_isolation_verified=False),
            lambda f: f.report["gameplay_proof"]["smoke_evidence"]["frame"].pop(),
            lambda f: f.report["gameplay_proof"]["scope"].update(attempt=2),
            lambda f: f.report["profiles"]["index"]["driver_isolation"].update(session="openvr-"+"0"*32),
            lambda f: f.report["gameplay_proof"]["matrix"].update(sha256="0"*64),
            lambda f: f.spec["prerequisites"].pop(),
        ):
            f = Fixture("gameplay")
            change(f)
            f.binding["request_sha256"] = digest(f.spec)
            self.assertIsNone(f.project())

    def test_repinned_smoke_bundles_bind_each_run_and_session(self):
        for slots in (slice(None), slice(0, 9), slice(9, 11)):
            f = Fixture("gameplay")
            smoke = f.report["gameplay_proof"]["smoke_evidence"]
            frame, index = smoke["frame"], smoke["index"]
            original = index[slots]
            index[slots] = frame[slots]
            self.assertIsNone(f.project())
            frame[slots] = original
            self.assertIsNone(f.project())

        # Identical contents at distinct, correctly bound paths are legitimate.
        f = Fixture("gameplay")
        smoke = f.report["gameplay_proof"]["smoke_evidence"]
        stop = smoke["index"][3]
        del f.blobs[stop["sha256"]]
        stop["sha256"] = f.artifacts[stop["path"]] = smoke["frame"][3]["sha256"]
        self.assertIsNotNone(f.project())

    def test_consumer_requires_current_external_authority(self):
        f = Fixture()
        receipt, _ = f.project()
        key = digest(receipt)
        trusted = {key: PINS}
        self.assertTrue(verify(receipt, f.binding, trusted=trusted, revoked=set()))
        for registry, revoked in (({}, set()), ({key: (3, 2, 1)}, set()), (trusted, {key}), (trusted, None)):
            self.assertFalse(verify(receipt, f.binding, trusted=registry, revoked=revoked))
        for field, value in dict(extra=SECRET, version=True, attempt=True, app_id=True, verdict="failed",
                                 profiles=PROFILES, cleanup=1, evidence_sha256=[], scope="review").items():
            bad = {**receipt, field: value}
            self.assertFalse(verify(bad, f.binding, trusted={digest(bad): PINS}, revoked=set()))
        self.assertFalse(verify(dict(receipt, evidence_sha256=["a"*64]), f.binding,
                                trusted=trusted, revoked=set()))
