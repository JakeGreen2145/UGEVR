using System.Security.Cryptography;
using System.Text.Json;
using UGEVR.Controller;

namespace UGEVR.Frontend;

// Resolve only the distribution containing the running frontend. The game and
// the current working directory are never sources for the deployment scripts.
internal sealed class DesktopDeployment
{
    readonly string root;
    readonly byte[] manifest;
    internal string Payload => Path.Combine(root, "payload");
    internal string Script => Path.Combine(root, "scripts", "Deploy-Session.ps1");
    const string Incomplete = "Open UGEVR.Frontend.exe from the controller folder of a complete, extracted UGEVR package to set up this game.";

    DesktopDeployment(string root)
    {
        this.root = root;
        var path = Path.Combine(root, "distribution.yaml");
        ProfileStore.CheckPath(path);
        if (!File.Exists(path) || new FileInfo(path).Length > 4 * 1024 * 1024) throw new IOException(Incomplete);
        manifest = File.ReadAllBytes(path);
    }

    internal static DesktopDeployment? Resolve(AdapterLaunch launch, string frontendDirectory)
    {
        if (launch.Pin == null) throw new IOException(launch.Refusal);
        if (launch.LoaderState == launch.PinnedState) return null;
        // The desktop distribution only bundles the Mono deployment payload.
        if (launch.IsIl2Cpp) throw new IOException("Prepare this player with the pinned IL2CPP loader and native stereo runtime before desktop launch.");
        var folder = new DirectoryInfo(frontendDirectory);
        if (!folder.Name.Equals("controller", StringComparison.OrdinalIgnoreCase) || folder.Parent == null)
            throw new IOException(Incomplete);
        return new DesktopDeployment(folder.Parent.FullName);
    }

    internal string[] Arguments(string executable) =>
        ["--game-root", Path.GetDirectoryName(executable)!, "--distribution-root", Payload, "--deployment-script", Script];

    // The trusted package's manifest records the exact shipped files. Check the
    // entire payload because Deploy-Session copies every file in that directory.
    internal void Verify()
    {
        var expected = new Dictionary<string, string>(StringComparer.Ordinal);
        using var reader = new StringReader(System.Text.Encoding.UTF8.GetString(manifest));
        while (reader.ReadLine() is { } line && line != "files:") { }
        const string filePrefix = "  - path: ", hashPrefix = "    sha256: ";
        while (reader.ReadLine() is { } entry)
        {
            if (!entry.StartsWith(filePrefix, StringComparison.Ordinal) ||
                reader.ReadLine() is not { } digest || !digest.StartsWith(hashPrefix, StringComparison.Ordinal) ||
                JsonSerializer.Deserialize<string>(entry[filePrefix.Length..]) is not { } name ||
                JsonSerializer.Deserialize<string>(digest[hashPrefix.Length..]) is not { } hash)
                throw new IOException(Incomplete);
            if (name.StartsWith("payload/", StringComparison.Ordinal) ||
                name is "scripts/Deploy-Session.ps1" or "scripts/Deployment-Receipt.ps1")
            {
                if (!expected.TryAdd(name, hash)) throw new IOException(Incomplete);
            }
        }
        if (!expected.ContainsKey("payload/BepInEx/plugins/UnityVRInjector/UnityVRInjector.dll") ||
            !expected.ContainsKey("payload/UnityVRRenderBridge.dll") || !expected.ContainsKey("payload/openvr_api.dll"))
            throw new IOException(Incomplete);
        CheckFile(Script);
        CheckFile(Path.Combine(root, "scripts", "Deployment-Receipt.ps1"));
        ProfileStore.CheckPath(Payload);
        var directories = new Stack<string>();
        directories.Push(Payload);
        while (directories.TryPop(out var directory))
        {
            foreach (var path in Directory.EnumerateFileSystemEntries(directory))
            {
                var attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReparsePoint) != 0) throw new IOException(Incomplete);
                if ((attributes & FileAttributes.Directory) != 0) directories.Push(path);
                else CheckFile(path);
            }
        }
        if (expected.Count != 0) throw new IOException(Incomplete);

        void CheckFile(string path)
        {
            ProfileStore.CheckPath(path);
            var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (!expected.Remove(relative, out var digest)) throw new IOException($"Unexpected package file {relative}. Extract a fresh copy.");
            using var stream = File.OpenRead(path);
            if (!Convert.ToHexString(SHA256.HashData(stream)).Equals(digest, StringComparison.OrdinalIgnoreCase))
                throw new IOException($"Package file changed ({relative}). Extract a fresh copy.");
        }
    }
}
