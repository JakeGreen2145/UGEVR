using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace UGEVR.Controller;

// The frontend must allow the controller to finish its inventory before
// enforcing the separate deadline for launch readiness.
internal static class InspectionTiming
{
    internal const int LocalSeconds = 45;
    internal const int NetworkSeconds = 120;

    internal static int SecondsFor(string executable)
    {
        if (!OperatingSystem.IsWindows()) return LocalSeconds;
        string? root = Path.GetPathRoot(executable);
        if (root == null) return LocalSeconds;
        bool unc = root.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ||
            (root.StartsWith(@"\\", StringComparison.Ordinal) &&
             !root.StartsWith(@"\\?\", StringComparison.Ordinal) && !root.StartsWith(@"\\.\", StringComparison.Ordinal));
        return unc || (root.Length == 3 && new DriveInfo(root).DriveType == DriveType.Network)
            ? NetworkSeconds : LocalSeconds;
    }
}

internal sealed class Options
{
    public string[] Arguments { get; }
    private readonly Dictionary<string, List<string>> values = new(StringComparer.Ordinal);
    public Options(string[] args)
    {
        Arguments = args;
        for (int i = 0; i < args.Length; i += 2)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal) || i + 1 == args.Length) throw new ArgumentException("Options require --name value pairs.");
            var key = args[i][2..];
            if (!values.TryGetValue(key, out var list)) values[key] = list = new();
            if (list.Count > 0 && key is not ("game-arg" or "replace-path")) throw new ArgumentException("Duplicate option: " + key);
            list.Add(args[i + 1]);
        }
    }
    public bool Has(string key) => values.ContainsKey(key);
    public IEnumerable<string> All(string key) => values.TryGetValue(key, out var list) ? list : [];
    public string Required(string key) => values.TryGetValue(key, out var list) && !string.IsNullOrWhiteSpace(list[0]) ? list[0] : throw new ArgumentException("Missing --" + key);
    public bool Boolean(string key, bool? fallback = null) => Has(key) ? bool.TryParse(Required(key), out var value) ? value : throw new ArgumentException("Invalid boolean for --" + key) : fallback ?? throw new ArgumentException("Missing --" + key);
    public int Integer(string key, int fallback, int min, int max) => !Has(key) ? fallback : int.TryParse(Required(key), out var value) && value >= min && value <= max ? value : throw new ArgumentException($"--{key} must be {min} through {max}.");
    public void Allow(params string[] keys) { foreach (var key in values.Keys) if (!keys.Contains(key)) throw new ArgumentException("Unknown option: " + key); }
}

internal static class FlatYaml
{
    static readonly SearchValues<char> UnsupportedScalarChars = SearchValues.Create("{}[]#&*!|>");
    static readonly UTF8Encoding Utf8NoBom = new(false);

    // The version 1 protocol permits only a flat scalar mapping, not general YAML.
    public static Dictionary<string, string> Read(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return ReadMapping(stream);
    }

    public static Dictionary<string, string> ReadHeartbeat(string path, out DateTime modifiedUtc)
    {
        // File.Replace can briefly hide the name on Windows. Never borrow a
        // timestamp from a different heartbeat or retry a malformed mapping.
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                modifiedUtc = File.GetLastWriteTimeUtc(stream.SafeFileHandle);
                return ReadMapping(stream);
            }
            catch (IOException) when (attempt < 4) { Thread.Sleep(2 << attempt); }
        }
    }

    private static Dictionary<string, string> ReadMapping(FileStream stream)
    {
        if (stream.Length > 65536) throw new FormatException("Protocol file exceeds 64 KiB.");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }
    private static bool ValidKey(ReadOnlySpan<char> key)
    {
        for (int i = 0; i < key.Length; ++i)
        {
            char c = key[i];
            if (!char.IsAsciiLetterOrDigit(c) && c != '_') return false;
        }
        return true;
    }

    static bool IsPlainJsonReadScalar(ReadOnlySpan<char> inner)
    {
        for (int i = 0; i < inner.Length; ++i)
        {
            char c = inner[i];
            if (c < 0x20 || c > 0x7E || c == '"' || c == '\\')
                return false;
        }
        return true;
    }

    static bool IsPlainJsonWriteScalar(string value)
    {
        for (int i = 0; i < value.Length; ++i)
        {
            char c = value[i];
            if (c < 0x20 || c > 0x7E || c is '"' or '\\' or '<' or '>' or '&' or '\'' or '+' or '`')
                return false;
        }
        return true;
    }

    public static Dictionary<string, string> Parse(string text)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var remaining = text.AsSpan();
        while (true)
        {
            int newline = remaining.IndexOf('\n');
            ReadOnlySpan<char> line;
            bool last;
            if (newline >= 0)
            {
                line = remaining[..newline].TrimEnd('\r');
                remaining = remaining[(newline + 1)..];
                last = false;
            }
            else
            {
                line = remaining.TrimEnd('\r');
                last = true;
            }

            if (!line.IsWhiteSpace() && line[0] != '#')
            {
                var split = line.IndexOf(':');
                if (split <= 0 || char.IsWhiteSpace(line[0])) throw new FormatException("Expected flat YAML mapping.");
                var key = line[..split];
                var scalar = line[(split + 1)..].Trim();
                if (!ValidKey(key) || scalar.Length == 0) throw new FormatException("Invalid protocol key or scalar.");
                string value;
                if (scalar[0] == '"')
                {
                    if (scalar.Length >= 2 && scalar[^1] == '"' && IsPlainJsonReadScalar(scalar[1..^1]))
                        value = scalar[1..^1].ToString();
                    else
                        value = JsonSerializer.Deserialize<string>(scalar) ?? "";
                }
                else if (scalar[0] == '\'')
                {
                    if (scalar.Length < 2 || scalar[^1] != '\'') throw new FormatException("Invalid single quoted YAML string.");
                    var inner = scalar[1..^1];
                    value = inner.ToString();
                    if (inner.Contains("''", StringComparison.Ordinal)) value = value.Replace("''", "'");
                }
                else
                {
                    if (scalar.ContainsAny(UnsupportedScalarChars)) throw new FormatException("Unsupported YAML scalar syntax.");
                    value = scalar.ToString();
                }
                if (!result.TryAdd(key.ToString(), value)) throw new FormatException("Duplicate protocol key: " + key.ToString());
            }

            if (last) break;
        }
        return result;
    }
    internal static string Encode(Dictionary<string, string> values)
    {
        var sb = new StringBuilder(values.Count * 32);
        foreach (var pair in values)
        {
            sb.Append(pair.Key).Append(": ");
            if (pair.Value != null && IsPlainJsonWriteScalar(pair.Value))
                sb.Append('"').Append(pair.Value).Append('"');
            else
                sb.Append(JsonSerializer.Serialize(pair.Value));
            sb.Append('\n');
        }
        return sb.ToString();
    }
    public static void Print(Dictionary<string, string> values) => Console.Write(Encode(values));
    public static void Write(string path, Dictionary<string, string> values) => AtomicText(path, Encode(values));
    public static void AtomicText(string path, string content)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, content, Utf8NoBom);
            MoveIntoPlace(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    internal static void MoveIntoPlace(string temporary, string path, bool overwrite)
    {
        for (int attempt = 0; ; attempt++)
        {
            try { File.Move(temporary, path, overwrite); return; }
            catch (Exception error) when (overwrite && attempt < 20 && error is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(10);
            }
        }
    }
}

#nullable enable
// The controller and frontend share this file. A digest identifies inspected
// files even for unsupported routes, so it cannot authorize a launch by itself.
internal readonly record struct AdapterLaunch(string? Route, string? InputsSha256, string? NextStep, string? LoaderState,
    string? PlayerArchitecture = "x64")
{
    internal const string MonoCandidate = "mono_candidate";
    internal const string Il2CppCandidate = "il2cpp_candidate";
    internal static string MonoProduct(string architecture) => $"BepInEx_win_{architecture}_5.4.23.5";
    internal static string Il2CppProduct(string architecture) => "UGEVR_IL2CPP_native_" + architecture;
    internal const string MonoPinned = "mono_pinned";
    internal const string Il2CppNative = "il2cpp_native";
    internal static bool ValidFingerprint(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);

    // A receipt identifies a previous inspection. Only a current inventory can
    // admit a new launch, including deployment into a clean player directory.
    static string? Identity(string? route, string? hash) =>
        route is MonoCandidate or Il2CppCandidate && ValidFingerprint(hash) ? hash : null;
    internal bool IsIl2Cpp => Route == Il2CppCandidate;
    internal bool RequiresEngineBinding { get; init; }
    internal bool IsX86 => PlayerArchitecture == "x86";
    internal string? Pin => (Route, LoaderState, PlayerArchitecture) switch
    {
        (MonoCandidate, "absent" or MonoPinned, "x64" or "x86") or
        (Il2CppCandidate, Il2CppCandidate or Il2CppNative, "x64" or "x86") =>
            Identity(Route, InputsSha256),
        _ => null
    };
    internal string IntendedProduct => Pin == null ? "unavailable" : IsIl2Cpp ? Il2CppProduct(PlayerArchitecture!) : MonoProduct(PlayerArchitecture!);
    internal string LoaderPrefix => IsIl2Cpp ? "IL2CPP loader" : "Loader";
    internal string Refusal => Identity(Route, InputsSha256) != null
        ? $"{LoaderPrefix} preflight refused ({LoaderState ?? "incomplete"}). Use a clean copy or a compatible installation. Leave existing loaders intact."
        : Route is null or MonoCandidate or Il2CppCandidate
            ? "Launch requires a complete player and adapter inspection."
            : $"Adapter preflight refused ({Route}). {NextStep ?? "Review the inspection report."}";

    internal static AdapterLaunch FromReport(JsonElement report)
    {
        if (!report.TryGetProperty("engine_adapter", out var adapter) || adapter.ValueKind != JsonValueKind.Object)
            return default;
        return new(adapter.GetProperty("route").GetString(),
            report.GetProperty("evidence_complete").GetBoolean() ? adapter.GetProperty("inputs_sha256").GetString() : null,
            adapter.GetProperty("next_step").GetString(),
            report.GetProperty("loader").GetProperty("product").GetProperty("state").GetString(),
            adapter.TryGetProperty("player_architecture", out var architecture) ? architecture.GetString() :
            report.TryGetProperty("selected_executable", out var selected) && selected.TryGetProperty("pe", out var pe) &&
                pe.ValueKind == JsonValueKind.Object ? pe.GetProperty("machine").GetString() : null)
        {
            RequiresEngineBinding = report.TryGetProperty("runtime_selection", out var selection) &&
                selection.ValueKind == JsonValueKind.Object && selection.TryGetProperty("injector", out var injector) &&
                injector.GetString() == "UnityVRInjector.V5.dll"
        };
    }

    internal static string? ReceiptPin(IReadOnlyDictionary<string, string> receipt)
    {
        if (!receipt.ContainsKey("adapter_route") && !receipt.ContainsKey("adapter_inputs_sha256")) return null;
        return Identity(receipt.GetValueOrDefault("adapter_route"), receipt.GetValueOrDefault("adapter_inputs_sha256"))
            ?? throw new FormatException("Invalid session adapter identity.");
    }
}

// Read one controller receipt at a time. An injector can report ready before
// the supervisor records active, and rendering can start before the first pair.
internal readonly struct SessionStatus(IReadOnlyDictionary<string, string> view)
{
    string? Get(string key) => view.GetValueOrDefault(key);

    internal static bool ValidHandoff(int provider, long started, int player, long created) =>
        provider > 0 && player > 0 && player != provider && started > 0 && created >= started;

    internal bool Owned => Get("owned_process") == "true" && (!view.ContainsKey("provider_executable") ||
        int.TryParse(Get("provider_process_id"), NumberStyles.None, CultureInfo.InvariantCulture, out var provider) &&
        int.TryParse(Get("process_id"), NumberStyles.None, CultureInfo.InvariantCulture, out var player) &&
        long.TryParse(Get("provider_start_utc_ticks"), NumberStyles.None, CultureInfo.InvariantCulture, out var started) &&
        long.TryParse(Get("process_start_utc_ticks"), NumberStyles.None, CultureInfo.InvariantCulture, out var created) &&
        ValidHandoff(provider, started, player, created));

    // A direct session can be observed without control. A provider receipt
    // cannot identify its player until the ownership handoff is complete.
    internal bool Observable => Get("process_identity") == "matched" && Get("injector_status") == "fresh" &&
        (!view.ContainsKey("provider_executable") || Owned);
    internal bool Current => Observable && Get("owned_process") == "true";
    internal bool Active => Current && Get("state") == "active";
    internal bool RuntimeReady => Get("engine_ready") == "true" && Get("runtime_ready") == "true";
    internal bool Connected => Active && RuntimeReady;
    internal bool AwaitSupervisor => Get("state") == "waiting_for_injector" && Current && RuntimeReady &&
        Get("failure_kind") != "initialization";

    internal bool Rendering => Get("rendering_active") == "true";
    internal bool TryReadPairs(out ulong pairs) =>
        ulong.TryParse(Get("submitted_pairs"), NumberStyles.None, CultureInfo.InvariantCulture, out pairs);
    internal bool HasRendered(out ulong pairs)
    {
        pairs = 0;
        return Connected && Rendering && TryReadPairs(out pairs) && pairs > 0;
    }
    internal bool Ready(bool waitForRender) => waitForRender ? HasRendered(out _) : Connected;

    // Resume requires an explicit off acknowledgement. A missing flag cannot authorize either change.
    internal bool CanChange(string revision, bool resume = false) => Connected &&
        Get("rendering_active") == (resume ? "false" : "true") && Get("acknowledged_revision") == revision;
}
