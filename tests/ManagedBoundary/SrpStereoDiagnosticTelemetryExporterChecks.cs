using System;
using System.Collections.Generic;
using Ugevr;

static class SrpStereoDiagnosticTelemetryExporterChecks
{
    static SrpCoordinatorDiagnostics MakeSnapshot(
        RenderPipelineKind kind = RenderPipelineKind.Universal,
        bool active = true,
        bool faulted = false,
        long pairs = 1,
        long rollbacks = 0,
        long faults = 0,
        int pipelineChanges = 0,
        long parityFailures = 0,
        SrpEyeTargetParityIssue parityStatus = SrpEyeTargetParityIssue.None,
        long msaaMismatches = 0,
        SrpMsaaHdrStatus msaaStatus = SrpMsaaHdrStatus.Ok,
        SrpMsaaHdrMismatchFlags msaaFlags = SrpMsaaHdrMismatchFlags.None)
    {
        return new SrpCoordinatorDiagnostics(
            kind, active, faulted,
            0, 0, 0, 0, 0, 0, 0, 0,
            pairs, 0, 0, 0, 0,
            rollbacks, faults, 0, pipelineChanges,
            eyeTargetParityFailures: parityFailures,
            lastEyeTargetParityStatus: parityStatus,
            msaaHdrMismatches: msaaMismatches,
            lastMsaaHdrStatus: msaaStatus,
            lastMsaaHdrFlags: msaaFlags);
    }

    public static void Run(Action<bool, string> check)
    {
        // 1. Opt-in config defaults to OFF; UGEVR_SRP_TELEMETRY=1 enables it
        var defaultCfg = SrpTelemetryExporterConfig.Resolve(false, _ => null);
        check(!defaultCfg.Enabled && defaultCfg.RingCapacity == SrpTelemetryExporterConfig.DefaultRingCapacity,
            "SrpTelemetryExporterConfig defaults to disabled");

        var envOnCfg = SrpTelemetryExporterConfig.Resolve(
            false,
            k => k == SrpTelemetryExporterConfig.EnvEnableTelemetry ? "1" : null,
            ringCapacity: 4);
        check(envOnCfg.Enabled && envOnCfg.RingCapacity == 4,
            "UGEVR_SRP_TELEMETRY=1 enables SrpTelemetryExporterConfig with custom RingCapacity");

        check(SrpStereoDiagnosticTelemetryExporter.CreateForUnity(defaultCfg, _ => { }) == null,
            "CreateForUnity returns null when disabled (zero cost)");

        // 2. Disabled exporter: 0 B across 1,000 calls and zero emissions
        int disabledSinkCalls = 0;
        using (var disabledExp = new SrpStereoDiagnosticTelemetryExporter(
            SrpTelemetryExporterConfig.Disabled, _ => ++disabledSinkCalls))
        {
            var snap = MakeSnapshot();
            long beforeDisabled = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; ++i)
            {
                if (disabledExp.Record(snap) != SrpTelemetryTransitionReason.None)
                    throw new InvalidOperationException("Disabled exporter must return None");
            }
            long afterDisabled = GC.GetAllocatedBytesForCurrentThread();
            check(afterDisabled == beforeDisabled && disabledSinkCalls == 0 && !disabledExp.Flush(),
                "Disabled telemetry exporter allocates 0 B across 1,000 calls and emits nothing");
        }

        // 3. Enabled exporter: emits on initial snapshot, then 0 B across 1,000 unchanged steady-state frames!
        var lines = new List<string>();
        using (var exp = new SrpStereoDiagnosticTelemetryExporter(envOnCfg, line => lines.Add(line)))
        {
            var s0 = MakeSnapshot(RenderPipelineKind.Universal, pairs: 1);
            var r0 = exp.Record(s0);
            check(r0 == SrpTelemetryTransitionReason.InitialSnapshot && lines.Count == 1 &&
                  lines[0].IndexOf("SRP_TELEMETRY seq=1 reason=InitialSnapshot", StringComparison.Ordinal) == 0,
                "Initial snapshot recorded and emitted cleanly");

            long beforeSteady = GC.GetAllocatedBytesForCurrentThread();
            for (int f = 2; f < 1002; ++f)
            {
                // Pairs counter advances each frame, but no meaningful state transition occurs
                var unchanged = MakeSnapshot(RenderPipelineKind.Universal, pairs: f);
                if (exp.Record(unchanged) != SrpTelemetryTransitionReason.None)
                    throw new InvalidOperationException("Unchanged steady-state frame must not trigger transition");
            }
            long afterSteady = GC.GetAllocatedBytesForCurrentThread();
            check(afterSteady == beforeSteady && lines.Count == 1,
                "1,000 unchanged steady-state frames allocate 0 B (got " + (afterSteady - beforeSteady) + ") and emit 0 extra lines");

            // 4. Meaningful transitions: pipeline swap, parity failure, MSAA/HDR mismatch, fault, explicit flush
            var rPipe = exp.Record(MakeSnapshot(RenderPipelineKind.HighDefinition, pairs: 1002, pipelineChanges: 1));
            check((rPipe & SrpTelemetryTransitionReason.PipelineChanged) != 0 && lines.Count == 2,
                "Pipeline swap emits PipelineChanged transition");

            var rParity = exp.Record(MakeSnapshot(RenderPipelineKind.HighDefinition, pairs: 1003, pipelineChanges: 1,
                parityFailures: 1, parityStatus: SrpEyeTargetParityIssue.DimensionMismatch));
            check((rParity & SrpTelemetryTransitionReason.ParityFailureIncreased) != 0 && lines.Count == 3,
                "Parity failure increase emits ParityFailureIncreased transition");

            var rMsaa = exp.Record(MakeSnapshot(RenderPipelineKind.HighDefinition, pairs: 1004, pipelineChanges: 1,
                parityFailures: 1, parityStatus: SrpEyeTargetParityIssue.DimensionMismatch,
                msaaMismatches: 1, msaaStatus: SrpMsaaHdrStatus.MsaaSampleCountMismatch, msaaFlags: SrpMsaaHdrMismatchFlags.MsaaSampleCountMismatch));
            check((rMsaa & SrpTelemetryTransitionReason.MsaaHdrMismatchIncreased) != 0 && lines.Count == 4,
                "MSAA/HDR mismatch increase emits MsaaHdrMismatchIncreased transition");

            // 5. Ring wrap-around (capacity=4; recording 5th & 6th entries overwrites oldest cleanly!)
            var rFault = exp.Record(MakeSnapshot(RenderPipelineKind.HighDefinition, active: false, faulted: true,
                pairs: 1005, faults: 1, pipelineChanges: 1,
                parityFailures: 1, parityStatus: SrpEyeTargetParityIssue.DimensionMismatch,
                msaaMismatches: 1, msaaStatus: SrpMsaaHdrStatus.MsaaSampleCountMismatch, msaaFlags: SrpMsaaHdrMismatchFlags.MsaaSampleCountMismatch));
            check((rFault & SrpTelemetryTransitionReason.FaultStateChanged) != 0 &&
                  (rFault & SrpTelemetryTransitionReason.ActiveStateChanged) != 0 &&
                  exp.RingCount == 4 && exp.ReadStats().RingOverwrites == 1,
                "5th transition wraps ring buffer cleanly with RingOverwrites=1");

            check(exp.Flush() && exp.ReadStats().RingOverwrites == 2 && exp.ReadStats().TotalRecorded == 6,
                "Explicit Flush() records ExplicitFlush entry and wraps ring cleanly");

            SrpTelemetryRingEntry oldest, newest;
            check(exp.TryReadRingEntry(0, out oldest) && oldest.Sequence == 3 &&
                  exp.TryReadRingEntry(3, out newest) && newest.Sequence == 6 &&
                  newest.Reason == SrpTelemetryTransitionReason.ExplicitFlush,
                "Ring buffer preserves exact FIFO order (seq 3..6) after wrap-around");

            // 6. Reset() clears ring & baseline cleanly
            exp.Reset();
            check(exp.RingCount == 0 && exp.ReadStats().TotalRecorded == 0 && !exp.Flush(),
                "Reset() clears ring, counters, and baseline");
        }

        // 7. Sink exception isolation: throwing sink increments SinkExceptions without throwing or corrupting ring
        bool throwSink = true;
        using (var isolated = new SrpStereoDiagnosticTelemetryExporter(
            envOnCfg,
            _ =>
            {
                if (throwSink)
                    throw new InvalidOperationException("Simulated telemetry sink failure");
            }))
        {
            var r1 = isolated.Record(MakeSnapshot(RenderPipelineKind.Universal, pairs: 1));
            check(r1 == SrpTelemetryTransitionReason.InitialSnapshot &&
                  isolated.RingCount == 1 &&
                  isolated.ReadStats().SinkExceptions == 1 &&
                  isolated.ReadStats().TotalEmitted == 0 &&
                  isolated.LastSinkException != null &&
                  isolated.LastSinkException.Message.IndexOf("Simulated telemetry sink failure", StringComparison.Ordinal) >= 0,
                "Throwing sink is isolated: ring retains entry, SinkExceptions=1, LastSinkException preserved");

            throwSink = false;
            check(isolated.Flush() && isolated.ReadStats().TotalEmitted == 1 && isolated.RingCount == 2,
                "Exporter recovers cleanly once sink stops throwing");
        }

        // 8. Disposed exporter is idempotent and refuses Record/Flush with 0 B alloc
        var dispExp = new SrpStereoDiagnosticTelemetryExporter(envOnCfg, _ => { });
        dispExp.Record(MakeSnapshot());
        dispExp.Dispose();
        dispExp.Dispose();
        SrpTelemetryRingEntry dummy;
        check(dispExp.Disposed && !dispExp.Enabled && dispExp.RingCount == 0 &&
              dispExp.Record(MakeSnapshot(RenderPipelineKind.HighDefinition)) == SrpTelemetryTransitionReason.None &&
              !dispExp.Flush() && !dispExp.TryReadRingEntry(0, out dummy),
            "Disposed exporter is idempotent and fails closed on Record/Flush/TryReadRingEntry");

        // 9. Regression: reentrant Flush() and Record() inside sink callback return immediately without recursing
        SrpStereoDiagnosticTelemetryExporter reentrantExp = null;
        int reentrantSinkCalls = 0;
        bool nestedFlushResult = true;
        SrpTelemetryTransitionReason nestedRecordResult = SrpTelemetryTransitionReason.InitialSnapshot;
        reentrantExp = new SrpStereoDiagnosticTelemetryExporter(
            envOnCfg,
            _ =>
            {
                ++reentrantSinkCalls;
                nestedFlushResult = reentrantExp.Flush();
                nestedRecordResult = reentrantExp.Record(MakeSnapshot(RenderPipelineKind.HighDefinition, pipelineChanges: 1));
            });
        using (reentrantExp)
        {
            var rInit = reentrantExp.Record(MakeSnapshot(RenderPipelineKind.Universal, pairs: 1));
            check(rInit == SrpTelemetryTransitionReason.InitialSnapshot &&
                  reentrantSinkCalls == 1 &&
                  !nestedFlushResult &&
                  nestedRecordResult == SrpTelemetryTransitionReason.None &&
                  reentrantExp.RingCount == 1 &&
                  reentrantExp.ReadStats().TotalEmitted == 1,
                "Reentrant Flush() and Record() from inside sink callback do not recurse and preserve clean state");
        }
    }
}
