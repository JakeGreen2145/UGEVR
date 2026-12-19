using Host = Ugevr.OpenXRD3D11Host;

namespace Ugevr;

internal sealed partial class StereoRun
{
    // Compile the production Tick with a simulated owner, never the native plugin.
    readonly int thread = Environment.CurrentManagedThreadId;
    bool busy, blocked;
    int passes, drains, releases, checks;
    FakeOwner owner;

    sealed class FakeOwner
    {
        internal Host.Status status;
        internal bool acknowledged;
        public bool TryDrain() => acknowledged;
        public bool Read(out Host.Status value) { value = status; return true; }
    }

    void Advance() => ++passes;
    void ReleaseBootstrap() => ++releases;
    void VerifyDesktop() => ++checks;
    void VerifyPairResult() => throw new Exception("Unexpected pixel verification after loss");
    static IntPtr GetModuleHandleW(string name) => IntPtr.Zero;
    static void Check(bool ok, string reason) { if (!ok) throw new Exception(reason); }

    internal static void VerifyEarlyDrain(bool detach, Action<string> log, int tick)
    {
        var run = new StereoRun(log, Guid.NewGuid().ToString("N")) { Detach = detach };
        if (tick < 0)
        {
            Check(run.Tick() && run.passes == 0 && run.releases == 1 && run.Clean, "Started without lease");
            return;
        }
        int destroy = tick == 0 ? int.MinValue : 0;
        run.owner = new FakeOwner { status = new Host.Status
        {
            State = Host.Phase.Drained, Tick = tick, Failure = int.MinValue, DestroyColor = destroy,
            DestroySpace = destroy, DestroySession = destroy, DestroyInstance = destroy
        }};
        Check(!run.Tick() && run.stopping && run.passes == 0 && run.drains == 1 && run.releases == 0,
            "Lost lease advanced or released before drain");
        run.Detach = false; // a later callback cannot unseal it
        run.owner.acknowledged = true;
        Check(run.Tick() && run.passes == 0 && run.releases == 1 && run.checks == 1 && run.Clean,
            "Early drain did not finish independently of submission");
        var bad = new StereoRun(_ => { }, Guid.NewGuid().ToString("N")) { Detach = true, owner = run.owner };
        bad.owner.status.DestroySpace = -1;
        Check(!bad.Tick() && bad.Blocked && !bad.Clean, "Destroy failure accepted");
    }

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
