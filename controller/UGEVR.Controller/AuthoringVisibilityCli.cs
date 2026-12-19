using System.Globalization;
using System.Text;
using Ugevr;

namespace UGEVR.Controller;

internal static class AuthoringVisibilityCli
{
    internal static int Run(string[] args)
    {
        if (args.Length == 0 || args[0] is not ("save" or "load" or "unsave"))
            throw new ArgumentException("Use selector visibility save|load|unsave.");
        string action = args[0];
        var options = new Options(args[1..]);
        List<string> allowed = ["storage-root", "game-id", "build-sha256"];
        if (action != "load") allowed.Add("expected-revision");
        if (action == "save") allowed.Add("selector-revision");
        options.Allow(allowed.ToArray());
        var store = new ProfileStore(options.Required("storage-root"), options.Required("game-id"));
        string build = options.Required("build-sha256");
        if (!ProfileStore.ValidHash(build)) throw new ArgumentException("Invalid --build-sha256.");
        string file = Path.Combine(store.GameDirectory, "personal", "visibility", build + ".yaml");
        ProfileStore.CheckPath(file);

        AuthoringVisibilityRecord Validate(Dictionary<string, string> fields)
        {
            var record = AuthoringVisibilityRecord.Read(fields);
            if (record.Game != store.GameId || record.Build != build)
                throw new FormatException("Renderer visibility identity mismatch.");
            return record;
        }

        if (action == "load")
        {
            var stored = AuthoringCli.ReadStrings(file);
            Validate(stored);
            FlatYaml.Print(stored);
            return 0;
        }

        long expected = AuthoringReferenceRecord.ReadRevision(options.Required("expected-revision"));
        string selectorFile = AuthoringCli.SelectorFile(store, build);
        using var selectionLease = action == "save" ? AuthoringCli.LockSelector(selectorFile) : null;
        Dictionary<string, string> next;
        if (action == "save")
        {
            next = AuthoringCli.Read(selectorFile, store.GameId, build, stored: true).Fields;
            if (next["revision"] != options.Required("selector-revision"))
                throw new InvalidOperationException("Stale renderer selector revision.");
            next["selector_revision"] = next["revision"];
            next["mode"] = "hide_eye_color";
        }
        else
        {
            next = new Dictionary<string, string>
            {
                ["schema_version"] = "1", ["game_id"] = store.GameId,
                ["build_sha256"] = build, ["removed"] = "true"
            };
        }
        next["kind"] = AuthoringVisibilityRecord.Kind;
        next["revision"] = checked(expected + 1).ToString(CultureInfo.InvariantCulture);
        Validate(next);
        var content = FlatYaml.Encode(next);
        if (Encoding.UTF8.GetByteCount(content) > 65536)
            throw new FormatException("Encoded visibility record exceeds 64 KiB.");

        if (action == "save") Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        using var lease = AuthoringCli.LockSelector(file);
        ProfileStore.CheckPath(file);
        var current = Path.Exists(file) ? Validate(AuthoringCli.ReadStrings(file)) : null;
        if ((current?.Revision ?? 0) != expected)
            throw new InvalidOperationException("Stale renderer visibility revision.");
        if (action == "unsave" && (current == null || current.Removed))
            throw new InvalidOperationException("No saved renderer visibility to unsave.");
        FlatYaml.AtomicText(file, content);
        Console.Write(content);
        return 0;
    }
}
