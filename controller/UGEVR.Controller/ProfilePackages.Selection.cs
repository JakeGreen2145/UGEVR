namespace UGEVR.Controller;

internal static partial class ProfilePackages
{
    const string DefaultSelection = "default";

    sealed record SharedSelection(string Target, string Build, string Digest, string Revision);

    static string SelectionPath(ProfileStore store) => Path.Combine(store.GameDirectory, "shared-selection.yaml");

    static bool ValidAlternateId(string id) =>
        Guid.TryParseExact(id, "D", out var value) && value != Guid.Empty && value.ToString("D") == id;

    static string AlternatePath(ProfileStore store, string id)
    {
        if (!ValidAlternateId(id)) throw new ArgumentException("Expected a canonical alternate profile ID.");
        var path = Path.Combine(store.GameDirectory, "shared-alternates", id + ".zip");
        ProfileStore.CheckPath(path);
        return path;
    }

    static SharedSelection? ReadSelection(ProfileStore store)
    {
        var path = SelectionPath(store);
        ProfileStore.CheckPath(path);
        string text;
        try { text = ProfileStore.ReadRawText(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        var fields = FlatYaml.Parse(text);
        var target = fields.GetValueOrDefault("target", "");
        var build = fields.GetValueOrDefault("build_sha256", "");
        var digest = fields.GetValueOrDefault("config_sha256", "");
        var revision = fields.GetValueOrDefault("revision", "");
        if (fields.Count != 5 || fields.GetValueOrDefault("schema_version") != "1" ||
            (target != DefaultSelection && !ValidAlternateId(target)) || !ProfileStore.ValidHash(build) ||
            !ProfileStore.ValidHash(digest) || !ValidAlternateId(revision))
            throw new FormatException("Invalid saved shared profile selection.");
        return new(target, build, digest, revision);
    }

    static Package LoadAlternate(ProfileStore store, string id, string build)
    {
        var package = Load(store, AlternatePath(store, id), build);
        if (package.Components != null || package.Metadata["profile_id"] != id)
            throw new FormatException("Invalid saved settings-only alternate profile.");
        return package;
    }

    internal static (ProfileLayer Layer, Dictionary<string, string> Metadata)? ReadSelectedAlternate(
        ProfileStore store, string? build)
    {
        var selection = ReadSelection(store);
        if (selection == null || selection.Target == DefaultSelection) return null;
        var package = LoadAlternate(store, selection.Target, build ?? selection.Build);
        if (selection.Build != package.Metadata["build_sha256"] || selection.Digest != package.Digest)
            throw new FormatException("Selected shared profile changed. Review the selection again.");
        var metadata = store.ValidateMetadata(package.Metadata, build);
        metadata["shared_alternate"] = selection.Target;
        return (ProfileModel.Parse(package.Settings), metadata);
    }

    static Package ReadDefault(ProfileStore store, string build)
    {
        var metadata = store.SharedMetadata(build);
        RequireBuild(metadata);
        var settings = ProfileStore.ReadRawText(Path.Combine(store.GameDirectory, "shared", Config));
        _ = ProfileModel.Parse(settings);
        return new(Identity(store, metadata["shared_profile"], build), settings);
    }

    internal static void RunSharedSelection(ProfileStore store, string action, Options options, Dictionary<string, string> output)
    {
        var build = options.Required("build-sha256");
        bool storing = action is "inspect-alternate" or "store-alternate";
        bool writing = action is "store-alternate" or "select-shared";
        var expected = writing ? options.Required("expected-plan") : null;
        using var lease = writing ? LockShared(store) : null;
        var original = ReadDefault(store, build);
        var previous = ReadSelection(store);
        Package target;
        string targetId;
        if (storing)
        {
            target = Load(store, ArchivePath(options.Required("archive")), build);
            targetId = target.Metadata["profile_id"];
            if (target.Components != null || targetId == original.Metadata["profile_id"])
                throw new FormatException("An alternate must be a settings-only package with a different profile ID.");
            var path = AlternatePath(store, targetId);
            if (Directory.Exists(path) || File.Exists(path))
                throw new IOException("This alternate profile ID is already stored.");
        }
        else
        {
            targetId = options.Required("profile-id");
            target = targetId == DefaultSelection ? original : LoadAlternate(store, targetId, build);
        }

        var plan = Hash(FlatYaml.Encode(new()
        {
            ["operation"] = storing ? "store-shared-alternate-v1" : "select-shared-v1",
            ["game_id"] = store.GameId, ["build_sha256"] = build,
            ["previous_revision"] = previous?.Revision ?? "none",
            ["previous_target"] = previous?.Target ?? DefaultSelection,
            ["previous_build_sha256"] = previous?.Build ?? "none",
            ["previous_config_sha256"] = previous?.Digest ?? "none",
            ["default_profile_id"] = original.Metadata["profile_id"], ["default_config_sha256"] = original.Digest,
            ["target"] = targetId, ["target_config_sha256"] = target.Digest,
            ["archive_sha256"] = target.ArchiveDigest ?? "canonical"
        }));
        if (writing)
        {
            if (expected != plan) throw new InvalidOperationException("Shared profile review changed. Review again.");
            if (storing)
            {
                var path = AlternatePath(store, targetId);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                PublishArchive(path, target);
            }
            else
            {
                FlatYaml.Write(SelectionPath(store), new()
                {
                    ["schema_version"] = "1", ["target"] = targetId, ["build_sha256"] = build,
                    ["config_sha256"] = target.Digest, ["revision"] = Guid.NewGuid().ToString("D")
                });
            }
        }
        Describe(target, build, output);
        output["plan_sha256"] = plan;
        output["target"] = targetId;
        output["current_target"] = action == "select-shared" ? targetId : previous?.Target ?? DefaultSelection;
        output["settings"] = ProfileModel.Serialize(ProfileModel.Parse(target.Settings));
    }
}
