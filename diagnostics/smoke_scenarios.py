"""Short routes for the two pinned simulator builds. No deployment or runtime ownership."""
import hashlib
from io import BytesIO
import json
import re
from itertools import groupby
import time

import numpy as np
import yaml
from PIL import Image

if __package__:
    from . import hmd_profiles
    from .compare_ui_pass import compare
    from .measure_simulated_eyes import completed_captures, correlated_captures, measure, probe_eyes
    from .measure_slice_views import errors as slice_errors
    from .verify_firewatch_continue import check_handoff, check_pause, check_release_readbacks, check_restart_inputs, movement
    from .verify_simulated_gameplay import EXCEPTION_LINE, audit_timeline, outer_cloud_guard
    from .verify_outer_world import check_pressure, sample_region, tip_measurement
    from .verify_simulated_launches import require
else:
    import hmd_profiles
    from compare_ui_pass import compare
    from measure_simulated_eyes import completed_captures, correlated_captures, measure, probe_eyes
    from measure_slice_views import errors as slice_errors
    from verify_firewatch_continue import check_handoff, check_pause, check_release_readbacks, check_restart_inputs, movement
    from verify_simulated_gameplay import EXCEPTION_LINE, audit_timeline, outer_cloud_guard
    from verify_outer_world import check_pressure, sample_region, tip_measurement
    from verify_simulated_launches import require


def check_callbacks(receipt, status):
    """Bind live controller observations to final injector output for a single activation."""
    counters = ("engine_callback_epoch", "engine_thread_id", "engine_update_count", "engine_end_frame_count")
    if not any(key in row for row in (receipt, status) for key in (*counters, "engine_callback_state")):
        return {}

    def count(row, key):
        value = row.get(key)
        if row is receipt:
            require(isinstance(value, str) and re.fullmatch(r"[1-9][0-9]{0,18}", value),
                    f"Invalid launch {key}")
            value = int(value)
        require(type(value) is int and 0 < value <= (2**31-1 if key in ("process_id", "engine_thread_id")
                                                     else 2**63-1), f"Invalid callback {key}")
        return value

    require(receipt.get("run_id") and receipt["run_id"] == status.get("run_id")
            and count(receipt, "process_id") == count(status, "process_id")
            and receipt.get("injector_status") == "fresh" and receipt.get("process_identity") == "matched",
            "Callback owner mismatch")
    require(receipt.get("engine_callback_state") == "running" and status.get("engine_callback_state") == "stopped"
            and all(receipt.get(key) == "true" and status.get(key) is False
                    for key in ("engine_ready", "runtime_ready", "rendering_active")),
            "Missing callback readiness or terminal withdrawal")
    for key in counters[:2]:
        require(count(receipt, key) == count(status, key), f"Changed {key}")
    updates = count(status, "engine_update_count") - count(receipt, "engine_update_count")
    frames = count(status, "engine_end_frame_count") - count(receipt, "engine_end_frame_count")
    require(count(receipt, "engine_update_count") >= 2 and updates > 0 and frames > 0
            and count(status, "submitted_pairs") > count(receipt, "submitted_pairs"),
            "Missing recurring callbacks or submission progress")
    return dict(callbackUpdates=updates, callbackEndFrames=frames)


def check_outer_release(log, *, tracking_loss=False, camera_recovery=False):
    """Require a separate clean release for each admitted analog gamepad."""
    reasons = ["tracking_lost", "session_disabled"] if tracking_loss else ["session_disabled"]
    if camera_recovery:
        reasons.insert(0, "camera_lost")
    states = [[] for _ in reasons]
    current = 0
    for line in log.splitlines():
        if "INPUT_DIAGNOSTIC profile=" not in line:
            continue
        fields = dict(re.findall(r"(\w+)=(\S*)", line))
        if current+1 < len(reasons) and fields["resumeCount"] == str(current+1):
            current += 1
        require(fields["profile"] == "outer-1.4.1-dual-hand-right-menu-trigger-south-analog-v1"
                and fields["resumeCount"] == str(current) and fields["resumed"] == str(current > 0),
                "Unexpected analog input owner or restart")
        state = fields["status"]
        states[current].append(state)
        if state == "releasing" and camera_recovery:
            require(fields.get("reason") == reasons[current], "Unexpected release cause")
        if state == "complete":
            cleanup, *counts = fields["cleanup"].split(";")
            ownership = dict(x.split("=", 1) for x in counts)
            require(fields["reason"] == reasons[current] and fields["neutralObserved"] == "True"
                    and fields["neutralReads"] == fields["requiredNeutralReads"] == "3"
                    and fields["addAttempts"] == fields["releaseAttempts"] == fields["removeAttempts"] == "1"
                    and int(fields["queues"]) > 0 and int(fields["appliedStateSamples"]) > 0
                    and cleanup == "owned_device_and_layout_removed"
                    and ownership["addFailures"] == ownership["removeFailures"] == "0"
                    and ownership["layoutRegisters"] == ownership["layoutRemoves"] == "1",
                    "Unconfirmed gamepad neutral state or cleanup")
    for index, samples in enumerate(states):
        sequence = [state for state, _ in groupby(samples)]
        if sequence[:1] == ["waiting_neutral"]:
            sequence = sequence[1:]
        require(sequence in (["active", "releasing", "complete"], ["active", "complete"]),
                f"Unexpected analog input sequence for gamepad {index}: {sequence[:8]}")


def check_tracking_pause(folder, run_id, pid, pairs, *, f8=False, disable=False):
    require(not (disable and f8), "Conflicting interruption modes")
    stopped_revision = 2 if disable else 0
    restart_revision = 3 if disable else 2
    request = yaml.safe_load((folder/"tracking-request.txt").read_bytes())
    require(request["run_id"] == run_id and int(request["process_id"]) == pid
            and request["injector_status"] == "fresh"
            and request["operation_result"] == ("superseded" if disable else "pending")
            and int(request["requested_revision"]) == 1 and int(request["acknowledged_revision"]) == stopped_revision
            and int(request["submitted_pairs"]) == pairs
            and request["gameplay_input_state"] == ("disabled" if disable else "stopped"),
            "Expected unacknowledged recenter while tracking was lost")
    log = (folder/"input-lifecycle.txt").read_text(encoding="utf8")
    queued = "TRACKING_WAIT revision=1 recenter=position"
    require(log.count(queued) == 1, "Injector did not queue exactly one recenter during loss")
    if disable:
        off = yaml.safe_load((folder/"tracking-disable.txt").read_bytes())
        require(off["run_id"] == run_id and int(off["process_id"]) == pid and off["injector_status"] == "fresh"
                and off["operation_result"] == "acknowledged" and int(off["acknowledged_revision"]) == 2
                and off["rendering_active"] == "false" and off["gameplay_input_state"] == "disabled"
                and int(off["submitted_pairs"]) == pairs and "pairs_at_ack" not in request,
                "Expected a drained disable before pose recovery")
    for phase in ("paused", "returned"):
        status = yaml.safe_load((folder/f"tracking-{phase}.yaml").read_bytes())
        require(status["run_id"] == run_id and status["process_id"] == pid and status["runtime_ready"] is True
                and status["rendering_active"] is False and status["gameplay_input_state"] == "disabled"
                and status["acknowledged_revision"] == stopped_revision
                and (status.get("cancelled_revision") == 1 if f8 else "cancelled_revision" not in status)
                and status["submitted_pairs"] == pairs
                and (status["last_error"] == "" if disable else
                     status["last_error"].startswith("command: F8 cancelled" if f8 else "tracking: VR paused")),
                f"Invalid pause snapshot at {phase}")
    probe = json.loads((folder/"tracking-probe.json").read_bytes())
    require(probe["valid"] is True and probe["connected"] is True and probe["focusProcess"] == pid
            and probe["serial"] == "unityvr-diagnostic-simulated-hmd-001", "Expected valid simulated pose after timeout")
    timeline = yaml.safe_load((folder/"injector-timeline.yaml").read_bytes())
    transitions = [e for e in timeline["events"] if e["kind"] == "input" and e["generation"] <= 2
                   and e["value"] in ("stopped", "disabled")]
    require([e["value"] for e in transitions] == ["stopped", "disabled"] and
            all(e["revision"] == 0 and e["submitted_pairs"] == pairs for e in transitions),
            "Unexpected submissions or commands during tracking loss")
    seconds = (transitions[1]["ticks"] - transitions[0]["ticks"]) / timeline["ticks_per_second"]
    require(0 < seconds < 4.95 if f8 or disable else 4.95 <= seconds < 6.5, "Unexpected tracking pause deadline")
    for label, revision in (("disabled", stopped_revision), ("enabled", restart_revision), ("resumed", restart_revision)):
        row = yaml.safe_load((folder/f"{label}.txt").read_bytes())
        require(row["run_id"] == run_id and int(row["process_id"]) == pid and row["injector_status"] == "fresh"
                and int(row["acknowledged_revision"]) == revision, f"Unexpected pause revision at {label}")
        if f8:
            require(row.get("cancelled_revision") == "1" if label == "disabled" else "cancelled_revision" not in row,
                    f"Invalid F8 cancellation receipt at {label}")
        if disable and label == "enabled":
            require(row["operation_result"] == "acknowledged" and row["rendering_active"] == "true"
                    and int(row["submitted_pairs"]) > int(row["pairs_at_ack"]) >= pairs,
                    "Expected fresh rendering after controller restart")
        if label == "resumed":
            require(row["rendering_active"] == "true" and int(row["submitted_pairs"]) > pairs,
                    "No submissions after manual enable")
    return seconds


def check_camera_recovery(snapshot, log):
    """Correlate title exit, player camera discovery, stereo recovery and fresh admission."""
    events = snapshot["events"]
    cameras = [i for i, e in enumerate(events) if e["kind"] == "camera"]
    names = re.findall(r"CAMERA selected=(\S+)", log)
    require(len(cameras) == 2 and names == ["Camera", "PlayerCamera"]
            and all(re.fullmatch(r"-?[1-9][0-9]*", str(events[i]["value"])) for i in cameras),
            "Unexpected camera sequence")
    start = next(i for i, e in enumerate(events) if e["kind"] == "input" and e["value"] == "active")
    window = events[start:start+7]
    require(cameras[0] < start and cameras[1] == start+3
            and [(e["kind"], e["value"]) for e in window[:3]] == [
                ("input", "active"), ("session", "runtime_ready"), ("input", "releasing")]
            and [(e["kind"], e["value"]) for e in window[4:]] == [
                ("session", "rendering"), ("input", "waiting"), ("input", "active")],
            "Missing camera release or fresh rendering before readmission")
    require(all(e["generation"] == 1 and e["revision"] == 0 for e in events[cameras[0]:start+7]),
            "Camera recovery crossed runtime generation or command revision")
    first, _, release, camera, render, waiting, resumed = window
    require(first["submitted_pairs"] <= release["submitted_pairs"] == camera["submitted_pairs"]
            < render["submitted_pairs"] <= waiting["submitted_pairs"] < resumed["submitted_pairs"]
            and resumed["ticks"] - render["ticks"] >= 2*snapshot["ticks_per_second"],
            "Insufficient stereo progress or settling after camera loss")
    return resumed["submitted_pairs"] - release["submitted_pairs"]


def check_input_lifecycle(folder, game, pid, *, tracking_loss=False, tracking_pause=False, tracking_f8=False,
                          tracking_disable=False, expected_adapter=None):
    require(not tracking_disable or (tracking_pause and not tracking_f8), "Unexpected tracking disable route")
    require(not tracking_f8 or tracking_pause, "F8 requires the long tracking interruption")
    require(not tracking_pause or (tracking_loss and game == "Firewatch"), "Unexpected tracking pause route")
    receipt = yaml.safe_load((folder/"receipt.yaml").read_bytes())
    require(int(receipt["process_id"]) == pid, "Wrong input receipt owner")
    inputs = []
    snapshot = {}
    timeline = audit_timeline(folder, dict(run=receipt["run_id"], pid=pid), input_events=inputs, snapshot_out=snapshot)
    require(timeline and not any(timeline[k] for k in ("dropped", "write_failures", "exceptions")),
            "Incomplete or faulted input timeline")
    if expected_adapter is not None:
        require(snapshot.get("adapter_mvid") == expected_adapter, "Running injector module differs from package")
    expected = ([(1, "active"), (1, "active"), (2, "disabled"), (3, "active"), (4, "disabled")]
                if game == "Firewatch" else [(1, "active"), (2, "releasing"), (2, "disabled")])
    if tracking_loss:
        if game == "Firewatch":
            expected.insert(2, (1, "stopped"))
        else:
            expected = [(1, "active"), (1, "releasing"), (1, "stopped"), (2, "disabled"),
                        (3, "active"), (4, "releasing"), (4, "disabled")]
        phases = ("lost",) if tracking_pause else ("lost", "returned")
        for phase in phases:
            active = phase == "returned"
            state = yaml.safe_load((folder/f"tracking-{phase}.yaml").read_bytes())
            require(state["run_id"] == receipt["run_id"] and state["process_id"] == pid and
                    state["rendering_active"] is active and state["gameplay_input_state"] == "stopped"
                    and state["acknowledged_revision"] == 0, f"Wrong tracking {phase} state")
            if not active:
                require("tracking: HMD pose" in state["last_error"], "Missing tracking fault")
                pairs = state["submitted_pairs"]
            else:
                require(state["submitted_pairs"] > pairs, "Submission did not resume")
    callbacks = check_callbacks(receipt, yaml.safe_load((folder/"injector-status.yaml").read_bytes()))
    camera_recovery = game == "OuterWilds" and bool(callbacks)
    if camera_recovery:
        expected[1:1] = [(1, "releasing"), (1, "active")]
    require([event for event in inputs if event[1] != "waiting"] == expected
            and inputs[-1] == expected[-1], f"Unexpected input lifecycle {inputs[:10]}")
    log = (folder/"input-lifecycle.txt").read_text(encoding="utf8")
    metrics = dict(inputAdmissions=sum(state == "active" for _, state in inputs),
                   inputReleased=True, timelineEvents=timeline["total"])
    metrics.update(callbacks)
    if expected_adapter is not None:
        metrics["adapterMvid"] = expected_adapter
    if game == "Firewatch":
        check_handoff(log, menu=True, tracking_loss=tracking_loss, timeline=snapshot if callbacks else None)
        check_restart_inputs(folder, require_states=True)
        metrics["neutralReadbacks"] = check_release_readbacks((folder/"release-readback.txt").read_text(encoding="utf8"))
    else:
        if camera_recovery:
            metrics["cameraRecoveryPairs"] = check_camera_recovery(snapshot, log)
        check_outer_release(log, tracking_loss=tracking_loss, camera_recovery=camera_recovery)
        if tracking_loss:
            check_outer_restart(folder, receipt["run_id"], pid)
    if tracking_loss:
        metrics["trackingRestartVerified"] = True
    if tracking_pause:
        metric = "trackingF8Seconds" if tracking_f8 else "trackingPauseSeconds"
        if tracking_disable:
            metric = "trackingDisableSeconds"
        metrics[metric] = check_tracking_pause(folder, receipt["run_id"], pid, pairs,
                                               f8=tracking_f8, disable=tracking_disable)
    return metrics


def check_outer_restart(folder, run_id, pid):
    for label, revision, allowed in (("disabled", 1, ("disabled",)), ("enabled", 2, ("waiting", "active")),
                                     ("resumed", 2, ("active",))):
        row = yaml.safe_load((folder/f"{label}.txt").read_bytes())
        require(row["run_id"] == run_id and int(row["process_id"]) == pid and row["injector_status"] == "fresh"
                and int(row["acknowledged_revision"]) == revision and row["gameplay_input_state"] in allowed,
                f"Unexpected Outer Wilds input at {label}")
        if label != "resumed":
            require(row["operation_result"] == "acknowledged", f"Unacknowledged {label}")
        if label == "disabled":
            require(row["rendering_active"] == "false", "Rendering did not stop")
            stopped_at = int(row["submitted_pairs"])
        elif label == "resumed":
            require(row["rendering_active"] == "true" and int(row["submitted_pairs"]) > stopped_at,
                    "No stereo recovery after restart")


def check_placement(data, details, eyes, headset=None):
    """Evaluate both the applied eye poses and what Unity actually rendered."""
    require(details["applicationFocused"] is True, "Game lost focus")
    maxima = []
    results = []
    placement_failed = False
    for render_view, label in ((False, "eye transform"), (True, "pre-render view")):
        misses = []
        error, failed = measure(data, eyes, render_view=render_view, misses=misses,
                                canted=not headset or headset["cant"] == 5,
                                ipd_mm=headset["ipdMm"] if headset else 64)
        mm = 1000 / data["unitsPerMeter"]
        maxima.append(float(error.max()) * mm)
        if failed.any():
            placement_failed = True
            coordinates = ", ".join(
                f"{('left', 'right')[m['eye']]} {m['axis']} {m['error'] * mm:.6f} mm "
                f"> {m['tolerance'] * mm:.6f} mm" for m in misses)
            results.append(f"Incorrect {label} on axes {np.flatnonzero(failed).tolist()} ({coordinates})")
        else:
            results.append(f"{label} passed ({maxima[-1]:.6f} mm max)")
    if placement_failed:
        results.append("eyeHierarchy " + ("present" if "eyeHierarchy" in data else "absent"))
        raise ValueError(", ".join(results))
    oblique = details["projectionRaw"] if not headset or headset["cant"] else None
    residuals = np.array(list(slice_errors(data, details["overlayCapture"], oblique)))
    require(residuals.shape == (2, 2) and np.isfinite(residuals).all()
            and (residuals[:, 1] <= residuals[:, 0]).all(), "UI alignment regressed")
    return (*maxima, float(residuals[:, 1].max()))


def check_canvas_contexts(overlay, frame):
    """Check the pinned smoke routes' desktop and borrowed UI components independently."""
    protected = overlay["protectedInactiveCanvases"]
    require(overlay["inactiveCanvasValidationPasses"] == 6 and
            len(protected) == overlay["protectedInactiveCanvasCount"] == len({c["instanceId"] for c in protected}),
            f"Incomplete inactive canvas validation at {frame}")
    for canvas in protected:
        require(canvas["destroyed"] is False and canvas["activeAfterRestore"] is False
                and canvas["settingsRetained"] is True, f"Inactive canvas changed at {frame}")
    roots = overlay["selectedRoots"]
    stages = (overlay["appliedEyes"], overlay["afterRenderEyes"])
    require(len(roots) == overlay["selectedCount"] > 0 and
            all(len(stage) == 2 and all(len(eye) == len(roots) for eye in stage) for stage in stages),
            f"Incomplete canvas samples at {frame}")
    raycasters = 0
    for i, root in enumerate(roots):
        desktop = root["originalEngineUiContext"]
        require(isinstance(desktop, list) and root["restoredEngineUiContext"] == desktop,
                f"Desktop UI context not restored at {frame} root {i}")
        expected = []
        for component in desktop:
            if component["type"] == "UnityEngine.UI.GraphicRaycaster":
                require(component["eventCamera"] is None, f"Unexpected desktop event camera at {frame} root {i}")
                component = dict(component, eventCamera="UGEVR overlay camera")
                raycasters += 1
            else:
                require(component["type"] == "UnityEngine.UI.CanvasScaler" and "scaleFactor" in component,
                        f"Unexpected canvas component at {frame} root {i}")
            expected.append(component)
        for phase, stage in zip(("applied", "rendered"), stages):
            for eye, samples in enumerate(stage):
                sample = samples[i]
                require(sample["name"] == root["name"] and sample["engineUiContext"] == expected,
                        f"Borrowed UI context mismatch at {frame} root {i} eye {eye} {phase}")
    return raycasters


def pressure_labels(restarted):
    return ("partial", "full") if restarted else ("partialBefore", "fullBefore")


def check_aa(record, frame, previous_pairs):
    require(isinstance(record, dict) and set(record) == {"method", "isolated", "historyPairs"},
            f"Missing or malformed antiAliasing at {frame}")
    method, pairs = record["method"], record["historyPairs"]
    require(method in ("none", "fxaa", "smaa", "taa") and record["isolated"] is (method == "taa"),
            f"Invalid antiAliasing method or isolation at {frame}")
    require(type(pairs) is int and pairs >= previous_pairs and (method != "taa" or pairs > previous_pairs),
            f"Invalid antiAliasing history count at {frame}")
    return method, pairs


def pose_wait_metrics(receipt, captures):
    requested = receipt.get("requested_pose_completion_wait_ms", "")
    if requested == "":
        return {}
    require(re.fullmatch(r"(?:[0-9]|1[0-5])", str(requested)) and
            str(receipt.get("pose_completion_wait_ms")) == str(requested), "Pose wait startup mismatch")
    previous = (0, 0, 0)
    same_tick = 0
    for data in captures:
        attempts, hits, elapsed = (data.get(key) for key in ("poseWaitAttempts", "poseWaitHits", "poseWaitTotalMs"))
        require(data.get("poseCompletionWaitMs") == int(requested) and
                type(attempts) is int and type(hits) is int and type(elapsed) in (float, int) and
                np.isfinite(elapsed) and 0 <= hits <= attempts and
                all(a >= b for a, b in zip((attempts, hits, elapsed), previous)) and
                (int(requested) or (attempts == 0 and elapsed == 0)), "Invalid pose wait checkpoint")
        previous = attempts, hits, elapsed
        same_tick += data["poseRequestFrame"] == data["gameFrame"]
    return dict(poseWaitMs=int(requested), sameTickPoses=same_tick, poseWaitAttempts=previous[0],
                poseWaitHits=previous[1], poseWaitTotalMs=round(previous[2], 3))


def verify_submissions(folder, game, pause=False, *, tracking_loss=False, observe_aa=False, headset=None):
    """Audit recorded frames after shutdown so no probe work affects gameplay."""
    require(not observe_aa or game == "OuterWilds", "Anti-aliasing observation requires OuterWilds")
    labels = (("prime", "confirm", "resumed", "turn", "walk") if game == "Firewatch"
              else ("expedition", "walk", "roast", *pressure_labels(tracking_loss)))
    if pause:
        labels += ("pause", "unpause")
    frames = [int((folder / (label+".frame")).read_text()) for label in labels]
    images = folder / "UnityVR-evidence"
    paths = list(completed_captures(images))
    actual = sorted(int(path.stem[8:]) for path in paths)
    require(frames == actual, "Unexpected smoke capture sequence")
    receipt = yaml.safe_load((folder/"receipt.yaml").read_bytes())
    pid = int(receipt["process_id"])
    captures = []
    probes = [json.loads(p.read_bytes()) for p in folder.glob("probe-smoke-*.json")]
    eyes = probe_eyes(pid, probes)
    hmd_profiles.game_audit(headset["profile"] if headset else None, headset["package"] if headset else None,
                            probes, headset)
    counts, placement = [], []
    methods, history_pairs = [], 0
    raycasters = 0
    snapshot = folder / "injector-timeline.yaml"
    timeline = yaml.safe_load(snapshot.read_bytes()) if snapshot.exists() else {}
    if headset and game == "OuterWilds":
        require(timeline.get("capture_correlation_version") == 1, "Named Outer Wilds requires capture correlation")
    for label, frame, (_, data) in zip(labels, frames, correlated_captures(paths, receipt, timeline), strict=True):
        report = compare(images, frame)
        require(all(eye["changed_pixels"] for eye in report["eyes"].values()),
                f"No visible UI at {frame}")
        details = json.loads((images / f"capture-diagnostics-{frame}.json").read_bytes())
        overlay = details["overlayCapture"]
        require(not overlay["unexpectedGeometryChanges"], f"UI geometry changed at {frame}")
        if game == "OuterWilds":
            require(overlay["protectedInactiveCanvasCount"] > 0, f"Missing protected Outer Wilds canvases at {frame}")
        raycasters += check_canvas_contexts(overlay, frame)
        captures.append({key: data[key] for key in ("poseCompletionWaitMs", "poseWaitAttempts", "poseWaitHits",
                                                     "poseWaitTotalMs", "poseRequestFrame", "gameFrame") if key in data})
        if observe_aa:
            method, history_pairs = check_aa(data.get("antiAliasing"), frame, history_pairs)
            methods.append(method)
        if tracking_loss:
            expected_generation = 1 if label in ("prime", "confirm", "expedition") else 3
            require(data["generation"] == expected_generation, f"Wrong restart generation at {label}")
        try:
            if headset:
                require(str(data["renderScale"]) == str(receipt["render_scale"]) and
                        (data["eyeWidth"], data["eyeHeight"]) == hmd_profiles.eye_size(headset, receipt["render_scale"]),
                        "Headset capture scale or dimensions changed")
                require([[eye[k] for k in ("left", "right", "top", "bottom")] for eye in details["projectionRaw"]]
                        == [[-1, 1, -1, 1]]*2, "Unexpected captured projection")
                placement.append(check_placement(data, details, eyes, headset))
            else:
                placement.append(check_placement(data, details, eyes))
        except (AssertionError, ValueError, KeyError) as exc:
            raise ValueError(f"{label} frame {frame} placement failed: {exc}") from exc
        counts.append(overlay["rectCount"])
    require(raycasters > 0, "No raycaster handoff observed across smoke checkpoints")
    transform, view, ui = map(max, zip(*placement))
    metrics = dict(submittedPairs=len(frames), raycasterHandoffs=raycasters, rectRange=[min(counts), max(counts)],
                   maxEyeAxisErrorMm=transform, maxViewAxisErrorMm=view, maxSliceResidualUm=ui)
    if "capture_correlation_version" in timeline:
        metrics["correlatedCaptures"] = len(captures)
    metrics.update(pose_wait_metrics(receipt, captures))
    if observe_aa:
        metrics.update(aaMethods=methods, taaCheckpoints=methods.count("taa"), taaHistoryPairs=history_pairs)
    return metrics


# Exact gold masks from visually reviewed canted pairs. Desktop aspect
# changes the logical canvas dimensions even with identical eye targets.
CONTINUE_MASKS = {
    (3840, 2160): ("13670c068ae1007e6e9de5c0a7a8c97452758d0e58e73d53e387100d58e27f3c",
                   "65540877779c4177dbbb089d3df92619696887bc076eb39cd99e59c2e15d1fe2"),
    (3840, 1440): ("4aed2170d3d4ceadd822ad965fa7d280a38107904279ab5a4924a4ccf189b965",
                   "c5b93051dd812c9d60ac8e96d649b728c6531c696ebc37650254d8cbea5f72da"),
}


PROFILE_CONTINUE_MASKS = {
    ("frame", (3305, 3305), (3840, 1440)): (
        "9e546a8ffe7565ec34097822f1fa4fdc38ceb6860f1e9850a0c46dc399a2cac4",
        "2e2f42def03c9cf3112e41548235e07c93fa089bc5ac7ccedd93c08004a0051c"),
    ("quest3", (3160, 3380), (3840, 1440)): (
        "105a3aa7746eda5d3a96229e35866809cd2dbabe0015b00b8157be8f0acf6ec9",
        "fc75f5acec15d6ff7e4d193b0e77bd83adf401ce8180b9ef73724b2afbf459b5"),
    ("quest3s", (2805, 2940), (3840, 1440)): (
        "2ef009c6ccc42f4725cfbaa0713416c1fe8827be67029ceeae221ed874f76149",
        "3f587719e6bcd9e43274811c9ffa4d8495653623ff0cda0e805ca15e63191465"),
    ("quest2", (2805, 2940), (3840, 1440)): (
        "2b9acdac3ea4da289ccf84db7c49d215ff35889cef797e0bd3afc7f2bbafd107",
        "9a25855dbaec16b3e66e7c1955d36c16173d431b0b67a7770ed9aefa50601f36"),
    ("index", (2205, 2450), (3840, 1440)): (
        "95d7edbc6fedfe85c65051b12e657f28581628bf14858219141d217b177c91db",
        "9d9c90faee83bfa02a3cc151a2f6480803fed3718031c150dc71b5013ead0a96"),
}


# Row bounds in the selection strip, glyph starts and five (left, right,
# white pixel count) regions per eye from visually reviewed title pairs.
EXPEDITION_LAYOUTS = {
    None: (
        ((5,16), (151,171,180,187,205,212,221,228,236,246,250,257,262,274,288),
         ((151,164,70), (171,198,104), (205,243,140), (246,281,128), (288,302,74))),
        ((5,16), (30,56,67,76,98,107,118,127,136,148,152,161,167,181,197),
         ((30,47,100), (56,89,142), (98,144,184), (148,189,145), (197,213,96)))),
    ("quest2", (1403, 1470), (1280, 720)): (
        ((9,28), (181, 221, 240, 253, 289, 302, 319, 334, 349, 368, 375, 390, 399, 422, 449),
         ((181, 207, 280), (221, 274, 399), (289, 344, 400), (349, 435, 598), (449, 474, 274))),
        ((9,28), (159, 199, 218, 231, 266, 280, 297, 312, 327, 346, 353, 368, 377, 400, 427),
         ((159, 185, 279), (199, 252, 396), (266, 321, 391), (327, 413, 576), (427, 452, 270)))),
    ("quest3s", (1403, 1470), (1280, 720)): (
        ((9,27), (182, 222, 240, 254, 289, 303, 320, 335, 350, 368, 376, 391, 400, 423, 450),
         ((182, 208, 277), (222, 275, 399), (289, 344, 391), (350, 435, 576), (450, 475, 272))),
        ((9,27), (158, 198, 217, 230, 266, 279, 296, 311, 326, 345, 352, 367, 376, 399, 426),
         ((158, 184, 280), (198, 251, 402), (266, 321, 398), (326, 412, 594), (426, 452, 275)))),
    ("quest3", (1580, 1690), (1280, 720)): (
        ((11,32), (204, 249, 270, 285, 325, 340, 359, 376, 393, 414, 423, 439, 449, 475, 505),
         ((204, 233, 355), (249, 309, 553), (325, 387, 521), (393, 490, 792), (505, 535, 357))),
        ((11,32), (179, 224, 245, 260, 300, 315, 334, 351, 367, 389, 398, 414, 424, 450, 480),
         ((179, 208, 355), (224, 284, 507), (300, 362, 527), (367, 465, 776), (480, 509, 355)))),
    ("frame", (1653, 1653), (1280, 720)): (
        ((10,31), (214, 261, 283, 298, 340, 356, 376, 394, 411, 434, 443, 460, 470, 497, 529),
         ((214, 245, 353), (261, 324, 564), (340, 405, 550), (411, 513, 819), (529, 559, 345))),
        ((10,31), (187, 234, 255, 271, 313, 329, 349, 367, 384, 406, 416, 433, 443, 470, 502),
         ((187, 217, 352), (234, 297, 552), (313, 378, 562), (384, 486, 817), (502, 532, 345)))),
    ("index", (1103, 1225), (1280, 720)): (
        ((7,22), (213,241,254,264,289,298,311,321,332,346,352,362,369,386,406),
         ((213,231,140), (241,278,228), (289,328,238), (332,395,356), (406,425,163))),
        ((8,24), (42,78,95,107,138,150,166,179,192,208,215,227,235,255,278),
         ((42,66,216), (78,126,355), (138,187,323), (192,266,447), (278,299,200)))),
}


def selected(pixels, eye, fire, desktop=None, headset=None):
    w = h = 1565 if fire else 783
    if headset:
        w, h = hmd_profiles.eye_size(headset, "1.25" if fire else "0.625")
    require(pixels.shape == (h, w, 3), "Unexpected title resolution")
    r, g, b = pixels[int(.498*h)+1:int(.55*h)].astype(int).transpose(2, 0, 1)
    if fire:
        gold = (r > 205) & (g > 140) & (b < 150) & (r-b > 95)
        digest = hashlib.sha256(np.packbits(gold)).hexdigest()
        masks = (PROFILE_CONTINUE_MASKS.get((headset["profile"], (w, h), desktop))
                 if headset else CONTINUE_MASKS.get(desktop))
        require(masks and digest == masks[eye],
                f"Continue selection not recognized at {desktop}, eye {eye}")
    else:
        # The projected letter boundaries are stable even when antialiasing
        # changes the number of bright pixels. Check all 15 groups, including
        # the two arrows, before permitting a confirmation.
        key = (headset["profile"], (w, h), desktop) if headset else None
        require(key in EXPEDITION_LAYOUTS, "Unreviewed Outer Wilds headset title")
        (top, bottom), starts, regions = EXPEDITION_LAYOUTS[key][eye]
        white = (r > 195) & (g > 170) & (b > 145)
        row = white[top:bottom]
        occupied = row.any(axis=0)
        groups = np.flatnonzero(occupied & ~np.r_[False, occupied[:-1]])
        require(len(groups) == len(starts) and np.max(np.abs(groups - starts)) <= 1,
                f"Unexpected New Expedition outline at eye {eye}")
        remaining = int(white.sum())
        for left, right, expected in regions:
            count = int(row[:, left:right].sum())
            require(abs(count-expected) <= max(8, .08*expected),
                    f"New Expedition selection missing at eye {eye}, x={left}")
            remaining -= count
        require(remaining <= 8, "Ambiguous New Expedition selection")


def pair(folder, label):
    frames = folder / "UnityVR-evidence"
    number = int((folder / (label+".frame")).read_text())
    result = []
    for eye in (0, 1):
        with Image.open(frames / f"eye-{eye}-{number}.png") as image:
            result.append(np.asarray(image.convert("RGB")))
    return result


def check_title(folder, fire, headset=None):
    label, camera = ("prime", "Main Camera") if fire else ("expedition", "Camera")
    frame = int((folder / (label+".frame")).read_text())
    images = folder / "UnityVR-evidence"
    path = images / f"capture-diagnostics-{frame}.json"
    details = json.loads(path.read_bytes())
    require(details["applicationFocused"] is True and details["selectedCamera"] == camera,
            "Expected focused title camera")
    left = (images / f"eye-0-{frame}.png").read_bytes()
    screen = (details.get("screenWidth"), details.get("screenHeight"))
    with Image.open(BytesIO(left)) as image:
        selected(np.asarray(image.convert("RGB")), 0, fire, screen, headset)
    with Image.open(images / f"eye-1-{frame}.png") as image:
        selected(np.asarray(image.convert("RGB")), 1, fire, screen, headset)
    return frame, hashlib.sha256(left).hexdigest()


def capture(folder, label):
    images = folder / "UnityVR-evidence"
    old = set(images.glob("capture-[0-9]*.json"))
    (images / "capture-request").touch(exist_ok=False)
    end = time.monotonic()+12
    while time.monotonic() < end:
        time.sleep(.2)
        fresh = set(images.glob("capture-[0-9]*.json"))-old
        if fresh:
            path, = fresh
            n = int(path.stem.split("-")[1])
            require(json.loads(path.read_bytes())["frame"] == n, "Capture mismatch")
            (folder / (label+".frame")).write_text(str(n))
            return
    raise TimeoutError(label)


def firewatch_movement(folder):
    def pose(label):
        frame = int((folder / (label+".frame")).read_text())
        return json.loads((folder / "UnityVR-evidence" / f"capture-{frame}.json").read_bytes())
    walk = pose("walk")
    return movement(pose("resumed"), pose("turn"), walk), walk


def firewatch(run):
    args = ["-Controller", run.controller, "-GameLog", run.log]
    script = "Test-SimulatedFirewatchContinue"
    run.script(script, *args)
    n, inspected_sha256 = check_title(run.folder, True, run.details.get("headset"))
    run.ready()
    if run.test_tracking_loss:
        args.append("-TestTrackingPause" if run.test_tracking_pause else "-TestTrackingLoss")
        if run.test_tracking_f8:
            args.append("-TestTrackingF8")
        if run.test_tracking_disable:
            args.append("-TestTrackingDisable")
    run.script(script, *args, "-HighlightedContinueFrame", n,
               "-HighlightedContinueSha256", inspected_sha256, timeout=105 if run.test_tracking_loss else 95)
    metrics, walk = firewatch_movement(run.folder)
    if run.pause_comparison:
        if run.resize_for_timing:
            run.desktop_mode("resize", "ready")
        run.script("Save-SimulatedDesktop", "-Checkpoint", "walk")
        for label in ("pause", "unpause"):
            run.ready()
            run.script("Test-SimulatedFirewatchPause", "-Checkpoint", label)
            capture(run.folder, label)
            run.script("Save-SimulatedDesktop", "-Checkpoint", label)
        run.stage("pause input and highlights")
        metrics["pause"] = check_pause(run.folder, run.pid, walk, run.log.read_text(errors="replace"),
                                       windowed_probe=run.resize_for_timing)
    # The stationary timing window already spans several one-second reports.
    run.release_offset = run.log.stat().st_size
    if not run.measure_timing:
        time.sleep(4)
    return metrics


def restart_outer_input(run):
    run.script("Test-SimulatedTrackingLoss")
    run.stage("Outer Wilds input restart")
    for label, args in (("disabled", ["disable"]), ("enabled", ["configure", "--enabled", "true"])):
        result = run.command(run.controller, *args, "--session-dir", run.folder, "--timeout-seconds", 12)
        (run.folder/f"{label}.txt").write_text(result, encoding="utf8")
        require(yaml.safe_load(result)["operation_result"] == "acknowledged", f"Failed {label}")
    deadline = time.monotonic() + 15
    while time.monotonic() < deadline:
        time.sleep(.5)
        result = run.command(run.controller, "status", "--session-dir", run.folder, timeout=5)
        if yaml.safe_load(result).get("gameplay_input_state") == "active":
            (run.folder/"resumed.txt").write_text(result, encoding="utf8")
            receipt = yaml.safe_load((run.folder/"receipt.yaml").read_bytes())
            check_outer_restart(run.folder, receipt["run_id"], run.pid)
            run.ready()
            return
    raise TimeoutError("Outer Wilds gamepad re-admission")


def player_shutdown(lines, game):
    """Read the full player log once and retain only bounded diagnostic markers."""
    markers = []
    fault = None
    for line in lines:
        if "Unhandled Exception:" in line:
            fault = fault or "Unhandled Exception"
        match = EXCEPTION_LINE.match(line)
        if match:
            fault = fault or match[1][:96]
        if game == "OuterWilds" and "OUTER_CLOUD_GUARD " in line:
            require(len(markers) < 128, "Too many cloud guard markers")
            markers.append(line.split("OUTER_CLOUD_GUARD ", 1)[1].strip()[:128])
    return dict(exception=fault, cloudGuard=markers)


def verify_shutdown(record, game, *, ordered=False):
    require(isinstance(record, dict) and "exception" in record and record["exception"] is None,
            "Missing clean shutdown evidence or Unity exception: " +
            str(record.get("exception") if isinstance(record, dict) else "missing")[:96])
    if game == "OuterWilds":
        markers = record["cloudGuard"]
        require(isinstance(markers, list) and 2 <= len(markers) <= 128 and
                all(isinstance(m, str) and len(m) <= 128 and m.splitlines() == [m] for m in markers),
                "Missing Outer Wilds cloud guard evidence")
        if ordered:
            require(markers[-2:] == ["ordered quit disable", "removed"],
                    "Missing verified Outer Wilds quit callback before guard removal")
            markers = markers[:-2] + ["removed"]
        guard = outer_cloud_guard("\n".join("OUTER_CLOUD_GUARD " + m for m in markers))
        require(guard is not None, "Missing cloud guard lifecycle")
        return guard


def outer_geometry(headset):
    if not headset:
        return dict(canted=True, expected_size=None)
    return dict(canted=headset["cant"] == 5, expected_size=hmd_profiles.eye_size(headset, "0.625"))


def outer_prompt(folder, headset):
    for i, pixels in enumerate(pair(folder, "walk")):
        region = sample_region(pixels, i, top=450, bottom=490, left=415-15*i, right=540-15*i,
                               **outer_geometry(headset))
        require(np.all(region > 190, axis=2).sum() > 120, "No campfire prompt")


def outer_extension(folder, pid, headset, tracking_loss=False):
    partial, full = pressure_labels(tracking_loss)
    check_pressure(folder, pid, [("loading", 1), (partial, .4), (full, 1)])
    near, far = [tip_measurement(*pair(folder, k), **outer_geometry(headset)) for k in (partial, full)]
    delta = near["disparity_px"] - far["disparity_px"]
    require(delta >= 4 and min(near["areas_px"]) > 1.5*max(far["areas_px"]), "No visible extension")
    return {"disparityChangePx": float(delta)}


def outer_wilds(run):
    folder = run.folder
    run.stage("Outer Wilds title selection")
    capture(folder, "expedition")
    check_title(folder, False, run.details.get("headset"))
    run.ready()
    run.script("Test-SimulatedOuterConfirm")
    end = time.monotonic()+90
    while "CAMERA selected=PlayerCamera" not in run.log.read_text(errors="replace"):
        if time.monotonic() >= end:
            raise TimeoutError("PlayerCamera")
        time.sleep(1)
    time.sleep(7)
    run.ready()
    if run.test_tracking_loss:
        restart_outer_input(run)
    def pulse(ms, *args):
        run.script("Send-SimulatedHands", "-Milliseconds", ms, *args)
        time.sleep(ms/1000 + 1.15)
    pulse(450, "-A")
    time.sleep(3.5)
    pulse(740, "-RightY", "-0.85")
    pulse(485, "-RightX", "-0.85", "-RightY", "-0.32")
    pulse(245, "-LeftY", "0.65", "-RightX", "0.42", "-RightY", "-0.58")
    pulse(310, "-LeftY", "0.75", "-RightY", "-0.45")
    pulse(115, "-RightX", "0.47")
    run.stage("Outer Wilds campfire prompt")
    capture(folder, "walk")
    outer_prompt(folder, run.details.get("headset"))
    pulse(280, "-A")
    capture(folder, "roast")
    run.script("Test-SimulatedOuterPressure", "-Restart", "BeforeWake" if run.test_tracking_loss else "Before")
    run.stage("Outer Wilds pressure and stereo extension")
    return outer_extension(folder, run.pid, run.details.get("headset"), run.test_tracking_loss)
