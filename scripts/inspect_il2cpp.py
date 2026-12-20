"""Supplement controller inspect JSON with offline source, manifest and capability evidence."""
import argparse
from collections import Counter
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
from generated_core import CALLBACKS, EXECUTE, ISSUE, LINKS, definitions, evidence, target_key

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


CORE_FRAGMENT = re.compile(r"UnityEngine\.CoreModule([0-9]{0,5})\.cpp")


def sources(directory, hashes):
    remaining = 64 * 1024 * 1024
    parts = {}
    for count, path in enumerate(local(directory).iterdir(), 1):
        if count > 4096:
            raise ValueError("Generated directory entry limit exceeded.")
        match = CORE_FRAGMENT.fullmatch(path.name)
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


def identity_digest(identity):
    return hashlib.sha256(json.dumps(identity, sort_keys=True, separators=(",", ":")).encode()).hexdigest()


BUFFER = "System.Void UnityEngine.Rendering.CommandBuffer::"
CAMERA_READ = {
    "main": "UnityEngine.Camera UnityEngine.Camera::get_main()",
    "equality": "System.Boolean UnityEngine.Object::op_Equality(UnityEngine.Object,UnityEngine.Object)",
    "position": "UnityEngine.Vector3 UnityEngine.Transform::get_position()",
    "rotation": "UnityEngine.Quaternion UnityEngine.Transform::get_rotation()",
}
POSE_TARGETS = {CAMERA_READ[k]: target_key(LINKS[CAMERA_READ[k].split(" ", 1)[1]])
                for k in ("position", "rotation")}
POSE_TYPES = {"position": "Vector3", "rotation": "Quaternion"}
OBJECT_TARGETS = {
    "compare": "System.Boolean UnityEngine.Object::CompareBaseObjects(UnityEngine.Object,UnityEngine.Object)",
    "alive": "System.Boolean UnityEngine.Object::IsNativeObjectAlive(UnityEngine.Object)",
    "pointer": "System.IntPtr UnityEngine.Object::GetCachedPtr()",
}
OBJECT_STEPS = {
    "equality": ("equality", "compare"),
    "null_tests": ("compare",),
    "surviving_operand": ("compare", "alive"),
    "reference_pair": ("compare",),
    "nonzero_pointer": ("alive", "pointer"),
    "cached_field": ("pointer",),
}
POSE_CHECKS = {"main.return"} | {name + "." + step for name in POSE_TYPES
                                for step in ("return", "output", "pair")}
GENERATED_BODIES = {"engine_dispatch_marker", "body_only", "exception_marker", "empty_body",
                    "ambiguous", "not_observed"}
EYE_DRAW = {
    "copy": "System.Void UnityEngine.Camera::CopyFrom(UnityEngine.Camera)",
    "render": "System.Void UnityEngine.Camera::Render()",
    "pointer": "System.IntPtr UnityEngine.Texture::GetNativeTexturePtr()",
}
EYE_STATE = {
    "read_target": "UnityEngine.RenderTexture UnityEngine.Camera::get_targetTexture()",
    "bind_target": "System.Void UnityEngine.Camera::set_targetTexture(UnityEngine.RenderTexture)",
    "save_active": "UnityEngine.RenderTexture UnityEngine.RenderTexture::get_active()",
    "restore_active": "System.Void UnityEngine.RenderTexture::set_active(UnityEngine.RenderTexture)",
    "created": "System.Boolean UnityEngine.RenderTexture::IsCreated()",
    "release": "System.Void UnityEngine.RenderTexture::Release()",
    "destroy": "System.Void UnityEngine.Object::Destroy(UnityEngine.Object)",
}
ACTIVE_TARGETS = {
    "get": "UnityEngine.RenderTexture UnityEngine.RenderTexture::GetActive()",
    "set": "System.Void UnityEngine.RenderTexture::SetActive(UnityEngine.RenderTexture)",
}
BINDING_STEPS = {
    "save_active": ("save_active", "get"), "restore_active": ("restore_active", "set"),
    "get": ("get",), "set": ("set",),
    "read_target": ("read_target",), "bind_target": ("bind_target",),
}
BINDING_TYPES = {
    "camera": ("read_target", "bind_target"),
    "texture": tuple(BINDING_STEPS),
}
TARGET_SETUP = {
    "limit": "System.Int32 UnityEngine.SystemInfo::get_maxTextureSize()",
    "constructor": "System.Void UnityEngine.RenderTexture::.ctor(System.Int32,System.Int32,System.Int32,"
                   "UnityEngine.RenderTextureFormat,UnityEngine.RenderTextureReadWrite)",
    "hide": "System.Void UnityEngine.Object::set_hideFlags(UnityEngine.HideFlags)",
    "set_mips": "System.Void UnityEngine.RenderTexture::set_useMipMap(System.Boolean)",
    "set_samples": "System.Void UnityEngine.RenderTexture::set_antiAliasing(System.Int32)",
    "create": "System.Boolean UnityEngine.RenderTexture::Create()",
    "width": "System.Int32 UnityEngine.RenderTexture::get_width()",
    "height": "System.Int32 UnityEngine.RenderTexture::get_height()",
    "format": "UnityEngine.RenderTextureFormat UnityEngine.RenderTexture::get_format()",
    "srgb": "System.Boolean UnityEngine.RenderTexture::get_sRGB()",
    "depth": "System.Int32 UnityEngine.RenderTexture::get_depth()",
    "dimension": "UnityEngine.Rendering.TextureDimension UnityEngine.RenderTexture::get_dimension()",
    "get_samples": "System.Int32 UnityEngine.RenderTexture::get_antiAliasing()",
    "get_mips": "System.Boolean UnityEngine.RenderTexture::get_useMipMap()",
}
SCHEDULER = dict(create=BUFFER + ".ctor()", record="System.Void " + ISSUE, execute="System.Void " + EXECUTE,
                 dispose=BUFFER + "Dispose()", dispose_bool=BUFFER + "Dispose(System.Boolean)")
BUFFER_TARGETS = {SCHEDULER[k]: target_key(LINKS[SCHEDULER[k].split(" ", 1)[1]]) for k in ("create", "record")}
GRAPHICS_FORMAT = "UnityEngine.Experimental.Rendering.GraphicsFormat"
RESOURCE_TARGETS = {
    "format": f"{GRAPHICS_FORMAT} UnityEngine.RenderTexture::GetCompatibleFormat("
              "UnityEngine.RenderTextureFormat,UnityEngine.RenderTextureReadWrite)",
    "constructor": f"System.Void UnityEngine.RenderTexture::.ctor(System.Int32,System.Int32,System.Int32,{GRAPHICS_FORMAT})",
    "create": "System.Void UnityEngine.RenderTexture::Internal_Create(UnityEngine.RenderTexture)",
    "destroy": "System.Void UnityEngine.Object::Destroy(UnityEngine.Object,System.Single)",
}
RESOURCE_EDGES = {
    "convert_and_construct": (TARGET_SETUP["constructor"], RESOURCE_TARGETS["format"], RESOURCE_TARGETS["constructor"]),
    "create_this": (RESOURCE_TARGETS["constructor"], RESOURCE_TARGETS["create"]),
    "destroy_zero": (EYE_STATE["destroy"], RESOURCE_TARGETS["destroy"]),
}


def binding_pattern(step, symbol, target):
    """Use placeholders for the build-local type suffixes, preserving pointer types."""
    if step == "save_active":
        return (f"RT * V_0 = NULL; {{ RT * L_0 = {target}(NULL); V_0 = L_0; "
                "goto IL_0009; } IL_0009: { RT * L_1 = V_0; return L_1; }")
    if step == "restore_active":
        return f"{{ RT * L_0 = ___value0; {target}(L_0, NULL); return; }}"
    result, parameters, args = {
        "get": ("RT *", "", ""),
        "set": ("void", "RT *", "___rt0"),
        "read_target": ("RT *", "CAM *", "__this"),
        "bind_target": ("void", "CAM *, RT *", "__this, ___value0"),
    }[step]
    signature = ACTIVE_TARGETS[step] if step in ACTIVE_TARGETS else EYE_STATE[step]
    api = signature.split(" ", 1)[1]
    invoke = f"_il2cpp_icall_func({args});"
    if result != "void":
        invoke = f"{result} retVal = {invoke} return retVal;"
    return (f"typedef {result} (*{symbol}_ftn) ({parameters}); static {symbol}_ftn _il2cpp_icall_func; "
            f"if (!_il2cpp_icall_func) _il2cpp_icall_func = ({symbol}_ftn)il2cpp_codegen_resolve_icall "
            f'("{api}"); {invoke}')


def binding_observations(index):
    signatures = {**EYE_STATE, **ACTIVE_TARGETS}
    bodies = {k: evidence(index, sig) for k, sig in ACTIVE_TARGETS.items()}
    calls = dict.fromkeys(BINDING_STEPS, "unresolved")
    types = {}
    for step, names in BINDING_STEPS.items():
        if any(not index.get(signatures[name]) for name in names):
            continue
        symbol, body = index[signatures[step]]
        target = index[signatures[names[1]]][0] if len(names) == 2 else None
        calls[step] = "not_observed"
        expected = "body_only" if target else "engine_dispatch_marker"
        if evidence(index, signatures[step]) != expected:
            continue
        # Require one consistent type per role before normalizing. Never let
        # literal placeholder names stand in for a generated type.
        text = " ".join(body.split())
        found = {}
        for role, keys in BINDING_TYPES.items():
            if step not in keys:
                continue
            prefix, placeholder = ("Camera", "CAM") if role == "camera" else ("RenderTexture", "RT")
            matches = set(re.findall(rf"\b{prefix}_t[0-9A-F]+\b", text))
            if len(matches) != 1 or re.search(rf"\b{placeholder}\b", text):
                break
            found[role] = matches.pop()
            text = text.replace(found[role], placeholder)
        else:
            if text == binding_pattern(step, symbol, target):
                calls[step] = "call_marker"
                types[step] = found
    for role, keys in BINDING_TYPES.items():
        # Never export build-local suffixes as cross-build identities.
        calls[role] = "unresolved"
        if all(k in types for k in keys):
            calls[role] = "same_type" if len({types[k][role] for k in keys}) == 1 else "different_type"
    return dict(bodies=bodies, calls=calls)


def resource_call(index, edge):
    """Match contiguous statements from the cooperative 2019 emitter only."""
    keys = RESOURCE_EDGES[edge]
    if not all(index.get(key) for key in keys):
        return "unresolved"
    symbols = [index[key][0] for key in keys]
    if len(set(symbols)) != len(keys):
        return "unresolved"
    # definitions() strips comments. Preserve statement boundaries and
    # require the same locals, receiver and argument order as the fixture.
    lines = [line.strip() for line in index[keys[0]][1].splitlines() if line.strip()]
    if edge == "convert_and_construct":
        expected = [f"int32_t L_{i} = ___{arg}{i};"
                    for i, arg in enumerate(("width", "height", "depth", "format", "readWrite"))]
        expected += [f"int32_t L_5 = {symbols[1]}(L_3, L_4, NULL);",
                     f"{symbols[2]}(__this, L_0, L_1, L_2, L_5, NULL);"]
    elif edge == "create_this":
        expected = [f"{symbols[1]}(__this, NULL);"]
    else:
        for i, line in enumerate(lines):
            if line != "V_0 = (0.0f);" or i + 5 > len(lines):
                continue
            obj = re.fullmatch(r"(Object_t[0-9A-F]+) \* L_0 = ___obj0;", lines[i + 1])
            if obj and lines[i + 2:i + 5] == [
                    "float L_1 = V_0;", f"IL2CPP_RUNTIME_CLASS_INIT({obj[1]}_il2cpp_TypeInfo_var);",
                    f"{symbols[1]}(L_0, L_1, NULL);"]:
                return "call_marker"
        return "not_observed"
    for i, line in enumerate(lines):
        if line != expected[0]:
            continue
        if lines[i:i + len(expected)] == expected:
            return "call_marker"
    return "not_observed"


BUFFER_LIFETIME = {"release": BUFFER + "ReleaseBuffer()", "finalizer": BUFFER + "Finalize()"}
BUFFER_STEPS = {
    "store_pointer": (SCHEDULER["create"], BUFFER_TARGETS[SCHEDULER["create"]]),
    "finalize_false": (BUFFER_LIFETIME["finalizer"], SCHEDULER["dispose_bool"]),
    "release_and_clear": (SCHEDULER["dispose_bool"], BUFFER_LIFETIME["release"]),
    "release_receiver": (BUFFER_LIFETIME["release"],),
}
FLAGS = "UnityEngine.Rendering.CommandBufferExecutionFlags"
EVENT_TARGETS = {
    "validate": f"System.Boolean UnityEngine.Rendering.CommandBuffer::ValidateAgainstExecutionFlags({FLAGS},{FLAGS})",
    "clear": BUFFER + "Clear()",
}
EVENT_STEPS = {
    "record_arguments": (SCHEDULER["record"], EVENT_TARGETS["validate"], BUFFER_TARGETS[SCHEDULER["record"]]),
    "validate_flags": (EVENT_TARGETS["validate"],),
    "issue_arguments": (BUFFER_TARGETS[SCHEDULER["record"]],),
    "execute_buffer": (SCHEDULER["execute"],),
    "clear_receiver": (EVENT_TARGETS["clear"],),
}
EVENT_ICALLS = {
    "validate_flags": ["bool retVal = _il2cpp_icall_func(__this, ___requiredFlags0, ___invalidFlags1);",
                       "return retVal;"],
    "issue_arguments": ["_il2cpp_icall_func(__this, ___callback0, ___eventID1, ___data2);"],
    "execute_buffer": ["_il2cpp_icall_func(___buffer0);"],
    "clear_receiver": ["_il2cpp_icall_func(__this);"],
}


def call_sequence(body, expected, *callees):
    lines = [line.strip() for line in body.splitlines() if line.strip()]
    # A second call (including one with other arguments) is not the retained pattern.
    for callee in callees:
        if len(re.findall(r"\b" + re.escape(callee) + r"\s*\(", body)) != 1:
            return "not_observed"
    return "call_marker" if any(lines[i:i + len(expected)] == expected for i in range(len(lines))) else "not_observed"


def object_pattern(step, body, target):
    """Recognize local statement sequences in the retained 2019 emitter."""
    if step == "cached_field":
        return body == ("intptr_t V_0; memset((&V_0), 0, sizeof(V_0)); { "
                        "intptr_t L_0 = __this->get_m_CachedPtr_0(); V_0 = (intptr_t)L_0; "
                        "goto IL_000a; } IL_000a: { intptr_t L_1 = V_0; return (intptr_t)L_1; }")

    types = set(re.findall(r"\bObject_t[0-9A-F]+(?= |_)", body))
    if len(types) != 1:
        return False
    obj = types.pop()
    init = f"IL2CPP_RUNTIME_CLASS_INIT({obj}_il2cpp_TypeInfo_var);"
    if target:
        calls = re.findall(r"\b" + target.rsplit("_m", 1)[0] + r"_m[0-9A-F]+ *\(", body)
        if len(calls) != (2 if step == "surviving_operand" else 1):
            return False
    if step == "equality":
        return body.endswith(
            f"{{ {obj} * L_0 = ___x0; {obj} * L_1 = ___y1; {init} "
            f"bool L_2 = {target}(L_0, L_1, NULL); V_0 = L_2; goto IL_000b; }} "
            "IL_000b: { bool L_3 = V_0; return L_3; }")
    if step == "null_tests":
        tests = "".join(
            f"{obj} * L_{i} = ___{arg}; V_{i} = (bool)((((RuntimeObject*)({obj} *)L_{i}) "
            "== ((RuntimeObject*)(RuntimeObject *)NULL))? 1 : 0); "
            for i, arg in enumerate(("lhs0", "rhs1")))
        return (tests + "bool L_2 = V_1; bool L_3 = V_0; V_2 = (bool)((int32_t)((int32_t)L_2&(int32_t)L_3)); "
                "bool L_4 = V_2; if (!L_4) { goto IL_0016; } } { V_3 = (bool)1; goto IL_0043; } IL_0016:") in body
    if step == "surviving_operand":
        # When rhs is null inspect lhs. When lhs is null inspect rhs.
        branches = ""
        for flag, temp, n, arg, label in ((1, 4, 5, "lhs0", "0029"), (0, 5, 9, "rhs1", "003c")):
            branches += (
                f" {{ bool L_{n} = V_{flag}; V_{temp} = L_{n}; bool L_{n+1} = V_{temp}; "
                f"if (!L_{n+1}) {{ goto IL_{label}; }} }} {{ {obj} * L_{n+2} = ___{arg}; {init} "
                f"bool L_{n+3} = {target}(L_{n+2}, NULL); "
                f"V_3 = (bool)((((int32_t)L_{n+3}) == ((int32_t)0))? 1 : 0); goto IL_0043; }} IL_{label}:")
        return "IL_0016:" + branches in body
    if step == "reference_pair":
        return body.endswith(
            f"IL_003c: {{ {obj} * L_13 = ___lhs0; {obj} * L_14 = ___rhs1; "
            f"V_3 = (bool)((((RuntimeObject*)({obj} *)L_13) == ((RuntimeObject*)({obj} *)L_14))? 1 : 0); "
            "goto IL_0043; } IL_0043: { bool L_15 = V_3; return L_15; }")
    if step == "nonzero_pointer":
        return re.search(
            re.escape(f"{{ {obj} * L_0 = ___o0; NullCheck(L_0); intptr_t L_1 = {target}(L_0, NULL); ")
            + r"bool L_2 = IntPtr_op_Inequality_m[0-9A-F]+"
            + re.escape("((intptr_t)L_1, (intptr_t)(0), NULL); V_0 = L_2; goto IL_0014; } "
                        "IL_0014: { bool L_3 = V_0; return L_3; }") + "$", body) is not None
    raise ValueError("Unknown object check.")


def object_observations(index):
    refs = dict(OBJECT_TARGETS, equality=CAMERA_READ["equality"])
    bodies = {k: evidence(index, sig) for k, sig in OBJECT_TARGETS.items()}
    calls = {}
    for step, names in OBJECT_STEPS.items():
        if any(not index.get(refs[name]) for name in names):
            calls[step] = "unresolved"
            continue
        caller = refs[names[0]]
        target = index[refs[names[1]]][0] if len(names) == 2 else None
        body = " ".join(index[caller][1].split())
        match = evidence(index, caller) == "body_only" and object_pattern(step, body, target)
        calls[step] = "call_marker" if match else "not_observed"
    return dict(bodies=bodies, calls=calls)


def camera_icall(index, signature, kind):
    """Capture the emitted result type only for the complete Unity 2019 internal call."""
    symbol, body = index[signature]
    api = signature.split(" ", 1)[1]
    if kind == "Camera":
        prototype = rf"typedef (Camera_t[0-9A-F]+) \* \(\*{symbol}_ftn\) \(\);"
        result = r"\1 \* retVal = _il2cpp_icall_func\(\); return retVal;"
    else:
        prototype = rf"typedef void \(\*{symbol}_ftn\) \(Transform_t[0-9A-F]+ \*, ({kind}_t[0-9A-F]+) \*\);"
        result = r"_il2cpp_icall_func\(__this, ___ret0\);"
    resolve = (f" static {symbol}_ftn _il2cpp_icall_func; if (!_il2cpp_icall_func) "
               f'_il2cpp_icall_func = ({symbol}_ftn)il2cpp_codegen_resolve_icall ("{api}"); ')
    return re.fullmatch(prototype + re.escape(resolve) + result, " ".join(body.split()))


def camera_paths(index):
    checks = dict.fromkeys(sorted(POSE_CHECKS), "unresolved")
    main = CAMERA_READ["main"]
    if index.get(main):
        matched = evidence(index, main) == "engine_dispatch_marker" and camera_icall(index, main, "Camera")
        checks["main.return"] = "call_marker" if matched else "not_observed"
    for name, kind in POSE_TYPES.items():
        getter = CAMERA_READ[name]
        target = POSE_TARGETS[getter]
        if not index.get(target):
            continue
        dispatched = evidence(index, target) == "engine_dispatch_marker"
        output = dispatched and camera_icall(index, target, kind)
        checks[name + ".output"] = "call_marker" if output else "not_observed"
        if not index.get(getter):
            continue
        # The generated suffix is local to one source set. Compare it within
        # this pair, never as an identity across different builds.
        symbol = index[target][0]
        returned = re.fullmatch(
            rf"({kind}_t[0-9A-F]+) V_0; memset\(\(&V_0\), 0, sizeof\(V_0\)\); "
            rf"\{{ {symbol}\(__this, \(\1 \*\)\(&V_0\), NULL\); \1 L_0 = V_0; return L_0; \}}",
            " ".join(index[getter][1].split()))
        if dispatched and evidence(index, getter) != "engine_dispatch_marker":
            returned = None
        checks[name + ".return"] = "call_marker" if returned else "not_observed"
        if output and returned:
            checks[name + ".pair"] = "same_type" if output[1] == returned[1] else "different_type"
    return checks


def event_step(index, step):
    keys = EVENT_STEPS[step]
    if any(not index.get(key) for key in keys):
        return "unresolved"
    symbol, body = index[keys[0]]
    if step == "record_arguments":
        validate, issue = (index[key][0] for key in keys[1:])
        expected = [f"{validate}(__this, 0, 2, NULL);",
                    "intptr_t L_4 = ___callback0;",
                    "int32_t L_5 = ___eventID1;",
                    "intptr_t L_6 = ___data2;",
                    f"{issue}(__this, (intptr_t)L_4, L_5, (intptr_t)L_6, NULL);"]
        return call_sequence(body, expected, validate, issue)
    api = keys[0].split(" ", 1)[1]
    resolve = f'_il2cpp_icall_func = ({symbol}_ftn)il2cpp_codegen_resolve_icall ("{api}");'
    return call_sequence(body, [resolve, *EVENT_ICALLS[step]], "il2cpp_codegen_resolve_icall", "_il2cpp_icall_func")


def buffer_step(index, step):
    """Check the emitted receiver, argument and pointer ordering, without following arbitrary calls."""
    keys = BUFFER_STEPS[step]
    if any(not index.get(key) for key in keys):
        return "unresolved"
    caller, body = index[keys[0]]
    target = index[keys[-1]][0]
    if len(keys) > 1 and caller == target:
        return "unresolved"
    if step == "store_pointer":
        expected = [f"intptr_t L_0 = {target}(NULL);", "__this->set_m_Ptr_0((intptr_t)L_0);"]
    elif step == "finalize_false":
        expected = [f"{target}(__this, (bool)0, NULL);"]
    elif step == "release_and_clear":
        expected = [f"{target}(__this, NULL);", "__this->set_m_Ptr_0((intptr_t)(0));"]
    else:
        expected = [f'_il2cpp_icall_func = ({caller}_ftn)il2cpp_codegen_resolve_icall '
                    '("UnityEngine.Rendering.CommandBuffer::ReleaseBuffer()");', "_il2cpp_icall_func(__this);"]
    callee = "_il2cpp_icall_func" if step == "release_receiver" else target
    return call_sequence(body, expected, callee)


def disposal_call(index):
    """Only a direct true-argument call to this build's unique overload counts."""
    caller = index.get(SCHEDULER["dispose"])
    target = index.get(SCHEDULER["dispose_bool"])
    if not caller or not target or caller[0] == target[0]:
        return "unresolved"
    # The definition reader already removed comments. Do not accept a name
    # appearing in a literal, a different receiver, or a finalizer's false path.
    call = (r"^[ \t]+" + re.escape(target[0]) +
            r"[ \t]*\([ \t]*__this,[ \t]*(?:true|1|\(bool\)1),[ \t]*(?:NULL|nullptr)[ \t]*\);[ \t]*$")
    return "direct_true_marker" if re.search(call, caller[1], re.M) else "not_observed"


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
            wanted = {m["signature"] for m in facts["interop_methods"]}
            index = definitions(sources(folder, hashes), wanted.union(
                EYE_STATE.values(), TARGET_SETUP.values(), RESOURCE_TARGETS.values(), BUFFER_LIFETIME.values(),
                EVENT_TARGETS.values(), OBJECT_TARGETS.values(), ACTIVE_TARGETS.values()))
            result = "inspected"
        else:
            result = "not_inspected"
    for method in facts["interop_methods"]:
        signature = method["signature"]
        aot = result if index is None else evidence(index, signature)
        method.update(generated_cpp=aot, observation=correlation(signature, method["body"], aot))
        if index is not None and signature == SCHEDULER["dispose"]:
            method["generated_dispose_call"] = disposal_call(index)
        if index is not None and signature in POSE_TARGETS:
            method["generated_injected_body"] = evidence(index, POSE_TARGETS[signature])
        if index is not None and signature in BUFFER_TARGETS:
            method["generated_target_body"] = evidence(index, BUFFER_TARGETS[signature])
    if index is not None:
        for row in target_rows(facts).values():
            row["generated_cpp"] = evidence(index, row["signature"])
        facts["generated_resources"] = dict(
            bodies={name: evidence(index, sig) for name, sig in RESOURCE_TARGETS.items()},
            calls={name: resource_call(index, name) for name in RESOURCE_EDGES})
        facts["generated_buffer_lifetime"] = dict(
            bodies={name: evidence(index, sig) for name, sig in BUFFER_LIFETIME.items()},
            calls={name: buffer_step(index, name) for name in BUFFER_STEPS})
        facts["generated_callback_paths"] = callback_paths(index)
        facts["generated_camera_paths"] = camera_paths(index)
        facts["generated_object_checks"] = object_observations(index)
        facts["generated_bindings"] = binding_observations(index)
        facts["generated_render_events"] = dict(
            bodies={name: evidence(index, sig) for name, sig in EVENT_TARGETS.items()},
            calls={name: event_step(index, name) for name in EVENT_STEPS})
    identity = dict(inputs_sha256=adapter["inputs_sha256"], player_sha256=files, generated_sha256=hashes,
                    core_wrapper_sha256=next((a["sha256"] for a in report["artifacts"]
                                              if a["role"] == "interop_wrapper_candidate"), None))
    facts["offline_evidence"] = dict(
        **identity,
        identity_sha256=identity_digest(identity) if adapter["inputs_sha256"] else None,
        loader_pins_matched=not (facts["missing_loader_files"] or facts["unverified_loader_files"]),
        source_reader=dict(format="unity_2019_coremodule", eligibility=eligibility, result=result),
        source_pairing="four_player_hashes_matched" if player else "not_supplied",
        native_callability="unknown", callback_delivery="unknown", stripping="unknown")
    return report


def wrapper_methods(facts):
    # Scheduler and scene requirements also appear in the original method list.
    methods = {}
    for rows in [facts["interop_methods"], *(g["required_methods"] for g in facts["hosted_capabilities"].values())]:
        for row in rows:
            if methods.setdefault(row["signature"], row["body"]) != row["body"]:
                raise ValueError("Conflicting wrapper observations for the same signature.")
    return methods


CALLBACK = "UnityEngine.Camera/CameraCallback"
PRE_RENDER_GET = f"{CALLBACK} UnityEngine.Camera::get_onPreRender()"
PRE_RENDER_SET = f"System.Void UnityEngine.Camera::set_onPreRender({CALLBACK})"
SCENE = "UnityEngine.SceneManagement.Scene"
WRAPPER_GAPS = {"not_observed", "ambiguous", "no_il_body", "throwing_stub"}
SCENE_ACCESSORS = {
    event: {op: f"System.Void {SCENE}Manager::{op}_{event}(UnityEngine.Events.{arg})"
            for op in ("add", "remove")}
    for event, arg in (("sceneUnloaded", f"UnityAction`1<{SCENE}>"),
                       ("activeSceneChanged", f"UnityAction`2<{SCENE},{SCENE}>"))
}


DISPATCHERS = {event: "System.Void " + api for api, (event, _) in CALLBACKS.items()}
CALLBACK_ARGUMENTS = {"onPreRender": ("cam0",), "sceneUnloaded": ("scene0",),
                      "activeSceneChanged": ("previousActiveScene0", "newActiveScene1")}
CALLBACK_CHECKS = {event + ".invoke": (signature,) for event, signature in DISPATCHERS.items()}
CALLBACK_CHECKS.update({event + "." + op: (DISPATCHERS[event], signature)
                        for event, pair in SCENE_ACCESSORS.items() for op, signature in pair.items()})


def dispatch_field(lines, event, delegate):
    """Bind the two emitted reads to the same typed static field, scoped to this build."""
    owner = "Camera" if event == "onPreRender" else "SceneManager"
    pattern = (rf"({delegate}_t[0-9A-F]+) \* L_([02]) = \(\(({owner}_t[0-9A-F]+)_StaticFields\*\)"
               rf"il2cpp_codegen_static_fields_for\(\3_il2cpp_TypeInfo_var\)\)->get_{event}_([0-9]+)\(\);")
    reads = [(i, re.fullmatch(pattern, line)) for i, line in enumerate(lines) if f"->get_{event}_" in line]
    if len(reads) != 2:
        return None
    (_, first), (offset, last) = reads
    if not first or not last or first[2] != "0" or last[2] != "2":
        return None
    if first[1] != last[1] or first.groups()[2:] != last.groups()[2:]:
        return None
    return offset, last[1], last[3], last[4]


def forwards_payload(lines, field, event, delegate):
    offset, _, owner, _ = field
    arguments = CALLBACK_ARGUMENTS[event]
    payload = lines[offset + 1:offset + 3 + len(arguments)]
    if len(payload) != len(arguments) + 2 or payload[-2] != "NullCheck(L_2);":
        return False
    if event == "onPreRender":
        kind = owner + " *"
        hidden = "NULL"
    else:
        scene = re.match(r"(Scene_t[0-9A-F]+)  ", payload[0])
        if not scene:
            return False
        kind = scene[1] + " "
        hidden = r"\1_RuntimeMethod_var"
    for i, arg in enumerate(arguments):
        if payload[i] != f"{kind} L_{i + 3} = ___{arg};":
            return False
    args = "L_2, L_3" + (", L_4" if len(arguments) == 2 else "")
    invoke = rf"({delegate}_Invoke_m[0-9A-F]+)\({args}, {hidden}\);"
    return (sum(bool(re.search(r"\b" + delegate + r"_Invoke_m[0-9A-F]+\s*\(", line)) for line in lines) == 1
            and re.fullmatch(invoke, payload[-1]) is not None)


def updates_field(body, field, event, operation):
    _, kind, owner, slot = field
    static = f"(({owner}_StaticFields*)il2cpp_codegen_static_fields_for({owner}_il2cpp_TypeInfo_var))"
    read = f"{kind} * L_0 = {static}->get_{event}_{slot}();"
    update = (f"{kind} * L_7 = InterlockedCompareExchangeImpl<{kind} *>(({kind} **)"
              f"({static}->get_address_of_{event}_{slot}()), L_5, L_6);")
    lines = [line.strip() for line in body.splitlines() if line.strip()]
    operations = [i for i, line in enumerate(lines) if re.search(r"\bDelegate_(?:Combine|Remove)_m", line)]
    if len(operations) != 1 or lines.count(read) != 1 or body.count("InterlockedCompareExchangeImpl") != 1:
        return False
    i = operations[0]
    method = "Combine" if operation == "add" else "Remove"
    start = lines.index(read)
    return (start + 1 < i - 4 and lines[start+1] == "V_0 = L_0;"
            and lines[i-4:i] == [f"{kind} * L_1 = V_0;", "V_1 = L_1;",
                                 f"{kind} * L_2 = V_1;", f"{kind} * L_3 = ___value0;"]
            and re.fullmatch(rf"Delegate_t \* L_4 = Delegate_{method}_m[0-9A-F]+\(L_2, L_3, NULL\);", lines[i])
            and lines[i+1:i+6] == [
                f"V_2 = (({kind} *)CastclassSealed((RuntimeObject*)L_4, {kind}_il2cpp_TypeInfo_var));",
                f"IL2CPP_RUNTIME_CLASS_INIT({owner}_il2cpp_TypeInfo_var);",
                f"{kind} * L_5 = V_2;", f"{kind} * L_6 = V_1;", update])


def callback_paths(index):
    result = dict.fromkeys(CALLBACK_CHECKS, "unresolved")
    for event, delegate in CALLBACKS.values():
        dispatch = index.get(DISPATCHERS[event])
        if not dispatch:
            continue
        lines = [line.strip() for line in dispatch[1].splitlines() if line.strip()]
        field = dispatch_field(lines, event, delegate)
        matched = (field and evidence(index, DISPATCHERS[event]) == "callback_dispatch_marker"
                   and forwards_payload(lines, field, event, delegate))
        result[event + ".invoke"] = "call_marker" if matched else "not_observed"
        for operation, sig in SCENE_ACCESSORS.get(event, {}).items():
            if field and index.get(sig):
                matched = evidence(index, sig) == "body_only" and updates_field(index[sig][1], field, event, operation)
                result[event + "." + operation] = "field_marker" if matched else "not_observed"
    return result


def retained_callback_paths(facts, state, generated):
    view = dict(state=state, checks={}, delivery="unknown", removal="unknown")
    if state != "inspected":
        if state != "unverified_reader" and "generated_callback_paths" in facts:
            raise ValueError()
        return view
    if "generated_callback_paths" not in facts:
        return dict(view, state="not_recorded")
    checks = facts["generated_callback_paths"]
    if not isinstance(checks, dict) or checks.keys() != CALLBACK_CHECKS.keys():
        raise ValueError()
    for key, signatures in CALLBACK_CHECKS.items():
        value = checks[key]
        invoke = len(signatures) == 1
        marker = "call_marker" if invoke else "field_marker"
        missing = any(generated[s] in ("ambiguous", "not_observed") for s in signatures)
        if missing or (not invoke and generated[signatures[0]] == "empty_body"):
            allowed = {"unresolved"}
        elif invoke:
            allowed = {"call_marker", "not_observed"}
        else:
            allowed = {"field_marker", "not_observed", "unresolved"}
        if value not in allowed:
            raise ValueError()
        if value == marker and generated[signatures[-1]] != ("callback_dispatch_marker" if invoke else "body_only"):
            raise ValueError()
    # Both accessors depend on the same two dispatcher reads. A matched
    # invocation also establishes that these reads were identifiable.
    for event, pair in SCENE_ACCESSORS.items():
        resolved = {checks[event + "." + op] != "unresolved" for op, sig in pair.items()
                    if generated[sig] not in ("ambiguous", "not_observed")}
        if checks[event + ".invoke"] == "call_marker":
            resolved.add(True)
        if len(resolved) > 1:
            raise ValueError()
    return dict(view, checks=checks)


def callback_pairs(methods):
    # A field projection needs both directions even to remove a delegate.
    # Scene events instead have separate add and remove methods.
    def pair(marker, **signatures):
        bodies = {name: methods.get(signature, "unknown") for name, signature in signatures.items()}
        values = set(bodies.values())
        if values & WRAPPER_GAPS:
            state = "wrapper_gap"
        elif values == {marker}:
            state = "paired_markers"
        elif values == {"unknown"}:
            state = "unavailable"
        else:
            state = "inconclusive"
        return dict(state=state, **bodies)

    result = {"onPreRender": pair("static_field_marker", get=PRE_RENDER_GET, set=PRE_RENDER_SET)}
    for event, signatures in SCENE_ACCESSORS.items():
        result[event] = pair("runtime_invoke_marker", **signatures)
    return result


def scene_lifecycle(methods, generated, dispatch):
    """List missing observations, never infer delivery or successful unsubscription."""
    result = {}
    for event, signatures in SCENE_ACCESSORS.items():
        missing = []
        bodies = {}
        for op, signature in signatures.items():
            if methods.get(signature) != "runtime_invoke_marker":
                missing.append("wrapper_" + op)
            if dispatch["state"] == "inspected":
                body = generated[signature]
                if body not in {"body_only", "empty_body", "exception_marker", "ambiguous", "not_observed",
                                "engine_dispatch_marker"}:
                    raise ValueError("Invalid generated scene accessor observation.")
                bodies[op] = body
                if body not in ("body_only", "engine_dispatch_marker"):
                    missing.append("generated_" + op)
        if dispatch["state"] != "inspected":
            missing.append("source_evidence")
        elif dispatch["markers"][event] != "callback_dispatch_marker":
            missing.append("generated_dispatch")
        result[event] = dict(generated_accessors=bodies, missing_observations=missing,
                             delivery="unknown", removal="unknown")
    return result


def target_rows(facts):
    groups = facts["hosted_capabilities"]
    rows = {}
    for name, signature in {**EYE_STATE, **TARGET_SETUP}.items():
        group = "object_lifetime" if name in ("destroy", "hide") else "render_targets"
        matches = [r for r in groups[group]["required_methods"] if r["signature"] == signature]
        if len(matches) != 1:
            raise ValueError("Missing or duplicate eye target requirement.")
        rows[name] = matches[0]
    return rows


def target_view(rows, state, **outcomes):
    wrappers = {k: row["body"] for k, row in rows.items()}
    result = dict(source_state=state, wrappers=wrappers, generated={},
                  missing_wrapper_markers=[k for k, v in wrappers.items() if v != "runtime_invoke_marker"],
                  **outcomes)
    if state != "inspected":
        return result
    generated = {k: row["generated_cpp"] for k, row in rows.items() if "generated_cpp" in row}
    if not set(generated.values()) <= GENERATED_BODIES:
        raise ValueError("Invalid generated eye target evidence.")
    generated = {k: generated.get(k, "not_recorded") for k in rows}
    # These two methods can forward to other managed bodies.
    missing = [k for k, body in generated.items() if body != "engine_dispatch_marker"
               and not (k in ("destroy", "constructor") and body == "body_only")]
    result.update(generated=generated, missing_generated_markers=missing)
    return result


def resource_evidence(facts, state, extra):
    result = dict(state=state, bodies={}, calls={}, allocated="unknown", destroyed="unknown")
    if state != "inspected":
        if state != "unverified_reader" and "generated_resources" in facts:
            raise ValueError("Resource observations require inspected source.")
        return result
    if "generated_resources" not in facts:
        return dict(result, state="not_recorded")
    raw = facts["generated_resources"]
    bodies, calls = raw["bodies"], raw["calls"]
    if (set(raw) != {"bodies", "calls"} or bodies.keys() != RESOURCE_TARGETS.keys()
            or calls.keys() != RESOURCE_EDGES.keys() or not set(bodies.values()) <= GENERATED_BODIES
            or not set(calls.values()) <= {"call_marker", "unresolved", "not_observed"}):
        raise ValueError("Invalid resource observations.")
    by_signature = {sig: bodies[key] for key, sig in RESOURCE_TARGETS.items()}
    by_signature.update({row["signature"]: row["generated_cpp"] for row in extra.values()})
    for name, keys in RESOURCE_EDGES.items():
        if calls[name] != "unresolved" and any(by_signature[key] in ("ambiguous", "not_observed") for key in keys):
            raise ValueError("Missing resource definition.")
        if calls[name] == "call_marker" and by_signature[keys[0]] == "empty_body":
            raise ValueError("Empty resource caller.")
    return dict(result, bodies=bodies, calls=calls)


def retained_bindings(facts, eye):
    state = eye["source_state"]
    view = dict(state=state, bodies={}, calls={}, bound="unknown", restored="unknown")
    if state != "inspected":
        if state != "unverified_reader" and "generated_bindings" in facts:
            raise ValueError("Texture binding checks require inspected source.")
        return view
    if "generated_bindings" not in facts:
        return dict(view, state="not_recorded")
    raw = facts["generated_bindings"]
    bodies, calls = raw["bodies"], raw["calls"]
    if (set(raw) != {"bodies", "calls"} or bodies.keys() != ACTIVE_TARGETS.keys()
            or calls.keys() != BINDING_STEPS.keys() | BINDING_TYPES.keys()
            or not set(bodies.values()) <= GENERATED_BODIES):
        raise ValueError("Invalid texture binding inventory.")
    known = {**eye["generated"], **bodies}
    for step, keys in BINDING_STEPS.items():
        expected = "body_only" if len(keys) == 2 else "engine_dispatch_marker"
        if any(known[k] in ("not_observed", "ambiguous", "not_recorded") for k in keys):
            allowed = {"unresolved"}
        elif known[step] == expected:
            allowed = {"call_marker", "not_observed"}
        else:
            allowed = {"not_observed"}
        if calls[step] not in allowed:
            raise ValueError("Inconsistent texture binding call.")
    for role, keys in BINDING_TYPES.items():
        complete = all(calls[k] == "call_marker" for k in keys)
        if calls[role] not in (("same_type", "different_type") if complete else ("unresolved",)):
            raise ValueError("Inconsistent texture binding type.")
    return dict(view, bodies=bodies, calls=calls)


def target_evidence(facts, state):
    methods = {r["signature"]: r for r in facts["interop_methods"]}
    draw = {k: methods[sig] for k, sig in EYE_DRAW.items()}
    extra = target_rows(facts)
    recorded = {k for k, row in extra.items() if "generated_cpp" in row}
    if state == "inspected":
        # Older readers recorded just the three draw methods, then seven more
        # binding and cleanup methods. Reject any other partial inventory.
        if recorded not in (set(), set(EYE_STATE), set(extra)) or any("generated_cpp" not in r for r in draw.values()):
            raise ValueError("Incomplete generated eye target evidence.")
    elif state != "unverified_reader" and recorded:
        raise ValueError("Eye target observations require inspected source.")
    draw.update((k, extra[k]) for k in EYE_STATE)
    setup = {k: extra[k] for k in TARGET_SETUP}
    setup.update(created=draw["created"], pointer=draw["pointer"])
    return dict(resource_lifecycle=resource_evidence(facts, state, extra),
                eye_target=target_view(draw, state, rendered="unknown", restored="unknown", released="unknown"),
                target_allocation=target_view(setup, state, allocated="unknown", linear_argb32="unknown"))


def retained_object_checks(facts, camera):
    state = camera["source_state"]
    view = dict(state=state, bodies={}, calls={}, object_alive="unknown", camera_identity="unknown")
    if state != "inspected":
        if state != "unverified_reader" and "generated_object_checks" in facts:
            raise ValueError("Object checks require inspected source.")
        return view
    if "generated_object_checks" not in facts:
        return dict(view, state="not_recorded")
    raw = facts["generated_object_checks"]
    bodies, calls = raw["bodies"], raw["calls"]
    if (set(raw) != {"bodies", "calls"} or bodies.keys() != OBJECT_TARGETS.keys()
            or calls.keys() != OBJECT_STEPS.keys() or not set(bodies.values()) <= GENERATED_BODIES):
        raise ValueError("Invalid object check inventory.")
    known = dict(bodies, equality=camera["generated"]["equality"])
    for step, names in OBJECT_STEPS.items():
        if any(known[name] in ("not_observed", "ambiguous") for name in names):
            allowed = {"unresolved"}
        elif known[names[0]] == "body_only":
            allowed = {"call_marker", "not_observed"}
        else:
            allowed = {"not_observed"}
        if calls[step] not in allowed:
            raise ValueError("Inconsistent object check.")
    return dict(view, bodies=bodies, calls=calls)


def retained_camera_paths(facts, camera):
    state = camera["source_state"]
    view = dict(state=state, checks={})
    if state != "inspected":
        if state != "unverified_reader" and "generated_camera_paths" in facts:
            raise ValueError("Camera paths require inspected source.")
        return view
    if "generated_camera_paths" not in facts:
        return dict(view, state="not_recorded")
    checks = facts["generated_camera_paths"]
    if not isinstance(checks, dict) or checks.keys() != POSE_CHECKS:
        raise ValueError("Invalid camera path inventory.")

    def check_call(key, body, dependency=None):
        absent = ("not_observed", "ambiguous", "not_recorded")
        if body in absent or dependency in absent:
            allowed = {"unresolved"}
        elif body == "engine_dispatch_marker" or (
                body == "body_only" and dependency is not None and dependency != "engine_dispatch_marker"):
            allowed = {"call_marker", "not_observed"}
        else:
            allowed = {"not_observed"}
        if checks[key] not in allowed:
            raise ValueError("Invalid camera path observation.")

    generated = camera["generated"]
    check_call("main.return", generated["main"])
    for name in POSE_TYPES:
        target = camera["injected"][name]
        check_call(name + ".output", target)
        check_call(name + ".return", generated[name], target)
        paired = checks[name + ".output"] == checks[name + ".return"] == "call_marker"
        if checks[name + ".pair"] not in (("same_type", "different_type") if paired else ("unresolved",)):
            raise ValueError("Invalid camera output pairing.")
    return dict(view, checks=checks)


def camera_read_evidence(facts, state):
    """Keep the public getter's linked dispatch separate from its injected target."""
    rows = {r["signature"]: r for r in facts["interop_methods"]}
    wrappers = {k: rows[sig]["body"] for k, sig in CAMERA_READ.items()}
    result = dict(wrappers=wrappers, source_state=state, generated={}, injected={},
                  missing_wrapper_markers=[k for k, body in wrappers.items() if body != "runtime_invoke_marker"],
                  camera_identity="unknown", same_frame_pose="unknown")
    if state != "inspected":
        if state != "unverified_reader" and any("generated_injected_body" in rows[s] for s in POSE_TARGETS):
            raise ValueError("Injected observations require inspected source.")
        return result

    generated = {k: rows[sig]["generated_cpp"] for k, sig in CAMERA_READ.items()}
    if not set(generated.values()) <= GENERATED_BODIES:
        raise ValueError("Invalid camera read observations.")
    missing = [k for k, body in generated.items()
               if body != ("body_only" if k == "equality" else "engine_dispatch_marker")]
    injected = {}
    for k in ("position", "rotation"):
        row = rows[CAMERA_READ[k]]
        if "generated_injected_body" not in row:
            injected[k] = "not_recorded"
            continue
        body = row["generated_injected_body"]
        if body not in GENERATED_BODIES or (generated[k] == "engine_dispatch_marker"
                                            and body != "engine_dispatch_marker"):
            raise ValueError("Invalid injected target observation.")
        injected[k] = body
    result.update(generated=generated, injected=injected, missing_generated_markers=missing)
    return result


def buffer_observations(facts, state, buffer, group, targets, steps, **outcomes):
    result = dict(state=state, bodies={}, calls={}, **outcomes)
    if state != "inspected":
        if state != "unverified_reader" and group in facts:
            raise ValueError("Buffer observations require inspected generated source.")
        return result
    if group not in facts:
        return dict(result, state="not_recorded")
    raw = facts[group]
    bodies, calls = raw["bodies"], raw["calls"]
    if (set(raw) != {"bodies", "calls"} or bodies.keys() != targets.keys()
            or calls.keys() != steps.keys() or not set(bodies.values()) <= GENERATED_BODIES
            or not set(calls.values()) <= {"call_marker", "unresolved", "not_observed"}):
        raise ValueError("Invalid command buffer group.")
    known = {sig: bodies[k] for k, sig in targets.items()}
    known.update({sig: buffer["generated"][k] for k, sig in SCHEDULER.items()})
    known.update(buffer["targets"])
    for step, keys in steps.items():
        if calls[step] != "unresolved" and any(known[k] in ("not_observed", "ambiguous", "not_recorded") for k in keys):
            raise ValueError("Missing command buffer definition.")
        if calls[step] != "call_marker":
            continue
        caller = known[keys[0]]
        if caller == "empty_body":
            raise ValueError("Empty command buffer caller.")
        # A direct internal call must have a dispatch marker. For the two
        # forwarding APIs evidence() follows the last step's linked target.
        direct = len(keys) == 1
        forwarded = keys[0] in BUFFER_TARGETS and known[keys[-1]] == "engine_dispatch_marker"
        if (direct or forwarded) and caller != "engine_dispatch_marker":
            raise ValueError("Missing command buffer dispatch.")
    return dict(result, calls=calls, bodies=bodies)


def command_buffer_evidence(facts, state):
    rows = {r["signature"]: r for r in facts["interop_methods"]}
    missing = [name for name, signature in SCHEDULER.items() if rows[signature]["body"] != "runtime_invoke_marker"]
    result = dict(missing_wrapper_markers=missing, source_state=state, generated={}, targets={}, dispose_call="not_recorded",
                  execution="unknown", release="unknown")
    caller = rows[SCHEDULER["dispose"]]
    recorded = {sig for sig, row in rows.items() if "generated_target_body" in row}
    if state != "inspected":
        if state != "unverified_reader" and ("generated_dispose_call" in caller or recorded):
            raise ValueError("Command buffer observations require inspected generated source.")
        return result
    bodies = {name: rows[signature]["generated_cpp"] for name, signature in SCHEDULER.items()}
    if recorded and recorded != BUFFER_TARGETS.keys():
        raise ValueError("Incomplete command buffer targets.")
    for signature, target in BUFFER_TARGETS.items():
        body = rows[signature]["generated_target_body"] if recorded else "not_recorded"
        if recorded and (body not in GENERATED_BODIES or (
                rows[signature]["generated_cpp"] == "engine_dispatch_marker" and body != "engine_dispatch_marker")):
            raise ValueError("Inconsistent command buffer target.")
        result["targets"][target] = body
    call = caller.get("generated_dispose_call", "not_recorded")
    if not set(bodies.values()) <= GENERATED_BODIES or call not in (
            "not_recorded", "unresolved", "direct_true_marker", "not_observed"):
        raise ValueError("Invalid command buffer observations.")
    if call in ("direct_true_marker", "not_observed") and any(
            bodies[key] in ("ambiguous", "not_observed") for key in ("dispose", "dispose_bool")):
        raise ValueError("Unresolved disposal overload.")
    if call == "direct_true_marker" and bodies["dispose"] == "empty_body":
        raise ValueError("Empty disposal caller.")
    missing = [name for name in ("create", "record", "execute") if bodies[name] != "engine_dispatch_marker"]
    missing.extend(name for name in ("dispose", "dispose_bool") if bodies[name] != "body_only")
    if call != "direct_true_marker":
        missing.append("dispose_call")
    result.update(generated=bodies, dispose_call=call, missing_generated_markers=missing)
    return result


def capability_evidence(report):
    facts = report["engine_adapter"]["il2_cpp"]
    wrapper = next((a for a in report["artifacts"] if a["role"] == "interop_wrapper_candidate"), {})
    state = wrapper.get("state", "unknown")
    managed = (wrapper.get("pe") or {}).get("managed") or {}
    name = managed.get("assembly_name")
    if state != "observed" or not isinstance(name, str) or not name:
        identity = "unavailable"
    elif name == "UnityEngine.CoreModule":
        identity = "name_match"
    else:
        identity = "name_mismatch"
    methods = wrapper_methods(facts)
    if identity != "name_match" and any(body != "unknown" for body in methods.values()):
        raise ValueError("Wrapper observations require the CoreModule assembly identity.")

    gaps = {}
    for signature, body in methods.items():
        if body in WRAPPER_GAPS:
            gaps.setdefault(body, []).append(signature)
    unknown = sum(body in ("unknown", "unknown_il") for body in methods.values())
    if identity == "name_mismatch":
        finding = "dependency_unavailable"
        action = "The candidate declares a different assembly. Supply the build-matched UnityEngine.CoreModule wrapper."
    elif all(body == "unknown" for body in methods.values()):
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
    result = dict(core_wrapper_state=state, core_wrapper_identity=identity, finding=finding, next_step=action,
                  unique_signatures=len(methods), unknown_signatures=unknown, wrapper_gaps=gaps,
                  callback_pairs=callback_pairs(methods), callback_delivery="unknown",
                  missing_loader_files=len(facts["missing_loader_files"]),
                  unverified_loader_files=len(facts["unverified_loader_files"]),
                  stripping="unknown", native_callability="unknown")
    if "offline_evidence" in facts:
        dispatch = retained_dispatch(report)
        generated = {row["signature"]: row["generated_cpp"] for row in facts["interop_methods"]}
        result["generated_dispatch"] = dispatch
        result["callback_paths"] = retained_callback_paths(facts, dispatch["state"], generated)
        result["scene_lifecycle"] = scene_lifecycle(methods, generated, dispatch)
        result["command_buffer"] = command_buffer_evidence(facts, dispatch["state"])
        result["buffer_lifetime"] = buffer_observations(
            facts, dispatch["state"], result["command_buffer"], "generated_buffer_lifetime",
            BUFFER_LIFETIME, BUFFER_STEPS, pointer_cleared="unknown", native_release="unknown")
        result["render_events"] = buffer_observations(
            facts, dispatch["state"], result["command_buffer"], "generated_render_events",
            EVENT_TARGETS, EVENT_STEPS, delivered="unknown", cleared="unknown")
        result["camera_read"] = camera_read_evidence(facts, dispatch["state"])
        result["camera_paths"] = retained_camera_paths(facts, result["camera_read"])
        result["object_checks"] = retained_object_checks(facts, result["camera_read"])
        result.update(target_evidence(facts, dispatch["state"]))
        result["texture_bindings"] = retained_bindings(facts, result["eye_target"])
    return result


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
    getter = rows.get(PRE_RENDER_GET, {})
    setter = rows.get(PRE_RENDER_SET, {})
    fire = rows.get("System.Void UnityEngine.Camera::FireOnPreRender(UnityEngine.Camera)", {})
    observed["camera_callback"].update(
        getter_wrapper=getter.get("body", "unknown"), setter_wrapper=setter.get("body", "unknown"),
        generated_dispatch=fire.get("generated_cpp", "unknown"))
    return dict(result, state="inspected", **observed)


REPORT_LIMIT = 1024 * 1024
BODY_STATES = WRAPPER_GAPS | {"unknown", "unknown_il", "runtime_invoke_marker", "static_field_marker",
                              "delegate_invoke_marker", "other_il"}


def retained_dispatch(report):
    """Read the three generated dispatchers independently of wrapper accessibility."""
    facts = report["engine_adapter"]["il2_cpp"]
    saved = facts["offline_evidence"]
    hashes = saved["generated_sha256"]
    reader = saved.get("source_reader")
    pairing = saved["source_pairing"]
    if reader is None:
        # Earlier reports predate the emitter gate. Keep their wrapper comparison.
        state = "not_supplied" if not hashes and pairing == "not_supplied" else "unverified_reader"
    else:
        state = reader["result"]
        if reader["format"] != "unity_2019_coremodule" or state not in ("inspected", "not_inspected", "not_supplied"):
            raise ValueError()
    if state == "unverified_reader":
        return dict(state=state, markers={})
    if state == "inspected":
        if (pairing != "four_player_hashes_matched" or reader["eligibility"] != "eligible"
                or reader_eligibility(report) != "eligible" or not 1 <= len(hashes) <= 32):
            raise ValueError()
        parts = [CORE_FRAGMENT.fullmatch(name) for name in hashes]
        if any(not part for part in parts) or {int(part[1] or "0") for part in parts} != set(range(len(parts))):
            raise ValueError()
        allowed = {"callback_dispatch_marker", "body_only", "exception_marker", "empty_body",
                   "not_observed", "ambiguous"}
    else:
        if hashes or pairing != ("not_supplied" if state == "not_supplied" else "four_player_hashes_matched"):
            raise ValueError()
        allowed = {state}
    rows = {row["signature"]: row for row in facts["interop_methods"]}
    markers = {event: rows["System.Void " + api]["generated_cpp"] for api, (event, _) in CALLBACKS.items()}
    if not set(markers.values()) <= allowed:
        raise ValueError()
    return dict(state=state, markers=markers if state == "inspected" else {})


def retained_inventory(facts):
    # Equal counts can hide substitutions, including a swap between groups
    # that leaves the union of all signatures unchanged.
    dispatchers = {"System.Void " + api for api in CALLBACKS}
    accessors = {sig for pair in SCENE_ACCESSORS.values() for sig in pair.values()}
    core = {*CAMERA_READ.values(), *EYE_DRAW.values(), *SCHEDULER.values(),
            *dispatchers, *accessors, PRE_RENDER_GET, PRE_RENDER_SET}
    lifetime = {EYE_STATE["destroy"], TARGET_SETUP["hide"]}
    expected = {
        "object_lifetime": lifetime,
        "render_targets": {*EYE_STATE.values(), *TARGET_SETUP.values(), EYE_DRAW["pointer"]} - lifetime,
        "render_scheduler": set(SCHEDULER.values()),
        "scene_callbacks": accessors | {s for s in dispatchers if "SceneManager::" in s},
    }
    groups = facts["hosted_capabilities"]
    if groups.keys() != expected.keys():
        raise ValueError()
    for rows, required in [(facts["interop_methods"], core)] + [
            (groups[k]["required_methods"], signatures) for k, signatures in expected.items()]:
        if len(rows) != len(required) or {r["signature"] for r in rows} != required:
            raise ValueError()
    methods = wrapper_methods(facts)
    if not set(methods.values()) <= BODY_STATES:
        raise ValueError()
    return methods


DISCO_REPORT_SHA256 = "f1d8629265f18f2c1fd341c960f0878ea07fff346ecf2cadd29878588c151774"
DISCO_BUILD_SHA256 = "8efa6ea8e8b348a048c15a9fe6e0c90d4fae8c942d71c3d5e4afba8394b6d96d"


def disco_capabilities(report, roles, methods, report_hash):
    adapter = report["engine_adapter"]
    facts = adapter["il2_cpp"]
    unit = report["unity"]
    saved = facts["offline_evidence"]
    native_versions = [row["value"] for row in unit["version_evidence"]
                       if row["artifact"] == "UnityPlayer.dll" and row["source"] == "pe_fixed_product_version"]
    if (saved["identity_sha256"] != DISCO_BUILD_SHA256 or unit["version_family"] != "2020.3.12"
            or unit["version_state"] != "version_family_evidence" or native_versions != ["2020.3.12.45766"]
            or type(facts["metadata_header_version"]) is not int or facts["metadata_header_version"] != 27
            or facts["export_pair_observed"] is not True or facts["launch_supported"] is not False
            or adapter["route"] != "il2cpp_host_unavailable"
            or any(roles[k]["pe"]["machine"] != "x64" for k in PLAYER[:3])
            or roles["interop_wrapper_candidate"]["state"] != "absent"
            or saved["generated_sha256"] or saved["source_pairing"] != "not_supplied"
            or set(methods.values()) != {"unknown"}):
        raise ValueError("Unexpected retained Disco adapter evidence.")

    def required(signatures):
        return dict(state="unavailable", reason="build_matched_wrapper_unavailable",
                    required=[dict(signature=s, wrapper_body=methods[s], native_implementation="unobserved")
                              for s in sorted(set(signatures))])

    groups = dict(
        camera_selection_and_pose=required(CAMERA_READ.values()),
        camera_draw=required([*EYE_DRAW.values(), PRE_RENDER_GET, PRE_RENDER_SET,
                              "System.Void UnityEngine.Camera::FireOnPreRender(UnityEngine.Camera)"]))
    for group in ("render_targets", "object_lifetime", "render_scheduler", "scene_callbacks"):
        groups[group] = required(row["signature"] for row in facts["hosted_capabilities"][group]["required_methods"])
    optional_keys = [dict(signature=f"System.Boolean UnityEngine.Input::GetKey({arg})",
                          wrapper_body="not_in_inventory", native_implementation="unobserved")
                     for arg in ("UnityEngine.KeyCode", "System.String")]
    return dict(schema_version=1, command="disco-retained-capabilities", report_sha256=report_hash,
                player_identity_sha256=DISCO_BUILD_SHA256, native_unity_version=native_versions[0],
                metadata_version=27, launch_supported=False, route=adapter["route"],
                camera_fallback="no_validated_alternative", stripping="unknown",
                callback_delivery="unobserved", groups=groups,
                optional_cooperative_legacy_input=dict(state="disabled", reason="input_wrapper_and_body_not_supplied",
                                                       alternatives=optional_keys, fallback="disabled"),
                title_input=dict(state="unobserved", reason="no_approved_title_input_source"),
                next_step="Supply exact build-matched CoreModule and applicable input wrappers, "
                          "plus attributable producer bodies before considering a controlled owner-thread proof.")


def report_snapshot(path, *, disco=False):
    # Only report bytes are inputs. Never resolve recorded paths.
    if not stat.S_ISREG(local(path).lstat().st_mode):
        raise ValueError("Expected a regular report file.")
    with path.open("rb") as stream:
        raw = stream.read(REPORT_LIMIT + 1)
    if len(raw) > REPORT_LIMIT:
        raise ValueError("Report exceeds 1 MiB.")
    report_hash = hashlib.sha256(raw).hexdigest()
    if disco and report_hash != DISCO_REPORT_SHA256:
        raise ValueError("Expected the exact retained Disco Elysium inspection report.")
    try:
        report = json.loads(raw, object_pairs_hook=distinct_fields, parse_constant=invalid_constant)
        adapter = report["engine_adapter"]
        facts = adapter["il2_cpp"]
        saved = facts["offline_evidence"]
        if (type(report["schema_version"]) is not int or report["schema_version"] != 1
                or report["command"] != "inspect" or report["state"] != "completed"):
            raise ValueError()
        roles = {}
        for item in report["artifacts"]:
            role = item["role"]
            if role in PLAYER or role == "interop_wrapper_candidate":
                if role in roles:
                    raise ValueError()
                roles[role] = item
        files = player_files(report)
        wrapper = roles["interop_wrapper_candidate"]
        if (set(files) != set(PLAYER) or files != saved["player_sha256"]
                or any(type(roles[k]["length"]) is not int or roles[k]["length"] <= 0 for k in PLAYER)
                or wrapper["state"] not in ("observed", "absent")
                or (wrapper["state"] == "absent") != (wrapper["sha256"] is None)
                or wrapper["sha256"] != saved["core_wrapper_sha256"]
                or adapter["inputs_sha256"] != saved["inputs_sha256"]):
            raise ValueError()
        identity = {k: saved[k] for k in ("inputs_sha256", "player_sha256", "generated_sha256", "core_wrapper_sha256")}
        hashes = [*files.values(), adapter["inputs_sha256"], *identity["generated_sha256"].values()]
        if wrapper["state"] == "observed":
            if type(wrapper["length"]) is not int or wrapper["length"] <= 0:
                raise ValueError()
            hashes.append(wrapper["sha256"])
        if (not all(re.fullmatch("[0-9a-f]{64}", h) for h in hashes)
                or identity_digest(identity) != saved["identity_sha256"]):
            raise ValueError()
        methods = retained_inventory(facts)
        if disco:
            return disco_capabilities(report, roles, methods, report_hash)
        capabilities = capability_evidence(report)
        generated = {}
        if capabilities["generated_dispatch"]["state"] == "inspected":
            # Read validated primary rows once. Projected field accessors
            # are wrapper-only and older readers recorded fewer targets.
            rows = [*facts["interop_methods"], *target_rows(facts).values()]
            generated = {r["signature"]: r["generated_cpp"] for r in rows
                         if "generated_cpp" in r and r["signature"] not in (PRE_RENDER_GET, PRE_RENDER_SET)}
        summary = dict(report_sha256=report_hash, wrapper_sha256=wrapper["sha256"],
                       wrapper_length=wrapper["length"] if wrapper["state"] == "observed" else None,
                       core_wrapper_identity=capabilities["core_wrapper_identity"],
                       finding=capabilities["finding"], bodies=Counter(methods.values()),
                       callback_pairs=capabilities["callback_pairs"], generated_dispatch=capabilities["generated_dispatch"],
                       callback_paths=capabilities["callback_paths"],
                       scene_lifecycle=capabilities["scene_lifecycle"], command_buffer=capabilities["command_buffer"],
                       camera_read=capabilities["camera_read"], eye_target=capabilities["eye_target"],
                       camera_paths=capabilities["camera_paths"],
                       object_checks=capabilities["object_checks"],
                       texture_bindings=capabilities["texture_bindings"],
                       resource_lifecycle=capabilities["resource_lifecycle"],
                       buffer_lifetime=capabilities["buffer_lifetime"],
                       render_events=capabilities["render_events"],
                       target_allocation=capabilities["target_allocation"])
        player = {k: (files[k], roles[k]["length"]) for k in PLAYER}
        return player, methods, summary, saved["generated_sha256"], generated
    except (KeyError, TypeError, ValueError, AttributeError, RecursionError):
        raise ValueError("Invalid or incomplete IL2CPP inspection report.") from None


def method_changes(left, right, expected, label="signature"):
    shared = left.keys() & right.keys()
    return dict(compared=len(shared), not_compared=sorted(expected - shared),
                changes=[{label: s, "before": left[s], "after": right[s]}
                         for s in sorted(shared) if left[s] != right[s]])


def linked_observations(summary):
    # These target bodies and the argument at the disposal call site can
    # change independently of the public method body classifications.
    buffer = summary["command_buffer"]
    targets = dict(buffer["targets"])
    for name, body in summary["camera_read"]["injected"].items():
        targets[POSE_TARGETS[CAMERA_READ[name]]] = body
    return {sig: body for sig, body in targets.items() if body != "not_recorded"}


def compare_reports(original, prepared):
    before, old, first, old_sources, old_generated = report_snapshot(original)
    after, new, second, new_sources, new_generated = report_snapshot(prepared)
    if before != after:
        raise ValueError("Player identity mismatch: " + ", ".join(k for k in PLAYER if before[k] != after[k]))
    left, right = first["wrapper_sha256"], second["wrapper_sha256"]
    if left is None:
        relation = "both_absent" if right is None else "added"
    elif right is None:
        relation = "removed"
    elif left != right:
        relation = "different_hash"
    else:
        relation = "same_hash"
        if (first["wrapper_length"] != second["wrapper_length"]
                or first["core_wrapper_identity"] != second["core_wrapper_identity"] or old != new):
            raise ValueError("Conflicting observations for the same wrapper SHA-256. Check the original reports and reader versions.")
    wrappers = method_changes(old, new, old.keys())
    generated = method_changes(old_generated, new_generated, old.keys() - {PRE_RENDER_GET, PRE_RENDER_SET})
    targets = method_changes(linked_observations(first), linked_observations(second),
                             {*POSE_TARGETS.values(), *BUFFER_TARGETS.values()})
    calls = [side["command_buffer"]["dispose_call"] for side in (first, second)]
    disposal = dict(compared="not_recorded" not in calls, before=calls[0], after=calls[1])

    def lifecycle_changes(view, bodies, calls):
        return {kind: method_changes(first[view][kind], second[view][kind], keys.keys(), label="check")
                for kind, keys in (("bodies", bodies), ("calls", calls))}

    resources = lifecycle_changes("resource_lifecycle", RESOURCE_TARGETS, RESOURCE_EDGES)
    buffers = lifecycle_changes("buffer_lifetime", BUFFER_LIFETIME, BUFFER_STEPS)
    events = lifecycle_changes("render_events", EVENT_TARGETS, EVENT_STEPS)
    objects = lifecycle_changes("object_checks", OBJECT_TARGETS, OBJECT_STEPS)
    bindings = lifecycle_changes("texture_bindings", ACTIVE_TARGETS, {**BINDING_STEPS, **BINDING_TYPES})
    camera = method_changes(first["camera_paths"]["checks"], second["camera_paths"]["checks"],
                            POSE_CHECKS, label="check")
    changes = Counter((row["before"], row["after"]) for row in wrappers["changes"])
    previous = first["generated_dispatch"]["markers"]
    current = second["generated_dispatch"]["markers"]
    paths = method_changes(first["callback_paths"]["checks"], second["callback_paths"]["checks"],
                           CALLBACK_CHECKS.keys(), label="check")
    dispatch = dict(source_relation="not_comparable", changes={})
    if previous and current:
        same = old_sources == new_sources
        if same and any(view["changes"] for view in bindings.values()):
            raise ValueError("Conflicting texture bindings for the same generated sources.")
        if same and any(view["changes"] for view in objects.values()):
            raise ValueError("Conflicting object checks for the same generated sources.")
        if same and any(view["changes"] for view in resources.values()):
            raise ValueError("Conflicting resource observations for the same generated sources.")
        if same and any(view["changes"] for view in buffers.values()):
            raise ValueError("Conflicting buffer lifetime observations for the same generated sources.")
        if same and any(view["changes"] for view in events.values()):
            raise ValueError("Conflicting render event observations for the same generated sources.")
        if same and targets["changes"]:
            raise ValueError("Conflicting command buffer or camera targets for the same generated sources.")
        if same and previous != current:
            raise ValueError("Conflicting callback observations for the same generated sources.")
        if same and paths["changes"]:
            raise ValueError("Conflicting callback paths for the same generated sources.")
        if same:
            for view in ("eye_target", "target_allocation"):
                left_eye = first[view]["generated"]
                right_eye = second[view]["generated"]
                if any(len({body, right_eye[k]} - {"not_recorded"}) > 1 for k, body in left_eye.items()):
                    raise ValueError("Conflicting eye target observations for the same generated sources.")
            a, b = first["camera_read"], second["camera_read"]
            if a["generated"] != b["generated"]:
                raise ValueError("Conflicting camera observations for the same generated sources.")
            if camera["changes"]:
                raise ValueError("Conflicting camera paths for the same generated sources.")
        a, b = first["command_buffer"], second["command_buffer"]
        if same and (a["generated"] != b["generated"] or (disposal["compared"] and calls[0] != calls[1])):
            raise ValueError("Conflicting command buffer observations for the same generated sources.")
        if same and any(first["scene_lifecycle"][event]["generated_accessors"] !=
                        second["scene_lifecycle"][event]["generated_accessors"] for event in SCENE_ACCESSORS):
            raise ValueError("Conflicting scene accessors for the same generated sources.")
        dispatch = dict(source_relation="same_hashes" if same else "different_hashes",
                        changes={k: dict(before=v, after=current[k]) for k, v in previous.items() if current[k] != v})
    return dict(player_pairing="four_reported_files_matched", wrapper_relation=relation, before=first, after=second,
                dispatch_comparison=dispatch,
                callback_path_comparison=paths,
                camera_path_comparison=camera,
                object_comparison=objects,
                binding_comparison=bindings,
                resource_comparison=resources,
                buffer_comparison=buffers,
                event_comparison=events,
                method_changes=dict(wrappers=wrappers, generated=generated, targets=targets, dispose_call=disposal),
                unique_signatures=len(old), unchanged=len(old) - sum(changes.values()),
                transitions=[dict(before=a, after=b, count=n) for (a, b), n in sorted(changes.items())],
                wrapper_provenance="unverified", native_callability="unknown", stripping="unknown",
                callback_delivery="unknown", launch_supported=False)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    selection = parser.add_mutually_exclusive_group(required=True)
    selection.add_argument("--game-exe", type=Path, help="Executable in the prepared copy")
    selection.add_argument("--compare-reports", type=Path, nargs=2, metavar=("BEFORE", "AFTER"),
                           help="Compare retained report identities and wrapper observations without a player")
    selection.add_argument("--disco-capabilities-report", type=Path,
                           help="Read the exact retained Disco Elysium report and list unresolved adapter APIs")
    parser.add_argument("--player", type=Path, help="Original build folder with retained il2cppOutput")
    parser.add_argument("--manifests", action="store_true", help="Compare shipped assembly and startup declarations")
    parser.add_argument("--capabilities", action="store_true", help="Separate dependency and wrapper evidence gaps")
    parser.add_argument("--declarations", action="store_true", help="Inventory cooperative 2019.4.31 metadata declarations")
    args = parser.parse_args()
    try:
        if args.compare_reports or args.disco_capabilities_report:
            if args.player or args.manifests or args.capabilities or args.declarations:
                parser.error("Report-only commands cannot inspect player inputs.")
            result = (compare_reports(*args.compare_reports) if args.compare_reports
                      else report_snapshot(args.disco_capabilities_report, disco=True))
            print(json.dumps(result, indent=2))
            return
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
