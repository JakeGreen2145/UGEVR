"""Review and export selected summaries from one local simulator smoke report."""
import argparse
import hashlib
import io
import json
import math
from pathlib import Path
import re
import stat
import zipfile

import yaml


EVIDENCE = Path(__file__).resolve().parents[1] / "evidence"
SECTIONS = ("outcome", "build", "timing")
LIMIT = 256 * 1024


def load_report(root, run):
    if not re.fullmatch(r"smoke-[0-9a-f]{32}", run):
        raise ValueError("Expected a smoke run directory name")
    path = root / run / "report.json"
    for item in (root, root / run, path):
        info = item.lstat()
        if stat.S_ISLNK(info.st_mode) or getattr(info, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT:
            raise ValueError("Linked evidence is excluded")
    if not stat.S_ISREG(info.st_mode):
        raise ValueError("Expected a regular report")
    with path.open("rb") as source:
        raw = source.read(LIMIT + 1)
    if len(raw) > LIMIT:
        raise ValueError("Smoke report exceeds 256 KiB")
    report = json.loads(raw.decode("utf-8-sig"))
    if not isinstance(report, dict) or report.get("scenario") not in ("Firewatch", "OuterWilds"):
        raise ValueError("Expected a known smoke report")
    return report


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


def prepare(report, selected):
    if not selected or not set(selected) <= set(SECTIONS):
        raise ValueError("Select one or more known sections")
    documents = {}
    disclosure = []
    if "outcome" in selected:
        disclosure.append("Game name, test and cleanup outcomes")
    if "build" in selected:
        disclosure.append("Source revision, dirty flag and package fingerprints")
    if "timing" in selected:
        disclosure.append("Performance samples may identify a hardware configuration")
    for section in SECTIONS:
        if section in selected:
            documents[section + ".yaml"] = summary(report, section)
    files = {name: encode(value) for name, value in documents.items()}
    manifest = dict(schema="ugevr.simulated-smoke-support.v1", source="simulated smoke report",
                    privacy=disclosure, omitted=[s for s in SECTIONS if s not in selected],
                    excluded="Local paths, run IDs, raw reports, error text, logs, saves, images and dumps",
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
    parser.add_argument("--select", nargs="+", choices=SECTIONS, required=True)
    parser.add_argument("--approve", help="Write the ZIP only if its SHA-256 matches the preview")
    args = parser.parse_args(argv)
    try:
        preview, data = prepare(load_report(EVIDENCE, args.run), args.select)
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
    except (OSError, ValueError, RecursionError) as error:
        parser.error(f"Support collection or export failed ({type(error).__name__}). "
                     "Check the local smoke report and output directory. No bundle confirmed.")


if __name__ == "__main__":
    main()
