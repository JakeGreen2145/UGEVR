"""Read-only replay of a retained IL2CPP build and one associated player run."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import sys
import xml.etree.ElementTree as ET

from probe import EXE, EXPECTED, PLUGIN, PREFIX, REVISION, digest, inventory, require, verify

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "UnityIl2CppStereo"))
from generated_core import definitions, evidence


OWNER = "Ugevr.Il2Cpp.StartupCamera"
SNAP = "Ugevr.Il2Cpp.Snapshot"
METHODS = {name: f"System.Void {OWNER}::{name}()" for name in
           ("Boot", "StartOwner", "LateUpdate", "Disable", "OnDisable")}
METHODS.update(Update="System.Void CameraScenario::Update()",
               Report=f"System.Void {OWNER}::Report(System.String)",
               ScenarioRead=f"{SNAP} CameraScenario::Read()",
               Require="System.Void CameraScenario::Require(System.Boolean,System.String)",
               Capture=f"{SNAP} {OWNER}::Capture()", Read=f"System.Boolean {OWNER}::Read({SNAP}&)",
               UgevrCameraV1=f"{OWNER}/Status {OWNER}::UgevrCameraV1({OWNER}/Operation,System.Int32,{SNAP}&)")
BACKUP = "Il2CppCamera_BackUpThisFolder_ButDontShipItWithYourGame/"
SOURCE = BACKUP + "il2cppOutput/Assembly-CSharp.cpp"
MANAGED = BACKUP + "Managed/Assembly-CSharp.dll"
PRE_RENDER = "System.Void UnityEngine.Camera::FireOnPreRender(UnityEngine.Camera)"


def adapter_markers(source):
    index = definitions([source], METHODS.values())
    symbols, bodies = {}, {}
    for name, key in METHODS.items():
        require(index.get(key), "Missing or ambiguous generated definition " + name)
        symbols[name], bodies[name] = index[key]

    def ordered(name, *patterns):
        tail = bodies[name]
        for pattern in patterns:
            match = re.search(pattern, tail, re.M)
            require(match, "Missing or out-of-order generated marker in " + name)
            tail = tail[match.end():]

    bridge = r"^[ \t]+int32_t L_\d+ = " + symbols["UgevrCameraV1"] + r"\("
    ordered("UgevrCameraV1", r'^\s*il2cppPInvokeFunc = il2cpp_codegen_resolve_pinvoke<PInvokeFunc>'
            r'\(IL2CPP_NATIVE_STRING\("UgevrCamera"\), "UgevrCameraV1", IL2CPP_CALL_C,',
            r'^\s*int32_t returnValue = il2cppPInvokeFunc\(___op0, ___size1, ___value2\);')
    ordered("Boot", r"^\s*" + symbols["StartOwner"] + r"\(")
    ordered("StartOwner", bridge + "0,", r"->set_running_\d+\(\(bool\)1\);")
    ordered("Capture", r"= Camera_get_main_m[0-9A-F]+\(")
    ordered("LateUpdate", r"= " + symbols["Capture"] + r"\(__this,", bridge + "1,")
    ordered("Read", bridge + "2,")
    # The managed read in the drain check is a refusal. Bind the eight
    # earlier call sites to the separate reader that logs each snapshot.
    scenario_read = r"^[ \t]+Snapshot_t[0-9A-F]+ +L_\d+ = " + symbols["ScenarioRead"] + r"\(__this,"
    calls = list(re.finditer(scenario_read, bodies["Update"], re.M))
    require(len(calls) == 8, "Expected eight generated scenario reads")
    guard = r"^[ \t]+" + symbols["Require"] + r"\("
    ordered("ScenarioRead",
            r"^[ \t]+bool (?P<ok>L_\d+) = " + symbols["Read"] +
            r"\(\(Snapshot_t[0-9A-F]+ \*\)\(&(?P<sample>V_\d+)\),[^\n]*\n" + guard + r"(?P=ok),[^\n]*\s+"
            r"Snapshot_t[0-9A-F]+ +(?P<copy>L_\d+) = (?P=sample);\s+"
            r"int32_t (?P<actual>L_\d+) = (?P=copy)\.get_sequence_\d+\(\);\s+"
            r"int32_t (?P<prev>L_\d+) = __this->get_sequence_(?P<field>\d+)\(\);\s+"
            r"(?P<next>V_\d+) = \(\(int32_t\)il2cpp_codegen_add\(\(int32_t\)(?P=prev), \(int32_t\)1\)\);\s+"
            r"int32_t (?P<save>L_\d+) = (?P=next);\s+__this->set_sequence_(?P=field)\((?P=save)\);\s+"
            r"int32_t (?P<expected>L_\d+) = (?P=next);\n" + guard +
            r"\(bool\)\(\(\(\(int32_t\)(?P=actual)\) == \(\(int32_t\)(?P=expected)\)\)",
            r"^[ \t]+Debug_Log_m[0-9A-F]+\(")
    ordered("Disable", r"^\s*Behaviour_set_enabled_m[0-9A-F]+\(L_\d+, \(bool\)0,",
            r"^\s*Object_Destroy_m[0-9A-F]+\(")
    # Bind cleanup logging to the status returned by the sole drain call.
    require(len(re.findall(bridge + "3,", bodies["OnDisable"], re.M)) == 1, "Expected one drain site")
    ordered("OnDisable", r"__this->set_running_\d+\(\(bool\)0\);",
            r"->set_instance_\d+\([^\n]*NULL\);", r"__this->set_retained_\d+\([^\n]*NULL\);",
            r"^[ \t]+int32_t (?P<status>L_\d+) = " + symbols["UgevrCameraV1"] + r"\(3,[^\n]+\n"
            r"[ \t]+int32_t (?P<copy>L_\d+) = (?P=status);\s+"
            r"RuntimeObject \* (?P<boxed>L_\d+) = Box\(Status_t[0-9A-F]+_il2cpp_TypeInfo_var, &(?P=copy)\);\s+"
            r"String_t\* (?P<message>L_\d+) = String_Concat_m[0-9A-F]+\(\w+, (?P=boxed),[^\n]+\n"
            r"[ \t]+" + symbols["Report"] + r"\((?P=message),")
    ordered("Report", r"^[ \t]+Debug_Log_m[0-9A-F]+\(")
    # Scenario stage 8 disables twice. Subsequent Updates check managed refusal
    # and compare the native read result with Status.Drained (2).
    disable = r"^[ \t]+" + symbols["Disable"] + r"\("
    require(not re.search(disable, bodies["Update"][:calls[-1].end()], re.M),
            "Generated scenario read after disable")
    # A successful managed read jumps to the false arm. Only a refused
    # managed read reaches the native check on the same output variable.
    require(len(re.findall(disable, bodies["Update"], re.M)) == 2, "Expected two disables")
    ordered("Update", disable, disable,
            r"^[ \t]+bool (?P<read>L_\d+) = " + symbols["Read"] +
            r"\(\(Snapshot_t[0-9A-F]+ \*\)\(&(?P<out>V_\d+)\),[^\n]+\n"
            r"[ \t]+if \((?P=read)\)\s+\{\s+goto (?P<fail>IL_[0-9a-f]+);\s+\}\s+\}\s+"
            r"IL_[0-9a-f]+:\s+\{\s+IL2CPP_RUNTIME_CLASS_INIT\(\w+\);\s+"
            r"int32_t (?P<size>L_\d+) = [^\n]+->get_Size_\d+\(\);\s+"
            r"int32_t (?P<status>L_\d+) = " + symbols["UgevrCameraV1"] +
            r"\(2, (?P=size), \(Snapshot_t[0-9A-F]+ \*\)\(&(?P=out)\),[^\n]+\n"
            r"[ \t]+(?P<valid>G_B\d+_\d+) = \(\(\(\(int32_t\)(?P=status)\) == \(\(int32_t\)2\)\)\? 1 : 0\);\s+"
            r"goto (?P<check>IL_[0-9a-f]+);\s+\}\s+(?P=fail):\s+\{\s+(?P=valid) = 0;\s+\}\s+"
            r"(?P=check):\s+\{\s+" + symbols["Require"] + r"\(\(bool\)(?P=valid),")


def adapter_trace(log):
    # verify() checks values independently. Also reject samples outside the active interval.
    lines = log.splitlines()
    indices = [i for i, line in enumerate(lines) if line.startswith(("UGEVR_IL2CPP", "UGEVR_SAMPLE"))]
    events = [lines[i].removesuffix(" ") for i in indices]
    require(len(events) == 12 and events[:2] == [PREFIX + value for value in EXPECTED[:2]]
            and events[-2:] == [PREFIX + value for value in EXPECTED[2:]]
            and all(row.startswith(f"UGEVR_SAMPLE {i} ") for i, row in enumerate(events[2:-2], 1)),
            "Unexpected callback and teardown order")
    logger = ["UnityEngine.Logger:Log(LogType, Object)", "UnityEngine.Debug:Log(Object)"]
    update = "CameraScenario:Update()"
    stacks = ([[OWNER + ":StartOwner()"], [OWNER + ":LateUpdate()"]]
              + [["CameraScenario:Read()", update]] * 8
              + [[OWNER + ":OnDisable()", OWNER + ":Disable()", update], [update]])
    for i, stack in zip(indices, stacks, strict=True):
        end = i + 1 + len(logger) + len(stack)
        require(lines[i + 1:end] == logger + stack and end < len(lines) and lines[end] in ("", " "),
                f"Unexpected Unity stack at line {i + 1}")
    return dict(first_callback=METHODS["LateUpdate"], sample_reader=METHODS["ScenarioRead"],
                caller=METHODS["Update"], sequences=[int(row.split()[1]) for row in events[2:-2]],
                pre_render_delivery="unknown")


def adapter_evidence(root, build, log):
    files = build["player"]
    require(files.get(MANAGED) and files.get(SOURCE), "Missing retained cooperative assembly or generated source")

    def text(path, expected, limit):
        with path.open("rb") as stream:
            raw = stream.read(limit + 1)
        require(len(raw) <= limit and hashlib.sha256(raw).hexdigest() == expected,
                "Oversized or changed " + path.name)
        return raw.decode("utf-8-sig").replace("\r\n", "\n")

    settings = text(root / "ProjectSettings/ProjectSettings.asset", build["settings"].get("ProjectSettings.asset"),
                    1024 * 1024)
    require("\n  stripEngineCode: 1\n" in settings and "\n  managedStrippingLevel:\n    Standalone: 1\n" in settings,
            "Missing fixture stripping settings")
    link = root / "Assets/link.xml"
    linker = ET.fromstring(text(link, build["assets"].get("link.xml"), 65536))
    kept = linker.findall("./assembly[@fullname='Assembly-CSharp']/type[@preserve='all']")
    require(linker.tag == "linker" and {OWNER, SNAP} <= {t.get("fullname") for t in kept},
            "Missing cooperative linker declarations")
    editor = text(root / "editor.log", build["editor_log"], 32 * 1024 * 1024)
    require(any(line.startswith("Invoking UnityLinker ") and " -x=" + link.as_posix() + " " in line + " "
                for line in editor.splitlines()), "Missing linker invocation with fixture link.xml")
    adapter_markers(text(root / "Player" / SOURCE, files[SOURCE], 4 * 1024 * 1024))
    runtime = adapter_trace(log)
    core = [name for name in files if re.fullmatch(
        re.escape(BACKUP) + r"il2cppOutput/UnityEngine\.CoreModule\d*\.cpp", name)]
    require(1 <= len(core) <= 8, "Unexpected CoreModule inventory")
    sources = (text(root / "Player" / name, files[name], 4 * 1024 * 1024) for name in core)
    dispatch = evidence(definitions(sources, [PRE_RENDER]), PRE_RENDER)
    return dict(managed_sha256=files[MANAGED], generated_sha256=files[SOURCE],
                generated_pre_render=dispatch, runtime=runtime,
                generated_markers=list(METHODS), observed="eight_readbacks_then_cleanup_ok_and_drain")


def bound_bytes(path, expected, error):
    raw = path.read_bytes()
    require(hashlib.sha256(raw).hexdigest() == expected, error)
    return raw


def replay(folder, *, adapter=False):
    root = folder.parent
    run = json.loads((folder / "run.json").read_bytes())
    require(type(run.get("exit")) is int and run["exit"] == 0 and "timeout" not in run,
            "Unsuccessful player exit")
    log = folder / "player.log"
    trace = bound_bytes(log, run["log"], "Player log changed").decode("utf-8", errors="replace")

    def bound(file, expected):
        return json.loads(bound_bytes(root / file, expected, f"Changed {file}"))

    build = bound("build.json", run["build"])
    inputs = bound("inputs.json", build["inputs"])
    module = bound("module.json", build["module"])
    require(inputs["revision"] == REVISION and "UnityPlayer.dll" in module["variation"] and
            "build/deploy/net471/il2cpp.exe" in module["backend"], "Missing AOT inputs")
    require(digest(root / "editor.log") == build["editor_log"], "Editor log changed")
    player = root / "Player"
    files = inventory(player)
    require(files == build["player"], "Player inventory changed")
    for name in (EXE, "GameAssembly.dll", "UnityPlayer.dll",
                 "Il2CppCamera_Data/il2cpp_data/Metadata/global-metadata.dat"):
        require(name in files and (player / name).stat().st_size > 0, f"Missing {name}")
    dlls = [value for name, value in files.items() if Path(name).name == PLUGIN]
    require(dlls == [inputs["assets"]["Plugins/x86_64/" + PLUGIN]], "Plugin identity mismatch")
    require(all(build["assets"].get(k) == v for k, v in inputs["assets"].items()),
            "Staged inputs differ from build")
    require(run["arguments"] == [str(player / EXE), "-batchmode", "-nographics", "-logFile", str(log)],
            "Run path or arguments changed")
    verify(trace)
    result = dict(evidence="controlled-il2cpp-camera", build=run["build"],
                  gameAssembly=files["GameAssembly.dll"], callbacks=8, generations=4)
    if adapter:
        result["adapter"] = adapter_evidence(root, build, trace)
    return result


if __name__ == "__main__":
    parser = argparse.ArgumentParser(allow_abbrev=False)
    parser.add_argument("folder", type=Path)
    parser.add_argument("--adapter", action="store_true", help="Check retained Unity 2019 callback and drain markers")
    args = parser.parse_args()
    print(json.dumps(replay(args.folder.resolve(), adapter=args.adapter)))
