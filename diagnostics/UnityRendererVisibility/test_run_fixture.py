import json
from pathlib import Path
import shutil
import sys
import tempfile
import unittest
from unittest.mock import patch

from diagnostics.UnityRendererVisibility import replay, run_fixture
from diagnostics.UnityRendererVisibility.test_replay import export_fixture


class FixtureReceipt(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.captures = self.root / "captures"
        self.captures.mkdir()
        for name, image in export_fixture().items():
            (self.captures / f"{name}.rgb").write_bytes(image)
        (self.captures / "markers.txt").write_text("\n".join(replay.MARKERS) + "\n", encoding="ascii")
        build = "a" * 64
        component = "UnityEngine.MeshRenderer, UnityEngine.CoreModule, Version=0.0.0.0"
        selected = run_fixture.selector(build, component, "1")
        self.write_mapping("selector-before.yaml", selected)
        self.write_mapping("selector-after.yaml", selected)
        self.write_mapping("selector-proposal.yaml", dict(selected, revision="0"))
        self.write_mapping("visibility-before.yaml", dict(
            selected, kind="renderer_visibility", selector_revision="1", mode="hide_eye_color"))
        self.write_mapping("visibility-after.yaml", dict(
            schema_version="1", kind="renderer_visibility", revision="2", game_id=run_fixture.GAME,
            build_sha256=build, removed="true"))
        before = run_fixture.sha(self.root / "visibility-before.yaml")
        controller = {name: "b" * 64 for name in ("UGEVR.Controller.dll", "UGEVR.Controller.deps.json",
                                                  "UGEVR.Controller.runtimeconfig.json")}
        (self.root / "context.txt").write_text(
            f"/private/controller\n/private/store\n{run_fixture.GAME}\n{build}\n{before}\n"
            + "".join(f"{digest} {name}\n" for name, digest in controller.items()), encoding="ascii")
        (self.root / "editor.log").write_text("synthetic editor fixture\n", encoding="ascii")
        (self.root / "player.log").write_text("I59 fixture complete\n", encoding="ascii")
        self.manifest = dict(
            schema=run_fixture.SCHEMA, editor_exit=0, player_exit=0, workspace_removed=True,
            controller=controller, component_type=component,
            player={"I59Visibility_Data/Managed/Assembly-CSharp.dll": build,
                    "I59Visibility.exe": "c" * 64, "UnityPlayer.dll": "d" * 64},
            sources={name: "e" * 64 for name in ("VisibilityPassProbe.cs", "VisibilityPlayerHost.cs",
                                                 "Editor/BuildVisibilityFixture.cs")},
            sibling_green_pixels={"left": 396, "right": 396, "additional": 396},
            captures=run_fixture.inventory(self.captures),
            evidence={path.name: run_fixture.sha(path) for path in self.root.iterdir() if path.is_file()},
        )
        self.write_receipt()

    def write_mapping(self, name, fields):
        (self.root / name).write_text(
            "".join(f"{key}: {json.dumps(value)}\n" for key, value in fields.items()), encoding="utf-8")

    def write_receipt(self):
        (self.root / "run.json").write_text(json.dumps(self.manifest), encoding="utf-8")

    def test_synthetic_receipt_replays_without_writes(self):
        before = run_fixture.inventory(self.root)
        run_fixture.receipts(self.root)
        self.assertEqual(run_fixture.inventory(self.root), before)

    def test_changed_profile_or_context_rejected(self):
        original = (self.root / "selector-before.yaml").read_text(encoding="utf-8")
        (self.root / "selector-after.yaml").write_text(original.replace("Body/Inner", "Other"), encoding="utf-8")
        with self.assertRaisesRegex(ValueError, "selector changed"):
            run_fixture.receipts(self.root)
        (self.root / "selector-after.yaml").write_text(original, encoding="utf-8")
        context = self.root / "context.txt"
        context.write_text(context.read_text(encoding="utf-8").replace("b" * 64, "c" * 64), encoding="utf-8")
        with self.assertRaisesRegex(ValueError, "deployment context mismatch"):
            run_fixture.receipts(self.root)

    def test_missing_capture_or_unclean_workspace_rejected(self):
        (self.captures / "after_shadow.rgb").unlink()
        with self.assertRaisesRegex(ValueError, "capture inventory"):
            run_fixture.receipts(self.root)
        self.manifest["workspace_removed"] = False
        self.write_receipt()
        with self.assertRaisesRegex(ValueError, "incomplete fixture receipt"):
            run_fixture.receipts(self.root)

    def test_sibling_measurement_must_match_the_replayed_pixels(self):
        self.manifest["sibling_green_pixels"]["right"] = 400
        self.write_receipt()
        with self.assertRaisesRegex(ValueError, "shared sibling pixel measurement differs"):
            run_fixture.receipts(self.root)

    def test_cleanup_only_removes_named_direct_work_child(self):
        outside = self.root / "other"
        outside.mkdir()
        with self.assertRaisesRegex(ValueError, "cleanup path"):
            run_fixture.remove_work(outside, self.root)
        self.assertTrue(outside.exists())
        work = self.root / "i59-private-synthetic"
        work.mkdir()
        run_fixture.remove_work(work.resolve(), self.root)
        self.assertFalse(work.exists())

    def test_failed_opt_in_keeps_private_workspace_and_no_success_receipt(self):
        evidence = self.root / "failed-run"
        with (
            patch.object(run_fixture, "ROOT", self.root),
            patch.object(sys, "argv", ["run_fixture.py", "--run-player", "--evidence", str(evidence)]),
            patch.object(run_fixture, "stage", side_effect=lambda work: work / "unity"),
            patch.object(run_fixture, "reference_compile", return_value=("a" * 64, "unused type")),
            patch.object(run_fixture, "stage_controller", return_value=(self.root, {})),
            patch.object(run_fixture, "launch", side_effect=TimeoutError("synthetic failure")),
            self.assertRaisesRegex(TimeoutError, "synthetic failure"),
        ):
            run_fixture.main()
        self.assertEqual(len(list((self.root / "build").glob("i59-private-*"))), 1)
        self.assertTrue(evidence.is_dir())
        self.assertFalse((evidence / "run.json").exists())

    def test_post_run_validation_failure_keeps_workspace_without_success_receipt(self):
        evidence = self.root / "rejected-run"

        def stage_rejected_run(work, project, output, run_player, deployment, pins):
            shutil.copytree(self.captures, output / "captures")
            for name in self.manifest["evidence"]:
                shutil.copyfile(self.root / name, output / name)
            # Preserve a self-consistent evidence hash while omitting mandatory completion.
            log = output / "player.log"
            log.write_text("synthetic player returned zero without its completion marker\n", encoding="ascii")
            candidate = dict(self.manifest, evidence=dict(self.manifest["evidence"]))
            candidate["evidence"]["player.log"] = run_fixture.sha(log)
            del candidate["workspace_removed"]
            return candidate

        with (
            patch.object(run_fixture, "ROOT", self.root),
            patch.object(sys, "argv", ["run_fixture.py", "--run-player", "--evidence", str(evidence)]),
            patch.object(run_fixture, "stage", side_effect=lambda work: work / "unity"),
            patch.object(run_fixture, "reference_compile", return_value=("a" * 64, "unused type")),
            patch.object(run_fixture, "stage_controller", return_value=(self.root, {})),
            patch.object(run_fixture, "launch", side_effect=stage_rejected_run),
            self.assertRaisesRegex(ValueError, "missing or duplicate player completion"),
        ):
            run_fixture.main()
        self.assertEqual(len(list((self.root / "build").glob("i59-private-*"))), 1)
        self.assertFalse((evidence / "run.json").exists())
        self.assertFalse((evidence / ".run.json.pending").exists())
