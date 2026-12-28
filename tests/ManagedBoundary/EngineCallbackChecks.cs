using System;
using System.IO;
using System.Threading;
using Ugevr;

internal static class EngineCallbackChecks
{
    public static void Run(Action<bool,string> assert)
    {
        var gate = new EngineCallbacks();
        int owner = Thread.CurrentThread.ManagedThreadId;
        (string, bool, bool, int, long, long, long) Snapshot() =>
            (gate.State, gate.Running, gate.Ready, gate.ThreadId, gate.Epoch, gate.Updates, gate.EndFrames);

        void Reject(Func<bool> operation, string name, bool otherThread = false)
        {
            var before = Snapshot();
            bool accepted = true;
            if (otherThread)
            {
                Exception error = null;
                var worker = new Thread(() =>
                {
                    try { accepted = operation(); }
                    catch (Exception e) { error = e; }
                }) { IsBackground = true };
                worker.Start();
                if (!worker.Join(5000)) throw new TimeoutException(name);
                if (error != null) throw new Exception(name, error);
            }
            else accepted = operation();
            assert(!accepted && before == Snapshot(), name + " rejected without mutation");
        }

        void RejectInactive(string state)
        {
            assert(!gate.Running && !gate.Ready, state + " cannot report readiness");
            Reject(gate.Update, state + " update");
            Reject(() => gate.EndFrame(gate.Epoch), state + " end frame");
            Reject(gate.Suspend, state + " suspend");
            if (state != "suspended")
            {
                Reject(gate.Resume, state + " resume");
                Reject(gate.Stop, state + " stop");
            }
            if (state != "unstarted") Reject(gate.Start, state + " restart");
        }

        RejectInactive("unstarted");
        assert(gate.Start() && gate.State == "running" && gate.Running && gate.ThreadId == owner &&
               gate.Epoch == 1 && gate.Updates == 0 && gate.EndFrames == 0 && !gate.Ready,
               "Start captures the calling thread and opens a fresh epoch");
        long first = gate.Epoch;
        Reject(gate.Start, "duplicate start");
        Reject(gate.Resume, "resume while running");
        Reject(() => gate.EndFrame(first + 1), "future epoch");
        assert(gate.Update() && gate.Updates == 1 && !gate.Ready, "One update is insufficient");
        Reject(gate.Update, "worker update", true);
        assert(gate.Update() && gate.Updates == 2 && gate.Ready, "Second owner update establishes readiness");
        assert(gate.EndFrame(first) && gate.EndFrames == 1 && gate.Updates == 2, "Owner end frame counted separately");
        Reject(gate.Start, "worker owner replacement", true);
        Reject(() => gate.Running || gate.Ready, "worker callback admission", true);
        Reject(() => gate.EndFrame(first), "worker end frame", true);
        Reject(gate.Suspend, "worker suspend", true);
        Reject(gate.Stop, "worker stop", true);
        assert(gate.Suspend() && gate.State == "suspended", "Owner suspends a ready epoch");
        RejectInactive("suspended");
        Reject(gate.Resume, "worker resume", true);
        Reject(gate.Stop, "worker stop while suspended", true);
        assert(gate.Resume() && gate.State == "running" && gate.Running && gate.ThreadId == owner &&
               gate.Epoch > first && gate.Updates == 0 && gate.EndFrames == 0 && !gate.Ready,
               "Resume invalidates old callbacks and clears both counters");
        long second = gate.Epoch;
        Reject(() => gate.EndFrame(first), "old end frame after resume");
        assert(gate.Update() && !gate.Ready && gate.Update() && gate.Ready, "Readiness requires two new updates");
        Reject(() => gate.EndFrame(first), "old end frame after readiness returns");
        assert(gate.EndFrame(second) && gate.EndFrames == 1, "New end frame runs once");
        string status = gate.Status();
        assert(status.Contains("engine_callback_state: running\n") &&
               status.Contains($"engine_callback_epoch: {second}\n") &&
               status.Contains("engine_update_count: 2\n") && status.Contains("engine_end_frame_count: 1\n") &&
               status.Contains($"engine_thread_id: {owner}\n"), "Heartbeat describes the resumed epoch and owner");
        assert(gate.Stop() && gate.State == "stopped", "Stop running callbacks");
        RejectInactive("stopped");
        Reject(() => gate.EndFrame(second), "queued callback after stop");

        gate = new EngineCallbacks();
        assert(gate.Start() && gate.Update() && gate.Suspend(), "Suspend before readiness");
        long suspended = gate.Epoch;
        assert(gate.Stop() && gate.State == "stopped", "Stop while suspended");
        RejectInactive("stopped");
        Reject(() => gate.EndFrame(suspended), "queued callback after suspended teardown");
        CheckRetirement(assert);
        CheckHeartbeat(assert);
        CheckStartup(assert);
        ExistingXrChecks.Run();
    }

    static void CheckRetirement(Action<bool,string> assert)
    {
        var gate = new EngineCallbacks();
        int released = 0, attempts = 0;
        bool terminal = false;
        assert(gate.BeginSession(final => {
            assert(!gate.Running && !gate.Resume() && !gate.EnterWork(), "Retiring callbacks cannot reenter");
            ++released;
            terminal = final;
        }, () => {
            ++attempts;
            gate.RetryDrain();
            return attempts == 2;
        }), "Start session work");
        var rival = new EngineCallbacks();
        gate.RetryDrain();
        assert(!rival.BeginSession(null, () => true) && !rival.StartInjector(), "Busy domain rejects both routes");
        assert(!gate.EnterWork(), "Reject nested work during startup");
        gate.LeaveWork();
        assert(gate.EnterWork() && gate.Suspend() && !gate.Running && !gate.Resume() && released == 0,
            "A stop inside an eye immediately closes admission and defers resource release");
        gate.LeaveWork();
        assert(released == 1 && !terminal && gate.Resume(), "Resume after full unwind");
        assert(gate.EnterWork() && gate.Suspend() && gate.Stop() && released == 1,
            "Destroy supersedes pending suspension");
        gate.LeaveWork();
        assert(released == 2 && terminal && !gate.Stop() && !gate.EnterWork(), "Only one terminal retirement");
        assert(attempts == 1 && !rival.StartInjector(), "Terminal stop must await confirmed drain");
        gate.RetryDrain();
        gate.RetryDrain();
        assert(attempts == 2 && released == 2, "Retry native release once without repeating service cleanup");
    }

    static void CheckStartup(Action<bool,string> assert)
    {
        var first = new EngineCallbacks();
        var duplicate = new EngineCallbacks();
        assert(first.StartInjector() && first.Update(), "First injector owns the domain");
        assert(!first.StartInjector() && first.Updates == 1, "Duplicate Awake preserves the owner epoch");
        assert(!duplicate.StartInjector() && !duplicate.Update() && !duplicate.EndFrame(0) &&
               !duplicate.Suspend() && !duplicate.Resume() && !duplicate.Stop() && duplicate.ThreadId == 0,
               "Second injector cannot enter callbacks or run teardown");
        assert(first.Suspend() && !duplicate.StartInjector() && first.Resume() && first.Update(),
               "Suspending preserves exclusive ownership");
        assert(first.Stop() && !duplicate.StartInjector(), "Destroy cannot authorize runtime reinitialization");

        // A fresh assembly has separate statics, as with two plugin copies.
        var type = typeof(EngineCallbacks);
        var copy = System.Reflection.Assembly.Load(File.ReadAllBytes(type.Assembly.Location)).GetType(type.FullName, true);
        assert(copy != type && !(bool)copy.GetMethod("StartInjector").Invoke(Activator.CreateInstance(copy), null),
               "Another assembly copy cannot take over the same Unity domain");
    }

    static void CheckHeartbeat(Action<bool,string> assert)
    {
        var directory = Path.Combine(Path.GetTempPath(), "ugevr-callback-" + Guid.NewGuid().ToString("N"));
        var gate = new EngineCallbacks();
        gate.Start();
        var session = new InjectorSession(Guid.NewGuid().ToString("D"), directory, 4321) { Callbacks = gate };
        void Check(string state, bool engine, bool runtime)
        {
            session.Publish(DateTime.UtcNow, "fixture", !engine, true, true, 12, true);
            var lines = File.ReadAllLines(Path.Combine(directory, "injector-status.yaml"));
            bool Has(string field) => Array.IndexOf(lines, field) >= 0;
            assert(Has("engine_callback_state: " + state) &&
                   Has("engine_ready: " + engine.ToString().ToLowerInvariant()) &&
                   Has("runtime_ready: " + runtime.ToString().ToLowerInvariant()) &&
                   Has("rendering_active: " + runtime.ToString().ToLowerInvariant()) &&
                   Has("engine_callback_epoch: " + gate.Epoch) &&
                   Has("engine_update_count: " + gate.Updates) &&
                   Has("engine_end_frame_count: " + gate.EndFrames) &&
                   Has("engine_thread_id: " + Thread.CurrentThread.ManagedThreadId),
                   "Published callback evidence overrides obsolete readiness in " + state);
        }
        try
        {
            gate.Update();
            Check("running", false, true);
            gate.Update();
            gate.EndFrame(gate.Epoch);
            Check("running", true, true);
            gate.Suspend();
            Check("suspended", false, false);
            gate.Resume();
            Check("running", false, true);
            gate.Stop();
            Check("stopped", false, false);
        }
        finally { Directory.Delete(directory, true); }
    }
}
