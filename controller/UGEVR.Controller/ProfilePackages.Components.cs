using System.IO.Compression;

namespace UGEVR.Controller;

internal static partial class ProfilePackages
{
    const int ComponentLimit = 1024 * 1024;
    static readonly Dictionary<string, string> ComponentPaths = new(StringComparer.Ordinal)
    {
        ["native"] = "components/native.dll",
        ["managed"] = "components/managed.dll",
        ["lua"] = "components/script.lua"
    };

    sealed record Component(string Kind, byte[] Bytes)
    {
        public string Digest { get; } = Hash(Bytes);
    }

    static Component[] ReadComponents(ZipArchive zip, Dictionary<string, string> manifest)
    {
        var components = new List<Component>();
        foreach (var (kind, path) in ComponentPaths)
        {
            if (!manifest.Remove(kind + "_sha256", out var declared)) continue;
            var index = components.Count + 2;
            if (index >= zip.Entries.Count) throw new FormatException("Missing declared component " + kind + ".");
            var bytes = ReadEntry(zip.Entries[index], path, ComponentLimit);
            var component = new Component(kind, bytes);
            if (bytes.Length == 0 || component.Digest != declared)
                throw new FormatException("Empty or mismatched component " + kind + ".");
            components.Add(component);
        }
        if (components.Count == 0 || zip.Entries.Count != components.Count + 2)
            throw new FormatException("V2 requires declared executable components and no extra entries.");
        return components.ToArray();
    }

    static Component[]? ExportComponents(Options options)
    {
        var components = new List<Component>();
        foreach (var (kind, entry) in ComponentPaths)
        {
            var option = kind + "-component";
            if (!options.Has(option)) continue;
            var path = Path.GetFullPath(options.Required(option));
            if (!path.EndsWith(Path.GetExtension(entry), StringComparison.OrdinalIgnoreCase) ||
                path[Path.GetPathRoot(path)!.Length..].Contains(':'))
                throw new ArgumentException("Use a regular " + Path.GetExtension(entry) + " file for --" + option + ".");
            ProfileStore.CheckPath(path);
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length is < 1 or > ComponentLimit)
                throw new FormatException("Component " + kind + " must contain 1 byte through 1 MiB.");
            var bytes = new byte[(int)stream.Length];
            stream.ReadExactly(bytes);
            components.Add(new(kind, bytes));
        }
        return components.Count == 0 ? null : components.ToArray();
    }

    static void DescribeComponents(Package package, Dictionary<string, string> output)
    {
        var components = package.Components!;
        if (components.Length == 1) output["executable_components"] = components[0].Kind;
        else
        {
            var kinds = new string[components.Length];
            for (int i = 0; i < components.Length; i++) kinds[i] = components[i].Kind;
            output["executable_components"] = string.Join(",", kinds);
        }
        output["package_sha256"] = package.ArchiveDigest!;
        output["publisher_trust"] = "unverified";
        output["execution_authorized"] = "false";
        foreach (var component in components)
        {
            output[component.Kind + "_path"] = ComponentPaths[component.Kind];
            output[component.Kind + "_sha256"] = component.Digest;
            output[component.Kind + "_bytes"] = component.Bytes.Length.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    static string SelectionPath(ProfileStore store, string archive, string kind)
    {
        var key = Hash(FlatYaml.Encode(new() { ["archive_path"] = archive, ["component"] = kind }));
        var path = Path.Combine(store.GameDirectory, "component-selections", key + ".yaml");
        ProfileStore.CheckPath(path);
        return path;
    }

    static string? ReadSelection(string path)
    {
        try { return ProfileStore.ReadRawText(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    static string SelectionGeneration(Dictionary<string, string>? record)
    {
        if (record == null) return "initial";
        var generation = record.GetValueOrDefault("generation");
        return generation == "initial" || Guid.TryParseExact(generation, "N", out _)
            ? generation! : throw new FormatException("Invalid component selection record. Revoke it before selecting again.");
    }

    static Dictionary<string, string> Selection(ProfileStore store, Package package, string archive,
        Component component, string generation)
    {
        var data = new Dictionary<string, string>(package.Metadata)
        {
            ["operation"] = "select-component-v1",
            ["selection"] = "selected",
            ["generation"] = generation,
            ["store_game_directory"] = store.GameDirectory,
            ["archive_path"] = archive,
            ["package_sha256"] = package.ArchiveDigest!,
            ["component"] = component.Kind,
            ["component_path"] = ComponentPaths[component.Kind],
            ["component_sha256"] = component.Digest
        };
        data["plan_sha256"] = Hash(FlatYaml.Encode(data));
        return data;
    }

    static bool SelectionMatches(string? saved, Dictionary<string, string>? record, Dictionary<string, string> expected)
    {
        if (record != null && record.TryGetValue("selection_revision", out var revision))
        {
            if (!Guid.TryParseExact(revision, "N", out _)) return false;
            expected = new(expected) { ["selection_revision"] = revision };
        }
        return saved == FlatYaml.Encode(expected);
    }

    public static void RunComponents(ProfileStore store, string action, Options options, Dictionary<string, string> output)
    {
        var archive = ArchivePath(options.Required("archive"), checkFilesystem: action != "revoke-component");
        output["archive_path"] = archive;
        output["execution_authorized"] = "false";
        if (action == "inspect-components")
        {
            var build = options.Required("build-sha256");
            var package = Load(store, archive, build);
            Describe(package, build, output);
            foreach (var entry in package.Components ?? [])
            {
                var path = SelectionPath(store, archive, entry.Kind);
                var saved = ReadSelection(path);
                var savedRecord = saved == null ? null : FlatYaml.Parse(saved);
                var data = Selection(store, package, archive, entry, SelectionGeneration(savedRecord));
                output[entry.Kind + "_plan_sha256"] = data["plan_sha256"];
                bool revoked = savedRecord?.GetValueOrDefault("selection") == "revoked";
                output[entry.Kind + "_selection"] = saved == null || revoked
                    ? "unselected" : SelectionMatches(saved, savedRecord, data) ? "selected" : "stale";
                if (revoked) output[entry.Kind + "_selection_reason"] = "revoked";
            }
            return;
        }

        var kind = options.Required("component");
        if (!ComponentPaths.ContainsKey(kind)) throw new ArgumentException("Select native, managed or lua.");
        output["component"] = kind;
        var record = SelectionPath(store, archive, kind);
        if (action == "revoke-component")
        {
            Directory.CreateDirectory(store.GameDirectory);
            using var revokeLease = LockShared(store);
            Directory.CreateDirectory(Path.GetDirectoryName(record)!);
            FlatYaml.Write(record, new()
            {
                ["schema_version"] = "1", ["selection"] = "revoked", ["generation"] = Guid.NewGuid().ToString("N")
            });
            output["selection"] = "unselected";
            return;
        }

        var targetBuild = options.Required("build-sha256");
        var expected = options.Required("expected-plan");
        if (!ProfileStore.ValidHash(expected)) throw new ArgumentException("Use the plan SHA-256 from inspect-components.");
        Directory.CreateDirectory(store.GameDirectory);
        using var lease = LockShared(store);
        var reviewed = Load(store, archive, targetBuild);
        Component? component = null;
        if (reviewed.Components != null)
        {
            foreach (var entry in reviewed.Components)
                if (entry.Kind == kind) { component = entry; break; }
        }
        if (component == null)
            throw new FormatException("Requested component is absent. Inspect the package again.");
        var savedSelection = ReadSelection(record);
        var priorRecord = savedSelection == null ? null : FlatYaml.Parse(savedSelection);
        var generation = SelectionGeneration(priorRecord);
        var selection = Selection(store, reviewed, archive, component, generation);
        if (expected != selection["plan_sha256"])
            throw new FormatException("Component review changed. Inspect the package again.");
        if (!SelectionMatches(savedSelection, priorRecord, selection))
        {
            selection["selection_revision"] = Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(Path.GetDirectoryName(record)!);
            FlatYaml.Write(record, selection);
        }
        Describe(reviewed, targetBuild, output);
        output["selection"] = "selected";
        output["plan_sha256"] = expected;
    }
}
