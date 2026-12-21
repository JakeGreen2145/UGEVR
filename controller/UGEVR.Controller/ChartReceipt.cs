using System.Text.RegularExpressions;

namespace UGEVR.Controller;

internal static partial class ChartReceipt
{
    [GeneratedRegex(@"^(?:\S*Exception:|Shader error|Shader Unsupported: 'Unlit/Color'|\[Error\s*:)")]
    private static partial Regex ErrorLinePattern();

    [GeneratedRegex(@"^HOST_STEREO cleanup phase=Drained tick=[0-3] failedCall=none loaderError=0 failure=-2147483648 restart=None reason=0 outcome=\w+ finished=[0-3] color=-2147483648 space=-2147483648 session=-2147483648 instance=-2147483648$")]
    private static partial Regex EarlyCleanupTickZeroPattern();

    [GeneratedRegex(@"^HOST_STEREO cleanup phase=Drained tick=[0-3] failedCall=none loaderError=0 failure=-2147483648 restart=None reason=0 outcome=\w+ finished=[0-3] color=0 space=0 session=0 instance=0$")]
    private static partial Regex EarlyCleanupNonZeroPattern();

    [GeneratedRegex(@"^restored=yes drained=yes openvr=absent passes=([1-9]\d{0,2})$")]
    private static partial Regex RestoredPassesPattern();

    static string[] ReadValidatedLines(string path)
    {
        ChartFiles.CheckPath(path);
        if (new FileInfo(path).Length > 4 * 1024 * 1024) throw new IOException("Oversized chart log.");
        var lines = File.ReadAllLines(path);
        var errorPattern = ErrorLinePattern();
        for (int i = 0; i < lines.Length; i++)
            if (errorPattern.IsMatch(lines[i]))
                throw new InvalidOperationException("Player or loader error. Inspect " + path);
        return lines;
    }

    static string[] FilterLines(string[] lines, string marker)
    {
        if (marker.Length == 0)
        {
            var trimmed = new string[lines.Length];
            for (int i = 0; i < lines.Length; i++) trimmed[i] = lines[i].Trim();
            return trimmed;
        }
        var matches = new List<string>();
        for (int i = 0; i < lines.Length; i++)
        {
            int idx = lines[i].IndexOf(marker, StringComparison.Ordinal);
            if (idx >= 0) matches.Add(lines[i][(idx + marker.Length)..].Trim());
        }
        return matches.ToArray();
    }

    static string[] Lines(string path, string marker) => FilterLines(ReadValidatedLines(path), marker);

    internal static string VerifyDesktop(string directory, string run)
    {
        string loaderPath = Path.Combine(directory, "Hosted/BepInEx/LogOutput.log");
        var rawLoader = ReadValidatedLines(loaderPath);
        var log = FilterLines(rawLoader, "");
        const string marker = "CHART_RECEIVER ";

        string expectedInvited = $"{marker}{run} invited";
        string expectedExpired = $"{marker}{run} Expired";
        int receiverCount = 0;
        bool expiredPairMatches = true;
        bool hasHostStereo = false;
        bool hasCancelledBeforeBarrier = false;

        for (int i = 0; i < log.Length; i++)
        {
            string line = log[i];
            int receiverIdx = line.IndexOf(marker, StringComparison.Ordinal);
            if (receiverIdx >= 0)
            {
                ReadOnlySpan<char> slice = line.AsSpan(receiverIdx);
                if (receiverCount == 0) expiredPairMatches &= slice.SequenceEqual(expectedInvited);
                else if (receiverCount == 1) expiredPairMatches &= slice.SequenceEqual(expectedExpired);
                else expiredPairMatches = false;
                receiverCount++;
            }
            if (!hasHostStereo && line.Contains("HOST_STEREO ", StringComparison.Ordinal))
                hasHostStereo = true;
            if (!hasCancelledBeforeBarrier && line.Contains("HOST_STEREO cancelled=before_barrier", StringComparison.Ordinal))
                hasCancelledBeforeBarrier = true;
        }

        if (receiverCount == 2 && expiredPairMatches && !hasHostStereo)
        {
            VerifyPlayer(directory, rawLoader);
            throw new IOException("Desktop invitation expired before attachment. No stereo or drain confirmed.");
        }
        if (!hasCancelledBeforeBarrier)
        {
            Verify(directory, true, rawLoader);
            return Desktop(directory, run, log);
        }

        // Early lease loss is never a successful detach. Require the ordered
        // cancellation and actual cleanup, without requiring another submission.
        VerifyPlayer(directory, rawLoader);
        var events = new Queue<string>();
        string refused = $"CHART_RECEIVER {run} request_refused";
        foreach (var line in log)
        {
            int receiver = line.IndexOf("CHART_RECEIVER ", StringComparison.Ordinal);
            int stereo = line.IndexOf("HOST_STEREO ", StringComparison.Ordinal);
            if (receiver >= 0)
            {
                string entry = line[receiver..];
                if (entry != refused) events.Enqueue(entry);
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
            if (!events.TryDequeue(out var cleanup) ||
                !(cleanup.Contains("tick=0 ", StringComparison.Ordinal)
                    ? EarlyCleanupTickZeroPattern().IsMatch(cleanup)
                    : EarlyCleanupNonZeroPattern().IsMatch(cleanup)))
                throw new IOException("Early render drain unconfirmed.");
        }
        Require("HOST_STEREO cancelled=drained openvr=absent");
        Require(prefix + (lost ? "ClientLost" : "LeaseExpired"));
        if (events.Count != 0) throw new IOException("Unexpected activity after early drain.");
        return lost ? "client_lost" : "lease_expired";
    }

    internal static string Desktop(string directory, string run, string[]? preloadedLog = null)
    {
        const string marker = "CHART_RECEIVER ";
        var log = preloadedLog ?? Lines(Path.Combine(directory, "Hosted/BepInEx/LogOutput.log"), "");
        var events = new List<string>();
        string runRefused = run + " request_refused";
        string runPrefix = run + " ";
        foreach (var line in log)
        {
            int index = line.IndexOf(marker, StringComparison.Ordinal);
            if (index >= 0)
            {
                string entry = line[(index + marker.Length)..];
                if (entry == runRefused) continue;
                if (!entry.StartsWith(runPrefix, StringComparison.Ordinal)) throw new IOException("Different receiver run.");
                events.Add(entry[runPrefix.Length..]);
            }
            else if (line.Contains("HOST_STEREO ", StringComparison.Ordinal))
            {
                // Verify() checks the exact stereo sequence. Also require it to
                // fall between the corresponding receiver transitions.
                if (line.Contains("HOST_STEREO bound=", StringComparison.Ordinal)) events.Add("bound");
                if (line.Contains("HOST_STEREO waiting=", StringComparison.Ordinal)) events.Add("waiting");
                if (line.Contains("HOST_STEREO stop=", StringComparison.Ordinal)) events.Add("stop");
                if (line.Contains("HOST_STEREO restored=yes drained=yes", StringComparison.Ordinal)) events.Add("drained");
            }
        }
        bool Matches(params string[] expected)
        {
            if (events.Count != expected.Length) return false;
            for (int i = 0; i < expected.Length; i++)
                if (events[i] != expected[i]) return false;
            return true;
        }
        if (Matches("invited", "Starting", "bound", "waiting", "Attached", "Draining", "stop", "drained", "Detached")) return "detached";
        if (Matches("invited", "Starting", "bound", "waiting", "Attached", "client_lost", "Draining", "stop", "drained", "ClientLost")) return "client_lost";
        if (Matches("invited", "Starting", "bound", "waiting", "Attached", "lease_timeout", "Draining", "stop", "drained", "LeaseExpired")) return "lease_expired";
        throw new IOException("Desktop invitation, attachment or detach receipt unavailable.");
    }

    static void VerifyPlayer(string directory, string[]? rawLoaderLines = null)
    {
        var playerLines = Lines(Path.Combine(directory, "player.log"), "CHART ");
        var hostLines = rawLoaderLines != null
            ? FilterLines(rawLoaderLines, "UGEVR_HOST ")
            : Lines(Path.Combine(directory, "Hosted/BepInEx/LogOutput.log"), "UGEVR_HOST ");
        if (playerLines.Length != 2 ||
            playerLines[0] != "start 2019.4.31f1 Linear Direct3D11" ||
            playerLines[1] != "unchanged=480" ||
            hostLines.Length != 1 ||
            hostLines[0] != "inactive=opt_in_required")
            throw new InvalidOperationException("Unavailable desktop chart or conflicting camera plugin.");
    }

    internal static void Verify(string directory, bool early, string[]? rawLoaderLines = null)
    {
        var loaderLines = rawLoaderLines ?? ReadValidatedLines(Path.Combine(directory, "Hosted/BepInEx/LogOutput.log"));
        VerifyPlayer(directory, loaderLines);
        int pairs = early ? 1 : 8, tick = pairs + 2;
        var expected = new List<string> { "bound=Linear D3D11 Built-in format=28 openvr=absent" };
        for (int i = 1; i <= pairs; i++)
            expected.Add($"pair={i} generation=1 frame={i + 1} time={11111111 * i} restored=yes");
        if (early) expected.AddRange(["waiting=stop pair=1 tick=3", "stop=received"]);
        expected.Add($"cleanup phase=Drained tick={tick} failedCall=none loaderError=0 failure=-2147483648 " +
                     $"restart=None reason=0 outcome=Skipped finished={tick} color=0 space=0 session=0 instance=0");
        expected.Add($"submitted={pairs} valid={pairs} time={11111111 * pairs} error=0");
        var trace = FilterLines(loaderLines, "HOST_STEREO ");
        string lastTrace = trace.Length > 0 ? trace[^1] : "";
        var match = RestoredPassesPattern().Match(lastTrace);
        bool prefixMatches = trace.Length == expected.Count + 1;
        if (prefixMatches)
        {
            for (int i = 0; i < expected.Count; i++)
                if (trace[i] != expected[i]) { prefixMatches = false; break; }
        }
        if (!prefixMatches || !match.Success || !int.TryParse(match.Groups[1].Value, out int passes) ||
            passes < pairs + 2 || passes > 320)
        {
            string? failure = null;
            for (int i = 0; i < trace.Length; i++)
            {
                if (trace[i].StartsWith("failed=", StringComparison.Ordinal) ||
                    trace[i].StartsWith("cleanup_failed=", StringComparison.Ordinal))
                {
                    failure = trace[i];
                    break;
                }
            }
            throw new InvalidOperationException("Stereo or drain unavailable. " +
                (failure ?? "Check the hosted loader log."));
        }
    }
}
