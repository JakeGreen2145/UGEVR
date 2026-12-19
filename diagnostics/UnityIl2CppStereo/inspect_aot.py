"""Supplemental inspection of locally retained Unity 2019.4.31f1 generated C++.

Reads the controlled fixture only. No Unity process or plugin is loaded.
"""
import json
from pathlib import Path
import re
import subprocess
import sys

from stereo import REPO, camera, digest, inventory, require

ISSUE = "UnityEngine.Rendering.CommandBuffer::IssuePluginEventAndData(System.IntPtr,System.Int32,System.IntPtr)"
EXECUTE = "UnityEngine.Graphics::ExecuteCommandBuffer(UnityEngine.Rendering.CommandBuffer)"
IMPORTS = {
    "UGEVR.OpenXR.dll": tuple("UgevrXr11" + s for s in
        ("Event", "Create", "Tick", "Take", "Queue", "QueueLinearRGBA8", "Stop", "Read", "Release")),
    "UgevrCamera": ("UgevrCameraV1",),
    "openxr_loader": ("ProbeBind", "ProbeRead"),
}


def generated(app, core):
    # Use the emitted symbol linking each call site to its actual definition.
    anchor = re.search(r"^IL2CPP_EXTERN_C IL2CPP_METHOD_ATTR void CooperativeStereo_KeepSchedulerBindings_m"
                       r"[0-9A-F]+ \([^\n]*\)\n\{\n(.*?)^\}", app, re.M | re.S)
    require(anchor, "Missing generated scheduler retention method")
    for signature, method in ((ISSUE, "CommandBuffer_IssuePluginEventAndData"),
                              (EXECUTE, "Graphics_ExecuteCommandBuffer")):
        declaration = re.search(r"^// System.Void " + re.escape(signature) +
            r"\nIL2CPP_EXTERN_C IL2CPP_METHOD_ATTR void (" + method + r"_m[0-9A-F]+) \([^\n]*\);$", app, re.M)
        require(declaration, "Missing managed wrapper " + signature)
        symbol = declaration[1]
        require(re.search(r"^\s*" + symbol + r"\(", anchor[1], re.M), "Missing retained call " + signature)
        body = re.search(r"^IL2CPP_EXTERN_C IL2CPP_METHOD_ATTR void " + symbol +
                         r" \([^\n]*\)\n\{\n(.*?)^\}", core, re.M | re.S)
        require(body, "Missing AOT implementation " + signature)
        if signature == ISSUE:
            require(re.search(r"CommandBuffer_IssuePluginEventAndDataInternal_m[0-9A-F]+\(", body[1]),
                    "Missing internal event dispatch")
            icall = ISSUE.replace("Data(", "DataInternal(")
            target = core
        else:
            icall, target = signature, body[1]
        require('il2cpp_codegen_resolve_icall ("' + icall + '")' in target, "Missing engine call " + icall)
    for library, names in IMPORTS.items():
        for name in names:
            require(f'il2cpp_codegen_resolve_pinvoke<PInvokeFunc>(IL2CPP_NATIVE_STRING("{library}"), "{name}",'
                    in app, f"Missing generated native binding {library} {name}")


def exports(name, output, expected):
    found = set(re.findall(r"^\s*\d+\s+[A-F0-9]+\s+[A-F0-9]{8}\s+(\w+)\s*$", output, re.M))
    missing = sorted(set(expected) - found)
    require(not missing, f"Missing native exports {name} {missing}")


def inspect_aot(root):
    manifest = json.loads((root / "build.json").read_bytes())
    require(manifest["inputs"] == digest(root / "inputs.json"), "Changed inputs")
    inputs = json.loads((root / "inputs.json").read_bytes())
    require(inputs["revision"] == camera.REVISION, "Different editor")
    player = root / "Player"
    files = inventory(player)
    require(files == manifest["player"], "Changed player")
    receipt = root / "aot-receipt"
    app = receipt / "Assembly-CSharp.cpp"
    modules = sorted(receipt.glob("UnityEngine.CoreModule*.cpp"))
    require(app.is_file() and modules, "Missing retained generated sources")
    generated(app.read_text(encoding="utf-8-sig"),
              "\n".join(p.read_text(encoding="utf-8-sig") for p in modules))
    dumpbin = subprocess.check_output(["powershell.exe", "-NoProfile", "-Command",
        "$t=& ./scripts/Resolve-BuildTools.ps1; Join-Path (Split-Path $t.Compiler -Parent) 'dumpbin.exe'"],
        cwd=REPO, text=True, timeout=30).strip()
    for library, names in IMPORTS.items():
        dll = library if library.endswith(".dll") else library + ".dll"
        rel = "Plugins/x86_64/" + dll
        path = player / "Il2CppCamera_Data" / rel
        require(digest(path) == inputs["assets"][rel], "Plugin association mismatch " + dll)
        output = subprocess.check_output([dumpbin, "/nologo", "/exports", path], text=True, timeout=15)
        exports(dll, output, names)
    return dict(build=digest(root / "build.json"), generated={p.name: digest(p) for p in [app, *modules]},
                scheduler=[ISSUE, EXECUTE], exports=IMPORTS, scope="supplemental-offline")


if __name__ == "__main__":
    print(json.dumps(inspect_aot(Path(sys.argv[1]).resolve())))
