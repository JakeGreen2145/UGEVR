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

        public FrameTimeSummary(
            int sampleCount,
            long totalSamples,
            double avgMs,
            double p50Ms,
            double p95Ms,
            double p99Ms,
            double fps)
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

        readonly double[] samples;
        readonly double[] scratch;
        readonly double ticksToMs;
        readonly long reportIntervalTicks;

        int writeIndex;
        int count;
        long totalSamples;
        long lastTick;
        long lastReportTick;

        public FrameTimeTracker(
            int capacity = DefaultCapacity,
            double reportIntervalSeconds = DefaultReportIntervalSeconds,
            long tickFrequency = 0)
        {
            if (capacity <= 0) throw new ArgumentOutOfRangeException("capacity");
            long frequency = tickFrequency > 0 ? tickFrequency : Stopwatch.Frequency;
            if (frequency <= 0) throw new ArgumentOutOfRangeException("tickFrequency");
            samples = new double[capacity];
            scratch = new double[capacity];
            ticksToMs = 1000.0 / frequency;
            reportIntervalTicks = reportIntervalSeconds > 0.0
                ? (long)(reportIntervalSeconds * frequency)
                : 0L;
        }

        public int Capacity { get { return samples.Length; } }
        public int SampleCount { get { return count; } }
        public long TotalSamples { get { return totalSamples; } }

        // Zero-allocation per-frame hot path.
        public bool RecordTimestamp(long nowTicks)
        {
            if (lastTick == 0L)
            {
                lastTick = nowTicks;
                lastReportTick = nowTicks;
                return false;
            }
            long deltaTicks = nowTicks - lastTick;
            lastTick = nowTicks;
            if (deltaTicks > 0L)
            {
                RecordSampleInternal(deltaTicks * ticksToMs);
            }
            return reportIntervalTicks > 0L &&
                count > 0 &&
                (nowTicks - lastReportTick) >= reportIntervalTicks;
        }

        public void RecordFrameDeltaMs(double deltaMs)
        {
            if (Double.IsNaN(deltaMs) || Double.IsInfinity(deltaMs) || deltaMs <= 0.0)
                return;
            RecordSampleInternal(deltaMs);
        }

        public void ResetClock()
        {
            lastTick = 0L;
        }

        void RecordSampleInternal(double deltaMs)
        {
            samples[writeIndex] = deltaMs;
            int next = writeIndex + 1;
            writeIndex = next == samples.Length ? 0 : next;
            if (count < samples.Length) count++;
            totalSamples++;
        }

        public bool TryComputeSummary(out FrameTimeSummary summary, long nowTicks = 0L)
        {
            if (count == 0)
            {
                summary = default(FrameTimeSummary);
                return false;
            }

            Array.Copy(samples, 0, scratch, 0, count);
            Array.Sort(scratch, 0, count);

            double sum = 0.0;
            for (int i = 0; i < count; i++)
                sum += scratch[i];

            double avgMs = sum / count;
            double fps = avgMs > 0.0 ? 1000.0 / avgMs : 0.0;
            double p50Ms = Percentile(scratch, count, 0.50);
            double p95Ms = Percentile(scratch, count, 0.95);
            double p99Ms = Percentile(scratch, count, 0.99);

            if (nowTicks > 0L) lastReportTick = nowTicks;

            summary = new FrameTimeSummary(count, totalSamples, avgMs, p50Ms, p95Ms, p99Ms, fps);
            return true;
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
                " p99_ms=" + FormatDecimal(summary.P99Ms);
        }

        public static string FormatJson(FrameTimeSummary summary)
        {
            return "{\"avg_ms\":" + FormatDecimal(summary.AvgMs) +
                ",\"fps\":" + FormatDecimal(summary.Fps) +
                ",\"p50_ms\":" + FormatDecimal(summary.P50Ms) +
                ",\"p95_ms\":" + FormatDecimal(summary.P95Ms) +
                ",\"p99_ms\":" + FormatDecimal(summary.P99Ms) +
                ",\"sample_count\":" + summary.SampleCount.ToString(CultureInfo.InvariantCulture) +
                ",\"total_samples\":" + summary.TotalSamples.ToString(CultureInfo.InvariantCulture) + "}";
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
                    Interlocked.Exchange(ref pendingAsyncWrites, 0);
                    return false;
                }
                return true;
            }
            catch
            {
                Interlocked.Exchange(ref pendingAsyncWrites, 0);
                return false;
            }
        }

        static void RunAsyncWrite(object state)
        {
            try
            {
                var work = (AsyncWriteWork)state;
                TryWriteIfGeneration(work.Path, work.Summary, work.Generation);
            }
            finally
            {
                Interlocked.Exchange(ref pendingAsyncWrites, 0);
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
            string staging = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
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
                try { if (File.Exists(staging)) File.Delete(staging); } catch { }
            }
        }

        static string FormatDecimal(double value)
        {
            return value.ToString("F2", CultureInfo.InvariantCulture);
        }
    }
}
