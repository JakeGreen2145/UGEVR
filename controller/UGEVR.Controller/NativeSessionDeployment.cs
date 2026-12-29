#nullable enable

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace UGEVR.Controller;

internal static class NativeSessionDeployment
{
    internal const string ReceiptName = "deployment-receipt.yaml";
    internal const string ReleaseMarker = "# UGEVR release: native session deployment";
    private static readonly string LoaderConfig = Path.Combine("BepInEx", "config", "BepInEx.cfg");
    private static readonly byte[] MinimalConfig = "[Chainloader]\nHideManagerGameObject = true\n"u8.ToArray();
    // BepInEx 5.4.23.5 expands the minimal file to this exact release template on first launch.
    private const string ExpandedConfigHash = "3242f51c5393320a62629921512da863e47bfd837528b635c253f390c9a01c96";
    private static readonly StringComparer PathComparer = StringComparer.OrdinalIgnoreCase;
    private static readonly JsonSerializerOptions Scalars = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    internal static bool UsesNativeBackend(Options options)
    {
        if (!options.Has("deployment-script")) return true;
        var script = options.Required("deployment-script");
        if (PathComparer.Equals(script, "native")) return true;

        // The desktop frontend supplies a fixed script path. A release can opt
        // that path into native deployment without changing legacy scripts.
        var releaseScript = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "scripts", "Deploy-Session.ps1"));
        if (!PathComparer.Equals(Path.GetFullPath(script), releaseScript) || !File.Exists(releaseScript)) return false;
        using var stream = File.OpenRead(releaseScript);
        var marker = Encoding.UTF8.GetBytes(ReleaseMarker + "\n");
        Span<byte> prefix = stackalloc byte[marker.Length];
        return stream.ReadAtLeast(prefix, prefix.Length, false) == prefix.Length &&
            prefix.SequenceEqual(marker);
    }

    internal static void Deploy(string gameRoot, string sessionDirectory, string distributionRoot,
        IEnumerable<string> replaceRelativePaths, int expectedProcessId = 0)
    {
        var (root, session, receiptPath) = CheckRoots(gameRoot, sessionDirectory, expectedProcessId);
        var distribution = FullDirectory(distributionRoot);
        if (!Directory.Exists(distribution)) throw new IOException("Distribution root must exist.");
        if (Overlaps(root, distribution) || Overlaps(session, distribution))
            throw new IOException("Distribution, game and session roots must be separate.");
        CheckPath(distribution);

        var receipt = new Receipt(Guid.NewGuid().ToString("N"), root, distribution, "deploying");
        var selected = replaceRelativePaths.Select(path => Path.GetRelativePath(root, CheckedPath(root, path)))
            .ToHashSet(PathComparer);
        var conflicts = new SortedSet<string>(PathComparer);
        var seen = new HashSet<string>(PathComparer);
        foreach (var source in DistributionFiles(distribution).Order(StringComparer.Ordinal))
        {
            var relative = Path.GetRelativePath(distribution, source);
            var target = CheckedPath(root, relative);
            if (!seen.Add(target)) throw new IOException($"Duplicate deployment path: {relative}");
            // A packaged template is only a default. Even explicit replacement
            // selections must leave an existing user configuration alone.
            if (PathComparer.Equals(relative, LoaderConfig) && Exists(target)) continue;
            var deployed = Hash(source) ?? throw new IOException($"Distribution file disappeared: {relative}");
            var original = Hash(target);
            if (original != null && original != deployed && !selected.Contains(relative)) conflicts.Add(relative);
            receipt.Files.Add(new(relative, deployed, original, original != deployed, "pending"));
        }
        if (receipt.Files.Count == 0) throw new IOException("Distribution contains no files.");
        bool Includes(string relative) => seen.Contains(Path.GetFullPath(relative, root));
        if (Includes("BepInEx/core/BepInEx.dll") && !Includes(LoaderConfig) && !Exists(CheckedPath(root, LoaderConfig)))
            receipt.Generate(LoaderConfig, MinimalConfig);

        if (Includes("UGEVR/UgevrIl2CppPlayer.dll")) PrepareUnityPreInit(root, receipt);
        if (Exists(CheckedPath(root, "winhttp.dll")))
        {
            foreach (var relative in new[] { "winhttp.dll", "doorstop_config.ini", "BepInEx/core/BepInEx.dll" })
            {
                var target = CheckedPath(root, relative);
                var hash = Hash(CheckedPath(distribution, relative));
                if (hash == null) throw new IOException($"Distribution cannot supply the existing loader component: {relative}");
                if (hash != Hash(target) && !selected.Contains(Path.GetRelativePath(root, target))) conflicts.Add(relative);
            }
        }
        if (conflicts.Count != 0) throw new IOException("Explicit conflict selection required: " + string.Join(", ", conflicts));
        if (Exists(receiptPath)) throw new IOException("Session already has a deployment receipt. Restore it before deploying again.");

        Directory.CreateDirectory(session);
        WriteReceipt(receipt, receiptPath, overwrite: false);
        try
        {
            foreach (var file in receipt.Files)
            {
                var source = file.Generated == null ? CheckedPath(distribution, file.Relative) : null;
                var target = CheckedPath(root, file.Relative);
                if (Hash(target) != file.Original || (source != null && Hash(source) != file.Deployed))
                    throw new IOException($"Files changed after preflight: {file.Relative}");
                if (!file.Owned)
                {
                    file.State = "reused";
                    continue;
                }

                if (file.Original != null)
                {
                    var backup = CheckedPath(session, file.Backup);
                    Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                    CopyVerified(target, backup, file.Original);
                }
                var parent = Path.GetDirectoryName(target)!;
                for (var directory = parent; !Directory.Exists(directory); directory = Path.GetDirectoryName(directory)!)
                    receipt.Directories.Add(Path.GetRelativePath(root, directory));
                WriteReceipt(receipt, receiptPath);
                Directory.CreateDirectory(parent);

                var temporary = CheckedPath(root, file.Temporary(receipt.Id));
                CopyVerified(source, temporary, file.Deployed, file.Generated);
                if (Hash(target) != file.Original) throw new IOException($"Files changed after preflight: {file.Relative}");
                File.Move(temporary, target, overwrite: file.Original != null);
                file.State = "deployed";
                WriteReceipt(receipt, receiptPath);
            }
            receipt.State = "active";
            WriteReceipt(receipt, receiptPath);
        }
        catch (Exception deploymentError)
        {
            try { RestoreReceipt(receipt, receiptPath, root, session); }
            catch (Exception cleanupError)
            {
                throw new IOException($"Deployment failed: {deploymentError.Message}. Cleanup also needs attention: {cleanupError.Message}",
                    new AggregateException(deploymentError, cleanupError));
            }
            throw new IOException("Deployment failed and owned files were restored: " + deploymentError.Message, deploymentError);
        }
    }

    private static void PrepareUnityPreInit(string root, Receipt receipt)
    {
        // RuntimePayload stages the plugin under the selected executable's data directory.
        var plugin = receipt.Files.SingleOrDefault(file => Regex.IsMatch(file.Relative.Replace('\\', '/'),
            @"^[^/]+_Data/Plugins/x86(?:_64)?/UgevrUnityD3D12\.dll$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
        if (plugin == null) return;
        var relative = Path.Combine(plugin.Relative.Split(Path.DirectorySeparatorChar)[0], "boot.config");
        if (receipt.Files.Any(file => PathComparer.Equals(file.Relative, relative)))
            throw new IOException("A runtime payload cannot supply the player's boot.config.");
        var path = CheckedPath(root, relative);
        byte[]? original = null;
        if (Exists(path))
        {
            using var input = File.OpenRead(path);
            if (input.Length > 1024 * 1024) throw new IOException("Unity boot.config exceeds size limit.");
            original = new byte[input.Length];
            input.ReadExactly(original);
            // Unity has one pre-init slot. Never displace another XR provider.
            var text = new UTF8Encoding(false, true).GetString(original).TrimStart('\uFEFF');
            if (text.Contains('\0')) throw new IOException("Unsupported Unity boot.config encoding.");
            if (Regex.IsMatch(text, @"(?im)^[ \t]*xrsdk-pre-init-library[ \t]*=")) return;
        }
        const string setting = "xrsdk-pre-init-library=UgevrUnityD3D12\n";
        var separator = original is { Length: > 0 } && original[^1] != '\n' ? "\n" : "";
        receipt.Generate(relative, [.. original ?? [], .. Encoding.UTF8.GetBytes(separator + setting)], original);
    }

    internal static void Restore(string gameRoot, string sessionDirectory, int expectedProcessId = 0)
    {
        var (root, session, receiptPath) = CheckRoots(gameRoot, sessionDirectory, expectedProcessId);
        var receipt = ReadReceipt(receiptPath);
        if (!PathComparer.Equals(FullDirectory(receipt.GameRoot), root))
            throw new IOException("Receipt game root differs from the selected game root.");
        RestoreReceipt(receipt, receiptPath, root, session);
    }

    private static void RestoreReceipt(Receipt receipt, string path, string root, string session)
    {
        // Validate every ownership path before changing any files on disk.
        var targets = new HashSet<string>(PathComparer);
        var ownedParents = new HashSet<string>(PathComparer);
        foreach (var file in receipt.Files)
        {
            var target = CheckedPath(root, file.Relative);
            if (!targets.Add(target)) throw new IOException("Duplicate receipt ownership path.");
            CheckedPath(root, file.Temporary(receipt.Id));
            CheckedPath(session, file.Backup);
            if (!file.Owned) continue;
            for (var parent = Path.GetDirectoryName(target)!; !PathComparer.Equals(parent, root); parent = Path.GetDirectoryName(parent)!)
                ownedParents.Add(parent);
        }
        var directories = receipt.Directories.Select(relative => CheckedPath(root, relative)).ToArray();
        if (directories.Any(directory => !ownedParents.Contains(directory))) throw new IOException("Invalid receipt directory ownership.");

        receipt.State = "restoring";
        WriteReceipt(receipt, path);
        var conflicts = new List<string>();
        foreach (var file in receipt.Files.Where(file => file.Owned))
        {
            var target = CheckedPath(root, file.Relative);
            var temporary = CheckedPath(root, file.Temporary(receipt.Id));
            var backup = CheckedPath(session, file.Backup);
            var current = HashUnlessDirectory(target);
            var staged = HashUnlessDirectory(temporary);
            var temporaryConflict = Exists(temporary) && staged != file.Deployed && (file.Original == null || staged != file.Original);

            file.State = "restored";
            if (current == file.Deployed && file.Original is { } original)
            {
                if (HashUnlessDirectory(backup) != original)
                {
                    conflicts.Add(file.Relative);
                    file.State = "backup_conflict";
                }
                else if (!temporaryConflict)
                {
                    temporaryConflict = staged == file.Deployed && !TryDeleteRestoredFile(temporary, staged);
                    if (!temporaryConflict)
                    {
                        if (staged != original) CopyVerified(backup, temporary, original);
                        if (!RetryRestoreMutation(() =>
                        {
                            CheckPath(target);
                            CheckPath(temporary);
                            if (HashUnlessDirectory(target) != file.Deployed || HashUnlessDirectory(temporary) != original)
                                return false;
                            File.Move(temporary, target, overwrite: true);
                            return true;
                        }))
                        {
                            conflicts.Add(file.Relative);
                            file.State = "external_change";
                        }
                    }
                }
            }
            else if (current == file.Deployed ||
                (file.Original == null && PathComparer.Equals(file.Relative, LoaderConfig) &&
                 file.Deployed == Digest(MinimalConfig) && current == ExpandedConfigHash))
            {
                if (!TryDeleteRestoredFile(target, current))
                {
                    conflicts.Add(file.Relative);
                    file.State = "external_change";
                }
            }
            else if (Directory.Exists(target) || current != file.Original)
            {
                conflicts.Add(file.Relative);
                file.State = "external_change";
            }

            if (temporaryConflict)
            {
                conflicts.Add(file.Temporary(receipt.Id));
                if (file.State != "backup_conflict") file.State = "external_change";
            }
            else if (HashUnlessDirectory(temporary) is { } remaining)
            {
                if ((remaining != file.Original && remaining != file.Deployed) ||
                    !TryDeleteRestoredFile(temporary, remaining))
                {
                    conflicts.Add(file.Temporary(receipt.Id));
                    file.State = "external_change";
                }
            }
            WriteReceipt(receipt, path);
        }

        foreach (var directory in directories.OrderByDescending(directory => directory.Length))
        {
            CheckPath(directory);
            if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
                Directory.Delete(directory);
        }
        receipt.State = conflicts.Count == 0 ? "restored" : "conflict";
        WriteReceipt(receipt, path);
        if (conflicts.Count != 0) throw new IOException("Restoration preserved changed files: " + string.Join(", ", conflicts));
    }

    private static bool TryDeleteRestoredFile(string path, string expected) =>
        RetryRestoreMutation(() =>
        {
            CheckPath(path);
            if (HashUnlessDirectory(path) != expected) return false;
            File.Delete(path);
            return true;
        });

    private static bool RetryRestoreMutation(Func<bool> mutate)
    {
        const int attempts = 6;
        for (var attempt = 1; ; attempt++)
        {
            try { return mutate(); }
            catch (Exception error) when (attempt < attempts && error is (UnauthorizedAccessException or IOException))
            {
                // Windows can briefly retain mapped files after the game exits.
                Thread.Sleep(100);
            }
        }
    }

    private static (string Root, string Session, string ReceiptPath) CheckRoots(string gameRoot, string sessionDirectory, int expectedPid)
    {
        var root = FullDirectory(gameRoot);
        var session = FullDirectory(sessionDirectory);
        if (PathComparer.Equals(root, Path.GetPathRoot(root))) throw new IOException("A drive root is not a game directory.");
        if (!Directory.Exists(root)) throw new IOException("Game root must exist.");
        CheckPath(root);
        if (Overlaps(root, session)) throw new IOException("Session receipts must be outside the game root.");
        if (expectedPid > 0)
        {
            Process? process = null;
            try { process = Process.GetProcessById(expectedPid); }
            catch (ArgumentException) { }
            using (process)
                if (process is { HasExited: false }) throw new IOException("The selected game process is still running.");
        }
        return (root, session, CheckedPath(session, ReceiptName));
    }

    private static string FullDirectory(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private static bool IsInside(string path, string root) => !PathComparer.Equals(path, root) &&
        path.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static bool Overlaps(string left, string right) =>
        PathComparer.Equals(left, right) || IsInside(left, right) || IsInside(right, left);

    private static string CheckedPath(string root, string relative)
    {
        var parts = relative.Split(['/', '\\']);
        if (parts.Any(part => string.IsNullOrWhiteSpace(part) || part.EndsWith('.') || part.EndsWith(' ') ||
                part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || part.Contains(':')))
            throw new IOException($"Invalid relative deployment path: {relative}");
        var path = Path.GetFullPath(Path.Combine(root, Path.Combine(parts)));
        if (!IsInside(path, root)) throw new IOException($"Deployment path escapes its root: {relative}");
        CheckPath(path);
        return path;
    }

    private static void CheckPath(string path)
    {
        for (string? part = path; part != null; part = Path.GetDirectoryName(part))
        {
            var attributes = Attributes(part);
            if (attributes is { } value && (value & FileAttributes.ReparsePoint) != 0)
                throw new IOException($"Deployment cannot cross a reparse point: {part}");
            if (part != path && attributes is { } existing && (existing & FileAttributes.Directory) == 0)
                throw new IOException($"Deployment parent is not a directory: {part}");
        }
    }

    private static IEnumerable<string> DistributionFiles(string directory)
    {
        foreach (var path in Directory.EnumerateFileSystemEntries(directory))
        {
            CheckPath(path);
            if (Directory.Exists(path))
            {
                foreach (var file in DistributionFiles(path)) yield return file;
            }
            else yield return path;
        }
    }

    private static FileAttributes? Attributes(string path)
    {
        try { return File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static bool Exists(string path) => Attributes(path).HasValue;

    private static string Digest(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static string? Hash(string path)
    {
        if (Directory.Exists(path)) throw new IOException($"Target is a directory: {path}");
        return HashUnlessDirectory(path);
    }

    private static string? HashUnlessDirectory(string path)
    {
        if (Attributes(path) is not { } attributes || (attributes & FileAttributes.Directory) != 0) return null;
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static void CopyVerified(string? source, string target, string expected, byte[]? generated = null)
    {
        using Stream input = source != null ? File.OpenRead(source) : new MemoryStream(generated!, writable: false);
        var created = false;
        try
        {
            using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                input.CopyTo(output);
                output.Flush(flushToDisk: true);
            }
            if (Hash(target) != expected) throw new IOException($"Deployment copy verification failed: {source}");
        }
        catch
        {
            if (created) File.Delete(target);
            throw;
        }
    }

    private sealed record Receipt(string Id, string GameRoot, string DistributionRoot, string InitialState)
    {
        internal string State { get; set; } = InitialState;
        internal List<ReceiptFile> Files { get; } = [];
        internal HashSet<string> Directories { get; } = new(PathComparer);

        internal void Generate(string relative, byte[] content, byte[]? original = null)
        {
            Files.Add(new(relative, Digest(content), original == null ? null : Digest(original), true, "pending")
                { Generated = content });
        }
    }

    private sealed record ReceiptFile(string Relative, string Deployed, string? Original, bool Owned, string InitialState)
    {
        internal string State { get; set; } = InitialState;
        internal byte[]? Generated { get; init; }
        internal string Backup => "backups/" + Relative;
        internal string Temporary(string id) => Relative + ".ugevr-" + id + ".tmp";
    }

    private static void WriteReceipt(Receipt receipt, string path, bool overwrite = true)
    {
        var text = new StringBuilder();
        void Line(string key, object? value) => text.Append(key).Append(": ").Append(JsonSerializer.Serialize(value, Scalars)).Append('\n');
        Line("schema_version", 1);
        Line("deployment_id", receipt.Id);
        Line("game_root", receipt.GameRoot);
        Line("distribution_root", receipt.DistributionRoot);
        Line("state", receipt.State);
        text.Append("files:\n");
        foreach (var file in receipt.Files)
        {
            Line("  - relative_path", file.Relative);
            Line("    deployed_sha256", file.Deployed);
            Line("    original_sha256", file.Original);
            Line("    backup_path", file.Backup);
            Line("    temporary_path", file.Temporary(receipt.Id));
            Line("    owned", file.Owned);
            Line("    restore_state", file.State);
        }
        text.Append("directories:\n");
        foreach (var directory in receipt.Directories.Order(StringComparer.Ordinal))
            text.Append("  - ").Append(JsonSerializer.Serialize(directory, Scalars)).Append('\n');

        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var created = false;
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                stream.Write(Encoding.UTF8.GetBytes(text.ToString()));
                stream.Flush(flushToDisk: true);
            }
            FlatYaml.MoveIntoPlace(temporary, path, overwrite);
            created = false;
        }
        finally { if (created) File.Delete(temporary); }
    }

    private static Receipt ReadReceipt(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > 8 * 1024 * 1024) throw new IOException("Deployment receipt exceeds size limit.");
        using var reader = new StreamReader(stream);
        var header = ReadHeader(reader);
        if (header.ContainsKey("installation_generation")) throw new IOException("Use Manage-Installation for persistent receipts.");
        var id = Value<string>(header, "deployment_id");
        if (Value<int>(header, "schema_version") != 1 || id == null || !Regex.IsMatch(id, @"\A[0-9a-f]{32}\z"))
            throw new IOException("Unsupported deployment receipt.");
        var receipt = new Receipt(id, RequiredString(header, "game_root"), RequiredString(header, "distribution_root"),
            RequiredString(header, "state"));

        string? line = reader.ReadLine();
        while (line != "directories:")
        {
            const string prefix = "  - relative_path: ";
            if (line == null || !line.StartsWith(prefix, StringComparison.Ordinal)) throw new IOException("Invalid receipt file.");
            var relative = JsonSerializer.Deserialize<string>(line[prefix.Length..]) ?? throw new IOException("Missing receipt path.");
            var fields = new Dictionary<string, string>(StringComparer.Ordinal);
            while ((line = reader.ReadLine())?.StartsWith("    ", StringComparison.Ordinal) == true)
                AddField(fields, line[4..]);
            var deployed = RequiredString(fields, "deployed_sha256");
            var original = Value<string>(fields, "original_sha256");
            var owned = Value<bool>(fields, "owned");
            var file = new ReceiptFile(relative, deployed, original, owned, RequiredString(fields, "restore_state"));
            if (!ValidHash(deployed) || (original != null && !ValidHash(original)) || owned != (original != deployed))
                throw new IOException("Invalid receipt file identity.");
            if (!PathComparer.Equals(RequiredString(fields, "backup_path"), file.Backup) ||
                !PathComparer.Equals(RequiredString(fields, "temporary_path"), file.Temporary(id)))
                throw new IOException("Invalid receipt ownership paths.");
            receipt.Files.Add(file);
        }
        while ((line = reader.ReadLine()) != null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            if (!line.StartsWith("  - ", StringComparison.Ordinal) ||
                JsonSerializer.Deserialize<string>(line[4..]) is not { } directory || !receipt.Directories.Add(directory))
                throw new IOException("Invalid receipt directory.");
        }
        return receipt;
    }

    private static Dictionary<string, string> ReadHeader(StreamReader reader)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        while (reader.ReadLine() is { } line)
        {
            if (line == "files:") return fields;
            AddField(fields, line);
        }
        throw new IOException("Invalid receipt header.");
    }

    private static void AddField(Dictionary<string, string> fields, string line)
    {
        var separator = line.IndexOf(": ", StringComparison.Ordinal);
        if (separator <= 0 || !fields.TryAdd(line[..separator], line[(separator + 2)..]))
            throw new IOException("Invalid or duplicate receipt field.");
    }

    private static T? Value<T>(Dictionary<string, string> fields, string name)
    {
        if (!fields.TryGetValue(name, out var value)) throw new IOException($"Missing receipt field: {name}");
        return JsonSerializer.Deserialize<T>(value);
    }

    private static string RequiredString(Dictionary<string, string> fields, string name) =>
        Value<string>(fields, name) ?? throw new IOException($"Missing receipt field: {name}");

    private static bool ValidHash(string hash) => Regex.IsMatch(hash, @"\A[0-9a-f]{64}\z");
}
