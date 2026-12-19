using System.Diagnostics;

namespace UGEVR.Controller;

internal static partial class Program
{
    private static async Task<int> HostedChart(string[] args)
    {
        if (args.Length == 0 || args[0] is "help" or "--help")
        {
            Console.WriteLine("""
                UGEVR hosted-chart prepare --source ABSOLUTE_INACTIVE_HOSTED --payload ABSOLUTE_HOSTEDSTEREO --session-dir NEW_ABSOLUTE_PATH [--receiver true]
                UGEVR hosted-chart desktop --session-dir PATH --allow-attach true
                UGEVR hosted-chart wait-invitation --session-dir PATH --expected-run-id GUID [--timeout-seconds 20]
                Wait for this prepared desktop's verified invitation without attaching.
                UGEVR hosted-chart attach|status|stop|detach --session-dir PATH --invitation ABSOLUTE_INVITED_YAML
                Save wait-invitation stdout in a private file. Stop detaches stereo and leaves the desktop running.
                UGEVR hosted-chart attach|status|stop|detach --session-dir PATH --expected-run-id GUID --process-id PID --process-start-utc-ticks TICKS
                UGEVR hosted-chart restart-attach --session-dir NEW --expected-run-id GUID --process-id PID --process-start-utc-ticks TICKS
                    --previous-session-dir OLD --previous-receipt-sha256 SHA256_OF_OLD_CHART_YAML
                Select an already running replacement desktop after the previous desktop exited.
                Attach remains connected until detach. The desktop process stays unowned.
                UGEVR hosted-chart launch --session-dir PATH --enable-stereo true --mode complete|early-stop
                UGEVR hosted-chart status --session-dir PATH
                UGEVR hosted-chart stop --session-dir PATH --expected-run-id GUID [--timeout-seconds 15]
                Launch stays in the foreground. Use another terminal for status and early stop.
                Only the pinned d967fdd chart and scripted D3D11 loader are accepted.
                """);
            return 0;
        }
        if (!OperatingSystem.IsWindows() || System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture
            != System.Runtime.InteropServices.Architecture.X64)
            throw new InvalidOperationException("Hosted chart requires a Windows x64 controller.");
        var o = new Options(args[1..]);
        string dir = ChartFiles.Absolute(o.Required("session-dir"));
        string state = Path.Combine(dir, "chart.yaml");
        string root = Path.Combine(dir, "Hosted");
        string exe = Path.Combine(root, "HostedCamera.exe");
        if (args[0] == "prepare")
        {
            o.Allow("session-dir", "source", "payload", "receiver");
            bool passive = o.Boolean("receiver", false);
            ChartFiles.Prepare(ChartFiles.Absolute(o.Required("source")), ChartFiles.Absolute(o.Required("payload")), dir, passive);
            var prepared = new Dictionary<string,string>
            {
                ["state"] = "prepared", ["chart_sha256"] = ChartFiles.Chart, ["executable"] = exe,
                ["run_id"] = Guid.NewGuid().ToString("N"), ["cleanup_complete"] = "false",
                ["process_id"] = "0", ["process_start_utc_ticks"] = "0"
            };
            if (passive) prepared["receiver_sha256"] = ChartFiles.Receiver;
            FlatYaml.Write(state, prepared);
            FlatYaml.Print(prepared);
            return 0;
        }

        Dictionary<string,string> Read()
        {
            ChartFiles.CheckPath(state);
            var data = FlatYaml.ReadHeartbeat(state, out _);
            if (data.GetValueOrDefault("chart_sha256") != ChartFiles.Chart ||
                !exe.Equals(data.GetValueOrDefault("executable"), StringComparison.OrdinalIgnoreCase) ||
                !Guid.TryParseExact(data.GetValueOrDefault("run_id"), "N", out _) ||
                !data.ContainsKey("process_id") || !data.ContainsKey("process_start_utc_ticks") || !data.ContainsKey("state"))
                throw new FormatException("Invalid hosted chart session.");
            return data;
        }

        var session = Read();
        bool desktop = args[0] == "desktop";
        bool receiver = session.GetValueOrDefault("receiver_sha256") == ChartFiles.Receiver;
        bool liveDesktop = session.GetValueOrDefault("mode") == "desktop" && session["state"] == "running";
        if (args[0] is "wait-invitation" or "attach" or "restart-attach" or "detach" ||
            (args[0] is "status" or "stop" && (liveDesktop || o.Has("invitation") ||
                o.Has("process-id") || o.Has("process-start-utc-ticks"))))
            return await ChartConnection(args[0], o, root, session, Read);
        if (desktop || args[0] == "launch")
        {
            if (desktop != receiver) throw new InvalidOperationException("Select the matching prepared chart payload.");
            string mode = "desktop";
            if (desktop)
            {
                o.Allow("session-dir", "allow-attach");
                if (!o.Boolean("allow-attach")) throw new ArgumentException("Explicit desktop receiver opt-in required.");
                session["owned_process"] = "false";
            }
            else
            {
                o.Allow("session-dir", "mode", "enable-stereo");
                mode = o.Required("mode");
                if (!o.Boolean("enable-stereo") || mode is not ("complete" or "early-stop"))
                    throw new ArgumentException("Explicit stereo opt-in and complete or early-stop mode required.");
            }
            if (session["state"] != "prepared" || Directory.EnumerateFileSystemEntries(dir).Take(3).Count() != 2)
                throw new InvalidOperationException("Use a fresh prepared chart session.");
            using var claim = new FileStream(Path.Combine(dir, "chart-owner"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
            session["mode"] = mode;
            try
            {
                ChartFiles.VerifyCopy(root, receiver: desktop);
                var start = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = root, CreateNoWindow = true };
                foreach (string arg in new[] { "-batchmode", "-force-d3d11", "-screen-fullscreen", "0",
                        "-screen-width", "800", "-screen-height", "600", "-logFile", Path.Combine(dir, "player.log") })
                    start.ArgumentList.Add(arg);
                start.Environment.Clear();
                foreach (string key in new[] { "SystemRoot", "WINDIR", "TEMP", "TMP", "USERPROFILE", "APPDATA",
                             "LOCALAPPDATA", "ProgramData", "ProgramFiles", "ProgramFiles(x86)", "USERNAME", "COMPUTERNAME" })
                    if (Environment.GetEnvironmentVariable(key) is string value) start.Environment[key] = value;
                start.Environment["PATH"] = Environment.SystemDirectory;
                if (desktop)
                {
                    start.Environment["UGEVR_CHART_DESKTOP"] = exe;
                    start.Environment["UGEVR_CHART_INVITE"] = session["run_id"];
                }
                else start.Environment["UGEVR_HOSTED_STEREO"] = exe;
                if (mode == "early-stop") start.Environment["UGEVR_CHART_STOP_ID"] = session["run_id"];
                using var child = Process.Start(start) ?? throw new InvalidOperationException("Chart could not start.");
                session["process_id"] = Number(child.Id);
                session["process_start_utc_ticks"] = Number(child.StartTime.ToUniversalTime().Ticks);
                session["state"] = "running";
                FlatYaml.Write(state, session);
                using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5));
                try { await child.WaitForExitAsync(deadline.Token); }
                catch (OperationCanceledException)
                {
                    throw new InvalidOperationException("Chart timeout. Exit and drain unconfirmed. No forced termination.");
                }
                session["exit_code"] = Number(child.ExitCode);
                if (child.ExitCode != 0) throw new InvalidOperationException("Chart exited with an error.");
                ChartFiles.VerifyCopy(root, finished: true, receiver: desktop);
                if (desktop) session["state"] = ChartReceipt.VerifyDesktop(dir, session["run_id"]);
                else
                {
                    ChartReceipt.Verify(dir, mode == "early-stop");
                    session["state"] = mode == "early-stop" ? "stopped" : "completed";
                }
                session["cleanup_complete"] = "true";
            }
            catch (Exception e)
            {
                session["state"] = "unavailable";
                session["last_error"] = e.Message;
            }
            if (desktop)
            {
                var previous = Read();
                foreach (var field in new[] { "run_id", "process_id", "process_start_utc_ticks", "receiver_sha256" })
                    if (previous.GetValueOrDefault(field) != session[field])
                        throw new IOException("Desktop receipt changed. Preserving current session.");
            }
            FlatYaml.Write(state, session);
            FlatYaml.Print(session);
            return session["state"] is "unavailable" or "client_lost" or "lease_expired" ? 3 : 0;
        }

        bool stop = args[0] == "stop";
        if (!stop && args[0] != "status") throw new ArgumentException("Unknown hosted-chart command.");
        if (stop)
        {
            o.Allow("session-dir", "expected-run-id", "timeout-seconds");
            if (!Guid.TryParse(o.Required("expected-run-id"), out var run) || run.ToString("N") != session["run_id"])
                throw new InvalidOperationException("Stale chart run ID.");
        }
        else o.Allow("session-dir");

        string identity = ProcessIdentity(session);
        session["process_identity"] = identity;
        if (session["state"] == "running" && identity != "matched")
            throw new InvalidOperationException("Cannot verify chart process: " + identity);
        bool early = session["state"] == "running" && session.GetValueOrDefault("mode") == "early-stop";
        string name = $@"Local\UGEVR.Chart.{session["run_id"]}.{session["process_id"]}";
        using var signal = early && EventWaitHandle.TryOpenExisting(name, out var handle) ? handle : null;
        if (!stop)
        {
            if (signal != null) session["state"] = signal.WaitOne(0) ? "stopping" : "ready_to_stop";
            FlatYaml.Print(session);
            return session["state"] is "unavailable" or "client_lost" or "lease_expired" ? 3 : 0;
        }

        var limit = TimeSpan.FromSeconds(o.Integer("timeout-seconds", 15, 1, 60));
        if (signal == null || ProcessIdentity(session) != "matched" || signal.WaitOne(0) || !signal.Set())
            throw new InvalidOperationException("No matching chart is ready for early stop.");
        var wait = Stopwatch.StartNew();
        while (wait.Elapsed < limit)
        {
            await Task.Delay(50);
            var final = Read();
            foreach (string field in new[] { "run_id", "process_id", "process_start_utc_ticks", "mode" })
                if (final.GetValueOrDefault(field) != session[field]) throw new InvalidOperationException("Chart ownership changed.");
            if (final["state"] == "running") continue;
            if (final["state"] == "stopped")
            {
                if (ProcessIdentity(final) != "exited" || final.GetValueOrDefault("exit_code") != "0")
                    throw new InvalidOperationException("Chart exit unconfirmed.");
                ChartReceipt.Verify(dir, true);
            }
            FlatYaml.Print(final);
            return final["state"] == "stopped" && final.GetValueOrDefault("cleanup_complete") == "true" ? 0 : 3;
        }
        throw new InvalidOperationException("Stop requested, verified drain and exit still pending.");
    }
}
