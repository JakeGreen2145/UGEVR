"""Verify one pinned development ZIP and report its controlled stack evidence."""
import argparse
import hashlib
import json
from pathlib import Path, PureWindowsPath
import re
import shutil
import stat
from tempfile import TemporaryFile
from zipfile import BadZipFile, ZipFile

import yaml

from .compatibility_matrix import CELL, HASHES, OPTIONS, _CandidateLoader, _revalidate, inventory
from .run_smoke import FILES
from .smoke_scenarios import require


def archive_identity(path, expected_sha):
    require(re.fullmatch("[0-9a-fA-F]{64}", expected_sha), "Expected a 64-digit archive SHA-256")
    with TemporaryFile() as stream:
        with path.open("rb") as source:
            shutil.copyfileobj(source, stream)
        stream.seek(0)
        digest = hashlib.file_digest(stream, "sha256").hexdigest()
        require(digest == expected_sha.lower(), "Archive SHA-256 does not match the trusted pin")
        stream.seek(0)
        with ZipFile(stream) as bundle:
            actual = {}
            seen = set()
            for entry in bundle.infolist():
                name = entry.filename.removesuffix("/") if entry.is_dir() else entry.filename
                require(entry.orig_filename == entry.filename and
                        all(re.fullmatch(r"[A-Za-z0-9_. +()-]+", part)
                            and not part.endswith((".", " "))
                            and not PureWindowsPath(part).is_reserved()
                            for part in name.split("/")),
                        "Unsafe archive member name")
                require(name.casefold() not in seen, "Duplicate archive member")
                seen.add(name.casefold())
                mode = stat.S_IFMT(entry.external_attr >> 16)
                require(mode in (0, stat.S_IFDIR if entry.is_dir() else stat.S_IFREG),
                        "Unexpected archive member type")
                if not entry.is_dir():
                    with bundle.open(entry) as member:
                        actual[name] = hashlib.file_digest(member, "sha256").hexdigest()
            require("distribution.yaml" in actual, "Missing distribution manifest")
            # The existing strict YAML reader rejects duplicate keys throughout.
            manifest = bundle.read("distribution.yaml")
            record = yaml.load(manifest, Loader=_CandidateLoader)
    require(isinstance(record, dict) and record.get("schema_version") == 1 and
            record.get("game_payload") == "payload" and
            isinstance(record.get("source_revision"), str) and
            re.fullmatch("[0-9a-f]{40}", record["source_revision"]) and
            type(record.get("source_dirty")) is bool and isinstance(record.get("files"), list),
            "Invalid development distribution manifest")
    declared = {}
    for entry in record["files"]:
        require(isinstance(entry, dict) and set(entry) == {"path", "sha256"} and
                isinstance(entry["path"], str) and entry["path"] not in declared,
                "Invalid or duplicate manifest file entry")
        declared[entry["path"]] = entry["sha256"]
    manifest_hash = actual.pop("distribution.yaml")
    require(actual == declared, "Archive membership or component hashes differ from manifest")
    require(all(f"payload/{name}" in actual for name in FILES), "Missing injector payload")
    return dict(sourceRevision=record["source_revision"], sourceDirty=record["source_dirty"],
                manifestSha256=manifest_hash, archiveSha256=digest,
                payloadFiles=sum(name.startswith("payload/") for name in actual)), actual


def report(path, expected_sha, stacks):
    package, hashes = archive_identity(path, expected_sha)
    cells = inventory(stacks)["cells"]
    for cell in cells:
        replays = cell.pop("runs")
        cell["evidence"] = "unverified"
        cell["runs"] = []
        cell["simulatorOnlyQualified"] = False
        for row in replays:
            # Evaluate reuse for the exact recorded player and options only.
            candidate = {key: cell[key] for key in CELL}
            candidate.update({key: row[key] for key in ("unity", *OPTIONS, *HASHES)})
            candidate["package"] = package
            history = {**cell, "runs": [row]}
            comparison, = _revalidate([history], candidate)["comparisons"]
            entry = {**comparison, **{key: row[key] for key in (*OPTIONS, *HASHES,
                                                               "pairs", "teardownDiagnostic")}}
            if re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+[a-z][0-9]+", row["unity"]):
                entry["unity"] = row["unity"]
            entry["simulatorOnlyReason"] = ("Archive identity differs from the historical replay."
                                            if comparison["changedFields"] else row.get(
                                                "simulatorOnlyReason", "No retained simulator-only inventory proof."))
            cell["runs"].append(entry)
        states = {row["state"] for row in cell["runs"]}
        cell["simulatorOnlyQualified"] = any(row["simulatorOnlyQualified"] for row in cell["runs"])
        if cell["simulatorOnlyQualified"]:
            cell["evidence"] = "controlled-replay"
            cell["reason"] = "Exact archive matched a replay with verified simulator-only inventory."
        elif "controlled-replay" in states:
            cell["reason"] = "Exact historical replay matched. Simulator-only qualification is unverified."
        elif states:
            cell["evidence"] = "invalidated"
            cell["reason"] = "Historical replays differ from this archive. See changedFields."
        else:
            cell["reason"] = "No qualifying controlled stack replay supplied for this cell."
    return dict(scope="controlled stack replay only", package=package, componentSha256=hashes, cells=cells)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", type=Path)
    parser.add_argument("--sha256", required=True, help="Trusted SHA-256 of the development ZIP")
    parser.add_argument("--stack", nargs=2, type=Path, action="append", default=[],
                        metavar=("RUN_DIR", "PACKAGE_DIR"))
    args = parser.parse_args()
    try:
        result = report(args.archive, args.sha256, args.stack)
    except (OSError, ValueError, TypeError, KeyError, AttributeError, RuntimeError, BadZipFile, yaml.YAMLError):
        parser.exit(2, "Release readiness failed. Check archive pin, membership, component hashes and replay inputs.\n")
    print(json.dumps(result, indent=2))


if __name__ == "__main__":
    main()
