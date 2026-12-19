using System.Globalization;
using System.Text;
using Ugevr;

namespace UGEVR.Controller;

internal static class AuthoringMountCli
{
    public static int Run(string[] args)
    {
        if (args.Length == 0 || args[0] is not ("save" or "load" or "unsave"))
            throw new ArgumentException("Use selector mount save|load|unsave.");
        string action = args[0];
        var options = new Options(args[1..]);
        List<string> allowed = ["storage-root", "game-id", "build-sha256", "selector-role"];
        if (action != "load") allowed.Add("expected-revision");
        if (action == "save") allowed.AddRange(["selector-revision", "offset-world", "rotation-xyzw"]);
        options.Allow(allowed.ToArray());
        var store = new ProfileStore(options.Required("storage-root"), options.Required("game-id"));
        string build = options.Required("build-sha256");
        if (!ProfileStore.ValidHash(build)) throw new ArgumentException("Invalid --build-sha256.");
        var role = AuthoringCli.SelectorRole(options, "mount");
        string file = Path.Combine(store.GameDirectory, "personal", "mounts", role ?? "", build + ".yaml");
        ProfileStore.CheckPath(file);

        if (action == "load")
        {
            var current = AuthoringCli.ReadStrings(file);
            Validate(current, store.GameId, build, role);
            FlatYaml.Print(current);
            return 0;
        }

        long expected = AuthoringReferenceRecord.ReadRevision(options.Required("expected-revision"));
        string selector = AuthoringCli.SelectorFile(store, build, role);
        // The selector lease remains held through publication, in the same order as visibility writes.
        using var selectorLease = action == "save" ? AuthoringCli.LockSelector(selector) : null;
        Dictionary<string, string> next;
        if (action == "save")
        {
            next = AuthoringCli.Read(selector, store.GameId, build, stored: true, role: role).Fields;
            if (next["revision"] != options.Required("selector-revision"))
                throw new InvalidOperationException("Stale camera mount selector revision.");
            next["selector_revision"] = next["revision"];
            next["offset_world"] = AttachmentCli.Vector(options.Required("offset-world"), 3);
            next["rotation_xyzw"] = AttachmentCli.Vector(options.Required("rotation-xyzw"), 4);
        }
        else
        {
            next = new Dictionary<string, string>
            {
                ["schema_version"] = "1", ["game_id"] = store.GameId,
                ["build_sha256"] = build, ["removed"] = "true"
            };
        }
        next["kind"] = "camera_mount";
        if (role != null) next["selector_role"] = role;
        next["revision"] = checked(expected + 1).ToString(CultureInfo.InvariantCulture);
        Validate(next, store.GameId, build, role);
        string content = FlatYaml.Encode(next);
        if (Encoding.UTF8.GetByteCount(content) > 65536)
            throw new FormatException("Encoded mount exceeds 64 KiB.");

        if (action == "save") Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        using var lease = AuthoringCli.LockSelector(file);
        ProfileStore.CheckPath(file);
        var stored = Path.Exists(file) ? AuthoringCli.ReadStrings(file) : null;
        if ((stored == null ? 0 : Validate(stored, store.GameId, build, role)) != expected)
            throw new InvalidOperationException("Stale camera mount revision.");
        if (action == "unsave" && (stored == null || stored.ContainsKey("removed")))
            throw new InvalidOperationException("No saved camera mount to unsave.");
        FlatYaml.AtomicText(file, content);
        Console.Write(content);
        return 0;
    }

    static long Validate(Dictionary<string, string> fields, string game, string build, string? role)
    {
        string Get(string key) => fields.TryGetValue(key, out string? value)
            ? value : throw new FormatException("Missing camera mount field: " + key);
        if (Get("schema_version") != "1" || Get("kind") != "camera_mount" ||
            Get("game_id") != game || Get("build_sha256") != build)
            throw new FormatException("Camera mount identity or schema mismatch.");
        if (role != fields.GetValueOrDefault("selector_role"))
            throw new FormatException("Camera mount selector role mismatch.");
        int roleFields = role == null ? 0 : 1;
        long revision = AuthoringReferenceRecord.ReadRevision(Get("revision"));
        if (revision == 0) throw new FormatException("Invalid stored camera mount revision.");
        if (fields.TryGetValue("removed", out var removed))
        {
            if (removed != "true" || fields.Count != 6 + roleFields)
                throw new FormatException("Invalid camera mount removal marker.");
            return revision;
        }
        long count = AuthoringReferenceRecord.ReadRevision(Get("path_count"));
        string type = Get("component_type");
        if (count is < 1 or > AuthoringSelector.MaxDepth || fields.Count != 11 + count + roleFields ||
            AuthoringReferenceRecord.ReadRevision(Get("selector_revision")) == 0 ||
            (type != "" && !type.StartsWith("UnityEngine.Transform, ", StringComparison.Ordinal)))
            throw new FormatException("Invalid camera mount selector.");
        var path = new string[(int)count];
        for (int i = 0; i < path.Length; ++i)
            path[i] = Get("path_" + i.ToString(CultureInfo.InvariantCulture));
        _ = new AuthoringSelector(Get("scene_name"), path, type.Length == 0 ? null : type);
        _ = AttachmentCli.Vector(Get("offset_world"), 3);
        _ = AttachmentCli.Vector(Get("rotation_xyzw"), 4);
        return revision;
    }
}
