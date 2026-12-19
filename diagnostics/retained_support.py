"""Privacy-limited support projection of the retained timeline viewer's inputs."""
from uuid import UUID

if __package__:
    from .retained_timeline import capture_rows, compositor_rows, counter, log_rows
else:
    from retained_timeline import capture_rows, compositor_rows, counter, log_rows


TIMING_EXPORT_LIMIT = 64


def build_identity(snapshot, package):
    try:
        module = UUID(snapshot.get("adapter_mvid", ""))
    except (AttributeError, ValueError):
        module = None
    return dict(package=package, adapterModuleId=str(module) if module and module.int else None,
                packageAssociation="reported by the selected smoke report")


def timing_group(rows, association, has_timing):
    available = sum(has_timing(row) for row in rows)
    return dict(availability="available" if available else "unavailable",
                association=association, retainedRows=len(rows), rowsWithTiming=available,
                omittedRows=max(0, len(rows) - TIMING_EXPORT_LIMIT), rows=rows[:TIMING_EXPORT_LIMIT])


def application_timing(rows, source):
    projected = [
        dict(generation=row["generation"], frame=row["frame"], intervalsMs=row["detail"], flags=row["flags"])
        for row in rows if row["source"] == source
    ]
    return timing_group(projected, "generation/frame from session stdout; process and clock join unavailable",
                        lambda row: row["generation"] is not None and row["frame"] is not None
                        and any(value is not None for value in row["intervalsMs"].values()))


def compositor_timing(rows):
    projected = []
    for row in rows:
        detail = row["detail"]
        usable = detail.get("usable", False)
        projected.append(dict(
            compositorIndex=detail.get("compositor_index"), usable=usable,
            gpuMs=detail.get("gpu_ms") if usable else None,
            clientIntervalMs=detail.get("client_interval_ms") if usable else None,
            reportedDrops=detail.get("reportedDrops"), flags=row["flags"]))
    return timing_group(projected, "matched focus/renderer process; session frame and clock join unavailable",
                        lambda row: row["usable"])


def retained_summary(root, run, receipt, status, snapshot, timeline, package):
    folder = root / run / "session"
    # Use the same capture/clock and probe validation as the retained viewer.
    captures, note = capture_rows(root, folder, receipt, snapshot)
    stdout = log_rows(root, folder)
    probes = compositor_rows(root, folder, status["process_id"])
    events = [{key: event[key] for key in ("sequence", "ticks", "kind", "generation", "frame",
                                          "submitted_pairs", "revision")} for event in timeline["events"]]
    # Constrain all exported timeline counters to an interoperable integer range.
    clock = {key: timeline[key] for key in ("capacity", "total", "dropped", "write_failures", "ticks_per_second")}
    if any(counter(value) is None for value in clock.values()) or any(
            counter(value) is None for event in events for key, value in event.items() if key != "kind"):
        raise ValueError("Timeline counter exceeds support export limits")
    pose_rows = [
        dict(generation=row["generation"], frame=row["frame"], captureFrame=row["detail"]["captureFrame"],
             requestUnityFrame=row["detail"]["requestUnityFrame"], renderUnityFrame=row["detail"]["renderUnityFrame"],
             ticks=row["detail"]["ticks"], revision=row["detail"]["revision"], flags=row["flags"])
        for row in captures
    ]
    correlated = sum(row["ticks"] is not None for row in pose_rows)
    return dict(
        schema="ugevr.retained-timeline-summary.v1",
        identity=dict(sharedRunAndProcessValidated=True, build=build_identity(snapshot, package),
                      correlatedCaptureCapability="stereo_capture" if correlated else None),
        clock=dict(source="relative session stopwatch", ticksPerSecond=clock["ticks_per_second"],
                   crossSourceUncertaintyMs=None),
        eventRing=dict(capacity=clock["capacity"], total=clock["total"], overwritten=clock["dropped"],
                       writeFailures=clock["write_failures"], rows=events),
        poseCaptures=dict(availability="available" if pose_rows else "unavailable", note=note,
                          correlatedRows=correlated, legacyRows=len(pose_rows) - correlated, rows=pose_rows),
        timing=dict(cpuWall=application_timing(stdout, "CPU wall"), eyeGpu=application_timing(stdout, "Eye GPU"),
                    compositor=compositor_timing(probes),
                    streaming=dict(availability="unavailable", rows=[]),
                    stdoutCollectionLimitReached=len(stdout) == 2048),
        limits=["Event checkpoints and sparse pose captures cannot establish dropped frames.",
                "Compositor drop counts are reported per probe and are independent of event-ring overwrites.",
                "Only correlated pose captures share the event stopwatch. Timing sources have separate clocks."])
