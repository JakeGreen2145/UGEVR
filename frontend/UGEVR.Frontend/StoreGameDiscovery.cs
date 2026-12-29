using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32;

namespace UGEVR.Frontend;

internal sealed record StoreUnityGame(string GameId, string Name, string Executable, string Store);

internal sealed record GogInstall(string Path, string? Id = null, string? Name = null);

internal static class StoreGameDiscovery
{
    const int MaxInstalls = 2048;
    const int MaxGames = 256;

    internal static StoreUnityGame[] DiscoverEpic()
    {
        var manifestOverride = Environment.GetEnvironmentVariable("UGEVR_EPIC_MANIFESTS");
        if (!string.IsNullOrWhiteSpace(manifestOverride)) return DiscoverEpic(manifestOverride);
        var manifests = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Epic", "EpicGamesLauncher", "Data", "Manifests");
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "com.epicgames.eglv2");
        if (OperatingSystem.IsWindows())
        {
            try
            {
                using var launcher = Registry.CurrentUser.OpenSubKey(@"Software\Epic Games\EpicGamesLauncher");
                if (launcher?.GetValue("AppDataPath") is string path && SteamGameDiscovery.IsDiscoveryPath(path))
                    root = path;
            }
            catch (Exception error) when (Unavailable(error)) { }
        }
        return DiscoverEpic(manifests, Path.Combine(root, "installations.jsonl"));
    }

    internal static StoreUnityGame[] DiscoverEpic(string manifests, string? installations = null) =>
        Discover("Epic Games Store", Entries(manifests, "*.item").Select(ReadEpic).Select(FindStorePlayer)
            .Concat(ReadEpicInstallations(installations)));

    internal static StoreUnityGame[] DiscoverGog(IEnumerable<GogInstall> installs) =>
        Discover("GOG Galaxy", installs.Take(MaxInstalls).SelectMany(ReadGog).Select(FindStorePlayer));

    internal static StoreUnityGame[] DiscoverXbox() =>
        DiscoverXbox(XboxRoots(DriveInfo.GetDrives().Where(drive => drive.DriveType == DriveType.Fixed)
            .Select(drive => drive.Name)));

    internal static StoreUnityGame[] DiscoverXbox(IEnumerable<string> roots) =>
        Discover("Xbox", roots.Where(SteamGameDiscovery.IsDiscoveryPath).Select(Path.GetFullPath)
            .Select(Path.TrimEndingDirectorySeparator).Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaxInstalls).SelectMany(XboxFolders).Take(MaxInstalls).Select(ReadXbox));

    internal static IEnumerable<string> XboxRoots(IEnumerable<string> drives)
    {
        foreach (var drive in drives)
        {
            if (!SteamGameDiscovery.IsDiscoveryPath(drive)) continue;
            foreach (var folder in ReadGamingRoot(Path.Combine(drive, ".GamingRoot")))
                yield return Path.Combine(drive, folder);
            yield return Path.Combine(drive, "XboxGames");
        }
    }

    static string[] ReadGamingRoot(string file)
    {
        try
        {
            if (!File.Exists(file)) return [];
            var bytes = ReadMetadata(file, 8192);
            // Four magic bytes and a 32-bit field precede the UTF-16LE paths.
            if (bytes.Length < 10 || bytes.Length % 2 != 0 || !bytes.AsSpan().StartsWith("RGBX"u8))
                return [];
            var paths = new UnicodeEncoding(false, false, true).GetString(bytes, 8, bytes.Length - 8);
            return paths.Split('\0').Select(path => path.StartsWith('\\') ? path[1..] : path)
                .Where(SteamGameDiscovery.IsRelativeDiscoveryPath).ToArray();
        }
        catch (Exception error) when (Unavailable(error)) { return []; }
    }

    static string[] XboxFolders(string root)
    {
        try { return Directory.EnumerateDirectories(root).Take(MaxInstalls).ToArray(); }
        catch (Exception error) when (Unavailable(error)) { return []; }
    }

    static (string Id, string Name, string Executable)? ReadXbox(string folder)
    {
        try
        {
            var content = Path.Combine(folder, "Content");
            var install = Directory.Exists(content) ? content : folder;
            var configPath = Path.Combine(install, "MicrosoftGame.config");
            var manifestPath = Path.Combine(install, "AppxManifest.xml");
            if (install == folder && !File.Exists(configPath) && !File.Exists(manifestPath)) return null;

            var config = ReadXboxXml(configPath);
            var manifest = ReadXboxXml(manifestPath);
            if (install != folder)
            {
                config ??= ReadXboxXml(Path.Combine(folder, "MicrosoftGame.config"));
                manifest ??= ReadXboxXml(Path.Combine(folder, "AppxManifest.xml"));
            }
            var configuredExe = Child(Child(config, "ExecutableList"), "Executable") ?? Child(config, "Executable");
            var launch = (string?)configuredExe?.Attribute("Name");
            var executable = SteamGameDiscovery.FindPlayer(install, launch);
            if (executable == null && install != folder &&
                (File.Exists(Path.Combine(folder, "MicrosoftGame.config")) ||
                 File.Exists(Path.Combine(folder, "AppxManifest.xml"))))
                executable = SteamGameDiscovery.FindPlayer(folder, launch);
            if (executable == null) return null;

            var name = DisplayName((string?)Child(config, "ShellVisuals")?.Attribute("DefaultDisplayName"))
                ?? DisplayName(Child(Child(manifest, "Properties"), "DisplayName")?.Value)
                ?? UnityProductName(executable) ?? Path.GetFileName(folder);
            var identity = Child(manifest, "Identity") ?? Child(config, "Identity");
            var package = (string?)identity?.Attribute("Name");
            var publisher = (string?)identity?.Attribute("Publisher");
            var id = string.IsNullOrWhiteSpace(package)
                ? "path:" + folder : "package:" + package + "|" + publisher;
            return (id.ToUpperInvariant(), name, executable);
        }
        catch (Exception error) when (Unavailable(error)) { return null; }
    }

    static XElement? Child(XElement? element, string name) =>
        element?.Elements().FirstOrDefault(child => child.Name.LocalName == name);

    static XElement? ReadXboxXml(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var input = new MemoryStream(ReadMetadata(path, 256 * 1024));
            using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
            return XDocument.Load(reader).Root;
        }
        catch (Exception error) when (Unavailable(error)) { return null; }
    }

    static string? UnityProductName(string executable)
    {
        var path = Path.Combine(Path.GetDirectoryName(executable)!,
            Path.GetFileNameWithoutExtension(executable) + "_Data", "app.info");
        try
        {
            if (!File.Exists(path)) return null;
            using var reader = new StreamReader(new MemoryStream(ReadMetadata(path, 8192)));
            _ = reader.ReadLine(); // Unity writes the company name on the first line.
            return DisplayName(reader.ReadLine());
        }
        catch (Exception error) when (Unavailable(error)) { return null; }
    }

    static string? DisplayName(string? value)
    {
        var name = value?.Trim();
        return name is { Length: > 0 and <= 160 } && !name.Any(char.IsControl) &&
            !name.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase) ? name : null;
    }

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
        IEnumerable<(string Id, string Name, string Executable)?> entries)
    {
        var games = new List<StoreUnityGame>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            if (entry is not { } game) continue;
            if (ids.Contains(game.Id) || !paths.Add(game.Executable)) continue;
            ids.Add(game.Id);
            // Use the assigned profile namespace with a deterministic ID derived from store metadata.
            var digest = SHA256.HashData(Encoding.UTF8.GetBytes(store + "\n" + game.Id));
            games.Add(new("assigned:" + new Guid(digest.AsSpan(0, 16)).ToString("D"),
                game.Name, game.Executable, store));
            if (games.Count == MaxGames) break;
        }
        return games.ToArray();
    }

    static (string Id, string Name, string Executable)? FindStorePlayer(
        (string Id, string Name, string Install, string? Launch)? entry)
    {
        if (entry is not { } game || !SteamGameDiscovery.IsDiscoveryPath(game.Install) ||
            game.Id.Length is 0 or > 512 || game.Id.Any(char.IsControl) ||
            game.Name.Length is 0 or > 160 || game.Name.Any(char.IsControl)) return null;
        try
        {
            var executable = SteamGameDiscovery.FindPlayer(Path.GetFullPath(game.Install), game.Launch);
            return executable == null ? null : (game.Id, game.Name, executable);
        }
        catch (Exception error) when (Unavailable(error)) { return null; }
    }

    static IEnumerable<(string Id, string Name, string Executable)?> ReadEpicInstallations(string? path)
    {
        if (path == null || !SteamGameDiscovery.IsDiscoveryPath(path)) yield break;
        byte[] bytes;
        try { bytes = ReadMetadata(path, 8 * 1024 * 1024); }
        catch (Exception error) when (Unavailable(error)) { yield break; }

        // EGL v2 starts with a format/version record, followed by one install per line.
        using var reader = new StreamReader(new MemoryStream(bytes));
        int count;
        try
        {
            using var header = JsonDocument.Parse(reader.ReadLine() ?? "");
            var root = header.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number ||
                !version.TryGetInt32(out var number) || number != 1 ||
                !root.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Number ||
                !entries.TryGetInt32(out count)) yield break;
        }
        catch (JsonException) { yield break; }
        for (int i = 0; i < Math.Min(count, MaxInstalls) && reader.ReadLine() is { } line; i++)
        {
            if (line.Length is 0 or > 256 * 1024) continue;
            yield return ReadEpicInstallation(line);
        }
    }

    static (string Id, string Name, string Executable)? ReadEpicInstallation(string line)
    {
        try
        {
            using var document = JsonDocument.Parse(line, new JsonDocumentOptions { MaxDepth = 16 });
            var item = document.RootElement;
            if (item.ValueKind != JsonValueKind.Object ||
                !item.TryGetProperty("complete", out var complete) || complete.ValueKind != JsonValueKind.True ||
                !string.Equals(Text(item, "platform"), "Windows", StringComparison.OrdinalIgnoreCase) ||
                Text(item, "artifactId") is not { Length: > 0 } id ||
                Text(item, "dir") is not { } install ||
                Text(item, "launchExecutable") is not { } launch ||
                !SteamGameDiscovery.IsRelativeDiscoveryPath(launch)) return null;
            var display = DisplayName(Text(item, "displayName"));
            var name = display ?? Path.GetFileName(Path.TrimEndingDirectorySeparator(install));
            if (FindStorePlayer((id, name, install, launch)) is not { } game) return null;
            return (game.Id, display ?? UnityProductName(game.Executable) ?? game.Name, game.Executable);
        }
        catch (Exception error) when (Unavailable(error)) { return null; }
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
            if (!SteamGameDiscovery.IsRelativeDiscoveryPath(launch)) return null;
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
            if (!SteamGameDiscovery.IsDiscoveryPath(path)) return [];
            return Directory.EnumerateFiles(path, pattern).Take(MaxInstalls).ToArray();
        }
        catch (Exception error) when (Unavailable(error)) { return []; }
    }

    static JsonDocument ReadJson(string path)
    {
        var bytes = ReadMetadata(path, 256 * 1024);
        var json = bytes.AsMemory();
        if (bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf })) json = json[3..];
        return JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
    }

    static byte[] ReadMetadata(string path, int limit)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        var length = input.Length;
        if (length > limit) throw new FormatException("Store metadata exceeds its limit.");
        var bytes = new byte[(int)length];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1) throw new FormatException("Store metadata changed during inspection.");
        return bytes;
    }

    static bool Unavailable(Exception error) => SteamGameDiscovery.Unavailable(error) || error is JsonException or XmlException;
}
