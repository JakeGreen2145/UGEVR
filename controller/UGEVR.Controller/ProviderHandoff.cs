using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;

namespace UGEVR.Controller;

internal static partial class Program
{
    private static void PrepareProvider(Options options, Dictionary<string,string> session)
    {
        var path = options.Required("provider-exe");
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path) ||
            !Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Select an absolute cooperative provider executable.");
        path = Path.GetFullPath(path);
        if (path.Equals(session["executable"], StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The provider must be distinct from the player.");
        RejectReparsePoints(path);
        RejectReparsePoints(session["executable"]);
        session["owned_process"] = "false";
        session["provider_executable"] = path;
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 65536, FileOptions.SequentialScan);
        Span<byte> digest = stackalloc byte[32];
        SHA256.HashData(file, digest);
        session["provider_sha256"] = Convert.ToHexStringLower(digest);
    }

    private static FileStream PinBuild(string path, string expected)
    {
        RejectReparsePoints(path);
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 65536, FileOptions.SequentialScan);
        try
        {
            Span<byte> digest = stackalloc byte[32];
            SHA256.HashData(file, digest);
            if (!Convert.ToHexStringLower(digest).Equals(expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Executable changed after preflight.");
            return file;
        }
        catch { file.Dispose(); throw; }
    }

    // A trusted provider can exit immediately. Its PID and exit code never identify the player.
    private static async Task<Process> ProviderHandoff(ProcessStartInfo start, string directory,
        Dictionary<string,string> session, TimeSpan timeout)
    {
        var timer = Stopwatch.StartNew();
        using var playerBuild = PinBuild(session["executable"], session["executable_sha256"]);
        using var providerBuild = PinBuild(session["provider_executable"], session["provider_sha256"]);
        start.ArgumentList.Insert(0, session["executable"]);
        start.FileName = session["provider_executable"];
        // Descendants may inherit output pipes long after the provider exits.
        start.RedirectStandardOutput = start.RedirectStandardError = false;
        var path = Path.Combine(directory, "provider.yaml");
        void CheckPending()
        {
            if (File.Exists(Path.Combine(directory, "stop-request.yaml")))
                throw new InvalidOperationException("Provider handoff cancelled.");
            if (timer.Elapsed >= timeout)
                throw new TimeoutException("Provider handoff timed out before a verified injector heartbeat.");
        }
        CheckPending();
        using var provider = Process.Start(start) ?? throw new InvalidOperationException("Provider did not start.");
        var launched = provider.StartTime.ToUniversalTime().Ticks;
        session["provider_process_id"] = Number(provider.Id);
        session["provider_start_utc_ticks"] = Number(launched);
        FlatYaml.Write(SessionPath(directory), session);
        while (!File.Exists(path))
        {
            CheckPending();
            await Task.Delay(50);
        }

        var receipt = FlatYaml.Read(path);
        if (receipt.GetValueOrDefault("schema_version") != "1" || receipt.GetValueOrDefault("run_id") != session["run_id"] ||
            !int.TryParse(receipt.GetValueOrDefault("process_id"), NumberStyles.None, CultureInfo.InvariantCulture, out var pid) ||
            Number(pid) != receipt["process_id"] ||
            !long.TryParse(receipt.GetValueOrDefault("process_start_utc_ticks"), NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) ||
            !SessionStatus.ValidHandoff(provider.Id, launched, pid, ticks) || Number(ticks) != receipt["process_start_utc_ticks"])
            throw new InvalidOperationException("Invalid provider handoff identity.");

        // Validate privately so commands cannot act on a candidate before the run handshake.
        var candidate = new Dictionary<string,string>(session)
        {
            ["process_id"] = Number(pid), ["process_start_utc_ticks"] = Number(ticks)
        };
        var player = Process.GetProcessById(pid);
        try
        {
            _ = player.Handle;
            while (true)
            {
                CheckPending();
                var view = View(directory, candidate);
                if (player.HasExited || view["process_identity"] != "matched" ||
                    view["injector_status"] is "invalid" or "identity_mismatch")
                    throw new InvalidOperationException($"Provider target refused ({view["process_identity"]}, {view["injector_status"]}).");
                if (view["injector_status"] == "fresh")
                {
                    var current = FlatYaml.Read(path);
                    bool changed = current.Count != receipt.Count;
                    if (!changed)
                    {
                        foreach (var pair in receipt)
                            if (current.GetValueOrDefault(pair.Key) != pair.Value) { changed = true; break; }
                    }
                    if (changed)
                        throw new InvalidOperationException("Provider changed the handoff receipt.");
                    CheckPending();
                    return player;
                }
                await Task.Delay(50);
            }
        }
        catch { player.Dispose(); throw; }
    }
}
