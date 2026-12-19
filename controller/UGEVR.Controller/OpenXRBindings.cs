using System.Text.Json;

namespace UGEVR.Controller;

public enum OpenXRProfile { Touch, Index }
public enum OpenXRHand { Left, Right }
public enum OpenXRBindingScope { BuiltIn, Global, Personal }
public sealed record OpenXRHandBindings(string Primary, bool SwapTriggerAndSqueeze = false);

// One complete interaction profile. The file, not an individual action,
// is the unit of precedence. A personal edit snapshots the inherited hand too.
public sealed record OpenXRProfileBindings(OpenXRProfile Profile, OpenXRBindingScope Source,
    OpenXRHandBindings Left, OpenXRHandBindings Right)
{
    internal static string ProfilePath(OpenXRProfile profile) => profile switch
    {
        OpenXRProfile.Touch => "/interaction_profiles/oculus/touch_controller",
        OpenXRProfile.Index => "/interaction_profiles/valve/index_controller",
        _ => throw new ArgumentOutOfRangeException(nameof(profile))
    };

    internal static OpenXRProfileBindings Defaults(OpenXRProfile profile)
    {
        _ = ProfilePath(profile);
        return new(profile, OpenXRBindingScope.BuiltIn,
            new(profile == OpenXRProfile.Touch ? "x/click" : "a/click"), new("a/click"));
    }

    // Matches ActionBindings in OpenXRActions.h. Only complete, validated
    // choices cross this boundary. Paths from disk never reach native code.
    public uint NativeFlags
    {
        get
        {
            var defaults = Defaults(Profile);
            uint Flags(OpenXRHandBindings hand, string primary)
            {
                ArgumentNullException.ThrowIfNull(hand);
                uint alternate = hand.Primary == primary ? 0u :
                    hand.Primary == (primary == "x/click" ? "y/click" : "b/click") ? 1u :
                    throw new ArgumentException("Unsupported primary click for this profile and hand.");
                return alternate | (hand.SwapTriggerAndSqueeze ? 4u : 0u);
            }
            return Flags(Left, defaults.Left.Primary) | (Flags(Right, defaults.Right.Primary) << 1);
        }
    }

    private IEnumerable<(string action, string path)> Rows()
    {
        foreach (var (side, hand) in new[] { ("left", Left), ("right", Right) })
        {
            string prefix = $"/user/hand/{side}/input/";
            yield return ("stick", prefix + "thumbstick");
            yield return ("trigger", prefix + (hand.SwapTriggerAndSqueeze ? "squeeze/value" : "trigger/value"));
            yield return ("squeeze", prefix + (hand.SwapTriggerAndSqueeze ? "trigger/value" : "squeeze/value"));
            yield return ("primary", prefix + hand.Primary);
            yield return ("aim", prefix + "aim/pose");
            yield return ("grip", prefix + "grip/pose");
        }
    }

    internal string Encode()
    {
        _ = NativeFlags;
        return JsonSerializer.Serialize(new { bindings = Rows().Select(row => new { row.action, row.path }) },
            new JsonSerializerOptions { WriteIndented = true }) + "\n";
    }

    internal static OpenXRProfileBindings Parse(string text, OpenXRProfile profile, OpenXRBindingScope source)
    {
        using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { AllowDuplicateProperties = false, MaxDepth = 4 });
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 1 ||
            !root.TryGetProperty("bindings", out var entries) || entries.ValueKind != JsonValueKind.Array ||
            entries.GetArrayLength() != 12) throw new FormatException("Expected twelve hand bindings.");

        var paths = new Dictionary<(string Side, string Action), string>();
        foreach (var row in entries.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object || row.EnumerateObject().Count() != 2 ||
                !row.TryGetProperty("action", out var action) || action.ValueKind != JsonValueKind.String ||
                !row.TryGetProperty("path", out var path) || path.ValueKind != JsonValueKind.String)
                throw new FormatException("Expected action and path strings.");
            string full = path.GetString()!;
            string side = full.StartsWith("/user/hand/left/input/", StringComparison.Ordinal) ? "left" :
                full.StartsWith("/user/hand/right/input/", StringComparison.Ordinal) ? "right" :
                throw new FormatException("Expected a left or right input path.");
            if (!paths.TryAdd((side, action.GetString()!), full))
                throw new FormatException("Duplicate action on one hand.");
        }
        OpenXRHandBindings Hand(string side)
        {
            if (!paths.TryGetValue((side, "primary"), out var primary) ||
                !paths.TryGetValue((side, "trigger"), out var trigger)) throw new FormatException("Missing hand action.");
            string prefix = $"/user/hand/{side}/input/";
            return new(primary[prefix.Length..], trigger == prefix + "squeeze/value");
        }
        var result = new OpenXRProfileBindings(profile, source, Hand("left"), Hand("right"));
        _ = result.NativeFlags;
        // Validate the entire set, including paired scalar swaps and fixed poses.
        if (!result.Rows().ToHashSet().SetEquals(paths.Select(p => (p.Key.Action, p.Value))))
            throw new FormatException("Unsupported or incomplete binding set.");
        return result;
    }
}

public sealed class OpenXRBindingStore(ProfileStore store)
{
    // A single launch argument. Resolve again for every new process, never for a session replacement.
    public string CreateLaunchArgument(string selectedGameId)
    {
        if (selectedGameId != store.GameId)
            throw new ArgumentException("Binding store belongs to a different game.");
        // Save and Reset share these locks. Always take both in profile order.
        using var touch = Lock(OpenXRProfile.Touch, OpenXRBindingScope.Personal);
        using var index = Lock(OpenXRProfile.Index, OpenXRBindingScope.Personal);
        return $"-ugevrActionBindings=v1/{store.GameId}/{Resolve(OpenXRProfile.Touch).NativeFlags:x1}/{Resolve(OpenXRProfile.Index).NativeFlags:x1}";
    }

    private string FileFor(OpenXRProfile profile, OpenXRBindingScope scope)
    {
        var directory = scope switch
        {
            OpenXRBindingScope.Global => Path.Combine(store.Root, "global"),
            OpenXRBindingScope.Personal => Path.Combine(store.GameDirectory, "personal"),
            _ => throw new ArgumentOutOfRangeException(nameof(scope))
        };
        return Path.Combine(directory, "openxr", OpenXRProfileBindings.ProfilePath(profile).Replace('/', '_') + ".json");
    }

    private OpenXRProfileBindings? Read(OpenXRProfile profile, OpenXRBindingScope scope)
    {
        string text;
        try { text = ProfileStore.ReadRawText(FileFor(profile, scope)); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        return OpenXRProfileBindings.Parse(text, profile, scope);
    }

    public OpenXRProfileBindings Resolve(OpenXRProfile profile, OpenXRBindingScope scope = OpenXRBindingScope.Personal)
    {
        if (scope == OpenXRBindingScope.BuiltIn) return OpenXRProfileBindings.Defaults(profile);
        return Read(profile, scope) ??
            (scope == OpenXRBindingScope.Personal ? Resolve(profile, OpenXRBindingScope.Global) :
                OpenXRProfileBindings.Defaults(profile));
    }

    private FileStream Lock(OpenXRProfile profile, OpenXRBindingScope scope)
    {
        _ = FileFor(profile, scope);
        // Global and game edits for a profile share a lease while copying defaults.
        string path = FileFor(profile, OpenXRBindingScope.Global) + ".lock";
        ProfileStore.CheckPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        ProfileStore.CheckPath(path);
        return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    public OpenXRProfileBindings Save(OpenXRProfile profile, OpenXRBindingScope scope,
        OpenXRHand hand, OpenXRHandBindings choice)
    {
        using var lease = Lock(profile, scope);
        var current = Resolve(profile, scope);
        var edited = hand switch
        {
            OpenXRHand.Left => current with { Left = choice, Source = scope },
            OpenXRHand.Right => current with { Right = choice, Source = scope },
            _ => throw new ArgumentOutOfRangeException(nameof(hand))
        };
        string text = edited.Encode();
        string path = FileFor(profile, scope);
        ProfileStore.CheckPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        ProfileStore.CheckPath(path);
        FlatYaml.AtomicText(path, text);
        return edited;
    }

    // Pin factory values for one hand while preserving the opposite hand.
    // Removing the whole file below instead resumes inheritance.
    public OpenXRProfileBindings ResetHand(OpenXRProfile profile, OpenXRBindingScope scope, OpenXRHand hand)
    {
        var defaults = OpenXRProfileBindings.Defaults(profile);
        return Save(profile, scope, hand, hand == OpenXRHand.Left ? defaults.Left : defaults.Right);
    }

    // Remove only this profile at this scope. Never delete an unrecognized document.
    public bool Reset(OpenXRProfile profile, OpenXRBindingScope scope)
    {
        using var lease = Lock(profile, scope);
        if (Read(profile, scope) == null) return false;
        File.Delete(FileFor(profile, scope));
        return true;
    }
}
