using System.Security.Cryptography;
using System.Text;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace UGEVR.Controller;

// A single accepted inactive desktop chart. These digests describe the complete
// directory tree, including empty directories, loader config and generated interop.
// They are compiled into the controller, never supplied by the selected installation.
internal static class ChartFiles
{
    // NumberOfLinks from BY_HANDLE_FILE_INFORMATION. Even an identical
    // hardlinked cache could let the disposable loader mutate the original.
    [StructLayout(LayoutKind.Explicit, Size = 52)]
    struct FileIdentity { [FieldOffset(40)] public uint Links; }
    [DllImport("kernel32.dll", ExactSpelling = true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileIdentity identity);

    internal const string Chart = "f772309c7b11f2086f3ce32cb97f1e19c15f5664f8ff07de49f0bd6eaf62f35f";
    internal const string Receiver = "1ae35ddfc0e6e3dd212352369f5f54b601b4738d307c9826fe53a5be72deba7d";
    const string After = "03d9d658d141f9888541f0f5c651c4fb4094885a4f2501b7367b714400e53691";
    const string Cache = "BepInEx/cache/chainloader_typeloader.dat";
    const string Plugin = "BepInEx/plugins/HostedStereo";
    static readonly Dictionary<string, string> Payload = new(StringComparer.Ordinal)
    {
        ["openxr_loader.dll"] = "3aaa412e000eaff818c6a67fb013c015224408c387bf53473a4a3a25137a143e",
        ["UGEVR.OpenXR.dll"] = "725a6d4dd8a510a1ad50a4294a12badc87faf7cf94b81f900713d68ef21525cb",
        ["Ugevr.HostedStereo.dll"] = "3b96a249b2f630d021c3512a4f71389a2787277c5cd91a53d9c8402066be5a41"
    };

    internal static string Absolute(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") || path.Skip(2).Contains(':'))
            throw new ArgumentException("Use a local absolute chart path.");
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (Path.GetDirectoryName(full) == null || full.Split('\\').Any(p => p.EndsWith(' ') || p.EndsWith('.')))
            throw new ArgumentException("Use an unambiguous chart directory.");
        return full;
    }

    internal static void CheckPath(string path)
    {
        for (var p = path; p != null; p = Path.GetDirectoryName(p))
            if (File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Chart paths cannot cross links or junctions.");
    }

    static SortedDictionary<string, string> Inventory(string root, bool live = false)
    {
        CheckPath(root);
        var entries = new SortedDictionary<string, string>(StringComparer.Ordinal);
        long remaining = 256L << 20;
        void Visit(string folder)
        {
            foreach (var path in Directory.EnumerateFileSystemEntries(folder))
            {
                string name = Path.GetRelativePath(root, path).Replace('\\', '/');
                var attributes = File.GetAttributes(path);
                if (attributes.HasFlag(FileAttributes.ReparsePoint) || entries.Count >= 450 ||
                    name.Length > 160 || name.Any(char.IsControl))
                    throw new IOException("Unexpected chart entry or reparse point: " + name);
                if (attributes.HasFlag(FileAttributes.Directory))
                {
                    entries.Add(name, "-");
                    Visit(path);
                }
                else
                {
                    // Only the two log files and chainloader cache can be open for
                    // writing. Their contents are excluded from the finished digest.
                    if (live && name is "BepInEx/LogOutput.log" or "BepInEx/ErrorLog.log" or Cache)
                    {
                        entries.Add(name, "mutable");
                        continue;
                    }
                    using var stream = File.OpenRead(path);
                    if (!GetFileInformationByHandle(stream.SafeFileHandle, out var id) || id.Links != 1)
                        throw new IOException("Unavailable file identity or hard link: " + name);
                    if ((remaining -= stream.Length) < 0) throw new IOException("Chart inventory exceeds limit.");
                    entries.Add(name, Convert.ToHexStringLower(SHA256.HashData(stream)));
                }
            }
        }
        Visit(root);
        return entries;
    }

    static void RemovePayload(IDictionary<string, string> inventory, string prefix, bool receiver)
    {
        foreach (var (file, hash) in Payload)
            if (!inventory.Remove(prefix + file, out var actual) ||
                actual != (receiver && file == "Ugevr.HostedStereo.dll" ? Receiver : hash))
                throw new IOException("Unavailable hosted stereo payload: " + file);
    }

    static SortedDictionary<string, string> Verify(string root, bool source, bool finished, bool receiver = false, bool live = false)
    {
        var entries = Inventory(root, live);
        if (source || finished)
        {
            foreach (var name in new[] { "BepInEx/LogOutput.log", "BepInEx/ErrorLog.log" })
                if (entries.TryGetValue(name, out var value) && value != "-") entries.Remove(name);
        }
        if (!source)
        {
            if (!entries.Remove(Plugin, out var directory) || directory != "-")
                throw new IOException("Missing hosted stereo plugin directory.");
            RemovePayload(entries, Plugin + "/", receiver);
        }
        if (finished && (!entries.Remove(Cache, out var cache) || cache == "-"))
            throw new IOException("Missing loader cache.");
        var text = string.Concat(entries.Select(p => $"{p.Key}\t{p.Value}\n"));
        string digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        if (digest != (finished ? After : Chart))
            throw new IOException("Unavailable chart: player, loader, configuration or retained interop differs from d967fdd.");
        return entries;
    }

    internal static void VerifyCopy(string root, bool finished = false, bool receiver = false) =>
        Verify(root, false, finished, receiver);

    internal static void VerifyReceiver(string root) => Verify(root, false, true, true, true);

    internal static void VerifyPayload(string payload, bool receiver)
    {
        var files = Inventory(payload);
        RemovePayload(files, "", receiver);
        if (files.Count != 0) throw new IOException("Unexpected payload files.");
    }

    internal static void Prepare(string source, string payload, string session, bool receiver = false)
    {
        string parent = Path.GetDirectoryName(session) ?? throw new IOException("Missing session parent.");
        CheckPath(parent);
        foreach (var root in new[] { Path.GetDirectoryName(source)!, source, payload })
            if (session.Equals(root, StringComparison.OrdinalIgnoreCase) ||
                session.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Keep the session outside the original chart project and payload.");
        if (Path.Exists(session)) throw new IOException("Use a fresh session directory.");
        VerifyPayload(payload, receiver);
        var entries = Verify(source, true, false);
        // Build in a private sibling and publish with a no-overwrite rename.
        var temporary = Directory.CreateDirectory(session + "." + Guid.NewGuid().ToString("N"));
        string target = Path.Combine(temporary.FullName, "Hosted");
        Directory.CreateDirectory(target);
        foreach (var (name, hash) in entries)
        {
            var dest = Path.Combine(target, name);
            if (hash == "-") Directory.CreateDirectory(dest);
            else File.Copy(Path.Combine(source, name), dest);
        }
        Directory.CreateDirectory(Path.Combine(target, Plugin));
        foreach (var file in Payload.Keys)
            File.Copy(Path.Combine(payload, file), Path.Combine(target, Plugin, file));
        VerifyCopy(target, receiver: receiver);
        Directory.Move(temporary.FullName, session);
    }
}
