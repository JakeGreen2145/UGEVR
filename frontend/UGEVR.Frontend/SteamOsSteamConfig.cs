using System.Globalization;
using System.Text;

namespace UGEVR.Frontend;

internal sealed record SteamUserAccount(string AccountId, string ConfigDirectory, string LocalConfigPath, string ShortcutsPath);

internal static class SteamOsSteamConfig
{
    static readonly UTF8Encoding StrictUtf8 = new(false, true);

    internal static SteamUserAccount[] DiscoverUserAccounts(string? steamRoot)
    {
        if (string.IsNullOrWhiteSpace(steamRoot) || !Directory.Exists(steamRoot))
            return [];

        string userData = Path.Combine(steamRoot, "userdata");
        if (!Directory.Exists(userData))
            return [];

        var accounts = new List<(SteamUserAccount Account, DateTime LastWrite)>();
        foreach (string dir in Directory.EnumerateDirectories(userData))
        {
            string id = Path.GetFileName(dir);
            if (string.IsNullOrEmpty(id) || id == "0" || !id.All(char.IsAsciiDigit))
                continue;
            string configDir = Path.Combine(dir, "config");
            if (!Directory.Exists(configDir))
                continue;
            string localConfig = Path.Combine(configDir, "localconfig.vdf");
            string shortcuts = Path.Combine(configDir, "shortcuts.vdf");
            DateTime stamp = File.Exists(localConfig)
                ? File.GetLastWriteTimeUtc(localConfig)
                : Directory.GetLastWriteTimeUtc(configDir);
            accounts.Add((new SteamUserAccount(id, configDir, localConfig, shortcuts), stamp));
        }

        return accounts.OrderByDescending(a => a.LastWrite).Select(a => a.Account).ToArray();
    }

    internal static bool IsSteamRunningOnLinux()
    {
        if (!OperatingSystem.IsLinux() || !Directory.Exists("/proc"))
            return false;
        try
        {
            foreach (string procDir in Directory.EnumerateDirectories("/proc"))
            {
                string name = Path.GetFileName(procDir);
                if (!name.All(char.IsAsciiDigit)) continue;
                string commPath = Path.Combine(procDir, "comm");
                if (!File.Exists(commPath)) continue;
                string comm = File.ReadAllText(commPath).Trim();
                if (string.Equals(comm, "steam", StringComparison.Ordinal) ||
                    string.Equals(comm, "steamwebhelper", StringComparison.Ordinal))
                    return true;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return false;
    }

    internal static string? ReadAppLaunchOptions(string localConfigPath, uint appId)
    {
        if (!File.Exists(localConfigPath)) return null;
        string text = File.ReadAllText(localConfigPath, StrictUtf8);
        return TryFindLaunchOptionsSpan(text, appId.ToString(CultureInfo.InvariantCulture), out var span)
            ? UnescapeVdf(text[span.ValueStart..span.ValueEnd])
            : null;
    }

    internal static (bool Updated, string? PreviousValue) WriteAppLaunchOptions(
        string localConfigPath, uint appId, string? newLaunchOptions)
    {
        if (!File.Exists(localConfigPath))
            throw new IOException($"Steam localconfig.vdf not found at {localConfigPath}.");
        string text = File.ReadAllText(localConfigPath, StrictUtf8);
        string appKey = appId.ToString(CultureInfo.InvariantCulture);
        string escaped = EscapeVdf(newLaunchOptions ?? "");

        string? previous = null;
        string updated;
        if (TryFindLaunchOptionsSpan(text, appKey, out var valueSpan))
        {
            previous = UnescapeVdf(text[valueSpan.ValueStart..valueSpan.ValueEnd]);
            if (previous == (newLaunchOptions ?? ""))
                return (false, previous);
            updated = string.Concat(text.AsSpan(0, valueSpan.ValueStart), escaped, text.AsSpan(valueSpan.ValueEnd));
        }
        else if (TryFindAppBlockEnd(text, appKey, out int appCloseIndex, out string appIndent))
        {
            if (string.IsNullOrEmpty(newLaunchOptions))
                return (false, null);
            string newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            string insertion = $"{appIndent}\t\"LaunchOptions\"\t\t\"{escaped}\"{newline}";
            updated = string.Concat(text.AsSpan(0, appCloseIndex), insertion, text.AsSpan(appCloseIndex));
        }
        else if (TryFindAppsBlockEnd(text, out int appsCloseIndex, out string appsIndent))
        {
            if (string.IsNullOrEmpty(newLaunchOptions))
                return (false, null);
            string newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            string childIndent = appsIndent + "\t";
            string insertion =
                $"{childIndent}\"{appKey}\"{newline}" +
                $"{childIndent}{{{newline}" +
                $"{childIndent}\t\"LaunchOptions\"\t\t\"{escaped}\"{newline}" +
                $"{childIndent}}}{newline}";
            updated = string.Concat(text.AsSpan(0, appsCloseIndex), insertion, text.AsSpan(appsCloseIndex));
        }
        else
        {
            throw new FormatException("Could not locate Steam apps section inside localconfig.vdf.");
        }

        string backup = localConfigPath + ".ugevr.bak";
        if (!File.Exists(backup))
            File.Copy(localConfigPath, backup, overwrite: false);
        string temp = localConfigPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, updated, StrictUtf8);
            File.Move(temp, localConfigPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
        return (true, previous);
    }

    // --- Text VDF span-preserving navigation ---

    readonly record struct VdfToken(bool IsString, string Value, int ContentStart, int ContentEnd, int TokenStart, int TokenEnd);
    readonly record struct LaunchOptionsSpan(int ValueStart, int ValueEnd);

    static List<VdfToken> TokenizeVdf(string text)
    {
        var tokens = new List<VdfToken>(1024);
        int i = 0;
        int n = text.Length;
        while (i < n)
        {
            char c = text[i];
            if (char.IsWhiteSpace(c)) { ++i; continue; }
            if (c == '/' && i + 1 < n && text[i + 1] == '/')
            {
                i += 2;
                while (i < n && text[i] != '\n') ++i;
                continue;
            }
            if (c is '{' or '}')
            {
                tokens.Add(new(false, c.ToString(), i, i + 1, i, i + 1));
                ++i;
                continue;
            }
            if (c == '"')
            {
                int start = i++;
                int contentStart = i;
                while (i < n && text[i] != '"')
                {
                    if (text[i] == '\\' && i + 1 < n) i += 2;
                    else ++i;
                }
                if (i >= n) throw new FormatException("Unterminated quoted string in VDF.");
                int contentEnd = i;
                ++i;
                tokens.Add(new(true, UnescapeVdf(text[contentStart..contentEnd]), contentStart, contentEnd, start, i));
                continue;
            }
            // Unquoted token fallback
            int rawStart = i;
            while (i < n && !char.IsWhiteSpace(text[i]) && text[i] is not ('{' or '}' or '"')) ++i;
            tokens.Add(new(true, text[rawStart..i], rawStart, i, rawStart, i));
        }
        return tokens;
    }

    static bool TryWalkPath(List<VdfToken> tokens, string[] path, out int openBraceIndex, out int closeBraceIndex)
    {
        openBraceIndex = -1;
        closeBraceIndex = -1;
        int rangeStart = 0;
        int rangeEnd = tokens.Count;
        foreach (string segment in path)
        {
            bool found = false;
            int idx = rangeStart;
            while (idx + 1 < rangeEnd)
            {
                if (!tokens[idx].IsString) { ++idx; continue; }
                string key = tokens[idx].Value;
                if (!tokens[idx + 1].IsString && tokens[idx + 1].Value == "{")
                {
                    int open = idx + 1;
                    int close = FindMatchingBrace(tokens, open, rangeEnd);
                    if (close < 0) return false;
                    if (string.Equals(key, segment, StringComparison.OrdinalIgnoreCase))
                    {
                        openBraceIndex = open;
                        closeBraceIndex = close;
                        rangeStart = open + 1;
                        rangeEnd = close;
                        found = true;
                        break;
                    }
                    idx = close + 1;
                }
                else
                {
                    idx += 2;
                }
            }
            if (!found) return false;
        }
        return openBraceIndex >= 0 && closeBraceIndex > openBraceIndex;
    }

    static int FindMatchingBrace(List<VdfToken> tokens, int openIndex, int limit)
    {
        int depth = 0;
        for (int i = openIndex; i < limit; ++i)
        {
            if (!tokens[i].IsString)
            {
                if (tokens[i].Value == "{") ++depth;
                else if (tokens[i].Value == "}")
                {
                    --depth;
                    if (depth == 0) return i;
                }
            }
        }
        return -1;
    }

    static readonly string[] SteamAppsPath = ["UserLocalConfigStore", "Software", "Valve", "Steam", "apps"];

    static bool TryFindLaunchOptionsSpan(string text, string appKey, out LaunchOptionsSpan span)
    {
        span = default;
        var tokens = TokenizeVdf(text);
        if (!TryWalkPath(tokens, [.. SteamAppsPath, appKey], out int open, out int close))
            return false;
        int idx = open + 1;
        while (idx + 1 < close)
        {
            if (!tokens[idx].IsString) { ++idx; continue; }
            if (!tokens[idx + 1].IsString && tokens[idx + 1].Value == "{")
            {
                int subClose = FindMatchingBrace(tokens, idx + 1, close);
                if (subClose < 0) break;
                idx = subClose + 1;
                continue;
            }
            if (string.Equals(tokens[idx].Value, "LaunchOptions", StringComparison.OrdinalIgnoreCase) &&
                tokens[idx + 1].IsString)
            {
                span = new(tokens[idx + 1].ContentStart, tokens[idx + 1].ContentEnd);
                return true;
            }
            idx += 2;
        }
        return false;
    }

    static bool TryFindAppBlockEnd(string text, string appKey, out int closeOffset, out string indent)
    {
        closeOffset = -1;
        indent = "\t\t\t\t\t";
        var tokens = TokenizeVdf(text);
        if (!TryWalkPath(tokens, [.. SteamAppsPath, appKey], out _, out int close))
            return false;
        closeOffset = LineStartBefore(text, tokens[close].TokenStart, out indent);
        return true;
    }

    static bool TryFindAppsBlockEnd(string text, out int closeOffset, out string indent)
    {
        closeOffset = -1;
        indent = "\t\t\t\t";
        var tokens = TokenizeVdf(text);
        if (!TryWalkPath(tokens, SteamAppsPath, out _, out int close))
            return false;
        closeOffset = LineStartBefore(text, tokens[close].TokenStart, out indent);
        return true;
    }

    static int LineStartBefore(string text, int offset, out string indent)
    {
        int lineStart = offset;
        while (lineStart > 0 && text[lineStart - 1] != '\n') --lineStart;
        int wsEnd = lineStart;
        while (wsEnd < offset && (text[wsEnd] is '\t' or ' ')) ++wsEnd;
        indent = text[lineStart..wsEnd];
        return lineStart;
    }

    internal static string EscapeVdf(string value) =>
        value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "").Replace("\n", "\\n");

    internal static string UnescapeVdf(string value)
    {
        if (!value.Contains('\\')) return value;
        var sb = new StringBuilder(value.Length);
        for (int i = 0; i < value.Length; ++i)
        {
            if (value[i] == '\\' && i + 1 < value.Length)
            {
                char next = value[++i];
                sb.Append(next switch { 'n' => '\n', 't' => '\t', '\\' => '\\', '"' => '"', _ => next });
            }
            else sb.Append(value[i]);
        }
        return sb.ToString();
    }

    // --- Binary VDF (shortcuts.vdf) for "Add UGEVR to Steam" ---

    internal sealed class BinaryVdfMap
    {
        internal List<(string Key, object Value)> Entries { get; } = [];

        internal string? GetString(string key) =>
            Entries.FirstOrDefault(e => string.Equals(e.Key, key, StringComparison.OrdinalIgnoreCase)).Value as string;

        internal void Set(string key, object value)
        {
            int idx = Entries.FindIndex(e => string.Equals(e.Key, key, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) Entries[idx] = (Entries[idx].Key, value);
            else Entries.Add((key, value));
        }
    }

    internal static bool AddOrUpdateNonSteamShortcut(
        string shortcutsPath,
        string appName,
        string executablePath,
        string startDirectory,
        string iconPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(shortcutsPath)!);
        BinaryVdfMap root;
        if (File.Exists(shortcutsPath) && new FileInfo(shortcutsPath).Length > 0)
        {
            byte[] existing = File.ReadAllBytes(shortcutsPath);
            root = ReadBinaryVdf(existing);
            string backup = shortcutsPath + ".ugevr.bak";
            if (!File.Exists(backup))
                File.Copy(shortcutsPath, backup, overwrite: false);
        }
        else
        {
            root = new BinaryVdfMap();
            root.Set("shortcuts", new BinaryVdfMap());
        }

        if (root.Entries.FirstOrDefault(e => string.Equals(e.Key, "shortcuts", StringComparison.OrdinalIgnoreCase)).Value is not BinaryVdfMap shortcuts)
        {
            shortcuts = new BinaryVdfMap();
            root.Set("shortcuts", shortcuts);
        }

        string quotedExe = executablePath.StartsWith('"') ? executablePath : $"\"{executablePath}\"";
        string quotedDir = startDirectory.StartsWith('"') ? startDirectory : $"\"{startDirectory}\"";

        BinaryVdfMap? target = null;
        foreach (var (_, val) in shortcuts.Entries)
        {
            if (val is BinaryVdfMap entry &&
                (string.Equals(entry.GetString("AppName"), appName, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(entry.GetString("Exe"), quotedExe, StringComparison.OrdinalIgnoreCase)))
            {
                target = entry;
                break;
            }
        }

        bool created = target == null;
        if (target == null)
        {
            target = new BinaryVdfMap();
            int nextIndex = 0;
            foreach (var (key, _) in shortcuts.Entries)
                if (int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n >= nextIndex)
                    nextIndex = n + 1;
            shortcuts.Entries.Add((nextIndex.ToString(CultureInfo.InvariantCulture), target));
        }

        uint appId = ComputeSteamShortcutAppId(quotedExe, appName);
        target.Set("appid", appId);
        target.Set("AppName", appName);
        target.Set("Exe", quotedExe);
        target.Set("StartDir", quotedDir);
        target.Set("icon", iconPath);
        target.Set("ShortcutPath", "");
        target.Set("LaunchOptions", "");
        target.Set("IsHidden", 0u);
        target.Set("AllowDesktopConfig", 1u);
        target.Set("AllowOverlay", 1u);
        target.Set("OpenVR", 0u);
        target.Set("Devkit", 0u);
        target.Set("DevkitGameID", "");
        target.Set("DevkitOverrideAppID", 0u);
        target.Set("LastPlayTime", 0u);
        target.Set("FlatpakAppID", "");
        var tags = new BinaryVdfMap();
        tags.Set("0", "VR");
        target.Set("tags", tags);

        byte[] serialized = WriteBinaryVdf(root);
        string temp = shortcutsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, serialized);
            File.Move(temp, shortcutsPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
        return created;
    }

    static uint ComputeSteamShortcutAppId(string exe, string appName)
    {
        byte[] input = Encoding.UTF8.GetBytes(exe + appName);
        uint crc = 0xFFFFFFFFu;
        foreach (byte b in input)
        {
            crc ^= b;
            for (int bit = 0; bit < 8; ++bit)
                crc = (crc & 1u) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }
        return (~crc) | 0x80000000u;
    }

    internal static BinaryVdfMap ReadBinaryVdf(byte[] bytes)
    {
        int offset = 0;
        return ReadMap(bytes, ref offset);

        static BinaryVdfMap ReadMap(byte[] data, ref int pos)
        {
            var map = new BinaryVdfMap();
            while (pos < data.Length)
            {
                byte type = data[pos++];
                if (type == 0x08) break;
                string key = ReadNullTerminated(data, ref pos);
                object value = type switch
                {
                    0x00 => ReadMap(data, ref pos),
                    0x01 => ReadNullTerminated(data, ref pos),
                    0x02 => ReadUInt32(data, ref pos),
                    _ => throw new FormatException($"Unsupported binary VDF field type 0x{type:X2}.")
                };
                map.Entries.Add((key, value));
            }
            return map;
        }

        static string ReadNullTerminated(byte[] data, ref int pos)
        {
            int start = pos;
            while (pos < data.Length && data[pos] != 0) ++pos;
            if (pos >= data.Length) throw new FormatException("Unterminated string in binary VDF.");
            string value = Encoding.UTF8.GetString(data, start, pos - start);
            ++pos;
            return value;
        }

        static uint ReadUInt32(byte[] data, ref int pos)
        {
            if (pos + 4 > data.Length) throw new FormatException("Truncated integer in binary VDF.");
            uint value = BitConverter.ToUInt32(data, pos);
            pos += 4;
            return value;
        }
    }

    internal static byte[] WriteBinaryVdf(BinaryVdfMap root)
    {
        using var ms = new MemoryStream();
        WriteMap(ms, root);
        return ms.ToArray();

        static void WriteMap(MemoryStream stream, BinaryVdfMap map)
        {
            foreach (var (key, value) in map.Entries)
            {
                switch (value)
                {
                    case BinaryVdfMap child:
                        stream.WriteByte(0x00);
                        WriteCString(stream, key);
                        WriteMap(stream, child);
                        break;
                    case string text:
                        stream.WriteByte(0x01);
                        WriteCString(stream, key);
                        WriteCString(stream, text);
                        break;
                    case uint number:
                        stream.WriteByte(0x02);
                        WriteCString(stream, key);
                        stream.Write(BitConverter.GetBytes(number));
                        break;
                }
            }
            stream.WriteByte(0x08);
        }

        static void WriteCString(MemoryStream stream, string value)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(value);
            stream.Write(utf8);
            stream.WriteByte(0x00);
        }
    }
}
