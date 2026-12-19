"""Rebuild both hosted plugins offline and check the controller's exact payload identities."""
import argparse
import hashlib
from pathlib import Path
import subprocess
import tempfile

import build


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--cache", required=True, type=Path)
    parser.add_argument("--interop", required=True, type=Path)
    parser.add_argument("--accepted-native", required=True, type=Path)
    args = parser.parse_args()
    print("Shared sources", *("src/" + name + ".cs" for name in build.SOURCES), sep="\n  ")
    for group, files in (("Both plugins", build.COMMON), ("Receiver only", build.RECEIVER)):
        print(group, *(p.relative_to(build.ROOT).as_posix() for p in files), sep="\n  ")
    out = build.ROOT / "build"
    out.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="identity-", dir=out) as folder:
        payloads = []
        for kind in ("ordinary", "receiver"):
            payload = build.compile_plugin(Path(folder) / kind, args.cache.resolve(strict=True),
                                           args.interop.resolve(strict=True), args.accepted_native.resolve(strict=True),
                                           receiver=kind == "receiver")
            assembly = payload / "Ugevr.HostedStereo.dll"
            print(kind, assembly.name, hashlib.sha256(assembly.read_bytes()).hexdigest(), flush=True)
            payloads.append(payload)
        # Compile the same ChartFiles.cs used by hosted-chart prepare. Never
        # load the generated plugins, launch a player or trust a stale controller.
        return subprocess.run(["dotnet", "run", "--project", build.HERE / "Offline", "-c", "Release",
                               "-p:NuGetAudit=false", "--", "--verify-payloads", *payloads],
                              cwd=build.ROOT, timeout=120).returncode


if __name__ == "__main__":
    raise SystemExit(main())
