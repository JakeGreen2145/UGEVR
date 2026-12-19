"""Offline attachment commands against real selector and profile storage."""
import json
from pathlib import Path
import subprocess
import tempfile
import unittest

from test_selectors import BUILD, DLL, GAME, encode

SOURCES = ("Hmd", "LeftAim", "LeftGrip", "RightAim", "RightGrip")
POSE = ("--offset-world", "1.25,-2,0.003", "--rotation-xyzw", "0.5,-0.5,0.5,0.5")


class Attachments(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.identity = ("--game-id", GAME, "--build-sha256", BUILD)
        self.selector = dict(schema_version="1", game_id=GAME, build_sha256=BUILD, revision="0",
                             scene_name="Room", path_count="1", path_0="Mesh", component_type="")
        self.select()

    def cli(self, *args, ok=True):
        result = subprocess.run(["dotnet", str(DLL), *args, "--storage-root", str(self.root)],
                                capture_output=True, timeout=10)
        self.assertEqual(result.returncode, 0 if ok else 2, result.stdout + result.stderr)
        row = dict((k, json.loads(v)) for k, v in
                   (line.split(":", 1) for line in result.stdout.decode().splitlines()))
        if not ok:
            self.assertIn("error", row)
        return row

    def select(self, **changes):
        path = self.root / "input.yaml"
        path.write_bytes(encode(dict(self.selector, **changes)))
        self.selector = self.cli("selector", "save", *self.identity, "--input", str(path))

    def attachment(self, action, *args, selector="1", expected=None, source=None, ok=True):
        options = list(args)
        if expected is not None:
            options.extend(["--expected-revision", str(expected)])
        if source:
            options.extend(["--source", source])
        return self.cli("attachment", action, *self.identity, "--selector-revision", selector, *options, ok=ok)

    def test_confirmed_calibration_requires_current_rule_source_and_revisions(self):
        def save(rule, expected, source="Hmd", ok=True):
            return self.attachment("save-calibration", *POSE, "--rule-revision", rule,
                                   expected=expected, source=source, ok=ok)

        save("1", 0, ok=False)
        self.attachment("save", expected=0, source="Hmd")
        first = save("1", 0)
        save("1", 0, ok=False)
        save("1", 0, source="LeftGrip", ok=False)
        self.attachment("save", expected=1, source="Hmd")
        save("1", 1, ok=False)
        self.assertEqual(self.attachment("load-calibration", source="Hmd"), first)
        second = save("2", 1)
        self.assertEqual(second["revision"], "2")
        self.attachment("remove", expected=2)
        save("3", 2, ok=False)
        self.assertEqual(self.attachment("load-calibration", source="Hmd"), second)
        self.select()
        save("2", 2, ok=False)

    def test_independent_sources_and_removal(self):
        poses = {}
        for i, source in enumerate(SOURCES):
            rule = self.attachment("save", expected=i, source=source)
            self.assertEqual(rule["source"], source)
            self.assertEqual(rule["revision"], str(i + 1))
            self.assertNotIn("offset_world", rule)
            self.assertEqual(self.attachment("load"), rule)
            xyz = f"{i},-2,0.003"
            pose = self.attachment("save-calibration", "--offset-world", xyz, *POSE[2:], expected=0, source=source)
            self.assertEqual((pose["source"], pose["offset_world"], pose["rotation_xyzw"]), (source, xyz, POSE[3]))
            poses[source] = pose
        self.attachment("remove", expected=4, ok=False)
        self.assertEqual(self.attachment("load"), rule)
        removed = self.attachment("remove", expected=5)
        self.assertEqual(removed["removed"], "true")
        self.assertNotIn("source", removed)
        self.assertEqual(self.attachment("load"), removed)
        for stale in (0, 5):
            self.attachment("save", expected=stale, source="Hmd", ok=False)
        self.attachment("remove", expected=6, ok=False)
        for source in SOURCES:
            self.assertEqual(self.attachment("load-calibration", source=source), poses[source])
        self.assertEqual(self.attachment("save", expected=6, source="Hmd")["revision"], "7")

    def test_remove_keeps_other_target_rule_and_both_calibrations(self):
        proposal = self.root / "named.yaml"
        proposal.write_bytes(encode(dict(self.selector, revision="0", path_0="Other")))
        named = ("--selector-role", "attachment")
        selector = self.cli("selector", "save", *self.identity, *named, "--input", str(proposal))
        self.assertEqual(selector["path_0"], "Other")
        self.attachment("save", expected=0, source="Hmd")
        other_rule = self.attachment("save", *named, expected=0, source="Hmd")
        calibration = self.attachment("save-calibration", *POSE, expected=0, source="Hmd")
        other_calibration = self.attachment("save-calibration", *named, *POSE, expected=0, source="Hmd")

        removed = self.attachment("remove", expected=1)
        self.assertEqual((removed["removed"], removed["revision"]), ("true", "2"))
        self.attachment("resolve", "--rule-revision", "1", "--calibration-revision", "1", ok=False)
        self.assertEqual(self.attachment("load", *named), other_rule)
        self.assertEqual(self.attachment("load-calibration", source="Hmd"), calibration)
        self.assertEqual(self.attachment("load-calibration", *named, source="Hmd"), other_calibration)
        self.assertEqual(self.cli("selector", "load", *self.identity, *named), selector)

    def test_resolve_pinned_snapshot(self):
        self.select(path_count="2", path_1="Handle")
        pins = ("--rule-revision", "1", "--calibration-revision", "3")

        def resolve(*args, ok=False):
            row = self.attachment("resolve", *args, selector="2", ok=ok)
            if not ok:
                self.assertEqual(set(row), {"error"})
            return row

        resolve(*pins)
        rule = self.attachment("save", selector="2", expected=0, source="RightGrip")
        for source in ("LeftGrip", "RightGrip"):
            for revision in range(3):
                self.attachment("save-calibration", *POSE, selector="2", expected=revision, source=source)
            if source == "LeftGrip":
                resolve(*pins)

        expected = dict(self.selector, kind="visual_attachment_snapshot", selector_revision="2",
                        selector_sha256=rule["selector_sha256"], rule_revision="1", calibration_revision="3",
                        source="RightGrip", offset_world=POSE[1], rotation_xyzw=POSE[3])
        del expected["revision"]
        self.assertEqual(resolve(*pins, ok=True), expected)
        for args in (pins[:2], pins[2:], (*pins, "--source", "LeftGrip"),
                     ("--rule-revision", "2", *pins[2:]), (*pins[:2], "--calibration-revision", "2")):
            resolve(*args)
        self.attachment("resolve", *pins, selector="1", ok=False)
        for identity in (self.identity, ("--game-id", "steam:1", *self.identity[2:]),
                         (*self.identity[:2], "--build-sha256", "b" * 64)):
            selector = () if identity == self.identity else ("--selector-revision", "2")
            self.cli("attachment", "resolve", *identity, *selector, *pins, ok=False)

        file = next(self.root.rglob("RightGrip.yaml"))
        original = file.read_bytes()
        file.write_bytes(next(self.root.rglob("LeftGrip.yaml")).read_bytes())
        resolve(*pins)
        file.write_bytes(original)
        self.attachment("remove", selector="2", expected=1)
        resolve("--rule-revision", "2", *pins[2:])

    def test_requires_current_gameobject_and_explicit_identity(self):
        for args in [self.identity, self.identity[:2] + ("--selector-revision", "1"),
                     self.identity[2:] + ("--selector-revision", "1"),
                     ("--game-id", "steam:1", "--build-sha256", BUILD, "--selector-revision", "1"),
                     (*self.identity[:2], "--build-sha256", "b" * 64, "--selector-revision", "1")]:
            self.cli("attachment", "save", *args, "--source", "Hmd", "--expected-revision", "0", ok=False)
        self.attachment("save", source="Hmd", ok=False)
        self.attachment("save", expected=0, source="None", ok=False)
        self.attachment("save", "--instance-id", "7", expected=0, source="Hmd", ok=False)
        self.attachment("save", expected=0, source="Hmd")
        self.select(path_0="Other")
        self.attachment("load", ok=False)
        self.attachment("remove", expected=1, ok=False)
        self.attachment("save-calibration", *POSE, expected=0, source="Hmd", ok=False)
        self.attachment("load", selector="2", ok=False)
        self.attachment("save", selector="2", expected=0, source="RightAim")
        self.select(component_type="UnityEngine.Transform")
        self.attachment("save", selector="3", expected=0, source="Hmd", ok=False)

    def test_refuses_corruption_and_same_revision_retargeting(self):
        rule = self.attachment("save", expected=0, source="Hmd")
        file = next(self.root.rglob("rule.yaml"))
        for change in [dict(game_id="steam:1"), dict(build_sha256="b" * 64), dict(selector_revision="2"),
                       dict(instance_id="9"), dict(source="Left"), dict(revision="01")]:
            bad = encode(dict(rule, **change))
            file.write_bytes(bad)
            self.attachment("load", ok=False)
            self.attachment("remove", expected=1, ok=False)
            self.assertEqual(file.read_bytes(), bad)
        file.write_bytes(encode(rule))
        next(self.root.rglob(BUILD + ".yaml")).write_bytes(encode(dict(self.selector, path_0="Other")))
        self.attachment("load", ok=False)
        self.attachment("save", expected=1, source="LeftGrip", ok=False)

    def test_calibration_validation_and_stale_edits(self):
        saved = self.attachment("save-calibration", *POSE, expected=0, source="LeftAim")
        self.attachment("save-calibration", *POSE, expected=0, source="LeftAim", ok=False)
        for xyz, xyzw in [("NaN,0,0", POSE[3]), ("1e40,2,3", POSE[3]), ("1,2", POSE[3]),
                          (POSE[1], "0,0,0,0"), (POSE[1], "1,1,0,0"), (POSE[1], "0,0,0,Infinity")]:
            self.attachment("save-calibration", "--offset-world", xyz, "--rotation-xyzw", xyzw,
                            expected=1, source="LeftAim", ok=False)
        self.assertEqual(self.attachment("load-calibration", source="LeftAim"), saved)
        self.attachment("load", ok=False)


if __name__ == "__main__":
    unittest.main()
