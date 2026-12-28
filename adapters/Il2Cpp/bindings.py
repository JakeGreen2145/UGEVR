"""Generate statically typed client bindings from UGEVR's small C ABI dialect."""
from pathlib import Path
import re
import sys


def managed(native):
    native = native.removeprefix("const ")
    if native == "void*":
        return "IntPtr"
    if re.fullmatch(r"UgevrIl2Cpp\w+\*", native):
        return native[:-1].removesuffix("C") + "Native*"
    scalar = {"int32_t": "int", "uint32_t": "uint", "uint64_t": "ulong",
              "uint8_t": "byte", "float": "float", "char": "byte"}
    return scalar[native.removesuffix("*")] + ("*" if native.endswith("*") else "")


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

    fields, loads, wrappers = [], [], []
    for name, params in re.findall(r"Il2CppStatus (\w+)\(([^)]*)\);", contract):
        if name in ("BindModule", "Drain", "ReadDiagnostics"):
            continue
        signature, args, reset, convert = [], [], "", ""
        for native, param in zip(methods[name].split(", "), params.split(", "), strict=True):
            expected = types[native.rsplit(" ", 1)[0]]
            kind, arg = param.rsplit(" ", 1)
            if kind != expected.replace("out byte", "out bool"):
                raise ValueError(f"{name} expects {expected}, found {param}")
            signature.append(expected)
            if kind.startswith("out "):
                reset = f"{arg} = default;"
            if expected == "out byte":
                args.append("out byte raw")
                convert = f"{arg} = raw != 0;"
            else:
                modifier = kind.partition(" ")[0] if " " in kind else ""
                args.append(f"{modifier} {arg}".strip())
        pointer = "delegate* unmanaged[Cdecl]<" + ", ".join(signature + ["Il2CppStatus"]) + ">"
        fields.append(f"        internal readonly {pointer} {name};")
        loads.append(f'            {name} = ({pointer})NativeLibrary.GetExport(handle, "UgevrIl2Cpp{name}");')
        wrappers.append(f"""
    public Il2CppStatus {name}({params})
    {{
        {reset}
        if (!TryEnterNativeCall()) return Il2CppStatus.Drained;
        try
        {{
            var status = calls.{name}({", ".join(args)});
            {convert}
            return status;
        }}
        finally {{ ExitNativeCall(); }}
    }}""")
    ids = ",\n    ".join(methods)
    return f"""public enum Il2CppSymbolId : uint
{{
    ApplicationGetUnityVersion = 0,
    {ids},
    Count
}}

public sealed unsafe partial class NativeIl2CppIcallTransport
{{
    readonly struct EngineCalls
    {{
{chr(10).join(fields)}
        internal EngineCalls(IntPtr handle)
        {{
{chr(10).join(loads)}
        }}
    }}
{chr(10).join(wrappers)}
}}
"""


def bindings(client):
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
        if name == "ReadDiagnostics":
            diagnostics = types[0].removesuffix("*")
        signature = "delegate* unmanaged[Cdecl]<" + ", ".join(types + [managed(result)]) + ">"
        fields.append(f"    internal readonly {signature} {name};")
        loads.append(f'        {name} = ({signature})NativeLibrary.GetExport(handle, "{symbol}");')
    return f"""internal readonly unsafe struct {module}Api : INativeModule<{status}, {diagnostics}>
{{
{chr(10).join(fields)}

    internal {module}Api(IntPtr handle)
    {{
{chr(10).join(loads)}
    }}

    public uint Version => GetAbiVersion();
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
