"""Build and check only fixture-owned files. No editor, player or XR runtime."""
import hashlib
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import zipfile


ROOT = Path(__file__).resolve().parents[2]
HERE = Path("diagnostics/UnityV5External")
ARCHIVE = "BepInEx_win_x64_5.4.23.5.zip"
PIN = "82f9878551030f54657792c0740d9d51a09500eeae1fba21106b0c441e6732c4"


def require(ok, message):
    if not ok:
        raise ValueError(message)


def run(cwd, *args):
    result = subprocess.run(args, cwd=cwd, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE,
                            stderr=subprocess.STDOUT, text=True, errors="replace")
    if result.returncode:
        raise RuntimeError(result.stdout)
    return result.stdout


def sources(work):
    # Copy only tracked inputs. Never consume stale obj, bin or unpacked vendor files.
    paths = run(ROOT, "git", "ls-files", "-z", "--", "src", "vendor",
                "scripts/Resolve-BuildTools.ps1", "scripts/Package-V5Mono.ps1",
                "diagnostics/UnityV5*", "diagnostics/steamxr*evidence.py",
                "tests/test_steamxr_evidence.py", "scripts/Assert-SteamVRDriverInventory.ps1",
                "diagnostics/v5_projection_evidence.py", "docs/v5-mono.md",
                "THIRD_PARTY_NOTICES.md")
    for name in paths.rstrip("\0").split("\0"):
        target = work / name
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(ROOT / name, target)
    (work / "NuGet.Config").write_text(
        "<configuration><packageSources><clear/></packageSources></configuration>", encoding="ascii")
    archive = work / "downloads" / ARCHIVE
    archive.parent.mkdir()
    source = next((p for p in (ROOT / "downloads" / ARCHIVE, Path.home() / "Downloads" / ARCHIVE)
                   if p.is_file()), None)
    require(source, f"Supply pinned {ARCHIVE} in downloads or ~/Downloads")
    shutil.copyfile(source, archive)
    require(hashlib.sha256(archive.read_bytes()).hexdigest() == PIN, "BepInEx archive changed")
    with zipfile.ZipFile(archive) as original:
        original.extractall(work / "vendor/BepInEx")


def shaders(work, assets):
    kits = Path(os.environ["ProgramFiles(x86)"]) / "Windows Kits/10/bin"
    compiler = max(kits.glob("10.*/x64/fxc.exe"), key=lambda p: tuple(map(int, p.parents[1].name.split("."))))
    source = (assets / "FrameGrid.shader").read_text(encoding="utf-8")
    require(source.count("HLSLPROGRAM") == source.count("ENDHLSL") == 1 and
            'Shader "Hidden/UGEVR/FrameGrid"' in source, "incorrect shader")
    program = source.split("HLSLPROGRAM")[1].split("ENDHLSL")[0]
    for directive in ("target 5.0", "vertex VS", "fragment PS"):
        pragma = "#pragma " + directive
        require(program.count(pragma) == 1, "shader directive " + pragma)
        program = program.replace(pragma, "")
    (work / "grid.hlsl").write_text(program, encoding="ascii")
    for entry in ("VS", "PS"):
        output = work / (entry + ".dxbc")
        run(work, compiler, "/nologo", "/WX", "/E", entry, "/T", entry.lower() + "_5_0",
            "/Fo", output, "grid.hlsl")
        require(output.read_bytes().startswith(b"DXBC"), "missing " + entry)


def check(work):
    sources(work)
    ps = ["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass"]
    stage = work / "stage"
    run(work, *ps, "-File", HERE / "Prepare.ps1", "-Root", stage)
    assets = stage / "Project/Assets"
    for name in ("Editor/BuildExternal.cs", "ExternalProbe.cs", "FrameGrid.shader"):
        require((assets / name).read_bytes() == (work / HERE / Path(name).name).read_bytes(), name)
    shaders(work, assets)
    # Inventory the generated archive and independently copied overlay in full.
    sys.path.append(str(ROOT))
    from diagnostics.UnityV5External import receipt
    archive = stage / "Overlay.zip"
    overlay = receipt.overlay_inventory(archive, hashlib.sha256(archive.read_bytes()).hexdigest())
    require(receipt.file_inventory(stage / "Overlay") == overlay, "overlay inventory mismatch")
    plugin = receipt.PLUGIN
    exports = run(work, *ps, "-Command",
                  "$t = & ./scripts/Resolve-BuildTools.ps1; & (Join-Path (Split-Path $t.Compiler) dumpbin.exe) "
                  f"/exports ./stage/Overlay/{plugin}; exit $LASTEXITCODE")
    for name in ("V5BoundAdapter", "V5ExitAfter"):
        require(len(re.findall(rf"\b{name}\b", exports)) == 1, name)
    print("PASS V5 external overlay and shader VS PS")
    tests = run(work, sys.executable, "-I", "-S", "-B", "-c",
                "import unittest,sys; sys.path.append('.'); unittest.main(module=None)",
                "-v", "diagnostics.UnityV5External.test_receipt")
    require(tests.strip().endswith("OK") and all(re.search(rf"^{name} .*\.\.\. ok$", tests, re.M)
            for name in ("test_arguments", "test_binding", "test_stereo_join", "test_producer_boundary",
                         "test_latest_return", "test_grid_interiors", "test_transfer_chain",
                         "test_transfer_refusals", "test_image_lifetimes", "test_image_acquisition",
                         "test_image_retirement", "test_projection_series", "test_projection_timing",
                         "test_projection_geometry", "test_prediction_history", "test_prediction_order",
                         "test_prediction_dispositions", "test_resource_history", "test_resource_ownership",
                         "test_resource_commands", "test_callback_history", "test_callback_handoff",
                         "test_callback_close", "test_composed_player", "test_overlay_identity",
                         "test_module_history", "test_module_lifetime")), tests)
    print("PASS V5 external receipt controls")


if __name__ == "__main__":
    with tempfile.TemporaryDirectory() as tmp:
        os.environ.update(TEMP=tmp, TMP=tmp, MSBUILDDISABLENODEREUSE="1", UseSharedCompilation="false",
                          DOTNET_CLI_USE_MSBUILD_SERVER="0", NuGetAudit="false")
        check(Path(tmp))
