using System.IO.Pipes;
using Ugevr;
using State = Ugevr.ChartWire.State;

namespace UGEVR.Controller;

internal static partial class Program
{
    static async Task PumpInvitation(Receiver receiver, Task waiting)
    {
        // Desktop.cs paces the invitation at 100 ms per LateUpdate. Advancing
        // its 160-frame budget at mock render speed expires valid waits while
        // the client is still verifying the retained files.
        while (!waiting.IsCompleted)
        {
            await Task.Delay(100, Cancellation.Token);
            if (!waiting.IsCompleted) receiver.Poll();
        }
    }

    static async Task Refused(Task<int> command, string reason)
    {
        try { await command; }
        catch (Exception e) when (e.Message.Contains(reason, StringComparison.Ordinal)) { return; }
        throw new Exception("Expected command refusal: " + reason);
    }

    static async Task SelectionFaults()
    {
        var folder = Directory.CreateTempSubdirectory("chart-select-");
        try
        {
            string dir = folder.FullName, file = Path.Combine(dir, "invitation.yaml");
            string state = Path.Combine(dir, "chart.yaml");
            var current = new Dictionary<string,string>
            {
                ["run_id"] = Guid.NewGuid().ToString("N"), ["process_id"] = Number(Pid),
                ["process_start_utc_ticks"] = Number(Ticks), ["state"] = "running",
                ["mode"] = "desktop", ["owned_process"] = "false", ["cleanup_complete"] = "false",
                ["executable"] = Path.Combine(dir, "Hosted", "HostedCamera.exe"),
                ["receiver_sha256"] = ChartFiles.Receiver, ["chart_sha256"] = ChartFiles.Chart
            };
            var receipt = new Dictionary<string,string>(current)
            {
                ["state"] = "invited", ["process_identity"] = "matched", ["receiver_confirmed"] = "true"
            };
            FlatYaml.Write(state, current);
            string[] selected = ["--session-dir", dir, "--invitation", file];
            foreach (string verb in new[] { "attach", "status", "stop", "detach" })
            {
                foreach (string field in receipt.Keys)
                {
                    FlatYaml.Write(file, new(receipt) { [field] = "changed" });
                    await Refused(HostedChart([verb, ..selected]), "invitation");
                }
                FlatYaml.Write(file, new(receipt) { ["exit_code"] = "0" });
                await Refused(HostedChart([verb, ..selected]), "unexpected invitation");
                FlatYaml.Write(file, new(receipt) { ["process_start_utc_ticks"] = "1" });
                File.AppendAllText(file, "process_start_utc_ticks: 2\n");
                await Refused(HostedChart([verb, ..selected]), "Duplicate protocol key");
                FlatYaml.Write(file, receipt);
                await Refused(HostedChart([verb, ..selected, "--process-id", Number(Pid)]), "Unknown option");
                // Even a consistent pair of stale receipts cannot validate a reused PID.
                FlatYaml.Write(state, new(current) { ["process_start_utc_ticks"] = "1" });
                FlatYaml.Write(file, new(receipt) { ["process_start_utc_ticks"] = "1" });
                await Refused(HostedChart([verb, ..selected]), "wrong_process");
                FlatYaml.Write(state, current);
            }
            await Refused(HostedChart(["stop", "--session-dir", dir, "--expected-run-id", current["run_id"]]),
                          "Missing --process-id");
            foreach (var (key, value) in new[] { ("state", "unavailable"), ("exit_code", "0"),
                                                  ("cleanup_complete", "true") })
            {
                FlatYaml.Write(state, new(current) { [key] = value });
                await Refused(HostedChart(["wait-invitation", "--session-dir", dir,
                    "--expected-run-id", current["run_id"]]), "window closed");
            }
            // No retained fixture needed to exercise the pending-response
            // cancellation path. The identity error must survive pipe cleanup.
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Cancellation.Token);
            bool disposed = false;
            async Task<State> Silent()
            {
                try { await Task.Delay(Timeout.Infinite, deadline.Token); return State.Invited; }
                finally { disposed = true; }
            }
            var pending = WaitForReceiver(Silent(), () => throw new IOException("creation_time_mismatch"), deadline);
            try { await pending; throw new Exception("Stale callback accepted"); }
            catch (IOException e) when (e.Message == "creation_time_mismatch") { }
            Require(disposed && deadline.IsCancellationRequested);
            Require(!File.Exists(Path.Combine(dir, "chart-owner")));
        }
        finally { folder.Delete(true); }
        Console.WriteLine("Selected desktop refused stale, reused, ambiguous and missed invitations.");
    }

    static async Task MissedStartup(string dir, Dictionary<string,string> running)
    {
        string state = Path.Combine(dir, "chart.yaml");
        string id = running["run_id"];
        Task<int> Wait() => HostedChart(["wait-invitation", "--session-dir", dir,
            "--expected-run-id", id, "--timeout-seconds", "10"]);

        // PID published but no receiver yet. Closing the session must end
        // the outstanding connect without waiting out the original deadline.
        FlatYaml.Write(state, running);
        var missing = Wait();
        Require(!missing.IsCompleted);
        FlatYaml.Write(state, new(running) { ["state"] = "unavailable" });
        await Refused(missing.WaitAsync(TimeSpan.FromSeconds(4)), "window closed");

        // A pipe exists but no startup callback sends its challenge. Replace
        // the process creation identity only after the client has connected.
        FlatYaml.Write(state, running);
        using var server = new NamedPipeServerStream(ChartWire.Name(Guid.Parse(id), Pid, Ticks),
            PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var connected = server.WaitForConnectionAsync(Cancellation.Token);
        var stalled = Wait();
        await connected.WaitAsync(TimeSpan.FromSeconds(4));
        FlatYaml.Write(state, new(running) { ["process_start_utc_ticks"] = Number(Ticks + 1) });
        await Refused(stalled.WaitAsync(TimeSpan.FromSeconds(4)), "session replaced");
        Require(await server.ReadAsync(new byte[1], Cancellation.Token) == 0);
        Require(!File.Exists(Path.Combine(dir, "chart-owner")));
    }

    // Exercise public chart parsing and receipt I/O against a private prepared
    // copy. Only the simulated identity and receiver run in this test process.
    static async Task SelectedDesktop(string source, string payload)
    {
        var folder = Directory.CreateTempSubdirectory("chart-wait-");
        var output = Console.Out;
        try
        {
            string dir = Path.Combine(folder.FullName, "session");
            string file = Path.Combine(folder.FullName, "invitation.yaml");
            string state = Path.Combine(dir, "chart.yaml");
            string[] selected = ["--session-dir", dir, "--invitation", file];
            Require(await HostedChart(["prepare", "--source", source, "--payload", payload,
                "--session-dir", dir, "--receiver", "true"]) == 0);
            var session = FlatYaml.Read(state);
            string id = session["run_id"];
            using var text = new StringWriter();
            Console.SetOut(text);
            var prepared = new Dictionary<string,string>(session);
            session["mode"] = "desktop";
            session["owned_process"] = "false";
            session["process_id"] = Number(Pid);
            session["process_start_utc_ticks"] = Number(Ticks);
            session["state"] = "running";
            await MissedStartup(dir, session);
            Require(text.ToString() == "");
            FlatYaml.Write(state, prepared);
            var wait = HostedChart(["wait-invitation", "--session-dir", dir, "--expected-run-id", id]);
            Require(!wait.IsCompleted);
            FlatYaml.Write(state, session);
            var log = new List<string>();
            using var receiver = new Receiver(Guid.Parse(id), log.Add);
            async Task Pump(Task task)
            {
                while (!task.IsCompleted)
                {
                    await Task.Delay(30, Cancellation.Token);
                    receiver.Poll();
                    if (receiver.Status == State.Starting) receiver.Submitted();
                    if (receiver.Drain) receiver.Finished(true);
                }
            }
            await PumpInvitation(receiver, wait);
            Require(await wait == 0 && receiver.Status == State.Invited);
            File.WriteAllText(file, text.ToString());
            Require(FlatYaml.Read(file)["state"] == "invited");
            Console.SetOut(output);
            var early = HostedChart(["stop", ..selected]);
            await Pump(early);
            await Refused(early, "refused");
            Require(receiver.Status == State.Invited);
            var attach = HostedChart(["attach", ..selected]);
            while (receiver.Status == State.Invited)
            {
                if (attach.IsCompleted) throw new Exception("Early attach exit", attach.Exception);
                await Task.Delay(30, Cancellation.Token);
                receiver.Poll();
            }
            Require(receiver.Status == State.Starting);
            receiver.Submitted();
            var duplicate = HostedChart(["attach", ..selected]);
            await Pump(duplicate);
            await Refused(duplicate, "refused");
            text.GetStringBuilder().Clear();
            Console.SetOut(text);
            var status = HostedChart(["status", ..selected]);
            await Pump(status);
            Require(await status == 0 && FlatYaml.Parse(text.ToString())["state"] == "attached");
            Console.SetOut(output);
            var stop = HostedChart(["stop", ..selected]);
            await Pump(Task.WhenAll(attach, stop));
            Require(await attach == 0 && await stop == 0 && receiver.Status == State.Detached);
            var replay = HostedChart(["attach", ..selected]);
            await Pump(replay);
            await Refused(replay, "refused");
            Require(log.SequenceEqual(["invited", "Starting", "Attached", "Draining", "Detached"]));
            Require(File.ReadAllText(state) == FlatYaml.Encode(session));
            Require(!File.Exists(Path.Combine(dir, "chart-owner")));
            File.Delete(Path.Combine(dir, "Hosted", "BepInEx", "interop", "UnityEngine.CoreModule.dll"));
            await Refused(HostedChart(["attach", ..selected]), "Unavailable chart");
        }
        finally { Console.SetOut(output); folder.Delete(true); }
        Console.WriteLine("Wait before startup, selected attach/status/stop, drain and missing interop passed.");
    }
}
