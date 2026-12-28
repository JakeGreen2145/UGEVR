using System;
using System.IO;
using Ugevr;

static class Program
{
    static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("Assertion failed: " + message);
    }

    static void AssertNear(double actual, double expected, double tolerance, string name)
    {
        if (Math.Abs(actual - expected) > tolerance)
            throw new InvalidOperationException(
                name + " expected " + expected + " +/- " + tolerance + ", got " + actual);
    }

    static int Main()
    {
        // 1. Empty tracker returns false.
        var empty = new FrameTimeTracker(capacity: 8, reportIntervalSeconds: 1.0, tickFrequency: 1000);
        FrameTimeSummary s;
        Assert(!empty.TryComputeSummary(out s), "Empty tracker should not produce summary");

        // 2. Deterministic deltas + percentiles + ring buffer wrap-around.
        var tracker = new FrameTimeTracker(capacity: 100, reportIntervalSeconds: 5.0, tickFrequency: 1000);
        // Prime with 20 stale samples that will be overwritten when 100 new samples arrive.
        for (int i = 0; i < 20; i++) tracker.RecordFrameDeltaMs(50.0);
        for (int i = 1; i <= 100; i++) tracker.RecordFrameDeltaMs((double)i);

        Assert(tracker.SampleCount == 100, "SampleCount should be capped at capacity");
        Assert(tracker.TotalSamples == 120, "TotalSamples should track cumulative count");
        Assert(tracker.TryComputeSummary(out s), "Summary should compute");
        Assert(s.SampleCount == 100, "Summary SampleCount");
        Assert(s.TotalSamples == 120, "Summary TotalSamples");
        AssertNear(s.AvgMs, 50.5, 1e-6, "AvgMs");
        AssertNear(s.P50Ms, 50.5, 1e-6, "P50Ms");
        AssertNear(s.P95Ms, 95.05, 1e-6, "P95Ms");
        AssertNear(s.P99Ms, 99.01, 1e-6, "P99Ms");
        AssertNear(s.Fps, 1000.0 / 50.5, 1e-6, "Fps");

        string logLine = FrameTimeTracker.FormatLogLine(s);
        Assert(logLine.StartsWith("FRAME_TIME_BASELINE "), "Log prefix: " + logLine);
        Assert(logLine.Contains("sample_count=100 "), "Log sample_count: " + logLine);
        Assert(logLine.Contains("total_samples=120 "), "Log total_samples: " + logLine);
        Assert(logLine.Contains("avg_ms=50.50 "), "Log avg_ms: " + logLine);
        Assert(logLine.Contains("p50_ms=50.50 "), "Log p50_ms: " + logLine);
        Assert(logLine.Contains("p95_ms=95.05 "), "Log p95_ms: " + logLine);
        Assert(logLine.Contains("p99_ms=99.01"), "Log p99_ms: " + logLine);

        // 3. Periodic trigger and zero per-frame GC allocations.
        const long freq = 10_000_000L; // 10 MHz (100ns ticks)
        var hot = new FrameTimeTracker(capacity: 256, reportIntervalSeconds: 5.0, tickFrequency: freq);
        long t = 1_000_000L;
        // Warm up JIT
        hot.RecordTimestamp(t);
        t += freq / 100; // 10 ms
        hot.RecordTimestamp(t);

        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        int triggers = 0;
        for (int i = 0; i < 1000; i++)
        {
            t += freq / 100; // 10 ms per frame -> 10 seconds total
            if (hot.RecordTimestamp(t))
            {
                triggers++;
                FrameTimeSummary periodic;
                hot.TryComputeSummary(out periodic, t);
            }
        }
        long allocAfter = GC.GetAllocatedBytesForCurrentThread();
        Assert(allocAfter == allocBefore, "Expected 0 bytes allocated in hot path, got " + (allocAfter - allocBefore));
        Assert(triggers == 2, "Expected 2 periodic triggers over 10s at 5s interval, got " + triggers);

        // 4. Atomic JSON write.
        string tmpDir = Path.Combine(Path.GetTempPath(), "ugevr-ft-test-" + Guid.NewGuid().ToString("N"));
        string jsonPath = Path.Combine(tmpDir, "frame-time-baseline.json");
        try
        {
            Assert(FrameTimeTracker.TryWriteJson(jsonPath, s), "TryWriteJson should succeed");
            string content = File.ReadAllText(jsonPath);
            Assert(content.Contains("\"avg_ms\":50.50"), "JSON avg_ms: " + content);
            Assert(content.Contains("\"p99_ms\":99.01"), "JSON p99_ms: " + content);
            Assert(content.Contains("\"sample_count\":100"), "JSON sample_count: " + content);

            // 5. Async queued JSON write offloads periodic I/O from the main thread and drains cleanly on shutdown.
            string asyncPath = Path.Combine(tmpDir, "frame-time-async.json");
            Assert(FrameTimeTracker.QueueWriteJson(asyncPath, s), "QueueWriteJson should enqueue");
            Assert(FrameTimeTracker.DrainAsyncWrites(5000), "DrainAsyncWrites should wait for queued write completion");
            Assert(File.Exists(asyncPath), "Queued async JSON file should be written");
            string asyncContent = File.ReadAllText(asyncPath);
            Assert(asyncContent.Contains("\"avg_ms\":50.50"), "Async JSON avg_ms: " + asyncContent);
            Assert(FrameTimeTracker.DrainAsyncWrites(0), "DrainAsyncWrites returns true immediately when idle");

            // 6. Regression test: a stale queued periodic write cannot overwrite a newer synchronous final write.
            string racePath = Path.Combine(tmpDir, "frame-time-race.json");
            var staleSummary = new FrameTimeSummary(60, 60, 16.67, 16.50, 18.00, 19.50, 60.0);
            var finalSummary = new FrameTimeSummary(300, 1200, 8.33, 8.30, 9.10, 10.20, 120.0);
            long staleGen = FrameTimeTracker.NextWriteGeneration();
            Assert(FrameTimeTracker.TryWriteJson(racePath, finalSummary), "Final sync write should succeed");
            Assert(!FrameTimeTracker.TryWriteIfGeneration(racePath, staleSummary, staleGen),
                "Stale queued write must be suppressed after final sync write");
            string raceContent = File.ReadAllText(racePath);
            Assert(raceContent.Contains("\"fps\":120.00"), "Final summary must be preserved: " + raceContent);
            Assert(!raceContent.Contains("\"fps\":60.00"), "Stale summary must not overwrite final: " + raceContent);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }

        Console.WriteLine("FrameTimeTracker tests passed (0 B hot-path allocations).");
        return 0;
    }
}
