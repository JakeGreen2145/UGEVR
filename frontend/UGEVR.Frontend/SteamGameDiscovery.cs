using System.Buffers;
using System.Globalization;
using System.IO.Enumeration;
using System.Text;

namespace UGEVR.Frontend;

internal sealed record SteamUnityGame(uint AppId, string Name, string Executable, string ArtworkRoot)
{
    internal string GameId => "steam:" + AppId.ToString(CultureInfo.InvariantCulture);
}

internal static class SteamGameDiscovery
{
    const int MaxLibraries = 32, MaxManifests = 2048;
    const int MaxDirectoriesPerGame = 64, MaxEntriesPerDirectory = 512;
    static readonly UTF8Encoding StrictUtf8 = new(false, true);
    static readonly EnumerationOptions AllEntries = new() { AttributesToSkip = FileAttributes.None, IgnoreInaccessible = false };
    static readonly char[] Separators = ['/', '\\'];
    static readonly SearchValues<char> InvalidDirNameChars = SearchValues.Create(
        Path.GetInvalidFileNameChars().Concat(['/', '\\', ':']).Distinct().ToArray());

    internal static SteamUnityGame[] Discover(string? steamRoot, Func<string, string>? mapLibrary = null,
        Action<SteamUnityGame>? onDetected = null, CancellationToken token = default)
    {
        if (steamRoot == null || !IsDiscoveryPath(steamRoot)) return [];
        var games = new List<SteamUnityGame>();
        var ids = new HashSet<uint>();
        var executables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var libraries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var root = Path.GetFullPath(steamRoot);
            if (!Directory.Exists(root)) return [];
            libraries.Add(root);
            try
            {
                var folders = ReadFields(Path.Combine(root, "steamapps", "libraryfolders.vdf"), 1024 * 1024);
                if (folders.GetValueOrDefault("libraryfolders") is Dictionary<string, object> entries)
                    foreach (var entry in entries)
                    {
                        if (libraries.Count >= MaxLibraries) break;
                        if (!uint.TryParse(entry.Key, NumberStyles.None, CultureInfo.InvariantCulture, out _)) continue;
                        var path = entry.Value is Dictionary<string, object> folder ? Get(folder, "path") : entry.Value as string;
                        if (path == null || !IsDiscoveryPath(path)) continue;
                        var library = mapLibrary?.Invoke(path) ?? path;
                        if (IsDiscoveryPath(library)) libraries.Add(Path.GetFullPath(library));
                    }
            }
            catch (Exception error) when (Unavailable(error)) { }
            foreach (var library in libraries)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var apps = Path.Combine(library, "steamapps");
                    foreach (var manifest in Directory.EnumerateFiles(apps, "appmanifest_*.acf").Take(MaxManifests))
                    {
                        token.ThrowIfCancellationRequested();
                        if (games.Count == DesktopLibraryStore.MaxGames) return games.ToArray();
                        var game = ReadGame(manifest, apps, root);
                        if (game != null && !ids.Contains(game.AppId) && executables.Add(game.Executable))
                        {
                            ids.Add(game.AppId);
                            games.Add(game);
                            onDetected?.Invoke(game);
                        }
                    }
                }
                catch (Exception error) when (Unavailable(error)) { }
            }
        }
        catch (Exception error) when (Unavailable(error)) { }
        return games.ToArray();
    }

    internal static bool TryAppId(string? text, out uint id) =>
        uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out id) &&
        id != 0 && text == id.ToString(CultureInfo.InvariantCulture);

    static SteamUnityGame? ReadGame(string manifest, string apps, string root)
    {
        try
        {
            var file = Path.GetFileNameWithoutExtension(manifest);
            const string prefix = "appmanifest_";
            if (!file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                !TryAppId(file[prefix.Length..], out uint appId)) return null;
            var fields = ReadFields(manifest, 128 * 1024);
            if (fields.GetValueOrDefault("AppState") is not Dictionary<string, object> app ||
                !TryAppId(Get(app, "appid"), out uint actual) || appId != actual ||
                Get(app, "installdir") is not { } installed || !IsDirectoryName(installed)) return null;
            if (Get(app, "StateFlags") is { } state &&
                (!uint.TryParse(state, NumberStyles.None, CultureInfo.InvariantCulture, out uint flags) || (flags & 4) == 0))
                return null;
            string? executable = FindPlayer(Path.Combine(apps, "common", installed));
            if (executable == null) return null;
            var name = Get(app, "name")?.Trim();
            if (string.IsNullOrEmpty(name) || name.Length > 160 || name.Any(char.IsControl)) name = installed;
            return new(appId, name, executable, Path.Combine(root, "appcache", "librarycache"));
        }
        catch (Exception error) when (Unavailable(error)) { return null; }
    }

    internal static string? FindPlayer(string install, string? preferred = null)
    {
        if (!IsDiscoveryPath(install) || !Directory.Exists(install)) return null;
        var pending = new Queue<(string Path, int Depth)>();
        pending.Enqueue((install, 0));
        int total = 0;
        string? found = null;
        bool ambiguous = false;
        preferred = preferred != null && IsRelativeDiscoveryPath(preferred)
            ? Path.GetFullPath(Path.Combine(install, preferred)) : null;
        while (pending.TryDequeue(out var current))
        {
            if (++total > MaxDirectoriesPerGame) return null;
            int count = 0;
            bool hasUnityPlayer = false;
            HashSet<string>? dataDirs = null;
            List<(string Name, string FullPath)>? exes = null;
            // Read entry attributes directly from the directory listing buffer
            // instead of issuing a separate GetFileAttributes syscall per entry.
            var entries = new FileSystemEnumerable<(string Name, string FullPath, FileAttributes Attributes)>(
                current.Path,
                static (ref FileSystemEntry entry) => (entry.FileName.ToString(), entry.ToFullPath(), entry.Attributes),
                AllEntries);
            foreach (var (name, fullPath, flags) in entries)
            {
                if (++count > MaxEntriesPerDirectory) return null;
                if ((flags & FileAttributes.Directory) != 0)
                {
                    if (name.EndsWith("_Data", StringComparison.OrdinalIgnoreCase))
                    {
                        dataDirs ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        dataDirs.Add(name);
                    }
                    else if (current.Depth < 2 &&
                        ((flags & FileAttributes.ReparsePoint) == 0 || Directory.Exists(fullPath)))
                    {
                        pending.Enqueue((fullPath, current.Depth + 1));
                    }
                }
                else if (name.Equals("UnityPlayer.dll", StringComparison.OrdinalIgnoreCase))
                {
                    hasUnityPlayer = true;
                }
                else if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    exes ??= new List<(string Name, string FullPath)>(2);
                    exes.Add((name, fullPath));
                }
            }
            if (exes != null && dataDirs != null)
            {
                bool sharedPlayer = hasUnityPlayer && File.Exists(Path.Combine(current.Path, "UnityPlayer.dll"));
                foreach (var (name, fullPath) in exes)
                {
                    var dataName = string.Concat(name.AsSpan(0, name.Length - 4), "_Data");
                    if (!dataDirs.Contains(dataName)) continue;
                    // Confirm exact filesystem resolution (including per-directory case sensitivity).
                    var dataPath = Path.Combine(current.Path, dataName);
                    if (!Directory.Exists(dataPath) || !File.Exists(fullPath))
                        continue;
                    // Older Windows players embed the engine in the executable.
                    // Keep both Mono markers tied to this specific data directory.
                    if (!sharedPlayer && !(File.Exists(Path.Combine(dataPath, "Managed", "UnityEngine.dll")) &&
                                           File.Exists(Path.Combine(dataPath, "Mono", "mono.dll"))))
                        continue;
                    if (preferred != null && string.Equals(preferred, fullPath, StringComparison.OrdinalIgnoreCase))
                        return fullPath;
                    if (found != null)
                    {
                        if (preferred == null) return null; // Preserve Steam's ambiguity handling.
                        ambiguous = true;
                    }
                    found = fullPath;
                }
            }
        }
        return ambiguous ? null : found;
    }

    internal static bool IsDiscoveryPath(string path)
    {
        if (!Path.IsPathFullyQualified(path)) return false;
        var parts = path.Split(Separators);
        // UNC roots require both a server and a share. The segment checks also exclude device prefixes.
        int first = parts.Length >= 2 && parts[0].Length == 0 && parts[1].Length == 0 ? 2 : 1;
        if (first == 2 && (parts.Length < 4 || !IsPathSegment(parts[2]) || !IsPathSegment(parts[3])))
            return false;
        return parts.Skip(first).All(segment => segment.Length == 0 || IsPathSegment(segment));
    }

    internal static bool IsRelativeDiscoveryPath(string path) => path.Split(Separators).All(IsPathSegment);

    static bool IsPathSegment(string segment) => segment.Length > 0 &&
        segment[^1] is not ('.' or ' ') && segment.AsSpan().IndexOfAny(InvalidDirNameChars) < 0 &&
        !segment.Any(char.IsControl);

    static bool IsDirectoryName(string value)
    {
        if (value.Length is <= 0 or > 160 || value is "." or ".." ||
            char.IsWhiteSpace(value[0]) || char.IsWhiteSpace(value[^1]) || value[^1] == '.' ||
            value.AsSpan().IndexOfAny(InvalidDirNameChars) >= 0)
            return false;
        foreach (char c in value)
            if (char.IsControl(c)) return false;
        return true;
    }

    static string? Get(Dictionary<string, object> fields, string key) => fields.GetValueOrDefault(key) as string;

    internal static bool Unavailable(Exception error) =>
        error is IOException or UnauthorizedAccessException or FormatException or ArgumentException or System.Security.SecurityException;

    static Dictionary<string, object> ReadFields(string path, int limit)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        long length = file.Length;
        if (length > limit) throw new FormatException("Steam metadata exceeds its limit.");
        var bytes = new byte[(int)length];
        file.ReadExactly(bytes);
        if (file.ReadByte() != -1) throw new FormatException("Steam metadata changed during inspection.");
        using var reader = new StreamReader(new MemoryStream(bytes), StrictUtf8,
            detectEncodingFromByteOrderMarks: true);
        return new KeyValues(reader.ReadToEnd()).Read();
    }
    sealed class KeyValues(string text)
    {
        int offset;
        StringBuilder? scratch;

        internal Dictionary<string, object> Read() => Object(0);

        Dictionary<string, object> Object(int depth)
        {
            if (depth > 8) throw new FormatException("Steam metadata nesting exceeds its limit.");
            var fields = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            while (true)
            {
                Skip();
                if (offset == text.Length && depth == 0) return fields;
                if (offset < text.Length && text[offset] == '}' && depth != 0)
                {
                    offset++;
                    return fields;
                }
                var key = Quoted();
                Skip();
                object value;
                if (offset < text.Length && text[offset] == '{')
                {
                    offset++;
                    value = Object(depth + 1);
                }
                else value = Quoted();
                if (!fields.TryAdd(key, value)) throw new FormatException("Duplicate Steam metadata key.");
            }
        }

        string Quoted()
        {
            if (offset == text.Length || text[offset++] != '"') throw new FormatException("Expected a quoted Steam metadata field.");
            int start = offset;
            while (offset < text.Length)
            {
                char c = text[offset];
                if (c == '"')
                {
                    int length = offset - start;
                    offset++;
                    return length == 0 ? string.Empty : text.Substring(start, length);
                }
                if (c == '\\')
                {
                    var result = scratch ??= new StringBuilder(64);
                    result.Clear();
                    result.Append(text, start, offset - start);
                    while (offset < text.Length)
                    {
                        c = text[offset++];
                        if (c == '"') return result.ToString();
                        if (c == '\\' && offset < text.Length && text[offset] is '\\' or '"') c = text[offset++];
                        if (char.IsControl(c) || result.Length >= 4096) throw new FormatException("Invalid Steam metadata string.");
                        result.Append(c);
                    }
                    throw new FormatException("Unclosed Steam metadata string.");
                }
                if (char.IsControl(c) || offset - start >= 4096) throw new FormatException("Invalid Steam metadata string.");
                offset++;
            }
            throw new FormatException("Unclosed Steam metadata string.");
        }

        void Skip()
        {
            while (offset < text.Length)
            {
                if (char.IsWhiteSpace(text[offset])) offset++;
                else if (text[offset] == '/' && offset + 1 < text.Length && text[offset + 1] == '/')
                {
                    while (offset < text.Length && text[offset] != '\n') offset++;
                }
                else break;
            }
        }
    }
}
