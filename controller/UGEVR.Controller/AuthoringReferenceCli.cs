using System.Globalization;
using System.Text;
using Ugevr;

namespace UGEVR.Controller;

internal static class AuthoringReferenceCli
{
    public static int Run(string[] args)
    {
        if (args.Length == 0 || args[0] is not ("save" or "load" or "unsave"))
            throw new ArgumentException("Use selector reference save|load|unsave.");
        var action = args[0];
        var options = new Options(args[1..]);
        var allowed = new List<string> { "storage-root", "game-id", "build-sha256" };
        if (action == "save") allowed.Add("input");
        if (action == "unsave") allowed.Add("expected-revision");
        options.Allow(allowed.ToArray());
        var store = new ProfileStore(options.Required("storage-root"), options.Required("game-id"));
        var build = options.Required("build-sha256");
        if (!ProfileStore.ValidHash(build)) throw new ArgumentException("Invalid --build-sha256.");
        var file = Path.Combine(store.GameDirectory, "personal", "references", build, "mesh-probe-anchor.yaml");
        ProfileStore.CheckPath(file);

        if (action == "load")
        {
            FlatYaml.Print(ReadStored(file, store.GameId, build).Fields);
            return 0;
        }

        Dictionary<string, string> next;
        long expected;
        if (action == "save")
        {
            next = AuthoringCli.ReadStrings(options.Required("input"));
            var proposal = Read(next, store.GameId, build);
            if (proposal.Removed) throw new FormatException("Use unsave to remove a reference.");
            expected = proposal.Revision;
        }
        else
        {
            expected = AuthoringReferenceRecord.ReadRevision(options.Required("expected-revision"));
            if (expected == 0) throw new ArgumentException("Unsave requires a saved revision.");
            next = new Dictionary<string, string>
            {
                ["schema_version"] = "1", ["kind"] = AuthoringReferenceRecord.Kind,
                ["game_id"] = store.GameId, ["build_sha256"] = build, ["removed"] = "true"
            };
        }
        next["revision"] = checked(expected + 1).ToString(CultureInfo.InvariantCulture);
        var content = FlatYaml.Encode(next);
        if (Encoding.UTF8.GetByteCount(content) > 65536)
            throw new FormatException("Encoded reference exceeds 64 KiB.");

        if (action == "save") Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        using var lease = AuthoringCli.LockSelector(file);
        ProfileStore.CheckPath(file);
        var current = Path.Exists(file) ? ReadStored(file, store.GameId, build).Record : null;
        if ((current?.Revision ?? 0) != expected)
            throw new InvalidOperationException("Stale authoring reference revision.");
        if (action == "unsave" && (current == null || current.Removed))
            throw new InvalidOperationException("No saved authoring reference to unsave.");
        FlatYaml.AtomicText(file, content);
        Console.Write(content);
        return 0;
    }

    static (Dictionary<string, string> Fields, AuthoringReferenceRecord Record) ReadStored(
        string file, string game, string build)
    {
        ProfileStore.CheckPath(file);
        var fields = AuthoringCli.ReadStrings(file);
        var record = Read(fields, game, build);
        if (record.Revision == 0) throw new FormatException("Invalid stored reference revision.");
        return (fields, record);
    }

    static AuthoringReferenceRecord Read(Dictionary<string, string> fields, string game, string build)
    {
        var record = AuthoringReferenceRecord.Read(fields);
        if (record.Game != game || record.Build != build)
            throw new FormatException("Authoring reference game or build identity mismatch.");
        return record;
    }
}
