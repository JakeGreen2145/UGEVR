"""Generate statically typed client bindings from UGEVR's small C ABI dialect."""
from pathlib import Path
import re
import sys


def struct_name(name):
    return name.removesuffix("C") + "Native"


def managed(native):
    native = native.removeprefix("const ")
    if native == "void*":
        return "IntPtr"
    if re.fullmatch(r"UgevrIl2Cpp\w+\*", native):
        return struct_name(native[:-1]) + "*"
    scalar = {"int32_t": "int", "uint32_t": "uint", "uint64_t": "ulong",
              "uint8_t": "byte", "float": "float", "char": "byte"}
    return scalar[native.removesuffix("*")] + ("*" if native.endswith("*") else "")


def abi_types(source, status):
    """Mirror only the plain, sequential C structs and explicit status values."""
    body, = re.findall(rf"enum\s+{status}\s*:\s*int32_t\s*\{{([^}}]*)\}};", source)
    lines = [f"public enum {status} : int", "{"]
    for entry in body.strip().removesuffix(",").split(","):
        match = re.fullmatch(rf"{status.removesuffix('Status')}_(\w+)\s*=\s*(\d+)", entry.strip())
        if not match:
            raise ValueError(f"Unexpected {status} value: {entry}")
        lines.append(f"    {match[1]} = {match[2]},")
    if status == "UgevrIl2CppSceneStatus":
        # The managed lifetime rejects calls during shutdown before reaching the DLL.
        lines.append("    ShuttingDown = 13,")
    lines.append("}")

    structs = re.findall(r"^struct\s+(UgevrIl2Cpp\w+)\s*\{([^{}]*)\};", source, re.M)
    if (not structs or len(structs) != len(re.findall(r"^\s*struct\b", source, re.M))
            or re.search(r"#\s*pragma\s+pack", source)):
        raise ValueError(f"Unsupported ABI layout for {status}")
    names = {name for name, _ in structs}
    pointers = {"void*", "const char*", "const Il2CppFallbackTable*", "Il2CppUnmarshallObjectFn",
                "Il2CppMarshalObjectFn", "UgevrIl2CppCIMarshalObjectFn"}
    for name, fields in structs:
        lines.extend(["", "[StructLayout(LayoutKind.Sequential)]",
                      f"public unsafe partial struct {struct_name(name)}", "{"])
        for field in fields.strip().removesuffix(";").split(";"):
            native, member = field.strip().rsplit(None, 1)
            member = member[0].upper() + member[1:]
            if field.strip() == "UgevrIl2CppSceneEntryC scenes[UGEVR_IL2CPP_SCENE_MAX_ENUMERATED]":
                # C# fixed buffers cannot hold structs. Expose the existing byte view.
                count, = re.findall(r"UGEVR_IL2CPP_SCENE_MAX_ENUMERATED\s*=\s*(\d+)u;", source)
                size, = re.findall(r"sizeof\(UgevrIl2CppSceneEntryC\)\s*==\s*(\d+)u", source)
                lines.extend([f"    public const int MaxEnumeratedScenes = {count};",
                              f"    public const int SceneEntryByteSize = {size};",
                              "    public fixed byte ScenesRaw[MaxEnumeratedScenes * SceneEntryByteSize];"])
                continue
            if not re.fullmatch(r"\w+(?:\[\d+\])?", member):
                raise ValueError(f"Unexpected {name} field: {field}")
            if native in pointers:
                kind = "IntPtr"
            elif native in ("Il2CppMat4", "Il2CppVec3", "Il2CppQuat"):
                kind = native
            elif native in names:
                kind = struct_name(native)
            else:
                kind = managed(native)
            fixed = "fixed " if "[" in member else ""
            lines.append(f"    public {fixed}{kind} {member};")
        lines.append("}")
    return "\n".join(lines) + "\n\n"


def icall_bindings():
    # Only load methods in the managed transport contract. Lifecycle calls use
    # explicit marshalling and stay handwritten. The native list defines IDs.
    root = Path(__file__).resolve().parent
    header = (root.parents[1] / "src/Il2CppIcallMethods.h").read_text(encoding="utf-8")
    entries = re.findall(r"^UGEVR_ICALL\((\w+), [^\n]+,\s+\([^)]+\), ([^)]+)\)$", header, re.M)
    methods = dict(entries)
    if not methods or len(methods) != header.count("UGEVR_ICALL("):
        raise ValueError("Duplicate or malformed IL2CPP engine call")
    source = (root / "Il2CppIcallBridge.cs").read_text(encoding="utf-8")
    contract = source.split("public interface IIl2CppIcallTransport", 1)[1].split("}", 1)[0]
    types = {"void*": "IntPtr", "void**": "out IntPtr", "uint8_t*": "out byte",
             "float*": "out float", "int32_t*": "out int", "float": "float"}
    for value in ("Il2CppMat4", "Il2CppVec3", "Il2CppQuat"):
        types[value + "*"] = "out " + value
        types["const " + value + "*"] = "in " + value

    fields, loads, wrappers, callbacks, dispatch = [], [], [], [], []
    for name, params in re.findall(r"Il2CppStatus (\w+)\(([^)]*)\);", contract):
        if name in ("BindModule", "Drain", "ReadDiagnostics"):
            continue
        signature, args, reset, convert = [], [], "", ""
        inputs, kinds, arguments, output = [], [], [], ""
        for native, param in zip(methods[name].split(", "), params.split(", "), strict=True):
            expected = types[native.rsplit(" ", 1)[0]]
            kind, arg = param.rsplit(" ", 1)
            if kind != expected.replace("out byte", "out bool"):
                raise ValueError(f"{name} expects {expected}, found {param}")
            signature.append(expected)
            modifier = kind.partition(" ")[0] if " " in kind else ""
            arguments.append(f"{modifier} {arg}".strip())
            if output:
                raise ValueError(f"{name} only supports one trailing output")
            kinds.append(kind.split()[-1])
            if modifier == "out":
                reset = f"{arg} = default;"
                output = f"{arg} = "
            else:
                inputs.append(arg)
            if expected == "out byte":
                args.append("out byte raw")
                convert = f"{arg} = raw != 0;"
            else:
                args.append(arguments[-1])

        # The transport contract also defines the managed fallback signature.
        # Native status, including non-symbol failures, always takes precedence.
        delegate = "Func" if output else "Action"
        callbacks.append(f"    public {delegate}<{', '.join(kinds)}> {name} {{ get; set; }}")
        guard = f"CheckTarget({inputs[0]})" if inputs else "CheckThread()"
        validation = ", bool valid" if len(inputs) > 1 else ""
        reject = "if (!valid) return Il2CppStatus.InvalidValue;" if validation else ""
        dispatch.append(f"""
    Il2CppStatus {name}({params}{validation})
    {{
        {reset}
        var guard = {guard};
        if (guard != Il2CppStatus.Ok) return guard;
        {reject}
        var status = transport.{name}({", ".join(arguments)});
        if (status != Il2CppStatus.SymbolUnavailable || fallbacks?.{name} is not {{ }} fallback) return status;
        {output}fallback({", ".join(inputs)});
        return Il2CppStatus.Ok;
    }}""")
        pointer = "delegate* unmanaged[Cdecl]<" + ", ".join(signature + ["Il2CppStatus"]) + ">"
        fields.append(f"        internal readonly {pointer} {name};")
        loads.append(f'            {name} = ({pointer})NativeLibrary.GetExport(handle, "UgevrIl2Cpp{name}");')
        wrappers.append(f"""
    public Il2CppStatus {name}({params})
    {{
        {reset}
        using var call = EnterEngineCall();
        if (!call.Admitted) return call.Rejection;
        var status = calls.{name}({", ".join(args)});
        {convert}
        return status;
    }}""")
    ids = ",\n    ".join(methods)
    return f"""public enum Il2CppSymbolId : uint
{{
    ApplicationGetUnityVersion = 0,
    {ids},
    Count
}}

public sealed class Il2CppManagedFallbacks
{{
{chr(10).join(callbacks)}
}}

public sealed partial class Il2CppIcallClient
{{
{chr(10).join(dispatch)}
}}

public sealed unsafe partial class NativeIl2CppIcallTransport
{{
    readonly partial struct EngineCalls
    {{
        readonly BindModuleFn bind;
        readonly DrainFn drain;
        internal readonly ReadDiagFn ReadDiagnostics;
{chr(10).join(fields)}
        internal EngineCalls(IntPtr handle)
        {{
            bind = Load<BindModuleFn>(handle, "UgevrIl2CppBindModule");
            drain = Load<DrainFn>(handle, "UgevrIl2CppDrain");
            ReadDiagnostics = Load<ReadDiagFn>(handle, "UgevrIl2CppReadDiagnostics");
{chr(10).join(loads)}
        }}
    }}
{chr(10).join(wrappers)}
}}
"""


def client_binding(source, client, status, init, diagnostics):
    """Keep the managed layout checks and DLL version tied to the native contract."""
    (key, version), = re.findall(r"constexpr uint32_t UGEVR_IL2CPP_(\w+)_ABI_VERSION = (\d+)u;", source)
    dll = "".join(word.title() for word in key.split("_")) + "DllFileName"
    api = client.removesuffix("Client") + "Api"
    checks = []
    for name in re.findall(r"^struct\s+(UgevrIl2Cpp\w+)\s*\{", source, re.M):
        (size, win32), = re.findall(
            rf"static_assert\(sizeof\({name}\)\s*==\s*(?:\(sizeof\(void\*\) == 8 \? )?(\d+)u(?: : (\d+)u\))?,", source)
        if win32:
            size = f"(IntPtr.Size == 8 ? {size} : {win32})"
        checks.append(f"        if (sizeof({struct_name(name)}) != {size}) "
                      f'throw new InvalidOperationException("{name} layout mismatch.");')
    return f"""public sealed unsafe partial class {client}
{{
    public const uint ExpectedAbiVersion = {version}u;
    readonly NativeClientLifetime<{status}> lifetime;
    readonly {api} api;
    internal Action OnDiagnosticsAdmittedForTest;

    static {api} Bind(IntPtr handle)
    {{
        var bound = new {api}(handle);
        uint loaded = bound.GetAbiVersion();
        if (loaded != ExpectedAbiVersion)
            throw new InvalidOperationException(
                $"{{Il2CppModules.{dll}}} ABI version mismatch: expected {{ExpectedAbiVersion}}, got {{loaded}}.");
        return bound;
    }}

    public {client}(string dllPath)
    {{
{chr(10).join(checks)}
        lifetime = NativeClientLifetime<{status}>.Load(
            dllPath, Bind, out api,
            {status}.NotInitialized, {status}.ShuttingDown, {status}.Busy);
    }}

    public uint LoadedAbiVersion => ExpectedAbiVersion;
    public bool RetainedNativeLibraryOnDispose => lifetime.RetainedOnDispose;
    public {status} InitializeRaw(ref {init} rawParams) => lifetime.Initialize(api, ref rawParams);
    public {status} ReadDiagnostics(out {diagnostics} diagnostics) =>
        lifetime.ReadDiagnostics(api, out diagnostics, OnDiagnosticsAdmittedForTest);
}}

"""


def session_bindings():
    """Implement the session's typed partial methods. C# checks both signatures."""
    source = Path(__file__).with_name("Il2CppVrSessionOrchestrator.cs").read_text(encoding="utf-8")
    source = re.sub(r"//[^\n]*|/\*.*?\*/", "", source, flags=re.S)
    init, = re.findall(r"struct Il2CppVrSessionInitResult\s*\{([^}]*)\}", source)
    modules = dict(re.findall(r"public (UgevrIl2Cpp\w+Status) (\w+)Status;", init))
    lines = ["public sealed partial class Il2CppVrSessionOrchestrator", "{"]
    for status, module in modules.items():
        # Native status numbers differ across DLLs, even for common failures.
        names = ["Ok", "NotInitialized", "AlreadyInitialized", "ShuttingDown",
                 "WrongThread", "InvalidArgument", "InvalidValue", "Busy"]
        if module == "Stereo":
            names.append("InFlightLeaseActive")
        lines += [f"    static Il2CppVrSessionStatus MapStatus({status} value) => value switch", "    {"]
        lines.extend(f"        {status}.{key} => Il2CppVrSessionStatus.{key}," for key in names)
        lines += ["        _ => Il2CppVrSessionStatus.SubsystemFailed", "    };"]

    aliases = {
        "RestoreAllMounts": "RestoreAll",
        "QueryGlobalDepthTextures": "QueryGlobalTextures",
        "RestoreDepthCamera": "RestoreCamera",
        "RestoreAllDepthCameras": "RestoreAllCameras",
        "DiscoverActiveAudioListener": "DiscoverActiveListener",
        "ReadAudioListenerPose": "ReadListenerPose",
        "SyncActiveAudioListenerPose": "SyncActiveListenerPose",
        "SyncAudioListenerPose": "SyncListenerPose",
        "RestoreAudioListener": "RestoreListener",
        "RestoreAllAudioListeners": "RestoreAllListeners",
        "ReadTimeTelemetry": "ReadTelemetry",
    }
    # Only inspection and restoration may enter a draining subsystem.
    during_drain = {
        "InspectCanvas", "RestoreCanvas", "RestoreAllCanvases",
        "ReadWorldPose", "ReadLocalPose", "RestoreMount",
        "RestoreAllMounts", "ReadDepthTextureMode", "RestoreDepthCamera",
        "RestoreAllDepthCameras", "ReadAudioListenerPose", "RestoreAudioListener",
        "RestoreAllAudioListeners", "ReadTimeTelemetry", "RestoreFixedDeltaTime",
    }
    pattern = r"public partial Il2CppVrSessionStatus (\w+)\(([^)]*)\);"
    routes = re.findall(pattern, source)
    unused = (aliases.keys() | during_drain) - {name for name, _ in routes}
    if unused:
        raise ValueError(f"Unknown session routes: {sorted(unused)}")
    for name, params in routes:
        # Defaults belong to the partial declaration, never the implementation.
        signature = ", ".join(" ".join(p.partition("=")[0].split()) for p in params.split(","))
        arguments, outputs = [], []
        (status, result), = re.findall(r"out (UgevrIl2Cpp\w+Status) (\w+)\b", signature)
        module = modules[status]
        target = module[0].lower() + module[1:]
        for param in signature.split(", "):
            kind, arg = param.rsplit(" ", 1)
            modifier = kind.partition(" ")[0] if " " in kind else ""
            value = f"{modifier} {arg}".strip()
            if modifier == "out":
                outputs.append(value)
            if arg != result:
                arguments.append(value)
        allow = ", allowWhileDraining: true" if name in during_drain else ""
        lines.append(f"""
    public partial Il2CppVrSessionStatus {name}({signature})
    {{
        using var call = BeginCall(Il2CppVrSubsystemMask.{module}{allow});
        if (!call.Admitted) return call.Reject({", ".join(outputs)});
        {result} = {target}.{aliases.get(name, name)}({", ".join(arguments)});
        return MapStatus({result});
    }}""")
    return "\n".join(lines) + "\n}\n"


def bindings(client):
    if client == "Il2CppVrSessionOrchestrator":
        return session_bindings()
    if client == "Il2CppIcallBridge":
        return icall_bindings()
    module = client.removesuffix("Client")
    header = Path(__file__).resolve().parents[2] / "src" / (module + "Abi.h")
    source = re.sub(r"//[^\n]*|/\*.*?\*/", "", header.read_text(encoding="utf-8-sig"), flags=re.S)
    exports = re.findall(r"^UGEVR_IL2CPP_\w+_API\s+(\w+)\s+__cdecl\s+"
                         r"(UgevrIl2Cpp\w*_\w+)\(([^()]*)\)\s*noexcept;", source, re.M)
    # A new calling convention or unsupported signature must fail the build.
    if not exports or len(exports) != len(re.findall(r"^UGEVR_IL2CPP_\w+_API\b", source, re.M)):
        raise ValueError(f"Unrecognized ABI declarations in {header}")
    status, = re.findall(r"enum\s+(UgevrIl2Cpp\w+Status)\s*:\s*int32_t", source)
    fields, loads = [], []
    for result, symbol, params in exports:
        name = symbol.rsplit("_", 1)[1]
        types = [managed(arg.strip().rsplit(None, 1)[0]) for arg in params.split(",") if arg.strip()]
        if name == "Initialize":
            init = types[0].removesuffix("*")
        if name == "ReadDiagnostics":
            diagnostics = types[0].removesuffix("*")
        signature = "delegate* unmanaged[Cdecl]<" + ", ".join(types + [managed(result)]) + ">"
        fields.append(f"    internal readonly {signature} {name};")
        if name == "RenderStereoFrameWithPerformance":
            loads.append(f'        {name} = NativeLibrary.TryGetExport(handle, "{symbol}", out var optional) ? ({signature})optional : null;')
        else:
            loads.append(f'        {name} = ({signature})NativeLibrary.GetExport(handle, "{symbol}");')
    layouts = abi_types(source, status)
    client_code = client_binding(source, client, status, init, diagnostics)
    return layouts + client_code + f"""internal readonly unsafe struct {module}Api : INativeModule<{status}, {diagnostics}>, INativeStartup<{status}, {init}>
{{
{chr(10).join(fields)}

    internal {module}Api(IntPtr handle)
    {{
{chr(10).join(loads)}
    }}

    public {status} Start(ref {init} value)
    {{
        fixed ({init}* p = &value) return ({status})Initialize(p);
    }}
    public {status} Stop() => ({status})Shutdown();
    public {diagnostics} EmptyDiagnostics => new()
    {{
        StructSize = (uint)sizeof({diagnostics}),
        AbiVersion = {client}.ExpectedAbiVersion
    }};

    public {status} Query(ref {diagnostics} value)
    {{
        fixed ({diagnostics}* p = &value) return ({status})ReadDiagnostics(p);
    }}
}}
"""


if __name__ == "__main__":
    output, *clients = sys.argv[1:]
    content = "// <auto-generated/>\nusing System;\nusing System.Runtime.InteropServices;\nnamespace Ugevr.Il2Cpp;\n\n"
    content += "\n".join(bindings(client) for client in sorted(clients))
    path = Path(output)
    if not path.exists() or path.read_text(encoding="utf-8") != content:
        path.write_text(content, encoding="utf-8")
