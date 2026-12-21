"""Bound one disposable smoke worker, including import and offline audit stalls."""
import json
from pathlib import Path
import subprocess
import sys
import time


def recover(base, game, package):
    """After forced worker exit, ask only this fixture's controller to stop."""
    import yaml
    folder = base / "session"
    if not folder.exists():
        return "no session"
    if folder.is_symlink() or folder.is_junction():
        return "refused redirected session"
    session = yaml.safe_load((folder/"session.yaml").read_bytes())
    if (session.get("owned_process") != "true" or not session.get("run_id")
            or Path(session["executable"]) != base/game/(game+".exe")):
        return "refused unowned session"
    if session.get("cleanup_complete") == "true":
        return "already cleaned"
    # The controller checks process identity and uses the run-scoped supervisor.
    # Never force-kill a game or infer deployment hashes from a stop response.
    result = subprocess.run([package/"controller/UGEVR.Controller.exe", "stop", "--session-dir",
                             folder, "--timeout-seconds", "80"], capture_output=True, timeout=100)
    (base/"timeout-stop.log").write_bytes(result.stdout + result.stderr)
    receipt = yaml.safe_load(result.stdout)
    if (result.returncode or receipt["run_id"] != session["run_id"] or receipt["state"] != "stopped"
            or receipt["process_alive"] != "false" or receipt["cleanup_complete"] != "true"
            or receipt["deployment_restored"] != "true"):
        return "stop unconfirmed"
    with (base/"timeout-stop.yaml").open("xb") as proof:
        proof.write(result.stdout)
    return "controller stopped"


def supervise(command, base, game, package, timeout, *, grace=5, active_grace=280):
    if not 0 < timeout <= 86400:
        raise ValueError("Worker timeout must be positive and at most one day")
    started = time.monotonic()
    worker = subprocess.Popen(command)
    try:
        return worker.wait(timeout=max(0, timeout - (time.monotonic()-started)))
    except subprocess.TimeoutExpired:
        pass

    try:
        stage = (base/"worker-stage.txt").read_text(encoding="utf8").strip()
    except (OSError, UnicodeError):
        stage = "startup"
    report = dict(scenario=game, passed=False, restored=False, timedOut=True, stage=stage,
                  timeoutSeconds=timeout, failure=f"Worker deadline exceeded during {stage}")
    try:
        (base/"cancel-worker").touch()
    except OSError as exc:
        report["cancelError"] = str(exc)
    # Allow a bounded controller launch (155 s), desktop reset (10 s) and
    # controller stop (100 s) to unwind. Audits and startup own no game.
    wait = active_grace if (base/"worker-active").exists() else grace
    result = base/"result.json"
    try:
        worker.wait(timeout=wait)
        report["forcedWorkerExit"] = False
        if result.exists():
            prior = json.loads(result.read_bytes())
            report["restored"] = prior.get("restored") is True
            report["workerFailure"] = prior.get("failure")
    except subprocess.TimeoutExpired:
        report["forcedWorkerExit"] = True
        # Popen retains a process handle on Windows. Never kill by name or tree.
        try:
            worker.kill()
            worker.wait(timeout=5)
        except (OSError, subprocess.TimeoutExpired) as exc:
            report["terminationError"] = str(exc)
    except (OSError, ValueError, AttributeError) as exc:
        report["resultError"] = str(exc)
    if worker.poll() is not None and not report["restored"] and (base/"worker-active").exists():
        try:
            report["recovery"] = recover(base, game, package)
        except Exception as exc:
            report["recoveryError"] = str(exc)[:400]
    report["elapsedMs"] = round((time.monotonic()-started)*1000)
    # Keep any late worker receipt separate from the authoritative timeout.
    (base/"timeout.json").write_text(json.dumps(report), encoding="utf8")
    return 124


if __name__ == "__main__":
    seconds, game, base, package, *rest = sys.argv[1:]
    worker = Path(__file__).with_name("run_smoke.py")
    raise SystemExit(supervise([sys.executable, worker, game, base, package, *rest],
                               Path(base), game, Path(package), int(seconds)))
