"""Package and verify a game-free contributor release candidate."""
import argparse
import hashlib
import io
import json
from pathlib import Path
import re
import shutil
import subprocess
import tempfile
from zipfile import BadZipFile, ZIP_DEFLATED, ZipFile

from .release_readiness import archive_identity
from .run_smoke import ADAPTER, ROOT
from .smoke_scenarios import require
from .stack_inventory_proof import unique_mapping
from .support_bundle import read_local

BEPINEX = "82f9878551030f54657792c0740d9d51a09500eeae1fba21106b0c441e6732c4"
CONFIG = "3242f51c5393320a62629921512da863e47bfd837528b635c253f390c9a01c96"
PUBLIC = {
    "UnityVRInjector.dll": f"payload/{ADAPTER}",
    "UnityVRRenderBridge.dll": "payload/UnityVRRenderBridge.dll",
    **{f"UGEVR.Controller.{suffix}": f"controller/UGEVR.Controller.{suffix}"
       for suffix in ("dll", "deps.json", "runtimeconfig.json")},
    **{name: f"examples/{name}" for name in ("pose-client.obj", "PoseRegistration.dll", "UGEVR.Pose.dll")},
}
LUA = {name: f"examples/lua/{name}" for name in ("lua-pose.exe", "height.lua", "Lua-5.4.8-notices.html")}
FRONTEND = {f"UGEVR.Frontend.{suffix}": f"controller/UGEVR.Frontend.{suffix}"
            for suffix in ("dll", "deps.json", "runtimeconfig.json")}
COMMITTED = {
    "vendor/openvr_api.dll": "payload/openvr_api.dll",
    "scripts/templates/BepInEx-5.4.23.5.cfg": "payload/BepInEx/config/BepInEx.cfg",
    "scripts/Deploy-Session.ps1": "scripts/Deploy-Session.ps1",
    "scripts/Deployment-Receipt.ps1": "scripts/Deployment-Receipt.ps1",
    "vendor/Valve-OpenVR-LICENSE": "vendor/Valve-OpenVR-LICENSE",
    "vendor/OpenVR-commit.txt": "vendor/OpenVR-commit.txt",
    "vendor/BepInEx-LICENSE": "vendor/BepInEx-LICENSE",
    "THIRD_PARTY_NOTICES.md": "THIRD_PARTY_NOTICES.md",
}
MANIFEST = "contributor-manifest.json"
LOADER_FILES = {
    *("payload/" + name for name in (".doorstop_version", "changelog.txt", "doorstop_config.ini", "winhttp.dll")),
    *("payload/BepInEx/core/" + name for name in (
        "0Harmony.dll", "0Harmony.xml", "0Harmony20.dll", "BepInEx.dll", "BepInEx.Harmony.dll",
        "BepInEx.Harmony.xml", "BepInEx.Preloader.dll", "BepInEx.Preloader.xml", "BepInEx.xml",
        "HarmonyXInterop.dll", "Mono.Cecil.dll", "Mono.Cecil.Mdb.dll", "Mono.Cecil.Pdb.dll",
        "Mono.Cecil.Rocks.dll", "MonoMod.RuntimeDetour.dll", "MonoMod.RuntimeDetour.xml",
        "MonoMod.Utils.dll", "MonoMod.Utils.xml")),
}
OMISSIONS = ["private PDBs and original build provenance", "Unity and game assemblies or assets",
             "SDK apphosts", "OpenXR host and loader",
             "persistent installer", "captures, runtime evidence and Frame Testbench"]


def digest(data):
    return hashlib.sha256(data).hexdigest()


def encoded(value):
    return (json.dumps(value, indent=2, sort_keys=True) + "\n").encode("ascii")


def record(data):
    return json.loads(data, object_pairs_hook=unique_mapping)


def verify_artifacts(public, symbols, expected):
    require(re.fullmatch("[a-fA-F0-9]{64}", expected), "Expected a trusted contributor manifest SHA-256")
    subprocess.run(["powershell.exe", "-NoProfile", "-NonInteractive", "-File",
                    str(ROOT / "scripts/Contributor-Artifacts.ps1"), "-PublicDirectory", str(public),
                    "-MatchingSymbolsDirectory", str(symbols), "-ExpectedManifestHash", expected],
                   check=True, stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=45)


def mapping(manifest):
    return {**PUBLIC, **(LUA if "luaOfflineExample" in manifest else {}),
            **(FRONTEND if manifest.get("consoleFrontend") is True else {})}


def flat_snapshot(source, dest):
    dest.mkdir()
    for path in source.iterdir():
        require(re.fullmatch(r"[A-Za-z0-9_.-]+", path.name), "Unexpected contributor artifact name")
        (dest / path.name).write_bytes(read_local(source, path, 64 * 1024 * 1024))


def committed_files(revision):
    require(isinstance(revision, str) and re.fullmatch("[a-f0-9]{40}", revision), "Invalid contributor revision")
    raw = subprocess.check_output(["git", "-C", str(ROOT), "archive", "--format=zip", revision, *COMMITTED])
    with ZipFile(io.BytesIO(raw)) as bundle:
        require(set(bundle.namelist()) >= COMMITTED.keys(), "Missing committed package input")
        return {name: bundle.read(name) for name in COMMITTED}


def project_license(notices):
    # Historical builds take notices from their own revision, not today's checkout.
    if b"SPDX-License-Identifier: MIT" in notices.splitlines():
        return "MIT"
    return "not-declared"


def loader_payload(path):
    raw = read_local(path.parent, path, 16 * 1024 * 1024)
    require(digest(raw) == BEPINEX, "BepInEx archive digest mismatch")
    with ZipFile(io.BytesIO(raw)) as bundle:
        files = {"payload/" + item.filename: bundle.read(item)
                 for item in bundle.infolist() if not item.is_dir()}
        require(files.keys() == LOADER_FILES, "Unexpected pinned loader inventory")
        return files


def screen_private_paths(files, roots):
    needles = {value.lower() for root in roots for value in
               (str(root), str(root).replace("\\", "/"), str(root).replace("\\", "\\\\"))
               if len(value) > 4}
    absolute = re.compile(r"(?i)(?:[a-z]:[\\/][a-z0-9_$-][a-z0-9_. $-]*[\\/]|(?<!\\)\\\\[a-z0-9_$-][a-z0-9_. $-]*\\[a-z0-9_$-])")
    for name, data in files.items():
        views = (data.decode("utf-8", "replace"), data.decode("utf-16-le", "replace"),
                 data[1:].decode("utf-16-le", "replace"))
        require(not any(needle in view.lower() for needle in needles for view in views),
                f"Private path in package component: {name}")
        # Unmodified third-party binaries can carry upstream compiler paths.
        if name not in LOADER_FILES and name != "payload/openvr_api.dll":
            require(not any(absolute.search(view) for view in views),
                    f"Absolute Windows path in candidate component: {name}")


def toolchain(provenance):
    result = {}
    for key, pattern in {
        "dotnet": r"[0-9]+\.[0-9]+\.[0-9]+",
        "compiler": r"[0-9.]+(?: built by: [A-Za-z0-9_-]+)?",
        "windowsSdk": r"[0-9]+\.[0-9]+\.[0-9]+\.[0-9]+",
        "unity": r"[0-9]+\.[0-9]+\.[0-9]+f[0-9]+_[a-f0-9]+",
    }.items():
        require(re.fullmatch(pattern, provenance[key]), "Unexpected contributor tool version")
        result[key] = provenance[key]
    unity_names = {"UnityEngine.dll", "UnityEngine.CoreModule.dll",
                   "UnityEngine.ImageConversionModule.dll", "UnityEngine.UIModule.dll"}
    if "unityReferenceSet" in provenance:
        require(provenance["unityReferenceSet"] == "unity-2019.4.31f1-full",
                "Unknown contributor Unity reference set")
        result["unityReferenceSet"] = provenance["unityReferenceSet"]
        unity_names.add("UnityEngine.PhysicsModule.dll")
    for key, names in {
        "unitySha256": unity_names,
        "nuget103Sha256": {"microsoft.netframework.referenceassemblies",
                           "microsoft.netframework.referenceassemblies.net35"},
    }.items():
        hashes = provenance[key]
        require(isinstance(hashes, dict) and set(hashes) == names and all(
            isinstance(value, str) and re.fullmatch("[0-9a-fA-F]{64}", value) for value in hashes.values()),
                "Unexpected contributor dependency provenance")
        result[key] = hashes
    return result


def pack(artifacts, expected, loader, version, destination):
    require(re.fullmatch(r"[0-9A-Za-z][0-9A-Za-z._+-]{0,63}", version) and not version.endswith("."),
            "Expected a simple release candidate version")
    require(not destination.exists(), "Choose a fresh private candidate destination")
    destination.mkdir()
    with tempfile.TemporaryDirectory(prefix="ugevr-candidate-stage-") as local:
        stage = Path(local)
        public, symbols = stage / "public", stage / "private-symbols"
        flat_snapshot(artifacts / "public", public)
        flat_snapshot(artifacts / "private-symbols", symbols)
        verify_artifacts(public, symbols, expected)
        manifest_bytes = (public / "manifest.json").read_bytes()
        manifest = record(manifest_bytes)
        revision = manifest["revision"]
        files = loader_payload(loader)
        sources = committed_files(revision)
        require(digest(sources["scripts/templates/BepInEx-5.4.23.5.cfg"]) == CONFIG,
                "Pinned loader configuration changed")
        provenance = record((symbols / "provenance.json").read_bytes())
        require(provenance["bepInExSha256"].lower() == BEPINEX, "Contributor loader reference pin differs")
        files.update({COMMITTED[name]: data for name, data in sources.items()})
        files.update({target: (public / name).read_bytes() for name, target in mapping(manifest).items()})
        files[MANIFEST] = manifest_bytes
        if "luaOfflineExample" in manifest:
            require(re.fullmatch(r"(?:[A-Za-z0-9 ._()+,-]|(?<=[A-Za-z0-9])/(?=[A-Za-z0-9]))+", manifest["luaOfflineExample"]["tarVersion"]),
                    "Unexpected Lua archive tool version")
        include_frontend = manifest.get("consoleFrontend") is True
        frontend_help = ("Run dotnet controller/UGEVR.Frontend.dll for console usage.\n"
                         if include_frontend else "")
        files["README.txt"] = (
            "UGEVR release candidate. Offline packaging evidence only.\n"
            "Use dotnet controller/UGEVR.Controller.dll help with the x64 .NET 10 runtime.\n"
            "Transient deployment uses scripts/Deploy-Session.ps1 and PowerShell 7.\n"
            "Pose examples are separate from the game payload.\n" + frontend_help
        ).encode("ascii")
        dist = dict(schema_version=1, package_version=version, source_revision=revision, source_dirty=False,
                    stage="release-candidate", support_state="unverified", physical_gameplay="unvalidated",
                    game_payload="payload", manifest_self_hash="excluded", bep_inex_version="5.4.23.5",
                    bepinex_archive_sha256=BEPINEX,
                    project_license=project_license(sources["THIRD_PARTY_NOTICES.md"]),
                    omissions=OMISSIONS + ([] if include_frontend else ["console frontend"]),
                    contributor_manifest_sha256=digest(manifest_bytes),
                    private_symbol_manifest_sha256=manifest["symbolManifestSha256"],
                    toolchain=toolchain(provenance),
                    source_files=[dict(path=name, sha256=digest(data)) for name, data in sources.items()],
                    files=[dict(path=name, sha256=digest(data)) for name, data in sorted(files.items())])
        # JSON is a YAML subset; release_readiness reads this schema without a new parser.
        files["distribution.yaml"] = encoded(dist)
        screen_private_paths(files, [ROOT, artifacts, loader.parent, destination, stage, Path.home()])
        archive = destination / f"UGEVR-candidate-{version}.zip"
        with ZipFile(archive, "x", compression=ZIP_DEFLATED) as bundle:
            for name, data in sorted(files.items()):
                bundle.writestr(name, data)
        archive_sha = digest(archive.read_bytes())
        archive_identity(archive, archive_sha)
        flat_snapshot(symbols, destination / "private-symbols")
    return dict(archive=archive.name, archiveSha256=archive_sha,
                privateSymbolManifestSha256=manifest["symbolManifestSha256"])


def verify(archive, expected, symbols, extracted):
    """Verify the caller pin and extract the same private snapshot for offline use."""
    require(not extracted.exists(), "Choose a fresh extraction destination")
    with tempfile.TemporaryDirectory(prefix="ugevr-candidate-verify-") as local:
        stage = Path(local)
        snapshot = stage / "candidate.zip"
        shutil.copyfile(archive, snapshot)
        package, members = archive_identity(snapshot, expected)
        with ZipFile(snapshot) as bundle:
            distribution = record(bundle.read("distribution.yaml"))
            manifest_bytes = bundle.read(MANIFEST)
            manifest = record(manifest_bytes)
            omissions = distribution.get("omissions")
            include_frontend = manifest.get("consoleFrontend") is True
            expected_omissions = OMISSIONS + ([] if include_frontend else ["console frontend"])
            historical_omissions = [*OMISSIONS[:2], "SDK controller apphost and console frontend", *OMISSIONS[3:]]
            require(distribution["stage"] == "release-candidate" and
                    distribution["support_state"] == "unverified" and
                    distribution["physical_gameplay"] == "unvalidated" and
                    distribution["bepinex_archive_sha256"] == BEPINEX and
                    manifest["revision"] == package["sourceRevision"] and
                    distribution["contributor_manifest_sha256"] == digest(manifest_bytes) and
                    distribution["private_symbol_manifest_sha256"] == manifest["symbolManifestSha256"],
                    "Invalid release candidate metadata")
            require(omissions == expected_omissions or (not include_frontend and omissions == historical_omissions),
                    "Unexpected or missing release omissions")
            expected_members = LOADER_FILES | set(COMMITTED.values()) | set(mapping(manifest).values())
            require(set(members) == expected_members | {MANIFEST, "README.txt"} and
                    members["payload/BepInEx/config/BepInEx.cfg"] == CONFIG,
                    "Unexpected release candidate membership")
            public = stage / "public"
            public.mkdir()
            (public / "manifest.json").write_bytes(manifest_bytes)
            for name, target in mapping(manifest).items():
                (public / name).write_bytes(bundle.read(target))
            private = stage / "private-symbols"
            flat_snapshot(symbols, private)
            verify_artifacts(public, private, distribution["contributor_manifest_sha256"])
            private_hashes = record((private / "manifest.json").read_bytes())["sha256"]
            coverage = {name: {"state": "unavailable"} for name in sorted(members)
                        if Path(name).suffix.lower() in (".dll", ".exe", ".obj")}
            for name, target in mapping(manifest).items():
                pdb = Path(name).with_suffix(".pdb").name
                if target in coverage and pdb in private_hashes:
                    coverage[target] = dict(state="verified-private", pdb=pdb, sha256=private_hashes[pdb].lower())
            extracted.mkdir()
            for name in [*members, "distribution.yaml"]:
                path = extracted / name
                path.parent.mkdir(parents=True, exist_ok=True)
                with path.open("xb") as stream:
                    stream.write(bundle.read(name))
    return dict(package, componentSha256=members, omissions=omissions,
                privateSymbolManifestSha256=manifest["symbolManifestSha256"].lower(),
                symbolCoverage=coverage)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="operation", required=True)
    create = commands.add_parser("pack")
    create.add_argument("--artifacts", type=Path, required=True)
    create.add_argument("--contributor-sha256", required=True)
    create.add_argument("--bepinex", type=Path, required=True)
    create.add_argument("--version", required=True)
    create.add_argument("--destination", type=Path, required=True)
    check = commands.add_parser("verify")
    check.add_argument("--archive", type=Path, required=True)
    check.add_argument("--sha256", required=True)
    check.add_argument("--symbols", type=Path, required=True)
    check.add_argument("--extract-to", type=Path, required=True)
    args = parser.parse_args()
    try:
        if args.operation == "pack":
            result = pack(args.artifacts.resolve(), args.contributor_sha256, args.bepinex.resolve(),
                          args.version, args.destination.resolve())
        else:
            result = verify(args.archive, args.sha256, args.symbols.resolve(), args.extract_to.resolve())
    except (OSError, ValueError, KeyError, TypeError, BadZipFile, subprocess.SubprocessError):
        parser.exit(2, "Candidate operation refused. Check pins, artifact inventory and fresh destination.\n")
    print(json.dumps(result))


if __name__ == "__main__":
    main()
