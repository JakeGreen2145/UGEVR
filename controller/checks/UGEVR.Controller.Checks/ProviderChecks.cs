using System.Diagnostics;
using System.Text.Json;

internal static class ProviderChecks
{
    internal static string AppHost => Path.ChangeExtension(typeof(ProviderChecks).Assembly.Location, ".exe");
    private sealed record Player(int Pid, long Ticks, string Path, string Run);

    private static void Publish(string path, string text)
    {
        File.WriteAllText(path + ".tmp", text);
        File.Move(path + ".tmp", path);
    }

    // This observation comes from the child itself, independently of provider.yaml.
    internal static void RecordPlayer(string directory, string run)
    {
        using var self = Process.GetCurrentProcess();
        Publish(Path.Combine(directory, "observed-player.json"), JsonSerializer.Serialize(
            new Player(self.Id, self.StartTime.ToUniversalTime().Ticks, Environment.ProcessPath!, run)));
    }

    // Cooperative test provider. The player must outlive the provider and never
    // inherit the provider's redirected output handles.
    internal static int Provide(string executable, string scenario)
    {
        var directory = Environment.GetEnvironmentVariable("UGEVR_SESSION_DIRECTORY")!;
        var run = Environment.GetEnvironmentVariable("UGEVR_SESSION_ID")!;
        if (Path.GetFullPath(executable) != Path.Combine(directory + " player", Path.GetFileName(AppHost)))
            throw new InvalidOperationException("Unexpected disposable player path.");
        var start = new ProcessStartInfo(scenario == "wrong-path" ? AppHost : executable)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true
        };
        start.ArgumentList.Add("child");
        start.ArgumentList.Add("provider-fixture");
        start.ArgumentList.Add(scenario);
        using var child = Process.Start(start)!;
        var ticks = child.StartTime.ToUniversalTime().Ticks;
        Publish(Path.Combine(directory, "observed-provider.txt"), Environment.ProcessId.ToString());
        if (scenario is "missing" or "cancel") return 0;
        if (scenario == "valid") Thread.Sleep(350); // Observer sees the pending, unowned receipt.
        if (scenario == "wrong-run") run = Guid.NewGuid().ToString();
        if (scenario == "wrong-ticks") ticks++;
        Publish(Path.Combine(directory, "provider.yaml"), FormattableString.Invariant(
            $"schema_version: \"1\"\nrun_id: \"{run}\"\nprocess_id: \"{child.Id}\"\nprocess_start_utc_ticks: \"{ticks}\"\n"));
        return 0;
    }

    private static async Task WaitUntil(Func<bool> ready, string label, int seconds = 5)
    {
        var watch = Stopwatch.StartNew();
        while (!ready())
        {
            if (watch.Elapsed > TimeSpan.FromSeconds(seconds)) throw new TimeoutException(label);
            await Task.Delay(50);
        }
    }

    internal static async Task Run(string root, Func<string[], Task<(int Code, string Output)>> cli,
        Action<bool, string> require, Func<string, string, string, bool> field)
    {
        foreach (var scenario in new[] { "valid", "wrong-run", "wrong-ticks", "wrong-path", "wrong-heartbeat", "missing", "cancel" })
        {
            var directory = Path.Combine(root, scenario);
            var playerRoot = directory + " player";
            Directory.CreateDirectory(playerRoot);
            foreach (var extension in new[] { ".exe", ".dll", ".runtimeconfig.json", ".deps.json" })
            {
                var file = Path.ChangeExtension(AppHost, extension);
                File.Copy(file, Path.Combine(playerRoot, Path.GetFileName(file)));
            }
            var target = Path.Combine(playerRoot, Path.GetFileName(AppHost));
            var observed = Path.Combine(directory, "observed-player.json");
            var receipt = Path.Combine(directory, "session.yaml");
            var launch = new List<string> {
                "launch", "--session-dir", directory, "--exe", target, "--prepared", "true",
                "--provider-exe", AppHost, "--game-arg", "child", "--game-arg", "provider-fixture",
                "--game-arg", scenario, "--timeout-seconds", scenario == "missing" ? "2" : "6"
            };
            if (scenario == "cancel") launch.AddRange(["--cancel-after-seconds", "1"]);
            Process child = null;
            try
            {
                if (scenario == "valid")
                {
                    var transient = launch.ToArray();
                    transient[6] = "false";
                    var refusal = await cli(transient);
                    require(refusal.Code == 2 && refusal.Output.Contains("requires --prepared true") &&
                        !Directory.Exists(directory), "reject transient provider before any deployment");
                }
                var observer = scenario == "valid" ? cli(["wait-session", "--session-dir", directory,
                    "--exe", target, "--wait-for-render", "true", "--timeout-seconds", "5"]) : null;
                var result = await cli(launch.ToArray());
                await WaitUntil(() => File.Exists(observed), "No controlled child for " + scenario);
                var player = JsonSerializer.Deserialize<Player>(File.ReadAllText(observed));
                child = Process.GetProcessById(player.Pid);
                var provider = File.ReadAllText(Path.Combine(directory, "observed-provider.txt"));
                require(child.StartTime.ToUniversalTime().Ticks == player.Ticks &&
                        child.MainModule!.FileName == player.Path && player.Pid.ToString() != provider &&
                        player.Path == (scenario == "wrong-path" ? AppHost : target) &&
                        field(File.ReadAllText(receipt), "run_id", player.Run),
                    scenario + " independent live player identity and run");
                if (scenario == "valid")
                {
                    var selected = await observer!;
                    require(selected.Code == 0 && field(selected.Output, "process_id", player.Pid.ToString()) &&
                            field(selected.Output, "run_id", player.Run), "waiting observer selects handed-off player after rendering");
                    require(result.Code == 0 && field(result.Output, "state", "active") &&
                            field(result.Output, "provider_process_id", provider) &&
                            field(result.Output, "process_id", player.Pid.ToString()) &&
                            field(result.Output, "process_start_utc_ticks", player.Ticks.ToString()) &&
                            field(result.Output, "owned_process", "true") && field(result.Output, "injector_status", "fresh"),
                        "cooperative handoff selects the player and records the distinct provider");
                    var stop = await cli(["stop", "--session-dir", directory, "--expected-run-id", player.Run,
                                          "--force", "true", "--timeout-seconds", "4"]);
                    require(stop.Code == 0 && child.WaitForExit(2000) && field(stop.Output, "cleanup_complete", "true"),
                            "verified force stop exits the controlled player");
                }
                else
                {
                    require(scenario switch {
                        "cancel" => result.Code == 130,
                        "missing" or "wrong-heartbeat" => result.Code is 3 or 4,
                        _ => result.Code == 3
                    }, scenario + " rejected by launch, code " + result.Code);
                    await WaitUntil(() => field(File.ReadAllText(receipt), "cleanup_complete", "true"),
                                    "Supervisor did not finish " + scenario, 8);
                    var status = await cli(["status", "--session-dir", directory]);
                    require(field(status.Output, "state", "failed") && field(status.Output, "failure_kind", "provider_handoff") &&
                            field(status.Output, "owned_process", "false") && !child.HasExited,
                        scenario + " failed handoff leaves live player unowned");
                }
            }
            finally
            {
                // Never force-stop a rejected PID. Signal only this disposable child,
                // which also has a hard 15-second deadline independent of the suite.
                if (Directory.Exists(directory)) File.WriteAllText(Path.Combine(directory, "fixture-exit"), "");
                if (child != null)
                {
                    using (child)
                        if (!child.WaitForExit(4000)) throw new TimeoutException("Fixture did not exit: " + scenario);
                }
            }
        }
    }
}
