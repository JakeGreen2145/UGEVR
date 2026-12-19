using System.Text.RegularExpressions;

namespace UGEVR.Controller;

internal static class ChartReceipt
{
    static string[] Lines(string path, string marker)
    {
        ChartFiles.CheckPath(path);
        if (new FileInfo(path).Length > 4 * 1024 * 1024) throw new IOException("Oversized chart log.");
        var lines = File.ReadAllLines(path);
        if (lines.Any(line => Regex.IsMatch(line, @"^(?:\S*Exception:|Shader error|Shader Unsupported: 'Unlit/Color'|\[Error\s*:)")))
            throw new InvalidOperationException("Player or loader error. Inspect " + path);
        return lines.Where(s => s.Contains(marker, StringComparison.Ordinal))
            .Select(s => s[(s.IndexOf(marker, StringComparison.Ordinal) + marker.Length)..].Trim()).ToArray();
    }

    internal static string VerifyDesktop(string directory, string run)
    {
        var log = Lines(Path.Combine(directory, "Hosted/BepInEx/LogOutput.log"), "");
        const string marker = "CHART_RECEIVER ";
        if (log.Where(line => line.Contains(marker)).Select(line => line[line.IndexOf(marker, StringComparison.Ordinal)..])
            .SequenceEqual(new[] { $"{marker}{run} invited", $"{marker}{run} Expired" }) &&
            !log.Any(line => line.Contains("HOST_STEREO ")))
        {
            VerifyPlayer(directory);
            throw new IOException("Desktop invitation expired before attachment. No stereo or drain confirmed.");
        }
        if (!log.Any(line => line.Contains("HOST_STEREO cancelled=before_barrier")))
        {
            Verify(directory, true);
            return Desktop(directory, run);
        }

        // Early lease loss is never a successful detach. Require the ordered
        // cancellation and actual cleanup, without requiring another submission.
        VerifyPlayer(directory);
        var events = new Queue<string>();
        foreach (var line in log)
        {
            int receiver = line.IndexOf("CHART_RECEIVER ", StringComparison.Ordinal);
            int stereo = line.IndexOf("HOST_STEREO ", StringComparison.Ordinal);
            if (receiver >= 0)
            {
                string entry = line[receiver..];
                if (entry != $"CHART_RECEIVER {run} request_refused") events.Enqueue(entry);
            }
            else if (stereo >= 0) events.Enqueue(line[stereo..]);
        }
        void Require(string value)
        {
            if (!events.TryDequeue(out var entry) || entry != value)
                throw new IOException("Missing early drain evidence: " + value);
        }
        string prefix = $"CHART_RECEIVER {run} ";
        Require(prefix + "invited");
        Require(prefix + "Starting");
        bool bound = events.TryPeek(out var first) && first.StartsWith("HOST_STEREO bound=", StringComparison.Ordinal);
        if (bound)
        {
            Require("HOST_STEREO bound=Linear D3D11 Built-in format=28 openvr=absent");
            if (events.TryPeek(out var next) && next.StartsWith("HOST_STEREO pair=", StringComparison.Ordinal))
                Require("HOST_STEREO pair=1 generation=1 frame=2 time=11111111 restored=yes");
        }
        bool lost = events.TryPeek(out var reason) && reason == prefix + "client_lost";
        Require(prefix + (lost ? "client_lost" : "lease_timeout"));
        Require(prefix + "Draining");
        Require("HOST_STEREO cancelled=before_barrier owner=" + (bound ? "bound" : "none"));
        if (bound)
        {
            if (!events.TryDequeue(out var cleanup) || !Regex.IsMatch(cleanup,
                @"^HOST_STEREO cleanup phase=Drained tick=[0-3] failedCall=none loaderError=0 failure=-2147483648 " +
                @"restart=None reason=0 outcome=\w+ finished=[0-3] " +
                (cleanup.Contains("tick=0 ") ? "color=-2147483648 space=-2147483648 session=-2147483648 instance=-2147483648$" :
                    "color=0 space=0 session=0 instance=0$")))
                throw new IOException("Early render drain unconfirmed.");
        }
        Require("HOST_STEREO cancelled=drained openvr=absent");
        Require(prefix + (lost ? "ClientLost" : "LeaseExpired"));
        if (events.Count != 0) throw new IOException("Unexpected activity after early drain.");
        return lost ? "client_lost" : "lease_expired";
    }

    internal static string Desktop(string directory, string run)
    {
        const string marker = "CHART_RECEIVER ";
        var log = Lines(Path.Combine(directory, "Hosted/BepInEx/LogOutput.log"), "");
        var events = new List<string>();
        foreach (var line in log)
        {
            int index = line.IndexOf(marker, StringComparison.Ordinal);
            if (index >= 0)
            {
                string entry = line[(index + marker.Length)..];
                if (entry == run + " request_refused") continue;
                if (!entry.StartsWith(run + " ", StringComparison.Ordinal)) throw new IOException("Different receiver run.");
                events.Add(entry[(run.Length + 1)..]);
            }
            else if (line.Contains("HOST_STEREO ", StringComparison.Ordinal))
            {
                // Verify() checks the exact stereo sequence. Also require it to
                // fall between the corresponding receiver transitions.
                if (line.Contains("HOST_STEREO bound=")) events.Add("bound");
                if (line.Contains("HOST_STEREO waiting=")) events.Add("waiting");
                if (line.Contains("HOST_STEREO stop=")) events.Add("stop");
                if (line.Contains("HOST_STEREO restored=yes drained=yes")) events.Add("drained");
            }
        }
        bool Matches(params string[] expected) => events.SequenceEqual(expected);
        if (Matches("invited", "Starting", "bound", "waiting", "Attached", "Draining", "stop", "drained", "Detached")) return "detached";
        if (Matches("invited", "Starting", "bound", "waiting", "Attached", "client_lost", "Draining", "stop", "drained", "ClientLost")) return "client_lost";
        if (Matches("invited", "Starting", "bound", "waiting", "Attached", "lease_timeout", "Draining", "stop", "drained", "LeaseExpired")) return "lease_expired";
        throw new IOException("Desktop invitation, attachment or detach receipt unavailable.");
    }

    static void VerifyPlayer(string directory)
    {
        string loader = Path.Combine(directory, "Hosted/BepInEx/LogOutput.log");
        if (!Lines(Path.Combine(directory, "player.log"), "CHART ").SequenceEqual(
                new[] { "start 2019.4.31f1 Linear Direct3D11", "unchanged=480" }) ||
            !Lines(loader, "UGEVR_HOST ").SequenceEqual(new[] { "inactive=opt_in_required" }))
            throw new InvalidOperationException("Unavailable desktop chart or conflicting camera plugin.");
    }

    internal static void Verify(string directory, bool early)
    {
        VerifyPlayer(directory);
        string loader = Path.Combine(directory, "Hosted/BepInEx/LogOutput.log");
        int pairs = early ? 1 : 8, tick = pairs + 2;
        var expected = new List<string> { "bound=Linear D3D11 Built-in format=28 openvr=absent" };
        for (int i = 1; i <= pairs; i++)
            expected.Add($"pair={i} generation=1 frame={i + 1} time={11111111 * i} restored=yes");
        if (early) expected.AddRange(["waiting=stop pair=1 tick=3", "stop=received"]);
        expected.Add($"cleanup phase=Drained tick={tick} failedCall=none loaderError=0 failure=-2147483648 " +
                     $"restart=None reason=0 outcome=Skipped finished={tick} color=0 space=0 session=0 instance=0");
        expected.Add($"submitted={pairs} valid={pairs} time={11111111 * pairs} error=0");
        var trace = Lines(loader, "HOST_STEREO ");
        var match = Regex.Match(trace.LastOrDefault() ?? "", @"^restored=yes drained=yes openvr=absent passes=([1-9]\d{0,2})$");
        if (trace.Length != expected.Count + 1 || !trace.Take(expected.Count).SequenceEqual(expected) ||
            !match.Success || !int.TryParse(match.Groups[1].Value, out int passes) ||
            passes < pairs + 2 || passes > 320)
            throw new InvalidOperationException("Stereo or drain unavailable. " +
                (trace.FirstOrDefault(s => s.StartsWith("failed=") || s.StartsWith("cleanup_failed=")) ?? "Check the hosted loader log."));
    }
}
