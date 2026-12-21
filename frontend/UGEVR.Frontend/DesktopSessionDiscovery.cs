using UGEVR.Controller;

namespace UGEVR.Frontend;

internal static class DesktopSessionDiscovery
{
    internal static async IAsyncEnumerable<(string Directory, Dictionary<string, string> Receipt)> Find(
        string root, LibraryGame game, Func<bool> cancelled)
    {
        const int batchSize = 64;
        int examined = 0;
        foreach (var directory in Directory.EnumerateDirectories(root))
        {
            if (examined++ == batchSize)
            {
                examined = 1;
                await Task.Yield();
            }
            if (cancelled()) yield break;
            var receipt = Path.Combine(directory, "session.yaml");
            if (!Guid.TryParseExact(Path.GetFileName(directory), "D", out _) || !File.Exists(receipt)) continue;
            ProfileStore.CheckPath(receipt);
            var saved = FlatYaml.Read(receipt);
            if (saved.GetValueOrDefault("cleanup_complete") != "true" &&
                saved.GetValueOrDefault("profile_game_id") == game.GameId &&
                string.Equals(saved.GetValueOrDefault("executable"), game.Executable, StringComparison.OrdinalIgnoreCase))
                yield return (directory, saved);
        }
    }
}
