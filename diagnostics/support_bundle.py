"""Review and export selected summaries from one local simulator smoke report."""
import argparse
import hashlib
import io
import json
import math
from pathlib import Path, PureWindowsPath
import re
import stat
import zipfile

import yaml


EVIDENCE = Path(__file__).resolve().parents[1] / "evidence"
SECTIONS = ("outcome", "build", "timing", "timeline", "configuration")
RETAINED_SECTION = "retained-timeline"
RENDER_SECTION = "render-evidence"
SELECTABLE = (*SECTIONS, RETAINED_SECTION, RENDER_SECTION)
LIMIT = 256 * 1024


def local_stat(root, path):
    item = root
    for part in ("", *path.relative_to(root).parts):
        item = item / part
        info = item.lstat()
        if stat.S_ISLNK(info.st_mode) or getattr(info, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT:
            raise ValueError("Linked evidence is excluded")
    return info


def read_local(root, path, limit=LIMIT):
    info = local_stat(root, path)
    if not stat.S_ISREG(info.st_mode):
        raise ValueError("Expected a regular report")
    with path.open("rb") as source:
        raw = source.read(limit + 1)
    if len(raw) > limit:
        raise ValueError("Report exceeds collection limit")
    return raw


def load_report(root, run):
    if not re.fullmatch(r"smoke-[0-9a-f]{32}", run):
        raise ValueError("Expected a smoke run directory name")
    raw = read_local(root, root / run / "report.json")
    report = json.loads(raw.decode("utf-8-sig"))
    if not isinstance(report, dict) or report.get("scenario") not in ("Firewatch", "OuterWilds"):
        raise ValueError("Expected a known smoke report")
    return report


def session_records(root, run, report):
    folder = root / run / "session"
    receipt = yaml.safe_load(read_local(root, folder / "receipt.yaml"))
    status = yaml.safe_load(read_local(root, folder / "injector-status.yaml"))
    pid = receipt["process_id"]
    # Controller receipts may quote the decimal PID. Never truncate a float.
    if isinstance(pid, str) and re.fullmatch(r"[0-9]+", pid):
        pid = int(pid)
    if (PureWindowsPath(receipt["executable"]).name != report["scenario"] + ".exe"
            or not isinstance(receipt["run_id"], str) or not receipt["run_id"]
            or receipt["run_id"] != status["run_id"]
            or type(status["process_id"]) is not int or status["process_id"] <= 0
            or type(pid) is not int or pid != status["process_id"]):
        raise ValueError("Unexpected session identity")
    return receipt, status


def configuration_summary(status):
    # Both live tracking values are published together with their own revision.
    revision = status["acknowledged_revision"]
    live = status.get("tracking_revision")
    if (type(revision) is not int or revision < 0 or
            ("tracking_revision" in status and (type(live) is not int or not 0 < live <= revision))):
        raise ValueError("Invalid configuration revision")
    fields = ("Tracking_UnitsPerMeter", "Tracking_RetainGamePitchAndRoll")
    if any(("live_" + key in status) != (live is not None) for key in fields):
        raise ValueError("Incomplete live configuration")
    prefix = "live_" if live is not None else ""
    units, tilt = (status[prefix + key] for key in fields)
    scale = status["render_scale"]
    camera = status["camera_offset"]
    if (type(tilt) is not bool or not isinstance(units, str) or len(units) > 32
            or not 0 < float(units) <= 3.403e38 or not isinstance(scale, str)
            or (scale != "auto" and not .25 <= float(scale) <= 2)
            or not re.fullmatch(r"(?:[0-3]|custom):-?[0-9]{1,5}(?:,-?[0-9]{1,5}){2}", camera)):
        raise ValueError("Invalid reported configuration")
    slot, offset = camera.split(":")
    mm = [int(component) for component in offset.split(",")]
    if any(abs(value) > 10000 for value in mm) or (slot == "0" and any(mm)):
        raise ValueError("Invalid camera offset")
    return dict(acknowledgedRevision=revision, trackingRevision=live,
                unitsPerMeter=float(units), retainGamePitchAndRoll=tilt,
                renderScale="auto" if scale == "auto" else float(scale),
                cameraSlot=slot, cameraOffsetMm=mm)


def load_timeline_snapshot(root, run):
    snapshot = yaml.safe_load(read_local(root, root / run / "session" / "injector-timeline.yaml", 65536))
    if not isinstance(snapshot, dict):
        raise ValueError("Invalid timeline snapshot")
    return snapshot


def timeline_summary(root, run, receipt, status, snapshot=None):
    if __package__:
        from .verify_simulated_gameplay import audit_timeline_snapshot
    else:
        from verify_simulated_gameplay import audit_timeline_snapshot

    folder = root / run / "session"
    if snapshot is None:
        snapshot = load_timeline_snapshot(root, run)
    header = ("capacity", "total", "dropped", "write_failures", "ticks_per_second")
    # The shared audit compares values. YAML true and 1.0 also compare equal to 1.
    counters = ("timeline_total", "timeline_written", "timeline_dropped", "timeline_write_failures")
    if (any(type(snapshot[k]) is not int for k in (*header, "schema_version", "process_id"))
            or any(type(status[k]) is not int for k in counters)
            or not isinstance(snapshot["events"], list)):
        raise ValueError("Invalid timeline counters")
    row = dict(run=receipt["run_id"], pid=status["process_id"])
    audit_timeline_snapshot(folder, row, status, snapshot)
    result = {k: snapshot[k] for k in header}
    result["events"] = []
    states = {
        "session": ("rendering", "runtime_ready", "engine_ready", "starting"),
        "input": ("waiting", "active", "recovering", "recovered", "expired", "releasing",
                  "disabled", "stopped", "cleanup_unconfirmed", "unavailable"),
        "exception": ("NullReferenceException", "MissingReferenceException", "other"),
    }
    for event in snapshot["events"]:
        if type(event["sequence"]) is not int:
            raise ValueError("Invalid timeline sequence")
        item = {k: event[k] for k in ("sequence", "ticks", "kind", "generation", "frame",
                                      "submitted_pairs", "revision")}
        if item["kind"] != "camera":
            value = event["value"]
            item["value"] = value if value in states[item["kind"]] else None
        result["events"].append(item)
    return result


def mapping(value):
    return value if isinstance(value, dict) else {}


def flag(value):
    return value if type(value) is bool else None


def number(value):
    if type(value) in (int, float) and 0 <= value <= 1e12 and math.isfinite(value):
        return value
    return None


def digest(value, length):
    return value if isinstance(value, str) and re.fullmatch(f"[0-9a-f]{{{length}}}", value) else None


def deployment_hash_evidence(root, run, expected_manifest, hashes):
    try:
        raw = read_local(root, root / run / "distribution.yaml")
    except FileNotFoundError:
        return "worker_reported_deployment_files"
    if sha(raw) != expected_manifest:
        raise ValueError("Retained distribution manifest differs from the smoke package")
    paths = {"payload/BepInEx/plugins/UnityVRInjector/UnityVRInjector.dll": "injectorSha256",
             "payload/UnityVRRenderBridge.dll": "renderBridgeSha256"}
    entries = yaml.safe_load(raw)["files"]
    matched = set()
    for entry in entries:
        path = entry["path"]
        if path in paths:
            if path in matched or entry["sha256"] != hashes[paths[path]]:
                raise ValueError("Deployment component differs from the retained manifest")
            matched.add(path)
    if matched != paths.keys():
        raise ValueError("Retained manifest lacks deployment components")
    return "manifest_matched_worker_reported_deployment_files"


def deployed_components(root, run, report):
    worker = mapping(report.get("worker"))
    if "deployedComponents" not in worker:
        return None
    recorded = mapping(worker["deployedComponents"])
    receipt = mapping(yaml.safe_load(read_local(root, root / run / "session" / "receipt.yaml")))
    manifest = digest(mapping(worker.get("package")).get("manifestSha256"), 64)
    hashes = {key: digest(recorded.get(key), 64)
              for key in ("playerSha256", "injectorSha256", "renderBridgeSha256")}
    if (worker.get("livePayloadVerified") is not True or manifest is None
            or recorded.get("manifestSha256") != manifest or None in hashes.values()
            or hashes["playerSha256"] != receipt.get("executable_sha256")
            or PureWindowsPath(receipt["executable"]).name != report["scenario"] + ".exe"
            or not isinstance(receipt.get("run_id"), str) or not receipt["run_id"]
            or receipt["run_id"] != recorded.get("runId")
            or any(type(recorded.get(key)) is not int or recorded[key] <= 0
                   or str(recorded[key]) != str(receipt.get(field))
                   for key, field in (("processId", "process_id"),
                                      ("processStartUtcTicks", "process_start_utc_ticks")))):
        raise ValueError("Inconsistent deployment and session component evidence")
    version = receipt.get("unity_version")
    if not isinstance(version, str) or not re.fullmatch(r"[0-9]{1,4}\.[0-9]{1,3}\.[0-9]{1,4}[abfp][0-9]{1,4}", version):
        version = None
    return dict(evidence=deployment_hash_evidence(root, run, manifest, hashes),
                unityVersion=version, **hashes)


def summary(report, section):
    worker = mapping(report.get("worker"))
    if worker.get("scenario", report["scenario"]) != report["scenario"]:
        raise ValueError("Inconsistent smoke scenarios")
    if section == "outcome":
        return dict(scenario=report["scenario"], passed=flag(report.get("passed")),
                    workerPassed=flag(worker.get("passed")), restored=flag(worker.get("restored")),
                    runtimeStopped=flag(report.get("runtimeStopped")), copyRemoved=flag(report.get("copyRemoved")),
                    failuresRecorded=[name for name in ("failure", "shutdownFailure", "cleanupFailure")
                                      if report.get(name)])
    if section == "build":
        package = mapping(worker.get("package"))
        return dict(sourceRevision=digest(package.get("sourceRevision"), 40),
                    sourceDirty=flag(package.get("sourceDirty")),
                    archiveSha256=digest(package.get("archiveSha256"), 64),
                    manifestSha256=digest(package.get("manifestSha256"), 64))
    if section == "timing":
        timing = mapping(mapping(worker.get("metrics")).get("timing"))
        return dict(valid=flag(timing.get("valid")),
                    application={k: number(timing.get(k)) for k in
                                 ("eyeSamples", "skippedSlots", "eyesGpuP95Ms", "tickToSubmitP95Ms")},
                    compositor={k: number(timing.get(k)) for k in
                                ("historyFrames", "clientP95Ms", "totalRenderGpuP95Ms")},
                    streaming=None)
    raise ValueError("Unknown support section")


def encode(value):
    return yaml.safe_dump(value, sort_keys=False).encode("utf-8")


def sha(data):
    return hashlib.sha256(data).hexdigest()


def prepare(report, selected, *, timeline=None, configuration=None, retained=None, render=None, components=None):
    if not selected or not set(selected) <= set(SELECTABLE):
        raise ValueError("Select one or more known sections")
    documents = {}
    disclosure = []
    if "outcome" in selected:
        disclosure.append("Game name, test and cleanup outcomes")
    if "build" in selected:
        disclosure.append("Source revision, dirty flag, package and deployed component fingerprints, reported Unity version")
    if "timing" in selected:
        disclosure.append("Performance samples may identify a hardware configuration")
    if "timeline" in selected:
        if timeline is None:
            raise ValueError("Selected timeline unavailable")
        disclosure.append("Session and input transitions, camera changes, error categories and relative timing")
    if "configuration" in selected:
        if configuration is None:
            raise ValueError("Selected configuration unavailable")
        disclosure.append("Last reported render scale, tracking calibration, revision and camera offset in millimeters")
    if RETAINED_SECTION in selected:
        if retained is None:
            raise ValueError("Selected retained timeline unavailable")
        disclosure.append("Package and adapter build identifiers, relative timing and frame identifiers, "
                          "pose capture availability and compositor loss reports. Performance data may identify hardware.")
    if RENDER_SECTION in selected:
        if render is None:
            raise ValueError("Selected render evidence unavailable")
        disclosure.append("Timing samples, frame identifiers, pose availability, per-eye projection residuals "
                          "and pixel difference counts. Performance data may identify hardware.")
    collected = {"timeline": timeline, "configuration": configuration, RETAINED_SECTION: retained,
                 RENDER_SECTION: render}
    for section in SELECTABLE:
        if section in selected:
            documents[section + ".yaml"] = collected[section] if section in collected else summary(report, section)
    if "build" in selected:
        documents["build.yaml"]["deployedComponents"] = components
    files = {name: encode(value) for name, value in documents.items()}
    excluded = "Local paths, run IDs, raw reports, error text, logs, saves, images and dumps"
    if {RETAINED_SECTION, RENDER_SECTION}.intersection(selected):
        excluded += ", plus process IDs, pose vectors, absolute timestamps and HTML"
    manifest = dict(schema="ugevr.simulated-smoke-support.v1", source="simulated smoke report",
                    privacy=disclosure, omitted=[s for s in SECTIONS if s not in selected],
                    excluded=excluded,
                    nullMeans="Unavailable or invalid field", inventory=[
                        dict(name=name, bytes=len(data), sha256=sha(data)) for name, data in files.items()])
    stream = io.BytesIO()
    with zipfile.ZipFile(stream, "w") as archive:
        for name, data in {"manifest.yaml": encode(manifest), **files}.items():
            archive.writestr(zipfile.ZipInfo(name), data)
    bundle = stream.getvalue()
    return dict(sha256=sha(bundle), manifest=manifest, contents=documents), bundle


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("run", help="Directory name under repository evidence/")
    parser.add_argument("--select", nargs="+", choices=SELECTABLE, required=True)
    parser.add_argument("--approve", help="Write the ZIP only if its SHA-256 matches the preview")
    args = parser.parse_args(argv)
    try:
        report = load_report(EVIDENCE, args.run)
        collected = {}
        if "build" in args.select:
            collected["components"] = deployed_components(EVIDENCE, args.run, report)
        if RENDER_SECTION in args.select:
            if __package__:
                from .render_evidence import render_summary
            else:
                from render_evidence import render_summary
            collected["render"] = render_summary(EVIDENCE, args.run, report)
        if {"configuration", "timeline", RETAINED_SECTION}.intersection(args.select):
            receipt, status = session_records(EVIDENCE, args.run, report)
            if {"timeline", RETAINED_SECTION}.intersection(args.select):
                snapshot = load_timeline_snapshot(EVIDENCE, args.run)
                timeline = timeline_summary(EVIDENCE, args.run, receipt, status, snapshot)
                if "timeline" in args.select:
                    collected["timeline"] = timeline
                if RETAINED_SECTION in args.select:
                    if __package__:
                        from .retained_support import retained_summary
                    else:
                        from retained_support import retained_summary
                    collected["retained"] = retained_summary(
                        EVIDENCE, args.run, receipt, status, snapshot, timeline, summary(report, "build"))
            if "configuration" in args.select:
                collected["configuration"] = configuration_summary(status)
        preview, data = prepare(report, args.select, **collected)
        if args.approve is None:
            print(encode(preview).decode(), end="")
            return
        if args.approve != preview["sha256"]:
            parser.error("Bundle differs from approval. Review again.")
        name = f"support-{args.approve}.zip"
        with (EVIDENCE / name).open("xb") as output:
            output.write(data)
        print(name)
    except FileExistsError:
        parser.error("The approved bundle already exists. Verify its hash before sharing.")
    except (OSError, ValueError, RecursionError, yaml.YAMLError, KeyError, TypeError, OverflowError) as error:
        parser.error(f"Support collection or export failed ({type(error).__name__}). "
                     "Check the local smoke report and output directory. No bundle confirmed.")


if __name__ == "__main__":
    main()
