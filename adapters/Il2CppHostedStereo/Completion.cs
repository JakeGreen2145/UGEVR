using System;
using System.Threading;
using Host = Ugevr.OpenXRD3D11Host;

namespace Ugevr;

internal sealed partial class StereoRun
{
    readonly Action<string> report;
    bool stopping, failed;

#if CHART_RECEIVER
    internal bool AtBarrier, Detach;
    bool cancelled;
    internal bool Clean => !failed && !blocked;
    internal bool Blocked => blocked;
#endif
    readonly string stopName;
    EventWaitHandle stop;
    int PairCount => stopName == null ? 8 : 1;
    int FinalTick => PairCount + 2;

    internal StereoRun(Action<string> log, string stopId = null)
    {
        report = log;
        if (stopId != null)
        {
            if (!Guid.TryParseExact(stopId, "N", out var run)) throw new ArgumentException("Invalid stop ID");
            stopName = $@"Local\UGEVR.Chart.{run:N}.{Environment.ProcessId}";
        }
    }

    void Fail(string message)
    {
        if (!failed) report("failed=" + message);
        stop?.Dispose();
        stop = null;
        failed = stopping = true;
    }

    void ObserveCompletion(Host.Status s)
    {
        // Completion and the trailing prediction are separate render events.
        // Stop would discard an outstanding tick. Advance bounds this wait.
        ulong completed = (ulong)FinalTick - 1;
        if (s.State == Host.Phase.Failed || s.Tick > FinalTick || s.Finished > completed ||
            (s.Finished == completed && s.LastOutcome != Host.Outcome.Submitted))
            throw new InvalidOperationException("completion " + s);
        if (s.Tick != FinalTick || s.Finished != completed) return;
        if (stopName != null)
        {
#if CHART_RECEIVER
            if (!AtBarrier)
            {
                AtBarrier = true;
                report("waiting=stop pair=1 tick=3");
            }
            if (!Detach) return;
#else
            if (stop == null)
            {
                stop = new EventWaitHandle(false, EventResetMode.ManualReset, stopName, out bool created);
                if (!created) throw new InvalidOperationException("Stop event already exists");
                report("waiting=stop pair=1 tick=3");
            }
            // Pace this disposable chart only. Return to Unity between bounded
            // waits so the render thread can drain on the next LateUpdate.
            if (!stop.WaitOne(80)) return;
            stop.Dispose();
            stop = null;
#endif
            report("stop=received");
        }
        stopping = true;
    }

    void Finish(Host.Status s, Action releaseBootstrap, Action verifyPairs)
    {
        report($"cleanup {s} color={s.DestroyColor} space={s.DestroySpace} session={s.DestroySession} instance={s.DestroyInstance}");
        if (s.State != Host.Phase.Drained) throw new InvalidOperationException("drain not acknowledged");
        releaseBootstrap();

#if CHART_RECEIVER
        if (cancelled)
        {
            // A stop can overtake tick 1. Only then did the host never open XR.
            int expected = s.Tick == 0 ? int.MinValue : 0;
            if (s.Tick < 0 || s.Tick > FinalTick || s.DestroyColor != expected || s.DestroySpace != expected ||
                s.DestroySession != expected || s.DestroyInstance != expected || s.Failure != int.MinValue ||
                s.FailedCall != IntPtr.Zero || s.LoaderError != 0 || s.RequiredRestart != Host.Restart.None)
                throw new InvalidOperationException("cancelled teardown");
            return;
        }
#endif
        // INT_MIN means no destroy result was recorded, possible when startup
        // failed before acquiring the corresponding resource.
        bool Clean(int result) => result == 0 || (failed && result == int.MinValue);
        if (!Clean(s.DestroyColor) || !Clean(s.DestroySpace) || !Clean(s.DestroySession) || !Clean(s.DestroyInstance))
            throw new InvalidOperationException("teardown");
        if (failed) return;
        if (s.Tick != FinalTick || s.Finished != (ulong)FinalTick || s.LastOutcome != Host.Outcome.Skipped || s.Failure != int.MinValue)
        {
            Fail("final frame " + s);
            return;
        }
        try { verifyPairs(); }
        catch (Exception error) { Fail(error.ToString()); }
    }
}
