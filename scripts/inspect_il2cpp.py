"""Supplement controller inspect JSON with optional Unity 2019 generated-source evidence."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import stat
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[1]
sys.dont_write_bytecode = True
sys.path.insert(0, str(ROOT / "diagnostics/UnityIl2CppStereo"))
from generated_core import CALLBACKS, EXECUTE, LINKS, definitions, evidence

CLI = ROOT / "controller/UGEVR.Controller/bin/Release/net10.0/UGEVR.Controller.dll"
PLAYER = ("selected_executable", "unity_player_module", "il2cpp_native_candidate", "il2cpp_metadata_candidate")
DIRECT = {"UnityEngine.Camera::get_main()", "UnityEngine.Camera::Render()",
          "UnityEngine.Camera::CopyFrom(UnityEngine.Camera)", "UnityEngine.Texture::GetNativeTexturePtr()", EXECUTE}


def local(path):
    if not path.is_absolute() or path.drive.startswith("\\") or ".." in path.parts or ":" in str(path)[len(path.drive):]:
        raise ValueError("Supply an absolute local path without parent traversal or alternate streams.")
    for item in [*reversed(path.parents), path]:
        info = item.lstat()
        if stat.S_ISLNK(info.st_mode) or getattr(info, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT:
            raise ValueError("Linked paths are unavailable for offline inspection.")
    return path


def inspect(exe):
    dotnet = Path(os.environ["ProgramFiles"]) / "dotnet/dotnet.exe"
    result = subprocess.run([dotnet, CLI, "inspect", "--game-exe", local(exe), "--format", "json"],
                            capture_output=True, cwd=ROOT, timeout=20)
    if result.returncode:
        raise ValueError("Controller inspection refused. Run inspect directly for details.")
    return json.loads(result.stdout)


def player_files(report):
    return {a["role"]: a["sha256"] for a in report["artifacts"]
            if a["state"] == "observed" and a["role"] in PLAYER}


def reader_eligibility(report):
    # A wrapper version, metadata header or folder name cannot date the emitter.
    unity = report["unity"]
    family = unity["version_family"]
    if unity["version_state"] == "conflicting_version_evidence":
        return "conflicting_versions"
    if not family or not any(v["artifact"] == "UnityPlayer.dll" and
                             v["source"] == "pe_fixed_product_version" and v["family"] == family
                             for v in unity["version_evidence"]):
        return "player_version_unknown"
    return "eligible" if re.fullmatch(r"2019\.[0-9]+\.[0-9]+", family) else "unsupported_unity_version"


def sources(directory, hashes):
    remaining = 64 * 1024 * 1024
    parts = {}
    for count, path in enumerate(local(directory).iterdir(), 1):
        if count > 4096:
            raise ValueError("Generated directory entry limit exceeded.")
        match = re.fullmatch(r"UnityEngine\.CoreModule([0-9]{0,5})\.cpp", path.name)
        if match:
            number = int(match[1] or "0")
            if number in parts or len(parts) >= 32:
                raise ValueError("Ambiguous or excessive CoreModule fragments.")
            parts[number] = path
    if not parts or set(parts) != set(range(len(parts))):
        raise ValueError("Missing or discontinuous generated CoreModule sources.")
    for _, path in sorted(parts.items()):
        if not local(path).is_file():
            raise ValueError("Expected regular generated source.")
        with path.open("rb") as stream:
            data = stream.read(min(remaining, 16 * 1024 * 1024) + 1)
        remaining -= len(data)
        if remaining < 0 or len(data) > 16 * 1024 * 1024:
            raise ValueError("Generated source size limit exceeded.")
        hashes[path.name] = hashlib.sha256(data).hexdigest()
        yield data.decode("utf-8-sig").replace("\r\n", "\n")


def correlation(signature, wrapper, aot):
    api = signature.split(" ", 1)[1]
    if wrapper in ("throwing_stub", "no_il_body", "not_observed", "ambiguous"):
        return "wrapper_gap"
    if "::get_onPreRender(" in api or "::set_onPreRender(" in api:
        return "field_access_only" if wrapper == "static_field_marker" else "unknown"
    if wrapper != "runtime_invoke_marker":
        return "unknown"
    if api in CALLBACKS:
        expected = "callback_dispatch_marker"
    elif api in LINKS or api in DIRECT:
        expected = "engine_dispatch_marker"
    else:
        expected = "body_only"
    return "markers_observed" if aot == expected else "unknown"


def enrich(report, exe, player):
    adapter = report["engine_adapter"]
    facts = adapter.get("il2_cpp")
    if not facts or not facts.get("interop_methods"):
        raise ValueError("IL2CPP evidence unavailable. Check the selected player and rebuild the controller.")
    files = player_files(report)
    hashes = {}
    index = None
    eligibility = reader_eligibility(report)
    result = "not_supplied"
    if player:
        pristine = inspect(local(player) / exe.name)
        if len(files) != len(PLAYER) or player_files(pristine) != files:
            raise ValueError("Player identity incomplete or mismatched. Supply the original build of this copy.")
        if eligibility == "eligible":
            eligibility = reader_eligibility(pristine)
        if eligibility == "eligible":
            folder = player / (exe.stem + "_BackUpThisFolder_ButDontShipItWithYourGame") / "il2cppOutput"
            index = definitions(sources(folder, hashes), [m["signature"] for m in facts["interop_methods"]])
            result = "inspected"
        else:
            result = "not_inspected"
    for method in facts["interop_methods"]:
        signature = method["signature"]
        aot = result if index is None else evidence(index, signature)
        method.update(generated_cpp=aot, observation=correlation(signature, method["body"], aot))
    identity = dict(inputs_sha256=adapter["inputs_sha256"], player_sha256=files, generated_sha256=hashes,
                    core_wrapper_sha256=next((a["sha256"] for a in report["artifacts"]
                                              if a["role"] == "interop_wrapper_candidate"), None))
    facts["offline_evidence"] = dict(
        **identity,
        identity_sha256=hashlib.sha256(json.dumps(identity, sort_keys=True, separators=(",", ":")).encode()).hexdigest()
        if adapter["inputs_sha256"] else None,
        loader_pins_matched=not (facts["missing_loader_files"] or facts["unverified_loader_files"]),
        source_reader=dict(format="unity_2019_coremodule", eligibility=eligibility, result=result),
        source_pairing="four_player_hashes_matched" if player else "not_supplied",
        native_callability="unknown", callback_delivery="unknown", stripping="unknown")
    return report


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--game-exe", type=Path, required=True, help="Executable in the prepared copy")
    parser.add_argument("--player", type=Path, help="Original build folder with retained il2cppOutput")
    args = parser.parse_args()
    try:
        report = enrich(inspect(args.game_exe), args.game_exe, args.player)
        print(json.dumps(report, indent=2))
    except (ValueError, OSError, subprocess.TimeoutExpired) as error:
        parser.error(str(error))


if __name__ == "__main__":
    main()
