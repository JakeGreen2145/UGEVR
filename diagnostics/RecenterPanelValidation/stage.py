"""Stage only manifest-authenticated files into a fresh panel fixture copy."""
import argparse
import hashlib
import io
import json
import os
import re
from pathlib import Path
from zipfile import ZipFile

import yaml


HOST = "BepInEx/plugins/PanelValidationHost.dll"
CONFIG = "BepInEx/config/dev.codex.unityvrinjector.cfg"
INJECTOR = "BepInEx/plugins/UnityVRInjector/UnityVRInjector.dll"
REQUIRED = {"winhttp.dll", "openvr_api.dll", "UnityVRRenderBridge.dll",
            "doorstop_config.ini", "BepInEx/core/BepInEx.dll", INJECTOR}


def sha(data):
    return hashlib.sha256(data).hexdigest()


def path_key(name):
    parts = name.split("/")
    if any(not re.fullmatch(r"[a-zA-Z0-9_. -]+", p) or
           p in (".", "..") or p.endswith((".", " ")) or
           p.split(".")[0].lower() in
           {"con", "prn", "aux", "nul", *(f"com{i}" for i in range(10)), *(f"lpt{i}" for i in range(10))}
           for p in parts):
        raise ValueError(f"unsafe path {name!r}")
    return name.lower()


def put(mapping, name, value):
    key = path_key(name)
    if key in mapping or any(key.startswith(old+"/") or old.startswith(key+"/") for old in mapping):
        raise ValueError(f"file collision {name}")
    mapping[key] = (name, value)


def payload(archive, expected_sha):
    digest = sha(archive)
    if digest != expected_sha.lower():
        raise ValueError("trusted archive SHA-256 mismatch")
    with ZipFile(io.BytesIO(archive)) as zipped:
        entries = {}
        for entry in zipped.infolist():
            if not entry.is_dir():
                put(entries, entry.filename, entry)
        manifest = zipped.read(entries.pop("distribution.yaml")[1])
        record = yaml.safe_load(manifest)
        if (record["schema_version"] != 1 or record["game_payload"] != "payload" or
                record.get("source_dirty") is not False or record.get("bepinex_disk_log_disabled") is not False):
            raise ValueError("expected clean distribution manifest with disk logging enabled")
        declared = {}
        for file in record["files"]:
            put(declared, file["path"], file["sha256"])
        if declared.keys() != entries.keys():
            raise ValueError("archive inventory differs from manifest")
        files = {}
        for key, (name, wanted) in declared.items():
            actual, entry = entries[key]
            data = zipped.read(entry)
            if name != actual or sha(data) != wanted.lower():
                raise ValueError(f"archive entry mismatch {name}")
            if name.startswith("payload/"):
                put(files, name[len("payload/"):], data)
        if not REQUIRED.issubset({name for name, _ in files.values()}):
            raise ValueError("missing stock injector payload")
        for name, _ in files.values():
            key = name.lower()
            if key.startswith("bepinex/plugins/") and name != INJECTOR:
                raise ValueError(f"extra plugin {name}")
            if key.startswith("bepinex/patchers/"):
                raise ValueError(f"extra patcher {name}")
    return files, manifest


def stage(project, archive, expected_sha, attempt, scenario):
    distribution, manifest = payload(archive, expected_sha)
    files = {}
    player = project/"Player"
    for directory, folders, names in os.walk(player):
        for name in folders + names:
            item = Path(directory)/name
            if item.is_symlink() or getattr(item.lstat(), "st_file_attributes", 0) & 1024:
                raise ValueError(f"fixture reparse point {item}")
        for name in names:
            item = Path(directory)/name
            relative = item.relative_to(player).as_posix()
            if path_key(relative).split("/")[0] in {"bepinex", "winhttp.dll", "doorstop_config.ini",
                                                   "openvr_api.dll", "unityvrrenderbridge.dll"}:
                raise ValueError(f"fixture contains deployment files {relative}")
            put(files, relative, item.read_bytes())
    for required in ("panelvalidation.exe", "panelvalidation_data/managed/assembly-csharp.dll"):
        if required not in files:
            raise ValueError(f"missing fixture file {required}")
    for name, data in distribution.values():
        if name != CONFIG:
            put(files, name, data)
    put(files, HOST, (project/"PanelValidationHost.dll").read_bytes())
    allow = "false" if scenario == "off" else "true"
    put(files, CONFIG, f"[Extensions]\nEnableControlledRecenterPanel = {allow}\n[Diagnostics]\nCaptureImages = true\n".encode())
    put(files, "distribution.yaml", manifest)
    for reserved in ("hashes.json", "simulator-probe.json", "simulator-isolation.json", "simulator-final-driver-audit.json",
                     "simulator-motion.json", "simulator-motion-restored.txt",
                     "player.log", "exit.json", "UnityVR-evidence", "BepInEx/LogOutput.log"):
        put(files, reserved, None)
        del files[path_key(reserved)]
    attempt.mkdir()
    hashes = {}
    for name, data in files.values():
        target = attempt/name
        target.parent.mkdir(parents=True, exist_ok=True)
        with target.open("xb") as stream:
            stream.write(data)
        hashes[name] = sha(target.read_bytes())
        if hashes[name] != sha(data):
            raise ValueError(f"staged file mismatch {name}")
    with (attempt/"hashes.json").open("x") as stream:
        json.dump({"archiveSha256": expected_sha.lower(), "files": hashes}, stream, indent=2)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("project", type=Path)
    parser.add_argument("archive", type=Path)
    parser.add_argument("sha256")
    parser.add_argument("attempt", type=Path)
    parser.add_argument("scenario")
    args = parser.parse_args()
    stage(args.project, args.archive.read_bytes(), args.sha256, args.attempt, args.scenario)
