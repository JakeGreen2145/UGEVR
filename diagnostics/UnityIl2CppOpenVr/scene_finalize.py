"""Compare two independently pinned SteamVR inventories and seal a completed IL2CPP Scene."""
import argparse
from datetime import datetime
import json
from pathlib import Path
import stat
import sys

import scene_capture
from single_scene import exact_x, file_sha, read_pin, utc, write_atomic_json

sys.path.insert(0, str(Path(__file__).resolve().parents[2]))
from diagnostics import il2cpp_openvr_stack_evidence as evidence
from diagnostics.il2cpp_openvr_stack_evidence import require, sha, read_local


CORE = ("steamxr_win64.json", "bin/win64/openxr_loader.dll", "bin/vrclient_x64.dll",
        "bin/win64/vrserver.exe", "bin/win64/vrmonitor.exe", "bin/win64/vrcompositor.exe")


def snapshot(root):
    """Inspect metadata only outside the six runtime binaries. Never read a save payload."""
    require(root.is_absolute() and root.name.casefold() == "steamvr" and
            root.resolve(strict=True) == root, "Expected canonical installed SteamVR directory")
    pending = [root]
    metadata = []
    core = {}
    save_count = save_bytes = 0
    while pending:
        directory = pending.pop()
        for path in directory.iterdir():
            info = path.lstat()
            require(not getattr(info, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT
                    and not path.is_symlink(), "Unexpected linked entry")
            if stat.S_ISDIR(info.st_mode):
                pending.append(path)
                continue
            require(stat.S_ISREG(info.st_mode), "Non-file entry in installed tree")
            relative = path.relative_to(root).as_posix().casefold()
            if relative.startswith("tools/steamvr_environments/game/steamtours/save/"):
                save_count += 1
                save_bytes += info.st_size
                continue
            metadata.append((relative, info.st_size, info.st_mtime_ns))
            if relative in CORE:
                require(info.st_nlink == 1 and relative not in core, "Linked or duplicate core file")
                core[relative] = file_sha(path)
    require(set(core) == set(CORE), "Incomplete installed SteamVR core")
    return dict(observedUtc=utc(), root=str(root), files=len(metadata), core=core,
                metadataSha256=sha(json.dumps(sorted(metadata)).encode()),
                saveAggregate=dict(files=save_count, bytes=save_bytes))


def compare(before, after, job):
    fields = {"observedUtc", "root", "files", "core", "metadataSha256", "saveAggregate"}
    require(set(before) == set(after) == fields and set(before["core"]) == set(CORE) and
            before["files"] >= len(CORE) and evidence.is_sha(before["metadataSha256"]) and
            all(evidence.is_sha(v) for v in before["core"].values()) and
            all(before[k] == after[k] for k in fields - {"observedUtc"}),
            "Installed metadata, core hashes or save aggregate changed")
    start, end = datetime.fromisoformat(job["started_at"]), datetime.fromisoformat(job["finished_at"])
    require(datetime.fromisoformat(before["observedUtc"]) < start < end <
            datetime.fromisoformat(after["observedUtc"]), "Snapshots do not bracket the original runtime Job")


def runtime_summary(observations, before, handoff, player_hash):
    final = observations["finalInventory"]
    player = observations["player"]
    modules = player["modules"]
    require(observations["nonce"] == handoff["nonce"] and
            observations["appKey"] == handoff["appKey"] == evidence.APP_KEY and
            final["loadedDrivers"] == ["unityvrtest"] and final["serial"] == evidence.SERIAL and
            final["gracefulExit"] is True and final["serverPid"] == before["processes"]["server"]["pid"],
            "Final server, Scene or driver differs")
    # Historical replay uses originalSteamUntouched to mean installed pre/post equality only.
    return dict(provider="unityvrtest", serial=final["serial"], appKey=handoff["appKey"],
                preLaunchInventory=True, runtimeStopped=True, scopeBefore=[], scopeAfter=[],
                originalSteamUntouched=True, serverPid=final["serverPid"],
                compositorPid=before["processes"]["compositor"]["pid"],
                playerPid=player["pid"], playerCreationUtc=player["creationUtc"], playerSha256=player_hash,
                loadedOpenVrSha256=modules["openvr_api.dll"]["sha256"],
                loadedBridgeSha256=modules["unityvrrenderbridge.dll"]["sha256"],
                loadedVrClientSha256=modules["vrclient_x64.dll"]["sha256"],
                serverLog=final["log"], serverLogSha256=final["logSha256"].lower(),
                config=final["config"], runtime=final["runtime"], driver=final["driverPath"])


def keep(path, data):
    if path.exists():
        require(read_local(path.parent, path, len(data)) == data, "Retained original differs")
    else:
        with path.open("xb") as stream:
            stream.write(data)


def finalize(root, launch, disposition_sha, compact_sha, after_sha):
    require(launch["sceneProfile"] == "il2cpp-d3d11" and Path(launch["evidence"]) == root,
            "Wrong activation profile or audit directory")
    disposition = read_pin(exact_x(root / "independent-player-disposition.json"), disposition_sha)
    require(type(disposition["supervisorExit"]) is int and disposition["supervisorExit"] == 0 and disposition["sceneProfile"] == launch["sceneProfile"] and
            scene_capture.cleanup(root, disposition, disposition_sha, compact_sha, verify_removed=True),
            "Scene refused or cleanup incomplete")
    pipeline = disposition["pipeline"]
    originals = evidence.original_names(pipeline)
    player = exact_x(launch["player"])
    project = player.parent.parent
    package = read_pin(root / "package.json", launch["packageSha256"])
    build = read_pin(root / "build-job.json", launch["buildJobSha256"])
    handoff = read_pin(root / "handoff.json", disposition["handoffSha256"])
    observed = read_pin(root / "runtime-observations.json", disposition["runtimeObservationsSha256"])
    compact = read_pin(root / "scene-capture-compact.json", compact_sha)
    require(player == project / "Player" / evidence.EXE and handoff["player"] == str(player)
            and handoff["nonce"] == launch["nonce"] and handoff["playerArgv"] == launch["playerArgv"]
            and launch["appKey"] == handoff["appKey"] and launch["playerSha256"] == package["player"][evidence.EXE]
            and compact["metrics"] == evidence.json_object(read_local(root, root / "mirror-metrics.json", 1 << 20)),
            "Activation, original handoff or mirror measurements changed")
    baseline = read_pin(exact_x(launch["installedSteamvrBaseline"]), launch["installedSteamvrBaselineSha256"])
    post = read_pin(exact_x(root / "installed-steamvr-postflight.json"), after_sha)
    compare(baseline, post, read_pin(root / "runtime-job.json", disposition["runtimeJobSha256"]))
    require(baseline["core"]["bin/vrclient_x64.dll"]
            == launch["runtimeClientSha256"], "Private client differs from approved installed baseline")
    before = evidence.json_object(read_local(root, root / "runtime-before.json", 1 << 20))
    runtime = runtime_summary(observed, before, handoff, launch["playerSha256"])
    require(handoff["admittedPrefixSha256"].lower() == file_sha(root / "server-prefix.log") and
            observed["player"]["modules"] == evidence.json_object(
                read_local(root, root / "player-module-observations.json", 1 << 20)),
            "Changed original driver prefix or module observations")
    if pipeline != "Built-in":
        for relative in ("srp-stage.json", "Packages/packages-lock.json"):
            keep(root / Path(relative).name, read_local(project, project / relative, 1 << 20))
    runtime.update(installedBaselineSha256=launch["installedSteamvrBaselineSha256"],
                   installedPostflightSha256=after_sha, dispositionSha256=disposition_sha,
                   compactSha256=compact_sha)
    keep(root / "runtime.json", (json.dumps(runtime, indent=2) + "\n").encode())
    receipt = dict(route=dict(evidence.ROUTE, pipeline=pipeline), nonce=handoff["nonce"],
                   project=str(project), source=package["source"], editorPath=build["argv"][0],
                   runtimeClientSha256=launch["runtimeClientSha256"],
                   pins={name: evidence.digest_file(root, root / name) for name in sorted(originals)})
    result = evidence.verify_receipt(root, receipt, pipeline)
    write_atomic_json(root / "receipt.json", receipt)
    return dict(receiptSha256=file_sha(root / "receipt.json"), replay=result)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="action", required=True)
    collect = commands.add_parser("snapshot")
    collect.add_argument("installed", type=Path)
    collect.add_argument("output", type=Path)
    publish = commands.add_parser("seal")
    publish.add_argument("audit", type=Path)
    publish.add_argument("activation", type=Path)
    for name in ("activation", "disposition", "compact", "postflight"):
        publish.add_argument("--" + name + "-sha256", required=True)
    args = parser.parse_args()
    if args.action == "snapshot":
        destination = exact_x(args.output.parent)
        require(not destination.is_relative_to(args.installed.resolve(strict=True)) and
                "steamapps" not in (part.casefold() for part in destination.parts),
                "Snapshots must stay outside Steam installations")
        write_atomic_json(args.output, snapshot(args.installed))
        print(file_sha(args.output))
    else:
        print(json.dumps(finalize(exact_x(args.audit), read_pin(exact_x(args.activation), args.activation_sha256),
                                  args.disposition_sha256, args.compact_sha256, args.postflight_sha256)))
