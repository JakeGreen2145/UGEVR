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
        if (cancelled()) yield break;
        string[] directories = await Task.Run(() =>
        {
            var matched = new List<string>();
            foreach (var directory in Directory.EnumerateDirectories(root))
                if (Guid.TryParseExact(Path.GetFileName(directory), "D", out _))
                    matched.Add(directory);
            return matched.ToArray();
        });

        for (int offset = 0; offset < directories.Length; offset += BatchSize)
        {
            if (cancelled()) yield break;
            int end = Math.Min(offset + BatchSize, directories.Length);
            var batch = await Task.Run(() => InspectBatch(directories, offset, end, game));
            foreach (var item in batch)
            {
                if (cancelled()) yield break;
                yield return item;
            }
        }
    }

    static List<(string Directory, Dictionary<string, string> Receipt)> InspectBatch(
        string[] directories, int start, int end, LibraryGame game)
    {
        var matches = new List<(string Directory, Dictionary<string, string> Receipt)>();
        for (int i = start; i < end; ++i)
        {
            var directory = directories[i];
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
                lock (CacheGate)
                {
                    if (CompletedCache.Count >= MaxCachedCompleted) CompletedCache.Clear();
                    CompletedCache[receipt] = stamp;
                }
                continue;
            }
            if (saved.GetValueOrDefault("profile_game_id") == game.GameId &&
                string.Equals(saved.GetValueOrDefault("executable"), game.Executable, StringComparison.OrdinalIgnoreCase))
                matches.Add((directory, saved));
        }
        return matches;
    }
}
