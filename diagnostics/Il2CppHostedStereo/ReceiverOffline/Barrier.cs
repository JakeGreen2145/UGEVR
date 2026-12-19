using Host = Ugevr.OpenXRD3D11Host;

namespace Ugevr;

internal sealed partial class StereoRun
{
    bool blocked = false;

    internal static void VerifyBarrier()
    {
        var id = Guid.NewGuid().ToString("N");
        var run = new StereoRun(Console.WriteLine, id);
        var status = new Host.Status { State = Host.Phase.Running, Tick = 2, Finished = 2,
            LastOutcome = Host.Outcome.Submitted, Failure = int.MinValue };
        run.ObserveCompletion(status);
        if (run.AtBarrier || run.stopping) throw new Exception("Early attach");
        status.Tick = 3;
        run.ObserveCompletion(status);
        if (!run.AtBarrier || run.stopping) throw new Exception("Missing barrier");
        string name = $@"Local\UGEVR.Chart.{id}.{Environment.ProcessId}";
        if (EventWaitHandle.TryOpenExisting(name, out _)) throw new Exception("Unowned stop handle");
        run.Detach = true;
        run.ObserveCompletion(status);
        if (!run.stopping) throw new Exception("Missing detach");
        try { run.Finish(status, () => { }, () => { }); throw new Exception("Accepted missing drain"); }
        catch (InvalidOperationException) { }
        status.State = Host.Phase.Drained;
        status.Finished = 3;
        status.LastOutcome = Host.Outcome.Skipped;
        bool released = false;
        run.Finish(status, () => released = true, () => { if (!released) throw new Exception("Release order"); });
        if (!released || !run.Clean || run.Blocked) throw new Exception("Unverified detach");
        run.Finish(status, () => { }, () => throw new Exception("Simulated pixel fault"));
        if (run.Clean) throw new Exception("Pixel failure marked clean");
    }
}
