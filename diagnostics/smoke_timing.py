"""Stationary timing data quality and budget observations for one smoke checkpoint."""
import argparse
import json
from pathlib import Path
import yaml

if __package__:
    from .measure_eye_gpu import summarize
    from .verify_simulated_gameplay import stationary_window
    from .verify_simulated_launches import require
else:
    from measure_eye_gpu import summarize
    from verify_simulated_gameplay import stationary_window
    from verify_simulated_launches import require


def measure(folder, pid, checkpoint):
    window = stationary_window(folder/f"timing-{checkpoint}.json", pid, set(), True)
    history = window["history"]
    client = history["client_90hz"]
    label = "fullBefore" if checkpoint == "camp" else (
        "unpause" if (folder/"unpause.frame").exists() else "walk")
    frame = int((folder/f"{label}.frame").read_text())
    capture = json.loads((folder/"UnityVR-evidence"/f"capture-{frame}.json").read_bytes())
    eye = summarize((folder/f"eye-timing-{checkpoint}.txt").read_text().splitlines(),
                    (folder/"pair-wall.txt").read_text(encoding="utf8").splitlines())
    require(capture["frame"] == frame and eye["generation"] == capture["generation"]
            and eye["first_frame"] > capture["vrFrameId"], "Timing does not follow the gameplay checkpoint")
    wall = eye["main_thread"]["median_ms"]
    return dict(checkpoint=checkpoint, afterCapture=label, afterFrame=frame,
                valid=window["passed"], latestValid=window["latest_passed"],
                historyValid=history["passed"], eyeSamples=eye["samples"],
                skippedSlots=eye["skipped_slots"], eyeOverBudget=eye["over_90hz_budget"],
                clientWithinBudget=client["within_budget"], clientOverBudget=client["over_budget"],
                missingFrames=history["missing_frames"], zeroIntervals=history["zero_intervals"],
                zeroGpu=history["zero_gpu"], clientP95Ms=client["p95_ms"],
                clientMedianMs=history["medians_ms"]["m_flClientFrameIntervalMs"],
                requestToAckMedianMs=eye["main_thread"]["median_request_to_ack_ms"],
                tickToSubmitMedianMs=eye["main_thread"]["median_tick_to_submit_ms"],
                tickToSubmitOverBudget=eye["main_thread"]["tick_to_submit_over_90hz_budget"],
                overlayMedianMs=eye["main_thread"].get("overlay_median_ms"),
                poseToTickMedianMs=wall["poseToTickMs"], eyesWallMedianMs=wall["eyesMs"],
                ackMedianMs=wall["ackMs"],
                prepareMedianMs=wall["prepareMs"], restoreMedianMs=wall["restoreMs"],
                sceneGpuMedianMs=eye["scene_median_ms"], uiGpuMedianMs=eye["ui_median_ms"],
                eyesGpuMedianMs=eye["combined_median_ms"])


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("session", type=Path)
    args = parser.parse_args()
    record = yaml.safe_load((args.session/"session.yaml").read_bytes())
    checkpoint = "camp" if record["profile_game_id"] == "steam:753640" else "walk"
    report = measure(args.session, int(record["process_id"]), checkpoint)
    print(json.dumps(report))
    raise SystemExit(0 if report["valid"] else 1)
