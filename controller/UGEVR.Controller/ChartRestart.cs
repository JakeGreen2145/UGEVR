using System.Globalization;
using System.Security.Cryptography;

namespace UGEVR.Controller;

internal static partial class Program
{
    // The caller selects the immutable exit receipt as well as the new live
    // invitation. Nothing is discovered by name or inherited from the old run.
    static Dictionary<string, string> PreviousDesktop(Options options, Dictionary<string, string> current)
    {
        string directory = ChartFiles.Absolute(options.Required("previous-session-dir"));
        string root = Path.Combine(directory, "Hosted");
        string path = Path.Combine(directory, "chart.yaml");
        ChartFiles.CheckPath(path);
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length > 65536) throw new IOException("Oversized previous desktop receipt.");
        string digest = Convert.ToHexStringLower(SHA256.HashData(file));
        if (!digest.Equals(options.Required("previous-receipt-sha256"), StringComparison.OrdinalIgnoreCase))
            throw new IOException("Previous desktop receipt changed.");
        var previous = FlatYaml.Read(path);
        if (previous.GetValueOrDefault("chart_sha256") != ChartFiles.Chart ||
            previous.GetValueOrDefault("receiver_sha256") != ChartFiles.Receiver ||
            previous.GetValueOrDefault("mode") != "desktop" || previous.GetValueOrDefault("owned_process") != "false" ||
            previous.GetValueOrDefault("state") != "detached" || previous.GetValueOrDefault("cleanup_complete") != "true" ||
            previous.GetValueOrDefault("exit_code") != "0" ||
            !Path.Combine(root, "HostedCamera.exe").Equals(previous.GetValueOrDefault("executable"), StringComparison.OrdinalIgnoreCase))
            throw new IOException("Expected a detached, unowned desktop with confirmed cleanup and natural exit.");

        VerifyReplacement(previous, current, File.GetLastWriteTimeUtc(file.SafeFileHandle).Ticks);
        if (ProcessIdentity(previous) != "exited")
            throw new IOException("Previous PID still live, reused or inaccessible.");
        ChartFiles.VerifyCopy(root, finished: true, receiver: true);
        if (ChartReceipt.VerifyDesktop(directory, previous["run_id"]) != "detached")
            throw new IOException("Previous desktop detach and drain not confirmed.");
        return new()
        {
            ["previous_receipt_sha256"] = digest,
            ["previous_run_id"] = previous["run_id"],
            ["previous_process_id"] = previous["process_id"],
            ["previous_process_start_utc_ticks"] = previous["process_start_utc_ticks"]
        };
    }

    static void VerifyReplacement(Dictionary<string, string> previous, Dictionary<string, string> current, long closed)
    {
        static (Guid run, int pid, long start) Identity(Dictionary<string, string> data)
        {
            if (!Guid.TryParseExact(data.GetValueOrDefault("run_id"), "N", out var id) || id == Guid.Empty ||
                !int.TryParse(data.GetValueOrDefault("process_id"), NumberStyles.None, CultureInfo.InvariantCulture, out int pid) ||
                pid <= 0 || !long.TryParse(data.GetValueOrDefault("process_start_utc_ticks"), NumberStyles.None,
                    CultureInfo.InvariantCulture, out long ticks) || ticks <= 0)
                throw new IOException("Incomplete desktop creation identity.");
            return (id, pid, ticks);
        }
        var old = Identity(previous);
        var next = Identity(current);
        if (old.run == next.run || old.pid == next.pid ||
            string.Equals(previous["executable"], current["executable"], StringComparison.OrdinalIgnoreCase) ||
            old.start >= closed || next.start <= closed)
            throw new IOException("Restart requires a fresh session and a different PID created after the previous exit receipt.");
    }
}
