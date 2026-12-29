"""Publish a Linux UGEVR bundle for desktop Steam, Steam Deck, or Steam Frame."""

import argparse
import gzip
import hashlib
import io
import json
import os
from pathlib import Path
import stat
import subprocess
import tarfile
import tempfile

if __package__:
    from .package_frame import payload_files
else:
    from package_frame import payload_files

REPO = Path(__file__).resolve().parents[1]
PROJECTS = {
    "UGEVR.Controller": "controller/UGEVR.Controller",
    "UGEVR.Frontend": "frontend/UGEVR.Frontend",
}
ELF_MACHINES = {"linux-x64": 62, "linux-arm64": 183}
DOCUMENTS = (
    "LICENSE",
    "THIRD_PARTY_NOTICES.md",
    "docs/linux-proton.md",
    "docs/steam-frame.md",
    "vendor/BepInEx-LICENSE",
    "vendor/OpenVR-commit.txt",
    "vendor/Valve-OpenVR-LICENSE",
    "vendor/openxr/LICENSE",
)
WINDOWS_FILES = {
    "winhttp.dll",
    "UnityVRRenderBridge.dll",
    "openvr_api.dll",
    "BepInEx/plugins/UnityVRInjector/UnityVRInjector.dll",
}
IL2CPP_FILES = {
    "version.dll",
    "UGEVR/UgevrIl2CppPlayer.dll",
    "UGEVR/UgevrIl2CppStereoRuntime.dll",
    "UGEVR/openvr_api.dll",
}
LAUNCHER = "bin/ugevr-proton-launch.sh"
STEAMOS_APP_LAUNCHER = "bin/ugevr-steamos-app.sh"
STEAMOS_INSTALLER = "install-steamos.sh"
STEAMOS_ICON = "UGEVR.svg"
NATIVE_FRONTEND = "UGEVR.Frontend.native"
SHELL_HEADER = """#!/bin/sh
set -eu
script_dir=$(CDPATH= cd -P "$(dirname "$0")" && pwd)
"""
STEAM_LAUNCHER = (
    SHELL_HEADER + 'exec "$script_dir/../UGEVR.Controller" linux-proton steam-launch "$@"\n'
).encode()
STEAMOS_APP_SCRIPT = (
    SHELL_HEADER + 'exec "$script_dir/../UGEVR.Frontend" app "$@"\n'
).encode()
STEAMOS_INSTALLER_SCRIPT = (SHELL_HEADER + """apps_dir="${XDG_DATA_HOME:-$HOME/.local/share}/applications"
mkdir -p "$apps_dir"
desktop="$apps_dir/ugevr.desktop"
cat > "$desktop" <<EOF
[Desktop Entry]
Type=Application
Name=UGEVR
Comment=Universal Unity VR launcher for SteamOS and Linux Proton
Exec="$script_dir/bin/ugevr-steamos-app.sh"
Path=$script_dir
Icon=$script_dir/UGEVR.svg
Terminal=false
Categories=Game;Utility;
EOF
chmod 0644 "$desktop"
printf 'Installed desktop entry: %s\\n' "$desktop"
if [ "${1-}" != "--no-steam" ]; then
    "$script_dir/UGEVR.Frontend" app --add-to-steam || true
fi
""").encode()
STEAMOS_ICON_SVG = (
    '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 128 128">'
    '<rect width="128" height="128" rx="28" fill="#141519"/>'
    '<rect x="6" y="6" width="116" height="116" rx="22" fill="none" stroke="#3D3F48" stroke-width="4"/>'
    '<rect x="20" y="38" width="88" height="52" rx="18" fill="#202127" stroke="#FF9155" stroke-width="6"/>'
    '<circle cx="47" cy="64" r="12" fill="#FF9155"/>'
    '<circle cx="81" cy="64" r="12" fill="#FF9155"/>'
    '<path d="M56 78 C60 72, 68 72, 72 78" fill="none" stroke="#141519" stroke-width="6" stroke-linecap="round"/>'
    '</svg>\n'
).encode()
SELF_CONTAINED_FRONTEND = (SHELL_HEADER + f"""export PATH="$script_dir/bin${{PATH:+:$PATH}}"
exec "$script_dir/{NATIVE_FRONTEND}" "$@"
""").encode()
CONTROLLER_DOTNET = (SHELL_HEADER + r"""root=${script_dir%/*}
if [ "${1-}" != "$root/UGEVR.Controller.dll" ]; then
    printf '%s\n' 'This package launcher accepts only the bundled UGEVR.Controller.dll.' >&2
    exit 2
fi
shift
exec "$root/UGEVR.Controller" "$@"
""").encode()


def file_digest(path):
    with path.open("rb") as source:
        return hashlib.file_digest(source, "sha256").hexdigest()


def tree_files(directory):
    def is_link(path):
        attributes = getattr(path.lstat(), "st_file_attributes", 0)
        return path.is_symlink() or bool(attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT)

    if not directory.is_dir() or is_link(directory):
        raise ValueError(f"Expected a real directory: {directory}")
    files = {}
    for folder, dirs, names in os.walk(directory):
        for name in dirs + names:
            path = Path(folder) / name
            if is_link(path):
                raise ValueError(f"Cannot package a linked path: {path}")
        for name in names:
            path = Path(folder) / name
            if not path.is_file():
                raise ValueError(f"Cannot package a special file: {path}")
            files[path.relative_to(directory).as_posix()] = path
    return files


def payload_tree(directory, prefix, required):
    files = {f"{prefix}/{name}": path for name, path in tree_files(directory).items()}
    missing = {f"{prefix}/{name}" for name in required} - files.keys()
    if missing:
        raise ValueError(f"Missing {prefix} files: " + ", ".join(sorted(missing)))
    return files


def windows_files(directory):
    if (directory / "distribution.yaml").is_file():
        payload = directory / "payload"
        files = {"payload/" + name: path for name, path in tree_files(payload).items()}
        if files != payload_files(directory):
            raise ValueError("Windows payload does not match distribution.yaml")
    elif (directory / "payload").is_dir():
        files = {"payload/" + name: path for name, path in tree_files(directory / "payload").items()}
    else:
        files = {"payload/" + name: path for name, path in tree_files(directory).items()}
    missing = {"payload/" + name for name in WINDOWS_FILES} - files.keys()
    if missing:
        raise ValueError("Missing Windows payload files: " + ", ".join(sorted(missing)))
    for folder in ("payload-x86", "payload-il2cpp", "payload-il2cpp-x86"):
        candidate = directory / folder
        if candidate.is_dir():
            files.update(payload_tree(candidate, folder, WINDOWS_FILES if folder == "payload-x86" else IL2CPP_FILES))
    return files


def publish(project, rid, self_contained, output):
    subprocess.run(
        ["dotnet", "publish", PROJECTS[project], "-c", "Release", "-f", "net10.0",
         "-r", rid, "--self-contained", str(self_contained).lower(),
         f"-p:UseAppHost={str(self_contained).lower()}", "-p:DebugType=None",
         "-p:UseSharedCompilation=false", "-nr:false", "-o", str(output)],
        cwd=REPO, check=True,
    )
    if self_contained:
        with (output / project).open("rb") as source:
            header = source.read(20)
        if header[:6] != b"\x7fELF\x02\x01" or int.from_bytes(header[18:20], "little") != ELF_MACHINES[rid]:
            raise ValueError(f"Expected a {rid} ELF executable for {project}")


def runtime_notices(published, rid):
    config = json.loads((published / "UGEVR.Controller.runtimeconfig.json").read_text(encoding="utf-8"))
    version = next(framework["version"] for framework in config["runtimeOptions"]["includedFrameworks"]
                   if framework["name"] == "Microsoft.NETCore.App")
    cache = subprocess.check_output(
        ["dotnet", "nuget", "locals", "global-packages", "--list"], cwd=REPO, text=True,
    ).strip().partition(": ")[2]
    runtime = Path(cache) / f"microsoft.netcore.app.runtime.{rid}" / version
    return {"vendor/dotnet-" + name: runtime / name for name in ("LICENSE.TXT", "THIRD-PARTY-NOTICES.TXT")}


def write_archive(output, files, scripts, rid, self_contained, static_generated=None):
    static_generated = static_generated or {}
    manifest = {
        "schema_version": 1,
        "rid": rid,
        "self_contained": self_contained,
        "files": {name: file_digest(path) for name, path in files.items()},
    }
    manifest["files"].update({name: hashlib.sha256(body).hexdigest() for name, body in scripts.items()})
    manifest["files"].update({name: hashlib.sha256(body).hexdigest() for name, body in static_generated.items()})
    generated = {
        **scripts,
        **static_generated,
        "manifest.json": (json.dumps(manifest, indent=2, sort_keys=True) + "\n").encode("utf-8"),
    }
    with output.open("wb") as target, gzip.GzipFile(filename="", fileobj=target, mode="wb", mtime=0) as compressed:
        with tarfile.open(fileobj=compressed, mode="w", format=tarfile.PAX_FORMAT) as archive:
            for name in sorted(files.keys() | generated.keys()):
                info = tarfile.TarInfo("ugevr/" + name)
                # Older Unity Mono rejects assemblies with a zero file time under Proton.
                # Match the deterministic date used by the Windows distribution.
                info.mtime = 946684800  # 2000-01-01 UTC
                executable = name in scripts or name in PROJECTS or name in (NATIVE_FRONTEND, "bin/steam-frame-gamepad/ugevr-frame-gamepad") or name.endswith(".so")
                info.mode = 0o755 if executable else 0o644
                if name in generated:
                    info.size = len(generated[name])
                    archive.addfile(info, io.BytesIO(generated[name]))
                else:
                    with files[name].open("rb") as source:
                        info.size = os.fstat(source.fileno()).st_size
                        archive.addfile(info, source)


def package(rid, output, self_contained=False, windows_payload=None, il2cpp_payload=None, il2cpp_x86_payload=None, mono_x86_payload=None, frame_gamepad=None):
    if rid not in ELF_MACHINES:
        raise ValueError(f"Unsupported Linux RID: {rid}")
    files = {name: REPO / name for name in DOCUMENTS}
    if frame_gamepad is not None:
        with frame_gamepad.open("rb") as src:
            header = src.read(20)
        if rid != "linux-x64" or header[:6] != b"\x7fELF\x02\x01" or int.from_bytes(header[18:20], "little") != ELF_MACHINES[rid]:
            raise ValueError("Frame gamepad requires a linux-x64 ELF executable")
        files["bin/steam-frame-gamepad/ugevr-frame-gamepad"] = frame_gamepad
        for name in ("actions.json", "frame.json"):
            files["bin/steam-frame-gamepad/" + name] = REPO / "scripts/steam-frame-gamepad" / name
    if windows_payload is not None:
        files.update(windows_files(windows_payload))
    if mono_x86_payload is not None:
        files.update(payload_tree(mono_x86_payload, "payload-x86", WINDOWS_FILES))
    if il2cpp_payload is not None:
        files.update(payload_tree(il2cpp_payload, "payload-il2cpp", IL2CPP_FILES))
    if il2cpp_x86_payload is not None:
        files.update(payload_tree(il2cpp_x86_payload, "payload-il2cpp-x86", IL2CPP_FILES))
    scripts = {
        LAUNCHER: STEAM_LAUNCHER,
        STEAMOS_APP_LAUNCHER: STEAMOS_APP_SCRIPT,
        STEAMOS_INSTALLER: STEAMOS_INSTALLER_SCRIPT,
    }
    static_generated = {STEAMOS_ICON: STEAMOS_ICON_SVG}
    output.parent.mkdir(exist_ok=True, parents=True)
    with tempfile.TemporaryDirectory(dir=output.parent) as temp:
        staging = Path(temp).resolve()
        for project in PROJECTS:
            published = staging / project
            publish(project, rid, self_contained, published)
            for name, path in tree_files(published).items():
                if name in files and file_digest(files[name]) != file_digest(path):
                    raise ValueError(f"Conflicting published file: {name}")
                files[name] = path
            if not self_contained:
                scripts[project] = (SHELL_HEADER + f'exec dotnet "$script_dir/{project}.dll" "$@"\n').encode()
        if self_contained:
            files.update(runtime_notices(staging / "UGEVR.Controller", rid))
            # The frontend CLI runs controller queries through "dotnet <controller.dll>".
            # Scope the adapter for that call to the self-contained frontend process.
            files[NATIVE_FRONTEND] = files.pop("UGEVR.Frontend")
            scripts.update({"UGEVR.Frontend": SELF_CONTAINED_FRONTEND, "bin/dotnet": CONTROLLER_DOTNET})
        archive = staging / "bundle.tar.gz"
        write_archive(archive, files, scripts, rid, self_contained, static_generated)
        archive.replace(output)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--rid", required=True, choices=ELF_MACHINES)
    parser.add_argument("--output", required=True, type=Path)
    parser.add_argument("--self-contained", action="store_true")
    parser.add_argument("--frame-gamepad", type=Path, metavar="EXE")
    parser.add_argument("--windows-payload", type=Path, metavar="DIR")
    parser.add_argument("--mono-x86-payload", type=Path, metavar="DIR")
    parser.add_argument("--il2cpp-payload", type=Path, metavar="DIR")
    parser.add_argument("--il2cpp-x86-payload", type=Path, metavar="DIR")
    args = parser.parse_args()
    try:
        package(args.rid, args.output, args.self_contained, args.windows_payload,
                args.il2cpp_payload, args.il2cpp_x86_payload, args.mono_x86_payload, args.frame_gamepad)
    except (OSError, ValueError, subprocess.CalledProcessError) as exc:
        parser.exit(1, f"{parser.prog}: {exc}\n")
    print(args.output, file_digest(args.output))


if __name__ == "__main__":
    main()
