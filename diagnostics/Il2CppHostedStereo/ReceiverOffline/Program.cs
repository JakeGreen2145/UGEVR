using System.Diagnostics;
using System.IO.Pipes;
using Ugevr;
using State = Ugevr.ChartWire.State;
using Verb = Ugevr.ChartWire.Verb;

namespace UGEVR.Controller;

// This process stands in for both ends of the transport. No target PE is run.
internal static partial class Program
{
    static readonly CancellationTokenSource Cancellation = new(TimeSpan.FromSeconds(40));
    static readonly int Pid = Environment.ProcessId;
    static readonly long Ticks = Process.GetCurrentProcess().StartTime.ToUniversalTime().Ticks;
    static string ProcessIdentity(Dictionary<string,string> receipt) =>
        receipt["process_id"] == Pid.ToString() && receipt["process_start_utc_ticks"] == Ticks.ToString()
            ? "matched" : "wrong_process";

    static void Require(bool ok)
    {
        if (!ok) throw new Exception("Receiver invariant failed");
    }

    static async Task Main(string[] args)
    {
        StereoRun.VerifyBarrier();
        var run = Guid.NewGuid();
        string name = ChartWire.Name(run, Pid, Ticks);
        using var receiver = new Receiver(run, Console.WriteLine);
        var token = Cancellation.Token;
        async Task<NamedPipeClientStream> Connect()
        {
            var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(2000, token);
            CheckServer(pipe, Pid);
            return pipe;
        }
        async Task<State> Request(Verb verb)
        {
            using var pipe = await Connect();
            return await ChartWire.Request(pipe, verb, () => { }, token);
        }
        async Task PumpUntil(Func<bool> condition)
        {
            while (!condition())
            {
                await Task.Delay(10, token);
                receiver.Poll();
            }
        }
        using (var wrong = await Connect())
        {
            try { CheckServer(wrong, Pid + 1); throw new Exception("Wrong server accepted"); }
            catch (IOException) { }
            // Stall without sending any request. Poll must return after its deadline.
            var elapsed = Stopwatch.StartNew();
            await PumpUntil(() => elapsed.ElapsedMilliseconds >= 900);
            Require(elapsed.ElapsedMilliseconds < 3000 && receiver.Status == State.Invited);
        }
        async Task Replay()
        {
            using var pipe = await Connect();
            _ = await ChartWire.Read(pipe, 16, token);
            byte[] replay = new byte[33];
            replay[32] = (byte)Verb.Attach;
            await pipe.WriteAsync(replay, token);
        }
        var replay = Replay();
        await PumpUntil(() => replay.IsCompleted);
        await replay;
        var probe = Request(Verb.Status);
        await PumpUntil(() => probe.IsCompleted);
        Require(await probe == State.Invited);
        using var lease = await Connect();
        var start = ChartWire.Request(lease, Verb.Attach, () => { }, token);
        await PumpUntil(() => start.IsCompleted);
        Require(await start == State.Starting && receiver.Status == State.Starting);
        receiver.Submitted();
        var duplicate = Request(Verb.Attach);
        await PumpUntil(() => duplicate.IsCompleted);
        Require(await duplicate == State.Refused && receiver.Status == State.Attached);
        lease.Dispose();
        await PumpUntil(() => receiver.Drain);
        receiver.Finished(true);
        Require(receiver.Status == State.ClientLost);
        var stale = Request(Verb.Attach);
        await PumpUntil(() => stale.IsCompleted);
        Require(await stale == State.Refused);
        using var idle = new Receiver(Guid.NewGuid(), _ => { });
        for (int n = 0; n < 160; ++n) idle.Poll();
        Require(idle.Status == State.Expired);
        Console.WriteLine("Stall, wrong server PID, stale challenge, duplicate attach, disconnect and expiry passed.");
        if (args.Length == 1) await Lifecycle(args[0]);
    }

    static async Task Lifecycle(string root)
    {
        var run = Guid.NewGuid();
        var log = new List<string>();
        using var receiver = new Receiver(run, log.Add);
        var record = new Dictionary<string,string>
        {
            ["process_id"] = Pid.ToString(), ["process_start_utc_ticks"] = Ticks.ToString(),
            ["executable"] = Environment.ProcessPath, ["run_id"] = run.ToString("N"),
            ["state"] = "running", ["mode"] = "desktop", ["owned_process"] = "false",
            ["receiver_sha256"] = ChartFiles.Receiver
        };
        var options = new Options(["--process-id", Pid.ToString(), "--process-start-utc-ticks", Ticks.ToString(),
                                   "--expected-run-id", run.ToString("N")]);
        // Replace the receipt after the command preview, before the final ack.
        int reads = 0;
        var replaced = ChartConnection("attach", options, root, record, () => ++reads < 4
            ? record : new Dictionary<string,string>(record) { ["run_id"] = Guid.NewGuid().ToString("N") });
        while (!replaced.IsCompleted)
        {
            await Task.Delay(30, Cancellation.Token);
            receiver.Poll();
        }
        try { await replaced; throw new Exception("Replaced run accepted"); }
        catch (IOException error) when (error.Message.Contains("replaced")) { }
        Require(receiver.Status == State.Invited && log.Last() == "request_refused");
        var attach = ChartConnection("attach", options, root, record, () => record);
        Task<int> detach = null;
        int active = 0, draining = 0;
        while (!attach.IsCompleted || (detach != null && !detach.IsCompleted))
        {
            await Task.Delay(30, Cancellation.Token);
            receiver.Poll();
            if (receiver.Status == State.Starting) receiver.Submitted();
            if (receiver.Status == State.Attached && ++active == 20)
                detach = ChartConnection("detach", options, root, record, () => record);
            if (receiver.Drain && ++draining == 4) receiver.Finished(true);
        }
        Require(await attach == 0 && detach != null && await detach == 0);
        Require(log.SequenceEqual(["invited", "request_refused", "Starting", "Attached", "Draining", "Detached"]));
        var scratch = Directory.CreateTempSubdirectory("chart-events-");
        try
        {
            var file = Path.Combine(scratch.CreateSubdirectory("Hosted/BepInEx").FullName, "LogOutput.log");
            var lines = log.Select(value => $"CHART_RECEIVER {run:N} {value}").ToList();
            lines.InsertRange(3, ["HOST_STEREO bound=Linear", "HOST_STEREO waiting=stop"]);
            lines.InsertRange(7, ["HOST_STEREO stop=received", "HOST_STEREO restored=yes drained=yes"]);
            File.WriteAllLines(file, lines);
            Require(ChartReceipt.Desktop(scratch.FullName, run.ToString("N")) == "detached");
            try { ChartReceipt.Desktop(scratch.FullName, Guid.NewGuid().ToString("N")); throw new Exception("Wrong run"); }
            catch (IOException) { }
            (lines[2], lines[3]) = (lines[3], lines[2]);
            File.WriteAllLines(file, lines);
            try { ChartReceipt.Desktop(scratch.FullName, run.ToString("N")); throw new Exception("Activation before attach"); }
            catch (IOException) { }
            (lines[2], lines[3]) = (lines[3], lines[2]);
            File.WriteAllLines(file, lines);
            File.AppendAllText(file, $"CHART_RECEIVER {run:N} Detached");
            try { ChartReceipt.Desktop(scratch.FullName, run.ToString("N")); throw new Exception("Duplicate drain"); }
            catch (IOException) { }
        }
        finally { scratch.Delete(true); }
        Console.WriteLine("Foreground attach, simulated submission and drain, separate detach and live-process receipts passed.");
    }
}
