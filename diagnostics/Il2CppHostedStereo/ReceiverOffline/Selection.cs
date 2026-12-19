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
            FlatYaml.Write(state, new(current) { ["state"] = "unavailable" });
            await Refused(HostedChart(["wait-invitation", "--session-dir", dir,
                "--expected-run-id", current["run_id"]]), "window closed");
            Require(!File.Exists(Path.Combine(dir, "chart-owner")));
        }
        finally { folder.Delete(true); }
        Console.WriteLine("Selected desktop refused stale, reused, ambiguous and missed invitations.");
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
            var wait = HostedChart(["wait-invitation", "--session-dir", dir, "--expected-run-id", id]);
            Require(!wait.IsCompleted);
            session["mode"] = "desktop";
            session["owned_process"] = "false";
            session["process_id"] = Number(Pid);
            session["process_start_utc_ticks"] = Number(Ticks);
            session["state"] = "running";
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
