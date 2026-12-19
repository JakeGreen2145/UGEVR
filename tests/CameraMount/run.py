"""Build isolated controller and mount fixtures, then exercise the authoring route offline."""
from pathlib import Path
import os
import shutil
import subprocess
import tempfile

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
SOURCES = ["AuthoringSelector", "AuthoringBrowser", "AuthoringTransformInspection", "CameraMount", "TrackingMath", "CameraOffset",
           "AuthoringPhaseTransformScope",
           "CameraLocalRestoration", "CameraRestorationPoseDiagnostics", "VisualAttachment",
           "StoredVisualAttachment", "RebindingVisualAttachment"]


def run(*args, timeout=90):
    subprocess.run(args, cwd=ROOT, check=True, timeout=timeout)


def check_unity_references(work, managed):
    if managed is None:
        return
    sources = work / "references"
    sources.mkdir()
    for stem in SOURCES:
        path = ROOT / "src" / (stem + ".cs")
        data = path.read_bytes()
        if data.startswith(b"#nullable disable"):
            data = data.split(b"\n", 1)[1]
        (sources / path.name).write_bytes(data)
    csc = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    unity = managed / "UnityEngine"
    run(csc, "/nologo", "/warnaserror", "/target:library", f"/out:{work / 'MountReference.dll'}",
        f"/reference:{unity / 'UnityEngine.CoreModule.dll'}",
        *(sources / (stem + ".cs") for stem in SOURCES))


def main():
    import argparse

    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--unity-managed", type=Path,
                        help="Optional Unity 2019 Editor/Data/Managed path for reference compilation")
    parser.add_argument("--selector-roles-only", action="store_true",
                        help="Run only the named attachment and mount lifecycle fixture")
    args = parser.parse_args()
    dotnet = shutil.which("dotnet")
    if dotnet is None:
        raise RuntimeError(".NET SDK required")
    with tempfile.TemporaryDirectory(prefix="ugevr-camera-mount-") as directory:
        work = Path(directory)
        for project, name in [(ROOT / "controller/UGEVR.Controller", "controller"), (HERE, "mount")]:
            run(dotnet, "build", project, "-c", "Release", "--artifacts-path", work / (name + "-artifacts"),
                "-o", work / name, "-p:NuGetAudit=false", "-v:q")
        check_unity_references(work, args.unity_managed)
        mode = ["--selector-roles-only"] if args.selector_roles_only else []
        run(dotnet, work / "mount/CameraMount.dll", *mode, work / "controller/UGEVR.Controller.dll", work,
            timeout=60)


if __name__ == "__main__":
    main()
