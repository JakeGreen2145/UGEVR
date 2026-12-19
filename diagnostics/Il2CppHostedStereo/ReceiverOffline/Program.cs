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
    static string Number(long n) => n.ToString(System.Globalization.CultureInfo.InvariantCulture);
    // Only the selected retained predecessor is simulated as having exited.
    static string previousIdentity = "exited";
    static string ProcessIdentity(Dictionary<string,string> receipt) =>
        receipt.GetValueOrDefault("state") == "detached" ? previousIdentity :
        receipt["process_id"] == Pid.ToString() && receipt["process_start_utc_ticks"] == Ticks.ToString()
            ? "matched" : "wrong_process";

    static void Require(bool ok)
    {
        if (!ok) throw new Exception("Receiver invariant failed");
    }

    static async Task Main(string[] args)
    {
        await SelectionFaults();
        if (args.Length == 3 && args[0] == "--selection")
        {
            await SelectedDesktop(args[1], args[2]);
            return;
        }
        StereoRun.VerifyBarrier();
        StereoRun.VerifyEarlyDrain(true, _ => { }, -1); // poll failure before initialization
        await EarlyLoss(false);
        await EarlyLoss(true);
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
        else if (args.Length == 3)
        {
            var previous = new[] { "--previous-session-dir", args[1], "--previous-receipt-sha256", args[2] };
            await Lifecycle(args[0], previous);
            await Lifecycle(args[0], previous, fastDetach: true);
        }
        else if (args.Length != 0) throw new ArgumentException("Expected HOSTED [PREVIOUS_DIR PREVIOUS_SHA256]");
    }

    static async Task EarlyLoss(bool timeout)
    {
        var id = Guid.NewGuid();
        var log = new List<string> { "UGEVR_HOST inactive=opt_in_required" };
        using var receiver = new Receiver(id, text => log.Add($"CHART_RECEIVER {id:N} {text}"));
        using var pipe = new NamedPipeClientStream(".", ChartWire.Name(id, Pid, Ticks), PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var token = Cancellation.Token;
        await pipe.ConnectAsync(2000, token);
        var start = ChartWire.Request(pipe, Verb.Attach, () => { }, token);
        while (!start.IsCompleted) { await Task.Delay(10, token); receiver.Poll(); }
        Require(await start == State.Starting && receiver.Status == State.Starting);
        log.Add("HOST_STEREO bound=Linear D3D11 Built-in format=28 openvr=absent");
        if (timeout)
        {
            log.Add("HOST_STEREO pair=1 generation=1 frame=2 time=11111111 restored=yes");
            for (int n = 0; n < 300; n++) receiver.Poll();
        }
        else
        {
            pipe.Dispose();
            while (!receiver.Drain) { await Task.Delay(10, token); receiver.Poll(); }
        }
        StereoRun.VerifyEarlyDrain(receiver.Drain, text => log.Add("HOST_STEREO " + text), timeout ? 2 : 0);
        receiver.Finished(true);
        Require(receiver.Status == (timeout ? State.LeaseExpired : State.ClientLost));
        var scratch = Directory.CreateTempSubdirectory("early-drain-");
        try
        {
            File.WriteAllLines(Path.Combine(scratch.FullName, "player.log"),
                ["CHART start 2019.4.31f1 Linear Direct3D11", "CHART unchanged=480"]);
            var file = Path.Combine(scratch.CreateSubdirectory("Hosted/BepInEx").FullName, "LogOutput.log");
            File.WriteAllLines(file, log);
            Require(ChartReceipt.VerifyDesktop(scratch.FullName, id.ToString("N")) ==
                (timeout ? "lease_expired" : "client_lost"));
            File.WriteAllLines(file, log.Where(line => !line.Contains("phase=Drained")));
            try { ChartReceipt.VerifyDesktop(scratch.FullName, id.ToString("N")); throw new Exception("Missing drain"); }
            catch (IOException) { }
        }
        finally { scratch.Delete(true); }
        Console.WriteLine(timeout ? "Pending pair expired without another pump." : "Pre-submission disconnect drained without a pump.");
    }

    static async Task Lifecycle(string root, string[] previous = null, bool fastDetach = false)
    {
        var run = Guid.NewGuid();
        var log = new List<string>();
        using var receiver = new Receiver(run, log.Add);
        var record = new Dictionary<string,string>
        {
            ["process_id"] = Pid.ToString(), ["process_start_utc_ticks"] = Ticks.ToString(),
            ["executable"] = Environment.ProcessPath, ["run_id"] = run.ToString("N"),
            ["state"] = "running", ["mode"] = "desktop", ["owned_process"] = "false",
              ["receiver_sha256"] = ChartFiles.Receiver, ["cleanup_complete"] = "false"
        };
        var options = new Options(["--process-id", Pid.ToString(), "--process-start-utc-ticks", Ticks.ToString(),
                                   "--expected-run-id", run.ToString("N")]);
        string operation = previous == null ? "attach" : "restart-attach";
        var selection = previous == null ? options : new Options([..options.Arguments, ..previous]);
        if (previous != null && !fastDetach)
        {
            await Invitation(root, record, receiver);
            VerifyRestartFaults(record, selection);
            await StaleCommands(root, record, previous);
        }
        // Replace the receipt after the command preview, before the final ack.
        int reads = 0;
        var replaced = ChartConnection(operation, selection, root, record, () => ++reads < 4
            ? record : new Dictionary<string,string>(record) { ["run_id"] = Guid.NewGuid().ToString("N") });
        while (!replaced.IsCompleted)
        {
            await Task.Delay(30, Cancellation.Token);
            receiver.Poll();
        }
        try { await replaced; throw new Exception("Replaced run accepted"); }
        catch (IOException error) when (error.Message.Contains("replaced")) { }
        Require(receiver.Status == State.Invited && log.Last() == "request_refused");
        var attach = ChartConnection(operation, selection, root, record, () => record);
        Task<int> detach = null;
        int active = 0, draining = 0;
        while (!attach.IsCompleted || (detach != null && !detach.IsCompleted))
        {
            await Task.Delay(30, Cancellation.Token);
            receiver.Poll();
            if (receiver.Status == State.Starting) receiver.Submitted();
            if (receiver.Status == State.Attached && ++active == (fastDetach ? 1 : 40))
                detach = fastDetach ? ImmediateDetach(run) : ChartConnection("detach", options, root, record, () => record);
            if (receiver.Drain && ++draining == 4) receiver.Finished(true);
        }
        Require(await attach == (fastDetach ? 3 : 0) && detach != null && await detach == 0);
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
        Console.WriteLine(fastDetach ? "Clean fast detach without recurring callbacks refused as restart evidence." :
            "Foreground attach, simulated submission and drain, separate detach and live-process receipts passed.");
    }
}
