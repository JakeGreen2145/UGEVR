using System.IO.Pipes;
using Ugevr;

namespace UGEVR.Controller;

internal static partial class Program
{
    static async Task<int> ImmediateDetach(Guid run)
    {
        using var pipe = new NamedPipeClientStream(".", ChartWire.Name(run, Pid, Ticks), PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(2000, Cancellation.Token);
        CheckServer(pipe, Pid);
        var result = await ChartWire.Request(pipe, ChartWire.Verb.Detach, () => { }, Cancellation.Token);
        return result == ChartWire.State.Draining ? 0 : 1;
    }

    static async Task StaleCommands(string root, Dictionary<string, string> current, string[] previous)
    {
        var old = FlatYaml.Read(Path.Combine(previous[1], "chart.yaml"));
        foreach (string command in new[] { "attach", "detach", "restart-attach" })
        {
            string[] target = ["--expected-run-id", old["run_id"], "--process-id", old["process_id"],
                               "--process-start-utc-ticks", old["process_start_utc_ticks"]];
            var options = new Options(command == "restart-attach" ? [..target, ..previous] : target);
            try { await ChartConnection(command, options, root, current, () => current); }
            catch (InvalidOperationException error) when (error.Message.StartsWith("Stale invitation.")) { continue; }
            throw new Exception("Old command reached replacement: " + command);
        }
    }

    static void VerifyRestartFaults(Dictionary<string, string> current, Options options)
    {
        string path = Path.Combine(options.Required("previous-session-dir"), "chart.yaml");
        var previous = FlatYaml.Read(path);
        long closed = File.GetLastWriteTimeUtc(path).Ticks;

        static void Refuse(Action action, string reason)
        {
            try { action(); }
            catch (IOException error) when (error.Message.Contains(reason)) { return; }
            throw new Exception("Expected restart refusal: " + reason);
        }

        VerifyReplacement(previous, current, closed);
        foreach (string key in new[] { "run_id", "process_id", "process_start_utc_ticks", "executable" })
        {
            var reused = new Dictionary<string, string>(current) { [key] = previous[key] };
            Refuse(() => VerifyReplacement(previous, reused, closed), "fresh session");
        }
        Refuse(() => VerifyReplacement(previous, current, Ticks), "fresh session");
        Refuse(() => VerifyReplacement(previous, current, 0), "fresh session");
        var changed = new Options(["--previous-session-dir", options.Required("previous-session-dir"),
                                   "--previous-receipt-sha256", new string('0', 64)]);
        Refuse(() => PreviousDesktop(changed, current), "receipt changed");
        foreach (string state in new[] { "matched", "creation_time_mismatch", "executable_mismatch", "unavailable" })
        {
            previousIdentity = state;
            Refuse(() => PreviousDesktop(options, current), "Previous PID");
        }
        previousIdentity = "exited";
        // Even a caller-selected digest cannot bless a failed, owned or incomplete exit.
        var scratch = Directory.CreateTempSubdirectory("restart-receipt-");
        try
        {
            string receipt = Path.Combine(scratch.FullName, "chart.yaml");
            foreach (var field in new[] { "state", "cleanup_complete", "owned_process", "exit_code",
                                          "mode", "chart_sha256", "receiver_sha256" })
            {
                FlatYaml.Write(receipt, new(previous)
                {
                    ["executable"] = Path.Combine(scratch.FullName, "Hosted", "HostedCamera.exe"),
                    [field] = "invalid"
                });
                string digest = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(receipt)));
                var bad = new Options(["--previous-session-dir", scratch.FullName, "--previous-receipt-sha256", digest]);
                Refuse(() => PreviousDesktop(bad, current), "detached, unowned");
            }
        }
        finally { scratch.Delete(true); }
        Console.WriteLine("Rejected stale run, PID, timestamps, path, changed predecessor and unconfirmed exit.");
    }
}
