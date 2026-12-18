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
    if checkpoint == "camp":
        label = "full" if (folder/"tracking-returned.yaml").exists() else "fullBefore"
    else:
        label = "unpause" if (folder/"unpause.frame").exists() else "walk"
    frame = int((folder/f"{label}.frame").read_text())
    capture = json.loads((folder/"UnityVR-evidence"/f"capture-{frame}.json").read_bytes())
    eye = summarize((folder/f"eye-timing-{checkpoint}.txt").read_text().splitlines(),
                    (folder/"pair-wall.txt").read_text(encoding="utf8").splitlines())
    require(capture["frame"] == frame and eye["generation"] == capture["generation"]
            and eye["first_frame"] > capture["vrFrameId"], "Timing does not follow the gameplay checkpoint")
    wall = eye["main_thread"]["median_ms"]
    total_gpu = history["total_render_gpu_90hz"]
    events = history["breakdown"].get("events")
    scheduling = None
    if events:
        scheduling = dict(samples=events["usable"], incomplete=len(events["incomplete_indices"]),
                          posesReadyBeforeCall=events["poses_ready_before_call"],
                          callToSecondSubmitMedianMs=events["median_call_to_second_submit_ms"],
                          callToSecondSubmitP95Ms=events["call_to_second_submit_p95_ms"],
                          callToSecondSubmitOverBudget=events["call_to_second_submit_over_budget"],
                          afterCallAndReadyP95Ms=events["after_both_p95_ms"],
                          afterCallAndReadyOverBudget=events["after_both_over_budget"],
                          submitMedianMs=events["median_submit_call_ms"],
                          submitMaxMs=events["max_submit_call_ms"])
    # Independent series, with no assumed alignment between Unity and SteamVR.
    p95s = (client["p95_ms"], total_gpu["p95_ms"], eye["combined_p95_ms"],
            eye["main_thread"]["tick_to_submit_p95_ms"])
    within = None
    if window["passed"] and not eye["skipped_slots"] and None not in p95s:
        within = max(p95s) <= client["budget_ms"]
    return dict(checkpoint=checkpoint, afterCapture=label, afterFrame=frame,
                budgetMs=client["budget_ms"], sampledP95WithinBudget=within,
                totalRenderGpuMedianMs=history["medians_ms"]["m_flTotalRenderGpuMs"],
                totalRenderGpuP95Ms=total_gpu["p95_ms"], totalRenderGpuOverBudget=total_gpu["over_budget"],
                eyesGpuP95Ms=eye["combined_p95_ms"], tickToSubmitP95Ms=eye["main_thread"]["tick_to_submit_p95_ms"],
                gpuSpan=eye.get("gpu_span"), scheduling=scheduling,
                historyFrames=history["revisited_frames"], framesWithDrops=history["with_drops"],
                framesWithoutPresents=history["no_presents"],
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
