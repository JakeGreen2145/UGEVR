using System;
using System.Collections.Generic;
using Host = Ugevr.OpenXRD3D11Host;

namespace Ugevr;

// Exercise the plugin's completion decisions against host status snapshots.
// No Unity or native runtime is loaded.
internal sealed partial class StereoRun
{
    static void Require(bool condition)
    {
        if (!condition) throw new Exception("Unexpected stereo completion state");
    }

    static void Main()
    {
        var log = new List<string>();
        var run = new StereoRun(log.Add);
        var status = new Host.Status { State = Host.Phase.Running, Tick = 9, Finished = 9,
            LastOutcome = Host.Outcome.Submitted, Failure = int.MinValue };
        for (int i = 0; i < 8; i++)
        {
            run.ObserveCompletion(status);
            Require(!run.stopping);
        }
        status.Tick = 10;
        run.ObserveCompletion(status);
        Require(run.stopping && !run.failed);
        status.State = Host.Phase.Drained;
        status.Finished = 10;
        status.LastOutcome = Host.Outcome.Skipped;
        int released = 0, verified = 0;
        run.Finish(status, () => released++, () => verified++);
        Require(released == 1 && verified == 1 && !run.failed);

        log.Clear();
        run = new StereoRun(log.Add);
        run.Fail("first divergence");
        run.Fail("secondary");
        var early = new Host.Status { State = Host.Phase.Drained, Tick = 2, Finished = 2,
            Failure = -9, DestroyColor = int.MinValue };
        run.Finish(early, () => released++, () => verified++);
        Require(run.failed && released == 2 && verified == 1 && log.Count == 2);
        Require(log[0] == "failed=first divergence" &&
                log[1].StartsWith("cleanup phase=Drained tick=2 ") && log[1].Contains("failure=-9"));

        early.DestroySpace = -1;
        try
        {
            run.Finish(early, () => released++, () => verified++);
            throw new Exception("Destroy failure accepted");
        }
        catch (InvalidOperationException e) when (e.Message == "teardown") { }
        Require(released == 3 && verified == 1);

        log.Clear();
        run = new StereoRun(log.Add);
        run.Finish(status, () => released++, () => throw new InvalidOperationException("bad pixels"));
        Require(run.failed && released == 4 && log.Count == 2 &&
                log[0].StartsWith("cleanup phase=Drained") && log[1].StartsWith("failed=") &&
                log[1].Contains("bad pixels"));
        Console.WriteLine("Delayed tick, successful drain, early failure, destroy failure and pixel failure passed.");
    }
}
