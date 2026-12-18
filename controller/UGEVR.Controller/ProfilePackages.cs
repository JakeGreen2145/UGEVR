using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace UGEVR.Controller;

internal static class ProfilePackages
{
    const int ArchiveLimit = 128 * 1024;
    const string Manifest = "manifest.yaml";
    const string Config = "config.txt";
    static readonly UTF8Encoding Utf8 = new(false, true);

    sealed record Package(Dictionary<string, string> Metadata, string Settings)
    {
        public string Digest => Convert.ToHexStringLower(SHA256.HashData(Utf8.GetBytes(Settings)));

        public byte[] Encode()
        {
            var manifest = new Dictionary<string, string>(Metadata)
            {
                ["package_schema_version"] = "1",
                ["component"] = Config,
                ["config_sha256"] = Digest,
                ["dependencies"] = "none"
            };
            using var buffer = new MemoryStream();
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            {
                Write(zip, Manifest, FlatYaml.Encode(manifest));
                Write(zip, Config, Settings);
            }
            return buffer.ToArray();
        }

        static void Write(ZipArchive zip, string name, string text)
        {
            var entry = zip.CreateEntry(name, CompressionLevel.NoCompression);
            entry.LastWriteTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
            entry.ExternalAttributes = 0;
            using var stream = entry.Open();
            stream.Write(Utf8.GetBytes(text));
        }
    }

    static Dictionary<string, string> Identity(ProfileStore store, string id, string build) => new()
    {
        ["schema_version"] = "1", ["profile_id"] = id, ["game_id"] = store.GameId, ["build_sha256"] = build
    };

    static string ReadEntry(ZipArchiveEntry entry, string expected, int limit)
    {
        if (entry.FullName != expected || entry.Length > limit || entry.CompressedLength != entry.Length)
            throw new FormatException("Expected bounded, stored profile entry " + expected + ".");
        var bytes = new byte[(int)entry.Length];
        using var stream = entry.Open();
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new FormatException("Profile entry exceeds declared length.");
        return Utf8.GetString(bytes);
    }

    static Package Load(ProfileStore store, string path, string build)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length > ArchiveLimit) throw new FormatException("Profile archive exceeds 128 KiB.");
        var bytes = new byte[(int)file.Length];
        file.ReadExactly(bytes);
        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        if (zip.Entries.Count != 2) throw new FormatException("Expected only manifest.yaml and config.txt.");
        var data = FlatYaml.Parse(ReadEntry(zip.Entries[0], Manifest, 4096));
        if (!data.Remove("package_schema_version", out var version) || version != "1")
            throw new FormatException("Unsupported package schema version.");
        if (!data.Remove("component", out var component) || component != Config ||
            !data.Remove("dependencies", out var dependencies) || dependencies != "none" ||
            !data.Remove("config_sha256", out var digest))
            throw new FormatException("Expected a settings-only package with no dependencies.");
        var identity = store.ValidateMetadata(data, build);
        RequireBuild(identity);
        var settings = ProfileModel.Parse(ReadEntry(zip.Entries[1], Config, 65536));
        var package = new Package(Identity(store, identity["shared_profile"], build), ProfileModel.Serialize(settings));
        if (package.Digest != digest) throw new FormatException("Profile settings hash mismatch.");
        // V1 is a canonical stored ZIP. Check local headers too, including bytes
        // ignored by ZIP readers (extra fields, prefixes, comments and trailers).
        if (!bytes.AsSpan().SequenceEqual(package.Encode()))
            throw new FormatException("Expected an unmodified controller v1 settings ZIP.");
        return package;
    }

    static void RequireBuild(Dictionary<string, string> identity)
    {
        if (identity["build_evidence"] == "unverified")
            throw new FormatException("Profile packages require a matching declared build fingerprint.");
    }

    static void PublishArchive(string path, Package package)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                file.Write(package.Encode());
            File.Move(temporary, path);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    static void Install(ProfileStore store, Package package, string build, string directory)
    {
        Directory.CreateDirectory(store.GameDirectory);
        var lockPath = Path.Combine(store.GameDirectory, "shared.lock");
        ProfileStore.CheckPath(lockPath);
        using var lease = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var current = store.SharedMetadata(build);
        if (current["shared_profile"] != "absent")
        {
            RequireBuild(current);
            if (current["shared_profile"] != package.Metadata["profile_id"])
                throw new FormatException("Installed shared profile ID differs from package.");
            var file = Path.Combine(directory, Config);
            _ = ProfileStore.Read(file);
            FlatYaml.AtomicText(file, package.Settings);
            return;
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
    }

    public static void Run(ProfileStore store, string action, string archive, string build, Dictionary<string, string> output)
    {
        var path = Path.GetFullPath(archive);
        ProfileStore.CheckPath(path);
        if (!path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
            path[Path.GetPathRoot(path)!.Length..].Contains(':'))
            throw new ArgumentException("Use a regular .zip archive path.");
        var directory = Path.Combine(store.GameDirectory, "shared");
        Package package;
        if (action == "export")
        {
            var identity = store.SharedMetadata(build);
            RequireBuild(identity);
            var file = Path.Combine(directory, Config);
            if (!File.Exists(file)) throw new FileNotFoundException("Shared config.txt required for export.");
            package = new(Identity(store, identity["shared_profile"], build), ProfileModel.Serialize(ProfileStore.Read(file)));
            PublishArchive(path, package);
            output["omitted"] = "global,personal,session,local calibration,comments,paths,secrets,evidence,activation,code,caches,all other files";
        }
        else
        {
            try { package = Load(store, path, build); }
            catch (InvalidDataException error) { throw new FormatException("Invalid settings ZIP.", error); }
            Install(store, package, build, directory);
        }
        output["shared_profile"] = package.Metadata["profile_id"];
        output["build_sha256"] = build;
        output["package_schema_version"] = "1";
        output["config_sha256"] = package.Digest;
        output["executable_components"] = "none";
    }
}
