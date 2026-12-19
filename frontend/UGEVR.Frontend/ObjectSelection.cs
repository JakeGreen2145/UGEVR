using System.Globalization;
using System.Text.Json;
using UGEVR.Controller;
using Ugevr;

namespace UGEVR.Frontend;

internal static partial class Program
{
    static async Task<int> SelectObject(string[] arguments)
    {
        var options = new Options(arguments);
        options.Allow("storage-root", "snapshot", "game-id", "build-sha256", "expected-revision", "filter");
        var path = options.Required("snapshot");
        var root = options.Required("storage-root");
        if (!Path.IsPathFullyQualified(path) || !Path.IsPathFullyQualified(root))
            throw new ArgumentException("Use absolute snapshot and storage paths.");
        var store = new ProfileStore(root, options.Required("game-id"));
        var build = options.Required("build-sha256");
        var revision = options.Required("expected-revision");
        if (!ProfileStore.ValidHash(build) ||
            !long.TryParse(revision, NumberStyles.None, CultureInfo.InvariantCulture, out var previous) ||
            previous == long.MaxValue || previous.ToString(CultureInfo.InvariantCulture) != revision)
            throw new ArgumentException("Invalid build or expected revision.");

        ProfileStore.CheckPath(path);
        string[][] rows;
        using (var input = File.OpenRead(path))
        {
            if (input.Length > 2097152) throw new FormatException("Snapshot exceeds 2 MiB.");
            rows = JsonSerializer.Deserialize<string[][]>(input) ?? throw new FormatException("Empty snapshot.");
        }
        if (rows.Length is < 2 or > 2561 || rows[0] is not ["ugevr-objects-v1", var game, var hash] ||
            game != store.GameId || hash != build)
            throw new FormatException("Invalid snapshot or game/build mismatch.");
        var filter = options.Has("filter") ? options.Required("filter") : "";
        var entries = new List<(int Index, string Key)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var ambiguous = new HashSet<string>(StringComparer.Ordinal);
        for (int index = 1; index < rows.Length; ++index)
        {
            var row = rows[index];
            if (row == null || row.Length is < 3 or > 34 || row.Any(s => s == null))
                throw new FormatException("Malformed snapshot row.");
            _ = new AuthoringSelector(row[0], row[2..], row[1] == "" ? null : row[1]);
            var key = JsonSerializer.Serialize(row);
            if (!seen.Add(key)) ambiguous.Add(key);
            if (row.Any(s => s.Contains(filter, StringComparison.OrdinalIgnoreCase))) entries.Add((index, key));
        }

        preferences.Field("Game", store.GameId);
        preferences.Field("Build", build);
        preferences.Field("Store", Display(store.Root));
        preferences.Field("Expected revision", revision);
        Console.WriteLine("Snapshot only. Rows show scene, component (empty for GameObject), then path segments.");
        if (entries.Count == 0) throw new FormatException("No matching rows.");
        const int pageSize = 15;
        for (int page = 0; page < entries.Count; page += pageSize)
        {
            var shown = entries.Skip(page).Take(pageSize).ToArray();
            foreach (var item in shown)
                Console.WriteLine($"{item.Index} {(ambiguous.Contains(item.Key) ? "[ambiguous] " : "")}{item.Key}");
            bool more = page + pageSize < entries.Count;
            Console.WriteLine(more ? "Choose a shown row, N for next or Enter to cancel." : "Choose a shown row or Enter to cancel.");
            var answer = Console.ReadLine();
            if (string.IsNullOrWhiteSpace(answer)) return 0;
            if (more && answer == "N") continue;
            var choice = shown.SingleOrDefault(item => item.Index.ToString(CultureInfo.InvariantCulture) == answer);
            if (choice.Index == 0 || ambiguous.Contains(choice.Key))
                throw new FormatException("Choose a unique row on the current page.");
            var row = rows[choice.Index];
            var fields = new Dictionary<string, string> {
                ["schema_version"] = "1", ["game_id"] = store.GameId, ["build_sha256"] = build,
                ["revision"] = revision, ["scene_name"] = row[0], ["component_type"] = row[1],
                ["path_count"] = (row.Length - 2).ToString(CultureInfo.InvariantCulture)
            };
            for (int i = 2; i < row.Length; ++i)
                fields["path_" + (i - 2).ToString(CultureInfo.InvariantCulture)] = row[i];
            Console.WriteLine(choice.Key);
            Console.WriteLine($"Type SAVE {answer} to replace the stored selection. No live object will be changed.");
            if (Console.ReadLine() != "SAVE " + answer) return 0;
            var temp = Directory.CreateTempSubdirectory("ugevr-selection-");
            var proposal = Path.Combine(temp.FullName, "proposal.yaml");
            try
            {
                FlatYaml.Write(proposal, fields);
                var (exit, text) = await Query("selector", "save", "--storage-root", store.Root,
                    "--game-id", store.GameId, "--build-sha256", build, "--input", proposal);
                var result = FlatYaml.Parse(text);
                if (exit != 0) throw new IOException(result.GetValueOrDefault("error", "Selector save refused."));
                fields["revision"] = (previous + 1).ToString(CultureInfo.InvariantCulture);
                if (fields.Any(kv => result.GetValueOrDefault(kv.Key) != kv.Value))
                    throw new IOException("Unexpected save receipt. Load the selector before retrying.");
                preferences.Field("Saved selector revision", fields["revision"]);
                return 0;
            }
            finally
            {
                File.Delete(proposal);
                temp.Delete();
            }
        }
        return 0;
    }
}
