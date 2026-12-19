using System;
using Host = Ugevr.OpenXRD3D11Host;

namespace Ugevr;

internal sealed partial class StereoRun
{
    readonly Action<string> report;
    bool stopping, failed;

    internal StereoRun(Action<string> log) => report = log;

    void Fail(string message)
    {
        if (!failed) report("failed=" + message);
        failed = stopping = true;
    }

    void ObserveCompletion(Host.Status s)
    {
        // Completion and the trailing prediction are separate render events.
        // Stop would discard an outstanding tick. Advance bounds this wait.
        if (s.State == Host.Phase.Failed || s.Tick > 10 || s.Finished > 9 ||
            (s.Finished == 9 && s.LastOutcome != Host.Outcome.Submitted))
            throw new InvalidOperationException("completion " + s);
        if (s.Tick == 10 && s.Finished == 9) stopping = true;
    }

    void Finish(Host.Status s, Action releaseBootstrap, Action verifyPairs)
    {
        report($"cleanup {s} color={s.DestroyColor} space={s.DestroySpace} session={s.DestroySession} instance={s.DestroyInstance}");
        if (s.State != Host.Phase.Drained) throw new InvalidOperationException("drain not acknowledged");
        releaseBootstrap();

        // INT_MIN means no destroy result was recorded, possible when startup
        // failed before acquiring the corresponding resource.
        bool Clean(int result) => result == 0 || (failed && result == int.MinValue);
        if (!Clean(s.DestroyColor) || !Clean(s.DestroySpace) || !Clean(s.DestroySession) || !Clean(s.DestroyInstance))
            throw new InvalidOperationException("teardown");
        if (failed) return;
        if (s.Tick != 10 || s.Finished != 10 || s.LastOutcome != Host.Outcome.Skipped || s.Failure != int.MinValue)
        {
            Fail("final frame " + s);
            return;
        }
        try { verifyPairs(); }
        catch (Exception error) { Fail(error.ToString()); }
    }
}
