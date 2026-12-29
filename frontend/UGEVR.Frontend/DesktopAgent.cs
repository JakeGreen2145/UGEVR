using System.Diagnostics;
using System.Text.Json;
using UGEVR.Controller;

namespace UGEVR.Frontend;

// The browser supplies a run ID, never a session directory or a process command.
internal sealed class DesktopAgent : IDisposable
{
    readonly object gate = new();
    Process? bridge;
    string? bridgeRun;
    string? notice;
    bool closed;

    internal sealed record Target(string Directory, string Run, string Profiles, string GameId);

    static (string Command, string[] Args) Controller(Target target, string operation)
    {
        var executable = Path.Combine(AppContext.BaseDirectory, "UGEVR.Controller.exe");
        string[] args = [operation, "--session-dir", target.Directory, "--storage-root", target.Profiles,
            "--game-id", target.GameId];
        return File.Exists(executable) ? (executable, args) :
            ("dotnet", [Path.Combine(AppContext.BaseDirectory, "UGEVR.Controller.dll"), ..args]);
    }

    static string? Field(JsonElement? element, string name) =>
        element is { ValueKind: JsonValueKind.Object } row && row.TryGetProperty(name, out var property) &&
        property.ValueKind == JsonValueKind.String ? property.GetString() : null;

    internal object Snapshot(Target target)
    {
        var files = new AgentSessionFiles(target.Directory);
        var context = files.ReadContext();
        var status = files.ReadState();
        var selection = context is { ValueKind: JsonValueKind.Object } fields &&
            fields.TryGetProperty("selected_object", out var selected) ? selected : default;
        var rows = files.RecentChat(true).Select(row => (Row: row, User: true))
            .Concat(files.RecentChat(false).GroupBy(row => Field(row, "id")).Select(group => (Row: group.Last(), User: false)))
            .OrderBy(item => DateTimeOffset.TryParse(Field(item.Row, "timestamp_utc"), out var date) ? date : DateTimeOffset.MinValue)
            .TakeLast(150).Select(item => new {
                author = item.User ? Field(item.Row, "source") ?? "User" : Field(item.Row, "role") ?? "Agent",
                text = Field(item.Row, "text") ?? ""
            }).ToArray();
        var (command, args) = Controller(target, "mcp");
        lock (gate)
        {
            return new
            {
                rows, running = bridge != null, selection = Field(selection, "hierarchy_path") ?? Field(selection, "name"),
                eye = files.LatestEyePath(),
                status = bridgeRun != null && bridgeRun != target.Run ? "Local agent belongs to another session." :
                    notice ?? Field(status, "agent_activity") ?? Field(status, "agent_state") ?? "Idle",
                config = new { mcpServers = new { ugevr = new { command, args } } }
            };
        }
    }

    internal static byte[] ReadEye(Target target)
    {
        var path = new AgentSessionFiles(target.Directory).LatestEyePath() ?? throw new IOException("No eye capture available.");
        using var stream = File.OpenRead(path);
        if (stream.Length is < 24 or > 12 * 1024 * 1024) throw new IOException("Invalid eye capture size.");
        byte[] data = new byte[(int)stream.Length];
        stream.ReadExactly(data);
        int width = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(16));
        int height = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(20));
        if (width is < 1 or > 8192 || height is < 1 or > 8192) throw new IOException("Invalid eye capture dimensions.");
        return data;
    }

    internal void Action(Target target, string operation, string? provider, string? message, bool includeEyes)
    {
        lock (gate)
        {
            if (closed) throw new InvalidOperationException("Desktop is closing.");
            if (operation == "send")
            {
                new AgentSessionFiles(target.Directory).SendDesktopMessage(message ?? "", includeEyes);
                return;
            }
            if (operation == "stop")
            {
                if (bridgeRun != target.Run) throw new InvalidOperationException("No agent for this session.");
                Stop();
                return;
            }
            if (operation != "start" || provider is not ("openai" or "anthropic"))
                throw new ArgumentException("Unknown agent command or provider.");
            if (bridge != null) throw new InvalidOperationException("A local agent is already running.");
            var (command, args) = Controller(target, "agent");
            var start = new ProcessStartInfo(command)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardError = true
            };
            foreach (var arg in args) start.ArgumentList.Add(arg);
            foreach (var arg in new[] { "--provider", provider, "--stop-on-stdin-eof", "true" }) start.ArgumentList.Add(arg);
            bridge = Process.Start(start) ?? throw new IOException("Agent did not start.");
            bridgeRun = target.Run;
            notice = null;
            _ = Observe(bridge);
        }
    }

    async Task Observe(Process child)
    {
        var errors = child.StandardError.ReadToEndAsync();
        await child.WaitForExitAsync();
        var detail = (await errors).Trim();
        lock (gate)
        {
            notice = child.ExitCode == 0 ? "Local agent stopped." : detail.Length > 0 ? detail : "Agent failed to start.";
            child.Dispose();
            bridge = null;
            bridgeRun = null;
        }
    }

    internal void RetainOnly(string? run)
    {
        lock (gate) if (bridgeRun != run) Stop();
    }

    void Stop()
    {
        if (bridge == null) return;
        try { bridge.StandardInput.Close(); }
        catch (IOException) { }
        notice = "Stopping agent…";
    }

    public void Dispose()
    {
        lock (gate)
        {
            closed = true;
            Stop();
        }
    }
}
