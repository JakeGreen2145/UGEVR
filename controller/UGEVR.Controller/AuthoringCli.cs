using System.Globalization;
using System.Text;
using Ugevr;

namespace UGEVR.Controller;

internal static class AuthoringCli
{
    public static int Run(string[] args)
    {
        if (args.Length != 0 && args[0] == "reference")
            return AuthoringReferenceCli.Run(args[1..]);
        if (args.Length != 0 && args[0] == "visibility")
            return AuthoringVisibilityCli.Run(args[1..]);
        if (args.Length != 0 && args[0] == "mount")
            return AuthoringMountCli.Run(args[1..]);
        if (args.Length == 0 || args[0] is not ("save" or "load"))
            throw new ArgumentException("Use selector save|load|reference|visibility|mount.");
        var options = new Options(args[1..]);
        bool save = args[0] == "save";
        if (save) options.Allow("storage-root", "game-id", "build-sha256", "input", "selector-role");
        else options.Allow("storage-root", "game-id", "build-sha256", "selector-role");
        var store = new ProfileStore(options.Required("storage-root"), options.Required("game-id"));
        var build = options.Required("build-sha256");
        if (!ProfileStore.ValidHash(build)) throw new ArgumentException("Invalid --build-sha256.");
        var role = SelectorRole(options);
        var file = SelectorFile(store, build, role);

        if (!save)
        {
            FlatYaml.Print(Read(file, store.GameId, build, stored: true, role: role).Fields);
            return 0;
        }

        var proposal = Read(options.Required("input"), store.GameId, build, stored: false, role: role);
        if (role != null) proposal.Fields["selector_role"] = role;
        proposal.Fields["revision"] = checked(proposal.Revision + 1).ToString(CultureInfo.InvariantCulture);
        var content = FlatYaml.Encode(proposal.Fields);
        // Escaping Unicode can make a valid input too large to read back.
        if (Encoding.UTF8.GetByteCount(content) > 65536)
            throw new FormatException("Encoded selector exceeds 64 KiB.");

        ProfileStore.CheckPath(file);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        using var lease = LockSelector(file);
        ProfileStore.CheckPath(file);
        long current = Path.Exists(file) ? Read(file, store.GameId, build, stored: true, role: role).Revision : 0;
        if (current != proposal.Revision)
            throw new InvalidOperationException("Stale selector revision. Load the current selection before saving.");
        FlatYaml.AtomicText(file, content);
        Console.Write(content);
        return 0;
    }

    internal static string? SelectorRole(Options options, string? requiredRole = null)
    {
        if (!options.Has("selector-role")) return null;
        string role = options.Required("selector-role");
        if (role is not ("attachment" or "mount") || (requiredRole != null && role != requiredRole))
            throw new ArgumentException("Unsupported selector role for this command.");
        return role;
    }

    internal static string SelectorFile(ProfileStore store, string build, string? role = null) =>
        Path.Combine(store.GameDirectory, "personal", "selectors", role ?? "", build + ".yaml");

    internal static FileStream LockSelector(string file)
    {
        ProfileStore.CheckPath(file + ".lock");
        return new FileStream(file + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    internal static Dictionary<string, string> ReadStrings(string file)
    {
        var text = ProfileStore.ReadRawText(file).TrimStart('\uFEFF');
        // Require strings even for names like null, true and 001.
        foreach (var line in text.Split('\n'))
        {
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith('#')) continue;
            if (!line[(line.IndexOf(':') + 1)..].TrimStart().StartsWith('"'))
                throw new FormatException("Authoring values must be double-quoted strings.");
        }
        return FlatYaml.Parse(text);
    }

    internal static (Dictionary<string, string> Fields, long Revision) Read(string file, string game, string build,
        bool stored, string? role = null)
    {
        return ValidateSelector(ReadStrings(file), game, build, stored, role);
    }

    internal static (Dictionary<string, string> Fields, long Revision) ValidateSelector(
        Dictionary<string, string> fields, string game, string build, bool stored, string? role)
    {
        var remaining = new Dictionary<string, string>(fields, StringComparer.Ordinal);
        string Required(string key) => remaining.Remove(key, out var value) ? value
            : throw new FormatException("Missing selector field: " + key);
        if (Required("schema_version") != "1") throw new FormatException("Unsupported selector schema.");
        if (Required("game_id") != game || Required("build_sha256") != build)
            throw new FormatException("Selector game or build identity mismatch.");
        bool hasRole = remaining.Remove("selector_role", out var savedRole);
        if ((hasRole && savedRole != role) || (stored && role != null && !hasRole))
            throw new FormatException("Selector role mismatch.");
        var revisionText = Required("revision");
        if (!long.TryParse(revisionText, NumberStyles.None, CultureInfo.InvariantCulture, out var revision)
            || revisionText != revision.ToString(CultureInfo.InvariantCulture) || (stored && revision == 0)) throw new FormatException("Invalid selector revision.");
        var countText = Required("path_count");
        if (!int.TryParse(countText, NumberStyles.None, CultureInfo.InvariantCulture, out var count)
            || countText != count.ToString(CultureInfo.InvariantCulture) || count is < 1 or > AuthoringSelector.MaxDepth) throw new FormatException("Invalid selector path count.");
        var path = new string[count];
        for (int i = 0; i < count; i++) path[i] = Required("path_" + i.ToString(CultureInfo.InvariantCulture));
        var component = Required("component_type");
        _ = new AuthoringSelector(Required("scene_name"), path, component.Length == 0 ? null : component);
        if (remaining.Count != 0) throw new FormatException("Unexpected selector field.");
        return (fields, revision);
    }
}
