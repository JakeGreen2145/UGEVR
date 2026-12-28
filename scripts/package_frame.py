"""Bundle the self-contained Linux ARM64 controller and verified Windows payload."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import tarfile
import tempfile

REPO = Path(__file__).resolve().parents[1]


def payload_files(distribution):
    manifest = (distribution / "distribution.yaml").read_text(encoding="utf-8")
    section = manifest.split("\nfiles:\n", 1)[-1]
    entries = dict(re.findall(r'^  - path: "(payload/[^"]+)"\n    sha256: "([0-9a-f]{64})"$', section, re.M))
    required = {"payload/winhttp.dll", "payload/UnityVRRenderBridge.dll", "payload/openvr_api.dll",
                "payload/BepInEx/plugins/UnityVRInjector/UnityVRInjector.dll"}
    actual = {p.relative_to(distribution).as_posix(): p for p in (distribution / "payload").rglob("*") if p.is_file()}
    if not required <= entries.keys() or actual.keys() != entries.keys():
        raise ValueError("Expected a complete development payload matching distribution.yaml")
    for name, path in actual.items():
        if path.is_symlink() or hashlib.sha256(path.read_bytes()).hexdigest() != entries[name]:
            raise ValueError(f"Changed payload file: {name}")
    return actual


def package(distribution, output):
    files = payload_files(distribution)
    for name in ("THIRD_PARTY_NOTICES.md", "vendor/BepInEx-LICENSE", "vendor/Valve-OpenVR-LICENSE",
                 "vendor/OpenVR-commit.txt"):
        files[name] = distribution / name
    files["LICENSE"] = REPO / "LICENSE"
    files["README.md"] = REPO / "docs/steam-frame.md"
    with tempfile.TemporaryDirectory() as temp:
        publish = Path(temp)
        subprocess.run(["dotnet", "publish", "controller/UGEVR.Controller", "-c", "Release",
                        "-r", "linux-arm64", "--self-contained", "true", "-p:DebugType=None",
                        "-p:UseSharedCompilation=false", "-nr:false", "-o", temp],
                       cwd=REPO, check=True, env=dict(os.environ, MSBUILDDISABLENODEREUSE="1"))
        host = (publish / "UGEVR.Controller").read_bytes()
        if host[:6] != b"\x7fELF\x02\x01" or int.from_bytes(host[18:20], "little") != 183:
            raise ValueError("Expected an AArch64 ELF controller")
        version = json.loads((publish / "UGEVR.Controller.runtimeconfig.json").read_text())[
            "runtimeOptions"]["includedFrameworks"][0]["version"]
        cache = Path(os.environ.get("NUGET_PACKAGES", Path.home() / ".nuget/packages"))
        runtime = cache / "microsoft.netcore.app.runtime.linux-arm64" / version
        for notice in ("LICENSE.TXT", "THIRD-PARTY-NOTICES.TXT"):
            files["vendor/dotnet-" + notice] = runtime / notice
        files.update({p.name: p for p in publish.iterdir() if p.is_file()})
        output.parent.mkdir(exist_ok=True, parents=True)
        with tarfile.open(output, "x:gz", compresslevel=5, dereference=True) as archive:
            for name, path in sorted(files.items()):
                info = archive.gettarinfo(str(path), "ugevr/" + name)
                info.mode = 0o755 if name == "UGEVR.Controller" or name.endswith(".so") else 0o644
                info.uid = info.gid = 0
                info.uname = info.gname = ""
                with path.open("rb") as source:
                    archive.addfile(info, source)
    print(output, hashlib.sha256(output.read_bytes()).hexdigest())


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("distribution", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    package(args.distribution, args.output)
