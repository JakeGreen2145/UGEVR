using System.Diagnostics;
using UGEVR.Controller;

namespace UGEVR.Frontend;

internal static class DesktopSessionDiscovery
{
    const int BatchSize = 64;
    const int MaxCachedCompleted = 4096;

    readonly record struct CompletedStamp(long LastWriteUtcTicks, long Length);
    static readonly object CacheGate = new();
    static readonly Dictionary<string, CompletedStamp> CompletedCache = new(StringComparer.OrdinalIgnoreCase);

    internal static async IAsyncEnumerable<(string Directory, Dictionary<string, string> Receipt)> Find(
        string root, LibraryGame game, Func<bool> cancelled)
    {
        IEnumerator<string>? enumerator = null;
        try
        {
            while (true)
            {
                if (cancelled()) yield break;
                var (batch, hasMore) = await Task.Run(() =>
                {
                    enumerator ??= Directory.EnumerateDirectories(root).GetEnumerator();
                    return InspectNextBatch(enumerator, game);
                });
                foreach (var item in batch)
                {
                    if (cancelled()) yield break;
                    yield return item;
                }
                if (!hasMore) yield break;
            }
        }
        finally
        {
            enumerator?.Dispose();
        }
    }

    // A dead supervisor cannot publish cleanup_complete. Reconcile without
    // rewriting the original session or caching a mutable deployment receipt.
    internal static bool RecoveredAfterCrash(string directory, Dictionary<string, string> saved)
    {
        if (!OwnersExited(saved)) return false;
        return saved.GetValueOrDefault("prepared_mode") switch
        {
            "true" => saved.GetValueOrDefault("deployment_restored") == "not_applicable",
            "false" => !NeedsRecovery(directory, saved),
            _ => false
        };
    }

    internal static bool OwnersExited(Dictionary<string, string> saved)
    {
        if (saved.GetValueOrDefault("cleanup_complete") != "false" ||
            saved.GetValueOrDefault("schema_version") != "1" ||
            !Guid.TryParseExact(saved.GetValueOrDefault("run_id"), "D", out _) ||
            saved.GetValueOrDefault("owned_process") != "true" || saved.ContainsKey("provider_executable") ||
            !Exited("supervisor_process_id", "supervisor_start_utc_ticks") ||
            !Exited("process_id", "process_start_utc_ticks")) return false;

        return true;

        bool Exited(string idKey, string timeKey)
        {
            if (!int.TryParse(saved.GetValueOrDefault(idKey), out int pid) || pid <= 0 ||
                !long.TryParse(saved.GetValueOrDefault(timeKey), out long ticks) ||
                ticks <= 0 || ticks > DateTime.UtcNow.Ticks) return false;
            try
            {
                // A live PID, even a possible reuse, is insufficient evidence.
                using var process = Process.GetProcessById(pid);
                return process.HasExited;
            }
            catch (ArgumentException) { return true; } // No process with this PID.
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                return false;
            }
        }
    }

    // The supervisor can finish with a restoration conflict. A later manual
    // restore updates the deployment receipt, leaving session.yaml unchanged.
    static bool NeedsRecovery(string directory, Dictionary<string, string> saved)
    {
        var path = Path.Combine(directory, "deployment-receipt.yaml");
        ProfileStore.CheckPath(path);
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            // Only the top-level, flat header precedes the file list.
            var lines = new List<string>();
            while (lines.Count < 8 && reader.ReadLine() is { } line)
            {
                if (line == "files:")
                {
                    var header = FlatYaml.Parse(string.Join("\n", lines));
                    return header.GetValueOrDefault("state") != "restored" ||
                        !string.Equals(header.GetValueOrDefault("game_root"),
                            Path.GetDirectoryName(saved["executable"]), StringComparison.OrdinalIgnoreCase);
                }
                lines.Add(line);
            }
            return true;
        }
        catch (FileNotFoundException)
        {
            // A completed supervisor can refuse before deployment. With an
            // abandoned session we need positive evidence of restoration.
            return saved.GetValueOrDefault("cleanup_complete") != "true";
        }
    }

    internal static string RecoveryMessage(string directory) =>
        $"Temporary setup needs recovery. Close the game and check the deployment receipt in {directory}.";

    static (List<(string Directory, Dictionary<string, string> Receipt)> Matches, bool HasMore) InspectNextBatch(
        IEnumerator<string> enumerator, LibraryGame game)
    {
        var matches = new List<(string Directory, Dictionary<string, string> Receipt)>();
        for (int examined = 0; examined < BatchSize; ++examined)
        {
            if (!enumerator.MoveNext()) return (matches, false);
            var directory = enumerator.Current;
            if (!Guid.TryParseExact(Path.GetFileName(directory), "D", out _)) continue;
            var receipt = Path.Combine(directory, "session.yaml");
            var info = new FileInfo(receipt);
            if (!info.Exists) continue;
            ProfileStore.CheckPath(receipt);
            var stamp = new CompletedStamp(info.LastWriteTimeUtc.Ticks, info.Length);
            lock (CacheGate)
            {
                if (CompletedCache.TryGetValue(receipt, out var cached) && cached == stamp)
                    continue;
            }
            var saved = FlatYaml.Read(receipt);
            if (saved.GetValueOrDefault("cleanup_complete") == "true")
            {
                if (saved.GetValueOrDefault("prepared_mode") == "false" &&
                    saved.GetValueOrDefault("deployment_restored") != "true")
                {
                    if (string.Equals(saved.GetValueOrDefault("executable"), game.Executable, StringComparison.OrdinalIgnoreCase) &&
                        NeedsRecovery(directory, saved))
                        matches.Add((directory, saved));
                    continue;
                }
                lock (CacheGate)
                {
                    if (CompletedCache.Count >= MaxCachedCompleted) CompletedCache.Clear();
                    CompletedCache[receipt] = stamp;
                }
                continue;
            }
            if (saved.GetValueOrDefault("profile_game_id") == game.GameId &&
                string.Equals(saved.GetValueOrDefault("executable"), game.Executable, StringComparison.OrdinalIgnoreCase) &&
                !RecoveredAfterCrash(directory, saved))
                matches.Add((directory, saved));
        }
        return (matches, true);
    }
}
