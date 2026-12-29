using System.Diagnostics;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using UGEVR.Controller;

static class DesktopLaunchLifecycle
{
    sealed class App : IAsyncDisposable
    {
        readonly Process process;
        readonly HttpClient client = new() { Timeout = TimeSpan.FromSeconds(70) };

        internal App(string controller, string data)
        {
            var start = new ProcessStartInfo(Path.Combine(controller, "UGEVR.Frontend.exe"))
                { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
            foreach (string arg in new[] { "desktop", "--no-open", "--data-root", data, "--steam-root", Path.Combine(data, "empty-steam") })
                start.ArgumentList.Add(arg);
            process = Process.Start(start)!;
            string line = process.StandardOutput.ReadLine() ?? throw new IOException("Desktop did not start.");
            var uri = new Uri(line.Split(' ')[^1]);
            client.BaseAddress = uri;
            client.DefaultRequestHeaders.Add("X-UGEVR-Token", uri.Query["?token=".Length..]);
            _ = process.StandardOutput.ReadToEndAsync();
        }

        internal Task<JsonElement> Get(string path) => client.GetFromJsonAsync<JsonElement>("/api/" + path);

        internal async Task<JsonElement> Post(string path, object value, bool expectSuccess = true)
        {
            using var body = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json");
            using var response = await client.PostAsync("/api/" + path, body);
            if (response.IsSuccessStatusCode != expectSuccess)
                throw new IOException(path + " failed " + await response.Content.ReadAsStringAsync());
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                if (!process.HasExited) await Post("quit", new { });
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            }
            finally
            {
                if (!process.HasExited) process.Kill();
                process.Dispose();
                client.Dispose();
            }
        }
    }

    static async Task Main(string[] args)
    {
        var controller = Path.GetFullPath(args[0]);
        var data = Path.GetFullPath(args[1]);
        var player = Path.GetFullPath(args[2]);
        var sessions = Path.Combine(data, "sessions");
        var original = Inventory(player);
        const string inspect = "game/steam:100/inspect";
        const string game = "steam:100";
        await using var app = new App(controller, data);
        try
        {
            await app.Post("library/select", new { game_id = game });
            var review = await app.Get(inspect);
            Check(review.GetProperty("executable").GetString() == Path.Combine(player, "Example.exe") &&
                review.GetProperty("temporary_setup").GetBoolean(), "review identifies player and temporary setup");
            await app.Post("launch", new { game_id = game, review_id = "unreviewed" }, false);
            Check(!Directory.Exists(sessions) && original.SequenceEqual(Inventory(player)), "invalid review never writes game files");

            var directories = new HashSet<string>();
            var runs = new HashSet<string>();
            for (int attempt = 0; attempt <= 2; attempt++)
            {
                string units = attempt == 2 ? "3" : "2";
                review = await app.Get(inspect);
                Check(review.GetProperty("settings").EnumerateArray().Any(s =>
                    s.GetProperty("name").GetString() == "Tracking.UnitsPerMeter" && s.GetProperty("value").GetString() == units),
                    "personal setting appears before approval");
                var launch = app.Post("launch", new { game_id = game, review_id = review.GetProperty("review_id").GetString() }, attempt != 0);
                await Until(() => Directory.Exists(sessions) && Directory.GetDirectories(sessions)
                    .Any(d => !directories.Contains(d) && File.Exists(Path.Combine(d, "injector-status.yaml"))));
                var dir = Directory.GetDirectories(sessions).Single(d => directories.Add(d));
                var receipt = Path.Combine(dir, "session.yaml");
                var heartbeat = Path.Combine(dir, "injector-status.yaml");
                if (attempt != 0)
                {
                    await using var reopened = new App(controller, data);
                    var blocked = await reopened.Get(inspect);
                    Check(!blocked.GetProperty("preflight_ready").GetBoolean(), "reopened desktop blocks duplicate launch");
                    File.WriteAllText(Path.Combine(dir, "fixture-render"), "");
                    await launch;
                    await Until(() => FlatYaml.Read(receipt).GetValueOrDefault("state") == "active");
                    var active = FlatYaml.Read(receipt);
                    string run = active["run_id"];
                    Check(runs.Add(run) && active["owned_process"] == "true" && active["prepared_mode"] == "false" &&
                        active["profile_game_id"] == game && active["requested_Tracking_UnitsPerMeter"] == units,
                        "fresh session uses the approved game and profile");
                    Check(File.Exists(Path.Combine(player, "winhttp.dll")) &&
                        File.Exists(Path.Combine(player, "BepInEx/plugins/UnityVRInjector/UnityVRInjector.dll")),
                        "temporary deployment is present during play");
                    foreach (var window in new[] { app, reopened })
                    {
                        var status = await window.Get("session");
                        Check(status.GetProperty("submitted_pairs").GetUInt64() > 0 &&
                            status.GetProperty("run_id").GetString() == run, "both windows observe matching stereo submissions");
                    }
                    if (attempt == 1)
                    {
                        await app.Post("profile/" + game, new { setting = "Tracking.UnitsPerMeter", value = "3" });
                        var plan = await app.Post("session/command", new { operation = "preview", run_id = run, revision = "0" });
                        Check(plan.GetProperty("changes").GetString()!.Contains("2 → 3") && !File.Exists(Path.Combine(dir, "command.txt")),
                            "preview compares values without applying them");
                        await app.Post("session/command", new { operation = "apply", run_id = run,
                            revision = "0", digest = plan.GetProperty("digest").GetString() });
                        var sample = FlatYaml.Read(heartbeat);
                        Check(sample["acknowledged_revision"] == "1" && sample["live_Tracking_UnitsPerMeter"] == "3",
                            "one live change is acknowledged");
                    }
                }
                File.WriteAllText(Path.Combine(dir, "fixture-exit"), "");
                await launch;
                await Until(() => FlatYaml.Read(receipt).GetValueOrDefault("cleanup_complete") == "true");
                Check(FlatYaml.Read(receipt)["deployment_restored"] == "true" && original.SequenceEqual(Inventory(player)),
                    "supervisor restores the original player and save");
            }
        }
        catch
        {
            Directory.CreateDirectory(sessions);
            File.WriteAllText(Path.Combine(sessions, "fixture-abort"), "");
            throw;
        }
    }

    static async Task Until(Func<bool> ready)
    {
        var elapsed = Stopwatch.StartNew();
        while (!ready())
        {
            if (elapsed.Elapsed > TimeSpan.FromSeconds(55)) throw new TimeoutException("Waiting for the synthetic player.");
            await Task.Delay(75);
        }
    }

    static string[] Inventory(string root) => Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories)
        .Order().Select(path => Path.GetRelativePath(root, path) + (Directory.Exists(path) ? "/" :
            ":" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))))).ToArray();

    static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        Console.WriteLine("PASS " + message);
    }
}
