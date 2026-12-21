"""Offline V3 controls. No hosted job, credential, queue mutation or runtime."""
from copy import deepcopy
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

from . import inspection_offline, openxr_offline, routing as r, worker
from .routing import digest

GPU = "diagnostics/UnityV5Mono/Loader.inl"
CODE = "src/SpectatorOutput.cs"


def subject(*paths):
    return dict(repo=r.policy.REPO, pr=999990, head="a"*40, base="b"*40, head_ref="worker/demo",
                dependencies={"gate": "c"*40}, paths=sorted(paths))


def decisions(s, canary=False):
    route = r.canary_plan(s, digest(s)) if canary else r.plan(s)
    key = digest(route)
    author, reviewer = (r.CANARY_AUTHOR, r.CANARY_REVIEWER) if canary else ("author", "reviewer")
    review = dict(plan_sha256=key, actor=reviewer, decision="approved")
    results = {name:dict(argv_sha256=digest(r.CATALOG["tests"][name]["argv"]), exit_code=0,
                         output_sha256=digest(name)) for name in route["tests"]}
    outcomes = dict(actor=author, plan_sha256=key, results=results)
    exclusive = {name:dict(plan_sha256=key, request_sha256=digest(["request", name]),
                           attempt=2, scope=name, validator="validator",
                           evidence_sha256=digest(["proof", name]), verdict="passed")
                 for name in route["exclusive"]}
    pins = dict(review=digest(review), outcomes=digest(outcomes), hosted={},
                exclusive={name:digest(row) for name, row in exclusive.items()})
    return dict(author=author, reviewer=reviewer, review=review, outcomes=outcomes,
                hosted={}, exclusive=exclusive, pins=pins)


class Routing(unittest.TestCase):
    def test_firewatch_continue_behavior_is_covered_without_live_calibration(self):
        suite = "firewatch-continue-offline"
        for path in ("diagnostics/smoke_scenarios.py", "scripts/Test-SimulatedFirewatchContinue.ps1",
                     "tests/test_firewatch_continue.py", "tests/test_smoke_scenarios.py"):
            with self.subTest(path=path):
                plan = r.plan(subject(path))
                self.assertEqual(plan["route"], "repo")
                self.assertIn(suite, plan["tests"])
                self.assertEqual(plan["exclusive"], [])
        for path in ("scripts/Test-UnreviewedFirewatch.ps1", "tests/test_smoke_saves.py"):
            self.assertNotIn(suite, r.plan(subject(path))["tests"])
        self.assertTrue(r.CATALOG["tests"]["firewatch-mono-calibration"]["held"])

    def test_srp_d3d12_bridge_routes_its_offline_controls_only(self):
        for path in ("scripts/Prepare-UnitySrpD3D12.ps1", "tests/native/UnitySrpD3D12Contract.cpp"):
            with self.subTest(path=path):
                plan = r.plan(subject(path))
                self.assertEqual(plan["route"], "repo")
                self.assertIn("srp-d3d12-bridge-offline", plan["tests"])
                self.assertEqual(plan["exclusive"], [])
        authored = r.plan(subject("diagnostics/UnityIl2CppSrp/BuildUrpAot.cs"))
        self.assertNotIn("srp-d3d12-bridge-offline", authored["tests"])

    def test_visible_ugui_routes_reviewed_fixture_paths_across_heads(self):
        fixture = "diagnostics/UguiPointer/"
        files = [fixture + name for name in ("BuildPointerGame.cs", "PointerGame.cs", "Prepare.ps1",
                                             "SentinelModule.cs", "test_verify.py", "verify.py")]
        files.append("docs/ugui-pointer.md")
        head = "b07bc9f66e118c5a3a83d8a7cb99c7c0691a29c5"
        scope = "ugui-pointer-visible-d3d11"
        candidate = dict(subject(*files), pr=705, head=head, dependencies={})
        plan = r.plan(candidate)
        self.assertEqual(plan["route"], "mixed")
        self.assertEqual(plan["tests"], ["integrity", "links", "pointer", "syntax"])
        self.assertEqual(plan["exclusive"], [scope])
        self.assertFalse(r.evaluate(candidate, **dict(decisions(candidate), exclusive={}))["ready"])

        successor = dict(candidate, head="e" * 40)
        next_plan = r.plan(successor)
        self.assertEqual(next_plan["route"], "mixed")
        self.assertEqual(next_plan["tests"], plan["tests"])
        self.assertEqual(next_plan["exclusive"], [scope])
        self.assertIsNone(r.exclusive_test(successor, digest(plan), scope))
        self.assertIsNotNone(r.exclusive_test(successor, digest(next_plan), scope))

        for paths in (["docs/ugui-pointer.md"], sorted(files + ["src/SpectatorOutput.cs"])):
            with self.subTest(paths=paths):
                self.assertEqual(r.plan(dict(successor, paths=paths))["route"], "triage")
        for other in (dict(candidate, pr=706), subject(fixture + "Prepare.ps1"),
                      subject("adapters/UguiPointer/SyntheticUguiPointer.cs"),
                      subject("tests/UguiPointer/Program.cs")):
            with self.subTest(paths=other["paths"], pr=other["pr"]):
                ordinary = r.plan(other)
                self.assertEqual(ordinary["route"], "repo")
                self.assertIn("pointer", ordinary["tests"])
                self.assertEqual(ordinary["exclusive"], [])

    def test_game_binding_inputs_and_readers(self):
        fixture = "diagnostics/UnityOpenXR/"
        for path in (fixture + "Bindings/Program.cs", fixture + "Bindings/Selection.csproj",
                     fixture + "SelectBindings.ps1", "scripts/Build-OpenXRD3D11Host.ps1",
                     "src/Injector.OpenXRActions.cs", "src/OpenXRActionExports.h", "src/OpenXRActionMailbox.h",
                     "src/OpenXRActionRoute.cs", "src/OpenXRActionSelection.cs", "tests/native/OpenXRActionScript.h"):
            with self.subTest(path=path):
                change = subject(path)
                route = r.plan(change)
                self.assertIn("actions-offline", route["tests"])
                self.assertEqual(route["exclusive"], ["openxr-actions"])
                self.assertFalse(r.evaluate(change, **dict(decisions(change), exclusive={}))["ready"])
        for path in (fixture + "ReadBindings.ps1", "scripts/Read-UnityOpenXRActions.ps1"):
            route = r.plan(subject(path))
            self.assertIn("actions-offline", route["tests"])
            self.assertEqual(route["route"], "repo")

    def test_action_bindings_keep_player_coverage_for_packaged_native_code(self):
        for path in ("src/OpenXRActions.cpp", "src/OpenXRActions.h",
                     "controller/UGEVR.Controller/OpenXRBindings.cs",
                     "tests/OpenXRBindings/Program.cs", "tests/OpenXRBindings/OpenXRBindings.csproj",
                     "scripts/Test-OpenXRActions.ps1", "tests/native/OpenXRActionsContract.cpp"):
            with self.subTest(path=path):
                change = subject(path)
                route = r.plan(change)
                self.assertIn("actions-offline", route["tests"])
                self.assertEqual(route["exclusive"], ["openxr-actions"] if path.startswith("src/") else [])
                self.assertTrue(r.evaluate(change, **decisions(change))["ready"])

    def test_local_action_contracts_run_the_host_suite(self):
        for path in ("src/OpenXRLocalDelivery.cs", "src/OpenXRLocalInput.cs",
                     "tests/OpenXRLocalConfirmContract.cs", "tests/OpenXRGameplayContract.cs"):
            route = r.plan(subject(path))
            self.assertIn("actions-offline", route["tests"])
            self.assertEqual(route["route"], "repo")

    def test_panel_navigation_requires_player_for_staged_sources_and_replay(self):
        folder = "diagnostics/UnityPanelNavigation/"
        staged = [folder + name for name in ("BuildPanelNavigation.cs", "FixtureOptics.cs",
                  "PanelNavigationScenario.cs", "PanelNavigationHost.cs", "Stage.ps1", "verify.py")]
        staged += ["tests/PanelNavigation/PanelNavigation.csproj",
                   "tests/PanelNavigation/Editor/PanelNavigation.Editor.csproj"]
        controls = [folder + name for name in ("check_offline.py", "test_check_offline.py", "test_verify.py")]
        for path in staged + controls:
            with self.subTest(path=path):
                change = subject(path)
                route = r.plan(change)
                self.assertIn("panel-navigation-offline", route["tests"])
                self.assertEqual(route["exclusive"], ["panel-navigation-d3d11"] if path in staged else [])
                self.assertTrue(r.evaluate(change, **decisions(change))["ready"])
        self.assertNotIn("panel-navigation-offline", r.plan(subject(folder + "Validation.md"))["tests"])

    def test_tracked_rig_checks_staged_sources_and_offline_controls(self):
        for folder, staged, controls in (
            ("diagnostics", ("BuildRig.cs", "RigPlayer.cs", "Stage.ps1", "verify.py"),
             ("Test.ps1", "test_verify.py")),
            ("sdk/examples", ("CooperativeRigHost.cs", "RigChecks.cs", "RigProbe.cs"),
             ("Offline.cs", "Test.ps1", "Cooperative.csproj")),
        ):
            for name in staged + controls:
                with self.subTest(folder=folder, name=name):
                    change = subject(f"{folder}/UnityTrackedRig/{name}")
                    route = r.plan(change)
                    self.assertIn("tracked-rig-offline", route["tests"])
                    self.assertEqual(route["exclusive"], ["tracked-rig-player"] if name in staged else [])
                    self.assertTrue(r.evaluate(change, **decisions(change))["ready"])
            self.assertNotIn("tracked-rig-offline", r.plan(subject(f"{folder}/UnityTrackedRig/README.md"))["tests"])

    def test_rig_helper_requires_both_lifecycles_and_replay(self):
        markers = [
            b"generation=7 callbacks=3 staleReset=Expired reset=2 movement=verified",
            b"destroyed=right remaining=unchanged disconnect=Ok",
            b"retired=expired replacement=unchanged",
            b"generation=8 callbacks=2 stalePublish=Expired staleReset=Expired staleStop=Expired",
            b"disabled=expired stop=Ok",
        ]
        replay = [b"Ran 3 tests in 0.01s", b"OK", b"Rig replay controls passed."]
        with patch.object(openxr_offline, "run_check") as check:
            check.return_value = b"\n".join(markers * 2 + replay)
            self.assertEqual(openxr_offline.run("tracked-rig-offline"), check.return_value)
            for rows in (markers + replay, markers + markers[::-1] + replay,
                         markers * 2 + replay[1:], markers * 2 + replay[:-1]):
                check.return_value = b"\n".join(rows)
                with self.assertRaises(ValueError):
                    openxr_offline.run("tracked-rig-offline")

    def test_mono_dial_driver_and_its_staged_dependencies_require_one_player(self):
        for folder, staged, offline in (
            ("UnityMonoDial", ("MonoDialFlow.cs", "MonoDialProbe.cs", "Stage.ps1"),
             ("MonoChecks.cs", "MonoChecks.csproj", "Test.ps1")),
            ("UnityMonoDialPlayer", ("BuildMonoDial.cs", "MonoDialPlayer.cs", "Stage.ps1", "verify.py"),
             ("DriverChecks.cs", "Test.ps1", "test_verify.py")),
        ):
            for name in staged + offline:
                with self.subTest(folder=folder, name=name):
                    change = subject(f"diagnostics/{folder}/{name}")
                    route = r.plan(change)
                    self.assertIn("mono-dial-offline", route["tests"])
                    self.assertEqual(route["exclusive"], ["mono-dial-player"] if name in staged else [])
                    self.assertTrue(r.evaluate(change, **decisions(change))["ready"])
        self.assertEqual(r.plan(subject("diagnostics/UnityMonoDial/Other.cs"))["route"], "triage")

    def test_dial_build_and_replay_require_player_evidence(self):
        live = ("BuildDial.cs", "DialPlayer.cs", "DialRetention.cs", "Stage.ps1", "verify.py")
        for name in live + ("Controls.cs", "Controls.csproj", "Prelink.cs", "Test.ps1", "test_verify.py"):
            with self.subTest(name=name):
                change = subject("diagnostics/UnityIl2CppDial/" + name)
                route = r.plan(change)
                self.assertIn("il2cpp-dial-offline", route["tests"])
                self.assertEqual(route["exclusive"], ["il2cpp-dial"] if name in live else [])
                self.assertTrue(r.evaluate(change, **decisions(change))["ready"])

    def test_scaled_depth_probe_requires_player_and_offline_controls(self):
        change = subject("diagnostics/UnityOpenXR/OpenXRScaleProbe.cs")
        plan = r.plan(change)
        self.assertEqual(plan["exclusive"], ["openxr-depth"])
        self.assertEqual(plan["tests"], ["depth-warp", "probe-compile", "probe-loader", "probe-report"])
        args = decisions(change)
        self.assertTrue(r.evaluate(change, **args)["ready"])
        args["exclusive"] = {}
        self.assertFalse(r.evaluate(change, **args)["ready"])

    def test_renderer_visibility_keeps_launch_out_of_repo_checks(self):
        root = "diagnostics/UnityRendererVisibility/"
        offline = "renderer-visibility-offline"
        live = "renderer-visibility-d3d11"
        self.assertEqual(r.CATALOG["tests"][offline]["argv"], ["python", "-B", root + "run_fixture.py"])
        self.assertEqual(r.CATALOG["tests"][live]["argv"], [])
        for name in ("BuildVisibilityFixture.cs", "VisibilityPassProbe.cs", "VisibilityPlayerHost.cs",
                     "run_fixture.py", "replay.py", "test_replay.py", "test_run_fixture.py"):
            with self.subTest(name=name):
                change = subject(root + name)
                route = r.plan(change)
                self.assertIn(offline, route["tests"])
                reader = name in ("replay.py", "test_replay.py", "test_run_fixture.py")
                self.assertEqual(route["exclusive"], [] if reader else [live])
                self.assertTrue(r.evaluate(change, **decisions(change))["ready"])
        docs = r.plan(subject(root + "README.md"))
        self.assertNotIn(offline, docs["tests"])
        self.assertEqual(docs["exclusive"], [])

    def test_support_render_runs_export_and_reader_controls(self):
        for path in ("diagnostics/support_bundle.py", "tests/test_support_bundle.py",
                     "tests/test_retained_support.py", "diagnostics/render_evidence.py",
                     "tests/test_render_evidence.py"):
            route = r.plan(subject(path))
            self.assertEqual(route["route"], "repo")
            self.assertIn("support-bundle", route["tests"])
            self.assertEqual("support-render" in route["tests"], "render_evidence" in path)
        self.assertEqual(r.CATALOG["tests"]["support-bundle"]["argv"][4:], [
            "tests.test_support_bundle", "tests.test_retained_support"])
        self.assertEqual(r.CATALOG["tests"]["support-render"]["argv"][4:], [
            "tests.test_render_evidence"])

    def test_external_scene_staging_keeps_the_private_player_gate(self):
        fixture = "diagnostics/UnityV5External/"
        paths = [fixture + name for name in ("BuildExternal.cs", "ExternalProbe.cs", "FrameGrid.shader",
                                             "Prepare.ps1", "check_offline.py", "receipt.py", "test_receipt.py")]
        self.assertEqual(r.CATALOG["tests"]["v5-external-offline"]["argv"],
                         ["python", "-I", "-S", "-B", fixture + "check_offline.py"])
        for path in paths:
            with self.subTest(path=path):
                # The private Mono player cannot load the external scene or shader.
                route = r.plan(subject(path))
                self.assertIn("v5-external-offline", route["tests"])
                self.assertEqual(route["route"], "repo")
                self.assertEqual(route["exclusive"], [])
        for path in ("src/V5MonoHost.inl", "src/V5RenderTransport.cpp", GPU):
            with self.subTest(path=path):
                route = r.plan(subject(path))
                self.assertIn("v5-mono-offline", route["tests"])
                self.assertEqual(route["exclusive"], ["v5-mono"])
        native = ["scripts/Test-OpenXRD3D12Session.ps1", "tests/native/OpenXRD3D12SessionContract.cpp",
                  "src/OpenXRD3D12Session.cpp", "src/OpenXRD3D12Session.h"]
        for path in native:
            with self.subTest(path=path):
                self.assertIn("d3d12-session-warp", r.plan(subject(path))["tests"])
        header = "diagnostics/UnityV5OpenXR/StagedD3D12OpenXR.h"
        shared = r.plan(subject(header))
        self.assertIn("v5-copy-warp", shared["tests"])
        self.assertEqual(shared["exclusive"], ["v5-mono"])
        route = r.plan(subject(*paths, *native, header, GPU))
        self.assertEqual(route["route"], "mixed")
        self.assertIn("d3d12-session-warp", route["tests"])
        self.assertIn("v5-external-offline", route["tests"])
        self.assertEqual(route["exclusive"], ["v5-mono"])
        self.assertEqual(r.plan(subject(fixture + "Unknown.cs"))["route"], "triage")

    def test_shared_warp_refuses_missing_reordered_or_duplicate_results(self):
        for name in ("Shared.cpp", "Test.ps1"):
            route = r.plan(subject("diagnostics/UnityV5Shared/" + name))
            self.assertIn("v5-shared-warp", route["tests"])
            self.assertEqual(route["route"], "repo")
        lines = [b"PASS refused stale and drained", b"PASS refused unconfirmed and drained",
                 b"PASS V5 shared WARP stereo 1048576/1048576 retired"]
        with patch.object(openxr_offline, "run_check") as run:
            run.return_value = b"\r\n".join(lines)
            self.assertEqual(openxr_offline.run("v5-shared-warp"), run.return_value)
            for invalid in (lines[1:], lines[::-1], lines + lines[:1]):
                run.return_value = b"\n".join(invalid)
                with self.assertRaises(ValueError):
                    openxr_offline.run("v5-shared-warp")

    def test_virtual_display_requires_software_readback(self):
        for filename in ("CheckSynthetic.py", "CheckWarp.py", "CompileOnly.cpp", "SelectedPresent.h",
                         "Staging.h", "StandIn.cpp", "Test.ps1", "Warp.cpp"):
            with self.subTest(filename=filename):
                route = r.plan(subject("diagnostics/SteamXRVirtualDisplay/" + filename))
                self.assertEqual(route["route"], "repo")
                self.assertIn("virtual-display-warp", route["tests"])
                self.assertEqual(route["exclusive"], [])
        with patch.object(openxr_offline, "run_check") as run:
            openxr_offline.run("virtual-display-warp")
            script, flags, markers = run.call_args.args
            self.assertEqual((script, flags), ("diagnostics/SteamXRVirtualDisplay/Test.ps1", ("-Warp",)))
            self.assertIn(b"PASS WARP padded=1 mapped pitch=", markers)
            self.assertTrue(any(b"swapped WARP eyes refused" in marker for marker in markers))

    def test_v5_copy_changes_require_the_packaged_player(self):
        for path in ("UnityV5Copy/Copy.cpp", "UnityV5Copy/Copy.h", "UnityV5OpenXR/Checks.cpp",
                     "UnityV5OpenXR/Test.ps1"):
            change = subject("diagnostics/" + path)
            route = r.plan(change)
            self.assertIn("v5-copy-warp", route["tests"])
            if path.startswith("UnityV5Copy/"):
                self.assertEqual(route["route"], "mixed")
                self.assertIn("v5-mono-offline", route["tests"])
                self.assertEqual(route["exclusive"], ["v5-mono"])
                self.assertFalse(r.evaluate(change, **dict(decisions(change), exclusive={}))["ready"])
            else:
                self.assertEqual(route["route"], "repo")
                self.assertEqual(route["exclusive"], [])
            self.assertTrue(r.evaluate(change, **decisions(change))["ready"])

    def test_v5_warp_requires_ordered_results_for_available_exports(self):
        def output(script, flags, markers, **kwargs):
            return b"compiler output\n" + b"\n".join(markers)
        with patch.object(Path, "read_bytes", return_value=b"V5Resolve4x"), patch.object(
                openxr_offline, "run_check", side_effect=output):
            self.assertIn(b"PASS 4x RGBA8", openxr_offline.run("v5-copy-warp"))
        for bad in (lambda rows: rows[1:], lambda rows: rows[::-1], lambda rows: rows + rows[:1]):
            with patch.object(Path, "read_bytes", return_value=b"V5Resolve4x"), patch.object(
                    openxr_offline, "run_check", side_effect=lambda script, flags, rows, **kw:
                        output(script, flags, bad(rows) if len(rows) > 1 else rows)):
                with self.assertRaises(ValueError):
                    openxr_offline.run("v5-copy-warp")

    def test_profile_cli_runs_against_a_fresh_release_build(self):
        route = r.plan(subject("tests/test_profiles_cli.py"))
        self.assertEqual(route["route"], "repo")
        self.assertEqual(route["exclusive"], [])
        self.assertLess(route["tests"].index("profile-build"), route["tests"].index("profile-cli"))
        self.assertEqual(r.CATALOG["tests"]["profile-cli"]["argv"][-1], "tests/test_profiles_cli.py")
        self.assertIn("Release", r.CATALOG["tests"]["profile-build"]["argv"])

    def test_jitter_observer_and_offline_reader(self):
        for name in ("WestConfirmObserver.cs", "ReadWestConfirmHost.ps1"):
            with self.subTest(name=name):
                route = r.plan(subject("diagnostics/UnityOpenXR/" + name))
                executable = name.endswith(".cs")
                self.assertEqual(route["route"], "mixed" if executable else "repo")
                self.assertIn("actions-offline", route["tests"])
                self.assertEqual(route["exclusive"], ["openxr-actions"] if executable else [])

    def test_local_action_observer_requires_player_for_executable_inputs(self):
        folder = "diagnostics/UnityOpenXR/"
        route = r.plan(subject(folder + "ReadLocalActions.ps1"))
        self.assertEqual(route["route"], "repo")
        self.assertIn("actions-offline", route["tests"])
        for paths in (["LocalActionObserver.cs"], ["BuildLocalActionObserver.ps1"],
                      ["LocalActionObserver.cs", "ReadLocalActions.ps1", "BuildLocalActionObserver.ps1"]):
            change = subject(*(folder + name for name in paths))
            route = r.plan(change)
            self.assertEqual(route["route"], "mixed")
            self.assertIn("actions-offline", route["tests"])
            self.assertEqual(route["exclusive"], ["openxr-actions"])
            self.assertFalse(r.evaluate(change, **dict(decisions(change), exclusive={}))["ready"])

    def test_cooperative_stereo_separates_offline_control_from_player(self):
        folder = "diagnostics/UnityIl2CppStereo/"
        for name in ("test_stereo.py", "StereoOffline.cs"):
            route = r.plan(subject(folder + name))
            self.assertEqual(route["route"], "repo")
            self.assertIn("il2cpp-stereo-offline", route["tests"])
        for path in ("adapters/Il2CppStereo/CooperativeStereo.cs", folder + "StereoScenario.cs",
                     folder + "BuildIl2Cpp.cs", folder + "stereo.py"):
            change = subject(path)
            route = r.plan(change)
            self.assertEqual(route["route"], "mixed")
            self.assertIn("il2cpp-stereo-offline", route["tests"])
            self.assertEqual(route["exclusive"], ["il2cpp-stereo"])
            self.assertFalse(r.evaluate(change, **dict(decisions(change), exclusive={}))["ready"])

    def test_mono_player_inputs_and_offline_tests_have_separate_requirements(self):
        for name in ("BuildV5Player.cs", "Prepare.ps1", "Resolve4x.shader", "V5PlayerProbe.cs", "observe.py",
                     "Check.ps1", "Loader.inl", "XRSettings.cs", "test_observe.py", "Validation.md"):
            with self.subTest(name=name):
                change = subject("diagnostics/UnityV5Mono/" + name)
                route = r.plan(change)
                if name == "Validation.md":
                    self.assertEqual(route["route"], "repo")
                    self.assertNotIn("v5-mono-offline", route["tests"])
                    continue
                self.assertIn("v5-mono-offline", route["tests"])
                if name in ("XRSettings.cs", "test_observe.py"):
                    self.assertEqual(route["route"], "repo")
                    self.assertEqual(route["exclusive"], [])
                else:
                    self.assertEqual(route["route"], "mixed")
                    self.assertEqual(route["exclusive"], ["v5-mono"])
                    self.assertFalse(r.evaluate(change, **dict(decisions(change), exclusive={}))["ready"])

    def test_v5_script_is_part_of_the_mono_loader(self):
        script = "diagnostics/UnityV5Scripted/Script.cpp"
        for paths in ((script,), (script, GPU)):
            change = subject(*paths)
            route = r.plan(change)
            self.assertEqual(route["route"], "mixed")
            self.assertIn("v5-mono-offline", route["tests"])
            self.assertEqual(route["exclusive"], ["v5-mono"])
            self.assertFalse(r.evaluate(change, **dict(decisions(change), exclusive={}))["ready"])
        self.assertEqual(r.plan(subject("diagnostics/UnityV5Scripted/Other.cpp"))["route"], "triage")

    def test_stored_replay_exception_is_exact(self):
        probe, test = r.STORED_PROBE, r.STORED_TEST
        s = dict(subject(probe, test), pr=324, dependencies={})
        delta = r.STORED_REPLAY_DELTA
        raw = "".join(f":{' '.join(delta[path])}\0{path}\0" for path in sorted(delta))
        for base, head in (("b"*40, "a"*40), ("d"*40, "e"*40)):
            refreshed = dict(s, base=base, head=head)
            with patch.object(r.policy, "git", side_effect=[base + "\n", raw]):
                route = r.plan(refreshed)
            self.assertEqual(route["route"], "repo")
            self.assertEqual(route["tests"], ["stored-attachment-replay", "syntax"])
            self.assertEqual(route["exclusive"], [])
        for change in (dict(pr=325), dict(paths=[probe]), dict(paths=sorted([probe, test, "docs/example.md"])),
                       dict(dependencies={"gate": "d"*40})):
            with patch.object(r.policy, "git") as git:
                self.assertIn("stored-attachment-d3d11", r.plan(dict(s, **change))["exclusive"])
                git.assert_not_called()
        for unverified in ([s["base"] + "\n", raw.replace(delta[probe][2], "f"*40)],
                           [s["base"] + "\n", raw.replace(delta[test][3], "f"*40)],
                           [s["base"] + "\n", raw.replace("100644", "100755", 1)],
                           [s["base"] + "\n", raw + ":100644\0other\0"],
                           ["f"*40 + "\n"], OSError("missing trusted Git objects")):
            with patch.object(r.policy, "git", side_effect=unverified):
                self.assertEqual(r.plan(s)["exclusive"], ["stored-attachment-d3d11"])

    def test_three_routes_and_resource_metadata(self):
        # All current player paths also have offline coverage. Model a GPU-only
        # fixture here and exercise the real Mono loader separately above.
        catalog = deepcopy(r.CATALOG)
        catalog["tests"]["v5-mono-offline"]["paths"].remove(GPU)
        with patch.object(r, "CATALOG", catalog), patch.object(r, "CATALOG_SHA256", digest(catalog)):
            for paths, expected in [([CODE], "repo"), ([GPU], "exclusive"), ([CODE, GPU], "mixed")]:
                s = subject(*paths)
                route = r.plan(s)
                self.assertEqual(route["route"], expected)
                self.assertTrue(r.evaluate(s, **decisions(s))["ready"])
                self.assertEqual(bool(route["exclusive"]), GPU in paths)
                self.assertEqual(bool(route["tests"]), CODE in paths)
        self.assertEqual(r.plan(subject("docs/example.md"))["tests"], ["integrity", "links"])
        self.assertEqual(r.plan(subject("diagnostics/UnityLocalInput/BuildLocalInputPlayer.cs"))["route"],
                         "triage")
        self.assertEqual(r.plan(subject("tests/Turning/Program.cs"))["route"], "repo")
        self.assertIn("saves", r.plan(subject("scripts/SmokeSaveIsolation.ps1"))["tests"])

    def test_syntax_is_not_staging_or_behavioral_coverage(self):
        script = "diagnostics/UnityLocalInput/Compile-Offline.ps1"
        for path in (script, "diagnostics/UnityLocalInput/manifest.json",
                     "diagnostics/Other/new.py", "diagnostics/Other/foo.csproj",
                     "diagnostics/Other/build.props", "diagnostics/Other/package.xml"):
            with self.subTest(path=path):
                s = subject(path)
                self.assertIn("syntax", r.plan(s)["tests"])
                self.assertEqual(r.plan(s)["route"], "triage")
                self.assertFalse(r.evaluate(s, **decisions(s))["ready"])
        mixed = subject(script, CODE, GPU)
        self.assertEqual(r.plan(mixed)["route"], "triage")
        self.assertIsNone(r.exclusive_test(mixed, digest(r.plan(mixed)), "v5-mono"))
        covered = subject("scripts/SmokeSaveIsolation.ps1")
        self.assertTrue({"syntax", "saves"} <= set(r.plan(covered)["tests"]))
        self.assertEqual(r.plan(covered)["route"], "repo")
        self.assertTrue(r.evaluate(covered, **decisions(covered))["ready"])

    def test_edge_occlusion_is_not_matched_depth(self):
        for file in ("EdgeOcclusion.shader", "EdgeOcclusionProbe.cs"):
            s = subject("diagnostics/UnityOpenXR/" + file)
            route = r.plan(s)
            self.assertEqual(route["route"], "triage")
            self.assertEqual(route["exclusive"], [])
            self.assertIsNone(r.exclusive_test(s, digest(route), "openxr-depth"))

    def test_depth_and_actions_share_offline_checks_only(self):
        paths = """diagnostics/UnityOpenXR/BuildOpenXRProbe.cs
diagnostics/UnityOpenXR/OpenXRProbe.cs
docs/openxr-d3d11-depth.md
docs/openxr-d3d11-host.md
scripts/Build-OpenXRProbeLoader.ps1
scripts/Read-UnityMatchedDepthEvidence.ps1
scripts/Read-UnityOpenXRProbe.ps1
scripts/Test-OpenXRDepth.ps1
scripts/Test-OpenXRProbeLoader.ps1
scripts/Test-UnityMatchedDepthEvidence.ps1
scripts/Test-UnityOpenXRProbe.ps1
scripts/Test-UnityOpenXRProbeReport.ps1
src/OpenXRBuiltInEyes.cs
src/OpenXRD3D11Depth.cs
src/OpenXRD3D11Frame.cpp
src/OpenXRD3D11Frame.h
src/OpenXRD3D11Handoff.cpp
src/OpenXRD3D11Handoff.h
src/OpenXRD3D11Host.cpp
src/OpenXRD3D11Host.cs
src/OpenXRD3D11Instance.cpp
src/OpenXRD3D11Instance.h
src/OpenXRD3D11Scheduler.cs
src/OpenXRD3D11Session.cpp
src/OpenXRD3D11Session.h
src/OpenXRD3D11Transfer.cpp
src/OpenXRD3D11Transfer.h
src/OpenXRFrame.cpp
src/OpenXRFrame.h
src/OpenXRInstance.h
src/UnityVRInjector.csproj
tests/OpenXRBuiltInSurface.cs
tests/OpenXRDepthContract.cs
tests/OpenXRProbeRefusalContract.cs
tests/native/OpenXRDepthContract.cpp
tests/native/OpenXRDepthProbe.h
tests/native/OpenXRProbeContract.cpp
tests/native/OpenXRProbeLoader.cpp""".splitlines()
        old = r.CATALOG["historical"]["openxr-depth-71b7ee1"]
        s = dict(subject(*paths), pr=258, head=old["head"])
        route = r.plan(s)
        self.assertEqual(route["route"], "mixed")
        self.assertEqual(route["exclusive"], ["openxr-depth"])
        self.assertEqual(route["tests"], ["controller", "depth-evidence", "depth-warp",
                         "integrity", "links", "probe-compile", "probe-loader", "probe-report", "syntax"])
        self.assertEqual(r.exclusive_test(s, digest(route), "openxr-depth")["resource"], "gpu")
        self.assertIsNone(r.exclusive_test(s, digest(route), "openxr-actions"))
        self.assertEqual(r.plan(dict(s, head="f"*40))["route"], "mixed")
        shared = subject("diagnostics/UnityOpenXR/OpenXRProbe.cs", "scripts/Test-UnityOpenXRProbe.ps1")
        self.assertEqual(r.plan(shared)["tests"], ["probe-compile", "probe-report", "syntax"])
        self.assertEqual(r.plan(shared)["exclusive"], [])
        actions = r.CATALOG["historical"]["openxr-actions-62d4912"]
        self.assertEqual(r.plan(dict(shared, pr=291, head=actions["head"]))["route"], "triage")

    def test_reviewed_feature_paths_survive_main_refresh_without_evidence_reuse(self):
        cases = {
            258: ("openxr-depth", ["controller", "depth-evidence", "depth-warp", "integrity", "links",
                                  "probe-compile", "probe-loader", "probe-report", "syntax"]),
            286: ("chart-restart", ["chart-offline", "controller", "integrity", "links", "syntax"]),
            291: ("openxr-actions", ["actions-offline", "controller", "integrity", "links",
                                    "probe-compile", "probe-loader", "probe-report", "syntax"]),
            292: ("v5-mono", ["controller", "integrity", "links", "syntax", "v5-camera", "v5-copy-warp", "v5-mono-offline", "v5-transport"]),
        }
        for pr, (exclusive, tests) in cases.items():
            with self.subTest(pr=pr):
                feature = r.FEATURES[str(pr)]
                old = dict(subject(*feature["paths"]), pr=pr)
                new = dict(old, base="e"*40, head="f"*40)
                for candidate in (old, new):
                    route = r.plan(candidate)
                    self.assertEqual(route["route"], "mixed")
                    self.assertEqual(route["exclusive"], [exclusive])
                    self.assertEqual(route["tests"], tests)
                self.assertNotEqual(digest(r.plan(new)), digest(r.plan(old)))
                self.assertFalse(r.evaluate(new, **decisions(old))["ready"])
                fresh = decisions(new)
                fresh["exclusive"] = fresh["pins"]["exclusive"] = {}
                self.assertEqual(r.evaluate(new, **fresh)["reasons"], ["EXCLUSIVE_REQUIRED"])
                unnamed = dict(new, paths=["docs/new-scope.md"])
                self.assertEqual(r.plan(unnamed)["route"], "triage")
                expanded = dict(new, paths=sorted(new["paths"] + ["src/Unreviewed.cs"]))
                self.assertEqual(r.plan(expanded)["route"], "triage")

    def test_additional_exclusive_obligations_remain_visible_in_triage(self):
        paths = r.FEATURES["291"]["paths"] + ["src/OpenXRD3D11Depth.cs", GPU]
        route = r.plan(dict(subject(*paths), pr=291))
        self.assertEqual(route["route"], "triage")
        self.assertEqual(route["exclusive"], ["openxr-actions", "openxr-depth", "v5-mono"])

    @patch.object(Path, "is_file", return_value=True)
    def test_local_action_and_binding_fixtures_require_each_contract_line(self, _):
        markers = [b"PASS independent local component compile against the managed injector and Unity references",
                   b"PASS local component stereo, isolation, cancellation and receipt controls",
                   b"PASS game-bound action suggestions and sticky cancellation"]
        for profile in (1, 2):
            markers.extend([
                f"PASS West/Confirm jitter, cancellation and reconnect profile={profile} receipts=17".encode(),
                b"JITTER_HOST drained pairs=22 events=17 peer=0",
                b"OPENXR_ACTION native syncs=23 poses=92 spaces=4",
            ])
        for invalid in (markers + markers[-3:], markers[:-3] + markers[3:6], markers[:3] + markers[6:] + markers[3:6]):
            with patch.object(openxr_offline, "run_check", return_value=b"\n".join(invalid)), self.assertRaises(ValueError):
                openxr_offline.run("actions-offline")
        for missing in markers:
            partial = b"\n".join(line for line in markers if line != missing)
            with patch.object(openxr_offline, "run_check", return_value=partial), self.assertRaises(ValueError):
                openxr_offline.run("actions-offline")
        with patch.object(openxr_offline, "run_check", return_value=b"\n".join(markers)):
            self.assertIn(markers[0], openxr_offline.run("actions-offline"))

    @patch.object(Path, "is_file", return_value=False)
    def test_actions_worker_uses_only_fixed_offline_commands(self, _):
        outputs = [b"\n".join(markers) for _, _, markers in openxr_offline.ACTION_CHECKS]
        with patch.object(openxr_offline.shutil, "which", return_value=str(Path(sys.executable).resolve())), \
             patch.object(openxr_offline.subprocess, "check_output", side_effect=outputs) as run:
            self.assertEqual(openxr_offline.run("actions-offline"), b"\n".join(outputs))
            commands = [call.args[0][1:] for call in run.call_args_list]
            self.assertEqual(commands[0], ["-NoProfile", "-NonInteractive", "-File", "scripts/Test-OpenXRActionHost.ps1"])
            self.assertEqual(commands[3][-2:], ["-IncludeScheduler", "-IncludePoseSdk"])
            self.assertEqual(len(commands), 6)
            self.assertTrue(all("-RunPlayer" not in command for command in commands))

    def test_package_layouts_use_release_controller(self):
        path = "tests/test_profile_packages.py"
        route = r.plan(subject(path))
        self.assertEqual(route["route"], "repo")
        self.assertLess(route["tests"].index("profile-build"), route["tests"].index("profile-packages"))
        self.assertEqual(r.CATALOG["tests"]["profile-packages"]["argv"], ["python", "-B", path])

    def test_shipped_interop_builds_release_controller_before_inspection(self):
        catalog = r.CATALOG["tests"]
        self.assertEqual(catalog["profile-build"]["argv"][:5],
                         ["dotnet", "build", "controller/UGEVR.Controller", "-c", "Release"])
        self.assertEqual(catalog["shipped-interop"]["argv"],
                         ["python", "-B", "tests/test_il2cpp_admission.py"])
        for path in ("scripts/inspect_il2cpp.py", "tests/test_il2cpp_admission.py",
                     "scripts/il2cpp_declarations.py", "diagnostics/UnityIl2CppStereo/generated_core.py"):
            with self.subTest(path=path):
                route = r.plan(subject(path))
                self.assertEqual(route["route"], "repo")
                self.assertLess(route["tests"].index("profile-build"), route["tests"].index("shipped-interop"))
                self.assertEqual(route["exclusive"], [])

    def test_retained_il2cpp_probe_covers_shared_reader_without_launch(self):
        for path in ("diagnostics/UnityIl2Cpp/replay.py", "diagnostics/UnityIl2Cpp/test_probe.py",
                     "diagnostics/UnityIl2CppStereo/generated_core.py"):
            with self.subTest(path=path):
                route = r.plan(subject(path))
                self.assertEqual(route["route"], "repo")
                self.assertIn("il2cpp-probe-replay", route["tests"])
                self.assertEqual(route["exclusive"], [])

    def test_sleep_eye_controls_and_separate_player(self):
        player = ("OpenXRSleepEyes.cs", "ReadSleepEyes.ps1")
        for name in player + ("SleepEyeChecks.cs", "TestSleepEyes.ps1"):
            with self.subTest(name=name):
                route = r.plan(subject("diagnostics/UnityOpenXR/Sleep/" + name))
                self.assertEqual(route["route"], "mixed" if name in player else "repo")
                self.assertIn("sleep-eyes-offline", route["tests"])
                self.assertEqual(route["exclusive"], ["openxr-sleep"] if name in player else [])

    def test_local_input_components_require_a_separate_player(self):
        for name in ("LocalInputProbe.cs", "LocalRecipient.cs"):
            with self.subTest(name=name):
                route = r.plan(subject("diagnostics/UnityLocalInput/" + name))
                self.assertEqual(route["route"], "mixed")
                self.assertIn("local-input-offline", route["tests"])
                self.assertEqual(route["exclusive"], ["local-input-player"])

    def test_panel_coverage_shader_requires_both_checks(self):
        route = r.plan(subject("diagnostics/UnityPanelNavigation/ScreenCameraCoverage.shader"))
        self.assertEqual(route["route"], "mixed")
        self.assertIn("panel-navigation-offline", route["tests"])
        self.assertEqual(route["exclusive"], ["panel-navigation-d3d11"])

    def test_local_input_replay_is_offline(self):
        for name in ("verify.py", "test_verify.py"):
            with self.subTest(name=name):
                route = r.plan(subject("diagnostics/UnityLocalInput/" + name))
                self.assertEqual(route["route"], "repo")
                self.assertEqual(route["tests"], ["local-input-replay", "syntax"])
                self.assertEqual(route["exclusive"], [])

    def test_local_input_vector_sources_have_narrow_offline_routes(self):
        for name in ("BackendContracts.cs", "LocalVectorScenario.cs", "Prepare.ps1"):
            with self.subTest(name=name):
                route = r.plan(subject("diagnostics/UnityLocalInput/" + name))
                self.assertEqual(route["route"], "repo")
                self.assertIn("local-input-offline", route["tests"])
                self.assertEqual(route["exclusive"], [])
        for name in ("verify_vector.py", "test_verify_vector.py"):
            with self.subTest(name=name):
                route = r.plan(subject("diagnostics/UnityLocalInput/" + name))
                self.assertEqual(route["route"], "repo")
                self.assertEqual(route["tests"], ["local-input-vector-replay", "syntax"])
                self.assertEqual(route["exclusive"], [])

    def test_v7_queue_controls_and_separate_player(self):
        player = ("BuildQueue.cs", "Flight.h", "Prepare.ps1", "Probe.cpp", "QueueProbe.cs", "observe.py")
        for name in player + ("Checks.cpp", "check_offline.py", "test_observe.py"):
            with self.subTest(name=name):
                route = r.plan(subject("diagnostics/UnityV7Queue/" + name))
                self.assertEqual(route["route"], "mixed" if name in player else "repo")
                self.assertIn("v7-queue-offline", route["tests"])
                self.assertEqual(route["exclusive"], ["v7-queue-player"] if name in player else [])

    def test_contributor_reference_checks_preserve_release_and_mixed_routes(self):
        paths = ["scripts/Build-Contributor.ps1", "tests/ContributorBuild/Test-PhysicsReference.ps1"]
        for path in paths:
            with self.subTest(path=path):
                route = r.plan(subject(path))
                self.assertEqual(route["route"], "repo")
                self.assertEqual(route["tests"], ["release-candidate", "syntax"])
                self.assertEqual(route["exclusive"], [])
        mixed = r.plan(subject(*paths, "tests/test_il2cpp_admission.py", GPU))
        self.assertTrue({"release-candidate", "profile-build", "shipped-interop"} <= set(mixed["tests"]))
        self.assertIn("v5-mono", mixed["exclusive"])

    def test_profile_replay_runs_offline_without_replacing_live_checks(self):
        paths = ["diagnostics/replay_headset_profiles.py", "tests/test_headset_profile_replay.py"]
        for path in paths:
            with self.subTest(path=path):
                route = r.plan(subject(path))
                self.assertEqual(route["route"], "repo")
                self.assertEqual(route["tests"], ["profile-replay", "syntax"])
                self.assertEqual(route["exclusive"], [])
        self.assertEqual(r.CATALOG["tests"]["profile-replay"]["argv"],
                         ["python", "-B", "-m", "unittest", "discover", "-s", "tests",
                          "-p", "test_headset_profile_replay.py"])
        mixed = r.plan(subject(*paths, "scripts/Test-HeadsetProfiles.ps1"))
        self.assertIn("profile-replay", mixed["tests"])
        self.assertIn("refused-headset-offline", mixed["tests"])
        self.assertEqual(mixed["exclusive"], ["profile-readback"])

    def test_refused_headset_routes_as_repo_only_without_changing_boot_hold(self):
        paths = ["scripts/RefusedHeadset.ps1", "scripts/Test-BootOwnership.ps1", "scripts/Test-RefusedHeadset.ps1"]
        for changed in ([paths[0]], [paths[1]], [paths[2]], paths):
            route = r.plan(dict(subject(*changed), pr=332))
            self.assertEqual(route["route"], "repo")
            self.assertEqual(route["tests"], ["refused-headset-offline", "syntax"])
            self.assertEqual(route["exclusive"], [])
        boot = subject(*paths, "scripts/Invoke-IsolatedBootCheck.ps1")
        self.assertEqual(r.plan(boot)["exclusive"], ["isolated-boot"])
        self.assertIn("HOLD", r.evaluate(boot, **decisions(boot))["reasons"])

    def test_profile_and_shutdown_paths_require_behavior_even_when_changed_alone(self):
        paths = [
            "scripts/Invoke-OneShotProfileReadback.ps1",
            "scripts/Stop-OneShotProfileHeadset.ps1",
            "scripts/Stop-RefusedTestHeadset.ps1",
            "scripts/Stop-SmokeHeadset.ps1",
            "scripts/Test-HeadsetProfiles.ps1",
            "scripts/Test-SmokeShutdown.ps1",
        ]
        live = {
            "scripts/Invoke-OneShotProfileReadback.ps1",
            "scripts/Stop-OneShotProfileHeadset.ps1",
            "scripts/Test-HeadsetProfiles.ps1",
        }
        for path in paths:
            with self.subTest(path=path):
                route = r.plan(subject(path))
                self.assertEqual(route["route"], "mixed" if path in live else "repo")
                self.assertIn("refused-headset-offline", route["tests"])
                self.assertEqual(route["exclusive"], ["profile-readback"] if path in live else [])
        candidate = subject(*paths)
        key = digest(r.plan(candidate))
        task = r.exclusive_test(candidate, key, "profile-readback")
        self.assertEqual(task["resource"], "singleton")
        self.assertEqual(task["argv"], [])
        self.assertIsNone(r.exclusive_test(candidate, key, "isolated-boot"))
        self.assertIsNone(r.exclusive_test(candidate, "d"*64, "profile-readback"))
        self.assertEqual(r.plan(subject(*paths))["tests"],
                         ["evidence", "refused-headset-offline", "saves", "syntax"])
        self.assertEqual(r.plan(subject(*paths, "scripts/UnknownProfile.ps1"))["route"], "triage")
        boot = subject(*paths, "scripts/Invoke-IsolatedBootCheck.ps1")
        self.assertIn("HOLD", r.evaluate(boot, **decisions(boot))["reasons"])

    def test_refused_headset_requires_all_six_fixed_offline_checks(self):
        name = "refused-headset-offline"
        checks = openxr_offline.REFUSED_HEADSET_CHECKS
        outputs = [b"\n".join(markers) for _, markers in checks]
        with patch.object(openxr_offline.shutil, "which", return_value=sys.executable), \
             patch.object(openxr_offline.subprocess, "check_output", side_effect=outputs) as run:
            self.assertEqual(openxr_offline.run(name), b"\n".join(outputs))
            self.assertEqual([call.args[0] for call in run.call_args_list],
                             [[sys.executable, "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass",
                               "-File", script] for script, _ in checks])
            self.assertEqual(len(checks), 6)
        for failed, (_, markers) in enumerate(checks):
            for bad in (b"", b"\n".join(markers[1:]), subprocess.CalledProcessError(1, "fixture", outputs[failed])):
                with self.subTest(check=failed, output=bad), \
                     patch.object(openxr_offline.shutil, "which", return_value=sys.executable), \
                     patch.object(openxr_offline.subprocess, "check_output",
                                  side_effect=[*outputs[:failed], bad]) as run:
                    with self.assertRaises((ValueError, subprocess.CalledProcessError)):
                        openxr_offline.run(name)
                    self.assertEqual(run.call_count, failed + 1)

    def test_scripted_gamma_preserves_offline_checks_and_requires_exact_pr_head(self):
        coverage = {
            "d3d11-frame-warp": ["tests/native/OpenXRD3D11FrameContract.cpp"],
            "d3d11-scheduler-warp": ["tests/native/OpenXRD3D11HostContract.cpp"],
            "probe-color-report": ["scripts/Read-UnityOpenXRColor.ps1", "scripts/Test-UnityOpenXRColorReport.ps1"],
        }
        for name, paths in coverage.items():
            self.assertEqual(r.CATALOG["tests"][name]["paths"], paths)
            for path in paths:
                self.assertIn(name, r.plan(subject(path))["tests"])

        check = "openxr-scripted-gamma-d3d11"
        self.assertEqual(r.CATALOG["tests"][check], dict(resource="gpu", argv=[], paths=[], held=False))
        paths = [p for group in coverage.values() for p in group]
        paths.extend(("src/OpenXRD3D11Instance.cpp", "tests/OpenXRBuiltInSurface.cs",
                      "diagnostics/UnityOpenXR/OpenXRProbe.cs", "diagnostics/steamxr_evidence.py",
                      "docs/openxr-d3d11-host.md"))
        s = dict(subject(*paths), pr=707, head="a10e6dc6cbc3d301003b5559daec0b3845dfed21")
        plan = r.plan(s)
        self.assertEqual(plan["route"], "mixed")
        self.assertEqual(plan["exclusive"], [check])
        self.assertEqual(plan["tests"], sorted(set(coverage) | {
            "controller", "depth-warp", "evidence", "integrity", "links",
            "probe-compile", "probe-loader", "probe-report", "syntax",
        }))
        self.assertIsNotNone(r.exclusive_test(s, digest(plan), check))

        stale = dict(s, head="a10e6dc6" + "f"*32)
        unrelated = dict(s, pr=999990)
        self.assertEqual(r.plan(stale)["route"], "triage")
        for invalid in (stale, unrelated):
            other_plan = r.plan(invalid)
            self.assertEqual(other_plan["exclusive"], [])
            self.assertIsNone(r.exclusive_test(invalid, digest(other_plan), check))
        self.assertIsNone(r.exclusive_test(s, digest(r.plan(stale)), check))

    def test_exact_history_and_held_jobs(self):
        jobs = r.CATALOG["historical"]
        self.assertEqual({row["pr"] for row in jobs.values()}, {234, 239, 245, 246, 258, 286, 291, 292, 303, 705, 707})
        held = set()
        for request, old in jobs.items():
            feature = r.FEATURES.get(str(old["pr"]))
            s = dict(subject(*(feature["paths"] if feature else ["docs/history.md"])),
                     pr=old["pr"], head=old["head"])
            key = digest(r.plan(s))
            selected = r.exclusive_test(s, key, old["test"])
            if old["pr"] in (234, 303):
                held.add(request)
                self.assertIsNone(selected)
                self.assertIn("HOLD", r.evaluate(s, **decisions(s))["reasons"])
            else:
                self.assertEqual(selected["resource"], "gpu")
                self.assertEqual(selected["argv"], [])
            self.assertIsNone(r.exclusive_test(s, "d"*64, old["test"]))
            self.assertIsNone(r.exclusive_test(s, key, "links"))
        self.assertEqual(held, {"isolated-boot-c25dfda", "firewatch-mono-calibration-e956c17"})

    def test_no_self_exemption_or_stale_subject(self):
        s = subject(CODE, GPU)
        approved = decisions(s)
        for override in [dict(paths=[CODE]),dict(paths=[GPU]),dict(pr=1),dict(base="e"*40),
                         dict(head="e"*40),dict(head_ref="other"),dict(dependencies={}),
                         dict(repo="fork/project"),dict(skip=[GPU]),dict(paths=[]),
                         dict(paths=[CODE,CODE]),dict(head_ref="trial/proof")]:
            self.assertFalse(r.evaluate(dict(s, **override), **approved)["ready"])
        for path in ("docs/../test.md", "unknown/task.py", "docs/agents/review-trial-v3.md"):
            bad = subject(CODE, path)
            self.assertFalse(r.evaluate(bad, **decisions(bad))["ready"])
        with patch.dict(r.CATALOG["tests"], {"controller":dict(r.CATALOG["tests"]["controller"],argv=[])}):
            self.assertFalse(r.evaluate(s, **approved)["ready"])

    def test_forged_review_or_worker_outcomes(self):
        s = subject(CODE)
        for change in (dict(exit_code=False),dict(exit_code=1),dict(argv_sha256="0"*64),
                       dict(output_sha256=""),dict(skipped=True)):
            args = decisions(s)
            args["outcomes"]["results"]["controller"].update(change)
            args["pins"]["outcomes"] = digest(args["outcomes"])
            self.assertFalse(r.evaluate(s, **args)["ready"])
        for item in ("review", "outcomes"):
            args = decisions(s)
            args["pins"][item] = "0"*64
            self.assertFalse(r.evaluate(s, **args)["ready"])
        args = decisions(s)
        args["review"]["actor"] = args["reviewer"] = args["author"]
        args["pins"]["review"] = digest(args["review"])
        self.assertFalse(r.evaluate(s, **args)["ready"])
        args = decisions(s)
        args["exclusive"] = decisions(subject(GPU))["exclusive"]
        self.assertFalse(r.evaluate(s, **args)["ready"])

    def test_mixed_requires_both_and_current_exclusive_attempt(self):
        for s in (subject(GPU), subject(GPU,CODE)):
            good = decisions(s)
            name = "v5-mono"
            self.assertFalse(r.evaluate(s, **dict(good, exclusive={}))["ready"])
            for change in (dict(scope="other"),dict(attempt=0),dict(verdict="held"),
                           dict(validator="reviewer"),dict(validator="author"),
                           dict(evidence_sha256=""),dict(plan_sha256="a"*64)):
                args = deepcopy(good)
                args["exclusive"][name].update(change)
                args["pins"]["exclusive"][name] = digest(args["exclusive"][name])
                self.assertFalse(r.evaluate(s, **args)["ready"])
            for change in (dict(attempt=1),dict(request_sha256="8"*64),dict(evidence_sha256="7"*64)):
                args = deepcopy(good)
                args["exclusive"][name].update(change)
                self.assertFalse(r.evaluate(s, **args)["ready"])
        del good["outcomes"]["results"]["controller"]
        good["pins"]["outcomes"] = digest(good["outcomes"])
        self.assertFalse(r.evaluate(s, **good)["ready"])

    def test_registered_canary_cannot_be_reprojected(self):
        head = "d81662212daac6e32041feb058c204438073e3b1"
        for change in (dict(pr=319), dict(head=head), dict(base=head), dict(dependencies={"gate":head})):
            with self.assertRaises(ValueError):
                r.plan(dict(subject(CODE), **change))
        s = dict(subject(r.CANARY_PATH), head_ref=r.CANARY_REF, dependencies={})
        with self.assertRaises(ValueError):
            r.canary_plan(s, digest(s))
        for value in r.single_app.TRIAL_EVIDENCE:
            args = decisions(subject(CODE))
            args["outcomes"]["results"]["controller"]["output_sha256"] = value
            args["pins"]["outcomes"] = digest(args["outcomes"])
            self.assertFalse(r.evaluate(subject(CODE), **args)["ready"])

    @patch.object(r, "CANARY_PATH", "docs/agents/review-trial-synthetic.md")
    def test_canary_never_enters_production(self):
        s = dict(subject(r.CANARY_PATH), head_ref=r.CANARY_REF, dependencies={})
        args = decisions(s, True)
        self.assertTrue(r.evaluate_canary(s, digest(s), **args)["ready"])
        self.assertFalse(r.evaluate(s, **args)["ready"])
        self.assertFalse(r.evaluate_canary(s, "e"*64, **args)["ready"])
        for override in (dict(paths=[CODE]),dict(head_ref="worker/other"),dict(dependencies={"x":"d"*40})):
            bad = dict(s, **override)
            self.assertFalse(r.evaluate_canary(bad, digest(bad), **args)["ready"])

    def test_hosted_requires_separate_workflow_identity_policy(self):
        s = subject(CODE)
        catalog = dict(r.CATALOG, hosted=["check"])
        with patch.object(r,"CATALOG",catalog), patch.object(r,"CATALOG_SHA256",digest(catalog)):
            args = decisions(s)
            row = dict(plan_sha256=digest(r.plan(s)), run_id=1, job_id=2, conclusion="success")
            args["hosted"]["check"] = row
            args["pins"]["hosted"]["check"] = digest(row)
            self.assertFalse(r.evaluate(s, **args)["ready"])


class Worker(unittest.TestCase):
    def test_dial_requires_reference_prelink_model_and_replay(self):
        lines = [b"REFERENCE ONLY player and editor sources compiled.",
                 b"PRELINK reference types, dial signatures and linker declarations passed",
                 b"SIMULATED metadata and matching unload, destruction, same-ID replacement passed",
                 b"Ran 3 tests in 0.01s", b"OK"]
        with patch.object(openxr_offline.shutil, "which", return_value=sys.executable), \
                patch.object(subprocess, "check_output") as run:
            run.return_value = b"\n".join(lines)
            openxr_offline.run("il2cpp-dial-offline")
            self.assertEqual(run.call_args.args[0][-2:], ["-File", "diagnostics/UnityIl2CppDial/Test.ps1"])
            for bad in [lines[:i] + lines[i+1:] for i in range(len(lines))] + [
                    lines[:-2] + [b"Ran 2 tests in 0.01s", b"OK"], lines[:-1] + [b"OK (skipped=1)"]]:
                run.return_value = b"\n".join(bad)
                with self.assertRaises(ValueError):
                    openxr_offline.run("il2cpp-dial-offline")

    def test_scaled_depth_loader_requires_all_four_cases_only_with_fixture(self):
        legacy = [b"valid: submitted=8"] + [b"depth-" + case + b": valid=8" for case in
                 (b"valid", b"float", b"refused", b"swapped", b"forward", b"expired")]
        scaled = [b"depth-scale-" + case + b": valid=" + count + b" error=0"
                  for case, count in ((b"valid", b"8"), (b"identity", b"0"),
                                      (b"baked", b"0"), (b"no-skip", b"8"))]
        with patch.object(openxr_offline.shutil, "which", return_value=sys.executable), \
                patch.object(Path, "is_file", return_value=True) as present, \
                patch.object(subprocess, "check_output") as run:
            run.return_value = b"\n".join(legacy + scaled)
            openxr_offline.run("probe-loader")
            for line in scaled:
                run.return_value = b"\n".join(legacy + [x for x in scaled if x != line])
                with self.assertRaises(ValueError):
                    openxr_offline.run("probe-loader")
            present.side_effect = [True, False]
            run.return_value = b"\n".join(legacy)
            openxr_offline.run("probe-loader")

    def test_offline_probe_commands_have_no_player_switch_and_require_output(self):
        for name, (script, markers) in openxr_offline.CHECKS.items():
            argv = r.CATALOG["tests"][name]["argv"]
            self.assertEqual(argv, ["python", "-I", "-S", "-B", worker.OFFLINE, name])
            with patch.object(openxr_offline.shutil, "which", return_value=sys.executable), \
                    patch.object(Path, "is_file", return_value=False), \
                    patch.object(subprocess, "check_output", return_value=b"\n".join(markers)) as run:
                openxr_offline.run(name)
                self.assertEqual(run.call_args.args[0][1:],
                                 ["-NoProfile", "-NonInteractive", "-File", f"scripts/{script}.ps1"])
                run.return_value = b"success"
                with self.assertRaises(ValueError):
                    openxr_offline.run(name)
        with self.assertRaises(KeyError):
            openxr_offline.run("-RunPlayer")

    def test_reject_skips_failures_and_empty_runs(self):
        for raw, code in [(b"Ran 0 tests in 1s\nOK",0), (b"Ran 1 test in 1s\nOK (skipped=1)",0),
                          (b"Ran 1 test in 1s\nOK",1), (b"success",0)]:
            with patch.object(subprocess,"run",return_value=subprocess.CompletedProcess([],code,raw)):
                with self.assertRaises(ValueError):
                    worker.command_output(["python","-B","-m","unittest","tests"])

    def test_inspection_route_is_repo_only_and_separate_from_profiles(self):
        name = "installed-player-inspection"
        task = r.CATALOG["tests"][name]
        route = r.plan(subject("controller/UGEVR.Controller/LoaderProduct.cs", "tests/test_inspect_cli.py"))
        self.assertEqual(route["route"], "repo")
        self.assertIn(name, route["tests"])
        self.assertEqual(route["exclusive"], [])
        self.assertNotIn("profile-cli", route["tests"])
        self.assertNotIn(name, r.plan(subject("tests/test_profiles_cli.py"))["tests"])
        self.assertEqual(task["argv"], ["python", "-I", "-S", "-B", worker.INSPECTION])
        with patch.object(subprocess, "run", return_value=subprocess.CompletedProcess([], 0, b"inspection")) as call:
            self.assertEqual(worker.command_output(task["argv"]), b"inspection")
            self.assertEqual(call.call_args.args[0][4], str(worker.ROOT / worker.INSPECTION))

    def test_inspection_no_skip_requires_all_cases_successful(self):
        for count, skipped, expected_failures in [(0, [], []), (1, [], []),
                                                   (2, [("case", "missing zip")], []), (2, [], ["case"])]:
            result = unittest.TestResult()
            result.testsRun = count
            result.skipped.extend(skipped)
            result.expectedFailures.extend(expected_failures)
            with self.assertRaises(ValueError):
                inspection_offline.require_full_result(result, 2)
        result = unittest.TestResult()
        result.testsRun = 2
        inspection_offline.require_full_result(result, 2)

    def test_inspection_loader_cases_must_be_collected(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            fixture = root / inspection_offline.SUITE
            fixture.parent.mkdir()
            methods = "".join(f"    def {name}(self): pass\n"
                              for name in sorted(inspection_offline.REQUIRED_CASES))
            complete = "import unittest\nclass Inspect(unittest.TestCase):\n" + methods
            fixture.write_text(complete, encoding="utf-8")
            suite = inspection_offline.load_suite(root)
            self.assertEqual(suite.countTestCases(), len(inspection_offline.REQUIRED_CASES))

            fixture.write_text(complete + "\ndef load_tests(loader, tests, pattern):\n"
                               "    return unittest.TestSuite(list(list(tests)[0])[:-1])\n",
                               encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "Custom inspection load_tests"):
                inspection_offline.load_suite(root)

    def test_inspection_archive_pin_refuses_unknown_bytes(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp).resolve()
            path = root / inspection_offline.ARCHIVE
            path.parent.mkdir()
            with self.assertRaises(FileNotFoundError):
                inspection_offline.verify_archive(root)
            path.write_bytes(b"short")
            with self.assertRaisesRegex(ValueError, "archive size"):
                inspection_offline.verify_archive(root)
            path.write_bytes(b"\0" * inspection_offline.ARCHIVE_BYTES)
            with self.assertRaisesRegex(ValueError, "archive SHA-256"):
                inspection_offline.verify_archive(root)

    def test_worker_from_separate_base_recomputes_diff_and_rejects_catalog_override(self):
        with tempfile.TemporaryDirectory() as tmp:
            directory = Path(tmp)
            def git(*args):
                return subprocess.check_output(["git",*args],cwd=directory).decode().strip()
            git("init","-q")
            git("config","user.name","Fixture")
            git("config","user.email","fixture@example.invalid")
            for name in ("worker.py","policy.py","replay.py","routing.py","single_app.py","openxr_offline.py","inspection_offline.py",
                         "catalog.json","trial_exclusions.json"):
                target = directory/"tools/pr_readiness"/name
                target.parent.mkdir(parents=True,exist_ok=True)
                target.write_bytes((Path(__file__).parent/name).read_bytes())
            for name in ("tools/validation_queue/publisher/__init__.py","docs/validation.json"):
                target = directory/name
                target.parent.mkdir(parents=True,exist_ok=True)
                target.write_bytes((worker.ROOT/name).read_bytes())
            git("add","docs/validation.json")
            git("commit","-qm","before policy files")
            fork = git("rev-parse","HEAD")
            git("add",".")
            git("commit","-qm","trusted base")
            base = git("rev-parse","HEAD")
            def run():
                head = git("rev-parse","HEAD")
                return subprocess.run([sys.executable,"-I","-S","-B",str(worker.ROOT/"tools/pr_readiness/worker.py"),
                                       "--author","fixture","--head",head,"--pr","999990","--base",base,
                                       "--head-ref","worker/fixture"],capture_output=True,cwd=directory)
            git("checkout","-q","--detach",fork)
            (directory/"docs/test.md").write_text("[result](validation.json)")
            git("add",".")
            git("commit","-qm","documentation")
            result = run()
            self.assertEqual(result.returncode,0,result.stderr)
            data = json.loads(result.stdout)
            self.assertEqual(data["subject"]["paths"],["docs/test.md"])
            self.assertEqual(set(data["outcomes"]["results"]),{"links","integrity"})
            (directory/"docs/test.md").write_text("[broken](missing.md)")
            self.assertNotEqual(run().returncode,0)
            git("restore","docs/test.md")
            git("checkout","-q","--detach",base)
            git("rm","tools/pr_readiness/trial_exclusions.json")
            git("commit","-qm","remove registry")
            self.assertNotEqual(run().returncode,0)
            git("checkout","-q","--detach",base)
            (directory/"tools/pr_readiness/catalog.json").write_text("{}")
            git("commit","-qam","attempt to exempt checks")
            rejected = run()
            self.assertNotEqual(rejected.returncode,0)
            self.assertFalse(rejected.stdout)
