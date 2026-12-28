using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace UGEVR.Controller;

internal static partial class ProfilePackages
{
    const int SettingsArchiveLimit = 128 * 1024;
    const int ComponentArchiveLimit = 4 * 1024 * 1024;
    const string Manifest = "manifest.yaml";
    const string Config = "config.txt";
    const string SelectorComment = "# UGEVR authoring selector: ";
    static readonly UTF8Encoding Utf8 = new(false, true);

    static string Hash(ReadOnlySpan<byte> bytes)
    {
        Span<byte> digest = stackalloc byte[32];
        SHA256.HashData(bytes, digest);
        return Convert.ToHexStringLower(digest);
    }

    static string Hash(string text)
    {
        int maxBytes = Utf8.GetMaxByteCount(text.Length);
        if (maxBytes <= 512)
        {
            Span<byte> utf8 = stackalloc byte[512];
            int written = Utf8.GetBytes(text, utf8);
            return Hash(utf8[..written]);
        }
        return Hash(Utf8.GetBytes(text).AsSpan());
    }

    sealed record Package(Dictionary<string, string> Metadata, string Settings, Component[]? Components = null,
        string? ArchiveDigest = null, string? ArchiveLayout = null)
    {
        string? cachedDigest;
        string? cachedDigestSettings;

        public string Digest => ReferenceEquals(cachedDigestSettings, Settings)
            ? cachedDigest!
            : (cachedDigest = Hash(cachedDigestSettings = Settings));

        public byte[] ManifestBytes()
        {
            var manifest = new Dictionary<string, string>(Metadata)
            {
                ["package_schema_version"] = Components == null ? "1" : "2",
                ["component"] = Config,
                ["config_sha256"] = Digest,
                ["dependencies"] = "none"
            };
            if (Components != null)
                foreach (var component in Components)
                    manifest[component.Kind + "_sha256"] = component.Digest;
            return Utf8.GetBytes(FlatYaml.Encode(manifest));
        }

        public byte[] Encode() => Encode(ManifestBytes(), Utf8.GetBytes(Settings));

        public byte[] Encode(byte[] manifestBytes, byte[] configBytes)
        {
            using var buffer = new MemoryStream();
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            {
                Write(zip, Manifest, manifestBytes);
                Write(zip, Config, configBytes);
                if (Components != null)
                    foreach (var component in Components)
                        Write(zip, ComponentPaths[component.Kind], component.Bytes);
            }
            return buffer.ToArray();
        }

        static void Write(ZipArchive zip, string name, byte[] bytes)
        {
            var entry = zip.CreateEntry(name, CompressionLevel.NoCompression);
            entry.LastWriteTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
            entry.ExternalAttributes = 0;
            using var stream = entry.Open();
            stream.Write(bytes);
        }
    }

    static Dictionary<string, string> Identity(ProfileStore store, string id, string build) => new()
    {
        ["schema_version"] = "1", ["profile_id"] = id, ["game_id"] = store.GameId, ["build_sha256"] = build
    };

    static byte[] ReadEntry(ZipArchiveEntry entry, string expected, int limit)
    {
        if (entry.FullName != expected || entry.Length > limit || entry.CompressedLength != entry.Length)
            throw new FormatException("Expected bounded, stored profile entry " + expected + ".");
        return ReadBoundedEntry(entry, limit);
    }

    static byte[] ReadBoundedEntry(ZipArchiveEntry entry, int limit)
    {
        if (entry.Length < 0 || entry.Length > limit) throw new FormatException("Profile entry exceeds its size limit.");
        var bytes = new byte[(int)entry.Length];
        using var stream = entry.Open();
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new FormatException("Profile entry exceeds declared length.");
        return bytes;
    }

    static Package Load(ProfileStore store, string path, string build)
    {
        try { return ReadPackage(store, path, build); }
        catch (InvalidDataException error) { throw new FormatException("Invalid settings ZIP.", error); }
    }

    static Package ReadPackage(ProfileStore store, string path, string build)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length > ComponentArchiveLimit) throw new FormatException("Profile archive exceeds 4 MiB.");
        var bytes = new byte[(int)file.Length];
        file.ReadExactly(bytes);
        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        if (zip.Entries.Count is < 2 or > 5) throw new FormatException("Unexpected profile ZIP entry count.");
        var (manifestEntry, configEntry, root) = LocateSettings(zip);
        var manifestBytes = ReadBoundedEntry(manifestEntry, 4096);
        var data = FlatYaml.Parse(Utf8.GetString(manifestBytes));
        if (!data.Remove("package_schema_version", out var version) || version is not ("1" or "2"))
            throw new FormatException("Unsupported package schema version.");
        if (version == "1" && (zip.Entries.Count > (root.Length == 0 ? 2 : 3) || bytes.Length > SettingsArchiveLimit))
            throw new FormatException("V1 requires only manifest.yaml and config.txt within 128 KiB.");
        if (version == "2" && (root.Length != 0 || zip.Entries[0] != manifestEntry || zip.Entries[1] != configEntry))
            throw new FormatException("V2 requires the canonical controller profile ZIP layout.");
        if (!data.Remove("component", out var component) || component != Config ||
            !data.Remove("dependencies", out var dependencies) || dependencies != "none" ||
            !data.Remove("config_sha256", out var digest))
            throw new FormatException("Expected profile settings with no dependencies.");
        var components = version == "2" ? ReadComponents(zip, data) : null;
        var identity = store.ValidateMetadata(data, build);
        RequireBuild(identity);
        var configBytes = ReadBoundedEntry(configEntry, 65536);
        var settings = CanonicalSettings(Utf8.GetString(configBytes), store.GameId, build);
        var package = new Package(Identity(store, identity["shared_profile"], build), settings,
            components, components == null ? null : Hash(bytes));
        if (package.Digest != digest) throw new FormatException("Profile settings hash mismatch.");
        var canonicalManifest = package.ManifestBytes();
        var canonicalConfig = Utf8.GetBytes(package.Settings);
        if (bytes.AsSpan().SequenceEqual(package.Encode(canonicalManifest, canonicalConfig))) return package;
        if (version == "2") throw new FormatException("Expected an unmodified controller v2 profile ZIP.");
        if (!manifestBytes.AsSpan().SequenceEqual(canonicalManifest) ||
            !configBytes.AsSpan().SequenceEqual(canonicalConfig))
            throw new FormatException("Repacked settings require canonical manifest and config payloads.");
        ValidateSettingsEnvelope(bytes, zip, manifestEntry, manifestBytes, configEntry, configBytes, root);
        return package with { ArchiveDigest = Hash(bytes), ArchiveLayout = root.Length == 0 ? "flat" : "single-root" };
    }

    // Keep the portable selector with the settings so one replacement or rollback
    // moves both. The settings reader treats it as a comment. It grants no live approval.
    static string? SelectorPayload(string settings)
    {
        string? payload = null;
        foreach (var line in settings.Split('\n'))
        {
            if (!line.StartsWith(SelectorComment, StringComparison.Ordinal)) continue;
            if (payload != null) throw new FormatException("Duplicate packaged authoring selector.");
            payload = line[SelectorComment.Length..].TrimEnd('\r');
        }
        return payload;
    }

    static string EncodeSelector(Dictionary<string, string> fields, string game, string build)
    {
        AuthoringCli.ValidateSelector(fields, game, build, stored: false, fields.GetValueOrDefault("selector_role"));
        if (fields.GetValueOrDefault("selector_role") is not (null or "attachment" or "mount"))
            throw new FormatException("Unsupported packaged selector role.");
        var canonical = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in fields.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            canonical.Add(key, key == "revision" ? "0" : value);
        return Convert.ToBase64String(Utf8.GetBytes(FlatYaml.Encode(canonical)));
    }

    static string CanonicalSettings(string text, string game, string build, string? selectorFile = null)
    {
        var settings = ProfileModel.Serialize(ProfileModel.Parse(text));
        string? selector = selectorFile != null
            ? EncodeSelector(AuthoringCli.ReadStrings(selectorFile), game, build)
            : SelectorPayload(text) is { } payload
                ? EncodeSelector(FlatYaml.Parse(Utf8.GetString(Convert.FromBase64String(payload))), game, build)
                : null;
        return WithSelector(settings, selector);
    }

    static string WithSelector(string settings, string? selector)
    {
        var combined = selector == null ? settings : SelectorComment + selector + "\n" + settings;
        if (Utf8.GetByteCount(combined) > 65536)
            throw new FormatException("Profile settings and authoring metadata exceed 64 KiB.");
        return combined;
    }

    static void RequireBuild(Dictionary<string, string> identity)
    {
        if (identity["build_evidence"] == "unverified")
            throw new FormatException("Profile packages require a matching declared build fingerprint.");
    }

    static string? PublishArchive(string path, Package package)
    {
        var bytes = package.Encode();
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(bytes);
                file.Flush(flushToDisk: true);
            }
            File.Move(temporary, path);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        return package.Components == null ? null : Hash(bytes);
    }

    internal static FileStream LockShared(ProfileStore store)
    {
        var lockPath = Path.Combine(store.GameDirectory, "shared.lock");
        ProfileStore.CheckPath(lockPath);
        return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    // Bind the receipt to both exact file snapshots, including comments and BOM.
    static string RollbackId(Package installed, string previous) =>
        Hash(FlatYaml.Encode(installed.Metadata) + installed.Digest + Hash(previous));

    static string BackupPath(ProfileStore store, string id)
    {
        var path = Path.Combine(store.GameDirectory, "rollback", id + ".txt");
        ProfileStore.CheckPath(path);
        return path;
    }

    public static void Rollback(ProfileStore store, string id, string build, Dictionary<string, string> output)
    {
        if (!ProfileStore.ValidHash(id)) throw new ArgumentException("Expected a lowercase SHA-256 rollback ID.");
        using var lease = LockShared(store);
        var current = store.SharedMetadata(build);
        RequireBuild(current);
        var file = Path.Combine(store.GameDirectory, "shared", Config);
        var installed = new Package(Identity(store, current["shared_profile"], build), ProfileStore.ReadRawText(file));
        var previous = ProfileStore.ReadRawText(BackupPath(store, id));
        _ = ProfileModel.Parse(previous);
        if (RollbackId(installed, previous) != id)
            throw new FormatException("Shared profile, installed settings or rollback backup changed.");
        FlatYaml.AtomicText(file, previous);
        output["shared_profile"] = current["shared_profile"];
        output["build_sha256"] = build;
        output["config_sha256"] = Hash(previous);
        output["rollback_id"] = id;
    }

    static string? Previous(ProfileStore store, Package package, string build, string directory)
    {
        var current = store.SharedMetadata(build);
        if (current["shared_profile"] == "absent") return null;
        RequireBuild(current);
        if (current["shared_profile"] != package.Metadata["profile_id"])
            throw new FormatException("Installed shared profile ID differs from package.");
        var previous = ProfileStore.ReadRawText(Path.Combine(directory, Config));
        _ = ProfileModel.Parse(previous);
        return previous;
    }

    static string Plan(string directory, Package package, string? previous)
    {
        var settingsPlan = Hash(System.Text.Json.JsonSerializer.Serialize(new[] { "shared-import-v1", directory,
            FlatYaml.Encode(package.Metadata), package.Digest, previous == null ? "absent" : Hash(previous) }));
        return package.ArchiveDigest == null ? settingsPlan : Hash(settingsPlan + package.ArchiveDigest);
    }

    static (Package Result, string Plan) PrepareImport(string directory, Package package, string? previous, string[] keep)
    {
        var plan = Plan(directory, package, previous);
        if (keep.Length == 0) return (package, plan);
        if (previous == null) throw new FormatException("Keeping shared settings requires an installed shared profile.");

        var current = ProfileModel.Parse(previous);
        var incoming = ProfileModel.Parse(package.Settings);
        var values = new Dictionary<string, string>(incoming.Values);
        foreach (var key in keep)
        {
            if (!current.Values.TryGetValue(key, out var value) || value == incoming.Values.GetValueOrDefault(key))
                throw new FormatException($"No differing installed shared value for {key}. Inspect again.");
            values[key] = value;
        }
        bool unchanged = current.Values.Count == values.Count;
        if (unchanged)
        {
            foreach (var pair in values)
                if (current.Values.GetValueOrDefault(pair.Key) != pair.Value) { unchanged = false; break; }
        }
        var result = package with
        {
            Settings = unchanged && SelectorPayload(previous) == SelectorPayload(package.Settings) ? previous
                : WithSelector(ProfileModel.Serialize(new(checked(current.Revision + 1), values)),
                    SelectorPayload(package.Settings))
        };
        var reviewedPlan = Hash(FlatYaml.Encode(new()
        {
            ["operation"] = "shared-import-keep-v1", ["base_plan_sha256"] = plan,
            ["keep_shared"] = string.Join(",", keep), ["result_sha256"] = result.Digest
        }));
        return (result, reviewedPlan);
    }

    static Package Inspect(ProfileStore store, Package package, string build, string directory,
        Dictionary<string, string> output, string[] keep)
    {
        var previous = Previous(store, package, build, directory);
        var (result, plan) = PrepareImport(directory, package, previous, keep);
        output["change"] = previous == null ? "install" : previous == result.Settings ? "unchanged" : "replace";
        output["plan_sha256"] = plan;
        output["previous_sha256"] = previous == null ? "absent" : Hash(previous);
        var current = previous == null ? null : ProfileModel.Parse(previous).Values;
        var incoming = ProfileModel.Parse(package.Settings).Values;
        var final = keep.Length == 0 ? incoming : ProfileModel.Parse(result.Settings).Values;
        foreach (var setting in ProfileModel.Settings.Values)
        {
            var before = current?.GetValueOrDefault(setting.Name) ?? "unset";
            var after = incoming.GetValueOrDefault(setting.Name, "unset");
            if (before == after) continue;
            var field = setting.Name.Replace('.', '_');
            output["current_" + field] = before;
            output["incoming_" + field] = after;
            if (keep.Length != 0) output["result_" + field] = final.GetValueOrDefault(setting.Name, "unset");
            output[field + "_apply"] = setting.Apply.ToString().ToLowerInvariant();
        }
        return result;
    }

    static Package Install(ProfileStore store, Package package, string build, string directory,
        Dictionary<string, string> output, string? expected, string[] keep)
    {
        Directory.CreateDirectory(store.GameDirectory);
        using var lease = LockShared(store);
        var previous = Previous(store, package, build, directory);
        var (result, plan) = PrepareImport(directory, package, previous, keep);
        if (expected != null && expected != plan)
            throw new FormatException("Package or shared destination changed. Inspect again.");
        if (previous != null)
        {
            var file = Path.Combine(directory, Config);
            if (previous == result.Settings) return result;

            var id = RollbackId(result, previous);
            var backup = BackupPath(store, id);
            Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
            // A retry after interruption may already have published this snapshot.
            if (File.Exists(backup))
            {
                if (ProfileStore.ReadRawText(backup) != previous)
                    throw new FormatException("Existing rollback backup is damaged.");
            }
            else FlatYaml.AtomicText(backup, previous);
            FlatYaml.AtomicText(file, result.Settings);
            output["rollback_id"] = id;
            return result;
        }

        var staging = directory + "." + Guid.NewGuid().ToString("N") + ".tmp";
        Directory.CreateDirectory(staging);
        try
        {
            FlatYaml.Write(Path.Combine(staging, "profile.yaml"), package.Metadata);
            FlatYaml.AtomicText(Path.Combine(staging, Config), package.Settings);
            Directory.Move(staging, directory);
        }
        finally
        {
            if (Directory.Exists(staging))
            {
                File.Delete(Path.Combine(staging, Config));
                File.Delete(Path.Combine(staging, "profile.yaml"));
                Directory.Delete(staging);
            }
        }
        return result;
    }

    static string ArchivePath(string archive, bool checkFilesystem = true)
    {
        var path = Path.GetFullPath(archive);
        if (checkFilesystem) ProfileStore.CheckPath(path);
        if (!path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
            path[Path.GetPathRoot(path)!.Length..].Contains(':'))
            throw new ArgumentException("Use a regular .zip archive path.");
        return path;
    }

    public static void ConvertUevr(ProfileStore store, string profileId, string build, string source,
        Dictionary<string, string> output, string? selected, string? archive, string? expected, Options options)
    {
        var metadata = Identity(store, profileId, build);
        RequireBuild(store.ValidateMetadata(metadata, build));
        var path = Path.GetFullPath(source);
        if (!path.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) ||
            path[Path.GetPathRoot(path)!.Length..].Contains(':'))
            throw new ArgumentException("Use a regular UEVR config text file.");
        ProfileStore.CheckPath(path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > 65536) throw new FormatException("UEVR config exceeds 64 KiB.");
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);

        const string key = "OpenXR_ResolutionScale";
        const string target = "Rendering.RenderScale";
        if (selected != null && selected != key)
            throw new ArgumentException($"Unsupported UEVR selection. Select {key}.");
        var destination = archive == null ? null : ArchivePath(archive);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var unsupported = new List<string>();
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        static bool IsValidUevrKey(string name)
        {
            if (name.Length is 0 or > 128) return false;
            for (int j = 0; j < name.Length; j++)
            {
                char c = name[j];
                if (!char.IsAsciiLetterOrDigit(c) && c is not ('_' or '.' or '-')) return false;
            }
            return true;
        }
        static bool ContainsControl(string text)
        {
            for (int j = 0; j < text.Length; j++)
                if (char.IsControl(text[j])) return true;
            return false;
        }
        static bool IsDecimalToken(string text)
        {
            if (text.Length == 0) return false;
            for (int j = 0; j < text.Length; j++)
                if (!char.IsAsciiDigit(text[j]) && text[j] != '.') return false;
            return true;
        }

        var lines = Utf8.GetString(bytes).Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i].EndsWith('\r') && i < lines.Length - 1 ? lines[i][..^1] : lines[i];
            if (line.Length == 0) continue;
            var equal = line.IndexOf('=');
            var name = equal < 0 ? "" : line[..equal];
            if (!IsValidUevrKey(name))
                throw new FormatException($"Unsupported UEVR config syntax on line {i + 1}. Expected a flat key=value entry.");
            if (!seen.Add(name))
                throw new FormatException($"Conflicting duplicate UEVR setting on line {i + 1}: {name}.");
            var value = line[(equal + 1)..];
            if (name != key)
            {
                if (selected == null)
                    throw new FormatException($"Unsupported UEVR setting on line {i + 1}: {name}.");
                if (value.Length == 0 || ContainsControl(value))
                    throw new FormatException($"Malformed UEVR value on line {i + 1}: {name}.");
                unsupported.Add(name);
                continue;
            }
            if (!IsDecimalToken(value))
                throw new FormatException($"Invalid {key} on line {i + 1}. Expected an invariant decimal.");
            try { values.Add(target, ProfileModel.Validate(target, value)); }
            catch (ArgumentException error)
            {
                throw new FormatException($"Unsupported {key} on line {i + 1}. Use a decimal from 0.25 through 2.", error);
            }
        }
        if (values.Count == 0) throw new FormatException($"UEVR config must contain {key}.");

        var components = ExportComponents(options);
        var package = new Package(metadata, CanonicalSettings(ProfileModel.Serialize(new ProfileLayer(0, values)),
            store.GameId, build, options.Has("authoring-selector") ? options.Required("authoring-selector") : null), components);
        if (components != null) package = package with { ArchiveDigest = Hash(package.Encode()) };
        var sourceHash = Hash(bytes);
        var planFields = new Dictionary<string, string>
        {
            ["operation"] = "uevr-conversion-v1", ["source_sha256"] = sourceHash,
            ["manifest_identity"] = FlatYaml.Encode(metadata), ["config_sha256"] = package.Digest
        };
        if (selected != null) planFields["selected_setting"] = selected;
        if (selected != null || components != null || options.Has("authoring-selector"))
            planFields["archive_path"] = destination!;
        if (package.ArchiveDigest != null) planFields["package_sha256"] = package.ArchiveDigest;
        var plan = Hash(FlatYaml.Encode(planFields));
        if (expected != null)
        {
            if (expected != plan) throw new FormatException("UEVR conversion plan changed or is invalid. Inspect the source again.");
            PublishArchive(destination!, package);
        }
        Describe(package, build, output);
        output["source_sha256"] = sourceHash;
        output["plan_sha256"] = plan;
        output["source_setting"] = key;
        output["target_setting"] = target;
        output["target_value"] = values[target];
        if (destination != null) output["archive_path"] = destination;
        if (selected != null)
        {
            output["unsupported_count"] = unsupported.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
            unsupported.Sort(StringComparer.Ordinal);
            output["unsupported_settings"] = string.Join(", ", unsupported);
        }
    }

    public static void Run(ProfileStore store, string action, string archive, string build,
        Dictionary<string, string> output, string? expected, string? keepShared, Options options)
    {
        string[] keep;
        if (keepShared == null) keep = [];
        else
        {
            keep = keepShared.Split(',');
            Array.Sort(keep, StringComparer.Ordinal);
            for (int i = 0; i < keep.Length; i++)
            {
                if (!ProfileModel.Settings.ContainsKey(keep[i]) ||
                    (i > 0 && string.Equals(keep[i], keep[i - 1], StringComparison.Ordinal)))
                    throw new ArgumentException("--keep-shared requires distinct canonical setting names separated by commas.");
            }
        }
        if (keep.Length != 0 && action == "import" && expected == null)
            throw new ArgumentException("Keeping shared settings requires --expected-plan from inspect-package.");
        var path = ArchivePath(archive);
        var directory = Path.Combine(store.GameDirectory, "shared");
        Package package;
        if (action == "export")
        {
            var identity = store.SharedMetadata(build);
            RequireBuild(identity);
            var file = Path.Combine(directory, Config);
            if (!File.Exists(file)) throw new FileNotFoundException("Shared config.txt required for export.");
            var components = ExportComponents(options);
            package = new(Identity(store, identity["shared_profile"], build),
                CanonicalSettings(ProfileStore.ReadRawText(file), store.GameId, build,
                    options.Has("authoring-selector") ? options.Required("authoring-selector") : null), components);
            package = package with { ArchiveDigest = PublishArchive(path, package) };
            output["omitted"] = "global,personal,session,local calibration,comments,paths,secrets,evidence,activation," +
                (components == null ? "code" : "unselected code") + ",caches,all other files";
        }
        else
        {
            package = Load(store, path, build);
            if (action == "import" && package.Components != null && expected == null)
                throw new ArgumentException("V2 settings import requires --expected-plan from inspect-package.");
            if (action == "import" && SelectorPayload(package.Settings) != null && expected == null)
                throw new ArgumentException("Authoring metadata import requires --expected-plan from inspect-package.");
            if (action == "import" && package.ArchiveLayout != null && expected == null)
                throw new ArgumentException("Repacked settings import requires --expected-plan from inspect-package.");
            if (keep.Length != 0)
            {
                output["keep_shared"] = string.Join(",", keep);
                output["archive_config_sha256"] = package.Digest;
            }
            package = action == "inspect-package" ? Inspect(store, package, build, directory, output, keep)
                : Install(store, package, build, directory, output, expected, keep);
        }
        Describe(package, build, output);
    }

    static void Describe(Package package, string build, Dictionary<string, string> output)
    {
        output["shared_profile"] = package.Metadata["profile_id"];
        output["build_sha256"] = build;
        output["package_schema_version"] = package.Components == null ? "1" : "2";
        output["config_sha256"] = package.Digest;
        output["executable_components"] = "none";
        output["execution_authorized"] = "false";
        if (SelectorPayload(package.Settings) is { } selector)
        {
            var bytes = Convert.FromBase64String(selector);
            output["authoring_selector_sha256"] = Hash(bytes);
            output["authoring_selector"] = Utf8.GetString(bytes);
        }
        if (package.ArchiveLayout != null)
        {
            output["archive_layout"] = package.ArchiveLayout;
            output["package_sha256"] = package.ArchiveDigest!;
        }
        if (package.Components != null) DescribeComponents(package, output);
    }
}
