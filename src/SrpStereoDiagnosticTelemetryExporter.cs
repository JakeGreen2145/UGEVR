using System;
using System.Globalization;
using System.Text;

namespace Ugevr
{
    [Flags]
    public enum SrpTelemetryTransitionReason
    {
        None = 0,
        InitialSnapshot = 1 << 0,
        PipelineChanged = 1 << 1,
        ActiveStateChanged = 1 << 2,
        FaultStateChanged = 1 << 3,
        ParityFailureIncreased = 1 << 4,
        MsaaHdrMismatchIncreased = 1 << 5,
        RollbackOrOverflowIncreased = 1 << 6,
        ExplicitFlush = 1 << 7
    }

    public readonly struct SrpTelemetryExporterConfig
    {
        public const string EnvEnableTelemetry = "UGEVR_SRP_TELEMETRY";
        public const int DefaultRingCapacity = 64;
        public const int MaxRingCapacity = 1024;

        public readonly bool Enabled;
        public readonly int RingCapacity;

        public SrpTelemetryExporterConfig(bool enabled, int ringCapacity = DefaultRingCapacity)
        {
            Enabled = enabled;
            if (ringCapacity < 1) ringCapacity = 1;
            else if (ringCapacity > MaxRingCapacity) ringCapacity = MaxRingCapacity;
            RingCapacity = ringCapacity;
        }

        public static SrpTelemetryExporterConfig Disabled => new SrpTelemetryExporterConfig(false, DefaultRingCapacity);

        public static SrpTelemetryExporterConfig Resolve(
            bool configEnabled = false,
            Func<string, string> getEnv = null,
            int ringCapacity = DefaultRingCapacity)
        {
            Func<string, string> env = getEnv ?? Environment.GetEnvironmentVariable;
            bool enabled = ParseEnvOverride(env(EnvEnableTelemetry), configEnabled);
            return new SrpTelemetryExporterConfig(enabled, ringCapacity);
        }

        static bool ParseEnvOverride(string raw, bool fallback)
        {
            if (string.IsNullOrEmpty(raw)) return fallback;
            string trimmed = raw.Trim();
            if (trimmed == "1" ||
                string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "yes", StringComparison.OrdinalIgnoreCase))
                return true;
            if (trimmed == "0" ||
                string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "no", StringComparison.OrdinalIgnoreCase))
                return false;
            return fallback;
        }
    }

    public readonly struct SrpTelemetryRingEntry
    {
        public readonly long Sequence;
        public readonly SrpTelemetryTransitionReason Reason;
        public readonly SrpCoordinatorDiagnostics Snapshot;

        public SrpTelemetryRingEntry(
            long sequence,
            SrpTelemetryTransitionReason reason,
            SrpCoordinatorDiagnostics snapshot)
        {
            Sequence = sequence;
            Reason = reason;
            Snapshot = snapshot;
        }
    }

    public readonly struct SrpTelemetryExporterStats
    {
        public readonly bool Enabled;
        public readonly bool Disposed;
        public readonly int RingCapacity;
        public readonly int RingCount;
        public readonly long TotalRecorded;
        public readonly long TotalEmitted;
        public readonly long RingOverwrites;
        public readonly long SinkExceptions;

        public SrpTelemetryExporterStats(
            bool enabled,
            bool disposed,
            int ringCapacity,
            int ringCount,
            long totalRecorded,
            long totalEmitted,
            long ringOverwrites,
            long sinkExceptions)
        {
            Enabled = enabled;
            Disposed = disposed;
            RingCapacity = ringCapacity;
            RingCount = ringCount;
            TotalRecorded = totalRecorded;
            TotalEmitted = totalEmitted;
            RingOverwrites = ringOverwrites;
            SinkExceptions = sinkExceptions;
        }
    }

    // Opt-in, zero-alloc-steady-state telemetry exporter that buffers SrpCoordinatorDiagnostics
    // snapshots into a bounded fixed-capacity ring buffer and emits compact structured lines
    // ONLY on meaningful state transitions or explicit Flush() calls.
    // Unchanged steady-state frames allocate 0 B. Sink exceptions are isolated and recorded
    // without corrupting ring or host state.
    public sealed class SrpStereoDiagnosticTelemetryExporter : IDisposable
    {
        readonly SrpTelemetryExporterConfig config;
        readonly Action<string> sink;
        readonly SrpTelemetryRingEntry[] ring;

        SrpCoordinatorDiagnostics baseline;
        bool hasBaseline;
        bool disposed;
        bool emitting;
        int writeIndex;
        int count;
        long totalRecorded;
        long totalEmitted;
        long ringOverwrites;
        long sinkExceptions;

        public SrpTelemetryExporterConfig Config => config;
        public bool Enabled => config.Enabled && !disposed;
        public bool Disposed => disposed;
        public int RingCapacity => ring != null ? ring.Length : 0;
        public int RingCount => count;
        public Exception LastSinkException { get; private set; }

        public static SrpStereoDiagnosticTelemetryExporter CreateForUnity(
            SrpTelemetryExporterConfig config,
            Action<string> sink)
        {
            if (!config.Enabled) return null;
            return new SrpStereoDiagnosticTelemetryExporter(config, sink);
        }

        public SrpStereoDiagnosticTelemetryExporter(
            SrpTelemetryExporterConfig config,
            Action<string> sink = null)
        {
            this.config = config;
            this.sink = sink;
            ring = config.Enabled ? new SrpTelemetryRingEntry[config.RingCapacity] : null;
        }

        public SrpTelemetryExporterStats ReadStats()
        {
            return new SrpTelemetryExporterStats(
                config.Enabled,
                disposed,
                RingCapacity,
                count,
                totalRecorded,
                totalEmitted,
                ringOverwrites,
                sinkExceptions);
        }

        // Observes a diagnostics snapshot. Returns None with 0 B heap allocations when
        // disabled, disposed, or no meaningful state transition occurred since the last baseline.
        public SrpTelemetryTransitionReason Record(SrpCoordinatorDiagnostics snapshot)
        {
            if (!config.Enabled || disposed || emitting || ring == null)
                return SrpTelemetryTransitionReason.None;

            SrpTelemetryTransitionReason reason = ComputeTransitionReason(ref snapshot);
            if (reason == SrpTelemetryTransitionReason.None)
                return SrpTelemetryTransitionReason.None;

            baseline = snapshot;
            hasBaseline = true;
            AppendAndEmit(reason, ref snapshot);
            return reason;
        }

        // Explicitly flushes the last observed baseline snapshot to the ring and sink.
        public bool Flush()
        {
            if (!config.Enabled || disposed || emitting || ring == null || !hasBaseline)
                return false;

            AppendAndEmit(SrpTelemetryTransitionReason.ExplicitFlush, ref baseline);
            return true;
        }

        // Reads a buffered entry by index from oldest (0) to newest (RingCount - 1) without allocating.
        public bool TryReadRingEntry(int indexFromOldest, out SrpTelemetryRingEntry entry)
        {
            if (disposed || ring == null || indexFromOldest < 0 || indexFromOldest >= count)
            {
                entry = default(SrpTelemetryRingEntry);
                return false;
            }
            int oldestIndex = count < ring.Length ? 0 : writeIndex;
            int slot = (oldestIndex + indexFromOldest) % ring.Length;
            entry = ring[slot];
            return true;
        }

        public void Reset()
        {
            if (disposed) return;
            if (ring != null)
            {
                Array.Clear(ring, 0, ring.Length);
            }
            baseline = default(SrpCoordinatorDiagnostics);
            hasBaseline = false;
            writeIndex = 0;
            count = 0;
            totalRecorded = 0;
            totalEmitted = 0;
            ringOverwrites = 0;
            sinkExceptions = 0;
            LastSinkException = null;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            if (ring != null)
            {
                Array.Clear(ring, 0, ring.Length);
            }
            baseline = default(SrpCoordinatorDiagnostics);
            hasBaseline = false;
            writeIndex = 0;
            count = 0;
        }

        SrpTelemetryTransitionReason ComputeTransitionReason(ref SrpCoordinatorDiagnostics s)
        {
            if (!hasBaseline)
                return SrpTelemetryTransitionReason.InitialSnapshot;

            SrpTelemetryTransitionReason reason = SrpTelemetryTransitionReason.None;

            if (s.PipelineKind != baseline.PipelineKind || s.PipelineChangeCount != baseline.PipelineChangeCount)
                reason |= SrpTelemetryTransitionReason.PipelineChanged;

            if (s.Active != baseline.Active)
                reason |= SrpTelemetryTransitionReason.ActiveStateChanged;

            if (s.Faulted != baseline.Faulted || s.FaultCount > baseline.FaultCount)
                reason |= SrpTelemetryTransitionReason.FaultStateChanged;

            if (s.EyeTargetParityFailures > baseline.EyeTargetParityFailures ||
                s.LastEyeTargetParityStatus != baseline.LastEyeTargetParityStatus)
                reason |= SrpTelemetryTransitionReason.ParityFailureIncreased;

            if (s.MsaaHdrMismatches > baseline.MsaaHdrMismatches ||
                s.LastMsaaHdrStatus != baseline.LastMsaaHdrStatus ||
                s.LastMsaaHdrFlags != baseline.LastMsaaHdrFlags)
                reason |= SrpTelemetryTransitionReason.MsaaHdrMismatchIncreased;

            if (s.RollbackCount > baseline.RollbackCount ||
                s.CameraStackOverflows > baseline.CameraStackOverflows ||
                s.DynamicResolutionRollbackFailures > baseline.DynamicResolutionRollbackFailures ||
                s.OverlayStereoRollbackFailures > baseline.OverlayStereoRollbackFailures)
                reason |= SrpTelemetryTransitionReason.RollbackOrOverflowIncreased;

            return reason;
        }

        void AppendAndEmit(SrpTelemetryTransitionReason reason, ref SrpCoordinatorDiagnostics snapshot)
        {
            long seq = ++totalRecorded;
            int slot = writeIndex;

            if (count == ring.Length)
                ++ringOverwrites;
            else
                ++count;

            ring[slot] = new SrpTelemetryRingEntry(seq, reason, snapshot);
            writeIndex = (slot + 1) % ring.Length;

            if (sink != null)
            {
                emitting = true;
                try
                {
                    sink(FormatEntry(ref ring[slot]));
                    ++totalEmitted;
                }
                catch (Exception ex)
                {
                    ++sinkExceptions;
                    LastSinkException = ex;
                }
                finally
                {
                    emitting = false;
                }
            }
        }

        public static string FormatEntry(SrpTelemetryRingEntry entry)
        {
            return FormatEntry(ref entry);
        }

        static string FormatEntry(ref SrpTelemetryRingEntry entry)
        {
            var sb = new StringBuilder(320);
            sb.Append("SRP_TELEMETRY seq=").Append(entry.Sequence.ToString(CultureInfo.InvariantCulture));
            sb.Append(" reason=").Append(entry.Reason);
            sb.Append(' ').Append(SrpCoordinatorDiagnostics.FormatLine(entry.Snapshot));
            return sb.ToString();
        }
    }
}
