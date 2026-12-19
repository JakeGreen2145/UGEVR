"""Supplement controller inspect JSON with offline source, manifest and capability evidence."""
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


MANIFEST_LIMIT = 64 * 1024
SIGNALS = ("UnityEngine.CoreModule", "Unity.RenderPipelines.Core.Runtime",
           "Unity.RenderPipelines.HighDefinition.Runtime", "Unity.RenderPipelines.Universal.Runtime",
           "UnityEngine.XRModule", "UnityEngine.VRModule", "Unity.XR.OpenXR", "Unity.XR.Management")


def distinct_fields(pairs):
    fields = dict(pairs)
    if len(fields) != len(pairs):
        raise ValueError("Duplicate JSON field")
    return fields


def invalid_constant(value):
    raise ValueError("Non-JSON constant")


def assembly_label(value):
    return (isinstance(value, str) and value and value == value.strip() and value.isprintable()
            and not any(c in value for c in "/\\:"))


def assembly_names(data):
    names, types = data["names"], data["types"]
    if (not isinstance(names, list) or not isinstance(types, list) or len(names) != len(types)
            or not all(type(t) is int for t in types)
            or not all(isinstance(n, str) and n.endswith(".dll") and assembly_label(n[:-4]) for n in names)
            or len(set(names)) != len(names)):
        raise ValueError("Invalid assembly list")
    return set(names)


def startup_names(data):
    rows = data["root"]
    if not isinstance(rows, list) or not all(isinstance(row, dict) and assembly_label(row.get("assemblyName"))
                                             for row in rows):
        raise ValueError("Invalid startup list")
    return [row["assemblyName"] for row in rows]


def read_manifest(path, extract):
    try:
        info = local(path).lstat()
        if not stat.S_ISREG(info.st_mode) or info.st_size > MANIFEST_LIMIT:
            return {"state": "refused"}, None
        with path.open("rb") as stream:
            raw = stream.read(MANIFEST_LIMIT + 1)
            end = os.fstat(stream.fileno())
        if (len(raw) != info.st_size or end.st_size != info.st_size or end.st_mtime_ns != info.st_mtime_ns
                or not os.path.samestat(info, end)):
            return {"state": "refused"}, None
    except FileNotFoundError:
        return {"state": "missing"}, None
    except (ValueError, OSError):
        return {"state": "refused"}, None
    digest = hashlib.sha256(raw).hexdigest()
    try:
        data = json.loads(raw.decode("utf-8-sig"), object_pairs_hook=distinct_fields, parse_constant=invalid_constant)
        values = extract(data)
    except (ValueError, KeyError, TypeError, RecursionError):
        return dict(state="malformed", sha256=digest), None
    return dict(state="observed", sha256=digest, count=len(values)), values


def shipped_manifests(exe):
    folder = exe.parent / (exe.stem + "_Data")
    assemblies, names = read_manifest(folder / "ScriptingAssemblies.json", assembly_names)
    startup, records = read_manifest(folder / "RuntimeInitializeOnLoads.json", startup_names)
    matched = unmatched = None
    if names is not None and records is not None:
        matched = sum(name + ".dll" in names for name in records)
        unmatched = len(records) - matched
    signals = {key: dict(listed=key + ".dll" in names if names is not None else None,
                         startup_records=records.count(key) if records is not None else None)
               for key in SIGNALS}
    return dict(assemblies=assemblies, startup=startup, matched=matched, unmatched=unmatched,
                signals=signals, active_pipeline="unknown", active_xr="unknown")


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


def capability_evidence(report):
    facts = report["engine_adapter"]["il2_cpp"]
    state = next((a["state"] for a in report["artifacts"] if a["role"] == "interop_wrapper_candidate"),
                 "unknown")
    # Scheduler and scene requirements also appear in the original method list.
    methods = {row["signature"]: row["body"] for row in facts["interop_methods"]}
    for group in facts["hosted_capabilities"].values():
        for row in group["required_methods"]:
            if methods.setdefault(row["signature"], row["body"]) != row["body"]:
                raise ValueError("Conflicting wrapper observations for the same signature.")

    gaps = {}
    for signature, body in methods.items():
        if body in ("not_observed", "ambiguous", "no_il_body", "throwing_stub"):
            gaps.setdefault(body, []).append(signature)
    unknown = sum(body == "unknown" for body in methods.values())
    if state != "observed" or unknown == len(methods):
        finding = "dependency_unavailable"
        action = "Supply readable CoreModule interop attributable to this exact build."
    elif gaps:
        finding = "wrapper_gap"
        action = "Check the exact wrapper signatures against matching producer retention and body evidence."
    elif unknown:
        finding = "incomplete_wrapper_evidence"
        action = "Resolve unknown wrapper observations before comparing producer evidence."
    else:
        finding = "wrapper_rows_observed"
        action = "Review individual invocation markers and compare matching producer evidence."
    return dict(core_wrapper_state=state, finding=finding, next_step=action,
                unique_signatures=len(methods), unknown_signatures=unknown, wrapper_gaps=gaps,
                missing_loader_files=len(facts["missing_loader_files"]),
                unverified_loader_files=len(facts["unverified_loader_files"]),
                stripping="unknown", native_callability="unknown")


def declarations(report, exe):
    facts = report["engine_adapter"]["il2_cpp"]
    expected = player_files(report).get("il2cpp_metadata_candidate")
    result = dict(metadata_sha256=expected, stripping="unknown", bodies="unknown",
                  callability="unknown", callback_delivery="unknown")
    if not expected:
        return dict(result, state="metadata_unavailable")
    # The cooperative 2019.4.31f1 fixtures report this full native PE value.
    # A shared family or managed version cannot identify the metadata layout.
    native_versions = [v.get("value") for v in report["unity"]["version_evidence"]
                       if v["artifact"] == "UnityPlayer.dll" and v["source"] == "pe_fixed_product_version"]
    if (reader_eligibility(report) != "eligible" or report["unity"]["version_family"] != "2019.4.31"
            or native_versions != ["2019.4.31.23231"] or facts["metadata_header_version"] != 24):
        return dict(result, state="unsupported_layout")
    path = exe.parent / (exe.stem + "_Data") / "il2cpp_data/Metadata/global-metadata.dat"
    limit = 32 * 1024 * 1024
    try:
        info = local(path).lstat()
        if not stat.S_ISREG(info.st_mode) or info.st_size > limit:
            return dict(result, state="refused")
        with path.open("rb") as stream:
            raw = stream.read(limit + 1)
    except (ValueError, OSError):
        return dict(result, state="refused")
    if len(raw) > limit or hashlib.sha256(raw).hexdigest() != expected:
        return dict(result, state="identity_mismatch")

    # -I omits the script directory. Import only from the trusted checkout.
    sys.path.insert(0, str(ROOT / "scripts"))
    try:
        from il2cpp_declarations import inventory
    finally:
        sys.path.pop(0)
    try:
        observed = inventory(raw, [row["signature"] for row in facts["interop_methods"]])
    except ValueError:
        return dict(result, state="malformed_or_unsupported")
    # Keep wrapper and generated dispatcher observations independent of the
    # nested Invoke declaration. None establishes that delivery occurred.
    rows = {row["signature"]: row for row in facts["interop_methods"]}
    callback = "UnityEngine.Camera/CameraCallback"
    getter = rows.get(f"{callback} UnityEngine.Camera::get_onPreRender()", {})
    setter = rows.get(f"System.Void UnityEngine.Camera::set_onPreRender({callback})", {})
    fire = rows.get("System.Void UnityEngine.Camera::FireOnPreRender(UnityEngine.Camera)", {})
    observed["camera_callback"].update(
        getter_wrapper=getter.get("body", "unknown"), setter_wrapper=setter.get("body", "unknown"),
        generated_dispatch=fire.get("generated_cpp", "unknown"))
    return dict(result, state="inspected", **observed)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--game-exe", type=Path, required=True, help="Executable in the prepared copy")
    parser.add_argument("--player", type=Path, help="Original build folder with retained il2cppOutput")
    parser.add_argument("--manifests", action="store_true", help="Compare shipped assembly and startup declarations")
    parser.add_argument("--capabilities", action="store_true", help="Separate dependency and wrapper evidence gaps")
    parser.add_argument("--declarations", action="store_true", help="Inventory cooperative 2019.4.31 metadata declarations")
    args = parser.parse_args()
    try:
        report = enrich(inspect(args.game_exe), args.game_exe, args.player)
        if args.manifests:
            report["engine_adapter"]["il2_cpp"]["shipped_manifests"] = shipped_manifests(args.game_exe)
        if args.capabilities:
            report["engine_adapter"]["il2_cpp"]["capability_evidence"] = capability_evidence(report)
        if args.declarations:
            report["engine_adapter"]["il2_cpp"]["declarations"] = declarations(report, args.game_exe)
        print(json.dumps(report, indent=2))
    except (ValueError, OSError, subprocess.TimeoutExpired) as error:
        parser.error(str(error))


if __name__ == "__main__":
    main()
