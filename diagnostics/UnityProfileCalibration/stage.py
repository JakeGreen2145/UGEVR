"""Stage a fresh Unity project without launching an editor or player."""
import argparse
from pathlib import Path
import shutil
import subprocess

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
SOURCES = ("CameraLifetime", "CameraLifetime.Calibration", "RenderActivity", "CameraOffset",
           "TrackingMath", "PoseCommands", "InjectorSession", "SessionTimeline", "EngineCallbacks",
           "EyeTargetSize", "PoseCompletionBudget", "SpectatorSettings", "CameraMotionSettings")


def stage(project):
    project.mkdir()
    assets = project / "Assets"
    editor = assets / "Editor"
    editor.mkdir(parents=True)
    for name in SOURCES:
        shutil.copyfile(ROOT / "src" / f"{name}.cs", assets / f"{name}.cs")
    for name in ("CalibrationScenario.cs", "CalibrationPlayer.cs"):
        shutil.copyfile(HERE / name, assets / name)
    shutil.copyfile(HERE / "BuildCalibrationPlayer.cs", editor / "BuildCalibrationPlayer.cs")
    commit = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=ROOT, text=True)
    (project / "source-commit.txt").write_text(commit, encoding="utf-8")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("project", type=Path, help="new project directory in an existing disposable directory")
    stage(parser.parse_args().project.resolve())
