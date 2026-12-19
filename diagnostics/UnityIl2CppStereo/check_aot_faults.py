import re
import sys
from pathlib import Path
import inspect_aot as audit


def refuse(expected, action, *args):
    try:
        action(*args)
    except SystemExit as error:
        if expected not in str(error):
            raise
        return
    raise AssertionError("Accepted " + expected)


def controls(folder):
    app = (folder / "Assembly-CSharp.cpp").read_text(encoding="utf-8-sig")
    core = "\n".join(p.read_text(encoding="utf-8-sig") for p in folder.glob("UnityEngine.CoreModule*.cpp"))
    audit.generated(app, core)
    refuse("managed wrapper", audit.generated, app.replace(audit.ISSUE, "WrongSignature"), core)
    refuse("retained call", audit.generated, re.sub(r"Graphics_ExecuteCommandBuffer_m\w+\(", "Other(", app), core)
    refuse("AOT implementation", audit.generated, app, core.replace("void Graphics_ExecuteCommandBuffer_", "void Other_"))
    refuse("engine call", audit.generated, app, core.replace("il2cpp_codegen_resolve_icall", "removed"))
    refuse("native binding", audit.generated, app.replace('"UgevrXr11Stop"', '"Other"'), core)
    refuse("native exports", audit.exports, "host", "1 0 000070B0 UgevrXr11Queue", ["UgevrXr11QueueLinearRGBA8"])
    print("Rejected missing wrapper, call, implementation, engine dispatch, binding and export")


if __name__ == "__main__":
    controls(Path(sys.argv[1]) / "aot-receipt")
