"""Audit Firewatch Continue and Outer Wilds Options or campfire sessions from one distribution."""
import argparse
import json
import math
from statistics import median
from pathlib import Path
import re

import yaml

if __package__:
    from .timing_budget import budget_90hz
    from .verify_simulated_desktop import desktop_samples, unity_screen_sizes
    from .compare_ui_pass import compare
    from .verify_firewatch_continue import check_continue
    from .verify_outer_world import check_platform_prompt, verify_world
    from .verify_outer_menu import check_menu, check_post_resume_sweep, check_recovery_frames, measure_resume_sweep
    from .verify_simulated_launches import payload_hashes, require, verify
else:
    from timing_budget import budget_90hz
    from verify_simulated_desktop import desktop_samples, unity_screen_sizes
    from compare_ui_pass import compare
    from verify_firewatch_continue import check_continue
    from verify_outer_world import check_platform_prompt, verify_world
    from verify_outer_menu import check_menu, check_post_resume_sweep, check_recovery_frames, measure_resume_sweep
    from verify_simulated_launches import payload_hashes, require, verify


EXCEPTION_LINE = re.compile(r"^[ \t]*([\w.]*Exception)(?::|[ \t]*\r?$)")


def outer_cloud_guard(log):
    """Expose opt-in assistance without exempting any exception from the verdict."""
    markers = [line.split("OUTER_CLOUD_GUARD ", 1)[1].strip() for line in log.splitlines()
               if "OUTER_CLOUD_GUARD " in line]
    if not markers:
        return None
    digest = "0ef96f7ff2c37ff95012bb881c760c28e0fa2f60731945c61b7cc6b30deace87"
    require(len(markers) >= 2 and markers[0] == "installed sha256=" + digest and markers[-1] == "removed"
            and all(m == "skipped destroyed detached cloud" for m in markers[1:-1]),
            "Incomplete or unexpected Outer Wilds cloud guard lifecycle")
    return dict(assembly_sha256=digest, destroyed_cloud_skips=len(markers)-2, removed=True)


def exception_context(log):
    """Preserve event ordering without exporting messages, arguments or file paths."""
    lines = log.split("\n")
    events, pending = [], []
    camera = cleared = None
    for index, line in enumerate(lines):
        selected = re.search(r"\] CAMERA selected=(.+?) depth=", line)
        if selected:
            camera = dict(line=index + 1, name=selected[1][:100])
            for event in pending:
                event["next_camera"] = camera
            pending.clear()
            cleared = None
        if line.strip() == "LOCATOR: References Cleared":
            cleared = index + 1
            # Scene teardown can log a failure on either side of cleanup.
            # Limit the following marker to this camera interval.
            for event in pending:
                if event["next_references_cleared_line"] is None:
                    event["next_references_cleared_line"] = cleared
        match = EXCEPTION_LINE.match(line)
        if match:
            stack = []
            for entry in lines[index + 1:index + 9]:
                method = re.match(r"\s*at (?:\(wrapper [^)]+\) )?([\w.+<>]+)\s*\(", entry)
                if not method:
                    break
                stack.append(method[1])
            event = dict(line=index + 1, exception=match[1], stack=stack, previous_camera=camera,
                         references_cleared_line=cleared, next_references_cleared_line=None, next_camera=None)
            events.append(event)
            pending.append(event)
    return events


def unity_exceptions(log):
    return [event["exception"] for event in exception_context(log)]


def audit_timeline(folder, row, *, input_events=None, snapshot_out=None):
    """Check the last persisted snapshot. Older archives predate the event ring."""
    path = folder / "injector-timeline.yaml"
    status_path = folder / "injector-status.yaml"
    status = yaml.safe_load(status_path.read_bytes()) if status_path.exists() else {}
    if not path.exists() and not any(key.startswith("timeline_") for key in status):
        return None
    require(path.is_file() and path.stat().st_size <= 65536, f"{folder.name}: missing or oversized timeline")
    snapshot = yaml.safe_load(path.read_bytes())
    result = audit_timeline_snapshot(folder, row, status, snapshot, input_events=input_events)
    if snapshot_out is not None:
        snapshot_out.update(snapshot)
    return result


def audit_timeline_snapshot(folder, row, status, snapshot, *, input_events=None):
    """Audit the same snapshot bytes used by a reader or a support export."""
    for record in (status, snapshot):
        require(record["run_id"] == row["run"] and record["process_id"] == row["pid"],
                f"{folder.name}: timeline identity mismatch")
    total, dropped, events = snapshot["total"], snapshot["dropped"], snapshot["events"]
    require(snapshot["schema_version"] == 1 and snapshot["capacity"] == 128
            and snapshot["clock"] == "stopwatch" and snapshot["ticks_per_second"] > 0
            and total == status["timeline_total"] == status["timeline_written"] > 0
            and dropped == status["timeline_dropped"] == max(0, total - 128)
            and snapshot["write_failures"] == status["timeline_write_failures"] >= 0
            and len(events) == total - dropped, f"{folder.name}: inconsistent timeline snapshot")
    exceptions = []
    last_ticks = 0
    cameras = 0
    for index, event in enumerate(events, dropped + 1):
        require(event["sequence"] == index and event["ticks"] >= last_ticks
                and event["kind"] in ("session", "camera", "input", "exception")
                and all(type(event[key]) is int and event[key] >= 0 for key in
                        ("ticks", "generation", "frame", "submitted_pairs", "revision")),
                f"{folder.name}: invalid timeline event {index}")
        last_ticks = event["ticks"]
        if event["kind"] == "camera":
            cameras += 1
        if input_events is not None and event["kind"] == "input":
            input_events.append((event["generation"], event["value"]))
        if event["kind"] == "exception":
            require(event["value"] in ("NullReferenceException", "MissingReferenceException", "other"),
                    f"{folder.name}: invalid exception category")
            exceptions.append(dict(category=event["value"], sequence=index, generation=event["generation"],
                                   frame=event["frame"], submitted_pairs=event["submitted_pairs"],
                                   revision=event["revision"], elapsed_ms=1000 * last_ticks / snapshot["ticks_per_second"],
                                   preceding_retained_cameras=cameras))
    return dict(total=total, dropped=dropped, write_failures=snapshot["write_failures"],
                retained_cameras=cameras, exceptions=exceptions)


def timing_sample(probe, pid, indices, root):
    require(probe["focusProcess"] == probe["lastRenderer"] == pid and probe["timingValid"] is True,
            f"Missing or misattributed compositor timing at {root}")
    timing = probe["timing"]
    index = timing["m_nFrameIndex"]
    gpu = timing["m_flTotalRenderGpuMs"]
    interval = timing["m_flClientFrameIntervalMs"]
    require(type(index) is int and index >= 0 and index not in indices and
            all(type(v) in (float, int) and math.isfinite(v) and v >= 0 for v in (gpu, interval)),
            f"Repeated or invalid compositor timing at {root}")
    indices.add(index)
    return dict(compositor_index=index, gpu_ms=gpu, client_interval_ms=interval,
                usable=gpu > 0 and interval > 0)


def timing_summary(samples):
    # OpenVR can return timingValid with a zero client interval. Preserve the
    # sample and fail the timing check without treating zero as a fast frame.
    values = list(samples.values()) if isinstance(samples, dict) else samples
    usable = [s for s in values if s["usable"]]
    return dict(samples=samples, passed=len(usable) == len(values), usable_count=len(usable),
                median_gpu_ms=median(s["gpu_ms"] for s in usable) if usable else None,
                median_client_interval_ms=median(s["client_interval_ms"] for s in usable) if usable else None)


def frame_breakdown(history):
    """Report what the compositor measured, including failed intervals."""
    frames = list(history.values())
    result = dict(zero_interval_records=[f for f in frames if not f["m_flClientFrameIntervalMs"]])
    fields = ("m_flSystemTimeInSeconds", "m_flWaitGetPosesCalledMs", "m_flNewPosesReadyMs",
              "m_flNewFrameReadyMs", "m_flSubmitFrameMs", "m_nReprojectionFlags")
    if not any(k in f for k in fields for f in frames):
        return result  # Legacy observations did not include event timestamps.
    pose_offsets, render, after_ready, submit = [], [], [], []
    incomplete = []
    for f in frames:
        require(all(type(f.get(k)) in (int, float) and math.isfinite(f[k]) for k in fields)
                and f[fields[0]] >= 0 and f[fields[4]] >= 0
                and type(f[fields[5]]) is int and f[fields[5]] >= 0,
                "Invalid compositor event timing")
        # The three event offsets are signed, relative to the same vsync.
        called, poses, ready = (f[k] for k in fields[1:4])
        if not (max(called, poses) < ready and f["m_flClientFrameIntervalMs"] > 0):
            incomplete.append(f["m_nFrameIndex"])
            continue
        # SteamVR can prepare poses before the client calls WaitGetPoses.
        pose_offsets.append(poses - called)
        render.append(ready - called)
        # Both conditions hold only after the later event. Neither offset is
        # the return time of WaitGetPoses, so this can still include waiting.
        after_ready.append(ready - max(called, poses))
        submit.append(f["m_flSubmitFrameMs"])
    path = budget_90hz(render)
    available = budget_90hz(after_ready)
    result["events"] = dict(usable=len(pose_offsets), incomplete_indices=incomplete,
                            poses_ready_before_call=sum(offset < 0 for offset in pose_offsets),
                            median_ready_minus_call_ms=median(pose_offsets) if pose_offsets else None,
                            median_call_to_second_submit_ms=median(render) if render else None,
                            median_submit_call_ms=median(submit) if submit else None,
                            max_submit_call_ms=max(submit, default=None),
                            call_to_second_submit_p95_ms=path["p95_ms"],
                            call_to_second_submit_over_budget=path["over_budget"],
                            after_both_p95_ms=available["p95_ms"],
                            after_both_over_budget=available["over_budget"])
    return result


def client_budget(history):
    """Describe observed client cadence only. Missing or zero intervals are never on time."""
    return budget_90hz(f["m_flClientFrameIntervalMs"] for f in history.values())


def history_summary(probes):
    """Compare each latest sample to the same frame from a subsequent probe."""
    if not any(p.get("timingHistory") is not None for p in probes):
        return None
    latest = [p["timing"]["m_nFrameIndex"] for p in probes]
    require(all(a < b for a, b in zip(latest, latest[1:])), "Nonmonotonic probe frames")
    history = {}
    for index, probe in zip(latest, probes):
        frames = probe.get("timingHistory")
        require(isinstance(frames, list) and 0 < len(frames) <= 64, "Incomplete timing history")
        previous = -1
        for frame in frames:
            n = frame["m_nFrameIndex"]
            require(type(n) is int and n > previous, "Unordered timing history")
            previous = n
            for field in ("m_nNumFramePresents", "m_nNumDroppedFrames", "m_nNumMisPresented"):
                require(type(frame[field]) is int and frame[field] >= 0, "Invalid presentation counters")
            for field in ("m_flTotalRenderGpuMs", "m_flClientFrameIntervalMs", "m_flPreSubmitGpuMs",
                          "m_flPostSubmitGpuMs", "m_flCompositorRenderGpuMs"):
                v = frame[field]
                require(type(v) in (int, float) and math.isfinite(v) and v >= 0, "Invalid historical timing")
            # Only include frames within the observed window, revisited later.
            if latest[0] <= n < index:
                history[n] = frame
    pairs = [{"initial": p["timing"], "later": history.get(n)}
             for p, n in zip(probes[:-1], latest[:-1])]
    missing = latest[-1] - latest[0] - len(history)
    zeros = sorted(n for n, f in history.items() if not f["m_flClientFrameIntervalMs"])
    zero_gpu = sorted(n for n, f in history.items() if not f["m_flTotalRenderGpuMs"])
    unmatched = [pair["initial"]["m_nFrameIndex"] for pair in pairs if pair["later"] is None]
    complete = not missing and not unmatched
    return dict(breakdown=frame_breakdown(history), client_90hz=client_budget(history),
                total_render_gpu_90hz=budget_90hz(f["m_flTotalRenderGpuMs"] for f in history.values()),
                comparisons=pairs, revisited_frames=len(history), missing_frames=missing,
                unmatched=unmatched, complete=complete, zero_intervals=zeros, zero_gpu=zero_gpu,
                passed=complete and not zeros and not zero_gpu,
                longest_interval=max(history.values(), key=lambda f: f["m_flClientFrameIntervalMs"], default=None),
                longest_pre_submit=max(history.values(), key=lambda f: f["m_flPreSubmitGpuMs"], default=None),
                no_presents=sum(f["m_nNumFramePresents"] == 0 for f in history.values()),
                with_drops=sum(f["m_nNumDroppedFrames"] > 0 for f in history.values()),
                medians_ms={k: median(f[k] for f in history.values()) if history else None for k in
                            ("m_flPreSubmitGpuMs", "m_flPostSubmitGpuMs", "m_flCompositorRenderGpuMs",
                             "m_flTotalRenderGpuMs", "m_flClientFrameIntervalMs")})


def stationary_window(path, pid, indices, require_history):
    probes = json.loads(path.read_bytes())
    require(len(probes) == 15, f"Incomplete timing samples at {path}")
    samples = []
    for probe in probes:
        require(probe["valid"] and probe["serial"] == "unityvr-diagnostic-simulated-hmd-001" and
                probe["transform"] == probes[0]["transform"], f"Unexpected headset motion at {path}")
        samples.append(timing_sample(probe, pid, indices, path))
    summary = timing_summary(samples)
    history = history_summary(probes)
    if require_history:
        require(history is not None, f"Missing stationary history at {path}")
    if history is not None:
        summary["history"] = history
        summary["latest_passed"] = summary["passed"]
        summary["passed"] = summary["latest_passed"] and history["passed"]
    return summary


def stationary_timing(folder, pid, *, firewatch=False, require_history=False):
    checkpoints = ("continue", "walk") if firewatch else ("camp", "platform")
    files = {f.name for f in folder.glob("timing-*.json")}
    if not files and not require_history:
        return {}
    result = {}
    indices = set()
    require(files == {f"timing-{name}.json" for name in checkpoints},
            f"Incomplete or unexpected timing windows at {folder}")
    for name in checkpoints:
        path = folder / f"timing-{name}.json"
        result[name] = stationary_window(path, pid, indices, require_history)
    return result


def sweep_timing(folder, frames, pid):
    """Summarize the latest compositor samples taken just before the capture requests."""
    samples = {}
    indices = set()
    for case in ("x", "y", "z", "yaw", "pitch", "roll", "reset"):
        root = folder / case
        frame = int((root / "current-frame.txt").read_text(encoding="utf-8-sig"))
        probe = json.loads((root / "runtime.json").read_bytes())
        samples[case] = dict(capture=frame, **timing_sample(probe, pid, indices, root))
    require(sorted(s["capture"] for s in samples.values()) == sorted(frames), "Timing sweep frame mismatch")
    return timing_summary(samples)


def verdict(sessions, check_timing):
    require(sessions, "Missing gameplay sessions")
    gameplay = all(row["strict_placement_passed"] and not row.get("extension_failures")
                   and not row["unhandled_exception"] and not row["unity_exceptions"]
                   and not (row.get("timeline") or {}).get("exceptions") for row in sessions)
    timing = all(row["timing_passed"] for row in sessions) if check_timing else None
    return dict(gameplay_passed=gameplay, timing_passed=timing, passed=gameplay and timing is not False)


def verify_gameplay(archive, folders, outer_world=False, canted_sessions=(), check_ui=False,
                    check_timing=False, require_recenter=False, require_outer_history=False,
                    require_firewatch_history=False, check_desktop=False, *, outer_render_scale=.75):
    require(outer_world or outer_render_scale == .75, "Outer scale override requires world checks")
    if require_firewatch_history:
        require(check_timing, "Firewatch history requires timing checks")
    if require_outer_history:
        require(outer_world and check_timing, "Outer history requires world and timing checks")
    names = [folder.name for folder in folders]
    require(all(names.count(name) == 1 for name in canted_sessions), "Unknown or ambiguous canted session")
    report = verify(archive, folders)
    payload = payload_hashes(archive)
    require({row["executable"].lower() for row in report["sessions"]} == {"firewatch.exe", "outerwilds.exe"},
            "Expected both simulator fixtures")
    for folder, row in zip(folders, report["sessions"]):
        canted = row["canted"] = folder.name in canted_sessions
        # Some Unity records end with CR CR LF. Count physical LF-delimited lines.
        log = re.sub(r"\r+\n", "\n", (folder / "test.log").read_bytes().decode("utf-8-sig"))
        require(not re.search(r"CAPTURE_WRITE_(?:FAILED|PENDING)|reason=source_expired|source_refresh_expired", log),
                f"{folder.name}: capture or input timeout")
        row["unhandled_exception"] = bool(re.search("Unhandled Exception:", log, re.IGNORECASE))
        timeline = audit_timeline(folder, row)
        if timeline is not None:
            row["timeline"] = timeline
        row["exception_context"] = exception_context(log)
        row["unity_exceptions"] = [event["exception"] for event in row["exception_context"]]
        row["outer_cloud_guard"] = outer_cloud_guard(log)
        if row["outer_cloud_guard"]:
            require(row["executable"].lower() == "outerwilds.exe", "Cloud guard in unrelated game")
        if row["executable"].lower() == "firewatch.exe":
            evidence = check_continue(folder, payload, canted=canted, require_recenter=require_recenter)
            require(all(evidence["feed_states"]), "Missing Firewatch input states")
            walk = int((folder / "walk.frame").read_text())
            pause_frames = evidence.get("pause", {}).get("frames", [])
            frames, sweep = measure_resume_sweep(folder, row, "2", [walk] + pause_frames)
            recenter_count = len(evidence["recenter"]["frames"]) if evidence["recenter"] else 0
            require(evidence["pairs"] == 5 + recenter_count + len(pause_frames) + len(frames),
                    "Unexpected Firewatch checkpoint or sweep count")
            row.update(render_view=evidence.pop("render_view"), missed_coordinates=evidence.pop("missed_coordinates"),
                       controls=evidence, sweep_frames=frames, pairs=evidence["pairs"],
                       sweep_transform_failures=sweep["transform_failures"],
                       strict_placement_passed=sweep["passed"] and not evidence["strict_transform_failures"])
        elif outer_world:
            row["position_failures"] = []
            world = verify_world(archive, folder, analog=True, canted=canted, report_failures=True,
                                 position_failures=row["position_failures"], render_scale=outer_render_scale)
            require(world["session"]["run"] == row["run"],
                    "Session changed during gameplay verification")
            if check_ui:
                row["keypad_pixels"] = check_platform_prompt(folder / "UnityVR-evidence", world["frames"],
                                                             canted, check_ui=True)
            row.update(title_return=world["title_return"], render_view=world["measurements"]["render_view"], pairs=world["pairs"], sweep_frames=world["sweeps"], pressure=world["pressure"],
                       extension=world["extension"], extension_failures=world["extension_failures"],
                       sweep_transform_failures=world["sweep_transform_failures"],
                       axis_probes=world["measurements"]["axis_probes"],
                       finish_probes=world["measurements"]["finish_probes"],
                       missed_coordinates=world["measurements"]["missed_coordinates"],
                       strict_placement_passed=world["measurements"]["passed"] and not row["position_failures"]
                       and not world["sweep_transform_failures"])
        else:
            require(not canted, "Canted menu-only checks are unsupported")
            row["recovery"] = check_recovery_frames(folder, row, locked=True)
            require(row["recovery"]["feed_states"], "Missing Outer Wilds input states")
            row["menu"] = check_menu(folder, row)
            receiver = row["menu"].get("receiver", {})
            require(set(receiver) == {"modified", "cancel"} and
                    all(sample["snapshot_matches_hold"] for sample in receiver.values()), "Missing input confirmation")
            sweep = check_post_resume_sweep(folder, row)
            row.update(sweep_frames=sweep["frames"], pairs=sweep["measurements"]["stereo_pairs"],
                       strict_placement_passed=sweep["measurements"]["passed"])
        if check_desktop:
            row["desktop"] = dict(samples=desktop_samples(folder, row),
                                  unity_screen_sizes=unity_screen_sizes(folder, expected_pairs=row["pairs"]))
        if check_timing:
            firewatch = row["executable"].lower() == "firewatch.exe"
            row["stationary_timing"] = stationary_timing(
                folder, row["pid"], firewatch=firewatch,
                require_history=require_firewatch_history if firewatch else require_outer_history)
            sweeps = row["sweep_frames"]
            if isinstance(sweeps, list):
                sweeps = {"sweep": sweeps}
            row["pre_capture_timing"] = {
                name: sweep_timing(folder.with_name(folder.name + "-" + name), frames, row["pid"])
                for name, frames in sweeps.items()}
            row["timing_passed"] = all(t["passed"] for group in ("stationary_timing", "pre_capture_timing")
                                       for t in row[group].values())
        if check_ui:
            images = folder / "UnityVR-evidence"
            frames = sorted(int(p.stem[8:]) for p in images.glob("capture-[0-9]*.json"))
            require(len(frames) == row["pairs"], "Incomplete UI comparison")
            panel = row["executable"].lower() == "firewatch.exe"
            row["ui_comparisons"] = [compare(images, frame, require_panel=panel) for frame in frames]
    require(len({bool(row["outer_cloud_guard"]) for row in report["sessions"]
                 if row["executable"].lower() == "outerwilds.exe"}) == 1,
            "Mixed assisted and unassisted Outer Wilds sessions")
    mode = "campfire" if outer_world else "options"
    report.update(scope="simulated_firewatch_continue_and_outer_wilds_" + mode,
                  physical_gameplay_validated=False,
                  stereo_pairs=sum(row["pairs"] for row in report["sessions"]),
                  **verdict(report["sessions"], check_timing))
    return report


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", type=Path)
    parser.add_argument("sessions", nargs="+", type=Path)
    parser.add_argument("--outer-world", action="store_true",
                        help="Require analog campfire interaction and platform tracking in all Outer Wilds runs")
    parser.add_argument("--outer-render-scale", type=float, choices=(.75, .625), default=.75,
                        help="Expected resolution multiplier for Outer Wilds world checks")
    parser.add_argument("--canted-session", action="append", default=[],
                        help="Session directory name with five degrees outward per eye. Repeat for each canted run.")
    parser.add_argument("--check-desktop", action="store_true",
                        help="Check active, disabled and resumed window samples and Unity sizes for every stereo pair")
    parser.add_argument("--check-ui", action="store_true",
                        help="Compare pre-UI, final and submitted pixels for every pair. Require Firewatch panel copies.")
    parser.add_argument("--check-timing", action="store_true",
                        help="Require per-pose SteamVR timing samples and report medians separately")
    parser.add_argument("--require-firewatch-recenter", action="store_true",
                        help="Require controller recenter checkpoints in every Firewatch run")
    parser.add_argument("--require-outer-history", action="store_true",
                        help="Require both Outer Wilds stationary windows with overlapping timing histories")
    parser.add_argument("--require-firewatch-history", action="store_true",
                        help="Require stationary histories after Continue and walking in every Firewatch run")
    args = parser.parse_args()
    result = verify_gameplay(args.archive, args.sessions, args.outer_world, args.canted_session, args.check_ui,
                             args.check_timing, args.require_firewatch_recenter, args.require_outer_history,
                             args.require_firewatch_history, args.check_desktop, outer_render_scale=args.outer_render_scale)
    print(json.dumps(result, indent=2))
    raise SystemExit(0 if result["passed"] else 1)
