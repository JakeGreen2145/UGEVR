"""Read Unity 2019 CoreModule and cooperative camera definitions as text."""
import re

ISSUE = "UnityEngine.Rendering.CommandBuffer::IssuePluginEventAndData(System.IntPtr,System.Int32,System.IntPtr)"
EXECUTE = "UnityEngine.Graphics::ExecuteCommandBuffer(UnityEngine.Rendering.CommandBuffer)"
INTERNAL = ISSUE.replace("Data(", "DataInternal(")
LINKS = {
    ISSUE: INTERNAL,
    "UnityEngine.Rendering.CommandBuffer::.ctor()": "UnityEngine.Rendering.CommandBuffer::InitBuffer()",
    "UnityEngine.Transform::get_position()": "UnityEngine.Transform::get_position_Injected(UnityEngine.Vector3&)",
    "UnityEngine.Transform::get_rotation()": "UnityEngine.Transform::get_rotation_Injected(UnityEngine.Quaternion&)",
}
SCENE = "UnityEngine.SceneManagement.Scene"
CALLBACKS = {
    "UnityEngine.Camera::FireOnPreRender(UnityEngine.Camera)": ("onPreRender", "CameraCallback"),
    f"{SCENE}Manager::Internal_SceneUnloaded({SCENE})": ("sceneUnloaded", "UnityAction_1"),
    f"{SCENE}Manager::Internal_ActiveSceneChanged({SCENE},{SCENE})": ("activeSceneChanged", "UnityAction_2"),
}
HEADER = re.compile(r"^// (\S+ (?:UnityEngine\.|Ugevr\.Il2Cpp\.StartupCamera::|CameraScenario::)[^\n]{1,512})\n"
                    r"IL2CPP_EXTERN_C IL2CPP_METHOD_ATTR "
                    r"(\w+)(?: \*)? {1,2}(\w+_m[0-9A-F]+) \([^\n]*\)\n\{\n", re.M)


def target_key(api):
    return ("System.IntPtr " if api.endswith("::InitBuffer()") else "System.Void ") + api


def definitions(sources, signatures):
    wanted = set(signatures) | {target_key(v) for v in LINKS.values()}
    found = {}
    for source in sources:
        for match in HEADER.finditer(source):
            key, result, symbol = match.groups()
            if key not in wanted:
                continue
            owner, method = key.split(" ", 1)[1].split("::")
            name = owner.split(".")[-1] + "_" + method.split("(")[0].replace(".", "_")
            if symbol.rsplit("_m", 1)[0] != name or (key.startswith("System.Void ") != (result == "void")):
                continue
            if key in found:
                found[key] = None
                continue
            end = source.find("\n}", match.end(), match.end() + 65536)
            if end < 0 or "\nIL2CPP_EXTERN_C" in source[match.end():end]:
                continue
            body = re.sub(r"//[^\n]*|/\*.*?(?:\*/|\Z)", "", source[match.end():end], flags=re.S)
            found[key] = (symbol, body)
    return found


def evidence(index, signature):
    if signature not in index:
        return "not_observed"
    if index[signature] is None:
        return "ambiguous"
    symbol, body = index[signature]
    api = signature.split(" ", 1)[1]
    if not body.strip():
        return "empty_body"
    if api in CALLBACKS:
        field, delegate = CALLBACKS[api]
        if re.search(r"->get_" + field + r"_\d+\(\)", body) and re.search(
                r"^[ \t]+" + delegate + r"_Invoke_m[0-9A-F]+\(", body, re.M):
            return "callback_dispatch_marker"
    if api in LINKS:
        target = LINKS[api]
        link = index.get(target_key(target))
        if not link or not re.search(r"^[ \t]+(?:(?:intptr_t )?\w+ = )?" + link[0] + r"\(", body, re.M):
            return "body_only"
        symbol, body = link
        api = target
    if (f'_il2cpp_icall_func = ({symbol}_ftn)il2cpp_codegen_resolve_icall ("{api}");' in body
            and "_il2cpp_icall_func(" in body):
        return "engine_dispatch_marker"
    if re.search(r"^[ \t]*IL2CPP_(?:RAISE_MANAGED_EXCEPTION|RUNTIME_RAISE_EXCEPTION)\(", body, re.M):
        return "exception_marker"
    return "body_only"
