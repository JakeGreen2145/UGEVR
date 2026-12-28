using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using UGEVR.Controller;

namespace UGEVR.Frontend;

internal sealed record StoreUnityGame(string GameId, string Name, string Executable, string Store);

internal sealed record GogInstall(string Path, string? Id = null, string? Name = null);

internal static class StoreGameDiscovery
{
    const int MaxInstalls = 2048;
    const int MaxGames = 256;

    internal static StoreUnityGame[] DiscoverEpic(string manifests) =>
        Discover("Epic Games Store", Entries(manifests, "*.item").Select(ReadEpic));

    internal static StoreUnityGame[] DiscoverGog(IEnumerable<GogInstall> installs) =>
        Discover("GOG Galaxy", installs.Take(MaxInstalls).SelectMany(ReadGog));

    internal static IEnumerable<GogInstall> GogInstalls()
    {
        if (!OperatingSystem.IsWindows()) yield break;
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
            foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
                foreach (var path in ReadGogRegistry(hive, view))
                    yield return path;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    static List<GogInstall> ReadGogRegistry(RegistryHive hive, RegistryView view)
    {
        var paths = new List<GogInstall>();
        try
        {
            using var registry = RegistryKey.OpenBaseKey(hive, view);
            using var games = registry.OpenSubKey(@"Software\GOG.com\Games", writable: false);
            if (games == null) return paths;
            foreach (var name in games.GetSubKeyNames().Take(MaxInstalls))
            {
                try
                {
                    using var game = games.OpenSubKey(name, writable: false);
                    if (game?.GetValue("path", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string path)
                        paths.Add(new(path, name, game.GetValue("gameName") as string));
                }
                catch (Exception error) when (Unavailable(error)) { }
            }
        }
        catch (Exception error) when (Unavailable(error)) { }
        return paths;
    }

    static StoreUnityGame[] Discover(string store,
        IEnumerable<(string Id, string Name, string Install, string? Launch)?> entries)
    {
        var games = new List<StoreUnityGame>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            if (entry is not { } game) continue;
            try
            {
                if (!SteamGameDiscovery.IsLocalAbsolute(game.Install) || game.Id.Length is 0 or > 512 ||
                    game.Id.Any(char.IsControl) || game.Name.Length is 0 or > 160 || game.Name.Any(char.IsControl))
                    continue;
                var install = Path.GetFullPath(game.Install);
                var executable = SteamGameDiscovery.FindPlayer(install, game.Launch);
                if (executable == null || ids.Contains(game.Id) || !paths.Add(executable)) continue;
                ids.Add(game.Id);
                // Use the existing assigned profile namespace so all profile and launch flows can use
                // the same deterministic identity across reinstalls without relying on a store path.
                var digest = SHA256.HashData(Encoding.UTF8.GetBytes(store + "\n" + game.Id));
                games.Add(new("assigned:" + new Guid(digest.AsSpan(0, 16)).ToString("D"),
                    game.Name, executable, store));
                if (games.Count == MaxGames) break;
            }
            catch (Exception error) when (Unavailable(error)) { }
        }
        return games.ToArray();
    }

    static (string, string, string, string?)? ReadEpic(string file)
    {
        try
        {
            using var item = ReadJson(file);
            var root = item.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                root.TryGetProperty("bIsIncompleteInstall", out var incomplete) && incomplete.ValueKind != JsonValueKind.False ||
                Text(root, "AppName") is not { Length: > 0 } app ||
                Text(root, "MainGameAppName") is { Length: > 0 } main && main != app ||
                Text(root, "InstallLocation") is not { } install ||
                Text(root, "LaunchExecutable") is not { Length: > 0 } launch ||
                Text(root, "DisplayName") is not { } name)
                return null;
            if (Path.IsPathRooted(launch) || launch.Contains(':') ||
                launch.Split(['/', '\\']).Any(segment => segment is ".." or "")) return null;
            return (app, name.Trim(), install, launch);
        }
        catch (Exception error) when (Unavailable(error)) { return null; }
    }

    static IEnumerable<(string, string, string, string?)?> ReadGog(GogInstall install)
    {
        var manifests = Entries(install.Path, "goggame-*.info");
        foreach (var file in manifests.Take(64))
        {
            var game = ReadGogInfo(file, install.Path);
            if (game != null && (install.Id == null || game.Value.Item1 == install.Id)) yield return game;
        }
        if (manifests.Length == 0 && GogId(install.Id) && install.Name is { } name)
            yield return (install.Id!, name.Trim(), install.Path, null);
    }

    static bool GogId(string? id) => id is { Length: > 0 and <= 20 } &&
        id[0] != '0' && id.All(char.IsAsciiDigit);

    static (string, string, string, string?)? ReadGogInfo(string file, string install)
    {
        try
        {
            using var item = ReadJson(file);
            var root = item.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("gameId", out var key))
                return null;
            var id = key.ValueKind == JsonValueKind.Number ? key.GetRawText() : Text(root, "gameId");
            if (!GogId(id) ||
                !string.Equals(Path.GetFileName(file), $"goggame-{id}.info", StringComparison.OrdinalIgnoreCase) ||
                Text(root, "name") is not { } name)
                return null;
            return (id!, name.Trim(), install, null);
        }
        catch (Exception error) when (Unavailable(error)) { return null; }
    }

    static string? Text(JsonElement root, string key) =>
        root.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    static string[] Entries(string path, string pattern)
    {
        try
        {
            if (!SteamGameDiscovery.IsLocalAbsolute(path)) return [];
            ProfileStore.CheckPath(path);
            return Directory.EnumerateFiles(path, pattern).Take(MaxInstalls).ToArray();
        }
        catch (Exception error) when (Unavailable(error)) { return []; }
    }

    static JsonDocument ReadJson(string path)
    {
        ProfileStore.CheckPath(path);
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (input.Length > 256 * 1024) throw new FormatException("Store metadata exceeds its limit.");
        var bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1) throw new FormatException("Store metadata changed during inspection.");
        var json = bytes.AsMemory();
        if (bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf })) json = json[3..];
        return JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
    }

    static bool Unavailable(Exception error) => SteamGameDiscovery.Unavailable(error) || error is JsonException;
}
