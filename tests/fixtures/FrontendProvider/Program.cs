using System.Diagnostics;
using System.Text.Json;

var directory = Environment.GetEnvironmentVariable("UGEVR_SESSION_DIRECTORY")!;
var run = Environment.GetEnvironmentVariable("UGEVR_SESSION_ID")!;
using var self = Process.GetCurrentProcess();

void Publish(string name, string text, bool stale = false)
{
    string path = Path.Combine(directory, name);
    File.WriteAllText(path + ".tmp", text);
    if (stale) File.SetLastWriteTimeUtc(path + ".tmp", DateTime.UtcNow.AddMinutes(-1));
    for (int attempt = 0; ; attempt++)
    {
        try { File.Move(path + ".tmp", path, overwrite: true); return; }
        catch (Exception error) when (attempt < 10 && error is IOException or UnauthorizedAccessException)
        { Thread.Sleep(20); }
    }
}

string Fields(params (string Key, object Value)[] values) =>
    string.Join("\n", values.Select(v => v.Key + ": " + JsonSerializer.Serialize(v.Value))) + "\n";

string Read(string path)
{
    using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    using var reader = new StreamReader(file);
    return reader.ReadToEnd();
}

if (args is ["child", var scenario])
{
    Publish("fixture-player.json", JsonSerializer.Serialize(new
    {
        pid = self.Id, ticks = self.StartTime.ToUniversalTime().Ticks, path = Environment.ProcessPath, run
    }));
    bool rendering = scenario != "partial";
    long revision = 0;
    var clock = Stopwatch.StartNew();
    try
    {
        while (clock.Elapsed < TimeSpan.FromSeconds(30) && !File.Exists(Path.Combine(directory, "fixture-release")))
        {
            var commandPath = Path.Combine(directory, "command.txt");
            if (File.Exists(commandPath))
            {
                var fields = Read(commandPath).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (fields.Contains("run_id=" + run) && fields.Contains("enabled=false"))
                {
                    rendering = false;
                    revision = long.Parse(fields.Single(line => line.StartsWith("revision="))[9..]);
                }
            }
            Publish("injector-status.yaml", Fields(("schema_version", "1"), ("run_id", run), ("process_id", self.Id),
                ("runtime", "openvr"), ("engine_ready", true), ("runtime_ready", true), ("rendering_active", rendering),
                ("acknowledged_revision", revision), ("submitted_pairs", scenario == "partial" ? 0 : 8)),
                stale: scenario == "stale-heartbeat");
            var stopPath = Path.Combine(directory, "stop-request.yaml");
            if (revision > 0 && File.Exists(stopPath))
            {
                var stop = Read(stopPath);
                if (stop.Contains("run_id: " + JsonSerializer.Serialize(run), StringComparison.Ordinal) &&
                    stop.Contains("force: \"false\"", StringComparison.Ordinal)) break;
            }
            Thread.Sleep(50);
        }
    }
    catch (Exception error) { Publish("fixture-error", error.ToString()); throw; }
    finally { Publish("fixture-exited", ""); }
}
else if (args is [var executable, var mode] && Path.IsPathFullyQualified(executable))
{
    var start = new ProcessStartInfo(mode == "wrong-player" ? Environment.ProcessPath! : executable)
    {
        UseShellExecute = false, CreateNoWindow = true,
        RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true
    };
    start.ArgumentList.Add("child");
    start.ArgumentList.Add(mode);
    using var player = Process.Start(start)!;
    Publish("fixture-provider.json", JsonSerializer.Serialize(new
    {
        pid = self.Id, ticks = self.StartTime.ToUniversalTime().Ticks, path = Environment.ProcessPath
    }));
    if (mode != "cancel")
    {
        long ticks = player.StartTime.ToUniversalTime().Ticks;
        Publish("provider.yaml", Fields(("schema_version", "1"), ("run_id", run),
            ("process_id", player.Id.ToString()), ("process_start_utc_ticks", (ticks + (mode == "stale-pid" ? 1 : 0)).ToString())));
    }
}
else throw new ArgumentException("Expected a fixture provider or child command.");
