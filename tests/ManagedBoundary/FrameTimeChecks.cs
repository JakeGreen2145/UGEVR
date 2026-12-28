using System;
using System.Text.Json;
using Ugevr;

internal static class FrameTimeChecks
{
    public static void Run(Action<bool,string> assert)
    {
        var tracker = new FrameTimeTracker(10, 0.1, 1000);
        for (int tick = 0; tick <= 100; tick += 10)
        {
            assert(tracker.RecordTimestamp(tick) == (tick == 100), "Unity owns report schedule");
            if (tick % 20 == 0) tracker.RecordVrPairTimestamp(tick);
        }
        assert(tracker.TryComputeSummary(out var summary, 100), "Dual summary available");
        var log = FrameTimeTracker.FormatLogLine(summary);
        assert(log == "FRAME_TIME_BASELINE sample_count=10 total_samples=10 fps=100.00 avg_ms=10.00 " +
            "p50_ms=10.00 p95_ms=10.00 p99_ms=10.00 vr_pairs_fps=50.00 vr_pair_avg_ms=20.00 " +
            "vr_pair_p50_ms=20.00 vr_pair_p95_ms=20.00 vr_pair_samples=5", log);
        using var json = JsonDocument.Parse(FrameTimeTracker.FormatJson(summary));
        double Value(string key) => json.RootElement.GetProperty(key).GetDouble();
        assert(Value("fps") == 100 && Value("avg_ms") == 10 && Value("sample_count") == 10 &&
            Value("total_samples") == 10 && Value("p50_ms") == 10 && Value("p95_ms") == 10 &&
            Value("p99_ms") == 10, "Preserve Unity metrics");
        assert(Value("vr_pairs_fps") == 50 && Value("vr_pair_samples") == 5 &&
            Value("vr_pair_avg_ms") == 20 && Value("vr_pair_p50_ms") == 20 &&
            Value("vr_pair_p95_ms") == 20, "Measure pair intervals independently");
        tracker.ResetClock();
        tracker.RecordVrPairTimestamp(10000);
        tracker.RecordVrPairTimestamp(10000);
        assert(tracker.TryComputeSummary(out summary) && summary.VrPairSamples == 5,
            "Ignore clock reset gap and duplicate timestamps");
        for (int i = 1; i <= 10; i++) tracker.RecordVrPairTimestamp(10000 + i * 40);
        assert(tracker.TryComputeSummary(out summary) && summary.VrPairSamples == 10 &&
            summary.VrPairsFps == 25 && summary.Fps == 100, "Pair ring wraps independently");
        var single = new FrameTimeTracker();
        single.RecordFrameDeltaMs(10);
        single.RecordVrPairTimestamp(1);
        assert(single.TryComputeSummary(out summary) && summary.VrPairSamples == 0 &&
            summary.VrPairsFps == 0, "One pair cannot establish cadence");

        // Pausing VR and resetting only the pair clock must not inject the pause duration
        // into VR cadence while keeping Unity frame timing continuous.
        var paused = new FrameTimeTracker(10, 0.1, 1000);
        for (int t = 0; t <= 40; t += 10)
        {
            paused.RecordTimestamp(t);
            paused.RecordVrPairTimestamp(t);
        }
        paused.ResetVrPairClock();
        // Unity keeps ticking every 10 ms during a 50 ms VR pause (no VR pairs).
        for (int t = 50; t <= 90; t += 10) paused.RecordTimestamp(t);
        // VR resumes at t=100, then t=110.
        paused.RecordTimestamp(100);
        paused.RecordVrPairTimestamp(100);
        paused.RecordTimestamp(110);
        paused.RecordVrPairTimestamp(110);
        assert(paused.TryComputeSummary(out summary) && summary.SampleCount == 10 &&
            summary.Fps == 100 && summary.VrPairSamples == 5 && summary.VrPairsFps == 100 &&
            summary.VrPairAvgMs == 10, "ResetVrPairClock drops VR pause gap while preserving Unity continuity");
    }
}
