"""Exercise detached candidate inspection and transient deployment on data-only fixtures."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile

import yaml

from create_install_player import create
sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from diagnostics.release_candidate import verify


def run(*args, check=True, cwd=None):
    result = subprocess.run(list(map(str, args)), input="", capture_output=True, text=True, timeout=60, cwd=cwd)
    if check and result.returncode:
        raise AssertionError(result.stdout + result.stderr)
    return result


def inventory(root):
    return {p.relative_to(root).as_posix(): hashlib.sha256(p.read_bytes()).hexdigest() if p.is_file() else None
            for p in root.rglob("*")}


def check_frontend(frontend, game, root):
    home, store = root / "frontend-home", root / "profile-store"
    store.mkdir()
    os.environ["UGEVR_FRONTEND_HOME"] = str(home)
    ui = ("dotnet", frontend)
    original = inventory(game)
    preferences = run(*ui, "preferences", "show", cwd=root)
    assert "compact" in preferences.stdout and "short" in preferences.stdout
    view = run(*ui, "inspect", game / "Example.exe", cwd=root)
    assert "File inspection only" in view.stdout and "mono_candidate" in view.stdout
    edit = (*ui, "edit-profile", "--storage-root", store, "--game-id", "steam:123", "--scope", "personal")
    assert "Tracking.BaseYHalfLifeMs" in run(*edit, cwd=root).stdout
    cancelled = run(*edit, "--setting", "Tracking.BaseYHalfLifeMs", "--value", "120", check=False, cwd=root)
    assert cancelled.returncode == 2 and "Cancelled. Nothing written." in cancelled.stdout
    assert not home.exists() and not inventory(store) and inventory(game) == original


def check(archive, sha, symbols, pwsh, root):
    extracted = root / "candidate"
    package = verify(archive, sha, symbols, extracted)
    game, session = root / "synthetic-game", root / "session"
    create(game)
    (game / "save.fixture").write_bytes(b"unrelated sentinel")
    config = game / "BepInEx/config/BepInEx.cfg"
    config.parent.mkdir(parents=True)
    config.write_bytes(b"original configuration")
    before = inventory(game)

    controller = extracted / "controller/UGEVR.Controller.dll"
    payload = extracted / "payload"
    help_result = run("dotnet", controller, "--help")
    assert "UGEVR inspect --game-exe" in help_result.stdout
    report = json.loads(run("dotnet", controller, "inspect", "--game-exe",
                            game / "Example.exe", "--format", "json").stdout)
    assert report["state"] == "completed"
    assert report["backend"]["interpretation"] == "mono_content_candidate"
    assert report["writes_performed"] is False and report["runtime_support_established"] is False
    assert inventory(game) == before
    frontend = extracted / "controller/UGEVR.Frontend.dll"
    if frontend.is_file():
        check_frontend(frontend, game, root)

    shell = (pwsh, "-NoProfile", "-NonInteractive", "-File", extracted / "scripts/Deploy-Session.ps1")
    locations = ("-GameRoot", game, "-SessionDirectory", session)
    plan = ("-DistributionRoot", payload, "-ReplaceRelativePath", "BepInEx/config/BepInEx.cfg")
    blocked = run(*shell, "-Operation", "Deploy", *locations, "-DistributionRoot", payload, check=False)
    assert blocked.returncode and "Explicit conflict selection required" in blocked.stderr
    assert inventory(game) == before and not session.exists()
    run(*shell, "-Operation", "Inspect", *locations, *plan)
    assert inventory(game) == before and not session.exists()
    run(*shell, "-Operation", "Deploy", *locations, *plan)
    try:
        deployed = inventory(game)
        assert all(deployed[name] == value for name, value in inventory(payload).items())
        assert deployed["save.fixture"] == before["save.fixture"]
    finally:
        run(*shell, "-Operation", "Restore", *locations)
    assert inventory(game) == before
    receipt = yaml.safe_load((session / "deployment-receipt.yaml").read_bytes())
    assert receipt["state"] == "restored"
    print(json.dumps(dict(archiveSha256=package["archiveSha256"], componentCount=package["payloadFiles"],
                          inspection="mono-content-file-evidence", rollback="verified",
                          frontendReadOnlyCheck=frontend.is_file())))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--archive", type=Path, required=True)
    parser.add_argument("--sha256", required=True)
    parser.add_argument("--symbols", type=Path, required=True)
    parser.add_argument("--pwsh", default="pwsh.exe")
    cli = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix="ugevr-candidate-fixture-") as local:
        root = Path(local)
        feed = root / "empty-feed"
        feed.mkdir()
        os.environ.update(DOTNET_PROCESSOR_COUNT="1", NUGET_PACKAGES=str(root / "packages"),
                          DOTNET_CLI_HOME=str(root / "dotnet-home"), RestoreSources=str(feed),
                          DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_GENERATE_ASPNET_CERTIFICATE="false",
                          NuGetAudit="false")
        check(cli.archive.resolve(), cli.sha256, cli.symbols.resolve(), cli.pwsh, root)
