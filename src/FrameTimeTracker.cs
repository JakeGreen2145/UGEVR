using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace Ugevr
{
    public struct FrameTimeSummary
    {
        public readonly int SampleCount;
        public readonly long TotalSamples;
        public readonly double AvgMs;
        public readonly double P50Ms;
        public readonly double P95Ms;
        public readonly double P99Ms;
        public readonly double Fps;

        public readonly int VrPairSamples;
        public readonly double VrPairsFps, VrPairAvgMs, VrPairP50Ms, VrPairP95Ms;

        internal FrameTimeSummary(FrameTimeSummary unity, FrameTimeSummary pairs)
        {
            this = unity;
            VrPairSamples = pairs.SampleCount;
            VrPairsFps = pairs.Fps;
            VrPairAvgMs = pairs.AvgMs;
            VrPairP50Ms = pairs.P50Ms;
            VrPairP95Ms = pairs.P95Ms;
        }

        public FrameTimeSummary(
            int sampleCount,
            long totalSamples,
            double avgMs,
            double p50Ms,
            double p95Ms,
            double p99Ms,
            double fps) : this()
        {
            SampleCount = sampleCount;
            TotalSamples = totalSamples;
            AvgMs = avgMs;
            P50Ms = p50Ms;
            P95Ms = p95Ms;
            P99Ms = p99Ms;
            Fps = fps;
        }
    }

    public sealed class FrameTimeTracker
    {
        public const string MetricsPathEnvironmentKey = "UGEVR_FRAME_TIME_METRICS_PATH";
        public const string DefaultMetricsFileName = "frame-time-baseline.json";
        public const int DefaultCapacity = 512;
        public const double DefaultReportIntervalSeconds = 5.0;

        static readonly Encoding Utf8NoBom = new UTF8Encoding(false);
        static readonly object WriteLock = new object();
        static long writeGeneration;
        static int pendingAsyncWrites;

        readonly IntervalWindow unity, pairs;
        readonly double[] scratch;
        readonly double ticksToMs;
        readonly long reportIntervalTicks;

        long lastReportTick;

        public FrameTimeTracker(
            int capacity = DefaultCapacity,
            double reportIntervalSeconds = DefaultReportIntervalSeconds,
            long tickFrequency = 0)
        {
            if (capacity <= 0) throw new ArgumentOutOfRangeException("capacity");
            long frequency = tickFrequency > 0 ? tickFrequency : Stopwatch.Frequency;
            if (frequency <= 0) throw new ArgumentOutOfRangeException("tickFrequency");
            unity = new IntervalWindow(capacity);
            pairs = new IntervalWindow(capacity);
            scratch = new double[capacity];
            ticksToMs = 1000.0 / frequency;
            reportIntervalTicks = reportIntervalSeconds > 0.0
                ? (long)(reportIntervalSeconds * frequency)
                : 0L;
        }

        public int Capacity { get { return scratch.Length; } }
        public int SampleCount { get { return unity.Count; } }
        public long TotalSamples { get { return unity.Total; } }

        // Only Unity ticks drive the report schedule. Both streams are sampled
        // on the main thread and share sort scratch only at report time.
        public bool RecordTimestamp(long nowTicks)
        {
            if (!unity.HasTick) lastReportTick = nowTicks;
            unity.Record(nowTicks, ticksToMs);
            return reportIntervalTicks > 0L && unity.Count > 0 &&
                (nowTicks - lastReportTick) >= reportIntervalTicks;
        }

        public void RecordVrPairTimestamp(long nowTicks)
        {
            RecordCompletedPairMs(nowTicks);
        }

        // The first completion after a clock reset establishes an anchor only.
        internal float RecordCompletedPairMs(long nowTicks)
        {
            return (float)pairs.Record(nowTicks, ticksToMs);
        }

        public void RecordFrameDeltaMs(double deltaMs)
        {
            if (Double.IsNaN(deltaMs) || Double.IsInfinity(deltaMs) || deltaMs <= 0.0)
                return;
            unity.Add(deltaMs);
        }

        public void ResetClock()
        {
            unity.HasTick = pairs.HasTick = false;
        }

        public void ResetVrPairClock()
        {
            pairs.HasTick = false;
        }

        public bool TryComputeSummary(out FrameTimeSummary summary, long nowTicks = 0L)
        {
            summary = default(FrameTimeSummary);
            if (unity.Count == 0) return false;
            summary = new FrameTimeSummary(unity.Summarize(scratch), pairs.Summarize(scratch));
            if (nowTicks > 0L) lastReportTick = nowTicks;
            return true;
        }

        sealed class IntervalWindow
        {
            readonly double[] samples;
            int writeIndex;
            long lastTick;
            public bool HasTick;
            public int Count;
            public long Total;

            public IntervalWindow(int capacity) { samples = new double[capacity]; }

            public double Record(long tick, double ticksToMs)
            {
                double elapsed = HasTick && tick > lastTick ? (tick - lastTick) * ticksToMs : 0;
                if (elapsed > 0) Add(elapsed);
                lastTick = tick;
                HasTick = true;
                return elapsed;
            }

            public void Add(double deltaMs)
            {
                samples[writeIndex++] = deltaMs;
                if (writeIndex == samples.Length) writeIndex = 0;
                if (Count < samples.Length) Count++;
                Total++;
            }

            public FrameTimeSummary Summarize(double[] scratch)
            {
                if (Count == 0) return default(FrameTimeSummary);
                Array.Copy(samples, scratch, Count);
                Array.Sort(scratch, 0, Count);
                double sum = 0.0;
                for (int i = 0; i < Count; i++) sum += scratch[i];
                double avg = sum / Count;
                return new FrameTimeSummary(Count, Total, avg, Percentile(scratch, Count, 0.50),
                    Percentile(scratch, Count, 0.95), Percentile(scratch, Count, 0.99), 1000.0 / avg);
            }
        }

        static double Percentile(double[] sorted, int length, double fraction)
        {
            if (length <= 1) return sorted[0];
            double position = fraction * (length - 1);
            int lower = (int)position;
            int upper = lower + 1;
            if (upper >= length) return sorted[length - 1];
            double weight = position - lower;
            return sorted[lower] + (sorted[upper] - sorted[lower]) * weight;
        }

        public static string FormatLogLine(FrameTimeSummary summary)
        {
            return "FRAME_TIME_BASELINE sample_count=" + summary.SampleCount.ToString(CultureInfo.InvariantCulture) +
                " total_samples=" + summary.TotalSamples.ToString(CultureInfo.InvariantCulture) +
                " fps=" + FormatDecimal(summary.Fps) +
                " avg_ms=" + FormatDecimal(summary.AvgMs) +
                " p50_ms=" + FormatDecimal(summary.P50Ms) +
                " p95_ms=" + FormatDecimal(summary.P95Ms) +
                " p99_ms=" + FormatDecimal(summary.P99Ms) +
                " vr_pairs_fps=" + FormatDecimal(summary.VrPairsFps) +
                " vr_pair_avg_ms=" + FormatDecimal(summary.VrPairAvgMs) +
                " vr_pair_p50_ms=" + FormatDecimal(summary.VrPairP50Ms) +
                " vr_pair_p95_ms=" + FormatDecimal(summary.VrPairP95Ms) +
                " vr_pair_samples=" + summary.VrPairSamples.ToString(CultureInfo.InvariantCulture);
        }

        public static string FormatJson(FrameTimeSummary summary)
        {
            return "{\"avg_ms\":" + FormatDecimal(summary.AvgMs) +
                ",\"fps\":" + FormatDecimal(summary.Fps) +
                ",\"p50_ms\":" + FormatDecimal(summary.P50Ms) +
                ",\"p95_ms\":" + FormatDecimal(summary.P95Ms) +
                ",\"p99_ms\":" + FormatDecimal(summary.P99Ms) +
                ",\"sample_count\":" + summary.SampleCount.ToString(CultureInfo.InvariantCulture) +
                ",\"total_samples\":" + summary.TotalSamples.ToString(CultureInfo.InvariantCulture) +
                ",\"vr_pairs_fps\":" + FormatDecimal(summary.VrPairsFps) +
                ",\"vr_pair_avg_ms\":" + FormatDecimal(summary.VrPairAvgMs) +
                ",\"vr_pair_p50_ms\":" + FormatDecimal(summary.VrPairP50Ms) +
                ",\"vr_pair_p95_ms\":" + FormatDecimal(summary.VrPairP95Ms) +
                ",\"vr_pair_samples\":" + summary.VrPairSamples.ToString(CultureInfo.InvariantCulture) + "}";
        }

        sealed class AsyncWriteWork
        {
            public readonly string Path;
            public readonly FrameTimeSummary Summary;
            public readonly long Generation;
            public AsyncWriteWork(string path, FrameTimeSummary summary, long generation)
            {
                Path = path;
                Summary = summary;
                Generation = generation;
            }
        }

        internal static long NextWriteGeneration()
        {
            lock (WriteLock) return ++writeGeneration;
        }

        internal static bool TryWriteIfGeneration(string path, FrameTimeSummary summary, long generation)
        {
            lock (WriteLock)
            {
                if (generation != writeGeneration) return false;
                return WriteJsonCore(path, summary);
            }
        }

        // Offloads periodic metrics export from the Unity main thread to avoid
        // synchronous NTFS/AV file-creation stalls (p99 frame-time spikes).
        public static bool QueueWriteJson(string path, FrameTimeSummary summary)
        {
            if (String.IsNullOrEmpty(path)) return false;
            if (Interlocked.CompareExchange(ref pendingAsyncWrites, 1, 0) != 0) return false;
            try
            {
                long gen = NextWriteGeneration();
                if (!ThreadPool.QueueUserWorkItem(RunAsyncWrite, new AsyncWriteWork(path, summary, gen)))
                {
                    ClearPendingAsyncWrite();
                    return false;
                }
                return true;
            }
            catch
            {
                ClearPendingAsyncWrite();
                return false;
            }
        }

        static void ClearPendingAsyncWrite()
        {
            lock (WriteLock)
            {
                Interlocked.Exchange(ref pendingAsyncWrites, 0);
                Monitor.PulseAll(WriteLock);
            }
        }

        static void RunAsyncWrite(object state)
        {
            try
            {
                var work = state as AsyncWriteWork;
                if (work != null) TryWriteIfGeneration(work.Path, work.Summary, work.Generation);
            }
            catch (ThreadAbortException)
            {
#if !NETCOREAPP
                try { Thread.ResetAbort(); } catch { }
#endif
            }
            catch
            {
            }
            finally
            {
                ClearPendingAsyncWrite();
            }
        }

        public static bool DrainAsyncWrites(int timeoutMs)
        {
            long deadline = Stopwatch.GetTimestamp() + (long)Math.Max(0, timeoutMs) * Stopwatch.Frequency / 1000L;
            lock (WriteLock)
            {
                while (Interlocked.CompareExchange(ref pendingAsyncWrites, 0, 0) != 0)
                {
                    long remainingTicks = deadline - Stopwatch.GetTimestamp();
                    if (remainingTicks <= 0) return false;
                    int waitMs = (int)Math.Min(int.MaxValue, Math.Max(1L, remainingTicks * 1000L / Stopwatch.Frequency));
                    Monitor.Wait(WriteLock, waitMs);
                }
                return true;
            }
        }

        public static bool TryWriteJson(string path, FrameTimeSummary summary)
        {
            if (String.IsNullOrEmpty(path)) return false;
            lock (WriteLock)
            {
                ++writeGeneration;
                return WriteJsonCore(path, summary);
            }
        }

        static bool WriteJsonCore(string path, FrameTimeSummary summary)
        {
            if (String.IsNullOrEmpty(path)) return false;
            string staging = null;
            try
            {
                staging = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                string directory = Path.GetDirectoryName(path);
                if (!String.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                    Directory.CreateDirectory(directory);
                File.WriteAllText(staging, FormatJson(summary) + "\n", Utf8NoBom);
                if (File.Exists(path)) File.Delete(path);
                File.Move(staging, path);
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                try { if (staging != null && File.Exists(staging)) File.Delete(staging); } catch { }
            }
        }

        static string FormatDecimal(double value)
        {
            return value.ToString("F2", CultureInfo.InvariantCulture);
        }
    }
}
